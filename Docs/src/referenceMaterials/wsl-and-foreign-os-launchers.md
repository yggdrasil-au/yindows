# WSL and Foreign-OS Launchers

> **Status:** Reference Material — Conceptual & Educational Only
>
> Documents external reference trees under `.ignore/` for architectural study and future clean-room research. Not an active specification of YggdrasilOS runtime behavior.

`.ignore/WSL/` is Canonical's **Ubuntu on WSL** repository, built on Microsoft's `WSL-DistroLauncher` reference implementation. It is useful for studying how a host OS packages, registers, initializes, and launches an isolated foreign-OS user-space environment cleanly without modifying the host OS filesystem.

## Conceptual Launch & Registration Flow

```text
  [MSIX / Appx Package: MyDistro.appxmanifest]
    - Declares app execution alias (e.g. ubuntu.exe)
    - Declares full-trust entry point & Terminal fragment
          |
          v
  [DistroLauncher.cpp (CLI: install / config / run / help)]
          |
          v  (Dynamic load via WslApiLoader.cpp -> System32\wslapi.dll)
  +-------+--------------------------------------------------+
  | WslIsDistributionRegistered?                             |
  |   No  -> WslRegisterDistribution (unpacks rootfs tarball)|
  |          Removes /etc/resolv.conf, runs InitTasks,       |
  |          creates default Linux user (DistributionInfo)   |
  |   Yes -> WslLaunchInteractive / WslLaunch ("-c" cmd)     |
  +----------------------------------------------------------+
```

## Key Design Ideas

1. **Thin host launcher over a stable API boundary:** `WslApiLoader` dynamically loads `wslapi.dll` from `System32` at runtime rather than coupling the launcher directly to kernel or VM internals.
2. **Self-contained distro metadata & packaging:** Each release lives in its own `meta/<Distro>/` directory and is assembled into a signed MSIX package using declarative manifests (`MyDistro.appxmanifest`) and Go build helpers (`wsl-builder/`).
3. **First-run initialization inside the guest:** Default user creation (`adduser` / `usermod`) and init-task coordination (`Ubuntu/InitTasks.cpp`) happen inside the sandboxed rootfs, querying `/etc/wsl.conf` or the lowest NSS UID `>= 1000`.
4. **Clear cleanup boundary:** Because the foreign rootfs lives inside a registered per-distro container/package boundary, removing the distribution never leaves stray files in the host OS system directories.

## Verified File Index (`.ignore/WSL/`)

| Path | Responsibility |
| --- | --- |
| `.ignore/WSL/DistroLauncher.sln` | Visual Studio solution root for the launcher and Appx package. |
| `.ignore/WSL/DistroLauncher/DistroLauncher.cpp` | Main CLI entry (`config --default-user`, `install --root`, `run -c`, `help`); coordinates registration and first-run setup. |
| `.ignore/WSL/DistroLauncher/DistributionInfo.cpp` | Distro-specific user creation (`adduser`, `usermod -aG ...`) and `QueryUid` (`id -u` via anonymous pipe). |
| `.ignore/WSL/DistroLauncher/WslApiLoader.cpp` | Dynamically loads `wslapi.dll` from `System32` and binds `WslIsDistributionRegistered`, `WslRegisterDistribution`, `WslConfigureDistribution`, `WslLaunchInteractive`, `WslLaunch`. |
| `.ignore/WSL/DistroLauncher/Helpers.cpp` | Console prompting (`GetUserInput`), localized message formatting, and `FormatMessageW` error reporting. |
| `.ignore/WSL/DistroLauncher/Ubuntu/InitTasks.cpp` | Waits for Ubuntu init tasks and enforces a default WSL user from `/etc/wsl.conf`, WSL API/registry, or UID `>= 1000`. |
| `.ignore/WSL/DistroLauncher/messages.mc` | Message compiler resource strings for launcher CLI output. |
| `.ignore/WSL/DistroLauncher-Appx/MyDistro.appxmanifest` | MSIX/Appx manifest (`runFullTrust`, `windows.appExecutionAlias`, `com.microsoft.windows.terminal.settings` fragment). |
| `.ignore/WSL/DistroLauncher-Appx/Terminal/Fragments` | Windows Terminal profile fragments bundled with the package. |
| `.ignore/WSL/wsl-builder/common` | Shared Go path and release-info helpers (`paths.go`, `releasesinfo.go`). |
| `.ignore/WSL/wsl-builder/prepare-assets` | Go tool generating launcher icons and XML metadata from release CSV (`main.go`, `assets.go`). |
| `.ignore/WSL/wsl-builder/prepare-build` | Go tool downloading assets, preparing build tree, and generating CI matrix (`main.go`, `build.go`, `buildGHMatrix.go`). |
| `.ignore/WSL/wsl-builder/release-info` | Go CLI printing selected WSL release metadata columns from CSV. |
| `.ignore/WSL/meta` | Release metadata (`SBConfig.json`, template `src/`, and per-release dirs `Ubuntu`, `Ubuntu18.04LTS` through `Ubuntu26.04LTS`, `UbuntuPreview`). |
| `.ignore/WSL/e2e/launchertester` | Go end-to-end launcher test suite (`basic_setup_test.go`, `help_test.go`, `test_cases.go`, `test_utils.go`, `testdata/TestSetupWithCloudInit/`). |

## Relevant to YggdrasilOS

- **Foreign-OS sandbox launcher pattern:** Directly complements [Foreign-OS Compatibility Sandboxes](../concepts/foreign-os-compatibility-sandboxes.md) (`C:\Yindows\Compat\<SandboxId>\`). A thin YggdrasilOS launcher can call an `IOsPersonality` API boundary to initialize a private rootfs/overlay and manage a default guest account without exposing kernel internals.
- **Declarative package manifests:** `MyDistro.appxmanifest` illustrates declaring execution aliases, capabilities, and UI/terminal integration cleanly — similar to [Native Installer and Package Ownership](../concepts/native-installer-and-ownership.md).
