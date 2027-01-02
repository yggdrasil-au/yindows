# Agent Guidance

## Build and Validation

Build the project from the repository root with:

```pwsh
cosmos build
```

Run architecture boundary checks and unit tests:

```pwsh
pwsh -NoProfile -ExecutionPolicy Bypass -File .\tools\VerifyArchitecture.ps1
dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore
```

### Required Code Quality Scan (`CodebaseAnalyzer`)

Run `CodebaseAnalyzer` (`A:\RemakeEngine\Main\CodebaseAnalyzer\CodebaseAnalyzer.csproj`) **before and after every C# change** to track complexity, nesting depth, file size, parameter counts, and method visibility/usage:

```pwsh
dotnet run --project A:\RemakeEngine\Main\CodebaseAnalyzer\CodebaseAnalyzer.csproj -- .\src --summary
dotnet run --project A:\RemakeEngine\Main\CodebaseAnalyzer\CodebaseAnalyzer.csproj -- .\src\<AffectedArea> --summary
dotnet run --project A:\RemakeEngine\Main\CodebaseAnalyzer\CodebaseAnalyzer.csproj -- .\src\<AffectedArea> --functions
```

- Capture a baseline before editing, then re-run with the same path and flags after editing.
- Fix avoidable new or worsened findings (`complexity > 15` outside pure dispatch, `block depth > 5`, implementation files `> 600` physical lines, excessive parameter counts, unused or over-exposed methods).
- In your handoff, explain any justified trade-offs or scanner false positives (such as cross-folder callers reported as `[UNUSED]` in a single-subdirectory `--functions` run).
- See [Docs/src/specs/code-quality-analysis.md](Docs/src/specs/code-quality-analysis.md) for threshold guidance, baseline findings, and the refactoring backlog.

See [CONTRIBUTING.md](CONTRIBUTING.md) for validation and disk-safety guidance.

## Project References

- Follow the C# conventions in [Style.md](Style.md).
- Use [cli.md](cli.md) as the reference for local CLI tools, tool discovery, build and run commands, and the kernel shell.
- Consult [Cosmos-References.md](Cosmos-References.md) for Cosmos Gen 3 guides and APIs when implementing features. Follow the kernel project layout guidance to avoid compilation problems and warnings.


## reference code

### reactos reference code

.ignore\reactos2

### Windows NT XP SP1 reference code

.ignore\Windows-NT-XP-SP1

### WSL reference code

.ignore\WSL
