# CodebaseAnalyzer

CodebaseAnalyzer reports C# source metrics for an engine project, a game tool, or any other source directory. Run it with the .NET 10 SDK from the Remake Engine root. Pass a relative or absolute directory path and quote paths containing spaces. The target requires no build or package restore.

```pwsh
dotnet run --project CodebaseAnalyzer -- EngineNet --summary
dotnet run --project CodebaseAnalyzer -- "EngineApps/Games/TheSimpsonsGame-PS3/reversing/fileviewer" --summary
dotnet run --project CodebaseAnalyzer -- EngineNetTest
dotnet run --project CodebaseAnalyzer -- CodebaseAnalyzer --functions
dotnet run --project CodebaseAnalyzer -- --help
```

The default report includes a project dependency graph, per-file metrics, aggregate metrics, and review candidates. `--summary` keeps the aggregate metrics and review candidates. `--functions` (`-f`) estimates method usage and visibility from the scanned source and basic .NET runtime references. Review suggestions against package dependencies, reflection, framework callbacks, and callers outside the target.

Discovery walks the selected directory recursively. It skips linked entries, `bin`, `obj`, `.build`, `EngineBuild`, `.git`, `.idea`, `.vs`, `.vscode`, `.history`, `.backup`, and files ending in `.Designer.cs`, `.g.cs`, `.g.i.cs`, or `.generated.cs`. Project ownership is estimated from the nearest `.csproj` directory. The graph reads project references from project XML without evaluating MSBuild properties, conditions, or compile items. Syntax metrics use Roslyn's default preprocessor settings.

Exit code `0` means the report or help was produced. Exit code `1` means the directory could not be scanned or contained no eligible C# files. Exit code `2` means the arguments were invalid. Review candidates are advisory and leave the exit code at `0`.

## Before and after a C# change

1. Run `--summary` for each affected codebase before editing. Record an empty baseline if you are creating a new codebase.
2. Rerun with the same directories and options after editing. Compare findings in the changed files and methods.
3. Fix avoidable new or worsened findings. In the handoff, explain any false positives, misleading metrics, or complexity or other trade-offs required for correct behavior.

The report flags declared methods above syntax complexity 15, files above block depth 5, and implementation files above 600 physical lines. Pure switch dispatch is labeled separately because a long case table can have a high branch count with straightforward control flow. Use the reports alongside builds, tests, and review of the changed code.
