#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Paths;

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

    private BootEnvironmentInfo _current;

    public BootEnvironmentService(
        Func<string> cmdlineProvider,
        ISystemVolumeService volumeService,
        IFileSystemService fileSystem,
        ILiveAssetProvider? liveAssets = null,
        IKernelLog? log = null
    ) {
        _cmdlineProvider = cmdlineProvider ?? throw new ArgumentNullException(nameof(cmdlineProvider));
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _liveAssets = liveAssets;
        _log = log;
        _current = new BootEnvironmentInfo(
            OsBootMode.LiveVolatile,
            IsLiveBootMedia: true,
            HasInstalledOsOnDisk: false,
            InstalledSystemDriveRoot: null,
            KernelCmdline: string.Empty,
            EmbeddedAssetCount: liveAssets?.GetAvailableRelativePaths().Count ?? 0
        );
    }

    public BootEnvironmentInfo GetInfo() => _current;

    public void Refresh() {
        string cmdline = (_cmdlineProvider() ?? string.Empty).Trim();
        int embeddedCount = _liveAssets?.GetAvailableRelativePaths().Count ?? 0;

        bool explicitInstalled = cmdline.Contains("yggdrasil.boot=installed", StringComparison.OrdinalIgnoreCase);
        bool explicitLive = cmdline.Contains("yggdrasil.boot=live", StringComparison.OrdinalIgnoreCase);
        bool isLive = explicitLive || (!explicitInstalled && embeddedCount > 0);

        string? installedRoot = FindInstalledSystemDrive();
        bool hasInstall = !string.IsNullOrEmpty(installedRoot);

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

    private string? FindInstalledSystemDrive() {
        if (!_volumeService.HasSystemVolume) {
            return null;
        }

        string? primary = _volumeService.SystemDriveRoot;
        if (!string.IsNullOrWhiteSpace(primary) && HasInstallMarkers(primary)) {
            return primary;
        }

        IReadOnlyList<string> roots = _volumeService.GetMountedDriveRoots();
        for (int i = 0; i < roots.Count; i++) {
            string root = roots[i];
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
}
