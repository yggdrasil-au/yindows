# OS.PowerShell

Self-contained, Contracts-only PowerShell 7-compatible lexer, parser, AST, evaluator, pipeline runtime, and built-in cmdlets.

## Responsibilities
- Lex and parse PowerShell pipelines, scripts, variables, expressions, control flow, and cmdlet invocations.
- Execute commands, pipelines, aliases, and OS provider paths (`HKLM:\`, `C:\`) strictly against Layer-0 `Contracts` interfaces.
- Provide reusable interactive shell session state (`PowerShellSession`) usable by both graphical `Terminal` and text-mode `PreOs`.

## Area Map
- `PsLexer.cs`, `PsParser.cs`, `PsAst.cs`: Front-end tokenizer, recursive-descent parser, and AST node definitions.
- `PsEvaluator.cs`, `PsValue.cs`, `PsScope.cs`: Runtime evaluation engine, dynamic value formatting, and scoped variables.
- `PsBuiltInCmdlets.cs`, `PsHelpCatalog.cs`: Built-in cmdlet catalog and `Get-Help` documentation database.
- `PowerShellEngine.cs`, `PowerShellSession.cs`: Public facade and stateful session wrapper.

## Dependency Boundary & Portability Tier
- **Tier 1 — Contracts Only**
- Allowed internal imports: `yggdrasilKernel.Contracts.*`, `yggdrasilKernel.OS.PowerShell` (enforced by `tools/VerifyArchitecture.ps1`).
- Forbidden imports: `Cosmos.*`, `yggdrasilKernel.Kernel.*`, `yggdrasilKernel.UI.*`, `yggdrasilKernel.Apps.*`, and other `yggdrasilKernel.OS.*` namespaces.
- **Copy-out / sub-`.csproj` usage**: Copy `Contracts/` and `PowerShell/` into any `net10.0` project (or wrap in a standalone library `.csproj` mirroring `EngineNet.Shared.csproj`) and pass your own service implementations.

## Relationship To Other Modules
- Consumed by `Apps.Terminal` and `PreOs.Shell` through injected `Contracts` services.

## Related Docs
- [Reusable Modules and Portability Tiers](../../../Docs/src/architecture/reusable-modules.md)
- [Yggdrasil PowerShell 7 Engine](../../../Docs/src/current/powershell.md)
- Verification: `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore`
