#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Xunit;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Registry;
using yggdrasilKernel.OS.Session;
using yggdrasilKernel.UI.BootMenu;

namespace Yggdrasil.Core.Tests;

public sealed class BootTargetSelectionTests {
    [Fact]
    public void DiscoverBootEntries_DefaultsToInstalledOsOverLiveCd_AndFallsBackToLiveWhenNoInstall() {
        FakeVolumeService volumes = new(new[] { @"E:\", @"C:\" }, new[] { @"E:\" });
        FakeFileSystem fs = new();
        FakeLiveAssets liveAssets = new();

        BootEnvironmentService env = new(() => "yggdrasil.boot=live", volumes, fs, liveAssets);
        env.Refresh();

        BootEntry liveOnlyDefault = env.GetDefaultBootEntry();
        Assert.Equal(BootEntryKind.YggdrasilLive, liveOnlyDefault.Kind);
        Assert.Equal("live", liveOnlyDefault.Id);

        fs.Files[@"C:\Yindows\install.meta"] = Encoding.UTF8.GetBytes("YINSTALL01\nInstalledUtc=2026-12-24T00:00:00Z\n");
        env.Refresh();

        IReadOnlyList<BootEntry> entries = env.DiscoverBootEntries();
        Assert.Equal(BootEntryKind.YggdrasilInstalled, entries[0].Kind);
        Assert.Equal("installed:C", entries[0].Id);
        Assert.True(entries[0].IsDefault);
        Assert.Contains(entries, e => e.Id == "live" && !e.IsDefault);
        Assert.Contains(entries, e => e.Id == "preos" && !e.IsDefault);
    }

    [Fact]
    public void DiscoverBootEntries_FlagsForeignOperatingSystemsAsNonBootablePreview() {
        FakeVolumeService volumes = new(new[] { @"C:\", @"D:\", @"F:\" }, Array.Empty<string>());
        FakeFileSystem fs = new();
        fs.Files[@"C:\Yindows\install.meta"] = Encoding.UTF8.GetBytes("YINSTALL01\n");
        fs.Files[@"D:\Windows\System32\ntoskrnl.exe"] = new byte[] { 0x4D, 0x5A };
        fs.Files[@"F:\etc\os-release"] = Encoding.UTF8.GetBytes("NAME=Linux\n");

        BootEnvironmentService env = new(() => "yggdrasil.boot=live", volumes, fs, new FakeLiveAssets());
        env.Refresh();

        IReadOnlyList<BootEntry> entries = env.DiscoverBootEntries();
        BootEntry win = Assert.Single(entries, e => e.Kind == BootEntryKind.ForeignWindows);
        BootEntry linux = Assert.Single(entries, e => e.Kind == BootEntryKind.ForeignLinux);
        Assert.False(win.IsBootable);
        Assert.False(linux.IsBootable);

        Assert.False(env.TrySelectBootEntry(win.Id, out string winErr));
        Assert.Contains("not yet supported", winErr, StringComparison.OrdinalIgnoreCase);
        Assert.False(env.TrySelectBootEntry(linux.Id, out string linuxErr));
        Assert.Contains("not yet supported", linuxErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TrySelectAndSetDefaultBootEntry_SwitchPreferredDrive_AndPersistRegistryOverride() {
        FakeVolumeService volumes = new(new[] { @"C:\", @"D:\" }, Array.Empty<string>());
        FakeFileSystem fs = new();
        fs.Files[@"C:\Yindows\install.meta"] = Encoding.UTF8.GetBytes("YINSTALL01\n");

        OsRegistryService registry = new(volumes, fs);
        registry.Load();

        BootEnvironmentService env = new(() => "yggdrasil.boot=live", volumes, fs, new FakeLiveAssets(), registry: registry);
        env.Refresh();

        Assert.True(env.TrySelectBootEntry("installed:C", out _));
        Assert.Equal(@"C:\", volumes.PreferredDrive);
        Assert.Equal(OsBootMode.Installed, env.GetInfo().Mode);
        Assert.False(env.GetInfo().IsLiveBootMedia);

        Assert.True(env.TrySelectBootEntry("live", out _));
        Assert.Null(volumes.PreferredDrive);
        Assert.True(env.GetInfo().IsLiveBootMedia);

        Assert.True(env.TrySetDefaultBootEntry("live", out _));
        Assert.Equal("live", registry.GetString(OsRegistryKeys.BootDefaultEntryId));
        Assert.Equal("live", env.GetDefaultBootEntry().Id);

        Assert.True(env.TrySetDefaultBootEntry("auto", out _));
        Assert.Equal("installed:C", env.GetDefaultBootEntry().Id);
    }

    [Fact]
    public void BootMenuView_RendersWithValidFonts_AndSelectsInstalledDefault() {
        FakeVolumeService volumes = new(new[] { @"C:\" }, Array.Empty<string>());
        FakeFileSystem fs = new();
        fs.Files[@"C:\Yindows\install.meta"] = Encoding.UTF8.GetBytes("YINSTALL01\n");

        BootEnvironmentService env = new(() => "yggdrasil.boot=live", volumes, fs, new FakeLiveAssets());
        env.Refresh();

        BootEntry? applied = null;
        BootMenuView view = new(env, entry => applied = entry);
        FakeCompositor compositor = new(1280, 720);

        view.OnEnter(compositor);
        view.Render(compositor);
        UiTransitionRequest req = view.Update(
            new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] {
                new UiKeyPress(ConsoleKey.Enter, '\r', false, false, false, false)
            }),
            new DateTime(2026, 12, 24, 1, 0, 0, DateTimeKind.Utc));
        view.OnExit();

        Assert.Equal(UiTransitionIntent.ShowLock, req.Intent);
        Assert.NotNull(applied);
        Assert.Equal("installed:C", applied!.Id);
        Assert.True(compositor.TextCalls > 0);
    }

    [Fact]
    public void DiscoverBootEntries_ReportsOsPreOsAndBootloaderFlagsAcrossAllDrives() {
        FakeVolumeService volumes = new(new[] { @"C:\", @"E:\" }, new[] { @"E:\" });
        FakeFileSystem fs = new();
        fs.Files[@"C:\Yindows\install.meta"] = Encoding.UTF8.GetBytes("YINSTALL01\n");

        FakeDiskManagement disks = new(new[] {
            new BootableDriveInfo(0, "sata0", "Fixed", "GPT", "C", true, "Yggdrasil", true, true, "Limine (UEFI+BIOS)", true, 100UL * 1024 * 1024 * 1024),
            new BootableDriveInfo(1, "sata1", "Fixed", "GPT", "D", false, "None", true, true, "Limine (UEFI+BIOS)", true, 50UL * 1024 * 1024 * 1024),
            new BootableDriveInfo(2, "cdrom0", "Optical", "ISO9660", "E", true, "Yggdrasil (Live)", true, true, "Limine (UEFI+BIOS)", false, 20UL * 1024 * 1024)
        });

        BootEnvironmentService env = new(() => "yggdrasil.boot=live", volumes, fs, new FakeLiveAssets(), diskManagement: disks);
        env.Refresh();

        IReadOnlyList<BootEntry> entries = env.DiscoverBootEntries();
        BootEntry installed = Assert.Single(entries, e => e.Id == "installed:C");
        Assert.True(installed.HasOs && installed.HasPreOs && installed.HasBootloader);
        Assert.True(installed.IsDefault);

        BootEntry preOsOnly = Assert.Single(entries, e => e.Kind == BootEntryKind.BootablePreOsOnly);
        Assert.False(preOsOnly.HasOs);
        Assert.True(preOsOnly.HasPreOs);
        Assert.True(preOsOnly.HasBootloader);
    }

    private sealed class FakeVolumeService : ISystemVolumeService {
        private readonly List<string> _roots = new();
        private readonly HashSet<string> _readOnly = new(StringComparer.OrdinalIgnoreCase);
        public string? PreferredDrive { get; private set; }

        public FakeVolumeService(IEnumerable<string> roots, IEnumerable<string> readOnly) {
            _roots.AddRange(roots);
            foreach (string ro in readOnly) {
                _readOnly.Add(ro);
            }
        }

        public bool HasSystemVolume => _roots.Count > 0;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => PreferredDrive ?? (_roots.Contains(@"C:\") ? @"C:\" : (_roots.Count > 0 ? _roots[0] : null));
        public IReadOnlyList<string> GetMountedDriveRoots() => _roots;
        public bool IsDriveReadOnly(string driveRootOrPath) => _readOnly.Contains(driveRootOrPath);
        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) {
            totalBytes = 100UL * 1024 * 1024;
            freeBytes = 80UL * 1024 * 1024;
            return true;
        }
        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) {
            isScanning = false;
            return TryGetDriveSpace(driveRoot, out totalBytes, out freeBytes);
        }
        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
        public void SetPreferredSystemDrive(string? driveRoot) => PreferredDrive = driveRoot;
    }

    private sealed class FakeFileSystem : IFileSystemService {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Directories = new(StringComparer.OrdinalIgnoreCase) { @"C:\", @"D:\", @"E:\", @"F:\" };

        public bool FileExists(string path) => Files.ContainsKey(path);
        public bool DirectoryExists(string path) => Directories.Contains(path.TrimEnd('\\')) || Directories.Contains(path);
        public void EnsureDirectory(string path) => Directories.Add(path.TrimEnd('\\'));
        public long GetFileLength(string path) => Files.TryGetValue(path, out byte[]? b) ? b.Length : 0;
        public string ReadAllText(string path) => Encoding.UTF8.GetString(Files[path]);
        public void WriteAllText(string path, string content) => Files[path] = Encoding.UTF8.GetBytes(content);
        public byte[] ReadAllBytes(string path) => Files[path];
        public byte[] ReadHeaderBytes(string path, int maxBytes) => Array.Empty<byte>();
        public void WriteAllBytes(string path, byte[] bytes) => Files[path] = bytes;
        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) => Files[destinationPath] = Files[sourcePath];
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) {
            Files[destinationPath] = Files[sourcePath];
            Files.Remove(sourcePath);
        }
        public void DeleteFile(string path) => Files.Remove(path);
        public void DeleteDirectory(string path, bool recursive = false) => Directories.Remove(path.TrimEnd('\\'));
        public string[] GetFiles(string path, string searchPattern = "*") => Array.Empty<string>();
        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    private sealed class FakeDiskManagement : IDiskManagementService {
        private readonly BootableDriveInfo[] _drives;
        public FakeDiskManagement(BootableDriveInfo[] drives) => _drives = drives;
        public PhysicalDiskInfo[] GetPhysicalDisks() => Array.Empty<PhysicalDiskInfo>();
        public bool PrepareAndFormatDisk(int diskIndex, out string? assignedDriveLetter, out string message) {
            assignedDriveLetter = null;
            message = "Unused";
            return false;
        }
        public BootableDriveInfo[] DiscoverBootableDrives() => _drives;
    }

    private sealed class FakeLiveAssets : ILiveAssetProvider {
        private static readonly string[] Paths = new[] { @"Windows\Fonts\segoeui.ttf" };
        public bool HasEmbeddedAssets => true;
        public IReadOnlyList<string> GetAvailableRelativePaths() => Paths;
        public bool TryReadAsset(string relativePath, out byte[] bytes) {
            bytes = Array.Empty<byte>();
            return true;
        }
    }

    private sealed class FakeCompositor : ICompositor {
        public int Width { get; }
        public int Height { get; }
        public bool IsDirty => false;
        public UiRect DirtyBounds => new(0, 0, Width, Height);
        public bool HasTrueTypeFont => false;
        public int ScalePercent => 100;
        public int? CustomScalePercent => null;
        public int TextCalls { get; private set; }

        public FakeCompositor(int width, int height) {
            Width = width;
            Height = height;
        }

        public void SetScaleOverride(int? scalePercent) { }
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => logicalPx;
        public int ScaleFont(int logicalPx) => logicalPx;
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
        public void FillRect(UiRect rect, uint argb) { }
        public void DrawRectOutline(UiRect rect, uint argb, int thickness = 1) { }
        public void FillCircle(int centerX, int centerY, int radius, uint argb) { }
        public void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels) { }
        public void DrawScaledArgbImage(int x, int y, int dstWidth, int dstHeight, int srcWidth, int srcHeight, int[] argbPixels) { }
        public void DrawText(string text, int x, int y, int fontSize, uint argb) {
            Assert.InRange(fontSize, 10, 64);
            TextCalls++;
        }
        public int MeasureTextWidth(string text, int fontSize) => (text?.Length ?? 0) * Math.Max(6, fontSize / 2);
        public int MeasureTextHeight(int fontSize) => fontSize;
        public void Present(int cursorX, int cursorY) { }
        public void PaceIdleFrame() { }
    }
}
