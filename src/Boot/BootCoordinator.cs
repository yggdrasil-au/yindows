#nullable enable
using System;
using System.IO;
using Cosmos.Kernel.System.FileSystem.Fat;
using Cosmos.Kernel.System.FileSystem;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Kernel.Storage;
using yggdrasilKernel.Kernel.Vfs;
using yggdrasilKernel.PreOs.Shell;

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

        YVolumeManager.InitializeStorage();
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

        _services.Log.Info(LogSource, "Boot services initialized.");
    }

    public void BeforeRun() {
        _services.DisplayMode.EnterBootMenu();
        BootTarget target = _services.BootMenu.Run();

        if (target == BootTarget.PreOsShell) {
            EnterPreOsMode();
            ShellOutput.WriteLine("Cosmos booted successfully!");
            ShellOutput.WriteLine("Type 'help' for commands, 'os yindows' for graphical OS, or 'diskmanager' to manage disks.");
        } else {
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
            EnterGraphicalMode();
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
