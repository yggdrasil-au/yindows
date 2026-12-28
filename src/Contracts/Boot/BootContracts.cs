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
    OpenGraphicalBootMenu,
    Shutdown,
}

public enum UiHostAction {
    Continue,
    ReturnToPreOs,
    Reboot,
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

public readonly struct EdidInfo {
    public EdidInfo(
        string manufacturerId,
        ushort productCode,
        int manufactureWeek,
        int manufactureYear,
        byte versionMajor,
        byte versionMinor,
        int widthCm,
        int heightCm,
        int preferredWidth,
        int preferredHeight,
        int preferredRefreshHz,
        string monitorName,
        string serialNumber,
        int rawLengthBytes
    ) {
        ManufacturerId = manufacturerId;
        ProductCode = productCode;
        ManufactureWeek = manufactureWeek;
        ManufactureYear = manufactureYear;
        VersionMajor = versionMajor;
        VersionMinor = versionMinor;
        WidthCm = widthCm;
        HeightCm = heightCm;
        PreferredWidth = preferredWidth;
        PreferredHeight = preferredHeight;
        PreferredRefreshHz = preferredRefreshHz;
        MonitorName = monitorName;
        SerialNumber = serialNumber;
        RawLengthBytes = rawLengthBytes;
    }

    public string ManufacturerId { get; }
    public ushort ProductCode { get; }
    public int ManufactureWeek { get; }
    public int ManufactureYear { get; }
    public byte VersionMajor { get; }
    public byte VersionMinor { get; }
    public int WidthCm { get; }
    public int HeightCm { get; }
    public int PreferredWidth { get; }
    public int PreferredHeight { get; }
    public int PreferredRefreshHz { get; }
    public string MonitorName { get; }
    public string SerialNumber { get; }
    public int RawLengthBytes { get; }
}

public static class EdidParser {
    public static bool TryParse(ReadOnlySpan<byte> data, out EdidInfo info) {
        info = default;
        if (data.Length < 128) {
            return false;
        }

        if (data[0] != 0x00 || data[1] != 0xFF || data[2] != 0xFF || data[3] != 0xFF
            || data[4] != 0xFF || data[5] != 0xFF || data[6] != 0xFF || data[7] != 0x00) {
            return false;
        }

        ushort pnpRaw = (ushort)((data[8] << 8) | data[9]);
        string manufacturerId = new(new[] {
            DecodePnpLetter((pnpRaw >> 10) & 0x1F),
            DecodePnpLetter((pnpRaw >> 5) & 0x1F),
            DecodePnpLetter(pnpRaw & 0x1F),
        });

        ushort productCode = (ushort)(data[10] | (data[11] << 8));
        int manufactureWeek = data[16];
        int manufactureYear = 1990 + data[17];
        byte versionMajor = data[18];
        byte versionMinor = data[19];
        int widthCm = data[21];
        int heightCm = data[22];

        int preferredWidth = 0;
        int preferredHeight = 0;
        int preferredRefreshHz = 0;
        int pixelClock10kHz = data[54] | (data[55] << 8);
        if (pixelClock10kHz > 0) {
            int hActive = data[56] | ((data[58] & 0xF0) << 4);
            int hBlank = data[57] | ((data[58] & 0x0F) << 8);
            int vActive = data[59] | ((data[61] & 0xF0) << 4);
            int vBlank = data[60] | ((data[61] & 0x0F) << 8);
            if (hActive > 0 && vActive > 0) {
                preferredWidth = hActive;
                preferredHeight = vActive;
                long totalPixels = (long)(hActive + hBlank) * (vActive + vBlank);
                if (totalPixels > 0) {
                    long pixelClockHz = (long)pixelClock10kHz * 10000L;
                    preferredRefreshHz = (int)((pixelClockHz + totalPixels / 2) / totalPixels);
                }
            }
        }

        string monitorName = string.Empty;
        string serialNumber = string.Empty;
        for (int offset = 54; offset <= 108; offset += 18) {
            if (data[offset] != 0 || data[offset + 1] != 0 || data[offset + 2] != 0) {
                continue;
            }

            byte tag = data[offset + 3];
            if (tag == 0xFC && monitorName.Length == 0) {
                monitorName = ReadDescriptorAscii(data.Slice(offset + 5, 13));
            } else if (tag == 0xFF && serialNumber.Length == 0) {
                serialNumber = ReadDescriptorAscii(data.Slice(offset + 5, 13));
            }
        }

        info = new EdidInfo(
            manufacturerId,
            productCode,
            manufactureWeek,
            manufactureYear,
            versionMajor,
            versionMinor,
            widthCm,
            heightCm,
            preferredWidth,
            preferredHeight,
            preferredRefreshHz,
            monitorName,
            serialNumber,
            data.Length
        );
        return true;
    }

    private static char DecodePnpLetter(int code) {
        return code >= 1 && code <= 26 ? (char)('A' + code - 1) : '?';
    }

    private static string ReadDescriptorAscii(ReadOnlySpan<byte> slice) {
        char[] chars = new char[slice.Length];
        int length = 0;
        for (int index = 0; index < slice.Length; index++) {
            byte value = slice[index];
            if (value == 0x00 || value == 0x0A) {
                break;
            }
            if (value >= 0x20 && value <= 0x7E) {
                chars[length++] = (char)value;
            }
        }

        return length > 0 ? new string(chars, 0, length).Trim() : string.Empty;
    }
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
        int? preferredHeight,
        string nodePath = "",
        int pitchBytes = 0,
        int refreshRateHz = 0,
        int availableModeCount = 0,
        bool supportsHardwareCursor = false,
        string colorFormat = "",
        ulong framebufferSizeBytes = 0,
        EdidInfo? edid = null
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
        NodePath = nodePath;
        PitchBytes = pitchBytes;
        RefreshRateHz = refreshRateHz;
        AvailableModeCount = availableModeCount;
        SupportsHardwareCursor = supportsHardwareCursor;
        ColorFormat = colorFormat;
        FramebufferSizeBytes = framebufferSizeBytes;
        Edid = edid;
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
    public string NodePath { get; }
    public int PitchBytes { get; }
    public int RefreshRateHz { get; }
    public int AvailableModeCount { get; }
    public bool SupportsHardwareCursor { get; }
    public string ColorFormat { get; }
    public ulong FramebufferSizeBytes { get; }
    public EdidInfo? Edid { get; }
}

public interface IPreOsHost {
    void OnEnter();
    void OnExit();
    PreOsAction Step(bool kernelStopped);
}

public interface IUiSessionHost {
    void StartSession();
    void StartBootMenu();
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
