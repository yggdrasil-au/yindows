#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Paths;

namespace yggdrasilKernel.OS.Registry;

public static class OsRegistryKeys {
    public const string BootTimeoutSeconds = @"HKLM\Boot\TimeoutSeconds";
    public const string BootDefaultEntryId = @"HKLM\Boot\DefaultEntryId";
    public const string SystemTimeZone = @"HKLM\System\TimeZone";
    public const string SystemUse24HourClock = @"HKLM\System\Time\Use24HourClock";
    public const string DesktopBackgroundMode = @"HKLM\System\Desktop\BackgroundMode";
    public const string DesktopBackgroundColor = @"HKLM\System\Desktop\BackgroundColor";
    public const string DesktopWallpaperPath = @"HKLM\System\Desktop\WallpaperPath";
    public const string DesktopLivePackId = @"HKLM\System\Desktop\LivePackId";
    public const string LockBackgroundMode = @"HKLM\System\LockScreen\BackgroundMode";
    public const string LockBackgroundColor = @"HKLM\System\LockScreen\BackgroundColor";
    public const string LockWallpaperPath = @"HKLM\System\LockScreen\WallpaperPath";
    public const string LockLivePackId = @"HKLM\System\LockScreen\LivePackId";
    public const string LiveDesktopBehavior = @"HKLM\System\Personalization\LiveDesktopBehavior";
    public const string LiveTargetFps = @"HKLM\System\Personalization\LiveTargetFps";
    public const string DisplayWidth = @"HKLM\System\Display\Width";
    public const string DisplayHeight = @"HKLM\System\Display\Height";
    public const string DisplayScalePercent = @"HKLM\System\Display\ScalePercent";
    public const string NetworkEnabled = @"HKLM\System\Network\Enabled";
    public const string NetworkMode = @"HKLM\System\Network\Mode";
    public const string NetworkIpAddress = @"HKLM\System\Network\IpAddress";
    public const string NetworkSubnetMask = @"HKLM\System\Network\SubnetMask";
    public const string NetworkGateway = @"HKLM\System\Network\Gateway";
    public const string NetworkDnsServers = @"HKLM\System\Network\DnsServers";
    public const string NetworkHostName = @"HKLM\System\Network\HostName";
}

public sealed class OsRegistryService : IRegistryService {
    private const string LogSource = "OsRegistry";

    private readonly ISystemVolumeService _volumeService;
    private readonly IFileSystemService _fileSystem;
    private readonly IKernelLog? _log;
    private readonly Dictionary<string, RegistryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    private ulong _sequence;
    private int _activeSlot = -1;

    /* :: :: Constructors :: START :: */

    public OsRegistryService(
        ISystemVolumeService volumeService,
        IFileSystemService fileSystem,
        IKernelLog? log = null
    ) {
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _log = log;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public bool IsVolatileFallback { get; private set; }
    public long Sequence => _sequence > long.MaxValue ? long.MaxValue : (long)_sequence;

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Load & Save :: START :: */

    public bool Load() {
        _entries.Clear();
        _sequence = 0;
        _activeSlot = -1;

        if (!_volumeService.HasSystemVolume) {
            IsVolatileFallback = true;
            SeedPhase1Defaults(includeTimeZoneDefault: true);
            _log?.Warning(LogSource, "No system volume mounted; running in volatile in-memory mode.");
            return false;
        }

        string? driveRoot = _volumeService.SystemDriveRoot;
        string slotAPath = OsPaths.RebaseToDrive(OsPaths.SystemRegistrySlotA, driveRoot);
        string slotBPath = OsPaths.RebaseToDrive(OsPaths.SystemRegistrySlotB, driveRoot);

        bool slotAExists = SafeFileExists(slotAPath);
        bool slotBExists = SafeFileExists(slotBPath);

        ulong seqA = 0;
        ulong seqB = 0;
        List<RegistryEntry> entriesA = new();
        List<RegistryEntry> entriesB = new();
        bool slotAValid = slotAExists && TryLoadSlot(slotAPath, "A", out seqA, out entriesA);
        bool slotBValid = slotBExists && TryLoadSlot(slotBPath, "B", out seqB, out entriesB);

        if (slotAValid && slotBValid) {
            if (seqB > seqA) {
                ApplyLoadedEntries(entriesB, seqB, 1);
            } else {
                ApplyLoadedEntries(entriesA, seqA, 0);
            }
            EnsureRequiredNonTimeZoneDefaults();
            IsVolatileFallback = _volumeService.IsSystemVolumeReadOnly;
            _log?.Info(LogSource, $"Loaded registry slot {(_activeSlot == 0 ? "A" : "B")} (sequence={_sequence}).");
            return true;
        }

        if (slotAValid) {
            if (slotBExists) {
                _log?.Warning(LogSource, "Slot B failed validation; recovered from slot A.");
            }
            ApplyLoadedEntries(entriesA, seqA, 0);
            EnsureRequiredNonTimeZoneDefaults();
            IsVolatileFallback = _volumeService.IsSystemVolumeReadOnly;
            _log?.Info(LogSource, $"Loaded registry slot A (sequence={_sequence}).");
            return true;
        }

        if (slotBValid) {
            if (slotAExists) {
                _log?.Warning(LogSource, "Slot A failed validation; recovered from slot B.");
            }
            ApplyLoadedEntries(entriesB, seqB, 1);
            EnsureRequiredNonTimeZoneDefaults();
            IsVolatileFallback = _volumeService.IsSystemVolumeReadOnly;
            _log?.Info(LogSource, $"Loaded registry slot B (sequence={_sequence}).");
            return true;
        }

        string legacyTzPath = OsPaths.RebaseToDrive(OsPaths.LegacyTimeZonePath, driveRoot);
        bool hasLegacyTimeZone = SafeFileExists(legacyTzPath);
        SeedPhase1Defaults(includeTimeZoneDefault: !hasLegacyTimeZone);

        if (slotAExists || slotBExists) {
            _log?.Warning(LogSource, "Both system registry slots failed CRC32; falling back to default registry values.");
            if (_volumeService.IsSystemVolumeReadOnly) {
                IsVolatileFallback = true;
                return false;
            }
            IsVolatileFallback = false;
            return false;
        }

        if (_volumeService.IsSystemVolumeReadOnly) {
            IsVolatileFallback = true;
            _log?.Warning(LogSource, "System volume is read-only; running registry in volatile mode.");
            return false;
        }

        IsVolatileFallback = false;
        _log?.Info(LogSource, "No existing system registry found; seeding Phase 1 defaults.");
        return Save();
    }

    public bool Save() {
        if (!_volumeService.HasSystemVolume || _volumeService.IsSystemVolumeReadOnly) {
            IsVolatileFallback = true;
            _log?.Warning(LogSource, "Skipped registry Save(): no writable system volume.");
            return false;
        }

        string? driveRoot = _volumeService.SystemDriveRoot;
        string configDir = OsPaths.RebaseToDrive(OsPaths.ConfigDirectory, driveRoot);
        string slotAPath = OsPaths.RebaseToDrive(OsPaths.SystemRegistrySlotA, driveRoot);
        string slotBPath = OsPaths.RebaseToDrive(OsPaths.SystemRegistrySlotB, driveRoot);

        int targetSlot = _activeSlot == 0 ? 1 : 0;
        string targetPath = targetSlot == 0 ? slotAPath : slotBPath;
        ulong nextSequence = _sequence + 1;

        try {
            _fileSystem.EnsureDirectory(configDir);
            string serialized = RegistryDocument.Serialize(nextSequence, _entries.Values);
            _fileSystem.WriteAllText(targetPath, serialized);
            _sequence = nextSequence;
            _activeSlot = targetSlot;
            IsVolatileFallback = false;
            _log?.Debug(LogSource, $"Saved registry to slot {(targetSlot == 0 ? "A" : "B")} (sequence={_sequence}).");
            return true;
        } catch (IOException exception) {
            IsVolatileFallback = true;
            _log?.Error(LogSource, $"Failed to write registry slot {(targetSlot == 0 ? "A" : "B")}: {exception.Message}");
            return false;
        } catch (UnauthorizedAccessException exception) {
            IsVolatileFallback = true;
            _log?.Error(LogSource, $"Access denied writing registry slot {(targetSlot == 0 ? "A" : "B")}: {exception.Message}");
            return false;
        } catch (NotSupportedException exception) {
            IsVolatileFallback = true;
            _log?.Error(LogSource, $"Unsupported filesystem operation writing registry: {exception.Message}");
            return false;
        }
    }

    /* :: :: Load & Save :: END :: */
    // //
    /* :: :: CRUD Operations :: START :: */

    public bool TryGetEntry(string key, out RegistryEntry? entry) {
        if (string.IsNullOrWhiteSpace(key)) {
            entry = null;
            return false;
        }

        return _entries.TryGetValue(key.Trim(), out entry);
    }

    public string GetString(string key, string defaultValue = "") {
        if (TryGetEntry(key, out RegistryEntry? entry) && entry is not null) {
            return entry.RawValue;
        }
        return defaultValue;
    }

    public int GetInt(string key, int defaultValue = 0) {
        if (TryGetEntry(key, out RegistryEntry? entry)
            && entry is not null
            && entry.ValueType == RegistryValueType.Int32
            && int.TryParse(entry.RawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)) {
            return value;
        }
        return defaultValue;
    }

    public bool GetBool(string key, bool defaultValue = false) {
        if (TryGetEntry(key, out RegistryEntry? entry)
            && entry is not null
            && entry.ValueType == RegistryValueType.Boolean
            && bool.TryParse(entry.RawValue, out bool value)) {
            return value;
        }
        return defaultValue;
    }

    public void SetString(string key, string value) {
        string normalizedKey = NormalizeKeyOrThrow(key);
        _entries[normalizedKey] = new RegistryEntry(normalizedKey, RegistryValueType.String, value ?? string.Empty);
    }

    public void SetInt(string key, int value) {
        string normalizedKey = NormalizeKeyOrThrow(key);
        _entries[normalizedKey] = new RegistryEntry(
            normalizedKey,
            RegistryValueType.Int32,
            value.ToString(CultureInfo.InvariantCulture)
        );
    }

    public void SetBool(string key, bool value) {
        string normalizedKey = NormalizeKeyOrThrow(key);
        _entries[normalizedKey] = new RegistryEntry(
            normalizedKey,
            RegistryValueType.Boolean,
            value ? "true" : "false"
        );
    }

    public bool DeleteKey(string key) {
        if (string.IsNullOrWhiteSpace(key)) {
            return false;
        }
        return _entries.Remove(key.Trim());
    }

    public IReadOnlyList<RegistryEntry> ListEntries(string? prefix = null) {
        List<RegistryEntry> results = new();
        string? normalizedPrefix = string.IsNullOrWhiteSpace(prefix) ? null : prefix.Trim();

        foreach (RegistryEntry entry in _entries.Values) {
            if (normalizedPrefix is null || entry.Key.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase)) {
                results.Add(entry);
            }
        }

        results.Sort((left, right) => string.Compare(left.Key, right.Key, StringComparison.OrdinalIgnoreCase));
        return results;
    }

    /* :: :: CRUD Operations :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private bool SafeFileExists(string path) {
        try {
            return _fileSystem.FileExists(path);
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"File existence check failed for '{path}': {exception.Message}");
            return false;
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied checking '{path}': {exception.Message}");
            return false;
        }
    }

    private bool TryLoadSlot(
        string path,
        string slotLabel,
        out ulong sequence,
        out List<RegistryEntry> entries
    ) {
        sequence = 0;
        entries = new List<RegistryEntry>();
        try {
            string text = _fileSystem.ReadAllText(path);
            if (!RegistryDocument.TryParse(text, out sequence, out entries, out string parseError)) {
                _log?.Warning(LogSource, $"Slot {slotLabel} ('{path}') invalid: {parseError}");
                return false;
            }
            return true;
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"I/O error reading slot {slotLabel} ('{path}'): {exception.Message}");
            return false;
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied reading slot {slotLabel} ('{path}'): {exception.Message}");
            return false;
        }
    }

    private void ApplyLoadedEntries(List<RegistryEntry> entries, ulong sequence, int activeSlot) {
        _entries.Clear();
        for (int index = 0; index < entries.Count; index++) {
            RegistryEntry entry = entries[index];
            _entries[entry.Key] = entry;
        }
        _sequence = sequence;
        _activeSlot = activeSlot;
    }

    private void SeedPhase1Defaults(bool includeTimeZoneDefault) {
        EnsureDefaultInt(OsRegistryKeys.BootTimeoutSeconds, 10);
        if (includeTimeZoneDefault) {
            EnsureDefaultString(OsRegistryKeys.SystemTimeZone, "UTC");
        }
        EnsureDefaultString(OsRegistryKeys.DesktopBackgroundMode, "Image");
        EnsureDefaultString(OsRegistryKeys.DesktopBackgroundColor, "#005A9E");
        EnsureDefaultString(OsRegistryKeys.DesktopWallpaperPath, OsPaths.DesktopWallpaperPath);
        EnsureDefaultString(OsRegistryKeys.DesktopLivePackId, "procedural.aurora");
        EnsureDefaultString(OsRegistryKeys.LockBackgroundMode, "Image");
        EnsureDefaultString(OsRegistryKeys.LockBackgroundColor, "#004275");
        EnsureDefaultString(OsRegistryKeys.LockWallpaperPath, OsPaths.LockWallpaperPath);
        EnsureDefaultString(OsRegistryKeys.LockLivePackId, "procedural.aurora");
        EnsureDefaultString(OsRegistryKeys.LiveDesktopBehavior, "SettleOnUnlock");
        EnsureDefaultInt(OsRegistryKeys.LiveTargetFps, 15);
    }

    private void EnsureRequiredNonTimeZoneDefaults() {
        SeedPhase1Defaults(includeTimeZoneDefault: false);
    }

    private void EnsureDefaultString(string key, string value) {
        if (!_entries.ContainsKey(key)) {
            SetString(key, value);
        }
    }

    private void EnsureDefaultInt(string key, int value) {
        if (!_entries.ContainsKey(key)) {
            SetInt(key, value);
        }
    }

    private static string NormalizeKeyOrThrow(string key) {
        if (string.IsNullOrWhiteSpace(key)) {
            throw new ArgumentException("Registry key cannot be empty.", nameof(key));
        }
        return key.Trim();
    }

    /* :: :: Helpers :: END :: */
}
