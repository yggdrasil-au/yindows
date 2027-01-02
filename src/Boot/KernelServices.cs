#nullable enable
using System;
using yggdrasilKernel.Apps.DiskManagement;
using yggdrasilKernel.Apps.FileExplorer;
using yggdrasilKernel.Apps.Installer;
using yggdrasilKernel.Apps.KeyboardDebugger;
using yggdrasilKernel.Apps.Settings;
using yggdrasilKernel.Apps.SystemMonitor;
using yggdrasilKernel.Apps.Terminal;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.Kernel.Diagnostics;
using yggdrasilKernel.Kernel.Display;
using yggdrasilKernel.Kernel.HAL;
using yggdrasilKernel.Kernel.Network;
using yggdrasilKernel.Kernel.Storage;
using yggdrasilKernel.Kernel.Vfs;
using yggdrasilKernel.OS.Accounts;
using yggdrasilKernel.OS.Assets;
using yggdrasilKernel.OS.Execution;
using yggdrasilKernel.OS.Installer;
using yggdrasilKernel.OS.Network;
using yggdrasilKernel.OS.PowerShell;
using yggdrasilKernel.OS.Registry;
using yggdrasilKernel.OS.Security;
using yggdrasilKernel.OS.Session;
using yggdrasilKernel.OS.Time;
using yggdrasilKernel.PreOs.BootMenu;
using yggdrasilKernel.PreOs.Shell;
using yggdrasilKernel.UI.Core;
using yggdrasilKernel.UI.Host;
using yggdrasilKernel.UI.WindowManager;

namespace yggdrasilKernel.Boot;

public sealed class KernelServices {
    /* :: :: Constructors :: START :: */

    public KernelServices(
        IClock clock,
        IKernelLog log,
        IPowerService power,
        ISystemVolumeService systemVolume,
        IFileSystemService fileSystem,
        IDisplayModeController displayMode,
        IRegistryService registry,
        IAccountService accounts,
        ISessionManager sessionManager,
        ITimeService time,
        IAssetSeederService assetSeeder,
        IAssetService assets,
        IBootEnvironmentService bootEnvironment,
        IExecutableFormatDetector executableDetector,
        IExecutableDispatcher executableDispatcher,
        ICompositor compositor,
        IInputService input,
        IPreOsHost preOsHost,
        IUiSessionHost uiSessionHost,
        BootMenuController bootMenu,
        PreOsConsoleLogSink preOsLogSink,
        IPowerShellEngine powerShell,
        INetworkService network
    ) {
        Clock = clock ?? throw new ArgumentNullException(nameof(clock));
        Log = log ?? throw new ArgumentNullException(nameof(log));
        Power = power ?? throw new ArgumentNullException(nameof(power));
        SystemVolume = systemVolume ?? throw new ArgumentNullException(nameof(systemVolume));
        FileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        DisplayMode = displayMode ?? throw new ArgumentNullException(nameof(displayMode));
        Registry = registry ?? throw new ArgumentNullException(nameof(registry));
        Accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        SessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        Time = time ?? throw new ArgumentNullException(nameof(time));
        AssetSeeder = assetSeeder ?? throw new ArgumentNullException(nameof(assetSeeder));
        Assets = assets ?? throw new ArgumentNullException(nameof(assets));
        BootEnvironment = bootEnvironment ?? throw new ArgumentNullException(nameof(bootEnvironment));
        ExecutableDetector = executableDetector ?? throw new ArgumentNullException(nameof(executableDetector));
        ExecutableDispatcher = executableDispatcher ?? throw new ArgumentNullException(nameof(executableDispatcher));
        Compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        Input = input ?? throw new ArgumentNullException(nameof(input));
        PreOsHost = preOsHost ?? throw new ArgumentNullException(nameof(preOsHost));
        UiSessionHost = uiSessionHost ?? throw new ArgumentNullException(nameof(uiSessionHost));
        BootMenu = bootMenu ?? throw new ArgumentNullException(nameof(bootMenu));
        PreOsLogSink = preOsLogSink ?? throw new ArgumentNullException(nameof(preOsLogSink));
        PowerShell = powerShell ?? throw new ArgumentNullException(nameof(powerShell));
        Network = network ?? throw new ArgumentNullException(nameof(network));
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public IClock Clock { get; }
    public IKernelLog Log { get; }
    public IPowerService Power { get; }
    public ISystemVolumeService SystemVolume { get; }
    public IFileSystemService FileSystem { get; }
    public IDisplayModeController DisplayMode { get; }
    public IRegistryService Registry { get; }
    public IAccountService Accounts { get; }
    public ISessionManager SessionManager { get; }
    public ITimeService Time { get; }
    public IAssetSeederService AssetSeeder { get; }
    public IAssetService Assets { get; }
    public IBootEnvironmentService BootEnvironment { get; }
    public IExecutableFormatDetector ExecutableDetector { get; }
    public IExecutableDispatcher ExecutableDispatcher { get; }
    public ICompositor Compositor { get; }
    public IInputService Input { get; }
    public IPreOsHost PreOsHost { get; }
    public IUiSessionHost UiSessionHost { get; }
    public BootMenuController BootMenu { get; }
    public PreOsConsoleLogSink PreOsLogSink { get; }
    public IPowerShellEngine PowerShell { get; }
    public INetworkService Network { get; }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Composition Root :: START :: */

    public static KernelServices CreateDefault() {
        IClock clock = new HardwareClockService();
        IKernelLog logger = new KernelLogger(clock);
        PreOsConsoleLogSink preOsLogSink = new();
        IEntropyProvider entropyProvider = new HardwareEntropyProvider(clock);

        logger.AttachSink(preOsLogSink);
        YVolumeManager.ConfigureLog(logger);
        DiskSpaceQuery.ConfigureLog(logger);

        IPowerService powerService = new PowerControlService(logger);
        INetworkService networkService = new KernelNetworkService(clock, logger);
        ISystemVolumeService systemVolumeService = new SystemVolumeService();
        IFileSystemService fileSystemService = new YFileSystemService();

        DisplayModeController displayModeController = new(logger);
        displayModeController.SetPreOsLogSink(preOsLogSink);

        IRegistryService registryService = new OsRegistryService(
            systemVolumeService,
            fileSystemService,
            logger
        );
        IAccountService accountService = new AccountService(
            systemVolumeService,
            fileSystemService,
            clock,
            logger
        );
        ISessionManager sessionManager = new SessionManager(logger);
        IUserVaultService userVaultService = new UserVaultService(
            systemVolumeService,
            fileSystemService,
            entropyProvider,
            logger
        );
        IClipboardService clipboardService = new ClipboardService(
            userVaultService,
            entropyProvider,
            clock,
            logger
        );
        IContextMenuService contextMenuService = new ContextMenuOverlay();
        ITimeService timeService = new TimeService(
            clock,
            registryService,
            fileSystemService,
            systemVolumeService,
            logger
        );
        ILiveAssetProvider liveAssetProvider = new EmbeddedLiveAssetProvider();
        IDiskManagementService diskManagementService = new KernelDiskManagementService(
            fileSystemService,
            systemVolumeService,
            logger
        );
        IBootEnvironmentService bootEnvironmentService = new BootEnvironmentService(
            () => BootCommandLine.ReadKernelCommandLine(),
            systemVolumeService,
            fileSystemService,
            liveAssetProvider,
            logger,
            registryService,
            diskManagementService
        );
        IOsInstallerService installerService = new OsInstallerService(
            systemVolumeService,
            fileSystemService,
            liveAssetProvider,
            clock,
            bootEnvironmentService,
            diskManagementService,
            logger
        );
        IAssetSeederService assetSeederService = new AssetSeederService(
            systemVolumeService,
            fileSystemService,
            logger,
            liveAssetProvider
        );
        IAssetService assetService = new AssetService(
            registryService,
            systemVolumeService,
            fileSystemService,
            logger,
            liveAssetProvider,
            sessionManager
        );

        IExecutableFormatDetector executableDetector = new BinaryHeaderDetector(
            fileSystemService,
            logger
        );
        IOsPersonality[] personalities = new IOsPersonality[] {
            new WasmPersonality(),
            new WindowsPePersonality(),
            new LinuxElfPersonality(),
            new YggdrasilNativePersonality(),
        };
        IExecutableDispatcher executableDispatcher = new ExecutableDispatcher(
            executableDetector,
            personalities,
            logger
        );

        ICompositor compositor = new SharedCompositor(
            logger,
            () => displayModeController.GetOrAcquireFullScreenCanvas()
        );
        IKeyDebugLogService keyDebugLogService = new KeyDebugLogService(clock.GetUtcNow);
        IInputService inputService = new InputRouter(keyDebugLogService, clock.GetUtcNow);
        IWindowManager windowManager = new WindowManagerService(compositor, logger, contextMenuService);
        ProcessManager processManager = new(
            fileSystemService,
            systemVolumeService,
            clock,
            executableDetector,
            windowManager,
            logger
        );
        IPowerShellEngine powerShellEngine = new PowerShellEngine(
            systemVolumeService,
            fileSystemService,
            registryService,
            accountService,
            sessionManager,
            timeService,
            displayModeController,
            executableDispatcher,
            windowManager,
            logger,
            bootEnvironmentService,
            processManager,
            networkService
        );
        IConsoleHostLauncher consoleHostLauncher = new TerminalConsoleHostLauncher(
            windowManager,
            powerShellEngine,
            logger,
            clipboardService,
            contextMenuService
        );
        processManager.SetConsoleHostLauncher(consoleHostLauncher);
        IAppRegistry appRegistry = new AppRegistry();
        SettingsAppDescriptor settingsDescriptor = new(
            displayModeController,
            registryService,
            assetService,
            timeService,
            accountService,
            sessionManager,
            logger,
            userVaultService,
            clipboardService,
            contextMenuService,
            networkService
        );
        appRegistry.Register(settingsDescriptor);
        appRegistry.Register(
            new FileExplorerAppDescriptor(
                systemVolumeService,
                fileSystemService,
                executableDispatcher,
                logger,
                clipboardService,
                contextMenuService,
                processManager
            )
        );
        appRegistry.Register(
            new SystemMonitorAppDescriptor(
                clock,
                logger,
                systemVolumeService,
                displayModeController,
                sessionManager,
                registryService,
                windowManager,
                bootEnvironmentService,
                processManager,
                networkService
            )
        );
        appRegistry.Register(
            new TerminalAppDescriptor(
                powerShellEngine,
                logger,
                clipboardService,
                contextMenuService
            )
        );
        appRegistry.Register(
            new InstallerAppDescriptor(
                installerService,
                bootEnvironmentService,
                timeService,
                powerService,
                logger
            )
        );
        appRegistry.Register(
            new KeyboardDebuggerAppDescriptor(
                keyDebugLogService,
                logger
            )
        );
        appRegistry.Register(
            new DiskManagementAppDescriptor(
                diskManagementService,
                assetService,
                systemVolumeService,
                contextMenuService,
                logger
            )
        );

        BootMenuController bootMenu = new(clock, registryService, logger, bootEnvironmentService);
        IPreOsHost preOsHost = new PreOsShell(
            logger,
            timeService,
            registryService,
            accountService,
            executableDispatcher,
            fileSystemService,
            preOsLogSink,
            displayModeController,
            powerShellEngine,
            bootEnvironmentService,
            installerService,
            bootMenu,
            diskManagementService,
            processManager,
            networkService
        );
        IUiSessionHost uiSessionHost = new UiSessionHost(
            compositor,
            inputService,
            sessionManager,
            accountService,
            assetService,
            timeService,
            logger,
            windowManager,
            appRegistry,
            () => displayModeController.EnterGraphicalMode(),
            registryService,
            displayModeController,
            bootEnvironmentService,
            onApplyBootTarget: null,
            vaultService: userVaultService,
            clipboardService: clipboardService,
            contextMenu: contextMenuService,
            keyDebugLog: keyDebugLogService,
            systemVolume: systemVolumeService,
            processManager: processManager,
            networkService: networkService,
            onOpenNetworkSettings: () => {
                settingsDescriptor.RequestInitialPage(SettingsPage.Network);
                windowManager.OpenApp(settingsDescriptor);
            }
        );

        return new KernelServices(
            clock,
            logger,
            powerService,
            systemVolumeService,
            fileSystemService,
            displayModeController,
            registryService,
            accountService,
            sessionManager,
            timeService,
            assetSeederService,
            assetService,
            bootEnvironmentService,
            executableDetector,
            executableDispatcher,
            compositor,
            inputService,
            preOsHost,
            uiSessionHost,
            bootMenu,
            preOsLogSink,
            powerShellEngine,
            networkService
        );
    }

    /* :: :: Composition Root :: END :: */
}
