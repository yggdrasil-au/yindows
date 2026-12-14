#nullable enable
// Cosmos 3.0.101 marks HAL IDisplayModes and DisplayMode with experimental seam COSMOS0003; isolated here in Layer 1.
#pragma warning disable COSMOS0003
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using Cosmos.Kernel.Boot.Limine;
using Cosmos.Kernel.HAL.Devices.Display;
using Cosmos.Kernel.System.Graphics;
using Cosmos.Kernel.System.Graphics.Fonts;
using Cosmos.Kernel.System.Input;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;

namespace yggdrasilKernel.Kernel.Display;

public sealed class DisplayModeController : IDisplayModeController {
    private const int DefaultScreenWidth = 1920;
    private const int DefaultScreenHeight = 1080;
    private const int MaxDrainIterations = 2048;

    private readonly IKernelLog? _log;
    private Canvas? _cachedCanvas;
    private IKernelLogSink? _preOsLogSink;
    private int _consoleWidth;
    private int _consoleHeight;
    private int? _preferredWidth;
    private int? _preferredHeight;
    private bool _isCustomGraphicalModeActive;
    private bool _limineTelemetryRead;
    private string _limineColorFormat = string.Empty;
    private ulong _limineFramebufferBytes;
    private EdidInfo? _cachedEdid;

    public DisplayModeController(IKernelLog? log = null) {
        _log = log;
    }

    public DisplayOwnerMode CurrentMode { get; private set; } = DisplayOwnerMode.BootMenu;

    public int ScreenWidth {
        get {
            if (_cachedCanvas is not null) {
                return _cachedCanvas.Width;
            }
            Canvas? consoleCanvas = KernelConsole.Default?.Canvas;
            if (consoleCanvas is not null) {
                return consoleCanvas.Width;
            }
            DisplayDevice? primary = DisplayManager.Primary;
            return primary is not null && primary.Width > 0 ? primary.Width : DefaultScreenWidth;
        }
    }

    public int ScreenHeight {
        get {
            if (_cachedCanvas is not null) {
                return _cachedCanvas.Height;
            }
            Canvas? consoleCanvas = KernelConsole.Default?.Canvas;
            if (consoleCanvas is not null) {
                return consoleCanvas.Height;
            }
            DisplayDevice? primary = DisplayManager.Primary;
            return primary is not null && primary.Height > 0 ? primary.Height : DefaultScreenHeight;
        }
    }

    public DisplayInfo GetDisplayInfo() {
        EnsureLimineTelemetryLoaded();
        DisplayDevice? primary = DisplayManager.Primary;
        if (primary is null) {
            return new DisplayInfo(
                "Unknown",
                "none",
                ScreenWidth,
                ScreenHeight,
                32,
                isFirmware: true,
                supportsModeSwitching: false,
                _preferredWidth,
                _preferredHeight,
                nodePath: string.Empty,
                pitchBytes: 0,
                refreshRateHz: 0,
                availableModeCount: 0,
                supportsHardwareCursor: false,
                colorFormat: _limineColorFormat,
                framebufferSizeBytes: _limineFramebufferBytes,
                edid: _cachedEdid
            );
        }

        bool supportsModeSwitching = primary.TryGetFacet<IDisplayModes>(out IDisplayModes? modes) && modes is not null;
        int modeCount = supportsModeSwitching && modes is not null ? modes.Modes.Length : 1;
        bool supportsHwCursor = primary.TryGetFacet<IHardwareCursor>(out IHardwareCursor? hwCursor) && hwCursor is not null;
        int width = primary.Width > 0 ? primary.Width : ScreenWidth;
        int height = primary.Height > 0 ? primary.Height : ScreenHeight;
        int bpp = primary.BitsPerPixel > 0 ? primary.BitsPerPixel : 32;
        int pitch = primary.Pitch > 0 ? primary.Pitch : width * (bpp / 8);
        ulong fbBytes = pitch > 0 && height > 0 ? (ulong)pitch * (ulong)height : _limineFramebufferBytes;
        string colorFormat = !string.IsNullOrEmpty(_limineColorFormat) ? _limineColorFormat : $"{bpp}-bit BGRA";

        return new DisplayInfo(
            string.IsNullOrWhiteSpace(primary.DriverName) ? "Unknown" : primary.DriverName,
            string.IsNullOrWhiteSpace(primary.Name) ? "display" : primary.Name,
            width,
            height,
            bpp,
            primary.IsFirmware,
            supportsModeSwitching,
            _preferredWidth,
            _preferredHeight,
            nodePath: primary.NodePath ?? string.Empty,
            pitchBytes: pitch,
            refreshRateHz: primary.RefreshRate,
            availableModeCount: modeCount,
            supportsHardwareCursor: supportsHwCursor,
            colorFormat: colorFormat,
            framebufferSizeBytes: fbBytes,
            edid: _cachedEdid
        );
    }

    public IReadOnlyList<DisplayResolution> GetAvailableResolutions() {
        List<DisplayResolution> result = new();
        DisplayDevice? primary = DisplayManager.Primary;
        if (primary is not null && primary.TryGetFacet<IDisplayModes>(out IDisplayModes? displayModes) && displayModes is not null) {
            ReadOnlySpan<Cosmos.Kernel.HAL.Devices.Display.DisplayMode> hardwareModes = displayModes.Modes;
            for (int index = 0; index < hardwareModes.Length; index++) {
                Cosmos.Kernel.HAL.Devices.Display.DisplayMode mode = hardwareModes[index];
                if (mode.Width < DisplayResolution.MinWidth || mode.Width > DisplayResolution.MaxWidth
                    || mode.Height < DisplayResolution.MinHeight || mode.Height > DisplayResolution.MaxHeight) {
                    continue;
                }

                bool duplicate = false;
                for (int existingIndex = 0; existingIndex < result.Count; existingIndex++) {
                    if (result[existingIndex].Width == mode.Width && result[existingIndex].Height == mode.Height) {
                        duplicate = true;
                        break;
                    }
                }
                if (!duplicate) {
                    result.Add(new DisplayResolution(mode.Width, mode.Height, mode.BitsPerPixel, mode.RefreshRate));
                }
            }
        }

        if (result.Count == 0) {
            result.Add(new DisplayResolution(ScreenWidth, ScreenHeight, 32, 0));
            return result;
        }

        result.Sort(static (left, right) => {
            int widthCompare = left.Width.CompareTo(right.Width);
            return widthCompare != 0 ? widthCompare : left.Height.CompareTo(right.Height);
        });
        return result;
    }

    public void ConfigurePreferredResolution(int? width, int? height) {
        if (width.HasValue && height.HasValue
            && width.Value >= DisplayResolution.MinWidth && width.Value <= DisplayResolution.MaxWidth
            && height.Value >= DisplayResolution.MinHeight && height.Value <= DisplayResolution.MaxHeight) {
            _preferredWidth = width.Value;
            _preferredHeight = height.Value;
            return;
        }

        _preferredWidth = null;
        _preferredHeight = null;
    }

    public bool TrySelectResolution(int width, int height, out string message) {
        if (width < DisplayResolution.MinWidth || width > DisplayResolution.MaxWidth
            || height < DisplayResolution.MinHeight || height > DisplayResolution.MaxHeight) {
            message = $"Resolution {width}x{height} is outside supported bounds ({DisplayResolution.MinWidth}x{DisplayResolution.MinHeight} .. {DisplayResolution.MaxWidth}x{DisplayResolution.MaxHeight}).";
            return false;
        }

        DisplayInfo info = GetDisplayInfo();
        if (!info.SupportsModeSwitching) {
            message = $"Active display '{info.DriverName}' ({info.DeviceName}) is firmware-managed and cannot change resolution at runtime. Enable VMSVGA in VirtualBox or pass -Width/-Height to run.ps1 in QEMU.";
            return false;
        }

        _preferredWidth = width;
        _preferredHeight = height;
        message = $"Graphical resolution set to {width}x{height} (applied when launching Graphical OS).";
        return true;
    }

    public void ClearPreferredResolution() {
        _preferredWidth = null;
        _preferredHeight = null;
    }

    public void SetPreOsLogSink(IKernelLogSink? sink) {
        _preOsLogSink = sink;
        if (CurrentMode == DisplayOwnerMode.PreOsConsole && _log is not null) {
            if (sink is not null) {
                _log.AttachSink(sink);
            } else {
                _log.DetachSink();
            }
        }
    }

    public Canvas GetOrAcquireFullScreenCanvas() {
        if (_cachedCanvas is null) {
            _cachedCanvas = Canvas.GetFullScreen();
            MouseManager.SetScreenSize(_cachedCanvas.Width, _cachedCanvas.Height);
            _log?.Info(
                "DisplayMode",
                $"Acquired full-screen canvas {_cachedCanvas.Width}x{_cachedCanvas.Height}."
            );
        }
        return _cachedCanvas;
    }

    public void EnterBootMenu() {
        CaptureConsoleDimensions();
        _log?.DetachSink();
        DrainHardwareInput();
        CurrentMode = DisplayOwnerMode.BootMenu;
        _log?.Info("DisplayMode", "Display ownership set to BootMenu.");
    }

    public void EnterPreOsConsole(Action? consoleRedrawCallback = null) {
        DrainHardwareInput();
        RestoreConsoleModeIfNeeded();

        try {
            Console.Clear();
        } catch (IOException exception) {
            _log?.Warning("DisplayMode", $"Console.Clear() failed on PreOs entry: {exception.Message}");
        } catch (InvalidOperationException exception) {
            _log?.Warning("DisplayMode", $"Console.Clear() invalid on PreOs entry: {exception.Message}");
        }

        if (consoleRedrawCallback is not null) {
            consoleRedrawCallback();
        }

        if (_preOsLogSink is not null) {
            _log?.AttachSink(_preOsLogSink);
        }

        CurrentMode = DisplayOwnerMode.PreOsConsole;
        _log?.Info("DisplayMode", "Display ownership set to PreOsConsole.");
    }

    public void EnterGraphicalMode() {
        CaptureConsoleDimensions();
        _log?.DetachSink();
        Canvas canvas = _preferredWidth.HasValue && _preferredHeight.HasValue
            ? ApplyGraphicalHardwareMode(_preferredWidth.Value, _preferredHeight.Value)
            : GetOrAcquireFullScreenCanvas();
        MouseManager.SetScreenSize(canvas.Width, canvas.Height);
        DrainHardwareInput();
        CurrentMode = DisplayOwnerMode.GraphicalCompositor;
        _log?.Info("DisplayMode", "Display ownership set to GraphicalCompositor.");
    }

    public void EnterHaltedScreen(string message) {
        _log?.DetachSink();
        DrainHardwareInput();
        CurrentMode = DisplayOwnerMode.Halted;

        string displayMessage = string.IsNullOrWhiteSpace(message)
            ? "It is now safe to turn off your computer."
            : message;

        try {
            Canvas canvas = GetOrAcquireFullScreenCanvas();
            canvas.Clear(Color.Black);
            PCScreenFont font = PCScreenFont.DefaultFont;
            int textWidth = font.MeasureString(displayMessage);
            int x = Math.Max(0, (canvas.Width - textWidth) / 2);
            int y = Math.Max(0, (canvas.Height - 16) / 2);
            canvas.DrawString(displayMessage, font, Color.White, x, y);
            canvas.Display();
        } catch (InvalidOperationException exception) {
            _log?.Error("DisplayMode", $"Could not render halted screen: {exception.Message}");
        }
    }

    public void DrainHardwareInput() {
        int drained = 0;
        while (drained < MaxDrainIterations && KeyboardManager.TryReadKey(out _)) {
            drained++;
        }
        MouseManager.ResetScrollDelta();
    }

    private void CaptureConsoleDimensions() {
        if (_consoleWidth > 0 && _consoleHeight > 0) {
            return;
        }

        Canvas? consoleCanvas = KernelConsole.Default?.Canvas;
        if (consoleCanvas is not null && consoleCanvas.Width > 0 && consoleCanvas.Height > 0) {
            _consoleWidth = consoleCanvas.Width;
            _consoleHeight = consoleCanvas.Height;
            return;
        }

        DisplayDevice? primary = DisplayManager.Primary;
        if (primary is not null && primary.Width > 0 && primary.Height > 0) {
            _consoleWidth = primary.Width;
            _consoleHeight = primary.Height;
        }
    }

    private Canvas ApplyGraphicalHardwareMode(int targetWidth, int targetHeight) {
        DisplayDevice? primary = DisplayManager.Primary;
        if (primary is null || !primary.TryGetFacet<IDisplayModes>(out IDisplayModes? displayModes) || displayModes is null) {
            _log?.Warning(
                "DisplayMode",
                $"Display driver does not support runtime mode switching; keeping native {ScreenWidth}x{ScreenHeight}."
            );
            return GetOrAcquireFullScreenCanvas();
        }

        if (_cachedCanvas is not null && _cachedCanvas.Width == targetWidth && _cachedCanvas.Height == targetHeight) {
            _isCustomGraphicalModeActive = _consoleWidth > 0
                && _consoleHeight > 0
                && (_cachedCanvas.Width != _consoleWidth || _cachedCanvas.Height != _consoleHeight);
            return _cachedCanvas;
        }

        try {
            if (ContainsHardwareMode(displayModes, targetWidth, targetHeight)) {
                _cachedCanvas = Canvas.GetFullScreen(new Mode(targetWidth, targetHeight, ColorDepth.ColorDepth32));
                _log?.Info("DisplayMode", $"Switched display mode to {targetWidth}x{targetHeight} via Canvas.GetFullScreen.");
            } else if (displayModes.TrySetMode(targetWidth, targetHeight, 32)) {
                _cachedCanvas = Canvas.GetFullScreen();
                _log?.Info("DisplayMode", $"Switched custom display mode to {targetWidth}x{targetHeight} via IDisplayModes.TrySetMode.");
            } else {
                _log?.Warning("DisplayMode", $"Display driver rejected {targetWidth}x{targetHeight}; keeping current mode.");
                return GetOrAcquireFullScreenCanvas();
            }

            _isCustomGraphicalModeActive = _consoleWidth > 0
                && _consoleHeight > 0
                && (_cachedCanvas.Width != _consoleWidth || _cachedCanvas.Height != _consoleHeight);
            return _cachedCanvas;
        } catch (InvalidOperationException exception) {
            _log?.Warning("DisplayMode", $"Failed to switch to {targetWidth}x{targetHeight}: {exception.Message}");
        } catch (ArgumentException exception) {
            _log?.Warning("DisplayMode", $"Invalid display mode {targetWidth}x{targetHeight}: {exception.Message}");
        }

        return GetOrAcquireFullScreenCanvas();
    }

    private void RestoreConsoleModeIfNeeded() {
        if (!_isCustomGraphicalModeActive || _consoleWidth <= 0 || _consoleHeight <= 0) {
            return;
        }

        DisplayDevice? primary = DisplayManager.Primary;
        if (primary is not null && primary.TryGetFacet<IDisplayModes>(out IDisplayModes? displayModes) && displayModes is not null) {
            try {
                if (displayModes.TrySetMode(_consoleWidth, _consoleHeight, 32)) {
                    _log?.Info("DisplayMode", $"Restored PreOS console display mode {_consoleWidth}x{_consoleHeight}.");
                }
            } catch (InvalidOperationException exception) {
                _log?.Warning("DisplayMode", $"Failed to restore console mode {_consoleWidth}x{_consoleHeight}: {exception.Message}");
            }
        }

        _cachedCanvas = null;
        _isCustomGraphicalModeActive = false;
    }

    private static bool ContainsHardwareMode(IDisplayModes displayModes, int width, int height) {
        ReadOnlySpan<Cosmos.Kernel.HAL.Devices.Display.DisplayMode> modes = displayModes.Modes;
        for (int index = 0; index < modes.Length; index++) {
            if (modes[index].Width == width && modes[index].Height == height) {
                return true;
            }
        }
        return false;
    }

    private unsafe void EnsureLimineTelemetryLoaded() {
        if (_limineTelemetryRead) {
            return;
        }
        _limineTelemetryRead = true;

        LimineFramebufferResponse* response = Limine.Framebuffer.Response;
        if (response == null || response->FramebufferCount == 0 || response->Framebuffers == null) {
            return;
        }

        LimineFramebuffer* fb = response->Framebuffers[0];
        if (fb == null) {
            return;
        }

        _limineFramebufferBytes = fb->Pitch * fb->Height;
        _limineColorFormat = $"RGB {fb->RedMaskSize}:{fb->GreenMaskSize}:{fb->BlueMaskSize} ({fb->BitsPerPixel}-bit)";

        if (fb->Edid != null && fb->EdidSize >= 128) {
            int copyLen = (int)Math.Min(fb->EdidSize, 256UL);
            byte[] edidBytes = new byte[copyLen];
            byte* ptr = (byte*)fb->Edid;
            for (int index = 0; index < copyLen; index++) {
                edidBytes[index] = ptr[index];
            }

            if (EdidParser.TryParse(edidBytes, out EdidInfo parsed)) {
                _cachedEdid = parsed;
                _log?.Info(
                    "DisplayMode",
                    $"Parsed EDID {parsed.VersionMajor}.{parsed.VersionMinor}: '{parsed.MonitorName}' [{parsed.ManufacturerId}] {parsed.PreferredWidth}x{parsed.PreferredHeight}@{parsed.PreferredRefreshHz}Hz."
                );
            }
        }
    }
}
#pragma warning restore COSMOS0003
