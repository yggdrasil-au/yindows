#nullable enable
using System;
using System.IO;
using System.Text;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Execution.Wasm;

namespace yggdrasilKernel.OS.Execution;

/// <summary>
/// Binds YggdrasilOS host syscalls ("yggdrasil" and "env" module imports) to a
/// sandboxed WebAssembly 1.0 instance with capped stdio buffers, protected filesystem
/// writes, and client-scoped GUI compositor/input calls.
/// </summary>
public sealed class WasmSyscallContext {
    private const int MaxStdioBytes = 64 * 1024;
    private const int MaxFileIoBytes = 512 * 1024;
    private const int DefaultWindowWidth = 520;
    private const int DefaultWindowHeight = 360;

    private readonly int _pid;
    private readonly string[] _args;
    private readonly string _workingDirectory;
    private readonly IFileSystemService _fileSystem;
    private readonly ISystemVolumeService _volumes;
    private readonly IClock _clock;
    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();

    private ICompositor? _activeCompositor;
    private UiRect _activeClientBounds;
    private IWindowHost? _activeWindowHost;

    private int _mouseX;
    private int _mouseY;
    private int _mouseButtons;
    private int _lastKey;

    public WasmSyscallContext(
        int pid,
        string[] args,
        string workingDirectory,
        IFileSystemService fileSystem,
        ISystemVolumeService volumes,
        IClock clock
    ) {
        _pid = pid;
        _args = args ?? Array.Empty<string>();
        _workingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? @"C:\" : workingDirectory;
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public bool RequestedGui { get; private set; }
    public string RequestedTitle { get; private set; } = "WebAssembly App";
    public int RequestedWidth { get; private set; } = DefaultWindowWidth;
    public int RequestedHeight { get; private set; } = DefaultWindowHeight;
    public string StandardOutput => _stdout.ToString();
    public string StandardError => _stderr.ToString();

    public void AttachWindowHost(IWindowHost? host) {
        _activeWindowHost = host;
    }

    public void BeginRenderFrame(ICompositor compositor, UiRect clientBounds) {
        _activeCompositor = compositor;
        _activeClientBounds = clientBounds;
    }

    public void EndRenderFrame() {
        _activeCompositor = null;
    }

    public void UpdateInput(UiInputSnapshot input, UiRect clientBounds) {
        _activeClientBounds = clientBounds;
        _mouseX = Math.Clamp(input.MouseX - clientBounds.X, 0, Math.Max(0, clientBounds.Width - 1));
        _mouseY = Math.Clamp(input.MouseY - clientBounds.Y, 0, Math.Max(0, clientBounds.Height - 1));
        int buttons = 0;
        if (input.LeftPressed) {
            buttons |= 1;
        }
        if (input.LeftJustPressed) {
            buttons |= 2;
        }
        if (input.RightPressed) {
            buttons |= 4;
        }
        if (input.RightJustPressed) {
            buttons |= 8;
        }
        _mouseButtons = buttons;
        if (input.Keys.Count > 0) {
            UiKeyPress last = input.Keys[input.Keys.Count - 1];
            _lastKey = last.KeyChar >= ' ' && last.KeyChar <= '~' ? last.KeyChar : (int)last.Key;
        }
    }

    public Func<WasmInstance, WasmValue[], WasmValue[]>?[] BindImports(WasmModule module, out string? error) {
        Func<WasmInstance, WasmValue[], WasmValue[]>?[] delegates = new Func<WasmInstance, WasmValue[], WasmValue[]>[module.ImportedFunctionCount];
        int ordinal = 0;

        for (int i = 0; i < module.Imports.Length; i++) {
            WasmImport imp = module.Imports[i];
            if (imp.Kind != WasmImportKind.Function) {
                continue;
            }

            if (!string.Equals(imp.ModuleName, "yggdrasil", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(imp.ModuleName, "env", StringComparison.OrdinalIgnoreCase)) {
                error = $"Unsupported WASM import module '{imp.ModuleName}.{imp.FieldName}'.";
                return delegates;
            }

            Func<WasmInstance, WasmValue[], WasmValue[]>? handler = ResolveSyscall(imp.FieldName);
            if (handler is null) {
                error = $"Unknown Yggdrasil syscall import '{imp.ModuleName}.{imp.FieldName}'.";
                return delegates;
            }

            delegates[ordinal++] = handler;
        }

        error = null;
        return delegates;
    }

    private Func<WasmInstance, WasmValue[], WasmValue[]>? ResolveSyscall(string name) {
        return name switch {
            "stdout_write" => SysStdoutWrite,
            "stderr_write" => SysStderrWrite,
            "exit" => SysExit,
            "clock_utc_ms" => SysClockUtcMs,
            "get_pid" => SysGetPid,
            "get_arg_count" => SysGetArgCount,
            "get_arg" => SysGetArg,
            "fs_read_file" => SysFsReadFile,
            "fs_write_file" => SysFsWriteFile,
            "window_create" => SysWindowCreate,
            "window_set_title" => SysWindowSetTitle,
            "window_width" => SysWindowWidth,
            "window_height" => SysWindowHeight,
            "gfx_fill_rect" => SysGfxFillRect,
            "gfx_draw_rect" => SysGfxDrawRect,
            "gfx_fill_circle" => SysGfxFillCircle,
            "gfx_draw_text" => SysGfxDrawText,
            "input_mouse_x" => SysInputMouseX,
            "input_mouse_y" => SysInputMouseY,
            "input_mouse_buttons" => SysInputMouseButtons,
            "input_last_key" => SysInputLastKey,
            _ => null,
        };
    }

    private WasmValue[] SysStdoutWrite(WasmInstance inst, WasmValue[] args) {
        string text = inst.ReadUtf8(args[0].AsI32(), args[1].AsI32());
        AppendCapped(_stdout, text);
        return new[] { WasmValue.FromI32(text.Length) };
    }

    private WasmValue[] SysStderrWrite(WasmInstance inst, WasmValue[] args) {
        string text = inst.ReadUtf8(args[0].AsI32(), args[1].AsI32());
        AppendCapped(_stderr, text);
        return new[] { WasmValue.FromI32(text.Length) };
    }

    private WasmValue[] SysExit(WasmInstance inst, WasmValue[] args) {
        throw new WasmExitException(args[0].AsI32());
    }

    private WasmValue[] SysClockUtcMs(WasmInstance inst, WasmValue[] args) {
        DateTime utc = _clock.GetUtcNow();
        long epochMs = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        return new[] { WasmValue.FromI64(epochMs) };
    }

    private WasmValue[] SysGetPid(WasmInstance inst, WasmValue[] args) {
        return new[] { WasmValue.FromI32(_pid) };
    }

    private WasmValue[] SysGetArgCount(WasmInstance inst, WasmValue[] args) {
        return new[] { WasmValue.FromI32(_args.Length) };
    }

    private WasmValue[] SysGetArg(WasmInstance inst, WasmValue[] args) {
        int index = args[0].AsI32();
        int dstPtr = args[1].AsI32();
        int maxLen = args[2].AsI32();
        if (index < 0 || index >= _args.Length || maxLen < 0) {
            return new[] { WasmValue.FromI32(-1) };
        }
        int written = inst.WriteUtf8(dstPtr, maxLen, _args[index]);
        return new[] { WasmValue.FromI32(written) };
    }

    private WasmValue[] SysFsReadFile(WasmInstance inst, WasmValue[] args) {
        string rawPath = inst.ReadUtf8(args[0].AsI32(), args[1].AsI32());
        int dstPtr = args[2].AsI32();
        int maxLen = args[3].AsI32();
        if (string.IsNullOrWhiteSpace(rawPath) || maxLen <= 0) {
            return new[] { WasmValue.FromI32(-1) };
        }

        string path = ResolveGuestPath(rawPath);
        try {
            if (!_fileSystem.FileExists(path)) {
                return new[] { WasmValue.FromI32(-1) };
            }
            int limit = Math.Min(maxLen, MaxFileIoBytes);
            byte[] data = _fileSystem.ReadHeaderBytes(path, limit);
            int written = inst.WriteBytes(dstPtr, data, 0, Math.Min(data.Length, limit));
            return new[] { WasmValue.FromI32(written) };
        } catch (IOException) {
            return new[] { WasmValue.FromI32(-1) };
        } catch (UnauthorizedAccessException) {
            return new[] { WasmValue.FromI32(-1) };
        } catch (ArgumentException) {
            return new[] { WasmValue.FromI32(-1) };
        }
    }

    private WasmValue[] SysFsWriteFile(WasmInstance inst, WasmValue[] args) {
        string rawPath = inst.ReadUtf8(args[0].AsI32(), args[1].AsI32());
        int srcPtr = args[2].AsI32();
        int dataLen = args[3].AsI32();
        if (string.IsNullOrWhiteSpace(rawPath) || dataLen < 0 || dataLen > MaxFileIoBytes) {
            return new[] { WasmValue.FromI32(-1) };
        }

        string path = ResolveGuestPath(rawPath);
        if (_volumes.IsDriveReadOnly(path) || ProtectedSystemPaths.IsProtectedSystemFile(path)) {
            AppendCapped(_stderr, $"Permission denied writing '{path}'.\n");
            return new[] { WasmValue.FromI32(-1) };
        }

        try {
            byte[] payload = inst.ReadBytes(srcPtr, dataLen);
            _fileSystem.WriteAllBytes(path, payload);
            return new[] { WasmValue.FromI32(payload.Length) };
        } catch (IOException) {
            return new[] { WasmValue.FromI32(-1) };
        } catch (UnauthorizedAccessException) {
            return new[] { WasmValue.FromI32(-1) };
        } catch (ArgumentException) {
            return new[] { WasmValue.FromI32(-1) };
        }
    }

    private WasmValue[] SysWindowCreate(WasmInstance inst, WasmValue[] args) {
        string title = inst.ReadUtf8(args[0].AsI32(), args[1].AsI32());
        int width = Math.Clamp(args[2].AsI32(), 240, 1280);
        int height = Math.Clamp(args[3].AsI32(), 160, 800);
        RequestedGui = true;
        if (!string.IsNullOrWhiteSpace(title)) {
            RequestedTitle = title;
        }
        RequestedWidth = width;
        RequestedHeight = height;
        _activeWindowHost?.SetTitle(RequestedTitle);
        return new[] { WasmValue.FromI32(1) };
    }

    private WasmValue[] SysWindowSetTitle(WasmInstance inst, WasmValue[] args) {
        string title = inst.ReadUtf8(args[0].AsI32(), args[1].AsI32());
        if (!string.IsNullOrWhiteSpace(title)) {
            RequestedTitle = title;
            _activeWindowHost?.SetTitle(title);
        }
        return Array.Empty<WasmValue>();
    }

    private WasmValue[] SysWindowWidth(WasmInstance inst, WasmValue[] args) {
        int w = _activeClientBounds.Width > 0 ? _activeClientBounds.Width : RequestedWidth;
        return new[] { WasmValue.FromI32(w) };
    }

    private WasmValue[] SysWindowHeight(WasmInstance inst, WasmValue[] args) {
        int h = _activeClientBounds.Height > 0 ? _activeClientBounds.Height : RequestedHeight;
        return new[] { WasmValue.FromI32(h) };
    }

    private WasmValue[] SysGfxFillRect(WasmInstance inst, WasmValue[] args) {
        if (_activeCompositor is null) {
            return Array.Empty<WasmValue>();
        }
        int x = _activeClientBounds.X + args[0].AsI32();
        int y = _activeClientBounds.Y + args[1].AsI32();
        int w = Math.Max(0, args[2].AsI32());
        int h = Math.Max(0, args[3].AsI32());
        uint argb = args[4].AsU32();
        if (w > 0 && h > 0) {
            _activeCompositor.FillRect(new UiRect(x, y, w, h), argb);
        }
        return Array.Empty<WasmValue>();
    }

    private WasmValue[] SysGfxDrawRect(WasmInstance inst, WasmValue[] args) {
        if (_activeCompositor is null) {
            return Array.Empty<WasmValue>();
        }
        int x = _activeClientBounds.X + args[0].AsI32();
        int y = _activeClientBounds.Y + args[1].AsI32();
        int w = Math.Max(0, args[2].AsI32());
        int h = Math.Max(0, args[3].AsI32());
        uint argb = args[4].AsU32();
        int thickness = Math.Clamp(args[5].AsI32(), 1, 8);
        if (w > 0 && h > 0) {
            _activeCompositor.DrawRectOutline(new UiRect(x, y, w, h), argb, thickness);
        }
        return Array.Empty<WasmValue>();
    }

    private WasmValue[] SysGfxFillCircle(WasmInstance inst, WasmValue[] args) {
        if (_activeCompositor is null) {
            return Array.Empty<WasmValue>();
        }
        int cx = _activeClientBounds.X + args[0].AsI32();
        int cy = _activeClientBounds.Y + args[1].AsI32();
        int r = Math.Clamp(args[2].AsI32(), 0, 512);
        uint argb = args[3].AsU32();
        if (r > 0) {
            _activeCompositor.FillCircle(cx, cy, r, argb);
        }
        return Array.Empty<WasmValue>();
    }

    private WasmValue[] SysGfxDrawText(WasmInstance inst, WasmValue[] args) {
        if (_activeCompositor is null) {
            return Array.Empty<WasmValue>();
        }
        string text = inst.ReadUtf8(args[0].AsI32(), args[1].AsI32());
        int x = _activeClientBounds.X + args[2].AsI32();
        int y = _activeClientBounds.Y + args[3].AsI32();
        int fontSize = Math.Clamp(args[4].AsI32(), 10, 48);
        uint argb = args[5].AsU32();
        if (text.Length > 0) {
            _activeCompositor.DrawText(text, x, y, fontSize, argb);
        }
        return Array.Empty<WasmValue>();
    }

    private WasmValue[] SysInputMouseX(WasmInstance inst, WasmValue[] args) {
        return new[] { WasmValue.FromI32(_mouseX) };
    }

    private WasmValue[] SysInputMouseY(WasmInstance inst, WasmValue[] args) {
        return new[] { WasmValue.FromI32(_mouseY) };
    }

    private WasmValue[] SysInputMouseButtons(WasmInstance inst, WasmValue[] args) {
        return new[] { WasmValue.FromI32(_mouseButtons) };
    }

    private WasmValue[] SysInputLastKey(WasmInstance inst, WasmValue[] args) {
        return new[] { WasmValue.FromI32(_lastKey) };
    }

    private string ResolveGuestPath(string rawPath) {
        string trimmed = rawPath.Trim().Replace('/', '\\');
        if (trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':') {
            return trimmed;
        }
        string baseDir = _workingDirectory.TrimEnd('\\');
        return baseDir + "\\" + trimmed.TrimStart('\\');
    }

    private static void AppendCapped(StringBuilder sb, string text) {
        if (string.IsNullOrEmpty(text) || sb.Length >= MaxStdioBytes) {
            return;
        }
        int remaining = MaxStdioBytes - sb.Length;
        sb.Append(text.Length <= remaining ? text : text.Substring(0, remaining));
    }
}
