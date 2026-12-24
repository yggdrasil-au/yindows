#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Assets;
using yggdrasilKernel.OS.Session;

namespace Yggdrasil.Core.Tests;

public sealed class VolumeAndLiveBootTests {
    [Fact]
    public void VolumeIdentity_ComputesStableHardwareIndependentKeys_AndParsesSelfTags() {
        byte[] mbrC = new byte[512];
        mbrC[440] = 0x11;
        mbrC[441] = 0x22;
        mbrC[442] = 0x33;
        mbrC[443] = 0x44;
        mbrC[510] = 0x55;
        mbrC[511] = 0xAA;

        byte[] vbrC = new byte[512];
        vbrC[66] = 0x29;
        vbrC[67] = 0xA3;
        vbrC[68] = 0xD2;
        vbrC[69] = 0x51;
        vbrC[70] = 0xC0;

        byte[] vbrD = new byte[512];
        vbrD[66] = 0x29;
        vbrD[67] = 0x01;
        vbrD[68] = 0x02;
        vbrD[69] = 0x03;
        vbrD[70] = 0x04;

        byte[] gptLba1 = new byte[512];
        for (int i = 0; i < 16; i++) {
            gptLba1[56 + i] = (byte)(i + 1);
        }

        Span<byte> mbrSlice = stackalloc byte[VolumeIdentity.MaxMbrHeaderSliceLength];
        VolumeIdentity.ExtractDiskHeaderSlice(mbrC, ReadOnlySpan<byte>.Empty, isGpt: false, mbrSlice, out int mbrLen);
        Assert.Equal(VolumeIdentity.MaxMbrHeaderSliceLength, mbrLen);

        Span<byte> gptSlice = stackalloc byte[VolumeIdentity.GptGuidLength];
        VolumeIdentity.ExtractDiskHeaderSlice(ReadOnlySpan<byte>.Empty, gptLba1, isGpt: true, gptSlice, out int gptLen);
        Assert.Equal(VolumeIdentity.GptGuidLength, gptLen);

        ulong keyC1 = VolumeIdentity.ComputeStableKey(mbrSlice.Slice(0, mbrLen), 206848, 209508352, vbrC);
        ulong keyC2 = VolumeIdentity.ComputeStableKey(mbrSlice.Slice(0, mbrLen), 206848, 209508352, vbrC);
        ulong keyD = VolumeIdentity.ComputeStableKey(mbrSlice.Slice(0, mbrLen), 2048, 209709056, vbrD);
        ulong keyGpt = VolumeIdentity.ComputeStableKey(gptSlice.Slice(0, gptLen), 2048, 209709056, vbrD);

        Assert.Equal(keyC1, keyC2);
        Assert.NotEqual(keyC1, keyD);
        Assert.NotEqual(keyD, keyGpt);

        string tag = VolumeIdentity.FormatSelfTag("c", keyC1);
        Assert.True(VolumeIdentity.TryParseSelfTag(tag, out string parsedLetter, out ulong parsedKey));
        Assert.Equal("C", parsedLetter);
        Assert.Equal(keyC1, parsedKey);
        Assert.False(VolumeIdentity.TryParseSelfTag("BAD|C|1234", out _, out _));
        Assert.False(VolumeIdentity.TryParseSelfTag("SELF|C12|1234", out _, out _));
    }

    [Fact]
    public void BootEnvironmentService_ClassifiesLiveVolatileLiveWithInstallAndInstalled() {
        FakeLiveVolume volumes = new() { SystemRoot = @"C:\" };
        FakeLiveFs fs = new();
        FakeLiveAssetProvider liveAssets = new();

        string cmdline = "yggdrasil.boot=live";
        BootEnvironmentService svc = new(() => cmdline, volumes, fs, liveAssets);

        // Live ISO with no disk markers -> LiveVolatile
        svc.Refresh();
        BootEnvironmentInfo info = svc.GetInfo();
        Assert.Equal(OsBootMode.LiveVolatile, info.Mode);
        Assert.True(info.IsLiveBootMedia);
        Assert.False(info.HasInstalledOsOnDisk);
        Assert.Equal(2, info.EmbeddedAssetCount);

        // Add OS marker on C:\ -> LiveWithExistingInstall
        fs.Files[@"C:\Yindows\Config\system.reg.a"] = Encoding.UTF8.GetBytes("# YREG");
        svc.Refresh();
        info = svc.GetInfo();
        Assert.Equal(OsBootMode.LiveWithExistingInstall, info.Mode);
        Assert.True(info.IsLiveBootMedia);
        Assert.True(info.HasInstalledOsOnDisk);
        Assert.Equal(@"C:\", info.InstalledSystemDriveRoot);

        // Switch cmdline to installed -> Installed
        cmdline = "yggdrasil.boot=installed";
        svc.Refresh();
        info = svc.GetInfo();
        Assert.Equal(OsBootMode.Installed, info.Mode);
        Assert.False(info.IsLiveBootMedia);
        Assert.True(info.HasInstalledOsOnDisk);
    }

    [Fact]
    public void AssetSeeder_SeedsMissingAssetsFromLiveAssetProviderWhenNoSeedDiskAttached() {
        FakeLiveFs fs = new();
        FakeLiveAssetProvider liveAssets = new();
        FakeLiveVolume writable = new() { SystemRoot = @"C:\" };
        AssetSeederService seeder = new(writable, fs, null, liveAssets);

        AssetSeedSummary summary = seeder.SeedMissingAssets();
        Assert.Equal(2, summary.CopiedCount);
        Assert.Equal(0, summary.FailedCount);
        Assert.Equal("live://", summary.SeedDriveRoot);
        Assert.True(fs.FileExists(@"C:\Windows\Fonts\segoeui.ttf"));
        Assert.True(fs.FileExists(@"C:\Windows\Cursors\aero_arrow.png"));

        // Second pass skips existing files.
        AssetSeedSummary second = seeder.SeedMissingAssets();
        Assert.Equal(0, second.CopiedCount);
        Assert.Equal(2, second.SkippedCount);
    }

    private sealed class FakeLiveAssetProvider : ILiveAssetProvider {
        private readonly Dictionary<string, byte[]> _assets = new(StringComparer.OrdinalIgnoreCase) {
            [@"Windows\Fonts\segoeui.ttf"] = new byte[] { 0x00, 0x01, 0x00, 0x00, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 },
            [@"Windows\Cursors\aero_arrow.png"] = new byte[32],
        };

        public bool HasEmbeddedAssets => true;
        public IReadOnlyList<string> GetAvailableRelativePaths() => new[] { @"Windows\Fonts\segoeui.ttf", @"Windows\Cursors\aero_arrow.png" };
        public bool TryReadAsset(string relativePath, out byte[] bytes) => _assets.TryGetValue(relativePath, out bytes!);
    }

    private sealed class FakeLiveVolume : ISystemVolumeService {
        public string? SystemRoot { get; set; }
        public bool HasSystemVolume => SystemRoot is not null;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => SystemRoot;
        public IReadOnlyList<string> GetMountedDriveRoots() => SystemRoot is not null ? new[] { SystemRoot } : Array.Empty<string>();
        public bool IsDriveReadOnly(string driveRootOrPath) => false;
        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) { totalBytes = 0; freeBytes = 0; return false; }
        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) { totalBytes = 0; freeBytes = 0; isScanning = false; return false; }
        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
    }

    private sealed class FakeLiveFs : IFileSystemService {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Dirs { get; } = new(StringComparer.OrdinalIgnoreCase) { @"C:\" };

        public bool FileExists(string path) => Files.ContainsKey(path);
        public bool DirectoryExists(string path) => Dirs.Contains(path);
        public void EnsureDirectory(string path) => Dirs.Add(path);
        public long GetFileLength(string path) => Files.TryGetValue(path, out byte[]? b) ? b.Length : 0;
        public string ReadAllText(string path) => Encoding.UTF8.GetString(Files[path]);
        public void WriteAllText(string path, string content) => Files[path] = Encoding.UTF8.GetBytes(content);
        public byte[] ReadAllBytes(string path) => Files[path];
        public byte[] ReadHeaderBytes(string path, int maxBytes) => Files[path];
        public void WriteAllBytes(string path, byte[] bytes) => Files[path] = bytes;
        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) => Files[destinationPath] = Files[sourcePath];
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) { Files[destinationPath] = Files[sourcePath]; Files.Remove(sourcePath); }
        public void DeleteFile(string path) => Files.Remove(path);
        public void DeleteDirectory(string path, bool recursive = false) => Dirs.Remove(path);
        public string[] GetFiles(string path, string searchPattern = "*") => Array.Empty<string>();
        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    private sealed class FakeReg : IRegistryService {
        public bool IsVolatileFallback => false;
        public long Sequence => 1;
        public bool Load() => true;
        public bool Save() => true;
        public bool TryGetEntry(string key, out RegistryEntry? entry) { entry = null; return false; }
        public string GetString(string key, string defaultValue = "") => defaultValue;
        public int GetInt(string key, int defaultValue = 0) => defaultValue;
        public bool GetBool(string key, bool defaultValue = false) => defaultValue;
        public void SetString(string key, string value) { }
        public void SetInt(string key, int value) { }
        public void SetBool(string key, bool value) { }
        public bool DeleteKey(string key) => false;
        public IReadOnlyList<RegistryEntry> ListEntries(string? prefix = null) => Array.Empty<RegistryEntry>();
    }
}
