using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodebaseAnalyzer;

internal sealed class FileSystemNode {
    public bool IsDir { get; set; } = true;
    public Dictionary<string, FileSystemNode> Children { get; } = new(StringComparer.Ordinal);
    public FileStats? Stats { get; set; }
}

public static class Program {
    private const string Usage = """
        Usage: dotnet run --project CodebaseAnalyzer -- <source-directory> [--summary | --functions]

          <source-directory>  Scan C# files recursively from this relative or absolute directory.
          --summary           Show aggregate metrics and review candidates without the project graph or file tree.
          -f, --functions     Estimate method references and visibility using the scanned source.
          -h, --help          Show this help.

        The default report includes the project graph, file tree, metrics, and review candidates.
        Exit codes: 0 = report or help, 1 = scan error or no source files, 2 = invalid arguments.
        """;

    private enum ReportMode { Full, Summary, Functions }

    /// <summary>Runs a read-only analysis of an explicitly selected C# source directory.</summary>
    public static int Main(string[] Args) {
        if (Args.Length == 0 || Args is ["--help" or "-h"]) {
            Console.WriteLine(Usage);
            return 0;
        }
        if (!TryParseArguments(Args, out string? DirectoryPath, out ReportMode Mode)) {
            Console.Error.WriteLine("Specify one source directory and at most one report option.");
            Console.Error.WriteLine(Usage);
            return 2;
        }

        try {
            string TargetDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(DirectoryPath!));
            SourceScope Scope = SourceScope.Discover(TargetDirectory);
            if (Scope.SourceFiles.Count == 0) {
                Console.Error.WriteLine($"No C# source files found in '{TargetDirectory}' after exclusions.");
                return 1;
            }

            if (Mode == ReportMode.Functions) {
                RunFunctionAnalysis(TargetDirectory, Scope);
            } else {
                RunMetrics(TargetDirectory, Scope, Mode == ReportMode.Full);
            }
            return 0;
        } catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            Console.Error.WriteLine($"Could not analyze '{DirectoryPath}': {Exception.Message}");
            return 1;
        }
    }

    private static bool TryParseArguments(string[] Args, out string? DirectoryPath, out ReportMode Mode) {
        DirectoryPath = null;
        Mode = ReportMode.Full;
        foreach (string Arg in Args) {
            if (Arg.StartsWith('-')) {
                if (Mode != ReportMode.Full) {
                    return false;
                }
                Mode = Arg.ToLowerInvariant() switch {
                    "--summary" => ReportMode.Summary,
                    "--functions" or "-f" => ReportMode.Functions,
                    _ => ReportMode.Full
                };
                if (Mode == ReportMode.Full) {
                    return false;
                }
            } else if (DirectoryPath is null && !string.IsNullOrWhiteSpace(Arg)) {
                DirectoryPath = Arg;
            } else {
                return false;
            }
        }
        return DirectoryPath is not null;
    }

    #region Standard Analysis Methods

    private static void RunMetrics(string TargetDirectory, SourceScope Scope, bool IncludeDetails) {
        Console.WriteLine($"\nAnalyzing structure and metrics for: {TargetDirectory}\n");
        FileStats AllStats = new();
        List<string> Alerts = [];
        Dictionary<string, int> ClassRegistry = new(StringComparer.Ordinal);
        Dictionary<string, (int Classes, int Lines)> FileCounts = new(StringComparer.Ordinal);
        FileSystemNode TreeRoot = new();

        foreach (string FilePath in Scope.SourceFiles) {
            FileStats Stats = AnalyzeSingleFile(FilePath);
            string RelativePath = Path.GetRelativePath(TargetDirectory, FilePath);
            AddReviewCandidates(Alerts, RelativePath, Stats);
            AccumulateMetrics(AllStats, Stats);
            if (IncludeDetails) {
                AddToTree(TreeRoot, RelativePath, Stats);
                CountProjectFile(Scope.GetOwningProject(FilePath), Stats);
            }

            FileCounts.Add(RelativePath, (Stats.FlatClasses + Stats.NestedClasses, Stats.TotalLines));
            foreach ((string Name, int Lines) in Stats.ClassDetails) {
                ClassRegistry[Name] = ClassRegistry.GetValueOrDefault(Name) + Lines;
            }
        }

        if (IncludeDetails) {
            Scope.ReadProjectReferences(Console.Error);
            PrintProjectGraph(Scope.Projects);
            Console.WriteLine(new string('=', 105));
            Console.WriteLine(" 📂 FILE SYSTEM TREE");
            Console.WriteLine(new string('=', 105));
            PrintTreeNode(new DirectoryInfo(TargetDirectory).Name, TreeRoot, isRoot: true);
        }

        PrintSummary(AllStats, ClassRegistry, FileCounts, Alerts);
    }

    private static void AccumulateMetrics(FileStats Totals, FileStats Stats) {
        Totals.TotalLines += Stats.TotalLines;
        Totals.CodeLines += Stats.CodeLines;
        Totals.CommentLines += Stats.CommentLines;
        Totals.BlankLines += Stats.BlankLines;
        Totals.FlatClasses += Stats.FlatClasses;
        Totals.NestedClasses += Stats.NestedClasses;
        Totals.Interfaces += Stats.Interfaces;
        Totals.Enums += Stats.Enums;
        Totals.Structs += Stats.Structs;
        Totals.Records += Stats.Records;
        Totals.TotalFunctions += Stats.TotalFunctions;
        Totals.MethodDetails.AddRange(Stats.MethodDetails);
        Totals.FuncPub += Stats.FuncPub;
        Totals.FuncPubStat += Stats.FuncPubStat;
        Totals.FuncPriv += Stats.FuncPriv;
        Totals.FuncPrivStat += Stats.FuncPrivStat;
        Totals.FuncProt += Stats.FuncProt;
        Totals.FuncProtStat += Stats.FuncProtStat;
        Totals.FuncInt += Stats.FuncInt;
        Totals.FuncIntStat += Stats.FuncIntStat;
        Totals.MaxNestingLevel = Math.Max(Totals.MaxNestingLevel, Stats.MaxNestingLevel);
        Totals.MaxCyclomaticComplexity = Math.Max(Totals.MaxCyclomaticComplexity, Stats.MaxCyclomaticComplexity);
        Totals.MaxParameters = Math.Max(Totals.MaxParameters, Stats.MaxParameters);
    }

    private static void AddReviewCandidates(List<string> Alerts, string RelativePath, FileStats Stats) {
        foreach (MethodStats Method in Stats.MethodDetails.Where(Method => Method.Complexity > 15)) {
            string Kind = Method.IsDispatchOnly ? "DISPATCH" : "COMPLEXITY";
            string Nested = Method.NestedCallableDecisions > 0
                ? $", Nested callable decisions: {Method.NestedCallableDecisions}, Direct complexity: {Method.DirectComplexity}"
                : "";
            Alerts.Add($"[{Kind}] {RelativePath}:{Method.Line} {Method.Name} (Complexity: {Method.Complexity}, Switch cases: {Method.DispatchCases}{Nested})");
        }
        if (Stats.MaxNestingLevel > 5) {
            Alerts.Add($"[DEEP NESTING] {RelativePath} (Block Depth: {Stats.MaxNestingLevel})");
        }
        if (Stats.TotalLines > 600 && Stats.TotalFunctions > 0) {
            Alerts.Add($"[LARGE IMPLEMENTATION] {RelativePath} (Lines: {Stats.TotalLines})");
        }
    }

    private static void CountProjectFile(ProjectInfo? Project, FileStats Stats) {
        if (Project is null) {
            return;
        }
        Project.Loc += Stats.TotalLines;
        Project.CodeLines += Stats.CodeLines;
        Project.CommentLines += Stats.CommentLines;
        Project.BlankLines += Stats.BlankLines;
        Project.Files++;
    }


    static void AddToTree(FileSystemNode root, string relPath, FileStats stats) {
        var parts = relPath.Split(Path.DirectorySeparatorChar);
        var current = root;
        for (int i = 0; i < parts.Length - 1; i++) {
            if (!current.Children.ContainsKey(parts[i])) current.Children[parts[i]] = new FileSystemNode();
            current = current.Children[parts[i]];
        }
        current.Children[parts.Last()] = new FileSystemNode { IsDir = false, Stats = stats };
    }

    private static void PrintProjectGraph(List<ProjectInfo> Projects) {
        Console.WriteLine(new string('=', 105));
        Console.WriteLine(" 📦 SUBPROJECT ARCHITECTURE & DEPENDENCY GRAPH");
        Console.WriteLine(new string('=', 105));
        if (Projects.Count == 0) {
            Console.WriteLine("No .csproj files found.\n");
            return;
        }

        foreach (ProjectInfo Project in Projects.OrderBy(Project => Project.Name, StringComparer.Ordinal)) {
            Console.WriteLine($" {Project.Name} ({Project.Files} files, {Project.Loc} lines)");
            Console.WriteLine($"   Lines: Code: {Project.CodeLines} | Empty: {Project.BlankLines} | Comment: {Project.CommentLines}");
            if (Project.Refs.Count > 0) {
                for (int Index = 0; Index < Project.Refs.Count; Index++) {
                    Console.WriteLine($"   {(Index == Project.Refs.Count - 1 ? "└─" : "├─")} Depends on: {Project.Refs[Index]}");
                }
            } else {
                Console.WriteLine("   └─ No project references listed.");
            }
            Console.WriteLine();
        }
    }

    static void PrintTreeNode(string name, FileSystemNode node, string prefix = "", bool isLastDir = true, bool isRoot = false) {
        if (isRoot) { Console.WriteLine($"📁 {name}"); prefix = ""; }
        else {
            Console.WriteLine($"{prefix}{(isLastDir ? "\\---" : "+---")}{name}");
            prefix += isLastDir ? "    " : "|   ";
        }

        if (node.IsDir) {
            var files = node.Children.Where(kv => !kv.Value.IsDir).OrderBy(kv => kv.Key).ToList();
            var dirs = node.Children.Where(kv => kv.Value.IsDir).OrderBy(kv => kv.Key).ToList();

            foreach (var f in files) {
                Console.WriteLine($"{prefix}{f.Key}");
                var stats = f.Value.Stats!;
                string ind = prefix + "    ";
                float avgComp = stats.TotalFunctions > 0 ? (float)stats.TotalComplexity / stats.TotalFunctions : 1f;

                Console.WriteLine($"{ind}├─ Lines: Total: {stats.TotalLines} | Code: {stats.CodeLines} | Empty: {stats.BlankLines} | Comment: {stats.CommentLines}");
                Console.WriteLine($"{ind}├─ Types: Cls: {stats.FlatClasses} Flat, {stats.NestedClasses} Nested | Int: {stats.Interfaces} | Enum: {stats.Enums}");
                Console.WriteLine($"{ind}├─ Funcs: {stats.TotalFunctions} (Pub: {stats.FuncPub}+{stats.FuncPubStat}S, Priv: {stats.FuncPriv}+{stats.FuncPrivStat}S, Prot: {stats.FuncProt}+{stats.FuncProtStat}S, Int: {stats.FuncInt}+{stats.FuncIntStat}S)");
                Console.WriteLine($"{ind}├─ Vars:  {stats.TotalVariables} (Pub: {stats.VarsPub}, Priv: {stats.VarsPriv}, Stat: {stats.VarsStat})");
                Console.WriteLine($"{ind}└─ Evals: Max Nesting: {stats.MaxNestingLevel} | Max/Avg Complexity: {stats.MaxCyclomaticComplexity}/{avgComp:F1} | Max Params: {stats.MaxParameters}\n{prefix}");
            }

            for (int i = 0; i < dirs.Count; i++) {
                PrintTreeNode(dirs[i].Key, dirs[i].Value, prefix, i == dirs.Count - 1);
            }
        }
    }

    private static FileStats AnalyzeSingleFile(string FilePath) {
        SyntaxTree Tree = CSharpSyntaxTree.ParseText(File.ReadAllText(FilePath), path: FilePath);
        MetricWalker Walker = new();
        Walker.Visit((CompilationUnitSyntax)Tree.GetRoot());
        SourceLineMetrics.Populate(Tree, Walker.Stats);
        return Walker.Stats;
    }

    static void PrintSummary(FileStats stats, Dictionary<string, int> classReg, Dictionary<string, (int Classes, int Lines)> fileCounts, List<string> alerts) {
        Console.WriteLine(new string('=', 105));
        Console.WriteLine(" 📊 GLOBAL CODEBASE SUMMARY");
        Console.WriteLine(new string('=', 105));
        Console.WriteLine($"C# Files Scanned:   {fileCounts.Count}");
        Console.WriteLine($"Total Lines:        {stats.TotalLines}");
        Console.WriteLine($"Code Lines:         {stats.CodeLines}");
        Console.WriteLine($"Empty Lines:        {stats.BlankLines}");
        Console.WriteLine($"Comment Lines:      {stats.CommentLines}");
        Console.WriteLine($"Type declarations:  {stats.FlatClasses} Top-level Classes, {stats.NestedClasses} Nested Classes (partials counted per declaration)");
        Console.WriteLine($"                    {stats.Interfaces} Interfaces, {stats.Enums} Enums, {stats.Structs} Structs, {stats.Records} Records");

        int statTot = stats.FuncPubStat + stats.FuncPrivStat + stats.FuncProtStat + stats.FuncIntStat;
        Console.WriteLine($"Declared Methods:   {stats.TotalFunctions} (Stat: {statTot}; excludes constructors, accessors, local functions and lambdas)");
        Console.WriteLine($"                    Public:    {stats.FuncPub + stats.FuncPubStat,-5} ({stats.FuncPub} Inst, {stats.FuncPubStat} Stat)");
        Console.WriteLine($"                    Private:   {stats.FuncPriv + stats.FuncPrivStat,-5} ({stats.FuncPriv} Inst, {stats.FuncPrivStat} Stat)");
        Console.WriteLine($"                    Protected: {stats.FuncProt + stats.FuncProtStat,-5} ({stats.FuncProt} Inst, {stats.FuncProtStat} Stat)");
        Console.WriteLine($"                    Internal:  {stats.FuncInt + stats.FuncIntStat,-5} ({stats.FuncInt} Inst, {stats.FuncIntStat} Stat)");

        Console.WriteLine(new string('-', 105));
        Console.WriteLine(" 🚀 SYNTAX METRICS (Highest recorded values across scanned source)");
        Console.WriteLine(new string('-', 105));
        Console.WriteLine($"Deepest Block Level:         {stats.MaxNestingLevel} (includes method, try, lambda and standalone blocks)");
        Console.WriteLine($"Max Syntax Complexity:       {stats.MaxCyclomaticComplexity} (includes switch labels and nested callable decisions)");
        int NonDispatchMax = stats.MethodDetails.Where(Method => !Method.IsDispatchOnly).Select(Method => Method.Complexity).DefaultIfEmpty(0).Max();
        Console.WriteLine($"Max Outside Pure Dispatch:   {NonDispatchMax}");
        Console.WriteLine($"Largest Method Param Count: {stats.MaxParameters}");

        Console.WriteLine(new string('-', 105));
        Console.WriteLine(" 🏆 TOP 10 LARGEST CLASSES (Combined Partial Across Files)");
        Console.WriteLine(new string('-', 105));
        foreach (var kvp in classReg.OrderByDescending(k => k.Value).Take(10).Select((v, i) => new { v, i })) {
            Console.WriteLine($"{kvp.i + 1,2}. {kvp.v.Key,-65} {kvp.v.Value,6} lines");
        }

        Console.WriteLine(new string('-', 105));
        Console.WriteLine(" 📁 FILES WITH THE MOST CLASSES");
        Console.WriteLine(new string('-', 105));
        foreach (var kvp in fileCounts.OrderByDescending(k => k.Value.Classes).Take(5).Select((v, i) => new { v, i })) {
            Console.WriteLine($"{kvp.i + 1,2}. {kvp.v.Key,-65} {kvp.v.Value.Classes,3} classes ({kvp.v.Value.Lines} lines)");
        }

        Console.WriteLine(new string('-', 105));
        Console.WriteLine(" ⚠️ REVIEW CANDIDATES (Threshold heuristics; not confirmed defects)");
        Console.WriteLine(new string('-', 105));
        if (alerts.Count > 0) foreach (var a in alerts.OrderBy(a => a)) Console.WriteLine($"  * {a}");
        else Console.WriteLine("  * No configured thresholds exceeded; correctness and runtime safety are not assessed.");
        Console.WriteLine("Scope: source files only; project ownership uses nearest directory, not evaluated MSBuild Compile items.");
        Console.WriteLine("Counts exclude generated file names, ignored directories and linked entries. Class sizes include comments and nested types.");
        Console.WriteLine(new string('=', 105) + "\n");
    }

    #endregion

    #region Deep Function Analysis

    private static void RunFunctionAnalysis(string TargetDirectory, SourceScope Scope) {
        Console.WriteLine($"\n🔍 Estimating method references and visibility for: {TargetDirectory}\n");
        Console.WriteLine("Building memory compilation... (This may take a moment to parse the syntax trees)");

        var trees = Scope.SourceFiles.Select(FilePath => CSharpSyntaxTree.ParseText(File.ReadAllText(FilePath), path: FilePath)).ToList();

        // Include basic standard libs to prevent completely broken semantic models
        var references = new[] {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Console).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location)
        };

        var compilation = CSharpCompilation.Create("FuncAnalysisComp", trees, references);
        var methods = new Dictionary<IMethodSymbol, MethodUsageInfo>(SymbolEqualityComparer.Default);

        // Pass 1: Catalog all defined methods
        foreach (var tree in trees) {
            var model = compilation.GetSemanticModel(tree);
            var walker = new MethodDeclarationWalker(model, methods);
            walker.Visit(tree.GetCompilationUnitRoot());
        }

        // Pass 2: Tally all references & callers
        foreach (var tree in trees) {
            var model = compilation.GetSemanticModel(tree);
            var walker = new MethodReferenceWalker(model, methods, Scope);
            walker.Visit(tree.GetCompilationUnitRoot());
        }

        // Pass 3: Propagate reference counts and callers from Interfaces/Base classes to Implementations
        foreach (var methodInfo in methods.Values) {
            var symbol = methodInfo.Symbol;

            // 1. Inherit from Overrides
            var currentBase = symbol.OverriddenMethod;
            while (currentBase != null) {
                if (methods.TryGetValue(currentBase.OriginalDefinition, out var baseUsage)) {
                    methodInfo.ReferenceCount += baseUsage.ReferenceCount;
                    methodInfo.CallerProjects.UnionWith(baseUsage.CallerProjects);
                    methodInfo.CallerTypes.UnionWith(baseUsage.CallerTypes);
                }
                currentBase = currentBase.OverriddenMethod;
            }

            // 2. Inherit from Interfaces
            var containingType = symbol.ContainingType;
            if (containingType != null) {
                foreach (var iface in containingType.AllInterfaces) {
                    foreach (var member in iface.GetMembers().OfType<IMethodSymbol>()) {
                        var impl = containingType.FindImplementationForInterfaceMember(member);
                        if (SymbolEqualityComparer.Default.Equals(impl, symbol)) {
                            if (methods.TryGetValue(member.OriginalDefinition, out var ifaceUsage)) {
                                methodInfo.ReferenceCount += ifaceUsage.ReferenceCount;
                                methodInfo.CallerProjects.UnionWith(ifaceUsage.CallerProjects);
                                methodInfo.CallerTypes.UnionWith(ifaceUsage.CallerTypes);
                            }
                        }
                    }
                }
            }
        }

        var groupedMethods = methods.Values
            .GroupBy(m => m.Symbol.ContainingType?.ToDisplayString() ?? "Global")
            .OrderBy(g => g.Key);

        Console.WriteLine(new string('=', 115));
        Console.WriteLine(" 🔬 FUNCTION LEVEL ANALYSIS & OPTIMIZATIONS");
        Console.WriteLine(new string('=', 115));

        int unusedCount = 0;
        int overExposedCount = 0;

        foreach (var group in groupedMethods) {
            bool classPrinted = false;

            foreach (var info in group.OrderBy(x => x.Symbol.Name)) {
                string current = GetCurrentAccess(info.Symbol);
                string suggested = GetSuggestedAccess(info, Scope);

                bool isUnused = suggested == "Unused";
                bool canDowngrade = !isUnused && suggested != "Keep" && AccessScore(suggested) < AccessScore(current);

                if (isUnused) unusedCount++;
                if (canDowngrade) overExposedCount++;

                if (!classPrinted) {
                    Console.WriteLine($"\n 📦 {group.Key}");
                    classPrinted = true;
                }

                string alert = isUnused ? "[UNUSED]" : (canDowngrade ? $"[DOWNGRADE TO {suggested.ToUpper()}]" : "[OK]");
                string paddedName = info.Symbol.Name.PadRight(35);
                if (paddedName.Length > 35) paddedName = paddedName.Substring(0, 32) + "...";

                Console.ForegroundColor = isUnused ? ConsoleColor.Red : (canDowngrade ? ConsoleColor.Yellow : ConsoleColor.DarkGray);
                Console.WriteLine($"    ├─ {current,-10} {paddedName} | Refs: {info.ReferenceCount,-4} | {alert}");
                Console.ResetColor();
            }
        }

        Console.WriteLine(new string('=', 115));
        Console.WriteLine($" Total Functions Scanned: {methods.Count}");
        Console.WriteLine($" Potential Unused Methods:{unusedCount, 5}");
        Console.WriteLine($" Over-exposed Methods:    {overExposedCount, 5}");
        Console.WriteLine(new string('=', 115));
        Console.WriteLine("* Method references are estimated from scanned source with basic runtime references. Package references, MSBuild settings and external callers can affect results.");
        Console.WriteLine("* Methods reported as unused may be reflection targets, API endpoints, or framework callbacks.\n");
    }

    static string GetCurrentAccess(IMethodSymbol symbol) {
        return symbol.DeclaredAccessibility switch {
            Accessibility.Public => "public",
            Accessibility.Internal => "internal",
            Accessibility.Protected => "protected",
            Accessibility.Private => "private",
            Accessibility.ProtectedAndInternal => "private protected",
            Accessibility.ProtectedOrInternal => "protected internal",
            _ => "private"
        };
    }

    static int AccessScore(string access) {
        return access switch {
            "public" => 5,
            "protected internal" => 4,
            "internal" => 3,
            "protected" => 2,
            "private protected" => 2,
            "private" => 1,
            _ => 0
        };
    }

    static string GetSuggestedAccess(MethodUsageInfo info, SourceScope Scope) {
        string name = info.Symbol.Name;
        // Ignore standard engine/framework callbacks that shouldn't be constrained
        if (name is "Main" or "Awake" or "Start" or "Update" or "LateUpdate" or "FixedUpdate" or "OnEnable" or "OnDisable" or "OnDestroy" or "init")
            return "Keep";

        // Contracts and Overrides cannot have their access modifiers changed without breaking compilation
        if (info.Symbol.IsOverride || info.Symbol.IsVirtual || info.Symbol.IsAbstract) return "Keep";
        if (info.Symbol.ExplicitInterfaceImplementations.Any()) return "Keep";

        var containingType = info.Symbol.ContainingType;
        if (containingType != null) {
            foreach (var iface in containingType.AllInterfaces) {
                foreach (var member in iface.GetMembers().OfType<IMethodSymbol>()) {
                    var impl = containingType.FindImplementationForInterfaceMember(member);
                    if (SymbolEqualityComparer.Default.Equals(impl, info.Symbol)) return "Keep";
                }
            }
        }

        // --- SUPPRESSION CHECK ---
        bool isUnusedSuppressed = HasSuppression(info.Symbol, "Unused");
        bool isVisibilitySuppressed = HasSuppression(info.Symbol, "CanBePrivate") || HasSuppression(info.Symbol, "CanBeInternal") || HasSuppression(info.Symbol, "CanBeProtected");

        // Now that we know it's not bound by a strict compiler contract, we can check if it's unused
        if (info.ReferenceCount == 0 && !isUnusedSuppressed) return "Unused";
        if (info.ReferenceCount == 0 && isUnusedSuppressed) return "Keep";

        // If the method has a visibility suppression, we abort any downgrades.
        if (isVisibilitySuppressed) return "Keep";

        // --- PROJECT BOUNDARY CROSS-CHECK ---
        string methodFile = info.Symbol.Locations.FirstOrDefault()?.SourceTree?.FilePath ?? "";
        var methodProj = Scope.GetOwningProject(methodFile);
        string methodProjName = methodProj?.Name ?? "UnknownProject";

        // If called from outside its own .csproj directory, keep it whatever it is!
        if (info.CallerProjects.Count > 0 && !info.CallerProjects.All(p => p == methodProjName))
            return "Keep";

        // Only accessible in the same class
        if (info.CallerTypes.Count > 0 && info.CallerTypes.All(t => SymbolEqualityComparer.Default.Equals(t, containingType)))
            return "private";

        // Only accessed from derivations
        if (info.CallerTypes.Count > 0 && info.CallerTypes.All(t => DerivesFrom(t, containingType)))
            return "protected";

        // It is accessed globally but entirely inside its native .csproj
        return "internal";
    }

    static bool HasSuppression(ISymbol symbol, string keyword) {
        var current = symbol;
        while (current != null) {
            foreach (var attr in current.GetAttributes()) {
                if (attr.AttributeClass?.Name == "SuppressMessageAttribute" || attr.AttributeClass?.Name == "SuppressMessage") {
                    foreach (var arg in attr.ConstructorArguments) {
                        if (arg.Value is string s && s.Contains(keyword, StringComparison.OrdinalIgnoreCase)) {
                            return true;
                        }
                    }
                }
            }
            // Propagate checks upwards so class-level suppressions apply to their members
            current = current.ContainingType;
        }
        return false;
    }

    static bool DerivesFrom(ITypeSymbol? type, ITypeSymbol? baseType) {
        if (baseType == null) return false;
        
        var current = type?.BaseType;
        while (current != null) {
            if (SymbolEqualityComparer.Default.Equals(current, baseType)) return true;
            current = current.BaseType;
        }
        return false;
    }

    #endregion
}

#region Semantic Walker Classes

public class MethodUsageInfo {
    public IMethodSymbol Symbol { get; set; } = null!;
    public int ReferenceCount { get; set; }
    public HashSet<ITypeSymbol> CallerTypes { get; } = new(SymbolEqualityComparer.Default);
    public HashSet<string> CallerProjects { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public class MethodDeclarationWalker : CSharpSyntaxWalker {
    private readonly SemanticModel _model;
    private readonly Dictionary<IMethodSymbol, MethodUsageInfo> _methods;

    public MethodDeclarationWalker(SemanticModel model, Dictionary<IMethodSymbol, MethodUsageInfo> methods) {
        _model = model;
        _methods = methods;
    }

    public override void VisitMethodDeclaration(MethodDeclarationSyntax node) {
        if (_model.GetDeclaredSymbol(node) is IMethodSymbol symbol) {
            _methods[symbol] = new MethodUsageInfo { Symbol = symbol };
        }
        base.VisitMethodDeclaration(node);
    }
}

internal sealed class MethodReferenceWalker : CSharpSyntaxWalker {
    private readonly SemanticModel _model;
    private readonly Dictionary<IMethodSymbol, MethodUsageInfo> _methods;
    private readonly SourceScope Scope;

    public MethodReferenceWalker(SemanticModel model, Dictionary<IMethodSymbol, MethodUsageInfo> methods, SourceScope Scope) {
        _model = model;
        _methods = methods;
        this.Scope = Scope;
    }

    public override void VisitIdentifierName(IdentifierNameSyntax node) {
        CheckSymbol(node);
        base.VisitIdentifierName(node);
    }

    public override void VisitGenericName(GenericNameSyntax node) {
        CheckSymbol(node);
        base.VisitGenericName(node);
    }

    private void CheckSymbol(SimpleNameSyntax node) {
        var info = _model.GetSymbolInfo(node);
        var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();

        if (symbol is IMethodSymbol methodSymbol) {
            methodSymbol = methodSymbol.OriginalDefinition;

            if (_methods.TryGetValue(methodSymbol, out var usage)) {
                usage.ReferenceCount++;

                var caller = _model.GetEnclosingSymbol(node.SpanStart);
                if (caller != null) {
                    if (caller.ContainingType != null) usage.CallerTypes.Add(caller.ContainingType);
                }

                // Locate the calling file and cross-reference its .csproj ownership
                var callerFile = node.SyntaxTree.FilePath;
                if (!string.IsNullOrEmpty(callerFile)) {
                    var callerProj = Scope.GetOwningProject(callerFile);
                    if (callerProj != null) usage.CallerProjects.Add(callerProj.Name);
                }
            }
        }
    }
}

#endregion
