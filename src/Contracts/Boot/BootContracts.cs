#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.Boot;

public enum BootTarget {
    PreOsShell,
    GraphicalOs,
}

public enum DisplayOwnerMode {
    BootMenu,
    PreOsConsole,
    GraphicalCompositor,
    Halted,
}

public enum PreOsAction {
    None,
    LaunchGraphicalOs,
    Shutdown,
}

public enum UiHostAction {
    Continue,
    ReturnToPreOs,
    Shutdown,
}

public readonly struct DisplayResolution {
    public const int MinWidth = 640;
    public const int MaxWidth = 3840;
    public const int MinHeight = 480;
    public const int MaxHeight = 2400;

    public DisplayResolution(int width, int height, int bitsPerPixel = 32, int refreshRate = 0) {
        Width = width;
        Height = height;
        BitsPerPixel = bitsPerPixel;
        RefreshRate = refreshRate;
    }

    public int Width { get; }
    public int Height { get; }
    public int BitsPerPixel { get; }
    public int RefreshRate { get; }

    public static bool TryParse(string? text, out int width, out int height) {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(text)) {
            return false;
        }

        string trimmed = text.Trim();
        int separator = trimmed.IndexOf('x');
        if (separator < 0) {
            separator = trimmed.IndexOf('X');
        }
        if (separator <= 0 || separator >= trimmed.Length - 1) {
            return false;
        }

        string widthPart = trimmed.Substring(0, separator).Trim();
        string heightPart = trimmed.Substring(separator + 1).Trim();
        if (!int.TryParse(widthPart, out int parsedWidth)
            || !int.TryParse(heightPart, out int parsedHeight)) {
            return false;
        }

        if (parsedWidth < MinWidth || parsedWidth > MaxWidth
            || parsedHeight < MinHeight || parsedHeight > MaxHeight) {
            return false;
        }

        width = parsedWidth;
        height = parsedHeight;
        return true;
    }

    public override string ToString() => $"{Width}x{Height}";
}

public readonly struct DisplayInfo {
    public DisplayInfo(
        string driverName,
        string deviceName,
        int width,
        int height,
        int bitsPerPixel,
        bool isFirmware,
        bool supportsModeSwitching,
        int? preferredWidth,
        int? preferredHeight
    ) {
        DriverName = driverName;
        DeviceName = deviceName;
        Width = width;
        Height = height;
        BitsPerPixel = bitsPerPixel;
        IsFirmware = isFirmware;
        SupportsModeSwitching = supportsModeSwitching;
        PreferredWidth = preferredWidth;
        PreferredHeight = preferredHeight;
    }

    public string DriverName { get; }
    public string DeviceName { get; }
    public int Width { get; }
    public int Height { get; }
    public int BitsPerPixel { get; }
    public bool IsFirmware { get; }
    public bool SupportsModeSwitching { get; }
    public int? PreferredWidth { get; }
    public int? PreferredHeight { get; }
}

public interface IPreOsHost {
    void OnEnter();
    void OnExit();
    PreOsAction Step(bool kernelStopped);
}

public interface IUiSessionHost {
    void StartSession();
    void StopSession();
    UiHostAction Step();
}

public interface IDisplayModeController {
    DisplayOwnerMode CurrentMode { get; }
    int ScreenWidth { get; }
    int ScreenHeight { get; }
    DisplayInfo GetDisplayInfo();
    IReadOnlyList<DisplayResolution> GetAvailableResolutions();
    void ConfigurePreferredResolution(int? width, int? height);
    bool TrySelectResolution(int width, int height, out string message);
    void ClearPreferredResolution();
    void EnterBootMenu();
    void EnterPreOsConsole(Action? consoleRedrawCallback = null);
    void EnterGraphicalMode();
    void EnterHaltedScreen(string message);
    void DrainHardwareInput();
}
