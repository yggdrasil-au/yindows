#nullable enable
using System;
using System.Globalization;
using System.IO;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.Kernel.System.FileSystem.Iso9660;
using Cosmos.Kernel.System.FileSystem;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Kernel.HAL;
using yggdrasilKernel.Kernel.Storage;
using yggdrasilKernel.Kernel.Vfs;
using yggdrasilKernel.OS.Network;
using yggdrasilKernel.PreOs.Shell;
using yggdrasilKernel.UI.Host;

namespace yggdrasilKernel.Boot;

public sealed class BootCoordinator {
    /* :: :: Types :: START :: */

    private enum KernelMode {
        BootMenu,
        PreOs,
        Graphical,
        Halted,
    }

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private const string LogSource = "BootCoordinator";
    private const string HaltedScreenMessage = "It is now safe to turn off your computer.";
    private const string RebootingScreenMessage = "Restarting computer...";
    private const string DisplayWidthRegistryKey = @"HKLM\System\Display\Width";
    private const string DisplayHeightRegistryKey = @"HKLM\System\Display\Height";
    private const string DisplayScaleRegistryKey = @"HKLM\System\Display\ScalePercent";

    private readonly KernelServices _services;
    private readonly Action _stopKernel;
    private KernelMode _mode = KernelMode.BootMenu;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructors :: START :: */

    public BootCoordinator(KernelServices services, Action stopKernel) {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _stopKernel = stopKernel ?? throw new ArgumentNullException(nameof(stopKernel));
        if (_services.UiSessionHost is UiSessionHost host) {
            host.SetBootTargetHandler(HandleBootTargetSelected);
        }
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Lifecycle :: START :: */

    public void OnBoot() {
        _services.Log.Info(LogSource, "Registering FAT filesystem and initializing storage.");

        FatFileSystemType fat = new();
        if (!VfsManager.RegisterFileSystem(DiskFormatter.FatFilesystemName, fat)) {
            _services.Log.Error(
                LogSource,
                $"Filesystem '{DiskFormatter.FatFilesystemName}' is already registered."
            );
            return;
        }

        Iso9660FileSystemType iso = new();
        if (!VfsManager.RegisterFileSystem(DiskFormatter.Iso9660FilesystemName, iso)) {
            _services.Log.Warning(
                LogSource,
                $"Filesystem '{DiskFormatter.Iso9660FilesystemName}' is already registered."
            );
        }

        ulong bootedRootKey = ParseBootedRootVolumeKey(BootCommandLine.ReadKernelCommandLine());
        YVolumeManager.InitializeStorage(bootedRootKey);
        _services.AssetSeeder.SeedMissingAssets();
        _services.BootEnvironment.Refresh();
        _services.Registry.Load();
        int savedDisplayWidth = _services.Registry.GetInt(DisplayWidthRegistryKey, 0);
        int savedDisplayHeight = _services.Registry.GetInt(DisplayHeightRegistryKey, 0);
        if (savedDisplayWidth > 0 && savedDisplayHeight > 0) {
            _services.DisplayMode.ConfigurePreferredResolution(savedDisplayWidth, savedDisplayHeight);
        }
        int savedDisplayScale = _services.Registry.GetInt(DisplayScaleRegistryKey, 0);
        _services.Compositor.SetScaleOverride(savedDisplayScale > 0 ? savedDisplayScale : null);
        DisplayInfo displayInfo = _services.DisplayMode.GetDisplayInfo();
        _services.Compositor.SetDisplayPhysicalSize(displayInfo.Edid?.WidthCm, displayInfo.Edid?.HeightCm);

        _services.Time.InitializeFromRegistry();
        _services.Accounts.Load();
        NetworkConfigStore.LoadAndApply(_services.Registry, _services.Network, _services.Log);

        _services.Log.Info(LogSource, "Boot services initialized.");
    }

    public void BeforeRun() {
        _services.DisplayMode.EnterBootMenu();
        BootTarget target = _services.BootMenu.Run();

        if (target == BootTarget.PreOsShell) {
            EnterPreOsMode();
            ShellOutput.WriteLine("Cosmos booted successfully!");
            ShellOutput.WriteLine("Type 'help' for commands, 'os yindows' for graphical OS, or 'os boot' for boot target selection.");
        } else {
            ApplyActiveBootTargetAndReloadServices();
            EnterGraphicalMode();
        }
    }

    public void Run(bool kernelStopped) {
        switch (_mode) {
            case KernelMode.PreOs:
                StepPreOs(kernelStopped);
                break;

            case KernelMode.Graphical:
                StepGraphical(kernelStopped);
                break;

            case KernelMode.BootMenu:
            case KernelMode.Halted:
                break;
        }
    }

    /* :: :: Lifecycle :: END :: */
    // //
    /* :: :: Mode Transitions :: START :: */

    private void StepPreOs(bool kernelStopped) {
        PreOsAction action = _services.PreOsHost.Step(kernelStopped);
        if (action == PreOsAction.LaunchGraphicalOs) {
            _services.Log.Info(LogSource, "Launching Graphical OS from PreOs shell.");
            _services.PreOsHost.OnExit();
            ApplyActiveBootTargetAndReloadServices();
            EnterGraphicalMode();
        } else if (action == PreOsAction.OpenGraphicalBootMenu) {
            _services.Log.Info(LogSource, "Opening graphical Boot Manager from PreOs shell.");
            _services.PreOsHost.OnExit();
            _services.DisplayMode.EnterGraphicalMode();
            _services.UiSessionHost.StartBootMenu();
            _mode = KernelMode.Graphical;
        } else if (action == PreOsAction.Shutdown) {
            _services.Log.Info(LogSource, "Shutdown requested from PreOs shell.");
            _services.PreOsHost.OnExit();
            FlushPersistentState();
            _services.Power.Shutdown();
            _services.DisplayMode.EnterHaltedScreen(HaltedScreenMessage);
            _mode = KernelMode.Halted;
            _stopKernel();
        }
    }

    private void StepGraphical(bool kernelStopped) {
        while (_mode == KernelMode.Graphical && !kernelStopped) {
            UiHostAction action = _services.UiSessionHost.Step();
            if (action == UiHostAction.ReturnToPreOs) {
                _services.Log.Info(LogSource, "Returning from Graphical OS to PreOs shell.");
                _services.UiSessionHost.StopSession();
                EnterPreOsMode();
                return;
            } else if (action == UiHostAction.Reboot) {
                _services.Log.Info(LogSource, "Reboot requested from Graphical OS.");
                _services.UiSessionHost.StopSession();
                FlushPersistentState();
                _services.DisplayMode.EnterHaltedScreen(RebootingScreenMessage);
                _services.Power.Reboot();
                _mode = KernelMode.Halted;
                _stopKernel();
                return;
            } else if (action == UiHostAction.Shutdown) {
                _services.Log.Info(LogSource, "Shutdown requested from Graphical OS.");
                _services.UiSessionHost.StopSession();
                FlushPersistentState();
                _services.DisplayMode.EnterHaltedScreen(HaltedScreenMessage);
                _services.Power.Shutdown();
                _mode = KernelMode.Halted;
                _stopKernel();
                return;
            }
        }
    }

    private void HandleBootTargetSelected(BootEntry entry) {
        _services.Log.Info(LogSource, $"Applying boot target '{entry.Title}' ({entry.Id}).");
        ApplyActiveBootTargetAndReloadServices();
    }

    private void ApplyActiveBootTargetAndReloadServices() {
        BootEntry? active = _services.BootEnvironment.ActiveBootEntry;
        if (active is null || active.Kind == BootEntryKind.PreOsShell) {
            BootEntry defaultEntry = _services.BootEnvironment.GetDefaultBootEntry();
            if (defaultEntry.Kind != BootEntryKind.PreOsShell) {
                _services.BootEnvironment.TrySelectBootEntry(defaultEntry.Id, out _);
                active = _services.BootEnvironment.ActiveBootEntry;
            }
        }

        if (active is not null
            && (active.Kind == BootEntryKind.YggdrasilInstalled || active.Kind == BootEntryKind.YggdrasilLive)) {
            _services.Registry.Load();
            int savedDisplayWidth = _services.Registry.GetInt(DisplayWidthRegistryKey, 0);
            int savedDisplayHeight = _services.Registry.GetInt(DisplayHeightRegistryKey, 0);
            if (savedDisplayWidth > 0 && savedDisplayHeight > 0) {
                _services.DisplayMode.ConfigurePreferredResolution(savedDisplayWidth, savedDisplayHeight);
            } else {
                _services.DisplayMode.ClearPreferredResolution();
            }
            int savedDisplayScale = _services.Registry.GetInt(DisplayScaleRegistryKey, 0);
            _services.Compositor.SetScaleOverride(savedDisplayScale > 0 ? savedDisplayScale : null);
            _services.Time.InitializeFromRegistry();
            _services.Accounts.Load();
        }
    }

    private void EnterPreOsMode() {
        _services.DisplayMode.EnterPreOsConsole(() => ShellOutput.RedrawAfterModeReturn());
        _services.PreOsHost.OnEnter();
        _mode = KernelMode.PreOs;
    }

    private void EnterGraphicalMode() {
        _services.DisplayMode.EnterGraphicalMode();
        _services.UiSessionHost.StartSession();
        _mode = KernelMode.Graphical;
    }

    private static ulong ParseBootedRootVolumeKey(string? cmdline) {
        if (string.IsNullOrWhiteSpace(cmdline)) {
            return 0;
        }

        const string token = "yggdrasil.root=";
        int idx = cmdline.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) {
            return 0;
        }

        string rest = cmdline.Substring(idx + token.Length);
        int end = rest.IndexOf(' ');
        if (end >= 0) {
            rest = rest.Substring(0, end);
        }

        return ulong.TryParse(rest.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong key) ? key : 0;
    }

    private void FlushPersistentState() {
        try {
            if (_services.SystemVolume.HasSystemVolume && !_services.SystemVolume.IsSystemVolumeReadOnly) {
                _services.Registry.Save();
                _services.Accounts.Save();
            }
        } catch (IOException exception) {
            _services.Log.Error(LogSource, $"I/O error flushing persistent state: {exception.Message}");
        } catch (UnauthorizedAccessException exception) {
            _services.Log.Error(LogSource, $"Access denied flushing persistent state: {exception.Message}");
        } catch (InvalidOperationException exception) {
            _services.Log.Error(LogSource, $"Invalid state while flushing persistent state: {exception.Message}");
        }
    }

    /* :: :: Mode Transitions :: END :: */
}
