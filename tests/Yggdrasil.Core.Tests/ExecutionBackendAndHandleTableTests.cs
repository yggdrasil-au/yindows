#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Execution;
using yggdrasilKernel.OS.Execution.X64;

namespace Yggdrasil.Core.Tests;

public sealed class ExecutionBackendAndHandleTableTests {
    private sealed class FixedClock : IClock {
        public DateTime GetUtcNow() => new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        public string GetFormattedUtcTime() => "2027-01-02 12:00:00 UTC";
    }

    private sealed class EmptyFileSystem : IFileSystemService {
        public bool FileExists(string path) => false;
        public bool DirectoryExists(string path) => false;
        public void EnsureDirectory(string path) { }
        public long GetFileLength(string path) => 0;
        public string ReadAllText(string path) => throw new FileNotFoundException(path);
        public void WriteAllText(string path, string content) => throw new IOException("read-only");
        public byte[] ReadAllBytes(string path) => throw new FileNotFoundException(path);
        public byte[] ReadHeaderBytes(string path, int maxBytes) => throw new FileNotFoundException(path);
        public void WriteAllBytes(string path, byte[] bytes) => throw new IOException("read-only");
        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) { }
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) { }
        public void DeleteFile(string path) { }
        public void DeleteDirectory(string path, bool recursive = false) { }
        public string[] GetFiles(string path, string searchPattern = "*") => Array.Empty<string>();
        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    private sealed class EmptyVolumeService : ISystemVolumeService {
        public bool HasSystemVolume => true;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => @"C:\";
        public IReadOnlyList<string> GetMountedDriveRoots() => new[] { @"C:\" };
        public bool IsDriveReadOnly(string driveRootOrPath) => false;
        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) {
            totalBytes = 1024UL * 1024 * 1024;
            freeBytes = 512UL * 1024 * 1024;
            return true;
        }
        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) {
            isScanning = false;
            return TryGetDriveSpace(driveRoot, out totalBytes, out freeBytes);
        }
        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
    }

    [Fact]
    public void HandleTable_EnforcesRights_DuplicateNarrowing_Close_AndCloseAll() {
        ProcessHandleTable table = new();

        int h1 = table.Allocate(HandleKind.File, HandleRights.Read | HandleRights.Duplicate | HandleRights.Close, "test.txt", "payload");
        Assert.True(h1 > 0);
        Assert.Equal(1, table.Count);

        Assert.True(table.TryGet(h1, HandleRights.Read, out ProcessHandleEntry? entry, out object? payload));
        Assert.NotNull(entry);
        Assert.Equal("payload", payload);
        Assert.False(table.TryGet(h1, HandleRights.Write, out _, out _));

        // Duplicate with narrower rights (attempting to widen with Write must NOT grant Write).
        int h2 = table.Duplicate(h1, HandleRights.Read | HandleRights.Write);
        Assert.True(h2 > 0);
        Assert.NotEqual(h1, h2);
        Assert.True(table.TryGet(h2, HandleRights.Read, out _, out _));
        Assert.False(table.TryGet(h2, HandleRights.Write, out _, out _));
        // h2 lacks Duplicate and Close rights.
        Assert.Equal(-1, table.Duplicate(h2));
        Assert.False(table.TryClose(h2));

        // h1 has Close right.
        Assert.True(table.TryClose(h1));
        Assert.Equal(1, table.Count);

        IReadOnlyList<ProcessHandleEntry> list = table.ListHandles();
        Assert.Single(list);
        Assert.Equal(h2, list[0].Handle);

        table.CloseAll();
        Assert.Equal(0, table.Count);
    }

    [Fact]
    public void HandleTable_EnforcesBoundedMaxHandles() {
        ProcessHandleTable table = new();
        for (int i = 0; i < ProcessHandleTable.MaxHandles; i++) {
            int handle = table.Allocate(HandleKind.Pipe, HandleRights.All, $"pipe-{i}");
            Assert.True(handle > 0);
        }

        Assert.Equal(ProcessHandleTable.MaxHandles, table.Count);
        Assert.Equal(-1, table.Allocate(HandleKind.Pipe, HandleRights.All, "overflow"));
    }

    [Fact]
    public void X64SoftwareAddressSpace_ValidatesUserPointersAndRoundTripsBytes() {
        X64VirtualMemory mem = new(0x40_0000UL, Array.Empty<byte>());
        using X64SoftwareAddressSpace space = new(mem);

        ulong va = space.TryMap(0, 4096, MemoryProtection.Read | MemoryProtection.Write | MemoryProtection.User, "test");
        Assert.NotEqual(0UL, va);
        Assert.True(space.TotalMappedBytes >= 4096);

        byte[] written = Encoding.UTF8.GetBytes("Ring3-Ready");
        Assert.True(space.TryCopyToUser(va, written));

        byte[] readBack = new byte[written.Length];
        Assert.True(space.TryCopyFromUser(va, readBack));
        Assert.Equal("Ring3-Ready", Encoding.UTF8.GetString(readBack));

        // Null, unmapped, higher-half kernel, and overflow pointers must be rejected.
        Assert.False(space.TryCopyFromUser(0UL, readBack));
        Assert.False(space.TryCopyToUser(0UL, written));
        Assert.False(space.TryCopyFromUser(0xFFFF_8000_0000_0000UL, readBack));
        Assert.False(space.TryCopyToUser(0xFFFF_8000_0000_0000UL, written));
        Assert.False(space.TryCopyFromUser(X64SoftwareAddressSpace.UserSpaceLimit - 4, readBack));
        Assert.False(space.TryCopyFromUser(0x0000_0000_0001_0000UL, readBack));
        Assert.Equal(0UL, space.TryMap(0xFFFF_8000_0000_0000UL, 4096, MemoryProtection.Read, "bad"));

        Assert.True(space.TryUnmap(va, 4096));
        Assert.False(space.TryCopyFromUser(va, readBack));
    }

    [Fact]
    public void ProcessManager_ExposesDefaultSoftwareX64BackendInfo() {
        EmptyFileSystem fs = new();
        ProcessManager pm = new(fs, new EmptyVolumeService(), new FixedClock(), new BinaryHeaderDetector(fs));

        ExecutionBackendInfo info = pm.ActiveX64BackendInfo;
        Assert.Equal(ExecutionBackendKind.SoftwareX64, info.Kind);
        Assert.Equal("SoftwareX64", info.Name);
        Assert.False(info.IsHardwareIsolated);
        Assert.True(info.IsAvailable);
    }

    [Fact]
    public void SoftwareX64ExecutionBackend_RunsAndReportsTrapCleanly() {
        SoftwareX64ExecutionBackend backend = new();
        X64VirtualMemory mem = new(0x40_0000UL, Array.Empty<byte>());
        using X64SoftwareAddressSpace space = new(mem);
        ulong codeVa = space.TryMap(0x40_0000UL, 4096, MemoryProtection.Read | MemoryProtection.Write | MemoryProtection.Execute, "code");
        // mov eax, 42; ret
        Assert.True(space.TryCopyToUser(codeVa, new byte[] { 0xB8, 0x2A, 0x00, 0x00, 0x00, 0xC3 }));

        StubX64Host host = new();
        X64ExecutionOutcome ok = backend.Execute(space, new ExecutionSessionRequest(codeVa, mem.InitialRsp, true, 1000), host);
        Assert.True(ok.Succeeded);
        Assert.False(ok.Trapped);
        Assert.Equal(42, ok.ExitCode);
        Assert.True(ok.InstructionsExecuted > 0);

        // ud2 triggers a clean trap outcome.
        ulong trapVa = space.TryMap(0x50_0000UL, 4096, MemoryProtection.Read | MemoryProtection.Write | MemoryProtection.Execute, "trap");
        Assert.True(space.TryCopyToUser(trapVa, new byte[] { 0x0F, 0x0B }));
        X64ExecutionOutcome trapped = backend.Execute(space, new ExecutionSessionRequest(trapVa, mem.InitialRsp, true, 1000), host);
        Assert.False(trapped.Succeeded);
        Assert.True(trapped.Trapped);
        Assert.Equal(-1, trapped.ExitCode);
        Assert.NotNull(trapped.TrapReason);
    }

    [Fact]
    public void X64SoftwareAddressSpace_UnmapsSinglePage_AndEnforcesProtection() {
        X64VirtualMemory mem = new(0x40_0000UL, Array.Empty<byte>());
        using X64SoftwareAddressSpace space = new(mem);

        // Map 3 contiguous pages and unmap the middle page.
        ulong baseVa = space.TryMap(0, 4096 * 3, MemoryProtection.Read | MemoryProtection.Write, "three-pages");
        Assert.NotEqual(0UL, baseVa);
        Assert.True(space.TryCopyToUser(baseVa, Encoding.ASCII.GetBytes("PG0")));
        Assert.True(space.TryCopyToUser(baseVa + 4096, Encoding.ASCII.GetBytes("PG1")));
        Assert.True(space.TryCopyToUser(baseVa + 8192, Encoding.ASCII.GetBytes("PG2")));

        Assert.True(space.TryUnmap(baseVa + 4096, 4096));
        byte[] buf = new byte[3];
        Assert.True(space.TryCopyFromUser(baseVa, buf));
        Assert.Equal("PG0", Encoding.ASCII.GetString(buf));
        Assert.False(space.TryCopyFromUser(baseVa + 4096, buf));
        Assert.True(space.TryCopyFromUser(baseVa + 8192, buf));
        Assert.Equal("PG2", Encoding.ASCII.GetString(buf));

        // Unmapping an unmapped or fixed buffer must return false (never silently succeed).
        Assert.False(space.TryUnmap(baseVa + 4096, 4096));
        Assert.False(space.TryUnmap(X64VirtualMemory.DefaultStackBase, 4096));

        // Protect page 0 read-only -> write traps; restore R/W -> write succeeds.
        Assert.True(space.TryProtect(baseVa, 4096, MemoryProtection.Read));
        Assert.Throws<X64TrapException>(() => mem.WriteU8(baseVa, 0x99));
        Assert.True(space.TryProtect(baseVa, 4096, MemoryProtection.Read | MemoryProtection.Write));
        mem.WriteU8(baseVa, 0x55);
        Assert.Equal((byte)0x55, mem.ReadU8(baseVa));
    }

    [Fact]
    public void ProcessManager_Enforces64Limit_AndReservesPidForDelegatedConsoleLaunch() {
        EmptyFileSystem fs = new();
        ProcessManager pm = new(fs, new EmptyVolumeService(), new FixedClock(), new BinaryHeaderDetector(fs));

        DateTime now = new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 64; i++) {
            Assert.True(pm.TryRegisterProcessForTest(
                new ProcessInfo(200 + i, $"p{i}", $@"C:\p{i}.elf", "Linux ELF64", ProcessKind.Console, ProcessState.Running, 0, now, null, null, 0, 0, "run"),
                out _));
        }

        // With all 64 slots running, a 65th must fail and count stays 64.
        Assert.False(pm.TryRegisterProcessForTest(
            new ProcessInfo(999, "overflow", @"C:\overflow.elf", "Linux ELF64", ProcessKind.Console, ProcessState.Running, 0, now, null, null, 0, 0, "run"),
            out _));
        Assert.Equal(64, pm.GetProcesses().Count);

        // Terminate one slot so table has 63 running + 1 exited; delegated launch must evict & return real reserved PID.
        Assert.True(pm.KillProcess(200, out _));
        Assert.Equal(1, pm.GetProcessReclaimCount(200));
        // Calling KillProcess twice does not fail loudly or double-reclaim.
        Assert.False(pm.KillProcess(200, out _));
        Assert.Equal(1, pm.GetProcessReclaimCount(200));

        const string samplePath = @"C:\Samples\hello_linux.elf";
        byte[] elf = File.ReadAllBytes(FindSamplePath("linux", "hello_linux.elf"));
        DictionaryFileSystem memFs = new(new Dictionary<string, byte[]> { [samplePath] = elf });
        ProcessManager pm2 = new(memFs, new EmptyVolumeService(), new FixedClock(), new BinaryHeaderDetector(memFs));
        for (int i = 0; i < 63; i++) {
            Assert.True(pm2.TryRegisterProcessForTest(
                new ProcessInfo(300 + i, $"r{i}", $@"C:\r{i}.elf", "Linux ELF64", ProcessKind.Console, ProcessState.Running, 0, now, null, null, 0, 0, "run"),
                out _));
        }
        Assert.True(pm2.TryRegisterProcessForTest(
            new ProcessInfo(399, "done", @"C:\done.elf", "Linux ELF64", ProcessKind.Console, ProcessState.Exited, 0, now, now, null, 0, 0, "done"),
            out _));

        pm2.SetConsoleHostLauncher(new ImmediateLaunchStub(pm2, samplePath));
        ProcessExecutionResult delegated = pm2.Launch(new ProcessStartRequest(samplePath, Array.Empty<string>(), @"C:\", SpawnConsoleHost: true));
        Assert.True(delegated.Succeeded, delegated.DiagnosticMessage);
        Assert.Equal(64, pm2.GetProcesses().Count);
        Assert.True(delegated.Process.Pid > 0, $"Expected real reserved PID, got {delegated.Process.Pid}");
        Assert.Equal(77, delegated.Process.WindowId);
    }

    [Fact]
    public void ProcessManager_RunsTwoCooperativeGuests_AndReclaimsOnCancelAndExit() {
        byte[] elf = File.ReadAllBytes(FindSamplePath("linux", "hello_linux.elf"));
        const string pathA = @"C:\a.elf";
        const string pathB = @"C:\b.elf";
        DictionaryFileSystem fs = new(new Dictionary<string, byte[]> {
            [pathA] = elf,
            [pathB] = elf,
        });
        ProcessManager pm = new(fs, new EmptyVolumeService(), new FixedClock(), new BinaryHeaderDetector(fs));

        ProcessExecutionResult launchA = pm.Launch(new ProcessStartRequest(pathA, Array.Empty<string>(), @"C:\", RunCooperatively: true));
        ProcessExecutionResult launchB = pm.Launch(new ProcessStartRequest(pathB, Array.Empty<string>(), @"C:\", RunCooperatively: true));
        Assert.True(launchA.Succeeded);
        Assert.True(launchB.Succeeded);
        Assert.Equal(ProcessState.Running, launchA.Process.State);
        Assert.Equal(ProcessState.Running, launchB.Process.State);
        Assert.True(pm.HasRunningCooperativeProcesses);
        Assert.True(pm.GetProcessHandleCount(launchA.Process.Pid) >= 3);

        // One small slice advances both without freezing the caller.
        Assert.Equal(2, pm.PumpRunningProcesses(instructionsPerSlice: 250));
        Assert.True(pm.GetProcess(launchA.Process.Pid)!.InstructionsExecuted > 0);
        Assert.True(pm.GetProcess(launchB.Process.Pid)!.InstructionsExecuted > 0);

        // Cancel A -> resources reclaimed exactly once, handles closed.
        Assert.True(pm.KillProcess(launchA.Process.Pid, out _));
        Assert.Equal(ProcessState.Terminated, pm.GetProcess(launchA.Process.Pid)!.State);
        Assert.Equal(0, pm.GetProcessHandleCount(launchA.Process.Pid));
        Assert.Equal(1, pm.GetProcessReclaimCount(launchA.Process.Pid));

        // Pump B to completion -> exits cleanly and reclaims once.
        for (int tick = 0; tick < 200 && pm.HasRunningCooperativeProcesses; tick++) {
            pm.PumpRunningProcesses(instructionsPerSlice: 25_000);
        }
        ProcessInfo? doneB = pm.GetProcess(launchB.Process.Pid);
        Assert.NotNull(doneB);
        Assert.Equal(ProcessState.Exited, doneB!.State);
        Assert.Equal(0, doneB.ExitCode);
        Assert.Equal(0, pm.GetProcessHandleCount(launchB.Process.Pid));
        Assert.Equal(1, pm.GetProcessReclaimCount(launchB.Process.Pid));
    }

    private static string FindSamplePath(string folder, string fileName) {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null) {
            if (File.Exists(Path.Combine(dir.FullName, "yggdrasilKernel.csproj"))) {
                return Path.Combine(dir.FullName, "Samples", folder, "bin", fileName);
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root.");
    }

    private sealed class ImmediateLaunchStub : IConsoleHostLauncher {
        private readonly ProcessManager _pm;
        private readonly string _path;
        public ImmediateLaunchStub(ProcessManager pm, string path) {
            _pm = pm;
            _path = path;
        }
        public int? LaunchCommandInTerminal(string commandLine, string? workingDirectory = null, string? title = null) {
            ProcessExecutionResult res = _pm.Launch(new ProcessStartRequest(_path, Array.Empty<string>(), workingDirectory ?? @"C:\"));
            return res.Succeeded ? 77 : null;
        }
    }

    private sealed class DictionaryFileSystem : IFileSystemService {
        private readonly Dictionary<string, byte[]> _files;
        public DictionaryFileSystem(Dictionary<string, byte[]> files) {
            _files = new Dictionary<string, byte[]>(files, StringComparer.OrdinalIgnoreCase);
        }
        public bool FileExists(string path) => _files.ContainsKey(path);
        public bool DirectoryExists(string path) => true;
        public void EnsureDirectory(string path) { }
        public long GetFileLength(string path) => _files.TryGetValue(path, out byte[]? b) ? b.Length : 0;
        public string ReadAllText(string path) => Encoding.UTF8.GetString(_files[path]);
        public void WriteAllText(string path, string content) => _files[path] = Encoding.UTF8.GetBytes(content);
        public byte[] ReadAllBytes(string path) => _files[path];
        public byte[] ReadHeaderBytes(string path, int maxBytes) {
            byte[] all = _files[path];
            int take = Math.Min(all.Length, maxBytes);
            byte[] slice = new byte[take];
            Array.Copy(all, slice, take);
            return slice;
        }
        public void WriteAllBytes(string path, byte[] bytes) => _files[path] = bytes;
        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) => _files[destinationPath] = _files[sourcePath];
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) { _files[destinationPath] = _files[sourcePath]; _files.Remove(sourcePath); }
        public void DeleteFile(string path) => _files.Remove(path);
        public void DeleteDirectory(string path, bool recursive = false) { }
        public string[] GetFiles(string path, string searchPattern = "*") => Array.Empty<string>();
        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    private sealed class StubX64Host : IX64ExecutionHost {
        public ulong HandleThunkCall(ulong thunkVa, ulong[] regs, ulong rsp) => 0;
        public long HandleSyscall(ulong[] regs) => -38;
    }
}
