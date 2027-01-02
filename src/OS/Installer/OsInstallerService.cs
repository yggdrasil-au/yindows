#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Accounts;
using yggdrasilKernel.OS.Paths;
using yggdrasilKernel.OS.Registry;

namespace yggdrasilKernel.OS.Installer;

/// <summary>
/// OS-layer installer engine supporting Windows 10-style clean bootable GPT installation
/// (ESP + BIOS Boot + Yggdrasil Meta + Data C:) and optional non-destructive volume refresh.
/// </summary>
public sealed class OsInstallerService : IOsInstallerService {
    private const string LogSource = "OsInstaller";
    private const ulong MinBootableDiskBytes = 256UL * 1024UL * 1024UL;

    private static readonly string[] RequiredDirectories = new[] {
        "Windows",
        @"Windows\Fonts",
        @"Windows\Web",
        @"Windows\Web\Wallpaper",
        @"Windows\Web\Wallpaper\Windows",
        @"Windows\Web\Screen",
        @"Windows\Cursors",
        @"Windows\System32",
        "Yindows",
        @"Yindows\Config",
        @"Yindows\Packages",
        @"Yindows\Compat",
        "Users"
    };

    private readonly ISystemVolumeService _volumeService;
    private readonly IFileSystemService _fileSystem;
    private readonly ILiveAssetProvider _liveAssets;
    private readonly IClock _clock;
    private readonly IBootEnvironmentService _bootEnvironment;
    private readonly IDiskManagementService? _diskManagement;
    private readonly IKernelLog? _log;

    public OsInstallerService(
        ISystemVolumeService volumeService,
        IFileSystemService fileSystem,
        ILiveAssetProvider liveAssets,
        IClock clock,
        IBootEnvironmentService bootEnvironment,
        IDiskManagementService? diskManagement = null,
        IKernelLog? log = null
    ) {
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _liveAssets = liveAssets ?? throw new ArgumentNullException(nameof(liveAssets));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _bootEnvironment = bootEnvironment ?? throw new ArgumentNullException(nameof(bootEnvironment));
        _diskManagement = diskManagement;
        _log = log;
    }

    public InstallTargetInfo[] DiscoverTargets() {
        List<InstallTargetInfo> targets = new();
        PhysicalDiskInfo[] physicalDisks = _diskManagement?.GetPhysicalDisks() ?? Array.Empty<PhysicalDiskInfo>();

        IReadOnlyList<string> mountedRoots = _volumeService.GetMountedDriveRoots();
        bool hasC = false;
        for (int index = 0; index < mountedRoots.Count; index++) {
            string root = NormalizeDriveRoot(mountedRoots[index]);
            if (root.Length == 0 || _volumeService.IsDriveReadOnly(root)) {
                continue;
            }

            string letter = ExtractDriveLetter(root);
            if (string.Equals(letter, "C", StringComparison.OrdinalIgnoreCase)) {
                hasC = true;
            }
        }

        bool assignedRecommended = false;
        for (int index = 0; index < mountedRoots.Count; index++) {
            string root = NormalizeDriveRoot(mountedRoots[index]);
            if (root.Length == 0 || _volumeService.IsDriveReadOnly(root)) {
                continue;
            }

            string letter = ExtractDriveLetter(root);
            ulong totalBytes = 0;
            ulong freeBytes = 0;
            if (!_volumeService.TryGetCachedDriveSpace(root, out totalBytes, out freeBytes, out _)) {
                _volumeService.TryGetDriveSpace(root, out totalBytes, out freeBytes);
            }

            int? diskIndex = FindDiskIndexForDrive(physicalDisks, letter);
            string deviceName = diskIndex.HasValue
                ? physicalDisks[diskIndex.Value].DeviceName
                : $"Volume {letter}:";

            bool hasExisting = HasExistingInstallMarkers(root);
            bool recommended = !assignedRecommended && (string.Equals(letter, "C", StringComparison.OrdinalIgnoreCase) || !hasC);
            if (recommended) {
                assignedRecommended = true;
            }

            string description = hasExisting
                ? $"{letter}:\\ ({deviceName}) - Existing Yindows install (clean format or overwrite)"
                : $"{letter}:\\ ({deviceName}) - Writable FAT volume";

            targets.Add(new InstallTargetInfo(
                Id: $"vol:{letter}",
                Kind: InstallTargetKind.ExistingVolume,
                DriveLetter: letter,
                DiskIndex: diskIndex,
                DeviceName: deviceName,
                TotalBytes: totalBytes,
                FreeBytes: freeBytes,
                HasExistingInstall: hasExisting,
                RequiresFormat: false,
                IsRecommended: recommended,
                Description: description));
        }

        for (int index = 0; index < physicalDisks.Length; index++) {
            PhysicalDiskInfo disk = physicalDisks[index];
            if (disk.BlockSize != 512 || disk.TotalBytes < 4UL * 1024UL * 1024UL || disk.MountedDriveLetters.Length > 0) {
                continue;
            }

            bool recommended = !assignedRecommended && targets.Count == 0;
            if (recommended) {
                assignedRecommended = true;
            }

            string partitionNote = disk.PartitionCount == 0 ? "Blank disk" : $"{disk.PartitionCount} unmounted partition(s)";
            targets.Add(new InstallTargetInfo(
                Id: $"disk:{disk.DiskIndex}",
                Kind: InstallTargetKind.UnformattedPhysicalDisk,
                DriveLetter: null,
                DiskIndex: disk.DiskIndex,
                DeviceName: disk.DeviceName,
                TotalBytes: disk.TotalBytes,
                FreeBytes: disk.TotalBytes,
                HasExistingInstall: false,
                RequiresFormat: true,
                IsRecommended: recommended,
                Description: $"Disk {disk.DiskIndex} ({disk.DeviceName}) - {partitionNote}, clean GPT bootable format"));
        }

        return targets.ToArray();
    }

    public InstallResult Install(InstallRequest request) {
        if (request is null) {
            throw new ArgumentNullException(nameof(request));
        }

        List<string> logs = new();
        void AddLog(string line) {
            logs.Add(line);
            _log?.Info(LogSource, line);
        }

        UserAccount? initialAccount = null;
        string trimmedUser = (request.InitialUserName ?? string.Empty).Trim();
        bool configureSystemPassword = false;
        if (request.CreateDefaultConfig && trimmedUser.Length > 0) {
            if (string.Equals(trimmedUser, AccountService.SystemUsername, StringComparison.OrdinalIgnoreCase)) {
                configureSystemPassword = !string.IsNullOrEmpty(request.InitialPassword);
            } else {
                long nowTicks = _clock.GetUtcNow().Ticks;
                if (!AccountService.TryCreateAccountRecord(
                        trimmedUser,
                        request.InitialPassword,
                        request.InitialUserPrivilege,
                        isInteractive: true,
                        nowTicks,
                        entropySeed: 1,
                        out initialAccount,
                        out string accountError) || initialAccount is null) {
                    return Fail($"Invalid user configuration: {accountError}", logs);
                }
            }
        }

        bool formattedDisk = false;
        InstallBootStatus? bootStatus = null;
        string targetLetter;
        bool doCleanFormat = request.TargetKind == InstallTargetKind.UnformattedPhysicalDisk || request.CleanFormatDisk;

        if (doCleanFormat) {
            if (!string.Equals((request.ConfirmationText ?? string.Empty).Trim(), "FORMAT", StringComparison.Ordinal)) {
                return Fail("Format aborted: confirmation text must equal 'FORMAT'.", logs);
            }

            if (_diskManagement is null) {
                return Fail("Disk management service is unavailable; cannot clean-format disks.", logs);
            }

            int? diskIndex = request.TargetDiskIndex;
            if (!diskIndex.HasValue && !string.IsNullOrWhiteSpace(request.TargetDriveLetter)) {
                PhysicalDiskInfo[] disks = _diskManagement.GetPhysicalDisks();
                diskIndex = FindDiskIndexForDrive(disks, ExtractDriveLetter(request.TargetDriveLetter));
            }

            if (!diskIndex.HasValue) {
                return Fail("No physical disk index was specified for clean format.", logs);
            }

            AddLog($"Creating Windows 10-style GPT layout (ESP + BIOS Boot + Meta + Data C:) on Disk {diskIndex.Value}...");
            if (!_diskManagement.PrepareAndFormatBootableDisk(
                    diskIndex.Value,
                    out string? assignedLetter,
                    out BootDeploymentStatus kernelBootStatus,
                    out string diskMsg)
                || string.IsNullOrWhiteSpace(assignedLetter)) {
                AddLog(diskMsg);
                return Fail(diskMsg, logs);
            }

            bootStatus = new InstallBootStatus(
                kernelBootStatus.KernelCopied,
                kernelBootStatus.ConfigWritten,
                kernelBootStatus.EfiLoaderCopied,
                kernelBootStatus.BiosStageWritten,
                kernelBootStatus.BiosSysCopied,
                kernelBootStatus.DiagnosticMessage);
            AddLog(diskMsg);
            targetLetter = ExtractDriveLetter(assignedLetter);
            formattedDisk = true;
        } else {
            targetLetter = ExtractDriveLetter(request.TargetDriveLetter);
            if (targetLetter.Length == 0) {
                return Fail("No target drive letter was specified.", logs);
            }

            string candidateRoot = $"{targetLetter}:\\";
            if (!IsMountedRoot(candidateRoot)) {
                return Fail($"Target volume {candidateRoot} is not mounted.", logs);
            }

            if (_volumeService.IsDriveReadOnly(candidateRoot)) {
                return Fail($"Target volume {candidateRoot} is read-only and cannot be modified.", logs);
            }

            if (HasExistingInstallMarkers(candidateRoot) && !request.OverwriteExisting) {
                return Fail($"Target volume {candidateRoot} already contains a Yindows installation (overwrite disabled).", logs);
            }
        }

        string targetRoot = $"{targetLetter}:\\";
        AddLog($"Preparing directory layout on {targetRoot}...");
        try {
            EnsureDirectoryLayout(targetRoot);
        } catch (Exception ex) {
            return Fail($"Failed creating system directories on {targetRoot}: {ex.Message}", logs, targetLetter, formattedDisk);
        }

        int filesDeployed = 0;
        if (request.CopyEmbeddedAssets) {
            IReadOnlyList<string> assetPaths = _liveAssets.GetAvailableRelativePaths();
            AddLog($"Deploying {assetPaths.Count} embedded live asset(s) to {targetRoot}...");
            for (int index = 0; index < assetPaths.Count; index++) {
                string relativePath = assetPaths[index];
                if (!_liveAssets.TryReadAsset(relativePath, out byte[] bytes) || bytes is null) {
                    AddLog($"Warning: embedded asset '{relativePath}' could not be read; skipping.");
                    continue;
                }

                string destinationPath = OsPaths.CombineDriveRelative(targetRoot, relativePath);
                EnsureParentDirectory(destinationPath);
                _fileSystem.WriteAllBytes(destinationPath, bytes);
                filesDeployed++;
            }
            AddLog($"Deployed {filesDeployed} asset file(s).");
        }

        if (request.CreateDefaultConfig) {
            AddLog("Writing system registry hives (system.reg.a / system.reg.b)...");
            WriteSystemRegistry(targetRoot, request);

            AddLog("Writing account database (accounts.reg.a / accounts.reg.b)...");
            bool systemInteractive = initialAccount is null || !request.DisableSystemInteractiveLogin;
            WriteAccountDatabase(
                targetRoot,
                initialAccount,
                configureSystemPassword ? request.InitialPassword : null,
                systemInteractive);
        }

        AddLog("Writing installation marker Yindows\\install.meta...");
        WriteInstallMarker(targetRoot, targetLetter, filesDeployed, formattedDisk, bootStatus);

        _bootEnvironment.Refresh();
        if (formattedDisk && (bootStatus is null || !bootStatus.IsAnyBootable)) {
            string reason = bootStatus?.DiagnosticMessage ?? "No boot files were deployed.";
            LogMissingBootArtifacts(bootStatus, AddLog);
            string failSummary = $"Data volume {targetRoot} was populated ({filesDeployed} asset(s)), but installation is NOT bootable: {reason}";
            AddLog("ERROR: " + failSummary);
            return new InstallResult(
                Success: false,
                InstalledDriveLetter: targetLetter,
                FilesDeployed: filesDeployed,
                FormattedDisk: true,
                Summary: failSummary,
                LogLines: logs.ToArray(),
                BootStatus: bootStatus,
                IsVolumePopulated: true);
        }

        string bootNote = formattedDisk
            ? DescribeBootMode(bootStatus!)
            : " (in-place update; bootloader unchanged)";
        string summary = $"Installed Yindows to {targetRoot} ({filesDeployed} asset(s) deployed){bootNote}.";
        AddLog(summary);

        return new InstallResult(
            Success: true,
            InstalledDriveLetter: targetLetter,
            FilesDeployed: filesDeployed,
            FormattedDisk: formattedDisk,
            Summary: summary,
            LogLines: logs.ToArray(),
            BootStatus: bootStatus,
            IsVolumePopulated: true);
    }

    private void EnsureDirectoryLayout(string targetRoot) {
        for (int index = 0; index < RequiredDirectories.Length; index++) {
            string fullPath = OsPaths.CombineDriveRelative(targetRoot, RequiredDirectories[index]);
            if (!_fileSystem.DirectoryExists(fullPath)) {
                _fileSystem.EnsureDirectory(fullPath);
            }
        }
    }

    private void EnsureParentDirectory(string filePath) {
        string parent = OsPaths.GetParentDirectory(filePath);
        if (parent.Length == 0 || _fileSystem.DirectoryExists(parent)) {
            return;
        }

        EnsureParentDirectory(parent);
        if (!_fileSystem.DirectoryExists(parent)) {
            _fileSystem.EnsureDirectory(parent);
        }
    }

    private void WriteSystemRegistry(string targetRoot, InstallRequest request) {
        string tz = string.IsNullOrWhiteSpace(request.TimezoneId) ? "UTC" : request.TimezoneId.Trim();
        List<RegistryEntry> entries = new() {
            new RegistryEntry(OsRegistryKeys.BootTimeoutSeconds, RegistryValueType.Int32, "10"),
            new RegistryEntry(OsRegistryKeys.SystemTimeZone, RegistryValueType.String, tz),
            new RegistryEntry(OsRegistryKeys.SystemUse24HourClock, RegistryValueType.Boolean, request.Use24HourTime ? "true" : "false"),
            new RegistryEntry(OsRegistryKeys.DesktopBackgroundMode, RegistryValueType.String, "Image"),
            new RegistryEntry(OsRegistryKeys.DesktopBackgroundColor, RegistryValueType.String, "#005A9E"),
            new RegistryEntry(OsRegistryKeys.DesktopWallpaperPath, RegistryValueType.String, OsPaths.DesktopWallpaperPath),
            new RegistryEntry(OsRegistryKeys.LockBackgroundMode, RegistryValueType.String, "Image"),
            new RegistryEntry(OsRegistryKeys.LockBackgroundColor, RegistryValueType.String, "#004275"),
            new RegistryEntry(OsRegistryKeys.LockWallpaperPath, RegistryValueType.String, OsPaths.LockWallpaperPath),
        };

        string hiveContent = RegistryDocument.Serialize(sequence: 1, entries);
        _fileSystem.WriteAllText(OsPaths.CombineDriveRelative(targetRoot, @"Yindows\Config\system.reg.a"), hiveContent);
        _fileSystem.WriteAllText(OsPaths.CombineDriveRelative(targetRoot, @"Yindows\Config\system.reg.b"), hiveContent);
    }

    private void WriteAccountDatabase(
        string targetRoot,
        UserAccount? initialAccount,
        string? systemPassword,
        bool systemInteractive
    ) {
        UserAccount systemAccount = AccountService.CreateDefaultSystemAccount() with {
            IsInteractive = systemInteractive,
        };
        if (!string.IsNullOrEmpty(systemPassword)) {
            AccountService.TryUpdatePasswordRecord(systemAccount, systemPassword, _clock.GetUtcNow().Ticks, 7, out systemAccount);
        }

        List<UserAccount> accounts = new() { systemAccount };
        if (initialAccount is not null) {
            accounts.Add(initialAccount);
        }

        string storeContent = AccountStoreSerializer.Serialize(sequence: 1, accounts);
        _fileSystem.WriteAllText(OsPaths.CombineDriveRelative(targetRoot, @"Yindows\Config\accounts.reg.a"), storeContent);
        _fileSystem.WriteAllText(OsPaths.CombineDriveRelative(targetRoot, @"Yindows\Config\accounts.reg.b"), storeContent);
    }

    private void WriteInstallMarker(
        string targetRoot,
        string targetLetter,
        int filesDeployed,
        bool formattedDisk,
        InstallBootStatus? bootStatus
    ) {
        string utc = _clock.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        OsBootMode sourceMode = _bootEnvironment.GetInfo().Mode;
        string layout = formattedDisk ? "GPT-Win10" : "Existing";
        string boot = formattedDisk ? (bootStatus?.BootloaderLabel ?? "None") : "Unchanged";
        string bootable = formattedDisk ? (bootStatus?.IsAnyBootable == true ? "true" : "false") : "Unchanged";
        string content =
            "YINSTALL01\n"
            + "Version=3\n"
            + $"InstalledUtc={utc}\n"
            + $"TargetDrive={targetLetter}:\\\n"
            + $"SourceMode={sourceMode}\n"
            + $"Layout={layout}\n"
            + $"Bootloader={boot}\n"
            + $"Bootable={bootable}\n"
            + $"DeployedAssets={filesDeployed.ToString(CultureInfo.InvariantCulture)}\n";
        if (formattedDisk && bootStatus is not null) {
            content +=
                $"KernelCopied={FormatBool(bootStatus.KernelCopied)}\n"
                + $"ConfigWritten={FormatBool(bootStatus.ConfigWritten)}\n"
                + $"EfiLoaderCopied={FormatBool(bootStatus.EfiLoaderCopied)}\n"
                + $"BiosStageWritten={FormatBool(bootStatus.BiosStageWritten)}\n"
                + $"BiosSysCopied={FormatBool(bootStatus.BiosSysCopied)}\n";
        }
        _fileSystem.WriteAllText(OsPaths.CombineDriveRelative(targetRoot, @"Yindows\install.meta"), content);
    }

    private static string DescribeBootMode(InstallBootStatus status) {
        if (status.IsUefiBootable && status.IsBiosBootable) {
            return " (UEFI+BIOS bootloader installed)";
        }
        if (status.IsUefiBootable) {
            return " (UEFI bootloader installed; BIOS incomplete)";
        }
        return " (BIOS bootloader installed; UEFI incomplete)";
    }

    private static void LogMissingBootArtifacts(InstallBootStatus? status, Action<string> addLog) {
        if (status is null) {
            addLog("Missing boot status details from disk management.");
            return;
        }
        if (!status.KernelCopied) {
            addLog("Missing required artifact: /boot/yggdrasilKernel.elf");
        }
        if (!status.ConfigWritten) {
            addLog("Missing required artifact: limine.conf");
        }
        if (!status.EfiLoaderCopied) {
            addLog("Missing UEFI artifact: /EFI/BOOT/BOOTX64.EFI");
        }
        if (!status.BiosStageWritten) {
            addLog("Missing BIOS artifact: MBR/BIOS boot stage");
        }
        if (!status.BiosSysCopied) {
            addLog("Missing BIOS artifact: /boot/limine/limine-bios.sys");
        }
    }

    private static string FormatBool(bool value) => value ? "true" : "false";

    private bool IsMountedRoot(string driveRoot) {
        IReadOnlyList<string> roots = _volumeService.GetMountedDriveRoots();
        for (int index = 0; index < roots.Count; index++) {
            if (string.Equals(NormalizeDriveRoot(roots[index]), driveRoot, StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
        }
        return false;
    }

    private bool HasExistingInstallMarkers(string root) {
        return _fileSystem.FileExists(root + @"Yindows\install.meta")
            || _fileSystem.FileExists(root + @"Yindows\Config\system.reg.a");
    }

    private static int? FindDiskIndexForDrive(PhysicalDiskInfo[] disks, string letter) {
        for (int index = 0; index < disks.Length; index++) {
            PhysicalDiskInfo disk = disks[index];
            for (int d = 0; d < disk.MountedDriveLetters.Length; d++) {
                if (string.Equals(disk.MountedDriveLetters[d], letter, StringComparison.OrdinalIgnoreCase)) {
                    return disk.DiskIndex;
                }
            }
        }
        return null;
    }

    private static string NormalizeDriveRoot(string? root) {
        string letter = ExtractDriveLetter(root);
        return letter.Length == 0 ? string.Empty : $"{letter}:\\";
    }

    private static string ExtractDriveLetter(string? text) {
        if (string.IsNullOrWhiteSpace(text)) {
            return string.Empty;
        }

        string trimmed = text.Trim().Replace('/', '\\');
        if (trimmed.Length == 0 || !char.IsLetter(trimmed[0])) {
            return string.Empty;
        }

        return char.ToUpperInvariant(trimmed[0]).ToString();
    }

    private static InstallResult Fail(
        string message,
        List<string> logs,
        string? driveLetter = null,
        bool formattedDisk = false
    ) {
        logs.Add("ERROR: " + message);
        return new InstallResult(
            Success: false,
            InstalledDriveLetter: driveLetter,
            FilesDeployed: 0,
            FormattedDisk: formattedDisk,
            Summary: message,
            LogLines: logs.ToArray());
    }
}
