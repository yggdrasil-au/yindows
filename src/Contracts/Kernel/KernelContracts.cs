#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.Kernel;

public enum LogLevel {
    Debug,
    Info,
    Warning,
    Error,
}

public sealed record LogEntry(
    DateTime TimestampUtc,
    LogLevel Level,
    string Source,
    string Message
);

public interface IKernelLogSink {
    void Write(LogEntry entry, string formattedLine);
}

public interface IKernelLog {
    void Log(LogLevel level, string source, string message);
    void Debug(string source, string message);
    void Info(string source, string message);
    void Warning(string source, string message);
    void Error(string source, string message);
    IReadOnlyList<LogEntry> GetRecentEntries(int maxCount = 512);
    void AttachSink(IKernelLogSink sink);
    void DetachSink();
}

public interface IClock {
    DateTime GetUtcNow();
    string GetFormattedUtcTime();
}

public interface IPowerService {
    bool IsShutdownSupported { get; }
    void Shutdown();
    void Reboot();
    void Halt();
}

public interface ISystemVolumeService {
    bool HasSystemVolume { get; }
    bool IsSystemVolumeReadOnly { get; }
    string? SystemDriveRoot { get; }
    IReadOnlyList<string> GetMountedDriveRoots();
    bool IsDriveReadOnly(string driveRootOrPath);
    bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes);
    bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning);
    void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false);
    string ResolveToVfsPath(string path);
    string ToDisplayPath(string path);
}

public interface IFileSystemService {
    bool FileExists(string path);
    bool DirectoryExists(string path);
    void EnsureDirectory(string path);
    long GetFileLength(string path);
    string ReadAllText(string path);
    void WriteAllText(string path, string content);
    byte[] ReadAllBytes(string path);
    byte[] ReadHeaderBytes(string path, int maxBytes);
    void WriteAllBytes(string path, byte[] bytes);
    void CopyFile(string sourcePath, string destinationPath, bool overwrite = false);
    void MoveFile(string sourcePath, string destinationPath, bool overwrite = false);
    void DeleteFile(string path);
    void DeleteDirectory(string path, bool recursive = false);
    string[] GetFiles(string path, string searchPattern = "*");
    string[] GetDirectories(string path, string searchPattern = "*");
}

public sealed record PhysicalDiskInfo(
    int DiskIndex,
    string DeviceName,
    ulong BlockCount,
    uint BlockSize,
    ulong TotalBytes,
    int PartitionCount,
    bool IsRemovable,
    string[] MountedDriveLetters,
    bool HasYindowsInstall);

public interface IDiskManagementService {
    PhysicalDiskInfo[] GetPhysicalDisks();
    bool PrepareAndFormatDisk(int diskIndex, out string? assignedDriveLetter, out string message);
}
