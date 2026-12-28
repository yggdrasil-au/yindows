#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
using yggdrasilKernel.Apps.DiskManagement;
using yggdrasilKernel.Apps.KeyboardDebugger;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace Yggdrasil.Core.Tests;

public sealed class Phase27Tests {
    private sealed class FakeCompositor : ICompositor {
        public int Width => 1280;
        public int Height => 720;
        public bool IsDirty => true;
        public UiRect DirtyBounds => new(0, 0, Width, Height);
        public bool HasTrueTypeFont => false;
        public int ScalePercent => 100;
        public int? CustomScalePercent => 100;
        public List<string> DrawnTexts { get; } = new();
        public List<(UiRect Rect, uint Color)> FilledRects { get; } = new();
        public void SetScaleOverride(int? scalePercent) { }
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => logicalPx;
        public int ScaleFont(int logicalPx) => Math.Max(11, logicalPx);
        public void SetClipRect(UiRect? clipRect) { }
        public void BindDisplay() { }
        public void UnbindDisplay() { }
        public void SetFontBytes(byte[]? ttfBytes) { }
        public void SetCursorImage(int[] argbPixels, int width, int height) { }
        public void SetSolidBackground(uint argb) { }
        public void SetWallpaper(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0) { }
        public void Invalidate(UiRect rect) { }
        public void InvalidateAll() { }
        public void DrawBackground(UiRect rect) { }
        public void FillRect(UiRect rect, uint argb) => FilledRects.Add((rect, argb));
        public void DrawRectOutline(UiRect rect, uint argb, int thickness = 1) { }
        public void FillCircle(int centerX, int centerY, int radius, uint argb) { }
        public void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels) { }
        public void DrawScaledArgbImage(int x, int y, int dstWidth, int dstHeight, int srcWidth, int srcHeight, int[] argbPixels) { }
        public void DrawText(string text, int x, int y, int fontSize, uint argb) => DrawnTexts.Add(text);
        public int MeasureTextWidth(string text, int fontSize) => text.Length * Math.Max(6, fontSize / 2);
        public int MeasureTextHeight(int fontSize) => Math.Max(12, fontSize + 2);
        public void Present(int cursorX, int cursorY) { }
        public void PaceIdleFrame() { }
    }

    private sealed class FakeWindowHost : IWindowHost {
        public int WindowId => 1;
        public string Title { get; private set; } = string.Empty;
        public int InvalidateCount { get; private set; }
        public void Invalidate() => InvalidateCount++;
        public void SetTitle(string title) => Title = title;
        public void RequestClose() { }
        public void RequestDisplayRefresh() { }
        public void RequestDesktopBackgroundRefresh() { }
    }

    private sealed class FakeDiskMgmtService : IDiskManagementService {
        public bool Rescanned { get; private set; }
        public string? LastAssignedLetter { get; private set; }
        public PhysicalDiskInfo[] GetPhysicalDisks() => Array.Empty<PhysicalDiskInfo>();
        public bool PrepareAndFormatDisk(int diskIndex, out string? assignedDriveLetter, out string message) {
            assignedDriveLetter = "C";
            message = "Formatted";
            return true;
        }
        public DiskDetailInfo[] GetDetailedDiskInventory() => new[] {
            new DiskDetailInfo(
                0, "sata0", "Basic", "GPT", "Online", 512, 209715200, 100UL * 1024 * 1024 * 1024, 100UL * 1024 * 1024 * 1024, 0,
                false, false, true, true,
                new[] {
                    new PartitionDetailInfo(0, "sata0p0", "EFI System", "FAT32", null, string.Empty, "Healthy (EFI System Partition)", 2048, 204800, 100UL * 1024 * 1024, 0, false, true, true, false, 4),
                    new PartitionDetailInfo(1, "sata0p1", "Primary", "FAT32", "C", "Yindows", "Healthy (Boot, Primary)", 413696, 209301470, 99UL * 1024 * 1024 * 1024, 80UL * 1024 * 1024 * 1024, false, true, false, false, 1),
                }
            ),
        };
        public bool TryAssignDriveLetter(int diskIndex, int partitionIndex, string newDriveLetter, out string message) {
            LastAssignedLetter = newDriveLetter;
            message = $"Assigned {newDriveLetter}:\\";
            return true;
        }
        public void RescanDisks() => Rescanned = true;
    }

    private sealed class FakeAssetService : IAssetService {
        private readonly string? _mscXml;
        public FakeAssetService(string? mscXml = null) => _mscXml = mscXml;
        public BackgroundSettings GetDesktopBackgroundSettings() => new(BackgroundMode.SolidColor, 0xFF005A9Eu, string.Empty);
        public BackgroundSettings GetLockScreenBackgroundSettings() => new(BackgroundMode.SolidColor, 0xFF004275u, string.Empty);
        public bool SetDesktopBackgroundImage(string path, out string error) { error = string.Empty; return true; }
        public bool SetDesktopBackgroundColor(string hexColor, out string error) { error = string.Empty; return true; }
        public bool SetLockBackgroundImage(string path, out string error) { error = string.Empty; return true; }
        public bool SetLockBackgroundColor(string hexColor, out string error) { error = string.Empty; return true; }
        public bool TryReadTextAsset(string path, out string content) {
            if (_mscXml is not null && path.EndsWith("diskmgmt.msc", StringComparison.OrdinalIgnoreCase)) {
                content = _mscXml;
                return true;
            }
            content = string.Empty;
            return false;
        }
        public AssetLoadResult LoadFontBytes() => new(UiAssetKind.Font, false, string.Empty, null, 0, 0, null, string.Empty);
        public AssetLoadResult LoadCursorImage() => new(UiAssetKind.Cursor, false, string.Empty, null, 0, 0, null, string.Empty);
        public AssetLoadResult LoadStartLogoImage() => new(UiAssetKind.StartLogo, false, string.Empty, null, 0, 0, null, string.Empty);
        public AssetLoadResult LoadWallpaperImage(UiAssetKind kind, string path) => new(kind, false, path, null, 0, 0, null, string.Empty);
    }

    private sealed class FakeVolumeService : ISystemVolumeService {
        public bool HasSystemVolume => true;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => @"C:\";
        public IReadOnlyList<string> GetMountedDriveRoots() => new[] { @"C:\" };
        public bool IsDriveReadOnly(string driveRootOrPath) => false;
        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) { totalBytes = 0; freeBytes = 0; return false; }
        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) { totalBytes = 0; freeBytes = 0; isScanning = false; return false; }
        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
    }

    [Fact]
    public void MscConsoleParser_CreateDefault_MatchesDiskMgmtLayoutAndColors() {
        DiskManagementMscDocument doc = DiskManagementMscDocument.CreateDefault();
        Assert.Equal("2.0", doc.ConsoleVersion);
        Assert.Equal(145, doc.ScopePaneWidth);
        Assert.Equal(new[] { 106, 95, 92, 145, 69, 109, 100 }, doc.DiskListColumnWidths);
        Assert.Equal(new[] { 129, 76, 68, 86, 77, 96, 66, 91, 120, 77 }, doc.VolumeListColumnWidths);
        Assert.Equal(new[] { 2, 2, 1712, 1701 }, doc.TrailingMetrics);
        Assert.Equal(0xFF000080u, doc.GetArgbForRegionType(1)); // Primary partition (navy)
        Assert.Equal(0xFF008000u, doc.GetArgbForRegionType(2)); // Extended partition (green)
        Assert.Equal(0xFF0000FFu, doc.GetArgbForRegionType(4)); // Logical drive (blue)
        Assert.Equal(0xFF008080u, doc.GetArgbForRegionType(24)); // Striped (teal)
        Assert.Equal(0xFF800000u, doc.GetArgbForRegionType(23)); // Mirrored (maroon)
        Assert.Equal(0xFF00FFFFu, doc.GetArgbForRegionType(25)); // RAID-5 (cyan)
    }

    [Fact]
    public void MscConsoleParser_ParsesRealHostDiskMgmtMsc_WhenPresent() {
        string path = @"C:\Windows\System32\diskmgmt.msc";
        if (!File.Exists(path)) {
            return;
        }
        string xml = File.ReadAllText(path);
        DiskManagementMscDocument doc = MscConsoleParser.ParseDiskManagementMsc(xml);
        Assert.True(doc.LoadedFromFile);
        Assert.Equal("2.0", doc.ConsoleVersion);
        Assert.Equal("{A16FA831-080B-437D-AD11-960E96651AFE}", doc.ConsoleFileId);
        Assert.Equal(11, doc.Blobs.Length);
        Assert.Equal(1, doc.ViewVersion);
        Assert.Equal(2, doc.ViewFlags);
        Assert.Equal(new[] { 106, 95, 92, 145, 69, 109, 100 }, doc.DiskListColumnWidths);
        Assert.Equal(new[] { 70, 49, 55, 103, 58, 73, 100 }, doc.DiskListSecondaryWidths);
        Assert.Equal(new[] { 129, 76, 68, 86, 77, 96, 66, 91, 120, 77 }, doc.VolumeListColumnWidths);
        Assert.Equal(new[] { 91, 50, 38, 65, 55, 67, 47, 91, 86, 59 }, doc.VolumeListSecondaryWidths);
        Assert.Equal(new[] { 2, 2, 1712, 1701 }, doc.TrailingMetrics);
        Assert.NotNull(doc.SmallIcon);
        Assert.NotNull(doc.LargeIcon);
    }

    [Fact]
    public void KeyDebugLogService_TracksHighlights_UpgradesCombos_AndClearsIndependently() {
        DateTime now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        KeyDebugLogService log = new(() => now);

        log.RecordKeyEvent("E", ConsoleKey.E, '\0', false, false, false, false, true);
        Assert.True(log.IsKeyHighlighted("E"));
        Assert.Single(log.GetKeyPressEntries());
        Assert.Single(log.GetComboEntries());
        Assert.False(log.GetComboEntries()[0].HandledByOs);

        // Upgrade same raw chord to handled OS action.
        log.RecordCombination("Win+E", "Open File Explorer", true);
        Assert.Single(log.GetComboEntries());
        Assert.True(log.GetComboEntries()[0].HandledByOs);
        Assert.Equal("Open File Explorer", log.GetComboEntries()[0].ActionLabel);

        // Independent clears.
        log.ClearKeyPressLog();
        Assert.Empty(log.GetKeyPressEntries());
        Assert.Single(log.GetComboEntries());

        log.ClearComboLog();
        Assert.Empty(log.GetComboEntries());

        // Highlight expiry after 450 ms.
        now = now.AddMilliseconds(500);
        Assert.False(log.IsKeyHighlighted("E"));
    }

    [Fact]
    public void KeyboardDebuggerClient_RendersBothLogPanelsAndKeyboard() {
        KeyDebugLogService log = new();
        log.RecordKeyEvent("A", ConsoleKey.A, 'a', false, false, false, false, false);
        log.RecordCombination("Ctrl+Shift+Esc", "Open System Monitor", true);

        KeyboardDebuggerClient client = new(log);
        FakeHost host = new();
        FakeCompositor comp = new();
        client.OnOpen(host, new UiRect(0, 0, 960, 590));
        client.Render(comp, new UiRect(0, 0, 960, 590), isFocused: true);

        Assert.Contains(comp.DrawnTexts, t => t.Contains("Key Presses (1)", StringComparison.Ordinal));
        Assert.Contains(comp.DrawnTexts, t => t.Contains("Detected Combinations (1)", StringComparison.Ordinal));
        Assert.Contains(comp.DrawnTexts, t => t.Contains("Win", StringComparison.Ordinal));
    }

    [Fact]
    public void DiskManagementClient_LoadsInventoryAndRendersMscLegend() {
        FakeDiskMgmtService diskMgmt = new();
        FakeAssetService assets = new();
        FakeVolumeService vols = new();
        DiskManagementClient client = new(diskMgmt, assets, vols);
        FakeHost host = new();
        FakeCompositor comp = new();

        client.OnOpen(host, new UiRect(0, 0, 980, 600));
        Assert.Equal(1, client.DiskCount);
        Assert.Equal(2, client.VolumeRowCount);

        client.Render(comp, new UiRect(0, 0, 980, 600), isFocused: true);
        Assert.Contains(comp.DrawnTexts, t => t.Contains("Disk 0", StringComparison.Ordinal));
        Assert.Contains(comp.DrawnTexts, t => t.Contains("Primary partition", StringComparison.Ordinal));
        // Confirm exact Blob[6] primary partition navy top bar was rendered.
        Assert.Contains(comp.FilledRects, r => r.Color == 0xFF000080u);
    }

    [Fact]
    public void DiskManagementClient_LogScaledDiskWidths_AreMonotonicAndRespectFloor() {
        ulong oneHundredGiB = 100UL * 1024 * 1024 * 1024;
        ulong sixtyFourMiB = 64UL * 1024 * 1024;
        ulong twentyMiB = 20UL * 1024 * 1024;

        int maxW = DiskManagementClient.ComputeLogScaledDiskWidth(oneHundredGiB, oneHundredGiB, 700, 140);
        int midW = DiskManagementClient.ComputeLogScaledDiskWidth(sixtyFourMiB, oneHundredGiB, 700, 140);
        int smallW = DiskManagementClient.ComputeLogScaledDiskWidth(twentyMiB, oneHundredGiB, 700, 140);
        int equalW = DiskManagementClient.ComputeLogScaledDiskWidth(sixtyFourMiB, sixtyFourMiB, 700, 140);
        int floorW = DiskManagementClient.ComputeLogScaledDiskWidth(1024UL, oneHundredGiB, 700, 140);

        Assert.Equal(700, maxW);
        Assert.Equal(700, equalW);
        Assert.True(midW < maxW && midW > smallW, $"Expected {smallW} < {midW} < {maxW}");
        Assert.Equal(140, floorW);
    }

    [Fact]
    public void DiskManagementClient_LogScaledRegionWidths_SumExactlyAndKeepSmallPartitionsReadable() {
        PartitionDetailInfo[] parts = {
            new(0, "p0", "ESP", "FAT32", null, string.Empty, "Healthy", 2048, 204800, 100UL * 1024 * 1024, 0, false, true, true, false, 4),
            new(1, "p1", "Primary", "FAT32", "C", "Yindows", "Healthy", 413696, 209301470, 100UL * 1024 * 1024 * 1024, 0, false, true, false, false, 1),
        };

        int usable = 680;
        int[] widths = DiskManagementClient.ComputeLogScaledRegionWidths(parts, usable, 58);

        Assert.Equal(2, widths.Length);
        Assert.Equal(usable, widths[0] + widths[1]);
        Assert.True(widths[1] > widths[0], $"Expected 100 GiB bar ({widths[1]}) > 100 MiB bar ({widths[0]})");
        // Logarithmic share for 100 MiB beside 100 GiB should be far larger than linear 0.1% (~1 px).
        Assert.True(widths[0] >= 180, $"Expected 100 MiB log-scaled bar to be readable (>=180 px), got {widths[0]}");
    }

    private sealed class MultiUnallocDiskMgmtService : IDiskManagementService {
        public PhysicalDiskInfo[] GetPhysicalDisks() => Array.Empty<PhysicalDiskInfo>();
        public bool PrepareAndFormatDisk(int diskIndex, out string? assignedDriveLetter, out string message) {
            assignedDriveLetter = "C";
            message = "Formatted";
            return true;
        }
        public DiskDetailInfo[] GetDetailedDiskInventory() {
            List<DiskDetailInfo> list = new();
            list.Add(new DiskDetailInfo(
                0, "sata0", "Basic", "GPT", "Online", 512, 209715200, 100UL * 1024 * 1024 * 1024, 90UL * 1024 * 1024 * 1024, 10UL * 1024 * 1024 * 1024,
                false, false, true, true,
                new[] {
                    new PartitionDetailInfo(-1, "Unallocated", "Unallocated", string.Empty, null, string.Empty, "Unallocated", 2048, 20480, 10UL * 1024 * 1024, 10UL * 1024 * 1024, false, false, false, true, 0),
                    new PartitionDetailInfo(0, "sata0p0", "Primary", "FAT32", "C", "Yindows", "Healthy", 22528, 188743680, 90UL * 1024 * 1024 * 1024, 80UL * 1024 * 1024 * 1024, false, true, false, false, 1),
                    new PartitionDetailInfo(-1, "Unallocated", "Unallocated", string.Empty, null, string.Empty, "Unallocated", 188766208, 20948992, 10UL * 1024 * 1024 * 1024, 10UL * 1024 * 1024 * 1024, false, false, false, true, 0),
                }
            ));
            for (int d = 1; d <= 5; d++) {
                list.Add(new DiskDetailInfo(
                    d, $"sata{d}", "Basic", "RAW", "Online", 512, 204800, 100UL * 1024 * 1024, 0, 100UL * 1024 * 1024,
                    false, false, true, false,
                    new[] {
                        new PartitionDetailInfo(-1, "Unallocated", "Unallocated", string.Empty, null, string.Empty, "Not Initialized", 0, 204800, 100UL * 1024 * 1024, 100UL * 1024 * 1024, false, false, false, true, 0),
                    }
                ));
            }
            return list.ToArray();
        }
    }

    [Fact]
    public void DiskManagementClient_AllowsSelectingUnallocatedSpaceAndScrollsWindowsDirection() {
        MultiUnallocDiskMgmtService diskMgmt = new();
        FakeAssetService assets = new();
        FakeVolumeService vols = new();
        DiskManagementClient client = new(diskMgmt, assets, vols);
        FakeHost host = new();
        FakeCompositor comp = new();

        UiRect bounds = new(0, 0, 980, 600);
        client.OnOpen(host, bounds);
        client.Render(comp, bounds, isFocused: true);

        // Locate the first rendered unallocated card (top strip is black 0xFF000000u).
        UiRect? firstUnallocRect = null;
        for (int i = 0; i < comp.FilledRects.Count; i++) {
            var (rect, color) = comp.FilledRects[i];
            if (color == 0xFF000000u && rect.Height == 14 && rect.Y < 400) {
                firstUnallocRect = rect;
                break;
            }
        }
        Assert.NotNull(firstUnallocRect);

        // Click the unallocated space card.
        UiInputSnapshot clickUnalloc = new(firstUnallocRect!.Value.X + 8, firstUnallocRect.Value.Y + 24, true, true, false, false, 0, false, Array.Empty<UiKeyPress>());
        client.Update(clickUnalloc, DateTime.UtcNow, isFocused: true);

        Assert.Equal(0, client.SelectedDiskIndex);
        Assert.Equal(0, client.SelectedSlotIndex);
        Assert.True(client.IsSelectedRegionUnallocated);

        // Re-render and confirm selected fill color (0xFF28374Au) was drawn.
        comp.FilledRects.Clear();
        client.Render(comp, bounds, isFocused: true);
        Assert.Contains(comp.FilledRects, r => r.Color == 0xFF28374Au);

        // Windows scroll direction: negative ScrollDelta = wheel down = offset increases.
        int bottomX = 400;
        int bottomY = 400;
        client.Update(new UiInputSnapshot(bottomX, bottomY, false, false, false, false, -1, false, Array.Empty<UiKeyPress>()), DateTime.UtcNow, isFocused: true);
        Assert.Equal(1, client.DiskScrollOffset);

        // Positive ScrollDelta = wheel up = offset decreases.
        client.Update(new UiInputSnapshot(bottomX, bottomY, false, false, false, false, 1, false, Array.Empty<UiKeyPress>()), DateTime.UtcNow, isFocused: true);
        Assert.Equal(0, client.DiskScrollOffset);
    }

    [Fact]
    public void StartMenuLayout_FitsSixAppTilesAtBaseline() {
        DesktopLayout layout = DesktopLayout.Create(1280, 720, 100);
        Assert.True(layout.StartMenuRect.Y >= 0);
        Assert.True(layout.AppsPlaceholderRect.Height >= 300);
    }

    private sealed class FakeHost : IWindowHost {
        public int WindowId => 1;
        public void Invalidate() { }
        public void SetTitle(string title) { }
        public void RequestClose() { }
        public void RequestDisplayRefresh() { }
        public void RequestDesktopBackgroundRefresh() { }
    }
}
