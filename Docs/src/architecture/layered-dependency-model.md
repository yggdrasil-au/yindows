# Layered Dependency Model

* **Status:** Architecture Contract / Phase 2 Wave 1
* **Scope:** Strict acyclic dependency DAG, namespace parity, Contracts-only `Apps`, and compile-time composition rules across `src/`

Because `yggdrasilKernel.csproj` compiles all `src/**/*.cs` files into a single NativeAOT kernel assembly, C# project references alone do not prevent upward or cross-sibling coupling. YggdrasilOS enforces a 5-layer acyclic dependency graph checked statically by `tools/VerifyArchitecture.ps1`.

## Acyclic Dependency Graph (DAG)

```text
Layer 4 (Composition Root)
  src/Boot/           [BootCoordinator, KernelServices -> registers IAppRegistry]
      |       |         |          |
      v       v         v          v
Layer 3D (Isolated Built-In Apps — Contracts-only)
  src/Apps/<AppName>/ [SettingsAppDescriptor, SettingsClient -> Contracts.* ONLY]
      |
      v
Layer 3 (Graphical Shell — isolated sibling screens & window manager)
  src/UI/Host/        [UiSessionHost]
      |
      +---> src/UI/LockScreen/     (no sibling refs)
      +---> src/UI/LoginScreen/    (no sibling refs)
      +---> src/UI/Desktop/        (uses IWindowManager/IAppRegistry via Contracts.UI)
      +---> src/UI/WindowManager/  (no sibling refs)
      |
      v
  src/UI/Core/        [SharedCompositor, InputRouter, LayoutPrimitives, FallbackAssets]
      |
      +----------------------------------------+
      v                                        v
Layer 2A (Independent Recovery)          Layer 2B (Headless OS Services)
  src/PreOs/                               src/OS/
    BootMenu/  Shell/                        Paths/  Registry/  Accounts/
      |                                      Session/ Time/ Assets/ Execution/
      |                                        |
      +-------------------+--------------------+
                          v
Layer 1 (Hardware, Storage, VFS, Diagnostics)
  src/Kernel/         [HAL/, Storage/, Vfs/, Diagnostics/, Display/, Network/]
                          |
                          v
Layer 0 (Zero-Dependency Contracts)
  src/Contracts/      [Boot/, Kernel/, OS/, UI/]
```

## Folder-to-Namespace Parity

Every source file under `src/<Layer>/<Subsystem>/Foo.cs` declares a file-scoped namespace matching its folder hierarchy:

```csharp
namespace yggdrasilKernel.<Layer>.<Subsystem>;
```

`src/Kernel.cs` sits at the root namespace `yggdrasilKernel` and delegates kernel lifecycle methods (`OnBoot()`, `BeforeRun()`, `Run()`) directly to `BootCoordinator`.

## Forbidden-Edge Matrix

| Source Layer / Module | Permitted Internal Imports (`yggdrasilKernel.*`) | Strictly Forbidden Edges |
| --- | --- | --- |
| `Contracts` (Layer 0) | None (.NET BCL types only) | `Kernel`, `PreOs`, `OS`, `UI`, `Boot` |
| `Kernel` (Layer 1) | `Contracts.*`, other `Kernel.*` | `PreOs`, `OS`, `UI`, `Boot` (zero `Kernel -> ShellOutput` calls) |
| `PreOs` (Layer 2A) | `Contracts.*`, `Kernel.*`, other `PreOs.*` | Concrete `OS.*`, `UI.*`, `Boot.*` |
| `OS` (Layer 2B) | `Contracts.*`, `Kernel.*`, other `OS.*` | `PreOs`, `UI`, `Boot` |
| `UI.Core` (Layer 3A) | `Contracts.*`, `Kernel.*`, `OS.*` (if needed via contracts) | `PreOs`, `UI.Host`, `UI.LockScreen`, `UI.LoginScreen`, `UI.Desktop`, `Boot` |
| `UI.LockScreen` / `UI.LoginScreen` / `UI.Desktop` / `UI.WindowManager` | `Contracts.*`, `UI.Core` | Each other (zero sibling refs), `UI.Host`, `Apps.*`, `PreOs`, concrete `OS.*`, `Boot` |
| `UI.Host` (Layer 3C) | `Contracts.*`, `UI.Core`, `UI.{LockScreen,LoginScreen,Desktop,WindowManager}` | `Apps.*`, `PreOs`, concrete `OS.*`, `Boot` |
| `Apps.<AppName>` (Layer 3D) | `Contracts.*`, own `Apps.<AppName>` only | All `UI.*` (including `UI.Core`), `Kernel.*`, `PreOs`, concrete `OS.*`, other `Apps.*`, `Boot` |
| `Boot` (Layer 4) | All layers (`Contracts`, `Kernel`, `PreOs`, `OS`, `UI`, `Apps`) | Circular calls back into `Boot` from lower layers |

## Reflection-Free Composition Root

`src/Boot/KernelServices.cs` is a plain, compile-time typed container holding interface properties (`IKernelLog`, `ISystemVolumeService`, `IRegistryService`, `IAccountService`, `ISessionManager`, `ITimeService`, `IAssetService`, `IAssetSeederService`, `ICompositor`, `IInputService`, `IPowerService`, `IExecutableDispatcher`). Dynamic `GetService<T>()` lookups and reflection-based assembly scanning are prohibited so NativeAOT linking catches wiring mistakes at compile time.
