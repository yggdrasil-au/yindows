# macOS-Style Live Backgrounds Plan (Lock Screen & Desktop)

* **Status:** Implemented (Tiers 1–3 + macOS `SettleOnUnlock` Continuity, Settings UI & PreOS CLI)
* **Scope:** Animated and time-of-day dynamic backgrounds for `LockScreenView`, `LoginScreenView`, and `DesktopView`
* **Affected Layers:** `Contracts.UI`, `Contracts.OS`, `OS.Paths`, `OS.Registry`, `OS.Assets`, `UI.Core`, `UI.LockScreen`, `UI.LoginScreen`, `UI.Desktop`, `UI.Host`, `Apps.Settings`, `PreOs`

This document plans macOS-inspired live backgrounds for YggdrasilOS, designed to run smoothly inside the existing software compositor (`SharedCompositor`) without requiring GPU hardware video decoding or breaking screen isolation.

## 1. Visual & UX Goals (macOS-Inspired)

- **Animated Lock Screen:** A slow-motion ambient background renders smoothly behind the Lock Screen clock and date, and continues under the darkened scrim of the Login Screen so authentication feels cohesive rather than cutting abruptly to a still frame.
- **Seamless Unlock Deceleration (`SettleOnUnlock`):** Following the macOS Sonoma/Sequoia model, unlocking smoothly eases and decelerates the live Lock Screen backdrop into a crisp static resting frame on the Desktop so normal desktop work consumes zero background CPU.
- **Optional Continuous Desktop Motion & Time-of-Day Scenes:** Users can override default resting behavior in `Settings -> Personalization`:
  - **`SettleOnUnlock`** *(default)*: Animates on Lock/Login, decelerates to a still frame upon unlocking Desktop.
  - **`AlwaysAnimate`**: Continues ambient motion on the Desktop whenever no maximized/fullscreen window covers the work area.
  - **`TimeOfDayDynamic`**: Smoothly blends between sky/lighting keyframes driven by `ITimeService.GetLocalNow()`.

## 2. Phased Implementation Tiers

Because YggdrasilOS currently renders via a CPU software compositor (`SharedCompositor`), live backgrounds are staged in three bounded-memory tiers rather than jumping straight to heavy H.264/HEVC decoding:

```mermaid
flowchart LR
    T1["Tier 1: Procedural Scenes (zero assets, 15-24 FPS)"] --> T2["Tier 2: Time-of-Day Keyframes (4-8 PNGs + blend)"]
    T2 --> T3["Tier 3: Motion Loop Packs (.ybg tile-delta/RLE, 12-15 FPS)"]
```

| Tier | Description | Memory & CPU Strategy | Asset Format |
| --- | --- | --- | --- |
| **Tier 1 — Procedural Animated Scenes** | Zero-asset ambient scenes (drifting gradient aurora, subtle wave ribbons, parallax starfield) rendered mathematically | Direct writes into the single pre-allocated wallpaper buffer at `15–24 FPS`, zero per-frame heap allocations | Built-in code definitions (`LivePackId = "procedural.*"`) |
| **Tier 2 — Time-of-Day Dynamic Keyframes** | Manifest-driven sets of 4–8 still PNGs (dawn, morning, noon, golden hour, dusk, night) cross-faded smoothly based on local clock | Keep at most 2 active keyframe buffers (`current` + `next`) and blend only on minute ticks or transition intervals | `C:\Yindows\Wallpapers\Dynamic\<pack>\manifest.json` + PNGs |
| **Tier 3 — Lightweight Motion Loop Packs (`.ybg`)** | Custom low-FPS (`12–15 FPS`) looping scenes (e.g., `1280x720` upscaled via `long`-precision bilinear cover scaling) | Tile-delta / RLE frame decoding into a single reusable surface with bounded RAM budget (`<= 16 MiB`) | `C:\Yindows\Wallpapers\Live\<pack>.ybg` (optional host converter tool) |

## 3. Contracts, Registry & Settings Integration

### Contracts & Screen Isolation

To preserve strict isolation between `LockScreenView`, `LoginScreenView`, and `DesktopView` (per [Layered Dependency Model](../architecture/layered-dependency-model.md)):

- Extend `BackgroundMode` in `Contracts.OS` with `DynamicTimeOfDay` and `LiveAnimated` alongside `SolidColor` and `Image`.
- Add an `ILiveBackgroundRenderer` contract in `Contracts.UI` implemented inside `UI.Core` (`SharedCompositor` companion service).
- Share **only** the live pack ID, animation phase/timestamp, and current resting handoff frame through `ICompositor` / `UiSessionHost` — screens never reference one another directly.
- During `Unlock` (`LoginScreen -> Desktop`), `UiSessionHost` passes the active animation phase into `DesktopView` so `SettleOnUnlock` eases seamlessly from the exact frame shown behind Login.

### Registry Keys (`HKLM\System\Personalization\`)

| Key | Type | Default | Purpose |
| --- | --- | --- | --- |
| `LockBackgroundMode` | `string` | `"Image"` | `"SolidColor"`, `"Image"`, `"DynamicTimeOfDay"`, or `"LiveAnimated"` |
| `DesktopBackgroundMode` | `string` | `"Image"` | `"SolidColor"`, `"Image"`, `"DynamicTimeOfDay"`, or `"LiveAnimated"` |
| `DesktopLivePackId` / `LockLivePackId` | `string` | `"procedural.aurora"` | Selected built-in procedural scene (`procedural.aurora`, `procedural.ocean`, `procedural.cosmos`, `procedural.solar`), dynamic pack (`dynamic.<name>`), or `.ybg` file (`ybg.<name>`) |
| `LiveDesktopBehavior` | `string` | `"SettleOnUnlock"` | `"SettleOnUnlock"` (`1.8s` cubic ease-out deceleration) or `"AlwaysAnimate"` (pauses when maximized window occludes Desktop) |
| `LiveTargetFps` | `int` | `15` | Target animation cadence clamped to `5..30` FPS for software compositor stability |

### Settings UI (`Settings -> Personalization`)

- Add mode selectors for Lock Screen and Desktop (`Solid Color`, `Picture`, `Dynamic Time-of-Day`, `Live Scene`).
- Add a pack picker (showing built-in procedural scenes plus any valid packs found under `C:\Yindows\Wallpapers\`).
- Add a Desktop motion toggle (`Settle after unlock` vs. `Keep animating on desktop`) and a target frame-rate cap selector.

## 4. Performance, Power & Fallback Guardrails

- **Zero per-frame allocations:** Reuse the single pre-baked wallpaper buffer and any Tier 2/3 scratch buffers allocated once when a pack loads.
- **Dirty-region & occlusion gating:**
  - Automatically pause Desktop live animation as soon as `SettleOnUnlock` finishes easing.
  - Pause `AlwaysAnimate` Desktop updates whenever a maximized or fullscreen window completely occludes the Desktop background area, avoiding wasted CPU cycles.
  - On Lock/Login, only redraw the visible backdrop and overlay text/controls within the existing `TimerManager.Wait(16)` cadence.
- **Safe offline fallback:** If a configured `.ybg` loop or dynamic PNG pack is missing, corrupt, or exceeds the `<= 16 MiB` decode budget / max dimensions (`3840x2160`), log a warning to `IKernelLog` and fall back cleanly to the configured static `Image` or `SolidColor`.
## 5. Implemented Runtime Summary

- **`DirtyRegionTracker` (`src/UI/Core/DirtyRegionTracker.cs`)**: Bounded `8`-region dirty-rectangle tracker with overlap/proximity merging (`16px`) and `65%` area collapse to full-screen, wired into `SharedCompositor` to avoid full-screen blits during disjoint updates.
- **`LiveBackgroundEngine` (`src/UI/Core/LiveBackgroundEngine.cs`)**: Pure C# module containing the fixed-point sine LUT, `LiveBackgroundSessionState` (`0.9s` ramp-up on lock, `1.8s` cubic ease-out `SettleOnUnlock`, stateful phase continuity, occlusion pause), `LiveBackgroundRenderer` (`320x180` reusable buffer for `procedural.aurora`, `procedural.ocean`, `procedural.cosmos`, and 8-keyframe circadian `procedural.solar`), Tier 2 `manifest.txt` parser/blender, and Tier 3 `YBG1` RGB565/RLE codec (`YbgLoopContainer`).
- **`LiveBackgroundController` (`src/UI/Core/LiveBackgroundController.cs`)**: Owned by `UiSessionHost` and injected into `LockScreenView`, `LoginScreenView`, and `DesktopView` so screens remain compile-time isolated while sharing exact animation continuity and single-pass `SetDynamicWallpaperFrame(...)` bilinear upscale + optional Login scrim tint.
- **Controls**: Available in `Settings -> Personalization` (`Aurora`, `Ocean`, `Starfield`, `Solar 24h`, `Settle on Unlock` / `Always Animate`, FPS `10`/`15`/`20`/`30`) and PreOS `os wallpaper desktop|lock live|dynamic`, `behavior`, and `fps`.
