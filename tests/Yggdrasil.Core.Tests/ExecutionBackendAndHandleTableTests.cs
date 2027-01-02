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
        ulong codeVa = mem.MapRegion(0x40_0000UL, 4096, "code", true);
        // mov eax, 42; ret
        mem.WriteBytes(codeVa, new byte[] { 0xB8, 0x2A, 0x00, 0x00, 0x00, 0xC3 }, 0, 6);

        StubX64Host host = new();
        X64ExecutionOutcome ok = backend.Execute(mem, new X64ExecutionRequest(codeVa, mem.InitialRsp, true, 1000), host);
        Assert.True(ok.Succeeded);
        Assert.False(ok.Trapped);
        Assert.Equal(42, ok.ExitCode);
        Assert.True(ok.InstructionsExecuted > 0);

        // ud2 triggers a clean trap outcome.
        ulong trapVa = mem.MapRegion(0x50_0000UL, 4096, "trap", true);
        mem.WriteBytes(trapVa, new byte[] { 0x0F, 0x0B }, 0, 2);
        X64ExecutionOutcome trapped = backend.Execute(mem, new X64ExecutionRequest(trapVa, mem.InitialRsp, true, 1000), host);
        Assert.False(trapped.Succeeded);
        Assert.True(trapped.Trapped);
        Assert.Equal(-1, trapped.ExitCode);
        Assert.NotNull(trapped.TrapReason);
    }

    private sealed class StubX64Host : IX64ExecutionHost {
        public ulong HandleThunkCall(ulong thunkVa, ulong[] regs, ulong rsp) => 0;
        public long HandleSyscall(ulong[] regs) => -38;
    }
}
