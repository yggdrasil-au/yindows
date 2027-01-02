#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;

namespace yggdrasilKernel.Kernel.Storage;

/// <summary>
/// Tracks per-drive space state (Unknown, Scanning, Known, Failed), volume identity keys,
/// and generation counters so failed reads never look like 100% full disks and remounts
/// discard stale background FAT32 scans before write-back or cache publication.
/// Pure managed (zero Cosmos dependencies) for direct host unit testing.
/// </summary>
public sealed class VolumeSpaceCoordinator {
    private sealed record CacheEntry(
        DriveSpaceState State,
        ulong TotalBytes,
        ulong FreeBytes,
        ulong VolumeKey,
        long Generation
    );

    private readonly object _sync = new();
    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string?>? _onInvalidate;
    private long _nextGeneration = 1;

    public VolumeSpaceCoordinator(Action<string?>? onInvalidate = null) {
        _onInvalidate = onInvalidate;
    }

    public DriveSpaceInfo GetInfo(string driveName) {
        if (string.IsNullOrWhiteSpace(driveName)) {
            return new DriveSpaceInfo(DriveSpaceState.Unknown, 0, 0);
        }

        lock (_sync) {
            if (!_cache.TryGetValue(driveName, out CacheEntry? entry) || entry is null) {
                return new DriveSpaceInfo(DriveSpaceState.Unknown, 0, 0);
            }
            return new DriveSpaceInfo(entry.State, entry.TotalBytes, entry.FreeBytes);
        }
    }

    public bool TryGetCachedSpace(string driveName, out ulong totalBytes, out ulong freeBytes, out bool isScanning) {
        DriveSpaceInfo info = GetInfo(driveName);
        if (info.State == DriveSpaceState.Known) {
            totalBytes = info.TotalBytes;
            freeBytes = info.FreeBytes;
            isScanning = false;
            return true;
        }
        if (info.State == DriveSpaceState.Scanning) {
            totalBytes = info.TotalBytes;
            freeBytes = 0;
            isScanning = true;
            return true;
        }

        totalBytes = info.State == DriveSpaceState.Failed ? info.TotalBytes : 0;
        freeBytes = 0;
        isScanning = false;
        return false;
    }

    public bool ShouldSkipScan(string driveName, ulong currentVolumeKey, bool forceRefresh) {
        if (forceRefresh) {
            return false;
        }

        lock (_sync) {
            if (!_cache.TryGetValue(driveName, out CacheEntry? existing) || existing is null) {
                return false;
            }
            if (existing.VolumeKey != currentVolumeKey) {
                return false;
            }
            return existing.State == DriveSpaceState.Known || existing.State == DriveSpaceState.Scanning;
        }
    }

    public void SetKnown(string driveName, ulong volumeKey, ulong totalBytes, ulong freeBytes) {
        lock (_sync) {
            long generation = _nextGeneration++;
            _cache[driveName] = new CacheEntry(DriveSpaceState.Known, totalBytes, freeBytes, volumeKey, generation);
        }
    }

    public void SetFailed(string driveName, ulong volumeKey, ulong totalBytes) {
        lock (_sync) {
            long generation = _nextGeneration++;
            _cache[driveName] = new CacheEntry(DriveSpaceState.Failed, totalBytes, 0, volumeKey, generation);
        }
    }

    public long BeginScan(string driveName, ulong volumeKey, ulong totalBytes) {
        lock (_sync) {
            long generation = _nextGeneration++;
            _cache[driveName] = new CacheEntry(DriveSpaceState.Scanning, totalBytes, 0, volumeKey, generation);
            return generation;
        }
    }

    public bool IsScanCurrent(
        string driveName,
        ulong volumeKey,
        long generation,
        Func<string, ulong?> currentVolumeKeyResolver
    ) {
        ulong? mountedKey = currentVolumeKeyResolver(driveName);
        if (!mountedKey.HasValue || mountedKey.Value != volumeKey) {
            return false;
        }

        lock (_sync) {
            if (!_cache.TryGetValue(driveName, out CacheEntry? entry) || entry is null) {
                return false;
            }
            return entry.State == DriveSpaceState.Scanning
                && entry.VolumeKey == volumeKey
                && entry.Generation == generation;
        }
    }

    public bool CompleteScan(
        string driveName,
        ulong volumeKey,
        long generation,
        ulong totalBytes,
        ulong freeBytes,
        bool succeeded,
        Func<string, ulong?> currentVolumeKeyResolver
    ) {
        ulong? mountedKey = currentVolumeKeyResolver(driveName);
        if (!mountedKey.HasValue || mountedKey.Value != volumeKey) {
            return false;
        }

        lock (_sync) {
            if (!_cache.TryGetValue(driveName, out CacheEntry? entry) || entry is null) {
                return false;
            }
            if (entry.State != DriveSpaceState.Scanning
                || entry.VolumeKey != volumeKey
                || entry.Generation != generation) {
                return false;
            }

            _cache[driveName] = succeeded
                ? new CacheEntry(DriveSpaceState.Known, totalBytes, freeBytes, volumeKey, generation)
                : new CacheEntry(DriveSpaceState.Failed, totalBytes, 0, volumeKey, generation);
            return true;
        }
    }

    public void Invalidate(string? driveName) {
        lock (_sync) {
            if (string.IsNullOrWhiteSpace(driveName)) {
                _cache.Clear();
                _nextGeneration++;
            } else {
                _cache.Remove(driveName);
            }
        }
        _onInvalidate?.Invoke(string.IsNullOrWhiteSpace(driveName) ? null : driveName);
    }
}
