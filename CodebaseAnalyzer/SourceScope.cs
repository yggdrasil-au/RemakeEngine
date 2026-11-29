using System.Xml;
using System.Xml.Linq;

namespace CodebaseAnalyzer;

/// <summary>Discovers C# source and project files under the same directory without evaluating MSBuild.</summary>
internal sealed class SourceScope(string RootDirectory) {
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase) {
        "bin", "obj", ".build", "EngineBuild", ".git", ".idea", ".vs", ".vscode", ".history", ".backup"
    };
    private static readonly EnumerationOptions Enumeration = new() {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    internal List<string> SourceFiles { get; } = [];
    internal List<ProjectInfo> Projects { get; } = [];

    /// <summary>Applies directory exclusions below the target and skips linked entries to avoid double scans and cycles.</summary>
    internal static SourceScope Discover(string RootDirectory) {
        SourceScope Scope = new(RootDirectory);
        Queue<DirectoryInfo> Directories = new();
        Directories.Enqueue(new DirectoryInfo(RootDirectory));
        while (Directories.TryDequeue(out DirectoryInfo? Directory)) {
            foreach (FileSystemInfo Entry in Directory.EnumerateFileSystemInfos("*", Enumeration)) {
                Scope.AddEntry(Entry, Directories);
            }
        }
        Scope.SourceFiles.Sort(StringComparer.Ordinal);
        Scope.Projects.Sort(CompareProjectLocations);
        return Scope;
    }

    /// <summary>Uses the nearest project folder as a proxy for ownership of a scanned source file.</summary>
    internal ProjectInfo? GetOwningProject(string FilePath) => Projects.FirstOrDefault(
        Project => FilePath.StartsWith(Project.DirectoryPrefix, PathComparison)
    );

    /// <summary>Reads literal project references for the detailed report, including references outside the scan.</summary>
    internal void ReadProjectReferences(TextWriter Diagnostics) {
        Dictionary<string, ProjectInfo> ByPath = Projects.ToDictionary(Project => Project.ProjectPath, PathComparer);
        foreach (ProjectInfo Project in Projects) {
            try {
                foreach (XElement Reference in XDocument.Load(Project.ProjectPath).Descendants()) {
                    if (Reference.Name.LocalName == "ProjectReference" && Reference.Attribute("Include") is { Value: var Include } &&
                        !string.IsNullOrWhiteSpace(Include)) {
                        Project.Refs.Add(DescribeReference(Project, Include, ByPath));
                    }
                }
            } catch (XmlException Exception) {
                Diagnostics.WriteLine($"Warning: could not read project references from '{Path.GetRelativePath(RootDirectory, Project.ProjectPath)}': {Exception.Message}");
            }
        }
    }

    private void AddEntry(FileSystemInfo Entry, Queue<DirectoryInfo> Directories) {
        if (Entry is DirectoryInfo Directory) {
            if (!IgnoredDirectories.Contains(Directory.Name)) {
                Directories.Enqueue(Directory);
            }
        } else if (Entry.Extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase)) {
            Projects.Add(new ProjectInfo(Entry.FullName));
        } else if (Entry.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase) && !IsGeneratedSource(Entry.Name)) {
            SourceFiles.Add(Entry.FullName);
        }
    }

    private static bool IsGeneratedSource(string Name) =>
        Name.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) ||
        Name.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
        Name.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
        Name.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase);

    private static int CompareProjectLocations(ProjectInfo Left, ProjectInfo Right) {
        int ByDepth = Right.DirectoryPrefix.Length.CompareTo(Left.DirectoryPrefix.Length);
        return ByDepth != 0 ? ByDepth : StringComparer.Ordinal.Compare(Left.ProjectPath, Right.ProjectPath);
    }

    private static string DescribeReference(ProjectInfo Project, string Include, Dictionary<string, ProjectInfo> ByPath) {
        if (Include.Contains('$') || Include.IndexOfAny(['*', '?', ';']) >= 0) {
            return $"{Include} (MSBuild expression)";
        }

        string LocalPath = Include.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        string ReferencePath = Path.GetFullPath(LocalPath, Project.DirectoryPath);
        return ByPath.TryGetValue(ReferencePath, out ProjectInfo? Target)
            ? Target.Name
            : $"{Path.GetFileNameWithoutExtension(ReferencePath)} (External)";
    }
}

/// <summary>Project metadata and source totals associated with its directory.</summary>
internal sealed class ProjectInfo {
    internal string Name { get; }
    internal string ProjectPath { get; }
    internal string DirectoryPath { get; }
    internal string DirectoryPrefix { get; }
    internal List<string> Refs { get; } = [];
    internal int Loc { get; set; }
    internal int CodeLines { get; set; }
    internal int CommentLines { get; set; }
    internal int BlankLines { get; set; }
    internal int Files { get; set; }

    internal ProjectInfo(string ProjectPath) {
        this.ProjectPath = ProjectPath;
        Name = Path.GetFileNameWithoutExtension(ProjectPath);
        DirectoryPath = Path.GetDirectoryName(ProjectPath)!;
        DirectoryPrefix = Path.EndsInDirectorySeparator(DirectoryPath) ? DirectoryPath : DirectoryPath + Path.DirectorySeparatorChar;
    }
}
