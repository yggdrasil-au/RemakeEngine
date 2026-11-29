# AGENTS.md

## Agent Instructions Hierarchy
When working on tasks, agents should check for and follow specialized AGENTS.md files in project subfolders:
- Workspace-wide guidance for the `A:\` drive lives in `A:\GlobalDocs\AGENTS.md`; repository-local `AGENTS.md` files (this file and `EngineApps/Games/*/AGENTS.md`) take precedence for `RemakeEngine`-specific rules
- Check `EngineApps/Games/*/AGENTS.md` for game module-specific guidelines
- Game and tool module instructions override general engine instructions when applicable
- Always read the most specific AGENTS.md for the context you're working in

## Root Projects at A:\
`A:\RemakeEngine\Main` resides within the broader `A:\` multi-project workspace, indexed by `A:\GlobalDocs` ([A:\GlobalDocs\AGENTS.md](file:///A:/GlobalDocs/AGENTS.md), [A:\GlobalDocs\README.md](file:///A:/GlobalDocs/README.md), [A:\GlobalDocs\docs\architecture-map.md](file:///A:/GlobalDocs/docs/architecture-map.md), and [A:\GlobalDocs\docs\cross-project-dependencies.md](file:///A:/GlobalDocs/docs/cross-project-dependencies.md)).

- **Sibling `RemakeEngine` directories (`A:\RemakeEngine`):**
  - `A:\RemakeEngine\Extension` — old Custom LuaLS/MoonSharp VS Code extension fork.
  - `A:\RemakeEngine\old` — Archived legacy prototypes and snapshots.
- **Directly related root projects at `A:\`:**
  - `A:\BetterHexEditor` — Native Rust hex editor and TOML/Rhai `.dat` binary format parser (e.g., `formats/param_sfo.dat`, tested against PS3 `PARAM.SFO` files in `RemakeEngine`).
  - `A:\WebDev` — Multi-site Deno/Astro/.NET workspace including `GitCloud` / `GitCloud-Api` (`GET /api/modules` verified module registry for `RemakeEngine`).
  - `A:\BetterVscode` — Houses `BetterGitNet` (owner of the `.betterGit/` metadata contract used across `A:\` repos) and custom VS Code extensions.
- **Other root projects at `A:\`** (see `A:\GlobalDocs` for the full catalog):
  - `.NET`/Avalonia desktop apps: `A:\FileExplorer` (templated from `EngineNet`), `A:\NetState` (with external build cache in `A:\workspace`), `A:\environment-manager`, `A:\SwannBetterCloud`.
  - Additional projects/repositories: `A:\ReactOs`, `A:\WebScraper`, `A:\AI-Chat`, `A:\atom-simulation`, `A:\esp32-S3`, `A:\TechStack`, `A:\uMatrix`.
- **Scope and performance:** Avoid unbounded recursive walks or unscoped searches across `A:\` or `A:\RemakeEngine` (use targeted paths or `A:\GlobalDocs` telemetry/docs instead), and defer to each project's own local `AGENTS.md` / `agents.md` before working in another root project.

## Setup
- Build: `dotnet build RemakeEngine.slnx`

## Use Exact Code style
always prefer PascalCase
always check the [Style.md](Style.md), at all times when writing or modifying C# code.

## Required C# quality checks

Before modifying any C# codebase, run CodebaseAnalyzer from the Remake Engine root against each affected codebase. Run it again after changes with the same target directories and options.

```pwsh
dotnet run --project CodebaseAnalyzer -- "<source-directory>" --summary
```

Compare the reports and fix avoidable new or worsened findings in the changed code. Explain retained findings when the analyzer is wrong or misleading, or when complexity or another trade-off is required for the code to work correctly. Report the comparison and any exceptions in the handoff. For a new codebase, run the same command before editing and record the empty baseline. See the [CodebaseAnalyzer guide](CodebaseAnalyzer/README.md).

## CONTRIBUTING
See [CONTRIBUTING.md](CONTRIBUTING.md) for contribution guidelines and workflows.
when writing code, always add documentation and update existing relevant comments and documentation.

# Lua in Remake Engine C#
when exposing new lua globals/globally accessible components, update the lua 'EngineApps\api_definitions\api_definitions.lua' file at the root of the project to include the new components for vs code intellisense and documentation purposes, and also update the lua 'EngineApps\Games\demo\scripts\lua_feature_demo.lua' script in the demo game module to demonstrate the new features.
allways include ---@* annotations for vs code intellisense and documentation purposes, always indicate types of parameters and return values, and any imported modules or components.

# Schema Maintenance
Whenever changes are made to the engine's configuration parsing, metadata loading, or tool management in C# (e.g., in `OperationsLoader.cs`, `GameLauncher.cs`, or `SimpleToml.cs`), you MUST update the corresponding JSON schemas and documentation in [schemas/](schemas/).

Key files to keep in sync:
- [operations.schema.json](schemas/operations.schema.json) and [operations.toml.md](schemas/operations.toml.md) for operation structure.
- [config.schema.json](schemas/config.schema.json) for module configuration.
- [game.schema.json](schemas/game.schema.json) for game module manifests.
- [tools.schema.json](schemas/tools.schema.json) for tool requirement manifests.
- [cli-command.schema.md](schemas/cli-command.schema.md) for CLI command syntax and patterns.

Ensuring these remain up-to-date is critical for visual validation in IDEs and for module authors who rely on the documentation.

## main Readme
See [README.md](README.md) for an overview of the Remake Engine project.

# Dotnet
always use the latest .net 10 lts C# language features
when making changes to dotnet projects read the .csproj files to understand dependencies, project structure and dotnet configurations.


## submodules
sub modules are created manually, as the modules should usually be downloaded by the engine itself, but for development purposes, you can write this file.
.gitmodules

This is the main game module used to develop the engine, it is also a real project for creating a remake of The Simpsons Game 2007 from PS3.
```
[submodule "EngineApps/Games/TheSimpsonsGame-PS3"]
    path = EngineApps/Games/TheSimpsonsGame-PS3
    url = https://github.com/Superposition28/TheSimpsonsGame-PS3.git
```
This is the documentation repository for the Remake Engine.
```
[submodule "RemakeEngineDocs"
    path = RemakeEngineDocs
    url = https://github.com/yggdrasil-au/RemakeEngineDocs.git
```

Always test Engine functionality with the demo game module "demo" when making changes to the C# engine, using the cli direct operation execution commands
```pwsh
dotnet run -c Release --project EngineNet --framework net10.0 -- --game_module ".\EngineApps\Games\demo" --script_type lua --script "{{Game_Root}}/scripts/lua_feature_demo.lua" --args '["--module", "{{Game_Root}}", "--scratch", "{{Game_Root}}/TMP/lua-demo"]' --note "extended_demo_run"
```
or
```pwsh
dotnet run -c Debug --project EngineNet --framework net10.0 -- --game_module ".\EngineApps\Games\demo" --script_type lua --script "{{Game_Root}}/scripts/lua_feature_demo.lua" --args '["--module", "{{Game_Root}}", "--scratch", "{{Game_Root}}/TMP/lua-demo"]' --note "extended_demo_run"
```
when adding new new features, or changing existing features update the lua script to demonstrate the feature in the demo game module located at `{{Game_Root}}/scripts/lua_feature_demo.lua`

however when making changes to a lua script the user should test the changes manually, it is however possible to execute the lua scripts using the engine cli commands contructed based on the operations.toml for that game module

## Online research

Where necessary or helpful, agents should attempt to research complex goals online before wasting time on something that may already be available on the internet.
