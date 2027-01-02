#nullable enable
using System;
using System.Collections.Generic;
using Xunit;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.Kernel.Storage;
using yggdrasilKernel.UI.BootSplash;

namespace Yggdrasil.Core.Tests;

public sealed class BootSplashAndDriveSpaceTests {
    private static void WriteUInt32LE(byte[] buf, int offset, uint val) {
        buf[offset] = (byte)(val & 0xFFu);
        buf[offset + 1] = (byte)((val >> 8) & 0xFFu);
        buf[offset + 2] = (byte)((val >> 16) & 0xFFu);
        buf[offset + 3] = (byte)((val >> 24) & 0xFFu);
    }

    [Fact]
    public void CountFreeClustersInFatChunk_IgnoresReservedAndHighBits_AndFindsFirstFreeHint() {
        // 8 entries starting at cluster 0: 0,1 reserved; 2 used (0x0FFFFFF8); 3 free (0xF0000000 masked = 0);
        // 4 used (0x10000005); 5 free (0); 6 free (0); 7 beyond totalDataClusters=5 (maxClusterExclusive=7)
        byte[] chunk = new byte[8 * 4];
        WriteUInt32LE(chunk, 0 * 4, 0x0FFFFFF8u);
        WriteUInt32LE(chunk, 1 * 4, 0x0FFFFFFFu);
        WriteUInt32LE(chunk, 2 * 4, 0x0FFFFFF8u);
        WriteUInt32LE(chunk, 3 * 4, 0xF0000000u);
        WriteUInt32LE(chunk, 4 * 4, 0x10000005u);
        WriteUInt32LE(chunk, 5 * 4, 0u);
        WriteUInt32LE(chunk, 6 * 4, 0u);
        WriteUInt32LE(chunk, 7 * 4, 0u);

        uint hint = 0u;
        ulong free = Fat32SpaceParser.CountFreeClustersInFatChunk(chunk, firstClusterInChunk: 0UL, totalDataClusters: 5UL, ref hint);
        Assert.Equal(3UL, free);
        Assert.Equal(3u, hint);

        // Next chunk continuing at cluster 8 should count 0 because totalDataClusters=5 already ended.
        ulong extra = Fat32SpaceParser.CountFreeClustersInFatChunk(chunk, firstClusterInChunk: 8UL, totalDataClusters: 5UL, ref hint);
        Assert.Equal(0UL, extra);
    }

    [Fact]
    public void TryUpdateFsInfoSector_RoundTripsWithTryParseFsInfo_AndRejectsInvalidInputs() {
        Fat32BpbInfo bpb = new(512, 64, 32, 2, 209301470u, 25547u, 1, 3266400UL, 32768UL, 3266400UL * 32768UL);
        byte[] fsInfo = new byte[512];
        WriteUInt32LE(fsInfo, 0, 0x41615252u);
        WriteUInt32LE(fsInfo, 484, 0x61417272u);
        WriteUInt32LE(fsInfo, 488, 0xFFFFFFFFu);
        WriteUInt32LE(fsInfo, 492, 0xFFFFFFFFu);
        WriteUInt32LE(fsInfo, 508, 0xAA550000u);

        Assert.False(Fat32SpaceParser.TryParseFsInfo(fsInfo, bpb, out _, out _));
        Assert.False(Fat32SpaceParser.TryUpdateFsInfoSector(fsInfo, bpb, bpb.TotalClusters + 1UL, 3u));

        Assert.True(Fat32SpaceParser.TryUpdateFsInfoSector(fsInfo, bpb, 3000000UL, 42u));
        Assert.True(Fat32SpaceParser.TryParseFsInfo(fsInfo, bpb, out ulong totalBytes, out ulong freeBytes));
        Assert.Equal(bpb.TotalDataBytes, totalBytes);
        Assert.Equal(3000000UL * 32768UL, freeBytes);

        // Corrupt lead signature must reject update.
        WriteUInt32LE(fsInfo, 0, 0x12345678u);
        Assert.False(Fat32SpaceParser.TryUpdateFsInfoSector(fsInfo, bpb, 100UL, 3u));
    }

    [Fact]
    public void BootSplashView_PumpsDriveScan_TogglesLog_UsesSpinnerFontAndFallback_AndExitsToLock() {
        FakeVolumeService volumes = new(stepsRemaining: 2);
        FakeAssetService assets = new();
        FakeKernelLog log = new();
        FakeCompositor compositor = new(hasSpinnerFont: true);

        BootSplashView splash = new(assets, volumes, log, minimumDisplayMs: 1200);
        splash.OnEnter(compositor);

        DateTime t0 = new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        UiInputSnapshot emptyInput = new(0, 0, false, false, false, false, 0, false, Array.Empty<UiKeyPress>());

        // StartDriveScan -> PumpDriveScan (step 1 & 2) -> WarmLock -> WarmDesktop -> Ready
        Assert.Equal(UiTransitionIntent.None, splash.Update(emptyInput, t0).Intent);
        Assert.True(volumes.ScanRequested);
        Assert.Equal(UiTransitionIntent.None, splash.Update(emptyInput, t0.AddMilliseconds(40)).Intent);
        Assert.Contains("Scanning C:", splash.StatusText);

        // Toggle boot log overlay on Esc
        UiInputSnapshot escInput = new(0, 0, false, false, false, false, 0, false, new[] { new UiKeyPress(ConsoleKey.Escape, '\0', false, false, false, false) });
        splash.Update(escInput, t0.AddMilliseconds(80));
        Assert.True(splash.IsBootLogVisible);
        splash.Render(compositor);
        Assert.Equal(1, compositor.SpinnerGlyphCalls);
        Assert.Equal(0, compositor.FillCircleCalls);

        // Complete scan and asset warm stages
        splash.Update(emptyInput, t0.AddMilliseconds(120));
        splash.Update(emptyInput, t0.AddMilliseconds(160));
        splash.Update(emptyInput, t0.AddMilliseconds(200));
        splash.Update(emptyInput, t0.AddMilliseconds(240));
        Assert.Equal("Starting Yindows...", splash.StatusText);

        // Before minimumDisplayMs it stays on splash.
        Assert.Equal(UiTransitionIntent.None, splash.Update(emptyInput, t0.AddMilliseconds(600)).Intent);

        // After minimumDisplayMs it transitions to LockScreen.
        UiTransitionRequest done = splash.Update(emptyInput, t0.AddMilliseconds(1250));
        Assert.Equal(UiTransitionIntent.ShowLock, done.Intent);

        // Verify fallback vector spinner draws circles when boot spinner font is absent.
        FakeCompositor fallbackComp = new(hasSpinnerFont: false);
        splash.Render(fallbackComp);
        Assert.Equal(0, fallbackComp.SpinnerGlyphCalls);
        Assert.Equal(5, fallbackComp.FillCircleCalls);
    }

    [Fact]
    public void VolumeSpaceCoordinator_DistinguishesFailedFromFull_AndDiscardsStaleRemountScans() {
        ulong? activeKey = 0xAAUL;
        int cancelledCount = 0;
        VolumeSpaceCoordinator coord = new(_ => cancelledCount++);

        // Unknown initially.
        Assert.Equal(DriveSpaceState.Unknown, coord.GetInfo("C").State);
        Assert.False(coord.TryGetCachedSpace("C", out _, out _, out _));

        // Genuinely full disk: State == Known, FreeBytes == 0, TryGetCachedSpace == true.
        coord.SetKnown("C", 0xAAUL, totalBytes: 1024UL, freeBytes: 0UL);
        Assert.Equal(DriveSpaceState.Known, coord.GetInfo("C").State);
        Assert.True(coord.TryGetCachedSpace("C", out ulong fullTotal, out ulong fullFree, out bool fullScan));
        Assert.Equal(1024UL, fullTotal);
        Assert.Equal(0UL, fullFree);
        Assert.False(fullScan);

        // Failed scan retains total bytes for diagnostics but NEVER reports cached success as 100% full.
        long gen1 = coord.BeginScan("C", 0xAAUL, totalBytes: 2048UL);
        Assert.Equal(DriveSpaceState.Scanning, coord.GetInfo("C").State);
        Assert.True(coord.CompleteScan("C", 0xAAUL, gen1, totalBytes: 2048UL, freeBytes: 0UL, succeeded: false, _ => activeKey));
        DriveSpaceInfo failed = coord.GetInfo("C");
        Assert.Equal(DriveSpaceState.Failed, failed.State);
        Assert.Equal(2048UL, failed.TotalBytes);
        Assert.False(coord.TryGetCachedSpace("C", out _, out _, out _));

        // Remount under same letter cancels & discards stale scan before completion.
        long gen2 = coord.BeginScan("C", 0xAAUL, totalBytes: 4096UL);
        coord.Invalidate("C");
        Assert.Equal(1, cancelledCount);
        activeKey = 0xBBUL;
        Assert.False(coord.IsScanCurrent("C", 0xAAUL, gen2, _ => activeKey));
        Assert.False(coord.CompleteScan("C", 0xAAUL, gen2, totalBytes: 4096UL, freeBytes: 2048UL, succeeded: true, _ => activeKey));
        Assert.Equal(DriveSpaceState.Unknown, coord.GetInfo("C").State);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(80)]
    [InlineData(40)]
    public void BootMenuFormatting_FitsSingleRow_AndOverwritesLongerSeconds(int cols) {
        string ten = BootMenuFormatting.FormatCountdownLine("Yggdrasil OS (Live CD - Try or Install)", 10, cols);
        string nine = BootMenuFormatting.FormatCountdownLine("Yggdrasil OS (Live CD - Try or Install)", 9, cols);

        Assert.True(ten.Length < cols, $"Expected length < {cols}, got {ten.Length}: '{ten}'");
        Assert.True(nine.Length < cols, $"Expected length < {cols}, got {nine.Length}: '{nine}'");
        Assert.Equal(ten.Length, nine.Length);
        Assert.Contains("10s", ten);
        Assert.Contains("9s", nine);
    }

    private sealed class FakeVolumeService : ISystemVolumeService {
        private int _stepsRemaining;
        public bool ScanRequested { get; private set; }
        public FakeVolumeService(int stepsRemaining) {
            _stepsRemaining = stepsRemaining;
        }
        public bool HasSystemVolume => true;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => @"C:\";
        public IReadOnlyList<string> GetMountedDriveRoots() => new[] { @"C:\" };
        public bool IsDriveReadOnly(string driveRootOrPath) => false;
        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) { totalBytes = 1; freeBytes = 1; return true; }
        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) { totalBytes = 1; freeBytes = 1; isScanning = _stepsRemaining > 0; return true; }
        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { ScanRequested = true; }
        public bool HasPendingDriveSpaceScans => _stepsRemaining > 0;
        public bool PumpDriveSpaceScanStep(int maxChunks = 2) {
            if (_stepsRemaining > 0) {
                _stepsRemaining--;
                return true;
            }
            return false;
        }
        public string? GetActiveDriveSpaceScanStatus() => _stepsRemaining > 0 ? $"Scanning C:\\ ({(2 - _stepsRemaining) * 50}%)..." : null;
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
    }

    private sealed class FakeAssetService : IAssetService {
        public BackgroundSettings GetDesktopBackgroundSettings() => new(BackgroundMode.SolidColor, 0xFF005A9Eu, string.Empty);
        public BackgroundSettings GetLockScreenBackgroundSettings() => new(BackgroundMode.SolidColor, 0xFF004275u, string.Empty);
        public bool SetDesktopBackgroundImage(string path, out string error) { error = string.Empty; return true; }
        public bool SetDesktopBackgroundColor(string hexColor, out string error) { error = string.Empty; return true; }
        public bool SetLockBackgroundImage(string path, out string error) { error = string.Empty; return true; }
        public bool SetLockBackgroundColor(string hexColor, out string error) { error = string.Empty; return true; }
        public AssetLoadResult LoadFontBytes() => new(UiAssetKind.Font, false, string.Empty, null, 0, 0, null, "fallback");
        public AssetLoadResult LoadCursorImage() => new(UiAssetKind.Cursor, false, string.Empty, null, 0, 0, null, "fallback");
        public AssetLoadResult LoadStartLogoImage() => new(UiAssetKind.StartLogo, false, string.Empty, null, 0, 0, null, "fallback");
        public AssetLoadResult LoadWallpaperImage(UiAssetKind kind, string path) => new(kind, false, path, null, 0, 0, null, "fallback");
    }

    private sealed class FakeKernelLog : IKernelLog {
        private readonly List<LogEntry> _entries = new() {
            new LogEntry(DateTime.UtcNow, LogLevel.Info, "Boot", "Kernel initialized."),
            new LogEntry(DateTime.UtcNow, LogLevel.Warning, "Storage", "FSInfo unknown on C:\\, queuing scan."),
        };
        public void Log(LogLevel level, string source, string message) => _entries.Add(new LogEntry(DateTime.UtcNow, level, source, message));
        public void Debug(string source, string message) => Log(LogLevel.Debug, source, message);
        public void Info(string source, string message) => Log(LogLevel.Info, source, message);
        public void Warning(string source, string message) => Log(LogLevel.Warning, source, message);
        public void Error(string source, string message) => Log(LogLevel.Error, source, message);
        public IReadOnlyList<LogEntry> GetRecentEntries(int maxCount = 512) => _entries;
        public void AttachSink(IKernelLogSink sink) { }
        public void DetachSink() { }
    }

    private sealed class FakeCompositor : ICompositor {
        public FakeCompositor(bool hasSpinnerFont) { HasBootSpinnerFont = hasSpinnerFont; }
        public int SpinnerGlyphCalls { get; private set; }
        public int FillCircleCalls { get; private set; }
        public int Width => 1280;
        public int Height => 720;
        public bool IsDirty => false;
        public UiRect DirtyBounds => default;
        public bool HasTrueTypeFont => false;
        public bool HasBootSpinnerFont { get; }
        public int ScalePercent => 100;
        public int? CustomScalePercent => null;
        public void SetScaleOverride(int? scalePercent) { }
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => logicalPx;
        public int ScaleFont(int logicalPx) => logicalPx;
        public void SetClipRect(UiRect? clipRect) { }
        public void BindDisplay() { }
        public void UnbindDisplay() { }
        public void SetFontBytes(byte[]? ttfBytes) { }
        public void DrawBootSpinnerGlyph(int frameIndex, int centerX, int centerY, int fontSize, uint argb) => SpinnerGlyphCalls++;
        public void SetCursorImage(int[] argbPixels, int width, int height) { }
        public void SetSolidBackground(uint argb) { }
        public void SetWallpaper(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0) { }
        public void Invalidate(UiRect rect) { }
        public void InvalidateAll() { }
        public void DrawBackground(UiRect rect) { }
        public void FillRect(UiRect rect, uint argb) { }
        public void DrawRectOutline(UiRect rect, uint argb, int thickness = 1) { }
        public void FillCircle(int centerX, int centerY, int radius, uint argb) => FillCircleCalls++;
        public void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels) { }
        public void DrawScaledArgbImage(int x, int y, int dstWidth, int dstHeight, int srcWidth, int srcHeight, int[] argbPixels) { }
        public void DrawText(string text, int x, int y, int fontSize, uint argb) { }
        public int MeasureTextWidth(string text, int fontSize) => text.Length * 8;
        public int MeasureTextHeight(int fontSize) => fontSize + 2;
        public void Present(int cursorX, int cursorY) { }
        public void PaceIdleFrame() { }
    }
}
