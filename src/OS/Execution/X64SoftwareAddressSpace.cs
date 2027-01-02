#nullable enable
using System;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution;

/// <summary>
/// Adapts X64VirtualMemory to the Layer-0 IAddressSpace contract while enforcing
/// canonical lower-half user-address validation identical to future Ring-3 PML4 checks.
/// </summary>
public sealed class X64SoftwareAddressSpace : IAddressSpace {
    public const ulong UserSpaceLimit = 0x0000_7FFF_FFFF_F000UL;

    private readonly X64VirtualMemory _memory;
    private bool _disposed;

    public X64SoftwareAddressSpace(X64VirtualMemory memory) {
        _memory = memory ?? throw new ArgumentNullException(nameof(memory));
    }

    public int TotalMappedBytes => _disposed ? 0 : _memory.TotalAllocatedBytes;

    public ulong TryMap(ulong preferredVa, int length, MemoryProtection protection, string label) {
        if (_disposed || length <= 0) {
            return 0;
        }
        if (preferredVa != 0 && !IsValidUserRange(preferredVa, length)) {
            return 0;
        }
        bool writable = (protection & MemoryProtection.Write) != 0;
        return _memory.MapRegion(preferredVa, length, label ?? "region", writable);
    }

    public bool TryUnmap(ulong va, int length) {
        if (_disposed || length <= 0 || !IsValidUserRange(va, length)) {
            return false;
        }
        return _memory.UnmapRegion(va, length);
    }

    public bool TryProtect(ulong va, int length, MemoryProtection protection) {
        if (_disposed || length <= 0 || !IsValidUserRange(va, length)) {
            return false;
        }
        bool writable = (protection & MemoryProtection.Write) != 0;
        return _memory.TryProtectRegion(va, length, writable);
    }

    public bool TryCopyFromUser(ulong userVa, Span<byte> destination) {
        if (_disposed) {
            return false;
        }
        if (destination.Length == 0) {
            return userVa != 0 && userVa < UserSpaceLimit;
        }
        if (!IsValidUserRange(userVa, destination.Length) || !_memory.IsMapped(userVa, destination.Length)) {
            return false;
        }

        byte[] data = _memory.ReadBytes(userVa, destination.Length);
        data.AsSpan().CopyTo(destination);
        return true;
    }

    public bool TryCopyToUser(ulong userVa, ReadOnlySpan<byte> source) {
        if (_disposed) {
            return false;
        }
        if (source.Length == 0) {
            return userVa != 0 && userVa < UserSpaceLimit;
        }
        if (!IsValidUserRange(userVa, source.Length) || !_memory.IsMapped(userVa, source.Length)) {
            return false;
        }

        byte[] data = source.ToArray();
        _memory.WriteBytes(userVa, data, 0, data.Length);
        return true;
    }

    internal X64VirtualMemory? BackingMemory => _disposed ? null : _memory;

    public void Dispose() {
        if (_disposed) {
            return;
        }
        _disposed = true;
        _memory.ClearExtraRegions();
    }

    public static bool IsValidUserRange(ulong userVa, int length) {
        if (userVa == 0 || length < 0) {
            return false;
        }
        ulong uLen = (ulong)length;
        if (userVa >= UserSpaceLimit) {
            return false;
        }
        if (uLen > UserSpaceLimit - userVa) {
            return false;
        }
        return true;
    }
}
