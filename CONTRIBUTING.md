# Contributing

Thanks for contributing to YggdrasilOS. Keep changes focused, follow the repository conventions, and verify kernel changes with the Cosmos toolchain.

## Before You Start

- Read [AGENTS.md](AGENTS.md) for repository build and documentation guidance.
- Follow [Style.md](Style.md) for C# formatting and error-handling conventions.
- Consult the [Cosmos Gen 3 documentation](https://valentinbreiz.github.io/nativeaot-patcher/) when using kernel, VFS, input, graphics, storage, or timer APIs.
- Use C# for current implementation work. C and C# files may live side by side when a component later needs both.

## Source Layout

Keep source beneath `src/` organized across the strict acyclic 5-layer DAG:

- `src/Contracts/`: Layer 0 pure .NET BCL interfaces and shared records (`Boot`, `Kernel`, `OS`, `UI`)
- `src/Kernel/`: Layer 1 HAL, logging, display mode ownership, storage/GPT/FAT32 space scanning (`VolumeSpaceCoordinator`, `Fat32SpaceScanner`), and VFS (`src/Kernel/Vfs/YindowsIO.cs`)
- `src/PreOs/`: Layer 2A boot menu (`BootMenuController`), recovery shell (`PreOsShell`), line editor, scrollback, DiskManager CLI, and cooperative disk-space query
- `src/OS/`: Layer 2B headless OS services (Paths, Registry, Accounts, Security, Session, Time, Assets, Installer, PowerShell, Execution)
- `src/UI/` and `src/Apps/`: Layer 3 shared compositor, isolated screens, window manager, and built-in desktop applications
- `src/Boot/`: Layer 4 compile-time composition root (`KernelServices`) and `BootCoordinator`

Use file-scoped namespaces matching the folder path under `yggdrasilKernel.<FolderPath>` (verified by `tools/VerifyArchitecture.ps1`). Follow the existing K&R braces, four-space indentation, and always-braced control statements described in `Style.md`.

## Build and Validate

The standard x64 build is:

```powershell
cosmos build
```

The repository scripts wrap the common workflows:

```powershell
.\build.ps1
.\run.ps1
```

`run.ps1` builds and boots QEMU with `Fat.C.img`. To check the ARM64 target:

```powershell
dotnet build .\yggdrasilKernel.csproj -c Debug -r linux-arm64 --verbosity minimal
```

Run the architecture boundary check, host-side unit tests, and `CodebaseAnalyzer`:

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File .\tools\VerifyArchitecture.ps1
dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore
dotnet run --project A:\RemakeEngine\Main\CodebaseAnalyzer\CodebaseAnalyzer.csproj -- .\src --summary
```

`.\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj` links pure-managed source files directly from `src/` (contracts, execution runtime, registry, accounts, installer, PowerShell, volume space coordinator, and apps). For changes that affect boot or hardware-facing behavior, build the relevant architecture and perform a focused QEMU smoke test using disposable disk images. Describe any checks that could not be run in the pull request.

## Disk Safety

Storage commands can modify partition tables and filesystem contents. `DiskManager`'s `format` and `init` operations require confirmation, but confirmation does not make a disk disposable. Test only with disposable QEMU disk images; do not attach real disks or images containing data you need. The standard `run.ps1` attaches `Fat.C.img`, which the guest may modify.

When changing partition handling, account for both MBR and GPT, rescan storage after changing a partition table, and preserve existing user data unless the command explicitly confirms a destructive format. Keep removable-media metadata behavior consistent with the volume-manager rules in `src/Kernel/Vfs/YindowsIO.cs`.

## Pull Requests

- Explain the user-visible behavior and any storage-layout changes.
- Include the build targets and runtime checks you performed.
- Call out destructive behavior, limitations, and any unverified hardware behavior.
- Keep generated build outputs, disk images, and unrelated local changes out of the change unless they are required.
