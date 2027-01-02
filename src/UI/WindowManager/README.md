# UI.WindowManager

Standalone window manager implementing overlapping z-order stacking, focus, snapping, edge/corner resizing, dragging, and chrome rendering.

## Responsibilities
- Manage window lifecycles (`OpenWindow`, `CloseWindow`, `CloseAll`, `FocusWindow`, minimize/maximize/restore, snap left/right).
- Enforce per-app minimum sizes (`MinWidth`/`MinHeight`), work-area clamping, and dirty-region tracking.
- Render titlebar chrome, controls, and active/inactive borders through `ICompositor`.

## Area Map
- `WindowManagerService.cs`: Core state machine, hit-testing, pointer dragging/resizing, `Alt+Tab`, `Win+D`, and compositor draw loop.
- `WindowManagerTypes.cs` (or internal helpers under this folder): Supporting window state records/constants.

## Dependency Boundary & Portability Tier
- **Tier 1 (UI) — `Contracts` + `UI.Core` Only**
- Allowed internal imports: `yggdrasilKernel.Contracts.*`, `yggdrasilKernel.UI.Core`, `yggdrasilKernel.UI.WindowManager` (enforced by `tools/VerifyArchitecture.ps1`).
- Forbidden imports: `Cosmos.*`, `yggdrasilKernel.OS.*`, `yggdrasilKernel.Apps.*`, `yggdrasilKernel.UI.Desktop`, `yggdrasilKernel.UI.Host`.
- **Copy-out / sub-`.csproj` usage**: Lift `Contracts/`, `UI/Core/`, and `UI/WindowManager/` into any custom framebuffer or headless test host implementing `ICompositor`.

## Relationship To Other Modules
- Hosts `IWindowClient` instances supplied by `Apps.*` and `OS.Execution` (`WasmGuiWindowClient`, `Win32AppWindowClient`) without importing them.

## Related Docs
- [Reusable Modules and Portability Tiers](../../../Docs/src/architecture/reusable-modules.md)
- [ADR-0002: Window Manager and App Isolation](../../../Docs/src/architecture/adr/0002-window-manager-and-app-isolation.md)
- Verification: `dotnet test .\tests\Yggdrasil.Core.Tests\Yggdrasil.Core.Tests.csproj --no-restore`
