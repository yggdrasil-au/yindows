#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Timers;
using Cosmos.Kernel.System.FileSystem;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Kernel.Vfs;

namespace yggdrasilKernel.PreOs.Shell;

public static class DiskSpaceQuery {
    private static bool _isRunning;
    private static volatile bool _hasCompleted;
    private static List<string>? _completedLines;
    private static IKernelLog? _log;
    private static bool _isShellActive = true;

    /* :: :: Methods :: START :: */

    public static void ConfigureLog(IKernelLog? log) {
        _log = log;
    }

    public static void SetShellActive(bool active) {
        _isShellActive = active;
    }

    public static bool Start(string? driveArgument = null) {
        if (!_isShellActive) {
            return false;
        }

        if (_isRunning) {
            ShellOutput.WriteLine("A free-space scan is already running.");
            return false;
        }

        List<VolumeRequest> volumes = GetVolumes(driveArgument);
        if (volumes.Count == 0) {
            ShellOutput.WriteLine(string.IsNullOrWhiteSpace(driveArgument)
                ? "No mounted volumes are available."
                : $"Drive '{driveArgument}' is not mounted.");
            return false;
        }

        _isRunning = true;
        _hasCompleted = false;
        _completedLines = null;
        ulong alarmId = AlarmManager.Schedule(() => Scan(volumes), TimeSpan.FromMilliseconds(1));
        if (alarmId == 0) {
            _isRunning = false;
            ShellOutput.WriteLine("Could not schedule a free-space scan; the kernel scheduler is unavailable.");
            return false;
        }

        ShellOutput.WriteLine(volumes.Count == 1
            ? $"Free-space scan started for {volumes[0].Letter}:. The shell remains available while it runs."
            : $"Free-space scan started for {volumes.Count} mounted volumes. The shell remains available while it runs.");
        return true;
    }

    public static void PumpCompleted(string? prompt = null, string? input = null, int cursor = 0) {
        if (!_isShellActive || !_hasCompleted) {
            return;
        }

        List<string>? lines = _completedLines;
        _completedLines = null;
        _hasCompleted = false;
        _isRunning = false;
        if (lines is null) {
            return;
        }
        if (prompt is not null && input is not null) {
            ShellOutput.WriteAbovePrompt(lines, prompt, input, cursor);
            return;
        }
        for (int index = 0; index < lines.Count; index++) {
            ShellOutput.WriteLine(lines[index]);
        }
    }

    private static List<VolumeRequest> GetVolumes(string? driveArgument) {
        List<VolumeRequest> volumes = new();
        IReadOnlyDictionary<string, string> drives = YVolumeManager.GetDrives();
        if (!string.IsNullOrWhiteSpace(driveArgument)) {
            string value = driveArgument.Trim().TrimEnd(':', '\\', '/');
            if (!YVolumeManager.TryNormalizeDriveName(value, out string driveName)) {
                return volumes;
            }
            if (YVolumeManager.TryGetVolumePath(driveName, out string mountPoint)) {
                volumes.Add(new VolumeRequest(driveName, mountPoint));
            }
            return volumes;
        }

        foreach (KeyValuePair<string, string> drive in drives) {
            volumes.Add(new VolumeRequest(drive.Key, drive.Value));
        }
        return volumes;
    }

    private static void Scan(List<VolumeRequest> volumes) {
        List<string> lines = new();
        for (int index = 0; index < volumes.Count; index++) {
            VolumeRequest volume = volumes[index];
            try {
                if (SystemVolumeService.TryReadFastFat32Space(volume.MountPoint, out ulong totalBytes, out ulong freeBytes, out _)) {
                    ulong usedBytes = totalBytes >= freeBytes ? totalBytes - freeBytes : 0;
                    double usedPercent = totalBytes > 0 ? (double)usedBytes * 100.0 / totalBytes : 0;
                    lines.Add($"{volume.Letter}: total {YVolumeManager.FormatSize(totalBytes)}, "
                        + $"used {YVolumeManager.FormatSize(usedBytes)}, free {YVolumeManager.FormatSize(freeBytes)} "
                        + $"({usedPercent:0.0}% used)");
                } else if (VfsManager.TryStatFs(volume.MountPoint, out VfsStatFs stats)) {
                    ulong totalBytesFallback = stats.Blocks * stats.BlockSize;
                    ulong freeBytesFallback = stats.AvailableBlocks * stats.BlockSize;
                    ulong usedBytes = totalBytesFallback >= freeBytesFallback ? totalBytesFallback - freeBytesFallback : 0;
                    double usedPercent = totalBytesFallback > 0 ? (double)usedBytes * 100.0 / totalBytesFallback : 0;
                    lines.Add($"{volume.Letter}: total {YVolumeManager.FormatSize(totalBytesFallback)}, "
                        + $"used {YVolumeManager.FormatSize(usedBytes)}, free {YVolumeManager.FormatSize(freeBytesFallback)} "
                        + $"({usedPercent:0.0}% used)");
                } else {
                    lines.Add($"{volume.Letter}: could not read filesystem statistics at {volume.MountPoint}.");
                }
            } catch (IOException exception) {
                LogScanError(volume, exception.Message, lines);
            } catch (UnauthorizedAccessException exception) {
                LogScanError(volume, exception.Message, lines);
            } catch (InvalidOperationException exception) {
                LogScanError(volume, exception.Message, lines);
            } catch (NotSupportedException exception) {
                LogScanError(volume, exception.Message, lines);
            } catch (ArgumentException exception) {
                LogScanError(volume, exception.Message, lines);
            }
        }

        _completedLines = lines;
        _hasCompleted = true;
    }

    private static void LogScanError(VolumeRequest volume, string message, List<string> lines) {
        if (_log is not null) {
            _log.Error("DiskSpaceQuery", $"StatFs failed for {volume.Letter}: {message}");
        } else {
            Log.WriteString($"[DiskSpaceQuery] StatFs failed for {volume.Letter}: {message}\n");
        }
        lines.Add($"{volume.Letter}: free-space scan failed: {message}");
    }

    /* :: :: Methods :: END :: */

    private readonly struct VolumeRequest {
        public VolumeRequest(string letter, string mountPoint) {
            Letter = letter;
            MountPoint = mountPoint;
        }

        public string Letter { get; }
        public string MountPoint { get; }
    }
}
