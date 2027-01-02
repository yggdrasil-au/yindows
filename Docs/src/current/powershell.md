# Yggdrasil PowerShell 7 Engine

* **Status:** Current / Wave 1 Object-Pipeline Core
* **Scope:** NativeAOT-safe PowerShell 7–compatible shell engine (`src/OS/PowerShell/`) powering Graphical **PowerShell** (`src/Apps/Terminal/`) and optional PreOS `os pwsh`
* **Primary Source Paths:** `src/Contracts/OS/PowerShellContracts.cs`, `src/OS/PowerShell/`

YggdrasilOS replaces ad-hoc text commands in the primary user shell with **Yggdrasil PowerShell** (`7.4.0-yggdrasil`), modeled on PowerShell 7's architecture—structured objects flowing through `|` pipelines, `Verb-Noun` cmdlets with standard aliases, and unified `PSDrive` providers across FAT32 filesystems (`C:\`, `D:\`, `E:\`) and `OsRegistry` (`HKLM:\`).

## Why a NativeAOT Pure-C# Reimplementation

Upstream Windows `pwsh.exe` cannot run directly yet because Phase 2 executes in Ring 0 without a Win32 PE loader or .NET user-mode runtime host (reserved for Phases 3–4). Upstream `System.Management.Automation` also depends on `Reflection.Emit`, dynamic expression compilation, `AssemblyLoadContext`, and host OS P/Invoke, which are incompatible with Cosmos Gen 3 NativeAOT compilation.

Instead, `src/OS/PowerShell/` implements a reflection-free, NativeAOT-safe PowerShell 7 pipeline engine directly against `Contracts.*` (`IPowerShellEngine` / `IPowerShellSession`). Once Ring-3 process hosting arrives in later phases, `IExecutableDispatcher` remains free to run unmodified external `pwsh` binaries alongside the built-in OS shell.

## Engine Architecture

| Component | Source File | Responsibility |
| --- | --- | --- |
| **Contracts** | `src/Contracts/OS/PowerShellContracts.cs` | Zero-dependency `IPowerShellEngine`, `IPowerShellSession`, `PsOutputLine`, `PsExecutionResult` |
| **Lexer** | `src/OS/PowerShell/PsLexer.cs` | Tokenizes PowerShell syntax: `#` comments, `'...'` literals, `"..."` expandable strings with backtick escapes, `$variables`, `$(...)`, `{...}`, `-Parameters`, operators, and bareword paths/wildcards |
| **AST & Parser** | `src/OS/PowerShell/PsAst.cs`, `PsParser.cs` | Recursive-descent parser distinguishing Expression Mode vs. Command Mode, `$var = ...` assignment, operator precedence (`-or`, `-and`, comparisons, `+`/`-`, `*`/`/`/`%`, `-not`/`!`, `.Member`, `[Index]`), and `|` pipelines |
| **Object Model & Formatting** | `src/OS/PowerShell/PsObject.cs`, `PsFormatter.cs` | Zero-reflection `PsObject`, numeric/truthiness coercion, wildcard matching (`*`, `?`), `Format-Table` (`ft`), `Format-List` (`fl`), and `Out-Default` rendering |
| **Providers** | `src/OS/PowerShell/PsProviderRegistry.cs` | Unified `PSDrive` paths across mounted FAT volumes (`C:\`, `D:\`, `E:\`) and `HKLM:\` Registry keys |
| **Cmdlets & Session** | `src/OS/PowerShell/PsBuiltInCmdlets.cs`, `PsEvaluator.cs`, `PowerShellSession.cs`, `PowerShellEngine.cs` | Executes pipelines with `$_` / `$PSItem` binding, `$PSVersionTable`, `$PWD`, `$HOME`, `$?`, `$env:*`, bounded 500-line transcript, and 50-entry command history |

## Implemented Cmdlets & Aliases (Wave 1)

- **Pipeline & Formatting**: `Where-Object` (`where`, `?` — script blocks and simplified `Property -op Value`), `Select-Object` (`select`), `Sort-Object` (`sort`), `ForEach-Object` (`foreach`, `%`), `Measure-Object` (`measure`), `Format-Table` (`ft`), `Format-List` (`fl`), `Out-String`.
- **Output & Shell**: `Write-Output` (`echo`, `write`), `Write-Host`, `Write-Warning`, `Write-Error`, `Clear-Host` (`clear`, `cls`), `Get-Command` (`gcm`), `Get-Alias` (`gal`), `Get-Help` (`help`, `man`), `Get-Variable` (`gv`), `Set-Variable` (`sv`), `Remove-Variable` (`rv`), `Exit-Session` (`exit`, `quit`).
- **FileSystem & Registry (`PSDrive`)**: `Get-PSDrive` (`gdr`, `df`, `drives`), `Get-Location` (`gl`, `pwd`), `Set-Location` (`sl`, `cd`, `chdir`), `Get-ChildItem` (`gci`, `ls`, `dir`), `Get-Content` (`gc`, `cat`, `type`), `Set-Content` (`sc`), `Add-Content` (`ac`), `New-Item` (`ni`, `mkdir`, `md`), `Remove-Item` (`ri`, `rm`, `del`, `rmdir`, `rd`), `Copy-Item` (`cpi`, `cp`, `copy`), `Move-Item` (`mi`, `mv`, `move`, `ren`, `rename`), `Test-Path`, `Get-ItemProperty` (`gp`), `Set-ItemProperty` (`sp`), `Remove-ItemProperty` (`rp`).
- **YggdrasilOS Native**: `Get-Date` (`date`, `time`), `Get-Display` (`display`), `Get-LocalUser`, `Get-WhoAmI` (`whoami`), `Get-Window` (`ps`, `gps`), `Stop-Window` (`kill`), `Get-KernelLog` (`klog`), `Test-Executable` (`inspect`).
- **Networking (`PsNetworkCmdlets.cs`)**: `Get-NetAdapter` (`netadapter`), `Get-NetIPConfiguration` (`ipconfig`, `ifconfig`, `get-netip`), `Request-DhcpLease` (`dhcp`, `renew-ip`), `Set-NetIPAddress` (`set-ip`), `Set-NetDnsServer` (`set-dns`), `Set-NetAdapterState` (`netctl`), `Get-HostName` (`hostname`), `Test-Connection` (`ping`), `Resolve-DnsName` (`nslookup`, `dig`), `Test-NetConnection` (`tnc`, `nc`), `Invoke-WebRequest` (`curl`, `wget`, `iwr` — HTTP/1.1 only, supports `-OutFile`).

Mutating FileSystem cmdlets reject read-only drives (`E:\`), `Set-ItemProperty` / `Remove-ItemProperty` on `HKLM:\` enforce `System` or `Admin` privilege, and mutating network configuration cmdlets (`Set-NetIPAddress`, `Set-NetDnsServer`, `Set-NetAdapterState`, and hostname changes) require `System` or `Admin` privilege and persist to `HKLM\System\Network\*`.

## Wave 2 Planned Extensions

- `.ps1` script file execution, `if` / `elseif` / `else`, `foreach` / `while` / `for` loops, `switch`, and user-defined `function` blocks.
- Optional hash-table literals (`@{ ... }`) and splatting (`@params`).
