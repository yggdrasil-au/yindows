#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Kernel.Vfs;
using yggdrasilKernel.PreOs.BootMenu;

namespace yggdrasilKernel.PreOs.Shell;

public sealed class PreOsShell : IPreOsHost {
    private const string DesktopRegistryPrefix = @"HKLM\System\Desktop";
    private const string LockScreenRegistryPrefix = @"HKLM\System\LockScreen";
    private const string DisplayWidthRegistryKey = @"HKLM\System\Display\Width";
    private const string DisplayHeightRegistryKey = @"HKLM\System\Display\Height";
    private const string DisplayScaleRegistryKey = @"HKLM\System\Display\ScalePercent";
    private const int DefaultKlogCount = 32;
    private const int MaxKlogCount = 512;

    private readonly IKernelLog? _log;
    private readonly ITimeService? _timeService;
    private readonly IRegistryService? _registryService;
    private readonly IAccountService? _accountService;
    private readonly IExecutableDispatcher? _executableDispatcher;
    private readonly IFileSystemService _fileSystem;
    private readonly PreOsConsoleLogSink? _consoleLogSink;
    private readonly IDisplayModeController? _displayMode;
    private readonly IPowerShellEngine? _powerShellEngine;
    private readonly IBootEnvironmentService? _bootEnvironment;
    private readonly IOsInstallerService? _installerService;
    private readonly BootMenuController? _bootMenu;
    private readonly IDiskManagementService? _diskManagement;
    private readonly IProcessManager? _processManager;
    private readonly INetworkService? _networkService;

    private bool _isActive;
    private bool _isDiskManagerMode;
    private bool _isOsMenuMode;
    private bool _isPowerShellMode;
    private IPowerShellSession? _powerShellSession;

    /* :: :: Constructors :: START :: */

    public PreOsShell(
        IKernelLog? log = null,
        ITimeService? timeService = null,
        IRegistryService? registryService = null,
        IAccountService? accountService = null,
        IExecutableDispatcher? executableDispatcher = null,
        IFileSystemService? fileSystemService = null,
        PreOsConsoleLogSink? consoleLogSink = null,
        IDisplayModeController? displayModeController = null,
        IPowerShellEngine? powerShellEngine = null,
        IBootEnvironmentService? bootEnvironment = null,
        IOsInstallerService? installerService = null,
        BootMenuController? bootMenu = null,
        IDiskManagementService? diskManagement = null,
        IProcessManager? processManager = null,
        INetworkService? networkService = null
    ) {
        _log = log;
        _timeService = timeService;
        _registryService = registryService;
        _accountService = accountService;
        _executableDispatcher = executableDispatcher;
        _fileSystem = fileSystemService ?? new YFileSystemService();
        _consoleLogSink = consoleLogSink;
        _displayMode = displayModeController;
        _powerShellEngine = powerShellEngine;
        _bootEnvironment = bootEnvironment;
        _installerService = installerService;
        _bootMenu = bootMenu;
        _diskManagement = diskManagement;
        _processManager = processManager;
        _networkService = networkService;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: IPreOsHost :: START :: */

    public void OnEnter() {
        _isActive = true;
        DiskSpaceQuery.ConfigureLog(_log);
        DiskSpaceQuery.SetShellActive(true);
        ShellLineEditor.ConfigureLog(_log);
        if (_consoleLogSink is not null) {
            _consoleLogSink.IsActive = true;
        }
    }

    public void OnExit() {
        _isActive = false;
        _isDiskManagerMode = false;
        _isOsMenuMode = false;
        _isPowerShellMode = false;
        DiskSpaceQuery.SetShellActive(false);
        if (_consoleLogSink is not null) {
            _consoleLogSink.IsActive = false;
        }
    }

    public PreOsAction Step(bool kernelStopped) {
        if (!_isActive) {
            OnEnter();
        }

        DiskSpaceQuery.PumpCompleted();

        if (_isDiskManagerMode) {
            string diskManagerInput = ShellLineEditor.ReadLine("DiskManager> ", diskManagerMode: true);
            if (!string.IsNullOrWhiteSpace(diskManagerInput)) {
                _isDiskManagerMode = DiskManagerCli.ExecuteCommand(diskManagerInput);
            }
            return PreOsAction.None;
        }

        if (_isPowerShellMode && _powerShellSession is not null) {
            string pwshInput = ShellLineEditor.ReadLine(_powerShellSession.Prompt);
            if (!string.IsNullOrWhiteSpace(pwshInput)) {
                PsExecutionResult res = _powerShellSession.Execute(pwshInput);
                if (res.ClearRequested) {
                    ShellOutput.Clear();
                }
                for (int i = 0; i < res.Output.Count; i++) {
                    ShellOutput.WriteLine(res.Output[i].Text);
                }
                if (res.ExitRequested) {
                    _isPowerShellMode = false;
                    ShellOutput.WriteLine("Exited PowerShell.");
                }
            }
            return PreOsAction.None;
        }

        if (_isOsMenuMode) {
            string osInput = ShellLineEditor.ReadLine("OS> ", osMenuMode: true);
            return ExecuteOsCommand(osInput);
        }

        string input = ShellLineEditor.ReadLine($"{YDirectory.GetCurrentDirectory()}> ");
        if (string.IsNullOrWhiteSpace(input)) {
            return PreOsAction.None;
        }

        string trimmed = input.Trim();
        if (IsDirectDriveSwitch(trimmed)) {
            ChangeDirectory(trimmed);
            return PreOsAction.None;
        }

        int separator = trimmed.IndexOf(' ');
        string command = (separator < 0 ? trimmed : trimmed.Substring(0, separator)).ToLowerInvariant();
        string arguments = separator < 0 ? string.Empty : trimmed.Substring(separator + 1).Trim();

        switch (command) {
            case "dev":
                ShellOutput.WriteLine("Is Windows = " + RuntimeInformation.IsOSPlatform(OSPlatform.Windows));
                ShellOutput.WriteLine("Is Linux = " + RuntimeInformation.IsOSPlatform(OSPlatform.Linux));
                ShellOutput.WriteLine("Is macOS = " + RuntimeInformation.IsOSPlatform(OSPlatform.OSX));
                ShellOutput.WriteLine("Stopped = " + kernelStopped);
                break;

            case "help":
                PrintHelp();
                break;

            case "clear":
            case "cls":
                ShellOutput.Clear();
                break;

            case "exit": {
                string confirmation = ShellLineEditor.ReadLine("Are you sure you want to shut down? (y/n): ");
                if (string.Equals(confirmation.Trim(), "y", StringComparison.OrdinalIgnoreCase)) {
                    ShellOutput.WriteLine("Shutting down system...");
                    return PreOsAction.Shutdown;
                }
                break;
            }

            case "halt":
            case "shutdown":
                ShellOutput.WriteLine("Shutting down system...");
                return PreOsAction.Shutdown;

            case "pwd":
                ShellOutput.WriteLine(YDirectory.GetCurrentDirectory());
                break;

            case "drives":
                DiskManagerCli.ListVolumes();
                break;

            case "space":
                DiskSpaceQuery.Start(arguments);
                break;

            case "diskmanager":
            case "diskmgmt":
            case "diskpart":
                _isDiskManagerMode = true;
                DiskManagerCli.PrintBanner();
                break;

            case "ls":
            case "dir":
                ListDirectory(string.IsNullOrEmpty(arguments) ? YDirectory.GetCurrentDirectory() : arguments);
                break;

            case "cd":
                ChangeDirectory(arguments);
                break;

            case "cat":
            case "type":
                CatFile(arguments);
                break;

            case "tree":
                PrintTree(string.IsNullOrEmpty(arguments) ? YDirectory.GetCurrentDirectory() : arguments);
                break;

            case "mkdir":
                CreateDirectory(arguments);
                break;

            case "rm":
            case "del":
                DeleteFile(arguments);
                break;

            case "rmdir":
                DeleteDirectory(arguments);
                break;

            case "write":
                WriteFile(arguments);
                break;

            case "testwrite":
                TestWrite();
                break;

            case "os":
                if (string.IsNullOrWhiteSpace(arguments)) {
                    _isOsMenuMode = true;
                    break;
                }
                return ExecuteOsCommand(arguments);

            case "display":
                ExecuteDisplayCommand(arguments);
                break;

            default:
                ShellOutput.WriteLine($"\"{command}\" is not a valid command. Type 'help' for commands.");
                break;
        }

        return PreOsAction.None;
    }

    /* :: :: IPreOsHost :: END :: */
    // //
    /* :: :: OS Submenu Commands :: START :: */

    private PreOsAction ExecuteOsCommand(string input) {
        if (string.IsNullOrWhiteSpace(input)) {
            return PreOsAction.None;
        }

        string trimmed = input.Trim();
        int separator = trimmed.IndexOf(' ');
        string command = (separator < 0 ? trimmed : trimmed.Substring(0, separator)).ToLowerInvariant();
        string arguments = separator < 0 ? string.Empty : trimmed.Substring(separator + 1).Trim();

        switch (command) {
            case "help":
            case "?":
                PrintOsHelp();
                break;

            case "back":
            case "exit":
            case "quit":
                _isOsMenuMode = false;
                break;

            case "yindows":
                _isOsMenuMode = false;
                return PreOsAction.LaunchGraphicalOs;

            case "timezone":
                ExecuteTimeZoneCommand(arguments);
                break;

            case "reg":
                ExecuteRegistryCommand(arguments);
                break;

            case "user":
                ExecuteUserCommand(arguments);
                break;

            case "wallpaper":
                ExecuteWallpaperCommand(arguments);
                break;

            case "display":
                ExecuteDisplayCommand(arguments);
                break;

            case "inspect":
                ExecuteInspectCommand(arguments);
                break;

            case "run":
                ExecuteRunCommand(arguments);
                break;

            case "ps":
                ExecutePsCommand();
                break;

            case "net":
                ExecuteNetCommand(arguments);
                break;

            case "klog":
                ExecuteKernelLogCommand(arguments);
                break;

            case "bootinfo":
                ExecuteBootInfoCommand();
                break;

            case "boot":
                return ExecuteBootCommand(arguments);

            case "drives":
                ExecutePersistedDrivesCommand(arguments);
                break;

            case "install":
                ExecuteInstallCommand(arguments);
                break;

            case "pwsh":
            case "powershell":
                EnterPowerShellMode(arguments);
                break;

            case "clear":
            case "cls":
                ShellOutput.Clear();
                break;

            default:
                ShellOutput.WriteLine($"\"{command}\" is not an OS command. Type 'help' for OS commands.");
                break;
        }

        return PreOsAction.None;
    }

    private static void PrintOsHelp() {
        ShellOutput.WriteLine("OS commands:");
        ShellOutput.WriteLine("  help                                        Show OS commands");
        ShellOutput.WriteLine("  back                                        Return to the main shell");
        ShellOutput.WriteLine("  yindows                                     Launch the graphical OS");
        ShellOutput.WriteLine("  timezone list | current | set <id> | format 12|24  Inspect or configure time");
        ShellOutput.WriteLine("  reg list [prefix]                           List registry entries");
        ShellOutput.WriteLine("  reg get <key>                               Read a registry value");
        ShellOutput.WriteLine("  reg set <key> <str|int|bool>:<value>        Set a registry value and save");
        ShellOutput.WriteLine("  reg del <key>                               Delete a registry key and save");
        ShellOutput.WriteLine("  user list                                   List local user accounts");
        ShellOutput.WriteLine("  user add <name> [password]                  Create a local user account");
        ShellOutput.WriteLine("  user passwd <name> [newPassword]            Set or clear an account password");
        ShellOutput.WriteLine("  user del <name>                             Delete a local user account");
        ShellOutput.WriteLine("  wallpaper desktop|lock image <path>         Set background image path");
        ShellOutput.WriteLine("  wallpaper desktop|lock color <#RRGGBB>      Set solid background color");
        ShellOutput.WriteLine("  wallpaper desktop|lock live <packId>        Set live scene (procedural.aurora|ocean|cosmos|ybg.*)");
        ShellOutput.WriteLine("  wallpaper desktop|lock dynamic [packId]     Set time-of-day dynamic scene (default procedural.solar)");
        ShellOutput.WriteLine("  wallpaper behavior settle|always            Set Desktop live background behavior");
        ShellOutput.WriteLine("  wallpaper fps <5..30>                       Set live background target FPS");
        ShellOutput.WriteLine("  display [list | current | set <idx|WxH|auto> | scale <auto|100..200>]  Inspect or configure display");
        ShellOutput.WriteLine("  inspect <path>                              Inspect executable binary header");
        ShellOutput.WriteLine("  run <path> [args...]                        Execute sandboxed console binary (.wasm)");
        ShellOutput.WriteLine("  ps                                          List external processes");
        ShellOutput.WriteLine("  net [status | dhcp | ping <host>]           Inspect or test network");
        ShellOutput.WriteLine("  klog [count]                                Show recent kernel log entries");
        ShellOutput.WriteLine("  bootinfo                                    Show Live vs Installed boot mode status");
        ShellOutput.WriteLine("  boot [cli|gui|list|drives|switch <id>|default <id|auto>]  Inspect/switch boot targets");
        ShellOutput.WriteLine("  drives [list|remove <letter|key>|prune]     Manage centralized C:\\.metaDisk entries");
        ShellOutput.WriteLine("  install list                                List eligible install volumes and raw disks");
        ShellOutput.WriteLine("  install <drive:> [overwrite]                Install Yindows onto a writable volume");
        ShellOutput.WriteLine("  install disk <index> FORMAT                 Partition, format FAT, and install on disk");
        ShellOutput.WriteLine("  pwsh [command]                              Enter PowerShell 7 shell or run command");
        ShellOutput.WriteLine("  clear                                       Clear the shell output");
    }

    private void EnterPowerShellMode(string initialCommand) {
        if (_powerShellEngine is null) {
            ShellOutput.WriteLine("PowerShell engine is unavailable.");
            return;
        }

        _powerShellSession ??= _powerShellEngine.CreateSession(YDirectory.GetCurrentDirectory());
        if (!string.IsNullOrWhiteSpace(initialCommand)) {
            PsExecutionResult res = _powerShellSession.Execute(initialCommand);
            if (res.ClearRequested) {
                ShellOutput.Clear();
            }
            for (int i = 0; i < res.Output.Count; i++) {
                ShellOutput.WriteLine(res.Output[i].Text);
            }
            return;
        }

        _isOsMenuMode = false;
        _isPowerShellMode = true;
        ShellOutput.WriteLine($"Yggdrasil PowerShell {_powerShellEngine.VersionString} (type 'exit' to return to PreOS shell)");
    }

    private void ExecuteTimeZoneCommand(string arguments) {
        if (_timeService is null) {
            ShellOutput.WriteLine("Time service is unavailable.");
            return;
        }

        if (string.IsNullOrWhiteSpace(arguments) || string.Equals(arguments, "list", StringComparison.OrdinalIgnoreCase)) {
            IReadOnlyList<TimeZoneSummary> zones = _timeService.GetAvailableTimeZones();
            ShellOutput.WriteLine($"Available timezones ({zones.Count}):");
            for (int index = 0; index < zones.Count; index++) {
                TimeZoneSummary zone = zones[index];
                ShellOutput.WriteLine($"  {index + 1,3}. {zone.Id} - {zone.DisplayName}");
            }
            ShellOutput.WriteLine($"Current: {_timeService.CurrentTimeZoneId}");
            return;
        }

        if (string.Equals(arguments, "current", StringComparison.OrdinalIgnoreCase)) {
            DateTime utcNow = _timeService.GetUtcNow();
            DateTime localNow = _timeService.GetLocalNow();
            ShellOutput.WriteLine($"Timezone  : {_timeService.CurrentTimeZoneId} ({_timeService.CurrentTimeZoneDisplayName})");
            ShellOutput.WriteLine($"Clock Mode: {(_timeService.Use24HourClock ? "24-hour" : "12-hour (AM/PM)")}");
            ShellOutput.WriteLine($"Local time: {localNow:yyyy-MM-dd} {_timeService.FormatTime(localNow, includeSeconds: true)}");
            ShellOutput.WriteLine($"UTC time  : {utcNow:yyyy-MM-dd} {_timeService.FormatTime(utcNow, includeSeconds: true)}");
            return;
        }

        const string formatPrefix = "format ";
        if (arguments.StartsWith(formatPrefix, StringComparison.OrdinalIgnoreCase)) {
            string modeArg = arguments.Substring(formatPrefix.Length).Trim();
            bool use24Hour;
            if (string.Equals(modeArg, "12", StringComparison.OrdinalIgnoreCase)
                || string.Equals(modeArg, "12h", StringComparison.OrdinalIgnoreCase)) {
                use24Hour = false;
            } else if (string.Equals(modeArg, "24", StringComparison.OrdinalIgnoreCase)
                || string.Equals(modeArg, "24h", StringComparison.OrdinalIgnoreCase)) {
                use24Hour = true;
            } else {
                ShellOutput.WriteLine("Usage: timezone format <12 | 24>");
                return;
            }

            if (_timeService.TrySetUse24HourClock(use24Hour, out string fmtError)) {
                ShellOutput.WriteLine($"Clock format set to {(use24Hour ? "24-hour" : "12-hour (AM/PM)")}.");
            } else {
                ShellOutput.WriteLine($"Failed to set clock format: {fmtError}");
            }
            return;
        }

        const string setPrefix = "set ";
        if (!arguments.StartsWith(setPrefix, StringComparison.OrdinalIgnoreCase)) {
            ShellOutput.WriteLine("Usage: timezone list | current | set <index or quoted Windows ID> | format <12|24>");
            return;
        }

        string selection = Unquote(arguments.Substring(setPrefix.Length).Trim());
        if (selection.Length == 0) {
            ShellOutput.WriteLine("Specify a timezone index or Windows timezone ID.");
            return;
        }

        bool updated;
        string error;
        if (int.TryParse(selection, NumberStyles.Integer, CultureInfo.InvariantCulture, out int zoneNumber)) {
            updated = _timeService.TrySetTimeZoneByIndex(zoneNumber, out error);
        } else {
            updated = _timeService.TrySetTimeZone(selection, out error);
        }

        if (updated) {
            ShellOutput.WriteLine($"Timezone set to {_timeService.CurrentTimeZoneId} ({_timeService.CurrentTimeZoneDisplayName}).");
        } else {
            ShellOutput.WriteLine($"Failed to set timezone: {error}");
        }
    }

    private void ExecuteRegistryCommand(string arguments) {
        if (_registryService is null) {
            ShellOutput.WriteLine("Registry service is unavailable.");
            return;
        }

        if (string.IsNullOrWhiteSpace(arguments)) {
            ShellOutput.WriteLine("Usage: reg list [prefix] | get <key> | set <key> <type:value> | del <key>");
            return;
        }

        SplitFirstToken(arguments, out string subcommandRaw, out string rest);
        string subcommand = subcommandRaw.ToLowerInvariant();

        switch (subcommand) {
            case "list": {
                string? prefix = string.IsNullOrWhiteSpace(rest) ? null : Unquote(rest.Trim());
                IReadOnlyList<RegistryEntry> entries = _registryService.ListEntries(prefix);
                string modeTag = _registryService.IsVolatileFallback ? " [volatile]" : string.Empty;
                ShellOutput.WriteLine($"Registry entries ({entries.Count}, seq={_registryService.Sequence}{modeTag}):");
                for (int index = 0; index < entries.Count; index++) {
                    RegistryEntry entry = entries[index];
                    ShellOutput.WriteLine($"  {entry.Key} = {FormatRegistryType(entry.ValueType)}:{entry.RawValue}");
                }
                break;
            }

            case "get": {
                string key = Unquote(rest.Trim());
                if (key.Length == 0) {
                    ShellOutput.WriteLine("Usage: reg get <key>");
                    return;
                }
                if (_registryService.TryGetEntry(key, out RegistryEntry? entry) && entry is not null) {
                    ShellOutput.WriteLine($"{entry.Key} = {FormatRegistryType(entry.ValueType)}:{entry.RawValue}");
                } else {
                    ShellOutput.WriteLine($"Registry key not found: {key}");
                }
                break;
            }

            case "set": {
                if (string.IsNullOrWhiteSpace(rest)) {
                    ShellOutput.WriteLine("Usage: reg set <key> <str|int|bool>:<value>");
                    return;
                }
                SplitFirstToken(rest, out string keyRaw, out string typedValueRaw);
                string key = Unquote(keyRaw);
                string typedValue = Unquote(typedValueRaw.Trim());
                int colonIndex = typedValue.IndexOf(':');
                if (key.Length == 0 || colonIndex <= 0) {
                    ShellOutput.WriteLine("Usage: reg set <key> <str|int|bool>:<value>");
                    return;
                }

                string valueType = typedValue.Substring(0, colonIndex).Trim().ToLowerInvariant();
                string rawValue = Unquote(typedValue.Substring(colonIndex + 1));

                if (valueType == "str" || valueType == "string") {
                    _registryService.SetString(key, rawValue);
                } else if (valueType == "int" || valueType == "int32") {
                    if (!int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intValue)) {
                        ShellOutput.WriteLine($"Invalid int value '{rawValue}'.");
                        return;
                    }
                    _registryService.SetInt(key, intValue);
                } else if (valueType == "bool" || valueType == "boolean") {
                    if (!TryParseBoolValue(rawValue, out bool boolValue)) {
                        ShellOutput.WriteLine($"Invalid bool value '{rawValue}'. Expected true or false.");
                        return;
                    }
                    _registryService.SetBool(key, boolValue);
                } else {
                    ShellOutput.WriteLine($"Unknown registry value type '{valueType}'. Use str, int, or bool.");
                    return;
                }

                bool saved = _registryService.Save();
                ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
                    ? $"Updated '{key}' and saved registry."
                    : $"Updated '{key}' in volatile memory (disk save unavailable).");
                break;
            }

            case "del": {
                string key = Unquote(rest.Trim());
                if (key.Length == 0) {
                    ShellOutput.WriteLine("Usage: reg del <key>");
                    return;
                }
                if (!_registryService.DeleteKey(key)) {
                    ShellOutput.WriteLine($"Registry key not found: {key}");
                    return;
                }
                bool saved = _registryService.Save();
                ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
                    ? $"Deleted '{key}' and saved registry."
                    : $"Deleted '{key}' from volatile memory.");
                break;
            }

            default:
                ShellOutput.WriteLine("Usage: reg list [prefix] | get <key> | set <key> <type:value> | del <key>");
                break;
        }
    }

    private void ExecuteUserCommand(string arguments) {
        if (_accountService is null) {
            ShellOutput.WriteLine("Account service is unavailable.");
            return;
        }

        string[] parts = SplitArgs(arguments);
        if (parts.Length == 0) {
            ShellOutput.WriteLine("Usage: user list | add <name> [password] | passwd <name> [newPassword] | del <name>");
            return;
        }

        string subcommand = parts[0].ToLowerInvariant();
        switch (subcommand) {
            case "list": {
                IReadOnlyList<UserAccount> accounts = _accountService.ListAccounts();
                string modeTag = _accountService.IsVolatileFallback ? " [volatile]" : string.Empty;
                ShellOutput.WriteLine($"Local accounts ({accounts.Count}{modeTag}):");
                for (int index = 0; index < accounts.Count; index++) {
                    UserAccount account = accounts[index];
                    string passwordState = account.HasPassword ? "Password" : "NoPassword";
                    ShellOutput.WriteLine(
                        $"  {account.Username,-16} Level={account.PrivilegeLevel,-8} "
                        + $"Interactive={account.IsInteractive,-5} Auth={passwordState,-10} Id={account.AccountId}"
                    );
                }
                break;
            }

            case "add": {
                if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1])) {
                    ShellOutput.WriteLine("Usage: user add <name> [password]");
                    return;
                }
                string username = parts[1];
                string? password = parts.Length >= 3 ? parts[2] : null;
                if (!_accountService.CreateAccount(username, password, PrivilegeLevel.Standard, true, out string error)) {
                    ShellOutput.WriteLine($"Failed to create account '{username}': {error}");
                    return;
                }
                bool saved = _accountService.Save();
                ShellOutput.WriteLine(saved && !_accountService.IsVolatileFallback
                    ? $"Account '{username}' created and saved."
                    : $"Account '{username}' created in volatile memory.");
                break;
            }

            case "passwd": {
                if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1])) {
                    ShellOutput.WriteLine("Usage: user passwd <name> [newPassword]");
                    return;
                }
                string username = parts[1];
                string? newPassword = parts.Length >= 3 ? parts[2] : null;
                if (!_accountService.SetPassword(username, newPassword, out string error)) {
                    ShellOutput.WriteLine($"Failed to update password for '{username}': {error}");
                    return;
                }
                bool saved = _accountService.Save();
                string actionText = string.IsNullOrEmpty(newPassword) ? "cleared" : "updated";
                ShellOutput.WriteLine(saved && !_accountService.IsVolatileFallback
                    ? $"Password {actionText} for '{username}' and saved."
                    : $"Password {actionText} for '{username}' in volatile memory.");
                break;
            }

            case "del": {
                if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1])) {
                    ShellOutput.WriteLine("Usage: user del <name>");
                    return;
                }
                string username = parts[1];
                if (!_accountService.DeleteAccount(username, out string error)) {
                    ShellOutput.WriteLine($"Failed to delete account '{username}': {error}");
                    return;
                }
                bool saved = _accountService.Save();
                ShellOutput.WriteLine(saved && !_accountService.IsVolatileFallback
                    ? $"Account '{username}' deleted and saved."
                    : $"Account '{username}' deleted in volatile memory.");
                break;
            }

            default:
                ShellOutput.WriteLine("Usage: user list | add <name> [password] | passwd <name> [newPassword] | del <name>");
                break;
        }
    }

    private void ExecuteWallpaperCommand(string arguments) {
        if (_registryService is null) {
            ShellOutput.WriteLine("Registry service is unavailable.");
            return;
        }

        if (string.IsNullOrWhiteSpace(arguments) || string.Equals(arguments, "show", StringComparison.OrdinalIgnoreCase)) {
            PrintWallpaperStatus("Desktop", DesktopRegistryPrefix);
            PrintWallpaperStatus("LockScreen", LockScreenRegistryPrefix);
            return;
        }

        SplitFirstToken(arguments, out string targetRaw, out string actionRest);
        string target = targetRaw.ToLowerInvariant();
        if (target == "behavior") {
            string behaviorArg = actionRest.Trim().ToLowerInvariant();
            if (behaviorArg != "settle" && behaviorArg != "always") {
                ShellOutput.WriteLine("Usage: wallpaper behavior settle|always");
                return;
            }
            string behaviorValue = behaviorArg == "always" ? "AlwaysAnimate" : "SettleOnUnlock";
            _registryService.SetString(@"HKLM\System\Personalization\LiveDesktopBehavior", behaviorValue);
            bool saved = _registryService.Save();
            ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
                ? $"Updated desktop live background behavior to {behaviorValue} and saved."
                : $"Updated desktop live background behavior to {behaviorValue} in volatile memory.");
            return;
        }

        if (target == "fps") {
            if (!int.TryParse(actionRest.Trim(), out int fps) || fps < 5 || fps > 30) {
                ShellOutput.WriteLine("Usage: wallpaper fps <5..30>");
                return;
            }
            _registryService.SetInt(@"HKLM\System\Personalization\LiveTargetFps", fps);
            bool saved = _registryService.Save();
            ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
                ? $"Updated live background target FPS to {fps} and saved."
                : $"Updated live background target FPS to {fps} in volatile memory.");
            return;
        }

        string? registryPrefix = target switch {
            "desktop" => DesktopRegistryPrefix,
            "lock" => LockScreenRegistryPrefix,
            _ => null,
        };

        if (registryPrefix is null || string.IsNullOrWhiteSpace(actionRest)) {
            ShellOutput.WriteLine("Usage: wallpaper desktop|lock image <path> | color <#RRGGBB> | live <packId> | dynamic [packId]");
            return;
        }

        SplitFirstToken(actionRest, out string modeRaw, out string valueRest);
        string mode = modeRaw.ToLowerInvariant();
        string value = Unquote(valueRest.Trim());

        if (mode == "live") {
            string packId = value.Length > 0 ? value : "procedural.aurora";
            _registryService.SetString($@"{registryPrefix}\BackgroundMode", "LiveAnimated");
            _registryService.SetString($@"{registryPrefix}\LivePackId", packId);
            bool saved = _registryService.Save();
            ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
                ? $"Updated {target} live background to '{packId}' and saved."
                : $"Updated {target} live background to '{packId}' in volatile memory.");
            return;
        }

        if (mode == "dynamic") {
            string packId = value.Length > 0 ? value : "procedural.solar";
            _registryService.SetString($@"{registryPrefix}\BackgroundMode", "DynamicTimeOfDay");
            _registryService.SetString($@"{registryPrefix}\LivePackId", packId);
            bool saved = _registryService.Save();
            ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
                ? $"Updated {target} dynamic background to '{packId}' and saved."
                : $"Updated {target} dynamic background to '{packId}' in volatile memory.");
            return;
        }

        if (mode == "image") {
            if (value.Length == 0) {
                ShellOutput.WriteLine("Specify an image path.");
                return;
            }

            _registryService.SetString($@"{registryPrefix}\BackgroundMode", "Image");
            _registryService.SetString($@"{registryPrefix}\WallpaperPath", value);
            bool saved = _registryService.Save();

            if (!_fileSystem.FileExists(value)) {
                ShellOutput.WriteLine($"Note: '{value}' does not currently exist; graphical mode will use fallback if absent.");
            }
            ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
                ? $"Updated {target} wallpaper image to '{value}' and saved."
                : $"Updated {target} wallpaper image to '{value}' in volatile memory.");
            return;
        }

        if (mode == "color") {
            if (!TryNormalizeHexColor(value, out string normalizedColor)) {
                ShellOutput.WriteLine($"Invalid hex color '{value}'. Expected #RRGGBB.");
                return;
            }

            _registryService.SetString($@"{registryPrefix}\BackgroundMode", "SolidColor");
            _registryService.SetString($@"{registryPrefix}\BackgroundColor", normalizedColor);
            bool saved = _registryService.Save();

            ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
                ? $"Updated {target} background color to {normalizedColor} and saved."
                : $"Updated {target} background color to {normalizedColor} in volatile memory.");
            return;
        }

        ShellOutput.WriteLine("Usage: wallpaper desktop|lock image <path> | color <#RRGGBB>");
    }

    private void PrintWallpaperStatus(string label, string prefix) {
        if (_registryService is null) {
            return;
        }
        string mode = _registryService.GetString($@"{prefix}\BackgroundMode", "Image");
        string color = _registryService.GetString($@"{prefix}\BackgroundColor", "#005A9E");
        string path = _registryService.GetString($@"{prefix}\WallpaperPath", string.Empty);
        string livePack = _registryService.GetString($@"{prefix}\LivePackId", "procedural.aurora");
        string behavior = _registryService.GetString(@"HKLM\System\Personalization\LiveDesktopBehavior", "SettleOnUnlock");
        int fps = _registryService.GetInt(@"HKLM\System\Personalization\LiveTargetFps", 15);
        ShellOutput.WriteLine($"{label,-10}: Mode={mode}, Color={color}, Path={path}, LivePack={livePack}, Behavior={behavior}, Fps={fps}");
    }

    private void ExecuteInspectCommand(string arguments) {
        if (_executableDispatcher is null) {
            ShellOutput.WriteLine("Executable dispatcher is unavailable.");
            return;
        }

        string path = Unquote(arguments.Trim());
        if (path.Length == 0) {
            ShellOutput.WriteLine("Usage: inspect <path>");
            return;
        }

        ExecutionDispatchResult result = _executableDispatcher.Dispatch(path);
        ExecutableProbeInfo probe = result.ProbeInfo;

        ShellOutput.WriteLine($"Path        : {probe.Path}");
        ShellOutput.WriteLine($"Format      : {probe.Format}");
        ShellOutput.WriteLine($"Architecture: {probe.TargetArchitecture}");
        ShellOutput.WriteLine($"Subsystem   : {probe.SubsystemHint}");
        ShellOutput.WriteLine($"ValidHeader : {probe.IsValidHeader}");
        ShellOutput.WriteLine($"Personality : {result.PersonalityName}");
        ShellOutput.WriteLine($"Status      : {result.Status}");
        ShellOutput.WriteLine($"Handled     : {result.Handled}");
        ShellOutput.WriteLine($"Probe Detail: {probe.DiagnosticMessage}");
        ShellOutput.WriteLine($"Result Msg  : {result.Message}");
    }

    private void ExecuteRunCommand(string arguments) {
        if (_processManager is null) {
            ShellOutput.WriteLine("Process manager is unavailable.");
            return;
        }
        string trimmed = arguments.Trim();
        if (trimmed.Length == 0) {
            ShellOutput.WriteLine("Usage: run <path> [args...]");
            return;
        }

        string[] tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string path = Unquote(tokens[0]);
        string[] args = tokens.Length > 1 ? new string[tokens.Length - 1] : Array.Empty<string>();
        for (int i = 0; i < args.Length; i++) {
            args[i] = Unquote(tokens[i + 1]);
        }

        ProcessExecutionResult res = _processManager.Launch(
            new ProcessStartRequest(path, args, YDirectory.GetCurrentDirectory(), AllowGui: false)
        );
        if (!string.IsNullOrEmpty(res.StandardOutput)) {
            ShellOutput.WriteLine(res.StandardOutput.TrimEnd('\r', '\n'));
        }
        if (!string.IsNullOrEmpty(res.StandardError)) {
            ShellOutput.WriteLine("[STDERR] " + res.StandardError.TrimEnd('\r', '\n'));
        }
        ShellOutput.WriteLine($"[PID {res.Process.Pid}] {res.Process.State} (exit={res.Process.ExitCode}, insns={res.Process.InstructionsExecuted})");
    }

    private void ExecutePsCommand() {
        if (_processManager is null) {
            ShellOutput.WriteLine("Process manager is unavailable.");
            return;
        }
        IReadOnlyList<ProcessInfo> procs = _processManager.GetProcesses();
        if (procs.Count == 0) {
            ShellOutput.WriteLine("No external processes recorded.");
            return;
        }
        ShellOutput.WriteLine("PID    Kind     State       Exit  Mem(KiB)  Insns     Name");
        for (int i = 0; i < procs.Count; i++) {
            ProcessInfo p = procs[i];
            ShellOutput.WriteLine($"{p.Pid,-6} {p.Kind,-8} {p.State,-11} {p.ExitCode,-5} {p.LinearMemoryBytes / 1024,-9} {p.InstructionsExecuted,-9} {p.Name}");
        }
    }

    private void ExecuteNetCommand(string arguments) {
        if (_networkService is null) {
            ShellOutput.WriteLine("Network service is unavailable.");
            return;
        }
        string[] parts = SplitArgs(arguments);
        string sub = parts.Length > 0 ? parts[0].ToLowerInvariant() : "status";
        switch (sub) {
            case "status": {
                NetworkStatusSummary s = _networkService.GetStatus();
                string dns = s.DnsServers.Length > 0 ? string.Join(", ", s.DnsServers) : "-";
                ShellOutput.WriteLine($"State  : {s.State} (Stack={s.IsStackAvailable}, Adapters={s.AdapterCount})");
                ShellOutput.WriteLine($"Adapter: {(string.IsNullOrEmpty(s.PrimaryAdapterName) ? "-" : s.PrimaryAdapterName)} ({s.MacAddress})");
                ShellOutput.WriteLine($"Mode   : {s.Mode}  IP={s.IpAddress}  Mask={s.SubnetMask}  GW={s.DefaultGateway}");
                ShellOutput.WriteLine($"DNS    : {dns}  Host={s.HostName}");
                if (!string.IsNullOrEmpty(s.LastMessage)) {
                    ShellOutput.WriteLine($"Detail : {s.LastMessage}");
                }
                break;
            }
            case "dhcp": {
                bool ok = _networkService.RenewDhcp(out string msg);
                ShellOutput.WriteLine(ok ? $"DHCP OK: {msg}" : $"DHCP FAILED: {msg}");
                break;
            }
            case "ping": {
                string target = parts.Length > 1 ? parts[1] : "10.0.2.2";
                NetworkPingReply reply = _networkService.PingOnce(target, sequence: 1, timeoutMs: 2000);
                ShellOutput.WriteLine(reply.Succeeded
                    ? $"Reply from {reply.ResolvedIp}: time={reply.RoundTripMs}ms"
                    : $"Ping {target} failed: {reply.Message}");
                break;
            }
            default:
                ShellOutput.WriteLine("Usage: os net [status | dhcp | ping <host>]");
                break;
        }
    }

    private void ExecuteKernelLogCommand(string arguments) {
        if (_log is null) {
            ShellOutput.WriteLine("Kernel log is unavailable.");
            return;
        }

        int count = DefaultKlogCount;
        if (!string.IsNullOrWhiteSpace(arguments)) {
            if (!int.TryParse(arguments.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count <= 0) {
                ShellOutput.WriteLine("Usage: klog [count]");
                return;
            }
            if (count > MaxKlogCount) {
                count = MaxKlogCount;
            }
        }

        IReadOnlyList<LogEntry> entries = _log.GetRecentEntries(count);
        if (entries.Count == 0) {
            ShellOutput.WriteLine("Kernel log is empty.");
            return;
        }

        ShellOutput.WriteLine($"Recent kernel log entries ({entries.Count}):");
        for (int index = 0; index < entries.Count; index++) {
            ShellOutput.WriteLine(FormatLogEntry(entries[index]));
        }
    }

    private void ExecuteInstallCommand(string arguments) {
        if (_installerService is null) {
            ShellOutput.WriteLine("Installer service is unavailable.");
            return;
        }

        string trimmed = arguments.Trim();
        if (trimmed.Length == 0 || string.Equals(trimmed, "list", StringComparison.OrdinalIgnoreCase)) {
            InstallTargetInfo[] targets = _installerService.DiscoverTargets();
            if (targets.Length == 0) {
                ShellOutput.WriteLine("No eligible writable volumes or blank disks were found.");
                return;
            }

            ShellOutput.WriteLine("Eligible install targets:");
            for (int index = 0; index < targets.Length; index++) {
                InstallTargetInfo target = targets[index];
                string rec = target.IsRecommended ? " [Recommended]" : string.Empty;
                ShellOutput.WriteLine($"  [{index}] {target.Description}{rec}");
            }
            return;
        }

        string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string tz = _timeService?.CurrentTimeZoneId ?? "UTC";
        bool use24Hour = _timeService?.Use24HourClock ?? false;

        if (parts.Length >= 3 && string.Equals(parts[0], "disk", StringComparison.OrdinalIgnoreCase)) {
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int diskIndex)) {
                ShellOutput.WriteLine("Usage: os install disk <index> FORMAT");
                return;
            }

            string confirm = parts[2];
            InstallResult result = _installerService.Install(new InstallRequest(
                TargetKind: InstallTargetKind.UnformattedPhysicalDisk,
                TargetDriveLetter: null,
                TargetDiskIndex: diskIndex,
                ConfirmationText: confirm,
                CopyEmbeddedAssets: true,
                CreateDefaultConfig: true,
                InitialUserName: "admin",
                InitialPassword: string.Empty,
                TimezoneId: tz,
                Use24HourTime: use24Hour,
                OverwriteExisting: false));
            PrintInstallResult(result);
            return;
        }

        string driveArg = parts[0].Trim().TrimEnd('\\', ':');
        if (driveArg.Length != 1 || !char.IsLetter(driveArg[0])) {
            ShellOutput.WriteLine("Usage: os install [list | <drive:> [overwrite] | disk <index> FORMAT]");
            return;
        }

        bool overwrite = parts.Length >= 2 && string.Equals(parts[1], "overwrite", StringComparison.OrdinalIgnoreCase);
        InstallResult volResult = _installerService.Install(new InstallRequest(
            TargetKind: InstallTargetKind.ExistingVolume,
            TargetDriveLetter: driveArg,
            TargetDiskIndex: null,
            ConfirmationText: string.Empty,
            CopyEmbeddedAssets: true,
            CreateDefaultConfig: true,
            InitialUserName: "admin",
            InitialPassword: string.Empty,
            TimezoneId: tz,
            Use24HourTime: use24Hour,
            OverwriteExisting: overwrite));
        PrintInstallResult(volResult);
    }

    private static void PrintInstallResult(InstallResult result) {
        for (int index = 0; index < result.LogLines.Length; index++) {
            ShellOutput.WriteLine("  " + result.LogLines[index]);
        }
        ShellOutput.WriteLine(result.Success ? $"SUCCESS: {result.Summary}" : $"FAILED: {result.Summary}");
    }

    private PreOsAction ExecuteBootCommand(string arguments) {
        if (_bootEnvironment is null) {
            ShellOutput.WriteLine("Boot environment service is unavailable.");
            return PreOsAction.None;
        }

        string trimmed = arguments.Trim();
        if (string.Equals(trimmed, "gui", StringComparison.OrdinalIgnoreCase)) {
            _isOsMenuMode = false;
            return PreOsAction.OpenGraphicalBootMenu;
        }

        if (trimmed.Length == 0 || string.Equals(trimmed, "cli", StringComparison.OrdinalIgnoreCase)) {
            if (_bootMenu is null) {
                ShellOutput.WriteLine("Interactive Boot Manager is unavailable; use 'os boot list' or 'os boot <idx|id>'.");
                return PreOsAction.None;
            }

            BootTarget target = _bootMenu.Run(enableCountdown: false, allowGuiSwitch: true);
            ShellOutput.RedrawAfterModeReturn();
            if (_bootMenu.RequestedGuiBootMenu) {
                _isOsMenuMode = false;
                return PreOsAction.OpenGraphicalBootMenu;
            }

            if (target == BootTarget.GraphicalOs) {
                _isOsMenuMode = false;
                return PreOsAction.LaunchGraphicalOs;
            }

            return PreOsAction.None;
        }

        if (string.Equals(trimmed, "list", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "drives", StringComparison.OrdinalIgnoreCase)) {
            PrintBootableDrivesAndEntries();
            return PreOsAction.None;
        }

        if (trimmed.StartsWith("switch ", StringComparison.OrdinalIgnoreCase)) {
            trimmed = trimmed.Substring(7).Trim();
        }

        if (trimmed.StartsWith("default", StringComparison.OrdinalIgnoreCase)) {
            string targetArg = trimmed.Length > 7 ? trimmed.Substring(7).Trim() : string.Empty;
            if (targetArg.Length == 0) {
                BootEntry def = _bootEnvironment.GetDefaultBootEntry();
                ShellOutput.WriteLine($"Default boot target: {def.Title} ({def.Id})");
                return PreOsAction.None;
            }

            _bootEnvironment.TrySetDefaultBootEntry(targetArg, out string defaultMsg);
            ShellOutput.WriteLine(defaultMsg);
            return PreOsAction.None;
        }

        if (!_bootEnvironment.TrySelectBootEntry(trimmed, out string selectMsg)) {
            ShellOutput.WriteLine(selectMsg);
            return PreOsAction.None;
        }

        ShellOutput.WriteLine(selectMsg);
        if (_bootEnvironment.ActiveBootEntry?.Kind == BootEntryKind.PreOsShell) {
            return PreOsAction.None;
        }

        _isOsMenuMode = false;
        return PreOsAction.LaunchGraphicalOs;
    }

    private void PrintBootableDrivesAndEntries() {
        if (_diskManagement is not null) {
            BootableDriveInfo[] drives = _diskManagement.DiscoverBootableDrives();
            if (drives.Length > 0) {
                ShellOutput.WriteLine("All Detected Drives (OS / PreOS / Bootloader):");
                ShellOutput.WriteLine("Disk  Media      Table  Drive  OS                  PreOS  Bootloader");
                ShellOutput.WriteLine("----  ---------  -----  -----  ------------------  -----  --------------------");
                for (int i = 0; i < drives.Length; i++) {
                    BootableDriveInfo d = drives[i];
                    string drv = string.IsNullOrEmpty(d.DataDriveLetter) ? "-" : $"{d.DataDriveLetter}:\\";
                    string osCol = d.HasOs ? d.OsLabel : "No";
                    string preOsCol = d.HasPreOs ? "Yes" : "No";
                    string bootCol = d.HasBootloader ? d.BootloaderLabel : "No";
                    ShellOutput.WriteLine(
                        $"{d.DiskIndex,-4}  {d.MediaType,-9}  {d.PartitionTable,-5}  {drv,-5}  {osCol,-18}  {preOsCol,-5}  {bootCol}");
                }
                ShellOutput.WriteLine();
            }
        }

        if (_bootEnvironment is null) {
            return;
        }

        IReadOnlyList<BootEntry> entries = _bootEnvironment.DiscoverBootEntries();
        BootEntry? active = _bootEnvironment.ActiveBootEntry;
        ShellOutput.WriteLine("Selectable Boot Targets:");
        for (int index = 0; index < entries.Count; index++) {
            BootEntry entry = entries[index];
            string defTag = entry.IsDefault ? " [Default]" : string.Empty;
            string actTag = active is not null && string.Equals(active.Id, entry.Id, StringComparison.OrdinalIgnoreCase) ? " [Active]" : string.Empty;
            string extTag = entry.IsBootable ? string.Empty : " [External]";
            ShellOutput.WriteLine($"  [{index + 1}] {entry.Id,-14} {entry.Title}{defTag}{actTag}{extTag}");
            ShellOutput.WriteLine($"      OS={(entry.HasOs ? "Yes" : "No")}  PreOS={(entry.HasPreOs ? "Yes" : "No")}  Bootloader={(entry.HasBootloader ? entry.BootloaderInfo : "No")}");
        }
    }

    private void ExecutePersistedDrivesCommand(string arguments) {
        if (_diskManagement is null) {
            ShellOutput.WriteLine("Disk management service is unavailable.");
            return;
        }

        string trimmed = arguments.Trim();
        if (trimmed.Length == 0 || string.Equals(trimmed, "list", StringComparison.OrdinalIgnoreCase)) {
            PersistedDriveMapping[] mappings = _diskManagement.GetPersistedDriveMappings();
            if (mappings.Length == 0) {
                ShellOutput.WriteLine("No persisted drive entries found in central .metaDisk.");
                return;
            }

            ShellOutput.WriteLine("Centralized OS-drive .metaDisk entries:");
            ShellOutput.WriteLine("Letter  VolumeKey         StartSector   SectorCount   Status");
            ShellOutput.WriteLine("------  ----------------  ------------  ------------  ----------------");
            for (int i = 0; i < mappings.Length; i++) {
                PersistedDriveMapping m = mappings[i];
                string status = m.IsBootedOs ? "Online [Boot OS]" : (m.IsOnline ? "Online" : "Offline");
                ShellOutput.WriteLine($"{m.Letter}:\\     {m.VolumeKey:X16}  {m.StartSector,-12}  {m.SectorCount,-12}  {status}");
            }
            return;
        }

        if (string.Equals(trimmed, "prune", StringComparison.OrdinalIgnoreCase)) {
            _diskManagement.PruneOfflineDriveMappings(out string pruneMsg);
            ShellOutput.WriteLine(pruneMsg);
            return;
        }

        if (trimmed.StartsWith("remove ", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("del ", StringComparison.OrdinalIgnoreCase)) {
            int sep = trimmed.IndexOf(' ');
            string arg = trimmed.Substring(sep + 1).Trim();
            _diskManagement.RemovePersistedDriveMapping(arg, out string rmMsg);
            ShellOutput.WriteLine(rmMsg);
            return;
        }

        ShellOutput.WriteLine("Usage: os drives [list | remove <letter|volumeKey> | prune]");
    }

    private void ExecuteBootInfoCommand() {
        if (_bootEnvironment is null) {
            ShellOutput.WriteLine("Boot environment service is unavailable.");
            return;
        }

        _bootEnvironment.Refresh();
        BootEnvironmentInfo info = _bootEnvironment.GetInfo();
        BootEntry defaultEntry = _bootEnvironment.GetDefaultBootEntry();
        BootEntry? activeEntry = _bootEnvironment.ActiveBootEntry;
        ShellOutput.WriteLine($"Boot Mode         : {info.Mode}");
        ShellOutput.WriteLine($"Active Target     : {(activeEntry is not null ? $"{activeEntry.Title} ({activeEntry.Id})" : "(auto)")}");
        ShellOutput.WriteLine($"Default Target    : {defaultEntry.Title} ({defaultEntry.Id})");
        ShellOutput.WriteLine($"Live Boot Media   : {(info.IsLiveBootMedia ? "Yes" : "No")}");
        ShellOutput.WriteLine($"Installed On Disk : {(info.HasInstalledOsOnDisk ? $"Yes ({info.InstalledSystemDriveRoot})" : "No")}");
        ShellOutput.WriteLine($"Kernel Cmdline    : {(string.IsNullOrEmpty(info.KernelCmdline) ? "(none)" : info.KernelCmdline)}");
        ShellOutput.WriteLine($"Embedded Backups  : {info.EmbeddedAssetCount} asset(s)");
    }

    private void ExecuteDisplayCommand(string arguments) {
        if (_displayMode is null) {
            ShellOutput.WriteLine("Display mode controller is unavailable.");
            return;
        }

        if (string.IsNullOrWhiteSpace(arguments)
            || string.Equals(arguments, "current", StringComparison.OrdinalIgnoreCase)
            || string.Equals(arguments, "info", StringComparison.OrdinalIgnoreCase)) {
            PrintDisplayStatus();
            return;
        }

        if (string.Equals(arguments, "list", StringComparison.OrdinalIgnoreCase)) {
            PrintDisplayModes();
            return;
        }

        SplitFirstToken(arguments, out string subcommand, out string rest);
        if (string.Equals(subcommand, "set", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(rest)) {
            SetDisplayResolution(rest.Trim());
            return;
        }
        if (string.Equals(subcommand, "scale", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(rest)) {
            SetDisplayScale(rest.Trim());
            return;
        }

        ShellOutput.WriteLine("Usage: display [current | list | set <index | WxH | auto> | scale <auto | 100 | 125 | 150 | 175 | 200>]");
    }

    private void PrintDisplayStatus() {
        if (_displayMode is null) {
            return;
        }

        DisplayInfo info = _displayMode.GetDisplayInfo();
        string targetText = info.PreferredWidth.HasValue && info.PreferredHeight.HasValue
            ? $"{info.PreferredWidth.Value}x{info.PreferredHeight.Value}"
            : "Auto (firmware/driver default)";

        int savedScale = _registryService?.GetInt(DisplayScaleRegistryKey, 0) ?? 0;
        string scaleText = savedScale > 0 ? $"{savedScale}% (custom)" : "Auto";

        ShellOutput.WriteLine($"Driver         : {info.DriverName} ({info.DeviceName})");
        ShellOutput.WriteLine($"Current Mode   : {info.Width}x{info.Height}x{info.BitsPerPixel}");
        ShellOutput.WriteLine($"Mode Switching : {(info.SupportsModeSwitching ? "Supported (runtime)" : "Not supported (firmware GOP/EDID only)")}");
        ShellOutput.WriteLine($"Graphical Mode : {targetText}");
        ShellOutput.WriteLine($"Display Scale  : {scaleText}");
        if (!info.SupportsModeSwitching) {
            ShellOutput.WriteLine("Tip: In VirtualBox, set Graphics Controller to VMSVGA to change resolution from PreOS.");
        }
    }

    private void PrintDisplayModes() {
        if (_displayMode is null) {
            return;
        }

        DisplayInfo info = _displayMode.GetDisplayInfo();
        IReadOnlyList<DisplayResolution> modes = _displayMode.GetAvailableResolutions();
        ShellOutput.WriteLine($"Available display modes ({modes.Count}) via {info.DriverName}:");
        for (int index = 0; index < modes.Count; index++) {
            DisplayResolution mode = modes[index];
            bool isCurrent = mode.Width == info.Width && mode.Height == info.Height;
            bool isPreferred = info.PreferredWidth == mode.Width && info.PreferredHeight == mode.Height;
            string marker = isPreferred ? " [selected]" : isCurrent ? " [current]" : string.Empty;
            ShellOutput.WriteLine($"  {index + 1,2}. {mode.Width}x{mode.Height} ({mode.BitsPerPixel}-bit){marker}");
        }
        ShellOutput.WriteLine("Use 'display set <index>', 'display set <WIDTHxHEIGHT>' (e.g. 2560x1440), or 'display set auto'.");
    }

    private void SetDisplayResolution(string target) {
        if (_displayMode is null) {
            return;
        }

        if (string.Equals(target, "auto", StringComparison.OrdinalIgnoreCase)) {
            _displayMode.ClearPreferredResolution();
            if (_registryService is not null) {
                _registryService.DeleteKey(DisplayWidthRegistryKey);
                _registryService.DeleteKey(DisplayHeightRegistryKey);
                bool saved = _registryService.Save();
                ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
                    ? "Reset graphical resolution to automatic default and saved."
                    : "Reset graphical resolution to automatic default in volatile memory.");
            } else {
                ShellOutput.WriteLine("Reset graphical resolution to automatic default.");
            }
            return;
        }

        int width;
        int height;
        IReadOnlyList<DisplayResolution> modes = _displayMode.GetAvailableResolutions();
        if (int.TryParse(target, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)) {
            if (index < 1 || index > modes.Count) {
                ShellOutput.WriteLine($"Mode index {index} is out of range (1..{modes.Count}).");
                return;
            }
            DisplayResolution chosen = modes[index - 1];
            width = chosen.Width;
            height = chosen.Height;
        } else if (!DisplayResolution.TryParse(target, out width, out height)) {
            ShellOutput.WriteLine($"Invalid resolution '{target}'. Expected <index>, <WIDTHxHEIGHT> (e.g. 1920x1080), or 'auto'.");
            return;
        }

        if (!_displayMode.TrySelectResolution(width, height, out string message)) {
            ShellOutput.WriteLine(message);
            return;
        }

        if (_registryService is not null) {
            _registryService.SetInt(DisplayWidthRegistryKey, width);
            _registryService.SetInt(DisplayHeightRegistryKey, height);
            bool saved = _registryService.Save();
            ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
                ? $"{message} Saved to registry."
                : $"{message} Stored in volatile memory.");
        } else {
            ShellOutput.WriteLine(message);
        }
    }

    private void SetDisplayScale(string target) {
        if (_registryService is null) {
            ShellOutput.WriteLine("Registry service is unavailable.");
            return;
        }

        if (string.Equals(target, "auto", StringComparison.OrdinalIgnoreCase)) {
            _registryService.DeleteKey(DisplayScaleRegistryKey);
            bool savedAuto = _registryService.Save();
            ShellOutput.WriteLine(savedAuto && !_registryService.IsVolatileFallback
                ? "Display scale set to Auto and saved."
                : "Display scale set to Auto in volatile memory.");
            return;
        }

        string normalized = target.Trim().TrimEnd('%');
        if (!int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct) || pct < 75 || pct > 250) {
            ShellOutput.WriteLine($"Invalid display scale '{target}'. Expected 'auto' or 75..250 (e.g. 100, 125, 150, 175, 200).");
            return;
        }

        _registryService.SetInt(DisplayScaleRegistryKey, pct);
        bool saved = _registryService.Save();
        ShellOutput.WriteLine(saved && !_registryService.IsVolatileFallback
            ? $"Display scale set to {pct}% and saved."
            : $"Display scale set to {pct}% in volatile memory.");
    }

    /* :: :: OS Submenu Commands :: END :: */
    // //
    /* :: :: File & Shell Commands :: START :: */

    private static void PrintHelp() {
        ShellOutput.WriteLine("Standard commands:");
        ShellOutput.WriteLine("  ls / dir [path]        List files and directories");
        ShellOutput.WriteLine($"  cd <path | drive:>     Change directory or switch drives (cd AA:\\; max {YVolumeManager.MaxDriveNameLength} letters)");
        ShellOutput.WriteLine("  pwd                    Print the current directory");
        ShellOutput.WriteLine("  cat / type <file>      Display a text file");
        ShellOutput.WriteLine("  tree [path]            Display a directory tree");
        ShellOutput.WriteLine("  mkdir <directory>      Create a directory");
        ShellOutput.WriteLine("  rm / del <file>        Delete a file");
        ShellOutput.WriteLine("  rmdir <directory>      Delete a directory tree");
        ShellOutput.WriteLine("  write <file> <text>    Write text to a file");
        ShellOutput.WriteLine("  drives                 List mounted drive letters");
        ShellOutput.WriteLine("  space [drive:]         Scan and report free space in the background");
        ShellOutput.WriteLine("  diskmanager            Open the interactive disk manager");
        ShellOutput.WriteLine("  testwrite              Create sample files on C:");
        ShellOutput.WriteLine("  display [args]         Inspect or choose graphical display resolution");
        ShellOutput.WriteLine("  os [command]           Open OS settings submenu or run an OS command");
        ShellOutput.WriteLine("  shutdown / halt        Shut down the system");
        ShellOutput.WriteLine("  clear / cls            Clear the screen");
    }

    private static bool IsDirectDriveSwitch(string path) {
        int colonIndex = path.IndexOf(':');
        if (colonIndex <= 0 || colonIndex > YVolumeManager.MaxDriveNameLength
            || !YVolumeManager.TryNormalizeDriveName(path.Substring(0, colonIndex), out _)) {
            return false;
        }

        string suffix = path.Substring(colonIndex + 1);
        return suffix.Length == 0 || (suffix.Length == 1 && (suffix[0] == '\\' || suffix[0] == '/'));
    }

    private void ChangeDirectory(string target) {
        if (string.IsNullOrWhiteSpace(target)) {
            ShellOutput.WriteLine(YDirectory.GetCurrentDirectory());
            return;
        }

        if (target.StartsWith("/d ", StringComparison.OrdinalIgnoreCase)) {
            target = target.Substring(3).Trim();
        }
        target = Unquote(target);

        int colonIndex = target.IndexOf(':');
        if (colonIndex > 0 && colonIndex <= YVolumeManager.MaxDriveNameLength
            && YVolumeManager.TryNormalizeDriveName(target.Substring(0, colonIndex), out string driveName)) {
            string suffix = target.Substring(colonIndex + 1);
            if (suffix.Length == 0) {
                if (!YVolumeManager.SetCurrentDrive(driveName)) {
                    ShellOutput.WriteLine($"Drive {driveName}:\\ is not mounted.");
                }
                return;
            }

            if (!YVolumeManager.TryGetVolumePath(driveName, out _)) {
                ShellOutput.WriteLine($"Drive {driveName}:\\ is not mounted.");
                return;
            }

            if (suffix.Length == 1 && (suffix[0] == '\\' || suffix[0] == '/')) {
                target = $"{driveName}:\\";
            }
        }

        if (!YDirectory.Exists(target)) {
            ShellOutput.WriteLine($"The system cannot find the path specified: {target}");
            return;
        }

        try {
            YDirectory.SetCurrentDirectory(target);
        } catch (IOException exception) {
            _log?.Warning("PreOsShell", $"cd '{target}' failed: {exception.Message}");
            ShellOutput.WriteLine($"cd error: {exception.Message}");
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning("PreOsShell", $"cd '{target}' denied: {exception.Message}");
            ShellOutput.WriteLine($"cd error: {exception.Message}");
        } catch (ArgumentException exception) {
            _log?.Warning("PreOsShell", $"cd '{target}' invalid: {exception.Message}");
            ShellOutput.WriteLine($"cd error: {exception.Message}");
        }
    }

    private void ListDirectory(string path) {
        path = Unquote(path);
        if (!_fileSystem.DirectoryExists(path)) {
            ShellOutput.WriteLine($"Directory not found: {path}");
            return;
        }

        ShellOutput.WriteLine($"\n Directory of {YPath.ToWindowsDisplay(path)}\n");
        string[] directories = _fileSystem.GetDirectories(path);
        string[] files = _fileSystem.GetFiles(path);
        for (int index = 0; index < directories.Length; index++) {
            ShellOutput.WriteLine($"  <DIR>          {ExtractLeafName(directories[index])}");
        }
        for (int index = 0; index < files.Length; index++) {
            ulong size = 0;
            try {
                long fileLength = _fileSystem.GetFileLength(files[index]);
                size = fileLength > 0 ? (ulong)fileLength : 0UL;
            } catch (IOException exception) {
                _log?.Warning("PreOsShell", $"Could not stat '{files[index]}': {exception.Message}");
            } catch (UnauthorizedAccessException exception) {
                _log?.Warning("PreOsShell", $"Could not stat '{files[index]}': {exception.Message}");
            } catch (ArgumentException exception) {
                _log?.Warning("PreOsShell", $"Could not stat '{files[index]}': {exception.Message}");
            } catch (NotSupportedException exception) {
                _log?.Warning("PreOsShell", $"Could not stat '{files[index]}': {exception.Message}");
            }
            ShellOutput.WriteLine($"  {YVolumeManager.FormatSize(size),-13} {ExtractLeafName(files[index])}");
        }
        ShellOutput.WriteLine($"\n  {files.Length} File(s), {directories.Length} Dir(s)\n");
    }

    private void CatFile(string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            ShellOutput.WriteLine("Usage: cat <file>");
            return;
        }
        path = Unquote(path);
        if (ProtectedSystemPaths.IsVfsProtected(path)) {
            ShellOutput.WriteLine(ProtectedSystemPaths.GetProtectionReason(path));
            return;
        }
        if (!_fileSystem.FileExists(path)) {
            ShellOutput.WriteLine($"File not found: {path}");
            return;
        }
        try {
            ShellOutput.WriteLine(_fileSystem.ReadAllText(path));
        } catch (IOException exception) {
            _log?.Warning("PreOsShell", $"cat '{path}' failed: {exception.Message}");
            ShellOutput.WriteLine($"cat error: {exception.Message}");
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning("PreOsShell", $"cat '{path}' denied: {exception.Message}");
            ShellOutput.WriteLine($"cat error: {exception.Message}");
        } catch (ArgumentException exception) {
            _log?.Warning("PreOsShell", $"cat '{path}' invalid: {exception.Message}");
            ShellOutput.WriteLine($"cat error: {exception.Message}");
        }
    }

    private void CreateDirectory(string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            ShellOutput.WriteLine("Usage: mkdir <directory>");
            return;
        }
        path = Unquote(path);
        try {
            _fileSystem.EnsureDirectory(path);
        } catch (IOException exception) {
            _log?.Warning("PreOsShell", $"mkdir '{path}' failed: {exception.Message}");
            ShellOutput.WriteLine($"mkdir error: {exception.Message}");
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning("PreOsShell", $"mkdir '{path}' denied: {exception.Message}");
            ShellOutput.WriteLine($"mkdir error: {exception.Message}");
        } catch (ArgumentException exception) {
            _log?.Warning("PreOsShell", $"mkdir '{path}' invalid: {exception.Message}");
            ShellOutput.WriteLine($"mkdir error: {exception.Message}");
        }
    }

    private void DeleteFile(string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            ShellOutput.WriteLine("Usage: rm <file>");
            return;
        }
        path = Unquote(path);
        if (ProtectedSystemPaths.IsVfsProtected(path)) {
            ShellOutput.WriteLine(ProtectedSystemPaths.GetProtectionReason(path));
            return;
        }
        if (!_fileSystem.FileExists(path)) {
            ShellOutput.WriteLine($"File not found: {path}");
            return;
        }
        try {
            _fileSystem.DeleteFile(path);
        } catch (IOException exception) {
            _log?.Warning("PreOsShell", $"rm '{path}' failed: {exception.Message}");
            ShellOutput.WriteLine($"rm error: {exception.Message}");
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning("PreOsShell", $"rm '{path}' denied: {exception.Message}");
            ShellOutput.WriteLine($"rm error: {exception.Message}");
        } catch (ArgumentException exception) {
            _log?.Warning("PreOsShell", $"rm '{path}' invalid: {exception.Message}");
            ShellOutput.WriteLine($"rm error: {exception.Message}");
        }
    }

    private void DeleteDirectory(string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            ShellOutput.WriteLine("Usage: rmdir <directory>");
            return;
        }
        path = Unquote(path);
        if (!_fileSystem.DirectoryExists(path)) {
            ShellOutput.WriteLine($"Directory not found: {path}");
            return;
        }
        try {
            YDirectory.Delete(path, recursive: true);
        } catch (IOException exception) {
            _log?.Warning("PreOsShell", $"rmdir '{path}' failed: {exception.Message}");
            ShellOutput.WriteLine($"rmdir error: {exception.Message}");
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning("PreOsShell", $"rmdir '{path}' denied: {exception.Message}");
            ShellOutput.WriteLine($"rmdir error: {exception.Message}");
        } catch (ArgumentException exception) {
            _log?.Warning("PreOsShell", $"rmdir '{path}' invalid: {exception.Message}");
            ShellOutput.WriteLine($"rmdir error: {exception.Message}");
        }
    }

    private void WriteFile(string arguments) {
        string path;
        string content;
        if (arguments.Length > 0 && (arguments[0] == '"' || arguments[0] == '\'')) {
            char quote = arguments[0];
            int closingQuote = arguments.IndexOf(quote, 1);
            if (closingQuote < 0) {
                ShellOutput.WriteLine("Usage: write <file> <text>");
                return;
            }
            path = arguments.Substring(1, closingQuote - 1);
            content = arguments.Substring(closingQuote + 1).TrimStart();
        } else {
            int separator = arguments.IndexOf(' ');
            if (separator <= 0) {
                ShellOutput.WriteLine("Usage: write <file> <text>");
                return;
            }
            path = arguments.Substring(0, separator).Trim();
            content = arguments.Substring(separator + 1);
        }
        if (string.IsNullOrEmpty(path)) {
            ShellOutput.WriteLine("Usage: write <file> <text>");
            return;
        }
        if (ProtectedSystemPaths.IsVfsProtected(path)) {
            ShellOutput.WriteLine(ProtectedSystemPaths.GetProtectionReason(path));
            return;
        }
        try {
            _fileSystem.WriteAllText(path, content);
            ShellOutput.WriteLine($"Wrote {content.Length} characters to {YPath.ToWindowsDisplay(path)}");
        } catch (IOException exception) {
            _log?.Warning("PreOsShell", $"write '{path}' failed: {exception.Message}");
            ShellOutput.WriteLine($"write error: {exception.Message}");
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning("PreOsShell", $"write '{path}' denied: {exception.Message}");
            ShellOutput.WriteLine($"write error: {exception.Message}");
        } catch (ArgumentException exception) {
            _log?.Warning("PreOsShell", $"write '{path}' invalid: {exception.Message}");
            ShellOutput.WriteLine($"write error: {exception.Message}");
        }
    }

    private void PrintTree(string path) {
        if (!_fileSystem.DirectoryExists(path)) {
            ShellOutput.WriteLine($"Directory not found: {path}");
            return;
        }
        ShellOutput.WriteLine(YPath.ToWindowsDisplay(path));
        PrintTreeRecursive(path, string.Empty, 0);
    }

    private void PrintTreeRecursive(string currentPath, string indent, int depth) {
        if (depth >= 16) {
            return;
        }

        string[] directories = _fileSystem.GetDirectories(currentPath);
        string[] files = _fileSystem.GetFiles(currentPath);
        int itemCount = directories.Length + files.Length;
        int itemIndex = 0;
        for (int index = 0; index < directories.Length; index++) {
            bool isLast = ++itemIndex == itemCount;
            ShellOutput.WriteLine($"{indent}{(isLast ? "\\---" : "+---")}[{ExtractLeafName(directories[index])}]");
            PrintTreeRecursive(directories[index], indent + (isLast ? "    " : "|   "), depth + 1);
        }
        for (int index = 0; index < files.Length; index++) {
            bool isLast = ++itemIndex == itemCount;
            ShellOutput.WriteLine($"{indent}{(isLast ? "\\---" : "+---")}{ExtractLeafName(files[index])}");
        }
    }

    private void TestWrite() {
        if (!YVolumeManager.TryGetVolumePath('C', out string cMount)) {
            ShellOutput.WriteLine("C: is not mounted.");
            return;
        }
        try {
            _fileSystem.EnsureDirectory(@"C:\System\Logs/DeepFolder\Sub");
            _fileSystem.WriteAllText(@"C:\welcome.txt", "Welcome to Yindows on C!");
            ShellOutput.WriteLine("Windows: " + _fileSystem.ReadAllText(@"C:\welcome.txt"));
            ShellOutput.WriteLine("Forward: " + _fileSystem.ReadAllText("C:/welcome.txt"));
            ShellOutput.WriteLine("Mixed: " + _fileSystem.ReadAllText(@"C:/System/Logs\..\..\welcome.txt"));
            ShellOutput.WriteLine("NT: " + _fileSystem.ReadAllText($"{cMount}/welcome.txt"));
        } catch (IOException exception) {
            _log?.Warning("PreOsShell", $"testwrite failed: {exception.Message}");
            ShellOutput.WriteLine($"testwrite error: {exception.Message}");
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning("PreOsShell", $"testwrite denied: {exception.Message}");
            ShellOutput.WriteLine($"testwrite error: {exception.Message}");
        } catch (ArgumentException exception) {
            _log?.Warning("PreOsShell", $"testwrite invalid: {exception.Message}");
            ShellOutput.WriteLine($"testwrite error: {exception.Message}");
        }
    }

    /* :: :: File & Shell Commands :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private static string ExtractLeafName(string path) {
        string trimmed = path.TrimEnd('\\', '/');
        int separator = trimmed.LastIndexOfAny(new[] { '\\', '/' });
        return separator >= 0 ? trimmed.Substring(separator + 1) : trimmed;
    }

    private static string Unquote(string value) {
        if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[value.Length - 1] == value[0]) {
            return value.Substring(1, value.Length - 2);
        }
        return value;
    }

    private static void SplitFirstToken(string input, out string firstToken, out string remainder) {
        string trimmed = input.Trim();
        if (trimmed.Length == 0) {
            firstToken = string.Empty;
            remainder = string.Empty;
            return;
        }

        char quote = '\0';
        for (int index = 0; index < trimmed.Length; index++) {
            char character = trimmed[index];
            if ((character == '"' || character == '\'') && (quote == '\0' || quote == character)) {
                quote = quote == '\0' ? character : '\0';
            } else if (char.IsWhiteSpace(character) && quote == '\0') {
                firstToken = trimmed.Substring(0, index);
                remainder = trimmed.Substring(index + 1).TrimStart();
                return;
            }
        }

        firstToken = trimmed;
        remainder = string.Empty;
    }

    private static string[] SplitArgs(string input) {
        List<string> arguments = new();
        StringBuilder current = new();
        char quote = '\0';
        bool hasToken = false;

        for (int index = 0; index < input.Length; index++) {
            char character = input[index];
            if ((character == '"' || character == '\'') && (quote == '\0' || quote == character)) {
                quote = quote == '\0' ? character : '\0';
                hasToken = true;
            } else if (char.IsWhiteSpace(character) && quote == '\0') {
                if (hasToken || current.Length > 0) {
                    arguments.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            } else {
                current.Append(character);
                hasToken = true;
            }
        }

        if (hasToken || current.Length > 0) {
            arguments.Add(current.ToString());
        }
        return arguments.ToArray();
    }

    private static string FormatRegistryType(RegistryValueType valueType) {
        return valueType switch {
            RegistryValueType.String => "str",
            RegistryValueType.Int32 => "int",
            RegistryValueType.Boolean => "bool",
            _ => "str",
        };
    }

    private static bool TryParseBoolValue(string value, out bool parsed) {
        if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.Ordinal)) {
            parsed = true;
            return true;
        }
        if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "0", StringComparison.Ordinal)) {
            parsed = false;
            return true;
        }
        parsed = false;
        return false;
    }

    private static bool TryNormalizeHexColor(string input, out string normalized) {
        normalized = string.Empty;
        if (input.Length != 7 || input[0] != '#') {
            return false;
        }
        for (int index = 1; index < input.Length; index++) {
            char ch = input[index];
            bool isHex = (ch >= '0' && ch <= '9')
                || (ch >= 'A' && ch <= 'F')
                || (ch >= 'a' && ch <= 'f');
            if (!isHex) {
                return false;
            }
        }
        normalized = input.ToUpperInvariant();
        return true;
    }

    private static string FormatDateTime(DateTime value) {
        return $"{value.Year:D4}-{value.Month:D2}-{value.Day:D2} {value.Hour:D2}:{value.Minute:D2}:{value.Second:D2}";
    }

    private static string FormatLogEntry(LogEntry entry) {
        string levelText = entry.Level switch {
            LogLevel.Debug => "DEBUG",
            LogLevel.Info => "INFO",
            LogLevel.Warning => "WARN",
            LogLevel.Error => "ERROR",
            _ => "INFO",
        };
        DateTime t = entry.TimestampUtc;
        return $"[{t.Hour:D2}:{t.Minute:D2}:{t.Second:D2}][{levelText}][{entry.Source}] {entry.Message}";
    }

    /* :: :: Helpers :: END :: */
}
