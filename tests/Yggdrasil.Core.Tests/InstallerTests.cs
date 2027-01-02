#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;
using yggdrasilKernel.Apps.Installer;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Accounts;
using yggdrasilKernel.OS.Installer;
using yggdrasilKernel.OS.Registry;
using yggdrasilKernel.OS.Session;

namespace Yggdrasil.Core.Tests;

public sealed class InstallerTests {
    [Fact]
    public void DiscoverTargets_ExcludesReadOnlyVolumes_FlagsExistingInstall_AndIncludesRawDisks() {
        TestVolumeService volumes = new(new[] { @"E:\", @"C:\" }, new[] { @"E:\" });
        TestFileSystem fs = new();
        fs.Files[@"C:\Yindows\install.meta"] = Encoding.UTF8.GetBytes("YINSTALL01\n");

        TestDiskManagement disks = new(new[] {
            new PhysicalDiskInfo(0, "QEMU HARDDISK", 2097152, 512, 1073741824UL, 1, false, new[] { "C" }, true),
            new PhysicalDiskInfo(1, "QEMU CD-ROM", 65536, 2048, 134217728UL, 0, true, Array.Empty<string>(), false),
            new PhysicalDiskInfo(2, "BLANK NVME", 1048576, 512, 536870912UL, 0, false, Array.Empty<string>(), false)
        });

        OsInstallerService installer = CreateInstaller(volumes, fs, disks);
        InstallTargetInfo[] targets = installer.DiscoverTargets();

        Assert.Equal(2, targets.Length);
        Assert.Equal(InstallTargetKind.ExistingVolume, targets[0].Kind);
        Assert.Equal("C", targets[0].DriveLetter);
        Assert.True(targets[0].HasExistingInstall);
        Assert.True(targets[0].IsRecommended);
        Assert.False(targets[0].RequiresFormat);

        Assert.Equal(InstallTargetKind.UnformattedPhysicalDisk, targets[1].Kind);
        Assert.Equal(2, targets[1].DiskIndex);
        Assert.True(targets[1].RequiresFormat);
    }

    [Fact]
    public void Install_ToWritableVolume_DeploysAssets_WritesHives_AndProtectsInstallMeta() {
        TestVolumeService volumes = new(new[] { @"E:\", @"C:\" }, new[] { @"E:\" });
        TestFileSystem fs = new();
        TestClock clock = new(new DateTime(2026, 12, 17, 15, 30, 0, DateTimeKind.Utc));
        TestLiveAssets assets = new();
        BootEnvironmentService bootEnv = new(() => "yggdrasil.boot=live", volumes, fs, assets);
        bootEnv.Refresh();
        Assert.Equal(OsBootMode.LiveVolatile, bootEnv.GetInfo().Mode);

        OsInstallerService installer = new(volumes, fs, assets, clock, bootEnv);
        InstallResult result = installer.Install(new InstallRequest(
            TargetKind: InstallTargetKind.ExistingVolume,
            TargetDriveLetter: "c:",
            TargetDiskIndex: null,
            ConfirmationText: string.Empty,
            CopyEmbeddedAssets: true,
            CreateDefaultConfig: true,
            InitialUserName: "Alice",
            InitialPassword: "secret",
            TimezoneId: "UTC",
            Use24HourTime: false,
            OverwriteExisting: false));

        Assert.True(result.Success, result.Summary);
        Assert.Equal("C", result.InstalledDriveLetter);
        Assert.Equal(2, result.FilesDeployed);
        Assert.False(result.FormattedDisk);

        Assert.True(fs.Files.ContainsKey(@"C:\Windows\Fonts\segoeui.ttf"));
        Assert.True(fs.Files.ContainsKey(@"C:\Windows\Web\Wallpaper\Windows\img0.png"));
        Assert.True(fs.Files.ContainsKey(@"C:\Yindows\install.meta"));
        Assert.True(ProtectedSystemPaths.IsProtectedSystemFile(@"C:\Yindows\install.meta"));

        string regText = Encoding.UTF8.GetString(fs.Files[@"C:\Yindows\Config\system.reg.a"]);
        Assert.True(RegistryDocument.TryParse(regText, out _, out List<RegistryEntry> entries, out string regErr), regErr);
        Assert.Contains(entries, e => e.Key == OsRegistryKeys.SystemTimeZone && e.RawValue == "UTC");
        Assert.Contains(entries, e => e.Key == OsRegistryKeys.SystemUse24HourClock && e.RawValue == "false");

        string accText = Encoding.UTF8.GetString(fs.Files[@"C:\Yindows\Config\accounts.reg.a"]);
        Assert.True(AccountStoreSerializer.TryParse(accText, out _, out List<UserAccount> accounts, out string accErr), accErr);
        Assert.Contains(accounts, a => a.Username == "SYSTEM" && !a.IsInteractive);
        Assert.Contains(accounts, a => a.Username == "Alice" && a.PrivilegeLevel == PrivilegeLevel.Standard && a.HasPassword);

        Assert.Equal(OsBootMode.LiveWithExistingInstall, bootEnv.GetInfo().Mode);
        Assert.True(bootEnv.GetInfo().HasInstalledOsOnDisk);
    }

    [Fact]
    public void Install_RespectsOverwriteGuard_AndRequiresUppercaseFormatConfirmationForRawDisks() {
        TestVolumeService volumes = new(new[] { @"C:\" }, Array.Empty<string>());
        TestFileSystem fs = new();
        fs.Files[@"C:\Yindows\install.meta"] = Encoding.UTF8.GetBytes("YINSTALL01\n");
        TestDiskManagement disks = new(new[] {
            new PhysicalDiskInfo(1, "BLANK NVME", 1048576, 512, 536870912UL, 0, false, Array.Empty<string>(), false)
        }) {
            OnFormat = idx => {
                volumes.AddDrive(@"D:\");
                return (true, "D", "Formatted disk 1 as D:\\");
            }
        };

        OsInstallerService installer = CreateInstaller(volumes, fs, disks);

        InstallResult blockedOverwrite = installer.Install(new InstallRequest(
            InstallTargetKind.ExistingVolume, "C", null, string.Empty, true, true, "admin", string.Empty, "UTC", false, OverwriteExisting: false));
        Assert.False(blockedOverwrite.Success);

        InstallResult badConfirm = installer.Install(new InstallRequest(
            InstallTargetKind.UnformattedPhysicalDisk, null, 1, "format", true, true, "admin", string.Empty, "UTC", false, OverwriteExisting: false));
        Assert.False(badConfirm.Success);
        Assert.Equal(0, disks.FormatCalls);

        InstallResult goodFormat = installer.Install(new InstallRequest(
            InstallTargetKind.UnformattedPhysicalDisk, null, 1, "FORMAT", true, true, "admin", string.Empty, "UTC", true, OverwriteExisting: false));
        Assert.True(goodFormat.Success, goodFormat.Summary);
        Assert.True(goodFormat.FormattedDisk);
        Assert.Equal("D", goodFormat.InstalledDriveLetter);
        Assert.Equal(1, disks.FormatCalls);
        Assert.True(fs.Files.ContainsKey(@"D:\Yindows\install.meta"));
        Assert.Contains("GPT-Win10", Encoding.UTF8.GetString(fs.Files[@"D:\Yindows\install.meta"]));
        Assert.Contains("Limine(UEFI+BIOS)", Encoding.UTF8.GetString(fs.Files[@"D:\Yindows\install.meta"]));

        // Clean format an existing mounted OS volume using CleanFormatDisk = true (requires FORMAT).
        InstallResult badCleanExisting = installer.Install(new InstallRequest(
            InstallTargetKind.ExistingVolume, "C", 1, "", true, true, "admin", string.Empty, "UTC", false, OverwriteExisting: true, CleanFormatDisk: true));
        Assert.False(badCleanExisting.Success);
        Assert.Equal(1, disks.FormatCalls);

        InstallResult goodCleanExisting = installer.Install(new InstallRequest(
            InstallTargetKind.ExistingVolume, "C", 1, "FORMAT", true, true, "admin", string.Empty, "UTC", false, OverwriteExisting: true, CleanFormatDisk: true));
        Assert.True(goodCleanExisting.Success, goodCleanExisting.Summary);
        Assert.Equal(2, disks.FormatCalls);
    }

    [Fact]
    public void InstallerDescriptorAndClient_FollowDesktopOnlyVisibility_AndRenderAtMinSize() {
        TestVolumeService volumes = new(new[] { @"C:\" }, Array.Empty<string>());
        TestFileSystem fs = new();
        TestLiveAssets assets = new();
        TestClock clock = new(new DateTime(2026, 12, 17, 16, 0, 0, DateTimeKind.Utc));

        string cmdline = "yggdrasil.boot=live";
        BootEnvironmentService bootEnv = new(() => cmdline, volumes, fs, assets);
        bootEnv.Refresh();
        OsInstallerService installer = new(volumes, fs, assets, clock, bootEnv);
        TestTimeService time = new();

        InstallerAppDescriptor descriptor = new(installer, bootEnv, time);
        Assert.False(descriptor.ShowInStartMenu);
        Assert.True(descriptor.ShowOnDesktop);

        cmdline = "yggdrasil.boot=installed";
        fs.Files[@"C:\Yindows\install.meta"] = Encoding.UTF8.GetBytes("YINSTALL01\n");
        bootEnv.Refresh();
        Assert.False(descriptor.ShowInStartMenu);
        Assert.False(descriptor.ShowOnDesktop);

        cmdline = "yggdrasil.boot=live";
        bootEnv.Refresh();
        IWindowClient client = descriptor.CreateClient();
        TestWindowHost host = new();
        TestCompositor compositor = new(descriptor.MinWidth, descriptor.MinHeight);
        UiRect bounds = new(0, 0, descriptor.MinWidth, descriptor.MinHeight);

        // Step 0: Welcome
        client.OnOpen(host, bounds);
        client.Render(compositor, bounds, true);
        Assert.Null(compositor.CurrentClip);

        // Step 1: SelectTarget (raw disk -> displays "Type FORMAT:" warning & input)
        TestDiskManagement rawDisks = new(new[] {
            new PhysicalDiskInfo(1, "BLANK DISK", 1048576, 512, 536870912UL, 0, false, Array.Empty<string>(), false)
        });
        OsInstallerService multiInstaller = new(volumes, fs, assets, clock, bootEnv, rawDisks);
        InstallerAppDescriptor multiDesc = new(multiInstaller, bootEnv, time);
        IWindowClient multiClient = multiDesc.CreateClient();
        multiClient.OnOpen(host, bounds);
        multiClient.Render(compositor, bounds, true);
        multiClient.Update(
            new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] {
                new UiKeyPress(ConsoleKey.Enter, '\r', false, false, false, false)
            }),
            clock.GetUtcNow(),
            true);
        multiClient.Render(compositor, bounds, true); // SelectTarget: C:\
        multiClient.Update(
            new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] {
                new UiKeyPress(ConsoleKey.DownArrow, '\0', false, false, false, false)
            }),
            clock.GetUtcNow(),
            true);
        multiClient.Render(compositor, bounds, true); // SelectTarget: raw disk ("Type FORMAT:")
        multiClient.Update(
            new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] {
                new UiKeyPress(ConsoleKey.UpArrow, '\0', false, false, false, false)
            }),
            clock.GetUtcNow(),
            true);

        // Step 2: Configure ("Admin Username (optional):", "Password (optional):")
        multiClient.Update(
            new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] {
                new UiKeyPress(ConsoleKey.Enter, '\r', false, false, false, false)
            }),
            clock.GetUtcNow(),
            true);
        multiClient.Render(compositor, bounds, true);
        Assert.Null(compositor.CurrentClip);

        // Step 3: Complete ("Install Log:")
        multiClient.Update(
            new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] {
                new UiKeyPress(ConsoleKey.Enter, '\r', false, false, false, false)
            }),
            clock.GetUtcNow(),
            true);
        multiClient.Render(compositor, bounds, true);
        multiClient.OnClose();
        client.OnClose();

        Assert.True(host.InvalidateCount >= 2);
        Assert.True(compositor.TextCalls > 0);
        Assert.Null(compositor.CurrentClip);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(150)]
    public void InstallerStep2_ControlsNeverOverlap_AcrossScales_AndModesAreMutuallyExclusive(int scalePercent) {
        TestVolumeService volumes = new(new[] { @"C:\" }, Array.Empty<string>());
        TestFileSystem fs = new();
        fs.Files[@"C:\Yindows\install.meta"] = Encoding.UTF8.GetBytes("YINSTALL01\n");

        TestDiskManagement disks = new(new[] {
            new PhysicalDiskInfo(0, "sata0", 209715200, 512, 107374182400UL, 2, false, new[] { "C" }, true),
            new PhysicalDiskInfo(1, "sata1", 209715200, 512, 107374182400UL, 0, false, Array.Empty<string>(), false)
        });

        TestLiveAssets assets = new();
        TestClock clock = new(new DateTime(2026, 12, 24, 2, 0, 0, DateTimeKind.Utc));
        BootEnvironmentService bootEnv = new(() => "yggdrasil.boot=live", volumes, fs, assets);
        bootEnv.Refresh();
        OsInstallerService installer = new(volumes, fs, assets, clock, bootEnv, disks);
        TestTimeService time = new();
        InstallerAppDescriptor desc = new(installer, bootEnv, time);

        InstallerClient client = (InstallerClient)desc.CreateClient();
        TestWindowHost host = new();
        TestCompositor compositor = new(desc.MinWidth, desc.MinHeight, scalePercent);
        UiRect bounds = new(0, 0, desc.MinWidth, desc.MinHeight);

        // Welcome -> SelectTarget (defaults to C:\ in Clean Install mode requiring FORMAT)
        client.OnOpen(host, bounds);
        client.Render(compositor, bounds, true);
        AssertNoOverlap(client.GetActiveControlRects(), $"Welcome@{scalePercent}%");

        client.Update(
            new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] {
                new UiKeyPress(ConsoleKey.Enter, '\r', false, false, false, false)
            }),
            clock.GetUtcNow(),
            true);
        client.Render(compositor, bounds, true);
        AssertNoOverlap(client.GetActiveControlRects(), $"SelectTarget-CleanInstall@{scalePercent}%");

        // Switch to blank physical disk (DownArrow) and verify zero overlap
        client.Update(
            new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] {
                new UiKeyPress(ConsoleKey.DownArrow, '\0', false, false, false, false)
            }),
            clock.GetUtcNow(),
            true);
        client.Render(compositor, bounds, true);
        AssertNoOverlap(client.GetActiveControlRects(), $"SelectTarget-RawDisk@{scalePercent}%");

        client.OnClose();
    }

    private static void AssertNoOverlap(IReadOnlyList<UiRect> rects, string context) {
        for (int i = 0; i < rects.Count; i++) {
            for (int j = i + 1; j < rects.Count; j++) {
                Assert.False(
                    rects[i].Intersects(rects[j]),
                    $"Overlap detected in {context}: control {i} ({rects[i]}) intersects control {j} ({rects[j]}).");
            }
        }
    }

    private static OsInstallerService CreateInstaller(TestVolumeService volumes, TestFileSystem fs, TestDiskManagement? disks = null) {
        TestLiveAssets assets = new();
        TestClock clock = new(new DateTime(2026, 12, 17, 15, 0, 0, DateTimeKind.Utc));
        BootEnvironmentService bootEnv = new(() => "yggdrasil.boot=live", volumes, fs, assets);
        bootEnv.Refresh();
        return new OsInstallerService(volumes, fs, assets, clock, bootEnv, disks);
    }

    private sealed class TestVolumeService : ISystemVolumeService {
        private readonly List<string> _roots = new();
        private readonly HashSet<string> _readOnly = new(StringComparer.OrdinalIgnoreCase);

        public TestVolumeService(IEnumerable<string> roots, IEnumerable<string> readOnly) {
            _roots.AddRange(roots);
            foreach (string ro in readOnly) {
                _readOnly.Add(ro);
            }
        }

        public void AddDrive(string root) {
            if (!_roots.Contains(root)) {
                _roots.Add(root);
            }
        }

        public bool HasSystemVolume => _roots.Count > 0;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => _roots.Contains(@"C:\") ? @"C:\" : (_roots.Count > 0 ? _roots[0] : null);
        public IReadOnlyList<string> GetMountedDriveRoots() => _roots;
        public bool IsDriveReadOnly(string driveRootOrPath) => _readOnly.Contains(driveRootOrPath);
        public bool IsDriveMounted(string driveRootOrPath) => _roots.Contains(driveRootOrPath);
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) {
            totalBytes = 100UL * 1024 * 1024;
            freeBytes = 90UL * 1024 * 1024;
            return true;
        }
        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) {
            isScanning = false;
            return TryGetDriveSpace(driveRoot, out totalBytes, out freeBytes);
        }
        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }
    }

    private sealed class TestFileSystem : IFileSystemService {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Directories = new(StringComparer.OrdinalIgnoreCase) { @"C:\", @"D:\", @"E:\" };

        public bool FileExists(string path) => Files.ContainsKey(path);
        public bool DirectoryExists(string path) => Directories.Contains(path.TrimEnd('\\')) || Directories.Contains(path);
        public void EnsureDirectory(string path) => Directories.Add(path.TrimEnd('\\'));
        public long GetFileLength(string path) => Files.TryGetValue(path, out byte[]? b) ? b.Length : 0;
        public string ReadAllText(string path) => Encoding.UTF8.GetString(Files[path]);
        public void WriteAllText(string path, string content) => Files[path] = Encoding.UTF8.GetBytes(content);
        public byte[] ReadAllBytes(string path) => Files[path];
        public byte[] ReadHeaderBytes(string path, int maxBytes) {
            byte[] all = Files[path];
            int count = Math.Min(maxBytes, all.Length);
            byte[] slice = new byte[count];
            Array.Copy(all, slice, count);
            return slice;
        }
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

    private sealed class TestLiveAssets : ILiveAssetProvider {
        private static readonly string[] Paths = new[] {
            @"Windows\Fonts\segoeui.ttf",
            @"Windows\Web\Wallpaper\Windows\img0.png"
        };

        public bool HasEmbeddedAssets => true;
        public IReadOnlyList<string> GetAvailableRelativePaths() => Paths;
        public bool TryReadAsset(string relativePath, out byte[] bytes) {
            bytes = Encoding.UTF8.GetBytes("ASSET:" + relativePath);
            return true;
        }
    }

    [Theory]
    [InlineData(false, true, true, true, true, false, "None")]
    [InlineData(true, false, true, true, true, false, "None")]
    [InlineData(true, true, false, true, false, false, "None")]
    [InlineData(true, true, true, false, false, true, "Limine(UEFI)")]
    [InlineData(true, true, false, true, true, true, "Limine(BIOS)")]
    [InlineData(true, true, true, true, true, true, "Limine(UEFI+BIOS)")]
    public void Install_ReportsExactBootStatus_AndFailsWhenNotBootable(
        bool kernelCopied,
        bool configWritten,
        bool efiCopied,
        bool biosStageWritten,
        bool biosSysCopied,
        bool expectedSuccess,
        string expectedBootLabel
    ) {
        TestVolumeService volumes = new(new[] { @"E:\" }, new[] { @"E:\" });
        TestFileSystem fs = new();
        BootDeploymentStatus status = new(kernelCopied, configWritten, efiCopied, biosStageWritten, biosSysCopied, "diag");
        TestDiskManagement disks = new(new[] {
            new PhysicalDiskInfo(1, "DISPOSABLE", 1048576, 512, 536870912UL, 0, false, Array.Empty<string>(), false)
        }) {
            OnFormatWithStatus = idx => {
                volumes.AddDrive(@"C:\");
                return (true, "C", status, "Formatted disk 1.");
            }
        };

        OsInstallerService installer = CreateInstaller(volumes, fs, disks);
        InstallResult result = installer.Install(new InstallRequest(
            InstallTargetKind.UnformattedPhysicalDisk, null, 1, "FORMAT", true, true, "alice", "pw", "UTC", false, false));

        Assert.Equal(expectedSuccess, result.Success);
        Assert.True(result.IsVolumePopulated);
        Assert.NotNull(result.BootStatus);
        Assert.Equal(expectedBootLabel, result.BootStatus!.BootloaderLabel);

        string meta = Encoding.UTF8.GetString(fs.Files[@"C:\Yindows\install.meta"]);
        Assert.Contains($"Bootloader={expectedBootLabel}", meta);
        Assert.Contains($"Bootable={(expectedSuccess ? "true" : "false")}", meta);
    }

    [Fact]
    public void Install_BlankUserKeepsSystemInteractive_AndExplicitAdminCreatesAdmin() {
        TestVolumeService volumes = new(new[] { @"C:\" }, Array.Empty<string>());
        TestFileSystem fs = new();
        OsInstallerService installer = CreateInstaller(volumes, fs, new TestDiskManagement(Array.Empty<PhysicalDiskInfo>()));

        InstallResult blankRes = installer.Install(new InstallRequest(
            InstallTargetKind.ExistingVolume, "C", null, string.Empty, false, true, "", "", "UTC", false, OverwriteExisting: true));
        Assert.True(blankRes.Success);
        string blankAcc = Encoding.UTF8.GetString(fs.Files[@"C:\Yindows\Config\accounts.reg.a"]);
        Assert.True(AccountStoreSerializer.TryParse(blankAcc, out _, out List<UserAccount> blankAccounts, out _));
        Assert.Contains(blankAccounts, a => a.Username == "SYSTEM" && a.IsInteractive);

        InstallResult adminRes = installer.Install(new InstallRequest(
            InstallTargetKind.ExistingVolume, "C", null, string.Empty, false, true, "boss", "pw", "UTC", false, OverwriteExisting: true,
            InitialUserPrivilege: PrivilegeLevel.Admin, DisableSystemInteractiveLogin: true));
        Assert.True(adminRes.Success);
        string adminAcc = Encoding.UTF8.GetString(fs.Files[@"C:\Yindows\Config\accounts.reg.a"]);
        Assert.True(AccountStoreSerializer.TryParse(adminAcc, out _, out List<UserAccount> adminAccounts, out _));
        Assert.Contains(adminAccounts, a => a.Username == "SYSTEM" && !a.IsInteractive);
        Assert.Contains(adminAccounts, a => a.Username == "boss" && a.PrivilegeLevel == PrivilegeLevel.Admin);
    }

    private sealed class TestDiskManagement : IDiskManagementService {
        private readonly PhysicalDiskInfo[] _disks;
        public int FormatCalls { get; private set; }
        public Func<int, (bool ok, string? letter, string msg)>? OnFormat { get; set; }
        public Func<int, (bool ok, string? letter, BootDeploymentStatus status, string msg)>? OnFormatWithStatus { get; set; }

        public TestDiskManagement(PhysicalDiskInfo[] disks) {
            _disks = disks;
        }

        public PhysicalDiskInfo[] GetPhysicalDisks() => _disks;
        public bool PrepareAndFormatDisk(int diskIndex, out string? assignedDriveLetter, out string message) {
            return PrepareAndFormatBootableDisk(diskIndex, out assignedDriveLetter, out bool _, out message);
        }

        public bool PrepareAndFormatBootableDisk(int diskIndex, out string? assignedDriveLetter, out bool bootloaderInstalled, out string message) {
            bool ok = PrepareAndFormatBootableDisk(diskIndex, out assignedDriveLetter, out BootDeploymentStatus status, out message);
            bootloaderInstalled = status.IsAnyBootable;
            return ok;
        }

        public bool PrepareAndFormatBootableDisk(int diskIndex, out string? assignedDriveLetter, out BootDeploymentStatus bootStatus, out string message) {
            FormatCalls++;
            if (OnFormatWithStatus is not null) {
                (bool ok, string? letter, BootDeploymentStatus status, string msg) = OnFormatWithStatus(diskIndex);
                assignedDriveLetter = letter;
                bootStatus = status;
                message = msg;
                return ok;
            }
            if (OnFormat is not null) {
                (bool ok, string? letter, string msg) = OnFormat(diskIndex);
                assignedDriveLetter = letter;
                bootStatus = ok
                    ? new BootDeploymentStatus(true, true, true, true, true, msg)
                    : new BootDeploymentStatus(false, false, false, false, false, msg);
                message = msg;
                return ok;
            }
            assignedDriveLetter = null;
            bootStatus = new BootDeploymentStatus(false, false, false, false, false, "No format handler.");
            message = "No format handler.";
            return false;
        }
    }

    private sealed class TestClock : IClock {
        private readonly DateTime _utc;
        public TestClock(DateTime utc) => _utc = utc;
        public DateTime GetUtcNow() => _utc;
        public string GetFormattedUtcTime() => _utc.ToString("yyyy-MM-dd HH:mm:ss");
    }

    private sealed class TestTimeService : ITimeService {
        public string CurrentTimeZoneId => "UTC";
        public string CurrentTimeZoneDisplayName => "(UTC) Coordinated Universal Time";
        public bool Use24HourClock => false;
        public IReadOnlyList<TimeZoneSummary> GetAvailableTimeZones() => new[] { new TimeZoneSummary("UTC", CurrentTimeZoneDisplayName) };
        public DateTime GetUtcNow() => new(2026, 12, 17, 16, 0, 0, DateTimeKind.Utc);
        public DateTime GetLocalNow() => GetUtcNow();
        public DateTime ConvertUtcToLocal(DateTime utcTime) => utcTime;
        public bool TrySetTimeZone(string timeZoneId, out string error) { error = string.Empty; return true; }
        public bool TrySetTimeZoneByIndex(int oneBasedIndex, out string error) { error = string.Empty; return true; }
        public bool TrySetUse24HourClock(bool use24Hour, out string error) { error = string.Empty; return true; }
        public void InitializeFromRegistry() { }
        public string FormatTime(DateTime localTime, bool includeSeconds = false) => localTime.ToString("h:mm tt");
    }

    private sealed class TestWindowHost : IWindowHost {
        public int WindowId => 1;
        public int InvalidateCount { get; private set; }
        public void Invalidate() => InvalidateCount++;
        public void SetTitle(string title) { }
        public void RequestClose() { }
        public void RequestDisplayRefresh() { }
        public void RequestDesktopBackgroundRefresh() { }
    }

    private sealed class TestCompositor : ICompositor {
        public int Width { get; }
        public int Height { get; }
        public bool HasTrueTypeFont => false;
        public int ScalePercent { get; }
        public int? CustomScalePercent => null;
        public UiRect DirtyBounds => new(0, 0, Width, Height);
        public bool IsDirty => false;
        public UiRect? CurrentClip { get; private set; }
        public int TextCalls { get; private set; }

        public TestCompositor(int width, int height, int scalePercent = 100) {
            Width = width;
            Height = height;
            ScalePercent = scalePercent;
        }

        public void BindDisplay() { }
        public void UnbindDisplay() { }
        public void SetScaleOverride(int? scalePercent) { }
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => logicalPx;
        public int ScaleFont(int logicalPx) => logicalPx;
        public void SetFontBytes(byte[]? ttfBytes) { }
        public void SetCursorImage(int[] argbPixels, int width, int height) { }
        public void SetSolidBackground(uint argb) { }
        public void SetWallpaper(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0) { }
        public void SetClipRect(UiRect? clipRect) => CurrentClip = clipRect;
        public void InvalidateAll() { }
        public void Invalidate(UiRect rect) { }
        public void DrawBackground(UiRect rect) { }
        public void FillRect(UiRect rect, uint argb) { }
        public void DrawRectOutline(UiRect rect, uint argb, int thickness = 1) { }
        public void FillCircle(int centerX, int centerY, int radius, uint argb) { }
        public void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels) { }
        public void DrawScaledArgbImage(int x, int y, int dstWidth, int dstHeight, int srcWidth, int srcHeight, int[] srcPixels) { }
        public void DrawText(string text, int x, int y, int fontSize, uint argb) {
            Assert.InRange(fontSize, 10, 64);
            TextCalls++;
        }
        public int MeasureTextWidth(string text, int fontSize) => (text?.Length ?? 0) * Math.Max(6, fontSize / 2);
        public int MeasureTextHeight(int fontSize) => fontSize;
        public void Present(int mouseX, int mouseY) { }
        public void PaceIdleFrame() { }
    }
}
