# Basic Notepad App Plan (Notepad++ Style)

* **Status:** Planned (Docs Only — Not Yet Implemented)
* **Target Location:** `src/Apps/Notepad/` (strictly Contracts-only built-in app)
* **Related Docs:** [Planned Desktop & Application UX Features](./desktop-ux-and-app-features.md) · [Archive and Disc Image Formats](./archive-and-disc-image-formats.md) · [OS & Application Feature Matrix](../current/feature-matrix.md)

A lightweight, fast plain-text editor built for YggdrasilOS, modeled after the **basic everyday features of Notepad++** (not plugins, macro engines, or full IDE features).

---

## 1. Core Scope (Notepad++ Basic Feature Set)

| Feature Area | Planned Behavior |
| --- | --- |
| **Multi-Tab Document Bar** | Open multiple files in tabs (`New`, `Open`, `Save`, `Save As`, close tab `×`). Show a dirty indicator (`•`) on unsaved tabs and a confirmation prompt before closing unsaved work. |
| **Multi-Line Editor Canvas** | Line-number gutter on the left, highlighted current line, vertical caret with blink, multi-line keyboard selection (`Shift+Arrows`, `Ctrl+A`), mouse click-to-place caret and drag selection, vertical & horizontal scrolling (Windows-standard wheel direction), word-wrap toggle. |
| **Editing & Clipboard** | Builds on shared `TextEditState` editing semantics: `Ctrl+C` (Copy), `Ctrl+X` (Cut), `Ctrl+V` (Paste via `IClipboardService`), `Ctrl+Z` (Undo), `Ctrl+Y` (Redo), `Tab` / `Shift+Tab` indent & unindent, `Home`/`End` line navigation, `Ctrl+Home`/`Ctrl+End` document start/end. |
| **Find & Replace Bar** | Non-blocking collapsible bar triggered by `Ctrl+F` (Find) and `Ctrl+H` (Replace). Supports case-sensitive toggle, `Find Next` (`F3`), `Find Previous` (`Shift+F3`), `Replace`, and `Replace All`. |
| **Status Bar** | Compact bottom strip showing: `Ln X, Col Y`, total `length` / `lines`, active **Encoding** (`UTF-8`, `UTF-8 BOM`, `UTF-16 LE`, `ANSI`), **Line Ending** (`CRLF` / `LF`), and **Zoom** (`100%`–`200%` via `Ctrl+` / `Ctrl-` / `Ctrl+0`). |
| **Lightweight Syntax Tinting** *(optional Wave N-2)* | Simple single-pass keyword/comment/string colorizer for `.txt` (plain), `.md`, `.ps1`, `.cs`, `.json`, `.ini`, `.reg`, `.c`, and `.rs` — zero regex backtracking or external grammars. |

### Explicitly Out of Scope (Keep It Simple)
- No plugin system, hex editor, macro recorder, FTP client, or regex engine in v1.
- No heavy background spellchecker or language server.

---

## 2. Architecture & Integration

1. **Contracts-Only App Module (`src/Apps/Notepad/`)**
   - `NotepadAppDescriptor.cs` — Registers app ID (`"notepad"`), Start Menu tile, icon, default window size, and file association handler (`.txt`, `.md`, `.log`, `.ini`, `.ps1`, `.json`, `.reg`, `.cs`, `.c`, `.rs`).
   - `NotepadDocumentBuffer.cs` — Pure-managed multi-line buffer (line list/gap buffer, dirty flag, undo/redo ring buffer, encoding & line-ending metadata). **No `Cosmos.*` or UI imports**, fully unit-testable on host.
   - `NotepadClient.cs` — `IAppWindowClient` implementation managing tabs, toolbar, gutter, editor hit-testing, Find/Replace bar, status bar, and shortcuts.
2. **Kernel & Shell Registration**
   - Registered in `KernelServices.cs` alongside `Settings`, `File Explorer`, `System Monitor`, `PowerShell`, `Key Debugger`, and `Disk Management`.
   - **`File Explorer` integration:** Right-click **Edit in Notepad** on text files (plus optional double-click launch for `.txt`/`.md`/`.log`).
   - **`PowerShell` integration:** `notepad [path]` command opening the requested file (or a blank document) in `Notepad`.
3. **Safety Guardrails**
   - Respect protected OS files (`.metaDisk`, `system.reg.*`, `accounts.reg.*`): open **read-only** with a clear status banner so accidental edits cannot corrupt drive metadata or registry hives.
   - Bounded initial file load (e.g., warn before loading files above `2 MiB` into RAM) using the shared text encoding detector from [Archive and Disc Image Formats](./archive-and-disc-image-formats.md).

---

## 3. Phased Implementation Plan

1. **Wave N-1 — Core Multi-Tab Editor (MVP)**
   - `NotepadDocumentBuffer` + encoding/line-ending detection + host unit tests.
   - Multi-tab bar, line-number gutter, caret/selection, `Ctrl+C/X/V/A/Z/Y`, `Save`/`Save As`, dirty prompt, protected-file read-only guard, status bar.
   - Start Menu registration + `File Explorer` **Edit in Notepad** + `PowerShell` `notepad <path>`.
2. **Wave N-2 — Find/Replace, Word Wrap & Basic Highlighting**
   - Collapsible `Ctrl+F` / `Ctrl+H` bar (`F3`/`Shift+F3`), word-wrap toggle, `Ctrl+`/`Ctrl-` zoom, and simple keyword/comment/string syntax tinting.
