#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Storage;
using yggdrasilKernel.Contracts.Kernel;

namespace yggdrasilKernel.Kernel.Storage;

/// <summary>
/// Cooperative, batched FAT32 free-cluster scanner that reads 64 KiB (128-sector)
/// FAT chunks across ticks and self-heals writable FSInfo sectors when finished.
/// </summary>
public sealed class Fat32SpaceScanner {
    private const int SectorSize = 512;
    private const uint SectorsPerChunk = 128;
    private const int EntriesPerSector = SectorSize / 4;

    private sealed class Fat32ScanJob {
        public Fat32ScanJob(
            string driveName,
            string mountPoint,
            Partition partition,
            Fat32BpbInfo bpb,
            bool canWriteFsInfo,
            ulong volumeKey,
            long generation,
            Func<string, ulong, long, bool> isStillValid,
            Action<string, ulong, long, ulong, ulong, bool> onComplete
        ) {
            DriveName = driveName;
            MountPoint = mountPoint;
            Partition = partition;
            Bpb = bpb;
            CanWriteFsInfo = canWriteFsInfo;
            VolumeKey = volumeKey;
            Generation = generation;
            IsStillValid = isStillValid;
            OnComplete = onComplete;
        }

        public string DriveName { get; }
        public string MountPoint { get; }
        public Partition Partition { get; }
        public Fat32BpbInfo Bpb { get; }
        public bool CanWriteFsInfo { get; }
        public ulong VolumeKey { get; }
        public long Generation { get; }
        public Func<string, ulong, long, bool> IsStillValid { get; }
        public Action<string, ulong, long, ulong, ulong, bool> OnComplete { get; }
        public bool Cancelled { get; set; }
        public uint CurrentFatSector { get; set; }
        public ulong FreeClusters { get; set; }
        public uint FirstFreeHint { get; set; }
    }

    private readonly object _sync = new();
    private readonly Queue<Fat32ScanJob> _queue = new();
    private readonly HashSet<string> _queuedDrives = new(StringComparer.OrdinalIgnoreCase);
    private readonly byte[] _chunkBuffer = new byte[SectorsPerChunk * SectorSize];
    private readonly byte[] _sectorBuffer = new byte[SectorSize];
    private Fat32ScanJob? _active;

    public bool HasPending {
        get {
            lock (_sync) {
                return _active is not null || _queue.Count > 0;
            }
        }
    }

    public string? ActiveStatus {
        get {
            lock (_sync) {
                Fat32ScanJob? job = _active ?? (_queue.Count > 0 ? _queue.Peek() : null);
                if (job is null || job.Bpb.FatSizeSectors == 0) {
                    return null;
                }
                int pct = (int)Math.Min(100UL, (ulong)job.CurrentFatSector * 100UL / job.Bpb.FatSizeSectors);
                return $"Scanning {job.DriveName}:\\ ({pct}%)...";
            }
        }
    }

    public bool Enqueue(
        string driveName,
        string mountPoint,
        Partition partition,
        Fat32BpbInfo bpb,
        bool canWriteFsInfo,
        ulong volumeKey,
        long generation,
        Func<string, ulong, long, bool> isStillValid,
        Action<string, ulong, long, ulong, ulong, bool> onComplete
    ) {
        if (string.IsNullOrWhiteSpace(driveName) || bpb.FatSizeSectors == 0 || bpb.TotalClusters == 0) {
            return false;
        }

        lock (_sync) {
            if (_queuedDrives.Contains(driveName)) {
                return false;
            }
            _queuedDrives.Add(driveName);
            _queue.Enqueue(new Fat32ScanJob(
                driveName,
                mountPoint,
                partition,
                bpb,
                canWriteFsInfo,
                volumeKey,
                generation,
                isStillValid,
                onComplete));
            return true;
        }
    }

    public void CancelDrive(string driveName) {
        if (string.IsNullOrWhiteSpace(driveName)) {
            return;
        }

        lock (_sync) {
            if (_active is not null && string.Equals(_active.DriveName, driveName, StringComparison.OrdinalIgnoreCase)) {
                _active.Cancelled = true;
            }

            if (_queue.Count > 0) {
                int count = _queue.Count;
                for (int i = 0; i < count; i++) {
                    Fat32ScanJob job = _queue.Dequeue();
                    if (string.Equals(job.DriveName, driveName, StringComparison.OrdinalIgnoreCase)) {
                        job.Cancelled = true;
                        _queuedDrives.Remove(job.DriveName);
                    } else {
                        _queue.Enqueue(job);
                    }
                }
            }
        }
    }

    public void CancelAll() {
        lock (_sync) {
            if (_active is not null) {
                _active.Cancelled = true;
            }
            while (_queue.Count > 0) {
                Fat32ScanJob job = _queue.Dequeue();
                job.Cancelled = true;
            }
            _queuedDrives.Clear();
        }
    }

    public bool PumpStep(int maxChunks = 2) {
        int chunksBudget = Math.Max(1, maxChunks);
        bool didWork = false;

        for (int i = 0; i < chunksBudget; i++) {
            Fat32ScanJob? job;
            lock (_sync) {
                if (_active is null) {
                    if (_queue.Count == 0) {
                        return didWork;
                    }
                    _active = _queue.Dequeue();
                }
                job = _active;
            }

            if (job.Cancelled || !job.IsStillValid(job.DriveName, job.VolumeKey, job.Generation)) {
                FinishJob(job, succeeded: false, abandoned: true);
                continue;
            }

            didWork = true;
            if (!ProcessOneChunk(job)) {
                FinishJob(job, succeeded: false, abandoned: job.Cancelled);
                continue;
            }

            if (job.CurrentFatSector >= job.Bpb.FatSizeSectors) {
                FinishJob(job, succeeded: true, abandoned: false);
            }
        }

        return HasPending || didWork;
    }

    public static bool TrySeedFreshFat32FsInfo(Partition partition) {
        if (partition.BlockSize != SectorSize || partition.BlockCount < 2) {
            return false;
        }

        try {
            byte[] sector = new byte[SectorSize];
            partition.ReadBlock(0, 1, sector);
            if (!Fat32SpaceParser.TryParseBootSector(sector, out Fat32BpbInfo bpb)) {
                return false;
            }
            if (bpb.FsInfoSector >= partition.BlockCount) {
                return false;
            }

            ulong initialFree = bpb.TotalClusters > 1UL ? bpb.TotalClusters - 1UL : 0UL;
            uint nextHint = bpb.TotalClusters > 1UL ? 3u : 2u;
            return TryWriteFsInfo(partition, bpb, initialFree, nextHint, sector);
        } catch (IOException ex) {
            Log.WriteString($"[Fat32SpaceScanner] Fresh FSInfo seed I/O error: {ex.Message}\n");
            return false;
        } catch (InvalidOperationException ex) {
            Log.WriteString($"[Fat32SpaceScanner] Fresh FSInfo seed error: {ex.Message}\n");
            return false;
        } catch (NotSupportedException ex) {
            Log.WriteString($"[Fat32SpaceScanner] Fresh FSInfo seed unsupported: {ex.Message}\n");
            return false;
        }
    }

    private bool ProcessOneChunk(Fat32ScanJob job) {
        uint remaining = job.Bpb.FatSizeSectors - job.CurrentFatSector;
        uint sectorsToRead = Math.Min(SectorsPerChunk, remaining);
        ulong lba = (ulong)job.Bpb.ReservedSectors + job.CurrentFatSector;
        if (sectorsToRead == 0 || lba + sectorsToRead > job.Partition.BlockCount) {
            return false;
        }

        try {
            job.Partition.ReadBlock(lba, sectorsToRead, _chunkBuffer);
            int bytesToScan = (int)(sectorsToRead * SectorSize);
            ulong firstCluster = (ulong)job.CurrentFatSector * EntriesPerSector;
            uint hint = job.FirstFreeHint;
            ulong chunkFree = Fat32SpaceParser.CountFreeClustersInFatChunk(
                _chunkBuffer.AsSpan(0, bytesToScan),
                firstCluster,
                job.Bpb.TotalClusters,
                ref hint
            );
            job.FreeClusters += chunkFree;
            job.FirstFreeHint = hint;
            job.CurrentFatSector += sectorsToRead;
            return true;
        } catch (IOException ex) {
            Log.WriteString($"[Fat32SpaceScanner] Chunk read I/O error on {job.DriveName}: {ex.Message}\n");
            return false;
        } catch (InvalidOperationException ex) {
            Log.WriteString($"[Fat32SpaceScanner] Chunk read error on {job.DriveName}: {ex.Message}\n");
            return false;
        } catch (NotSupportedException ex) {
            Log.WriteString($"[Fat32SpaceScanner] Chunk read unsupported on {job.DriveName}: {ex.Message}\n");
            return false;
        }
    }

    private void FinishJob(Fat32ScanJob job, bool succeeded, bool abandoned) {
        bool stillValid = !abandoned && !job.Cancelled && job.IsStillValid(job.DriveName, job.VolumeKey, job.Generation);
        ulong totalBytes = job.Bpb.TotalDataBytes;
        ulong freeBytes = succeeded && stillValid ? Math.Min(job.FreeClusters, job.Bpb.TotalClusters) * job.Bpb.ClusterSizeBytes : 0UL;

        if (succeeded && stillValid && job.CanWriteFsInfo) {
            bool updated = TryWriteFsInfo(job.Partition, job.Bpb, Math.Min(job.FreeClusters, job.Bpb.TotalClusters), job.FirstFreeHint, _sectorBuffer);
            if (updated) {
                Log.WriteString($"[Fat32SpaceScanner] Self-healed FSInfo on {job.DriveName}:\\ (free={freeBytes} bytes).\n");
            }
        }

        lock (_sync) {
            if (ReferenceEquals(_active, job)) {
                _active = null;
            }
            _queuedDrives.Remove(job.DriveName);
        }

        if (stillValid) {
            job.OnComplete(job.DriveName, job.VolumeKey, job.Generation, totalBytes, freeBytes, succeeded);
        }
    }

    private static bool TryWriteFsInfo(
        Partition partition,
        Fat32BpbInfo bpb,
        ulong freeClusters,
        uint nextFreeHint,
        byte[] sectorBuffer
    ) {
        if (bpb.FsInfoSector == 0 || bpb.FsInfoSector >= partition.BlockCount) {
            return false;
        }

        try {
            partition.ReadBlock(bpb.FsInfoSector, 1, sectorBuffer);
            if (!Fat32SpaceParser.TryUpdateFsInfoSector(sectorBuffer, bpb, freeClusters, nextFreeHint)) {
                return false;
            }
            partition.WriteBlock(bpb.FsInfoSector, 1, sectorBuffer);
            partition.Flush();
            return true;
        } catch (IOException ex) {
            Log.WriteString($"[Fat32SpaceScanner] FSInfo write I/O error: {ex.Message}\n");
            return false;
        } catch (InvalidOperationException ex) {
            Log.WriteString($"[Fat32SpaceScanner] FSInfo write error: {ex.Message}\n");
            return false;
        } catch (NotSupportedException ex) {
            Log.WriteString($"[Fat32SpaceScanner] FSInfo write unsupported: {ex.Message}\n");
            return false;
        }
    }
}
