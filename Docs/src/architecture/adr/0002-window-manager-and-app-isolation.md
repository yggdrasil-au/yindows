# ADR-0002: Modular Window Manager and Contract-Only App Isolation

* **Status:** Accepted (Phase 2)
* **Date:** 2026-12-13
* **Context Reference:** [Phase 2 Formal Design Specification](../../specs/egm/phase-2/design-spec.md)

## Context

In Phase 1 (`ADR-0001`), YggdrasilOS established an acyclic 5-layer kernel architecture and isolated `LockScreenView`, `LoginScreenView`, and `DesktopView` under `src/UI/`. As Phase 2 adds overlapping draggable windows, taskbar window management, and built-in GUI applications (starting with Settings), two risks emerge:

1. Putting window management inside `UI.Desktop` would recreate the Windows `explorer.exe` monolith that mixes taskbar/Start-menu presentation with window stacking and application hosting.
2. Allowing built-in GUI applications to reference `UI.Core` internals, `UI.WindowManager`, or concrete `OS.*` / `Kernel.*` classes directly would bind every app to kernel-internal types, making it costly to move built-in apps into Phase 4 `YAPP` packages or Phase 3 Ring-3 processes later.

## Decision

1. **Separate `src/UI/WindowManager/` from `src/UI/Desktop/`**:
   - `UI.WindowManager` owns z-order stacking, focus tracking, titlebar chrome, minimize/maximize/restore/close state, drag clamping, and window dirty-rect invalidation.
   - `UI.Desktop` owns only desktop background, Start button/menu, taskbar strip rendering, and system tray. It communicates with windows and launchers strictly through `Contracts.UI` (`IWindowManager`, `IAppRegistry`).
2. **Isolate Every Built-In App Under `src/Apps/<AppName>/` (Contracts-Only)**:
   - Files under `src/Apps/<AppName>/` may import **only** `yggdrasilKernel.Contracts.*` and their own `yggdrasilKernel.Apps.<AppName>` namespace.
   - `Apps.*` are explicitly forbidden from referencing `UI.*` (including `UI.Core`), `Kernel.*`, `PreOs.*`, concrete `OS.*`, sibling `Apps.*`, or `Boot.*`, enforced mechanically by `tools/VerifyArchitecture.ps1`.
3. **Host Apps Through `ICompositor` Clipping & Scaling**:
   - `ICompositor` provides `SetClipRect(UiRect?)`, `Scale(int logicalPx)`, and `ScaleFont(int logicalPx)` so isolated apps render crisp, scaled, bounds-clipped UI without accessing compositor internals or `LayoutPrimitives`, while `IAppDescriptor` declares `DefaultWidth`/`DefaultHeight` and `MinWidth`/`MinHeight` limits enforced by `WindowManagerService`.
4. **Compile-Time Registration in `KernelServices`**:
   - Built-in `IAppDescriptor` instances (`SettingsAppDescriptor`, `FileExplorerAppDescriptor`, `SystemMonitorAppDescriptor`, `TerminalAppDescriptor`) are registered explicitly in `src/Boot/KernelServices.cs` with zero reflection.

## Alternatives Considered

- **Placing built-in apps inside `src/UI/Apps/` with direct `UI.Core` / `OS.*` imports**: Faster initially, but entangles app logic with compositor helpers and concrete OS services, requiring a rewrite before `YAPP` packaging (Phase 4) or Ring-3 process boundaries (Phase 3).
- **Splitting each app into its own `.csproj` immediately**: Deferred while Cosmos Gen 3 compiles into a single NativeAOT binary; `VerifyArchitecture.ps1` enforces the exact same import boundaries with zero build-system friction.

## Consequences

- `DesktopView` can be replaced, restarted, or skinned independently of running application windows.
- Every Phase 2 app (`Settings`, and later `File Explorer`, `Terminal`, `System Monitor`) is already written against an OS API surface (`Contracts.*`) rather than kernel internals, enabling host unit testing (`Yggdrasil.Core.Tests`) and clean migration to Phase 3/4 packaging.
- Extending capabilities needed by apps requires intentional additions to `src/Contracts/` rather than ad-hoc concrete class coupling.
