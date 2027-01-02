#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Kernel.Vfs;

namespace yggdrasilKernel.PreOs.Shell;

public static class DiskSpaceQuery {
    private static readonly SystemVolumeService _volumes = new();
    private static bool _isRunning;
    private static List<VolumeRequest>? _activeVolumes;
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

        _activeVolumes = volumes;
        _isRunning = true;

        for (int index = 0; index < volumes.Count; index++) {
            _volumes.RequestDriveSpaceScan(volumes[index].Letter + ":\\", forceRefresh: true);
        }

        if (!_volumes.HasPendingDriveSpaceScans) {
            EmitCompletedResults(prompt: null, input: null, cursor: 0);
            return true;
        }

        ShellOutput.WriteLine(volumes.Count == 1
            ? $"Free-space scan started for {volumes[0].Letter}:. The shell remains available while it runs."
            : $"Free-space scan started for {volumes.Count} mounted volumes. The shell remains available while it runs.");
        return true;
    }

    public static void PumpCompleted(string? prompt = null, string? input = null, int cursor = 0) {
        if (!_isShellActive || !_isRunning) {
            return;
        }

        if (_volumes.HasPendingDriveSpaceScans) {
            _volumes.PumpDriveSpaceScanStep(maxChunks: 4);
            if (_volumes.HasPendingDriveSpaceScans) {
                return;
            }
        }

        EmitCompletedResults(prompt, input, cursor);
    }

    private static void EmitCompletedResults(string? prompt, string? input, int cursor) {
        List<VolumeRequest>? volumes = _activeVolumes;
        _activeVolumes = null;
        _isRunning = false;
        if (volumes is null) {
            return;
        }

        List<string> lines = new();
        for (int index = 0; index < volumes.Count; index++) {
            VolumeRequest volume = volumes[index];
            string driveRoot = volume.Letter + ":\\";
            if (_volumes.TryGetCachedDriveSpace(driveRoot, out ulong totalBytes, out ulong freeBytes, out _)) {
                ulong usedBytes = totalBytes >= freeBytes ? totalBytes - freeBytes : 0;
                double usedPercent = totalBytes > 0 ? (double)usedBytes * 100.0 / totalBytes : 0;
                lines.Add($"{volume.Letter}: total {YVolumeManager.FormatSize(totalBytes)}, "
                    + $"used {YVolumeManager.FormatSize(usedBytes)}, free {YVolumeManager.FormatSize(freeBytes)} "
                    + $"({usedPercent:0.0}% used)");
            } else {
                lines.Add($"{volume.Letter}: could not read filesystem statistics at {volume.MountPoint}.");
                _log?.Warning("DiskSpaceQuery", $"Space cache unavailable for {volume.Letter}: ({volume.MountPoint}).");
            }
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
