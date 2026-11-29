using CodebaseAnalyzer;
using Microsoft.CodeAnalysis.CSharp;

namespace EngineNetTest;

/// <summary>Checks analyzer classifications and the source scope used by its CLI reports.</summary>
[TestClass]
public sealed class CodebaseAnalyzerTests {
    /// <summary>Implicit interface members are public, while explicit private methods and class defaults remain private.</summary>
    [TestMethod]
    public void Metrics_ClassifyImplicitInterfaceAccessibility() {
        FileStats Stats = Analyze("""
            interface IReader {
                void Read();
                static abstract void Open();
                private void Helper() { }
                string Name { get; }
            }
            class Reader { void Hidden() { } }
            """);

        Assert.AreEqual(1, Stats.FuncPub);
        Assert.AreEqual(1, Stats.FuncPubStat);
        Assert.AreEqual(2, Stats.FuncPriv);
        Assert.AreEqual(1, Stats.VarsPub);
        Assert.AreEqual(0, Stats.VarsPriv);
    }

    /// <summary>A dispatch switch keeps its raw complexity and is distinguished from branching inside a case.</summary>
    [TestMethod]
    public void Metrics_DistinguishDispatchFromControlFlow() {
        FileStats Stats = Analyze("""
            class Factory {
                int Dispatch(int Value) { switch (Value) { case 1: return 10; case 2: return 20; default: return 0; } }
                int Branch(int Value) { switch (Value) { case 1: if (Value > 0) { return 10; } break; } return 0; }
            }
            """);

        MethodStats Dispatch = Stats.MethodDetails.Single(Method => Method.Name == "Factory.Dispatch");
        MethodStats Branch = Stats.MethodDetails.Single(Method => Method.Name == "Factory.Branch");
        Assert.AreEqual(3, Dispatch.Complexity);
        Assert.AreEqual(2, Dispatch.DispatchCases);
        Assert.IsTrue(Dispatch.IsDispatchOnly);
        Assert.AreEqual(3, Branch.Complexity);
        Assert.IsFalse(Branch.IsDispatchOnly);
        Assert.AreEqual(2, Dispatch.Line);
    }

    /// <summary>Switch expressions and guarded patterns contribute to modern C# complexity.</summary>
    [TestMethod]
    public void Metrics_CountSwitchExpressionArmsAndGuards() {
        FileStats Stats = Analyze("""
            class Factory {
                int Dispatch(int Value) => Value switch { 1 => 10, 2 => 20, _ => 0 };
                int Guard(int Value) => Value switch { > 0 when Value < 10 => 1, _ => 0 };
            }
            """);

        Assert.AreEqual(3, Stats.MethodDetails[0].Complexity);
        Assert.IsTrue(Stats.MethodDetails[0].IsDispatchOnly);
        Assert.AreEqual(3, Stats.MethodDetails[1].Complexity);
        Assert.IsFalse(Stats.MethodDetails[1].IsDispatchOnly);
    }

    /// <summary>Type names include their containing type, avoiding collisions in combined partial-class totals.</summary>
    [TestMethod]
    public void Metrics_RetainContainingTypesInClassNames() {
        FileStats Stats = Analyze("namespace Test { struct Owner { class Nested { } } class Other { class Nested { } } }");

        Assert.AreEqual(2, Stats.NestedClasses);
        Assert.Contains("Test.Owner.Nested", Stats.ClassDetails.Select(Detail => Detail.Name).ToArray());
        Assert.Contains("Test.Other.Nested", Stats.ClassDetails.Select(Detail => Detail.Name).ToArray());
    }

    /// <summary>Absolute game tool paths use the same source scope in project discovery and both metrics reports.</summary>
    [TestMethod]
    [DoNotParallelize]
    public void Cli_ScansProjectsUnderAbsoluteGamePathAndSkipsGeneratedFiles() {
        DirectoryInfo Fixture = Directory.CreateTempSubdirectory("codebase-analyzer-");
        TextWriter OriginalOutput = Console.Out;
        using StringWriter Output = new();
        try {
            DirectoryInfo Target = Fixture.CreateSubdirectory(Path.Combine("EngineApps", "Games", "Example Viewer"));
            DirectoryInfo Library = Target.CreateSubdirectory("Library");
            DirectoryInfo Build = Target.CreateSubdirectory(Path.Combine(".build", "obj"));
            File.WriteAllText(Path.Combine(Target.FullName, "Viewer.csproj"), """
                <Project><ItemGroup><ProjectReference Include='Library\Library.csproj' /></ItemGroup></Project>
                """);
            File.WriteAllText(Path.Combine(Library.FullName, "Library.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(Build.FullName, "Ignored.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(Target.FullName, "Viewer.cs"), "class Viewer { void Show() { } }");
            File.WriteAllText(Path.Combine(Library.FullName, "Reader.cs"), "class Reader { }");
            File.WriteAllText(Path.Combine(Build.FullName, "Ignored.cs"), "class Ignored { }");
            File.WriteAllText(Path.Combine(Target.FullName, "Generated.G.CS"), "class Generated { }");

            Console.SetOut(Output);
            Assert.AreEqual(0, CodebaseAnalyzer.Program.Main([Target.FullName]));
            string Report = Output.ToString();
            StringAssert.Contains(Report, "Viewer (1 files, 1 lines)");
            StringAssert.Contains(Report, "Library (1 files, 1 lines)");
            StringAssert.Contains(Report, "Depends on: Library");
            StringAssert.Contains(Report, "C# Files Scanned:   2");
            Assert.DoesNotContain("Ignored", Report);

            Output.GetStringBuilder().Clear();
            Assert.AreEqual(0, CodebaseAnalyzer.Program.Main(["--summary", Target.FullName]));
            Report = Output.ToString();
            StringAssert.Contains(Report, "C# Files Scanned:   2");
            StringAssert.Contains(Report, "REVIEW CANDIDATES");
            Assert.DoesNotContain("FILE SYSTEM TREE", Report);
            Assert.DoesNotContain("DEPENDENCY GRAPH", Report);
        } finally {
            Console.SetOut(OriginalOutput);
            Fixture.Delete(recursive: true);
        }
    }

    private static FileStats Analyze(string Source) {
        MetricWalker Walker = new();
        Walker.Visit(CSharpSyntaxTree.ParseText(Source).GetCompilationUnitRoot());
        return Walker.Stats;
    }
}
