#nullable enable
using System;
using yggdrasilKernel.Apps.FileExplorer;
using yggdrasilKernel.Apps.Settings;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.Kernel.Diagnostics;
using yggdrasilKernel.Kernel.Display;
using yggdrasilKernel.Kernel.HAL;
using yggdrasilKernel.Kernel.Vfs;
using yggdrasilKernel.OS.Accounts;
using yggdrasilKernel.OS.Assets;
using yggdrasilKernel.OS.Execution;
using yggdrasilKernel.OS.Registry;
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
        IExecutableFormatDetector executableDetector,
        IExecutableDispatcher executableDispatcher,
        ICompositor compositor,
        IInputService input,
        IPreOsHost preOsHost,
        IUiSessionHost uiSessionHost,
        BootMenuController bootMenu,
        PreOsConsoleLogSink preOsLogSink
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
        ExecutableDetector = executableDetector ?? throw new ArgumentNullException(nameof(executableDetector));
        ExecutableDispatcher = executableDispatcher ?? throw new ArgumentNullException(nameof(executableDispatcher));
        Compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        Input = input ?? throw new ArgumentNullException(nameof(input));
        PreOsHost = preOsHost ?? throw new ArgumentNullException(nameof(preOsHost));
        UiSessionHost = uiSessionHost ?? throw new ArgumentNullException(nameof(uiSessionHost));
        BootMenu = bootMenu ?? throw new ArgumentNullException(nameof(bootMenu));
        PreOsLogSink = preOsLogSink ?? throw new ArgumentNullException(nameof(preOsLogSink));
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
    public IExecutableFormatDetector ExecutableDetector { get; }
    public IExecutableDispatcher ExecutableDispatcher { get; }
    public ICompositor Compositor { get; }
    public IInputService Input { get; }
    public IPreOsHost PreOsHost { get; }
    public IUiSessionHost UiSessionHost { get; }
    public BootMenuController BootMenu { get; }
    public PreOsConsoleLogSink PreOsLogSink { get; }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Composition Root :: START :: */

    public static KernelServices CreateDefault() {
        IClock clock = new HardwareClockService();
        IKernelLog logger = new KernelLogger(clock);
        PreOsConsoleLogSink preOsLogSink = new();

        logger.AttachSink(preOsLogSink);
        YVolumeManager.ConfigureLog(logger);
        DiskSpaceQuery.ConfigureLog(logger);

        IPowerService powerService = new PowerControlService(logger);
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
        ITimeService timeService = new TimeService(
            clock,
            registryService,
            fileSystemService,
            systemVolumeService,
            logger
        );
        IAssetSeederService assetSeederService = new AssetSeederService(
            systemVolumeService,
            fileSystemService,
            logger
        );
        IAssetService assetService = new AssetService(
            registryService,
            systemVolumeService,
            fileSystemService,
            logger
        );

        IExecutableFormatDetector executableDetector = new BinaryHeaderDetector(
            fileSystemService,
            logger
        );
        IOsPersonality[] personalities = new IOsPersonality[] {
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
        IInputService inputService = new InputRouter();
        IWindowManager windowManager = new WindowManagerService(compositor, logger);
        IAppRegistry appRegistry = new AppRegistry();
        appRegistry.Register(
            new SettingsAppDescriptor(
                displayModeController,
                registryService,
                assetService,
                timeService,
                accountService,
                sessionManager,
                logger
            )
        );
        appRegistry.Register(
            new FileExplorerAppDescriptor(
                systemVolumeService,
                fileSystemService,
                executableDispatcher,
                logger
            )
        );

        BootMenuController bootMenu = new(clock, registryService, logger);
        IPreOsHost preOsHost = new PreOsShell(
            logger,
            timeService,
            registryService,
            accountService,
            executableDispatcher,
            fileSystemService,
            preOsLogSink,
            displayModeController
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
            () => displayModeController.EnterGraphicalMode()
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
            executableDetector,
            executableDispatcher,
            compositor,
            inputService,
            preOsHost,
            uiSessionHost,
            bootMenu,
            preOsLogSink
        );
    }

    /* :: :: Composition Root :: END :: */
}
