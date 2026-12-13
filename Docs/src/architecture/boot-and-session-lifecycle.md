# Boot and Session Lifecycle

* **Status:** Architecture Contract / Phase 1
* **Scope:** Top-level boot gate, mutually exclusive display ownership, input queue draining, and session state machine

YggdrasilOS runs in a single Ring-0 main loop orchestrated by `BootCoordinator`. Display access and input queues are governed by `DisplayModeController` (`IDisplayModeController`) so text console output and graphical compositing never write to the Limine framebuffer simultaneously.

## Lifecycle State Machine

```text
  [Kernel.OnBoot()]
         |
         v
  [BootMenu (10s wall-clock countdown)]
     |                        |
  (P / Esc / F8)        (Timeout or Enter / Space)
     |                        |
     v                        v
  [PreOs] <----(ReturnToPreOs)---------+
     |                                 |
  (os yindows)                         |
     |                                 |
     +-----> [UiSessionHost] ----------+
               |   ^      \
               v   |       \---> [Shutdown: Flush -> Power.Shutdown() -> Halt]
         [LockScreen]
            |    ^
    (Key/Click)  | (Lock from Desktop)
            v    |
         [LoginScreen] <---- (Sign Out from Desktop)
            |    \
      (Auth OK)   +--> (ReturnToPreOs / Shutdown controls)
            v
         [Desktop]
```

## Wall-Clock Boot Menu

`Bootloader/limine.conf` sets `timeout: 0`, so boot selection happens inside `BootMenuController`:

- Reads `HKLM\Boot\TimeoutSeconds` from `IRegistryService` (default `10` seconds).
- Measures elapsed seconds via `IClock` (`HardwareClockService`) and paces idle loops with `TimerManager.Wait(50)` when `TimerManager.IsInitialized`.
- Redraws text only when the integer remaining-seconds counter decrements.
- `Enter` or `Spacebar` immediately selects `BootTarget.GraphicalOs` (`LockScreen`); `P`, `Escape`, or `F8` selects `BootTarget.PreOsShell`; expiry selects `BootTarget.GraphicalOs`.

## Exclusive Display Ownership (`DisplayModeController`)

`DisplayOwnerMode` has four mutually exclusive states: `BootMenu`, `PreOsConsole`, `GraphicalCompositor`, and `Halted`.

1. **Framebuffer Caching**: `Canvas.GetFullScreen()` is acquired once and cached for the lifetime of the boot, avoiding re-allocation leaks across repeated `PreOs <-> Graphical` transitions.
2. **`PreOs -> Graphical`**: Detaches `PreOsConsoleLogSink` from `IKernelLog` (keeping serial + ring buffer active), drains `KeyboardManager.TryReadKey`, resets `MouseManager` button-edge and scroll deltas, binds `SharedCompositor` to the cached hardware `Canvas`, and starts `UiSessionHost` at `LockScreen`.
3. **`Graphical -> PreOs` (`ReturnToPreOs`)**: Tears down the active `IUiScreen`, stops compositor rendering, drains `KeyboardManager` and mouse deltas, clears `KernelConsole`, replays `ShellOutput`'s logical line buffer via `RedrawAfterModeReturn()`, and re-attaches `PreOsConsoleLogSink`.
4. **`Shutdown`**: Flushes `IRegistryService` and `IAccountService`, tears down `UiSessionHost`, calls `IPowerService.Shutdown()` (`Cosmos.Kernel.System.Power.Shutdown()`), and if firmware/QEMU remains powered on, draws `"It is now safe to turn off your computer."` and calls `Kernel.Stop()`.

## Single-Owner Main-Loop Threading Rule

All UI state changes, `OsRegistry` writes, `IAccountService` mutations, and `YVolumeManager` operations run on the main kernel loop thread. Background `AlarmManager` callbacks (such as `DiskSpaceQuery`) produce immutable snapshots polled only while `PreOsShell` owns the display.
