#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Paths;
using yggdrasilKernel.OS.Registry;

namespace yggdrasilKernel.OS.Session;

public sealed class BootEnvironmentService : IBootEnvironmentService {
    private const string LogSource = "BootEnvironment";
    private const string InstallMetaRelativePath = @"Yindows\install.meta";
    private const string SystemRegARelativePath = @"Yindows\Config\system.reg.a";
    private const string SystemRegBRelativePath = @"Yindows\Config\system.reg.b";

    private readonly Func<string> _cmdlineProvider;
    private readonly ISystemVolumeService _volumeService;
    private readonly IFileSystemService _fileSystem;
    private readonly ILiveAssetProvider? _liveAssets;
    private readonly IKernelLog? _log;
    private readonly IRegistryService? _registry;
    private readonly IDiskManagementService? _diskManagement;

    private BootEnvironmentInfo _current;
    private BootEntry? _activeEntry;
    private bool _hasExplicitSelection;
    private bool _bootedFromLiveMedia;

    public BootEnvironmentService(
        Func<string> cmdlineProvider,
        ISystemVolumeService volumeService,
        IFileSystemService fileSystem,
        ILiveAssetProvider? liveAssets = null,
        IKernelLog? log = null,
        IRegistryService? registry = null,
        IDiskManagementService? diskManagement = null
    ) {
        _cmdlineProvider = cmdlineProvider ?? throw new ArgumentNullException(nameof(cmdlineProvider));
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _liveAssets = liveAssets;
        _log = log;
        _registry = registry;
        _diskManagement = diskManagement;
        _bootedFromLiveMedia = true;
        _current = new BootEnvironmentInfo(
            OsBootMode.LiveVolatile,
            IsLiveBootMedia: true,
            HasInstalledOsOnDisk: false,
            InstalledSystemDriveRoot: null,
            KernelCmdline: string.Empty,
            EmbeddedAssetCount: liveAssets?.GetAvailableRelativePaths().Count ?? 0
        );
    }

    public BootEntry? ActiveBootEntry => _activeEntry;

    public BootEnvironmentInfo GetInfo() => _current;

    public void Refresh() {
        string cmdline = (_cmdlineProvider() ?? string.Empty).Trim();
        int embeddedCount = _liveAssets?.GetAvailableRelativePaths().Count ?? 0;

        bool explicitInstalled = cmdline.Contains("yggdrasil.boot=installed", StringComparison.OrdinalIgnoreCase);
        bool explicitLive = cmdline.Contains("yggdrasil.boot=live", StringComparison.OrdinalIgnoreCase);
        _bootedFromLiveMedia = explicitLive || (!explicitInstalled && embeddedCount > 0);

        string? installedRoot = FindInstalledSystemDrive();
        bool hasInstall = !string.IsNullOrEmpty(installedRoot);

        bool isLive = _hasExplicitSelection && _activeEntry is not null
            ? _activeEntry.Kind == BootEntryKind.YggdrasilLive
            : _bootedFromLiveMedia;

        if (_hasExplicitSelection && _activeEntry?.Kind == BootEntryKind.YggdrasilInstalled && !string.IsNullOrEmpty(_activeEntry.DriveRoot)) {
            installedRoot = _activeEntry.DriveRoot;
            hasInstall = true;
        }

        OsBootMode mode = (!isLive && hasInstall)
            ? OsBootMode.Installed
            : isLive && hasInstall
                ? OsBootMode.LiveWithExistingInstall
                : OsBootMode.LiveVolatile;

        _current = new BootEnvironmentInfo(
            mode,
            isLive,
            hasInstall,
            installedRoot,
            cmdline,
            embeddedCount
        );

        _log?.Info(
            LogSource,
            $"Mode={mode}, LiveMedia={isLive}, InstalledOnDisk={hasInstall} ({installedRoot ?? "none"}), EmbeddedAssets={embeddedCount}."
        );
    }

    public IReadOnlyList<BootEntry> DiscoverBootEntries() {
        List<BootEntry> entries = new();
        BootableDriveInfo[] probedDrives = _diskManagement?.DiscoverBootableDrives() ?? Array.Empty<BootableDriveInfo>();
        HashSet<string> handledLetters = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < probedDrives.Length; i++) {
            BootableDriveInfo info = probedDrives[i];
            if (string.Equals(info.MediaType, "Optical", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            string letter = ExtractDriveLetter(info.DataDriveLetter);
            bool hasLetter = letter.Length > 0;
            string root = hasLetter ? $"{letter}:\\" : string.Empty;

            if (hasLetter && !_volumeService.IsDriveReadOnly(root) && HasInstallMarkers(root)) {
                handledLetters.Add(letter);
                string? installedUtc = TryReadInstallTimestamp(root);
                string desc = string.IsNullOrWhiteSpace(installedUtc)
                    ? $"Installed Yggdrasil OS on {letter}:\\ ({info.BootloaderLabel})"
                    : $"Installed Yggdrasil OS on {letter}:\\ (installed {installedUtc})";

                entries.Add(new BootEntry(
                    Id: $"installed:{letter}",
                    Title: $"Yggdrasil OS ({letter}:\\)",
                    Description: desc,
                    Kind: BootEntryKind.YggdrasilInstalled,
                    DriveRoot: root,
                    IsBootable: true,
                    IsDefault: false,
                    HasOs: true,
                    HasPreOs: info.HasPreOs,
                    HasBootloader: info.HasBootloader,
                    BootloaderInfo: info.BootloaderLabel));
                continue;
            }

            if (hasLetter && (HasForeignWindowsMarkers(root) || info.OsLabel.StartsWith("Windows", StringComparison.OrdinalIgnoreCase))) {
                handledLetters.Add(letter);
                entries.Add(new BootEntry(
                    Id: $"foreign-win:{letter}",
                    Title: $"Windows ({letter}:\\) [External]",
                    Description: "Detected Windows installation (chainloading planned for Phase B)",
                    Kind: BootEntryKind.ForeignWindows,
                    DriveRoot: root,
                    IsBootable: false,
                    IsDefault: false,
                    HasOs: true,
                    HasPreOs: false,
                    HasBootloader: info.HasBootloader,
                    BootloaderInfo: info.BootloaderLabel));
                continue;
            }

            if (hasLetter && (HasForeignLinuxMarkers(root) || info.OsLabel.StartsWith("Linux", StringComparison.OrdinalIgnoreCase))) {
                handledLetters.Add(letter);
                entries.Add(new BootEntry(
                    Id: $"foreign-linux:{letter}",
                    Title: $"Linux ({letter}:\\) [External]",
                    Description: "Detected Linux installation (chainloading planned for Phase B)",
                    Kind: BootEntryKind.ForeignLinux,
                    DriveRoot: root,
                    IsBootable: false,
                    IsDefault: false,
                    HasOs: true,
                    HasPreOs: false,
                    HasBootloader: info.HasBootloader,
                    BootloaderInfo: info.BootloaderLabel));
                continue;
            }

            if (info.HasBootloader || info.HasPreOs) {
                string label = hasLetter ? $"Disk {info.DiskIndex} ({letter}:\\)" : $"Disk {info.DiskIndex}";
                entries.Add(new BootEntry(
                    Id: $"bootdisk:{info.DiskIndex}",
                    Title: $"{label} [Bootable - No OS]",
                    Description: $"{info.BootloaderLabel} | PreOS={(info.HasPreOs ? "Yes" : "No")} | No Yindows OS files found",
                    Kind: BootEntryKind.BootablePreOsOnly,
                    DriveRoot: hasLetter ? root : null,
                    IsBootable: info.HasPreOs,
                    IsDefault: false,
                    HasOs: false,
                    HasPreOs: info.HasPreOs,
                    HasBootloader: info.HasBootloader,
                    BootloaderInfo: info.BootloaderLabel));
            }
        }

        // Also cover mounted drives not returned by IDiskManagementService (e.g. unit tests).
        List<string> roots = GetSortedMountedRoots();
        int embeddedCount = _liveAssets?.GetAvailableRelativePaths().Count ?? 0;

        for (int index = 0; index < roots.Count; index++) {
            string root = roots[index];
            string letter = ExtractDriveLetter(root);
            if (letter.Length == 0 || handledLetters.Contains(letter)) {
                continue;
            }

            if (!_volumeService.IsDriveReadOnly(root) && HasInstallMarkers(root)) {
                string? installedUtc = TryReadInstallTimestamp(root);
                string description = string.IsNullOrWhiteSpace(installedUtc)
                    ? $"Installed Yggdrasil OS on {letter}:\\"
                    : $"Installed Yggdrasil OS on {letter}:\\ (installed {installedUtc})";

                entries.Add(new BootEntry(
                    Id: $"installed:{letter}",
                    Title: $"Yggdrasil OS ({letter}:\\)",
                    Description: description,
                    Kind: BootEntryKind.YggdrasilInstalled,
                    DriveRoot: root,
                    IsBootable: true,
                    IsDefault: false,
                    HasOs: true,
                    HasPreOs: true,
                    HasBootloader: false,
                    BootloaderInfo: "None"));
                continue;
            }

            if (HasForeignWindowsMarkers(root)) {
                entries.Add(new BootEntry(
                    Id: $"foreign-win:{letter}",
                    Title: $"Windows ({letter}:\\) [External]",
                    Description: "Detected Windows installation (chainloading planned for Phase B)",
                    Kind: BootEntryKind.ForeignWindows,
                    DriveRoot: root,
                    IsBootable: false,
                    IsDefault: false,
                    HasOs: true,
                    HasPreOs: false,
                    HasBootloader: false,
                    BootloaderInfo: "External"));
                continue;
            }

            if (HasForeignLinuxMarkers(root)) {
                entries.Add(new BootEntry(
                    Id: $"foreign-linux:{letter}",
                    Title: $"Linux ({letter}:\\) [External]",
                    Description: "Detected Linux installation (chainloading planned for Phase B)",
                    Kind: BootEntryKind.ForeignLinux,
                    DriveRoot: root,
                    IsBootable: false,
                    IsDefault: false,
                    HasOs: true,
                    HasPreOs: false,
                    HasBootloader: false,
                    BootloaderInfo: "External"));
            }
        }

        // Order installed C:\ ahead of other installed drives.
        entries.Sort((left, right) => {
            int rankL = GetEntrySortRank(left);
            int rankR = GetEntrySortRank(right);
            if (rankL != rankR) {
                return rankL.CompareTo(rankR);
            }
            return string.Compare(left.Id, right.Id, StringComparison.OrdinalIgnoreCase);
        });

        if (_bootedFromLiveMedia) {
            string liveBootLabel = "Limine (UEFI+BIOS)";
            for (int i = 0; i < probedDrives.Length; i++) {
                if (string.Equals(probedDrives[i].MediaType, "Optical", StringComparison.OrdinalIgnoreCase)) {
                    liveBootLabel = probedDrives[i].BootloaderLabel;
                    break;
                }
            }

            entries.Add(new BootEntry(
                Id: "live",
                Title: "Yggdrasil OS (Live CD - Try or Install)",
                Description: $"Live media with {embeddedCount} embedded backup asset(s)",
                Kind: BootEntryKind.YggdrasilLive,
                DriveRoot: null,
                IsBootable: true,
                IsDefault: false,
                HasOs: true,
                HasPreOs: true,
                HasBootloader: true,
                BootloaderInfo: liveBootLabel));
        }

        entries.Add(new BootEntry(
            Id: "preos",
            Title: "PreOs Recovery Shell",
            Description: "Maintenance console, DiskManager, and diagnostics",
            Kind: BootEntryKind.PreOsShell,
            DriveRoot: null,
            IsBootable: true,
            IsDefault: false,
            HasOs: false,
            HasPreOs: true,
            HasBootloader: false,
            BootloaderInfo: "In-Kernel"));

        int defaultIndex = ResolveDefaultEntryIndex(entries);
        if (defaultIndex >= 0 && defaultIndex < entries.Count) {
            entries[defaultIndex] = entries[defaultIndex] with { IsDefault = true };
        }

        return entries;
    }

    public BootEntry GetDefaultBootEntry() {
        IReadOnlyList<BootEntry> entries = DiscoverBootEntries();
        for (int index = 0; index < entries.Count; index++) {
            if (entries[index].IsDefault) {
                return entries[index];
            }
        }

        return entries[entries.Count - 1];
    }

    public bool TrySelectBootEntry(string entryId, out string message) {
        IReadOnlyList<BootEntry> entries = DiscoverBootEntries();
        BootEntry? target = FindEntry(entries, entryId);
        if (target is null) {
            message = $"Boot entry '{entryId}' was not found.";
            return false;
        }

        if (!target.IsBootable) {
            message = $"External OS chainloading is not yet supported for '{target.Title}'.";
            _log?.Warning(LogSource, message);
            return false;
        }

        string cmdline = (_cmdlineProvider() ?? string.Empty).Trim();
        int embeddedCount = _liveAssets?.GetAvailableRelativePaths().Count ?? 0;

        if (target.Kind == BootEntryKind.YggdrasilInstalled) {
            string effectiveRoot = target.DriveRoot ?? @"C:\";
            if (_diskManagement is not null && !string.Equals(effectiveRoot, @"C:\", StringComparison.OrdinalIgnoreCase)) {
                if (_diskManagement.SwitchBootedOsDrive(effectiveRoot, out string switchMsg)) {
                    _log?.Info(LogSource, switchMsg);
                    effectiveRoot = @"C:\";
                }
            }

            _volumeService.SetPreferredSystemDrive(effectiveRoot);
            _hasExplicitSelection = true;
            _activeEntry = target with { DriveRoot = effectiveRoot };
            _current = new BootEnvironmentInfo(
                OsBootMode.Installed,
                IsLiveBootMedia: false,
                HasInstalledOsOnDisk: true,
                InstalledSystemDriveRoot: effectiveRoot,
                KernelCmdline: cmdline,
                EmbeddedAssetCount: embeddedCount);
            message = $"Selected boot target: {target.Title} (mounted as C:\\).";
            _log?.Info(LogSource, message);
            return true;
        }

        if (target.Kind == BootEntryKind.BootablePreOsOnly) {
            _activeEntry = target;
            message = $"Selected PreOS-only boot target: {target.Title} (no OS files found; entering PreOs Recovery Shell).";
            _log?.Info(LogSource, message);
            return true;
        }

        if (target.Kind == BootEntryKind.YggdrasilLive) {
            _volumeService.SetPreferredSystemDrive(null);
            _hasExplicitSelection = true;
            _activeEntry = target;
            string? existingInstall = FindInstalledSystemDrive();
            bool hasInstall = !string.IsNullOrEmpty(existingInstall);
            _current = new BootEnvironmentInfo(
                hasInstall ? OsBootMode.LiveWithExistingInstall : OsBootMode.LiveVolatile,
                IsLiveBootMedia: true,
                HasInstalledOsOnDisk: hasInstall,
                InstalledSystemDriveRoot: existingInstall,
                KernelCmdline: cmdline,
                EmbeddedAssetCount: embeddedCount);
            message = $"Selected boot target: {target.Title}.";
            _log?.Info(LogSource, message);
            return true;
        }

        _activeEntry = target;
        message = $"Selected boot target: {target.Title}.";
        _log?.Info(LogSource, message);
        return true;
    }

    public bool TrySetDefaultBootEntry(string? entryId, out string message) {
        if (_registry is null) {
            message = "Registry service unavailable; default boot target cannot be persisted.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(entryId)
            || string.Equals(entryId.Trim(), "auto", StringComparison.OrdinalIgnoreCase)) {
            _registry.DeleteKey(OsRegistryKeys.BootDefaultEntryId);
            _registry.Save();
            message = "Default boot entry reset to automatic (Installed OS preferred over Live CD).";
            _log?.Info(LogSource, message);
            return true;
        }

        IReadOnlyList<BootEntry> entries = DiscoverBootEntries();
        BootEntry? target = FindEntry(entries, entryId);
        if (target is null) {
            message = $"Boot entry '{entryId}' was not found.";
            return false;
        }

        if (!target.IsBootable) {
            message = $"Cannot set non-bootable external entry '{target.Title}' as default.";
            return false;
        }

        _registry.SetString(OsRegistryKeys.BootDefaultEntryId, target.Id);
        _registry.Save();
        message = $"Default boot entry saved: {target.Title}.";
        _log?.Info(LogSource, message);
        return true;
    }

    private static int GetEntrySortRank(BootEntry entry) {
        if (entry.Kind == BootEntryKind.YggdrasilInstalled) {
            return string.Equals(entry.DriveRoot, @"C:\", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        }
        return entry.Kind switch {
            BootEntryKind.BootablePreOsOnly => 2,
            BootEntryKind.ForeignWindows => 3,
            BootEntryKind.ForeignLinux => 4,
            _ => 5
        };
    }

    private int ResolveDefaultEntryIndex(IReadOnlyList<BootEntry> entries) {
        string? savedDefault = _registry?.GetString(OsRegistryKeys.BootDefaultEntryId, string.Empty);
        if (!string.IsNullOrWhiteSpace(savedDefault)) {
            for (int index = 0; index < entries.Count; index++) {
                if (entries[index].IsBootable
                    && string.Equals(entries[index].Id, savedDefault.Trim(), StringComparison.OrdinalIgnoreCase)) {
                    return index;
                }
            }
        }

        for (int index = 0; index < entries.Count; index++) {
            if (entries[index].IsBootable && entries[index].Kind == BootEntryKind.YggdrasilInstalled) {
                return index;
            }
        }

        for (int index = 0; index < entries.Count; index++) {
            if (entries[index].IsBootable && entries[index].Kind == BootEntryKind.YggdrasilLive) {
                return index;
            }
        }

        for (int index = 0; index < entries.Count; index++) {
            if (entries[index].IsBootable && entries[index].Kind == BootEntryKind.PreOsShell) {
                return index;
            }
        }

        return entries.Count > 0 ? 0 : -1;
    }

    private static BootEntry? FindEntry(IReadOnlyList<BootEntry> entries, string? entryIdOrIndex) {
        if (string.IsNullOrWhiteSpace(entryIdOrIndex)) {
            return null;
        }

        string trimmed = entryIdOrIndex.Trim();
        if (int.TryParse(trimmed, out int oneBased) && oneBased >= 1 && oneBased <= entries.Count) {
            return entries[oneBased - 1];
        }

        for (int index = 0; index < entries.Count; index++) {
            if (string.Equals(entries[index].Id, trimmed, StringComparison.OrdinalIgnoreCase)) {
                return entries[index];
            }
        }

        return null;
    }

    private List<string> GetSortedMountedRoots() {
        IReadOnlyList<string> rawRoots = _volumeService.GetMountedDriveRoots();
        List<string> roots = new(rawRoots.Count);
        for (int index = 0; index < rawRoots.Count; index++) {
            string root = NormalizeDriveRoot(rawRoots[index]);
            if (root.Length > 0 && !roots.Contains(root)) {
                roots.Add(root);
            }
        }

        roots.Sort((left, right) => {
            bool leftC = string.Equals(left, @"C:\", StringComparison.OrdinalIgnoreCase);
            bool rightC = string.Equals(right, @"C:\", StringComparison.OrdinalIgnoreCase);
            if (leftC != rightC) {
                return leftC ? -1 : 1;
            }
            return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        });
        return roots;
    }

    private string? FindInstalledSystemDrive() {
        if (!_volumeService.HasSystemVolume) {
            return null;
        }

        string? primary = _volumeService.SystemDriveRoot;
        if (!string.IsNullOrWhiteSpace(primary) && HasInstallMarkers(primary)) {
            return primary;
        }

        List<string> roots = GetSortedMountedRoots();
        for (int index = 0; index < roots.Count; index++) {
            string root = roots[index];
            if (!_volumeService.IsDriveReadOnly(root) && HasInstallMarkers(root)) {
                return root;
            }
        }

        return null;
    }

    private bool HasInstallMarkers(string driveRoot) {
        try {
            return _fileSystem.FileExists(OsPaths.CombineDriveRelative(driveRoot, InstallMetaRelativePath))
                || _fileSystem.FileExists(OsPaths.CombineDriveRelative(driveRoot, SystemRegARelativePath))
                || _fileSystem.FileExists(OsPaths.CombineDriveRelative(driveRoot, SystemRegBRelativePath));
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private bool HasForeignWindowsMarkers(string driveRoot) {
        try {
            return _fileSystem.FileExists(OsPaths.CombineDriveRelative(driveRoot, @"Windows\System32\ntoskrnl.exe"))
                || _fileSystem.FileExists(OsPaths.CombineDriveRelative(driveRoot, @"Windows\System32\winload.efi"))
                || _fileSystem.FileExists(OsPaths.CombineDriveRelative(driveRoot, @"Windows\explorer.exe"));
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private bool HasForeignLinuxMarkers(string driveRoot) {
        try {
            return _fileSystem.FileExists(OsPaths.CombineDriveRelative(driveRoot, @"boot\vmlinuz"))
                || _fileSystem.FileExists(OsPaths.CombineDriveRelative(driveRoot, @"etc\os-release"));
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private string? TryReadInstallTimestamp(string driveRoot) {
        try {
            string metaPath = OsPaths.CombineDriveRelative(driveRoot, InstallMetaRelativePath);
            if (!_fileSystem.FileExists(metaPath)) {
                return null;
            }

            string text = _fileSystem.ReadAllText(metaPath);
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int index = 0; index < lines.Length; index++) {
                string line = lines[index].Trim();
                if (line.StartsWith("InstalledUtc=", StringComparison.OrdinalIgnoreCase)) {
                    return line.Substring("InstalledUtc=".Length).Trim();
                }
            }
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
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
}
