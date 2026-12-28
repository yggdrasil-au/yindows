# Planned Desktop & Application UX Features

> **Status:** Wave A–C Core Implemented (see [Feature Matrix](../current/feature-matrix.md) for remaining polish items)
>
> This document defines the architecture for shared text editing, keyboard shortcuts, system clipboard, right-click context menus, and core shell/app UX improvements identified in the [OS & Application Feature Matrix and Gaps](../current/feature-matrix.md).

All UX primitives below preserve YggdrasilOS's acyclic 5-layer dependency model: contracts live in `Contracts.*`, reusable pure-logic widgets live in `UI.Core`, overlay coordination lives in `UI.Host` / `UI.WindowManager`, and built-in apps remain isolated behind `Contracts.*`.

## 1. Shared Text-Input & Selection Engine (`UI.Core` / `Contracts.UI`)

Currently, each screen and app handles raw `UiKeyPress` events independently with append/`Backspace`-only buffers. A single pure C# `TextEditState` (single-line and multi-line modes) replaces ad-hoc buffers across `LoginScreen`, `Settings`, `File Explorer`, `PowerShell`, and `Installer`:

- **Caret & Navigation:** `Left`, `Right`, `Home`, `End`, `Ctrl+Left` / `Ctrl+Right` (word jump), `Up` / `Down` (multi-line), and blinking caret held solid while typing.
- **Selection Model:** Caret index + selection anchor supporting `Shift+Arrows`, `Shift+Home`/`End`, `Ctrl+A` (select all), mouse click-to-place caret, drag-to-select, and double-click word select.
- **Editing & History:** `Backspace`, `Delete`, `Ctrl+Backspace` / `Ctrl+Delete` (word delete), and a bounded per-field Undo/Redo stack (`Ctrl+Z` / `Ctrl+Y`).
- **Clipboard Integration:** `Ctrl+C` (copy), `Ctrl+X` (cut), `Ctrl+V` (paste), and automatic right-click context menu (**Undo**, **Cut**, **Copy**, **Paste**, **Delete**, **Select All**).
- **Masked Password Safety:** When `IsPassword == true`, `Copy`, `Cut`, and selection export are disabled, and undo snapshots are suppressed so secrets never leak to the clipboard or edit history.

## 2. System Clipboard & Encrypted History (`IClipboardService`)

A shared `IClipboardService` in `Contracts.OS` (implemented in `src/OS/`) provides cross-app Copy/Cut/Paste backed by [Per-User Data & Clipboard Encryption](./user-data-encryption.md):

- **Typed Clipboard Payloads:**
  - `PlainText` — UTF-8 strings from text inputs, previews, and `PowerShell`.
  - `FileDropList` — Copy or Cut file/folder path lists + `IsMove` flag for `File Explorer`.
  - `ImageBitmap` — Bounded ARGB bitmap snippets for future graphics/screenshot tools.
  - `SensitiveSecret` — Short-lived credentials or tokens with an auto-expire TTL (default `30–60 s`) that are **excluded from clipboard history**.
- **Encryption & Session Lifecycle:**
  - Active clipboard data and bounded history (`Win+V`, e.g., last 25 items) are encrypted using the active user's `"clipboard"` subkey derived from their password-wrapped DEK.
  - **On Lock:** Clipboard access is sealed; reading/pasting is denied until unlock.
  - **On Sign Out:** Clipboard buffers and history keys are zeroized immediately.

## 3. Global & Per-App Keyboard Shortcut Architecture

Shortcuts follow a strict 4-stage dispatch priority inside `UiSessionHost` so system chords always remain predictable and apps can override only non-reserved keys:

```mermaid
flowchart TD
    In["UiInputSnapshot Keys"] --> S1["1. System / Shell Reserved (Win, Win+L, Alt+Tab, Alt+F4, Ctrl+Shift+Esc)"]
    S1 -->|"Not handled"| S2["2. Active Context Menu / Modal Dialog (Up, Down, Enter, Esc)"]
    S2 -->|"Not handled"| S3["3. Focused Window Chrome / Snap (Win+Arrows, Ctrl+W)"]
    S3 -->|"Not handled"| S4["4. Focused App Client / TextEditState (Ctrl+C/X/V/A/Z/Y, F2, Delete)"]
```

### Planned Shortcut Reference

| Scope | Shortcut | Action |
| --- | --- | --- |
| **Global Shell** | `Win` | Toggle Start Menu |
| **Global Shell** | `Win+L` | Lock session (seals clipboard, ramps up live background) |
| **Global Shell** | `Win+D` | Show/restore Desktop (minimize/restore open windows) |
| **Global Shell** | `Win+E` / `Win+I` | Open `File Explorer` / `Settings` |
| **Global Shell** | `Win+V` | Open encrypted Clipboard History popup |
| **Global Shell** | `Ctrl+Shift+Esc` | Open `System Monitor` |
| **Window Management** | `Alt+Tab` / `Alt+Shift+Tab` | Cycle visual window switcher overlay |
| **Window Management** | `Alt+F4` | Close focused window (or open power menu on empty Desktop) |
| **Window Management** | `Win+Left` / `Win+Right` | Snap window to left / right half of work area |
| **Window Management** | `Win+Up` / `Win+Down` | Maximize / restore or minimize focused window |
| **Universal Text Edit** | `Ctrl+A` / `Ctrl+C` / `Ctrl+X` / `Ctrl+V` | Select All / Copy / Cut / Paste |
| **Universal Text Edit** | `Ctrl+Z` / `Ctrl+Y` | Undo / Redo |
| **Universal Text Edit** | `Left`/`Right`/`Home`/`End` (+ `Shift`/`Ctrl`) | Caret navigation, word jumps, and selection |
| **File Explorer** | `F2` / `Delete` / `F5` / `Ctrl+F` | Rename / Delete / Reload / Focus Search |
| **File Explorer** | `Ctrl+C` / `Ctrl+X` / `Ctrl+V` / `Ctrl+A` | Copy / Cut / Paste files / Select all items |
| **PowerShell** | `Ctrl+Shift+C` / `Ctrl+Shift+V` (or `Ctrl+V`) | Copy selection / Paste into command line |
| **PowerShell** | `Ctrl+C` | Copy when text is selected; otherwise interrupt active command |
| **PowerShell** | `Tab` / `Ctrl+R` | Command/path auto-complete / Reverse history search |

## 4. Layered Right-Click Context Menu Service (`IContextMenuService`)

A single `IContextMenuService` in `Contracts.UI` (rendered by `UI.Host` above all windows and below the cursor) eliminates duplicate popup code:

- **Interaction Rules:** Screen-bounds clamping (flipping left/up near edges), submenu hover/arrow expansion, keyboard navigation (`Up`/`Down`/`Right`/`Left`/`Enter`/`Esc`), disabled/separator items, shortcut hints right-aligned inside rows, and dismissal on outside click, focus loss, or `Esc`.
- **Standard Menu Schemas:**
  - **Text Inputs:** Undo, Redo, Cut, Copy, Paste, Delete, Select All (respecting password masking and empty clipboard state).
  - **Desktop Background:** View (icon size), Sort by, Refresh, New Folder/Shortcut, Display Settings, Personalization.
  - **Desktop Icon:** Open, Rename, Delete, Properties.
  - **File Explorer Item:** Open, Inspect Binary Header, Preview/Edit Text, Cut, Copy, Rename, Delete, Properties (respecting read-only drives and `ProtectedSystemPaths`).
  - **File Explorer Background:** View (List/Grid), Sort by, Refresh, Paste, New Folder, Open PowerShell Here, Properties.
  - **Taskbar / Window Titlebar:** Restore, Move/Snap, Minimize, Maximize, Close window.
  - **PowerShell Terminal:** Copy, Paste, Select All, Clear Screen, Scroll to Bottom.

## 5. Additional Planned Shell & Application Enhancements

- **Window Snapping & `Alt+Tab` Overlay:** Edge-drag preview ghost rect when dragging near left, right, or top work-area edges, plus a lightweight thumbnail/icon switcher overlay on `Alt+Tab`.
- **Toast Notification Center:** Non-blocking top/bottom-right notification queue (auto-dismissing after configurable timeout) and a tray icon opening recent notifications.
- **Reusable Modal UAC Prompt:** Single system-wide elevation prompt dialog triggered whenever a `Standard` session invokes an `Admin` action from any app (`Settings`, `File Explorer`, `PowerShell`, `Installer`), verifying credentials against `Admin` or `UAC-Only` accounts via `IAccountService.VerifyCredentials(...)`.
- **`File Explorer` Upgrades:** Multi-select (`Ctrl+Click`, `Shift+Click`, drag marquee), folder rename, Recycle Bin / soft-delete undo, live search/filter bar, inline text editor (replacing read-only preview for small text files), and properties modal.
- **`PowerShell` GUI Upgrades:** Drag-select output copying, GUI `Tab` completion, mid-line editing, and encrypted persistent command history.
- **Suggested Rollout Order:**
  1. **Wave A:** `TextEditState` + RAM-only `IClipboardService` (ephemeral key) + `Ctrl+A/C/X/V/Z/Y` across inputs.
  2. **Wave B:** `IContextMenuService` wired into Text Inputs, Desktop, File Explorer, Taskbar, and PowerShell.
  3. **Wave C:** Global shortcuts (`Alt+Tab`, `Alt+F4`, `Win+L/D/E/I/Arrows`, `Win+V` UI), window snapping, and modal UAC dialog.
  4. **Wave D:** Hardware CSPRNG + persistent password-derived encryption vault ([User Data Encryption](./user-data-encryption.md)).
