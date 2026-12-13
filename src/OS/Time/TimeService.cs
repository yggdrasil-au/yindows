#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Paths;
using yggdrasilKernel.OS.Registry;

namespace yggdrasilKernel.OS.Time;

public sealed class TimeService : ITimeService {
    private const string LogSource = "TimeService";

    private readonly IClock _clock;
    private readonly IRegistryService _registry;
    private readonly IFileSystemService _fileSystem;
    private readonly ISystemVolumeService _volumeService;
    private readonly IKernelLog? _log;
    private readonly TimeZoneSummary[] _summaries;

    private TimeZoneDefinition _currentZone;

    /* :: :: Constructors :: START :: */

    public TimeService(
        IClock clock,
        IRegistryService registry,
        IFileSystemService fileSystem,
        ISystemVolumeService volumeService,
        IKernelLog? log = null
    ) {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _log = log;

        _summaries = new TimeZoneSummary[TimeZones.Count];
        for (int index = 0; index < TimeZones.Count; index++) {
            TimeZoneDefinition zone = TimeZones.GetAt(index);
            _summaries[index] = new TimeZoneSummary(zone.Id, zone.DisplayName);
        }

        TimeZones.TryFind("UTC", out TimeZoneDefinition? utcZone);
        _currentZone = utcZone ?? TimeZones.GetAt(0);
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public string CurrentTimeZoneId => _currentZone.Id;
    public string CurrentTimeZoneDisplayName => _currentZone.DisplayName;

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Public Methods :: START :: */

    public IReadOnlyList<TimeZoneSummary> GetAvailableTimeZones() {
        return _summaries;
    }

    public DateTime GetUtcNow() {
        return _clock.GetUtcNow();
    }

    public DateTime GetLocalNow() {
        return ConvertUtcToLocal(GetUtcNow());
    }

    public DateTime ConvertUtcToLocal(DateTime utcTime) {
        return TimeZones.ConvertUtcToLocal(utcTime, _currentZone);
    }

    public void InitializeFromRegistry() {
        if (_registry.TryGetEntry(OsRegistryKeys.SystemTimeZone, out RegistryEntry? existing)
            && existing is not null
            && !string.IsNullOrWhiteSpace(existing.RawValue)) {
            string configuredId = existing.RawValue.Trim();
            if (TimeZones.TryFind(configuredId, out TimeZoneDefinition? found) && found is not null) {
                ApplyZone(found);
                _log?.Info(LogSource, $"Initialized timezone '{found.Id}' from OsRegistry.");
                return;
            }

            _log?.Warning(LogSource, $"Registry timezone '{configuredId}' is invalid; falling back to UTC.");
            SetDefaultUtc();
            return;
        }

        if (TryMigrateLegacyTimeZone(out TimeZoneDefinition? migrated) && migrated is not null) {
            ApplyZone(migrated);
            _registry.SetString(OsRegistryKeys.SystemTimeZone, migrated.Id);
            if (!_registry.IsVolatileFallback) {
                _registry.Save();
            }
            _log?.Info(LogSource, $"Migrated legacy timezone '{migrated.Id}' into OsRegistry.");
            return;
        }

        SetDefaultUtc();
        _registry.SetString(OsRegistryKeys.SystemTimeZone, _currentZone.Id);
        if (!_registry.IsVolatileFallback) {
            _registry.Save();
        }
    }

    public bool TrySetTimeZone(string timeZoneId, out string error) {
        if (string.IsNullOrWhiteSpace(timeZoneId)) {
            error = "Timezone ID cannot be empty.";
            return false;
        }

        string trimmed = timeZoneId.Trim();
        if (!TimeZones.TryFind(trimmed, out TimeZoneDefinition? zone) || zone is null) {
            error = $"Unknown timezone '{trimmed}'.";
            return false;
        }

        ApplyZone(zone);
        _registry.SetString(OsRegistryKeys.SystemTimeZone, zone.Id);
        if (!_registry.IsVolatileFallback && !_registry.Save()) {
            _log?.Warning(LogSource, $"Timezone '{zone.Id}' applied in memory, but failed to persist to OsRegistry.");
        } else {
            _log?.Info(LogSource, $"Timezone set to '{zone.Id}'.");
        }

        error = string.Empty;
        return true;
    }

    public bool TrySetTimeZoneByIndex(int oneBasedIndex, out string error) {
        if (oneBasedIndex < 1 || oneBasedIndex > TimeZones.Count) {
            error = $"Timezone index must be between 1 and {TimeZones.Count}.";
            return false;
        }

        TimeZoneDefinition zone = TimeZones.GetAt(oneBasedIndex - 1);
        return TrySetTimeZone(zone.Id, out error);
    }

    /* :: :: Public Methods :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private bool TryMigrateLegacyTimeZone(out TimeZoneDefinition? migrated) {
        migrated = null;
        if (!_volumeService.HasSystemVolume) {
            return false;
        }

        string legacyPath = OsPaths.RebaseToDrive(OsPaths.LegacyTimeZonePath, _volumeService.SystemDriveRoot);
        try {
            if (!_fileSystem.FileExists(legacyPath)) {
                return false;
            }

            string legacyId = _fileSystem.ReadAllText(legacyPath).Trim();
            if (legacyId.Length == 0) {
                _log?.Warning(LogSource, $"Legacy timezone file '{legacyPath}' is empty; ignoring.");
                return false;
            }

            if (!TimeZones.TryFind(legacyId, out migrated) || migrated is null) {
                _log?.Warning(LogSource, $"Legacy timezone '{legacyId}' in '{legacyPath}' is not in catalog; ignoring.");
                return false;
            }

            return true;
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"Failed reading legacy timezone '{legacyPath}': {exception.Message}");
            return false;
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied reading legacy timezone '{legacyPath}': {exception.Message}");
            return false;
        }
    }

    private void ApplyZone(TimeZoneDefinition zone) {
        _currentZone = zone;
        TimeZones.TrySetCurrent(zone.Id);
    }

    private void SetDefaultUtc() {
        TimeZones.TryFind("UTC", out TimeZoneDefinition? utcZone);
        ApplyZone(utcZone ?? TimeZones.GetAt(0));
    }

    /* :: :: Helpers :: END :: */
}
