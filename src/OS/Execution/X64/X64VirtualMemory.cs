#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace yggdrasilKernel.OS.Execution.X64;

public class X64TrapException : Exception {
    public X64TrapException(string message) : base(message) { }
}

public class X64ExitException : Exception {
    public X64ExitException(int exitCode) : base($"Process exited with code {exitCode}.") {
        ExitCode = exitCode;
    }

    public int ExitCode { get; }
}

public sealed class X64MappedRegion {
    public X64MappedRegion(ulong baseVa, byte[] bytes, string name, bool writable = true) {
        BaseVa = baseVa;
        Bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
        Name = name;
        Writable = writable;
    }

    public ulong BaseVa { get; }
    public byte[] Bytes { get; }
    public string Name { get; }
    public bool Writable { get; set; }
    public ulong EndVa => unchecked(BaseVa + (ulong)Bytes.Length);
}

/// <summary>
/// Isolated, bounds-checked virtual address space shared by sandboxed PE32+ (Win32)
/// and ELF64 (Linux) x86-64 processes. Zero raw pointers into kernel memory.
/// </summary>
public sealed class X64VirtualMemory {
    public const ulong DefaultStackBase = 0x0000_0000_7FF0_0000UL;
    public const int StackSize = 256 * 1024;
    public const ulong DefaultHeapBase = 0x0000_0000_2000_0000UL;
    public const int HeapSize = 2 * 1024 * 1024;
    public const ulong DefaultMmapBase = 0x0000_0000_3000_0000UL;
    public const ulong TebBase = 0x0000_0000_7FFE_0000UL;
    public const int TebSize = 4096;
    public const ulong ThunkBase = 0x0000_7FFF_0000_0000UL;
    public const ulong ThunkEnd = 0x0000_7FFF_0010_0000UL;
    public const ulong EntryReturnSentinel = 0x0000_7FFF_FFFF_FFF0UL;
    public const int MaxTotalMappedBytes = 8 * 1024 * 1024;

    private readonly List<X64MappedRegion> _extraRegions = new();
    private int _heapCursor;
    private ulong _currentBrk;
    private ulong _nextMmapVa = DefaultMmapBase;

    public X64VirtualMemory(ulong imageBase, byte[] imageBytes) {
        ImageBase = imageBase;
        ImageBytes = imageBytes ?? throw new ArgumentNullException(nameof(imageBytes));
        StackBytes = new byte[StackSize];
        HeapBytes = new byte[HeapSize];
        TebBytes = new byte[TebSize];
        _currentBrk = DefaultHeapBase;
        GsBase = TebBase;
        FsBase = TebBase;

        // Populate minimal TEB self-pointer and stack limits for GS-relative reads (Windows).
        WriteU64Direct(TebBytes, 0x08, DefaultStackBase + (ulong)StackSize); // StackBase (top)
        WriteU64Direct(TebBytes, 0x10, DefaultStackBase); // StackLimit (bottom)
        WriteU64Direct(TebBytes, 0x30, TebBase); // NtTib.Self
        WriteU64Direct(TebBytes, 0x60, TebBase + 0x200UL); // PEB pointer
        WriteU64Direct(TebBytes, 0x200 + 0x10, imageBase); // PEB.ImageBaseAddress
    }

    public ulong ImageBase { get; }
    public byte[] ImageBytes { get; }
    public byte[] StackBytes { get; }
    public byte[] HeapBytes { get; }
    public byte[] TebBytes { get; }
    public ulong GsBase { get; set; }
    public ulong FsBase { get; set; }
    public ulong CurrentBrk => _currentBrk;

    public int TotalAllocatedBytes {
        get {
            int total = ImageBytes.Length + StackBytes.Length + HeapBytes.Length + TebBytes.Length;
            for (int i = 0; i < _extraRegions.Count; i++) {
                total += _extraRegions[i].Bytes.Length;
            }
            return total;
        }
    }

    public ulong InitialRsp => DefaultStackBase + (ulong)StackSize - 0x80UL;

    public IReadOnlyList<X64MappedRegion> ExtraRegions => _extraRegions;

    public ulong AllocateHeap(int size, bool zeroInit) {
        if (size <= 0) {
            size = 16;
        }
        int aligned = (size + 15) & ~15;
        if (_heapCursor + aligned > HeapBytes.Length) {
            return 0;
        }
        int offset = _heapCursor;
        _heapCursor += aligned;
        ulong nextBrk = DefaultHeapBase + (ulong)_heapCursor;
        if (nextBrk > _currentBrk) {
            _currentBrk = nextBrk;
        }
        if (zeroInit) {
            Array.Clear(HeapBytes, offset, aligned);
        }
        return DefaultHeapBase + (ulong)offset;
    }

    public ulong SetBrk(ulong newBrk) {
        if (newBrk == 0) {
            return _currentBrk;
        }
        ulong heapEnd = DefaultHeapBase + (ulong)HeapBytes.Length;
        if (newBrk < DefaultHeapBase || newBrk > heapEnd) {
            return _currentBrk;
        }
        if (newBrk > _currentBrk) {
            int start = (int)(_currentBrk - DefaultHeapBase);
            int len = (int)(newBrk - _currentBrk);
            Array.Clear(HeapBytes, start, len);
        }
        _currentBrk = newBrk;
        int cursor = (int)(newBrk - DefaultHeapBase);
        if (cursor > _heapCursor) {
            _heapCursor = cursor;
        }
        return _currentBrk;
    }

    public ulong MapRegion(ulong preferredVa, int size, string name, bool writable = true) {
        if (size <= 0) {
            return 0;
        }
        int aligned = (size + 4095) & ~4095;
        if (TotalAllocatedBytes + aligned > MaxTotalMappedBytes) {
            return 0;
        }

        ulong baseVa = preferredVa != 0 && (preferredVa & 0xFFFUL) == 0 && !OverlapsAny(preferredVa, (ulong)aligned)
            ? preferredVa
            : AllocateMmapAddress((ulong)aligned);
        if (baseVa == 0) {
            return 0;
        }

        _extraRegions.Add(new X64MappedRegion(baseVa, new byte[aligned], name, writable));
        return baseVa;
    }

    public bool UnmapRegion(ulong va, int size) {
        if (size <= 0 || (va & 0xFFFUL) != 0) {
            return false;
        }
        ulong alignedLen = ((ulong)size + 4095UL) & ~4095UL;
        ulong end = unchecked(va + alignedLen);
        if (end <= va) {
            return false;
        }

        bool removed = false;
        for (int i = _extraRegions.Count - 1; i >= 0; i--) {
            X64MappedRegion reg = _extraRegions[i];
            if (!RangesOverlap(va, end, reg.BaseVa, reg.EndVa)) {
                continue;
            }

            removed = true;
            _extraRegions.RemoveAt(i);
            AddSplitRemainder(reg, va, end);
        }
        return removed;
    }

    public bool TryProtectRegion(ulong va, int size, bool writable) {
        if (size <= 0 || (va & 0xFFFUL) != 0) {
            return false;
        }
        ulong alignedLen = ((ulong)size + 4095UL) & ~4095UL;
        ulong end = unchecked(va + alignedLen);
        if (end <= va || !IsRangeFullyMapped(va, end)) {
            return false;
        }

        for (int i = _extraRegions.Count - 1; i >= 0; i--) {
            X64MappedRegion reg = _extraRegions[i];
            if (!RangesOverlap(va, end, reg.BaseVa, reg.EndVa)) {
                continue;
            }

            _extraRegions.RemoveAt(i);
            ulong overlapStart = Math.Max(reg.BaseVa, va);
            ulong overlapEnd = Math.Min(reg.EndVa, end);
            AddSplitRemainder(reg, overlapStart, overlapEnd);

            int midOff = (int)(overlapStart - reg.BaseVa);
            int midLen = (int)(overlapEnd - overlapStart);
            byte[] midBytes = new byte[midLen];
            Array.Copy(reg.Bytes, midOff, midBytes, 0, midLen);
            _extraRegions.Add(new X64MappedRegion(overlapStart, midBytes, reg.Name, writable));
        }

        return true;
    }

    public void ClearExtraRegions() {
        _extraRegions.Clear();
    }

    private void AddSplitRemainder(X64MappedRegion reg, ulong cutStart, ulong cutEnd) {
        if (reg.BaseVa < cutStart) {
            int prefixLen = (int)(cutStart - reg.BaseVa);
            byte[] prefix = new byte[prefixLen];
            Array.Copy(reg.Bytes, 0, prefix, 0, prefixLen);
            _extraRegions.Add(new X64MappedRegion(reg.BaseVa, prefix, reg.Name, reg.Writable));
        }
        if (reg.EndVa > cutEnd) {
            int suffixOff = (int)(cutEnd - reg.BaseVa);
            int suffixLen = (int)(reg.EndVa - cutEnd);
            byte[] suffix = new byte[suffixLen];
            Array.Copy(reg.Bytes, suffixOff, suffix, 0, suffixLen);
            _extraRegions.Add(new X64MappedRegion(cutEnd, suffix, reg.Name, reg.Writable));
        }
    }

    private bool IsRangeFullyMapped(ulong start, ulong end) {
        ulong cursor = start;
        while (cursor < end) {
            if (!TryGetRegionInfo(cursor, out ulong regBase, out int regSize, out _)) {
                return false;
            }
            ulong regEnd = unchecked(regBase + (ulong)regSize);
            if (regEnd <= cursor) {
                return false;
            }
            cursor = regEnd;
        }
        return true;
    }

    public bool TryGetRegionInfo(ulong va, out ulong regionBase, out int regionSize, out bool writable) {
        if (ImageBytes.Length > 0 && va >= ImageBase && va - ImageBase < (ulong)ImageBytes.Length) {
            regionBase = ImageBase;
            regionSize = ImageBytes.Length;
            writable = true;
            return true;
        }
        if (va >= DefaultStackBase && va - DefaultStackBase < (ulong)StackBytes.Length) {
            regionBase = DefaultStackBase;
            regionSize = StackBytes.Length;
            writable = true;
            return true;
        }
        if (va >= DefaultHeapBase && va - DefaultHeapBase < (ulong)HeapBytes.Length) {
            regionBase = DefaultHeapBase;
            regionSize = HeapBytes.Length;
            writable = true;
            return true;
        }
        if (va >= TebBase && va - TebBase < (ulong)TebBytes.Length) {
            regionBase = TebBase;
            regionSize = TebBytes.Length;
            writable = true;
            return true;
        }
        for (int i = 0; i < _extraRegions.Count; i++) {
            X64MappedRegion reg = _extraRegions[i];
            if (va >= reg.BaseVa && va - reg.BaseVa < (ulong)reg.Bytes.Length) {
                regionBase = reg.BaseVa;
                regionSize = reg.Bytes.Length;
                writable = reg.Writable;
                return true;
            }
        }
        regionBase = 0;
        regionSize = 0;
        writable = false;
        return false;
    }

    private ulong AllocateMmapAddress(ulong alignedSize) {
        ulong candidate = (_nextMmapVa + 4095UL) & ~4095UL;
        for (int attempt = 0; attempt < 256; attempt++) {
            if (candidate + alignedSize >= DefaultStackBase) {
                return 0;
            }
            if (!OverlapsAny(candidate, alignedSize)) {
                _nextMmapVa = candidate + alignedSize + 4096UL;
                return candidate;
            }
            candidate += Math.Max(4096UL, alignedSize);
        }
        return 0;
    }

    private bool OverlapsAny(ulong start, ulong len) {
        ulong end = unchecked(start + len);
        if (end < start) {
            return true;
        }
        if (ImageBytes.Length > 0 && RangesOverlap(start, end, ImageBase, unchecked(ImageBase + (ulong)ImageBytes.Length))) {
            return true;
        }
        if (RangesOverlap(start, end, DefaultStackBase, DefaultStackBase + (ulong)StackBytes.Length)) {
            return true;
        }
        if (RangesOverlap(start, end, DefaultHeapBase, DefaultHeapBase + (ulong)HeapBytes.Length)) {
            return true;
        }
        if (RangesOverlap(start, end, TebBase, TebBase + (ulong)TebBytes.Length)) {
            return true;
        }
        for (int i = 0; i < _extraRegions.Count; i++) {
            X64MappedRegion reg = _extraRegions[i];
            if (RangesOverlap(start, end, reg.BaseVa, reg.EndVa)) {
                return true;
            }
        }
        return false;
    }

    private static bool RangesOverlap(ulong aStart, ulong aEnd, ulong bStart, ulong bEnd) {
        return aStart < bEnd && bStart < aEnd;
    }

    private bool TryResolve(ulong addr, int len, out byte[]? buffer, out int offset) {
        return TryResolveCore(addr, len, forWrite: false, out buffer, out offset, out _);
    }

    private bool TryResolveForWrite(ulong addr, int len, out byte[]? buffer, out int offset, out bool readOnlyFault) {
        return TryResolveCore(addr, len, forWrite: true, out buffer, out offset, out readOnlyFault);
    }

    private bool TryResolveCore(ulong addr, int len, bool forWrite, out byte[]? buffer, out int offset, out bool readOnlyFault) {
        buffer = null;
        offset = 0;
        readOnlyFault = false;
        if (len < 0) {
            return false;
        }

        if (ImageBytes.Length > 0 && addr >= ImageBase && addr - ImageBase <= (ulong)ImageBytes.Length) {
            ulong rel = addr - ImageBase;
            if (rel + (ulong)len <= (ulong)ImageBytes.Length) {
                buffer = ImageBytes;
                offset = (int)rel;
                return true;
            }
            return false;
        }

        if (addr >= DefaultStackBase && addr - DefaultStackBase <= (ulong)StackBytes.Length) {
            ulong rel = addr - DefaultStackBase;
            if (rel + (ulong)len <= (ulong)StackBytes.Length) {
                buffer = StackBytes;
                offset = (int)rel;
                return true;
            }
            return false;
        }

        if (addr >= DefaultHeapBase && addr - DefaultHeapBase <= (ulong)HeapBytes.Length) {
            ulong rel = addr - DefaultHeapBase;
            if (rel + (ulong)len <= (ulong)HeapBytes.Length) {
                buffer = HeapBytes;
                offset = (int)rel;
                return true;
            }
            return false;
        }

        if (addr >= TebBase && addr - TebBase <= (ulong)TebBytes.Length) {
            ulong rel = addr - TebBase;
            if (rel + (ulong)len <= (ulong)TebBytes.Length) {
                buffer = TebBytes;
                offset = (int)rel;
                return true;
            }
            return false;
        }

        for (int i = 0; i < _extraRegions.Count; i++) {
            X64MappedRegion reg = _extraRegions[i];
            if (addr >= reg.BaseVa && addr - reg.BaseVa <= (ulong)reg.Bytes.Length) {
                ulong rel = addr - reg.BaseVa;
                if (rel + (ulong)len <= (ulong)reg.Bytes.Length) {
                    if (forWrite && !reg.Writable) {
                        readOnlyFault = true;
                        return false;
                    }
                    buffer = reg.Bytes;
                    offset = (int)rel;
                    return true;
                }
                return false;
            }
        }

        return false;
    }

    public bool IsMapped(ulong addr, int len = 1) {
        return TryResolve(addr, len, out _, out _);
    }

    public byte ReadU8(ulong addr) {
        if (!TryResolve(addr, 1, out byte[]? buf, out int off) || buf is null) {
            throw new X64TrapException($"Access violation reading 1 byte at 0x{addr:X16}.");
        }
        return buf[off];
    }

    public ushort ReadU16(ulong addr) {
        if (!TryResolve(addr, 2, out byte[]? buf, out int off) || buf is null) {
            throw new X64TrapException($"Access violation reading 2 bytes at 0x{addr:X16}.");
        }
        return (ushort)(buf[off] | (buf[off + 1] << 8));
    }

    public uint ReadU32(ulong addr) {
        if (!TryResolve(addr, 4, out byte[]? buf, out int off) || buf is null) {
            throw new X64TrapException($"Access violation reading 4 bytes at 0x{addr:X16}.");
        }
        return (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));
    }

    public ulong ReadU64(ulong addr) {
        if (!TryResolve(addr, 8, out byte[]? buf, out int off) || buf is null) {
            throw new X64TrapException($"Access violation reading 8 bytes at 0x{addr:X16}.");
        }
        uint lo = (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));
        uint hi = (uint)(buf[off + 4] | (buf[off + 5] << 8) | (buf[off + 6] << 16) | (buf[off + 7] << 24));
        return ((ulong)hi << 32) | lo;
    }

    public void WriteU8(ulong addr, byte val) {
        if (!TryResolveForWrite(addr, 1, out byte[]? buf, out int off, out bool ro) || buf is null) {
            throw new X64TrapException(ro ? $"Write protection fault at 0x{addr:X16}." : $"Access violation writing 1 byte at 0x{addr:X16}.");
        }
        buf[off] = val;
    }

    public void WriteU16(ulong addr, ushort val) {
        if (!TryResolveForWrite(addr, 2, out byte[]? buf, out int off, out bool ro) || buf is null) {
            throw new X64TrapException(ro ? $"Write protection fault at 0x{addr:X16}." : $"Access violation writing 2 bytes at 0x{addr:X16}.");
        }
        buf[off] = (byte)val;
        buf[off + 1] = (byte)(val >> 8);
    }

    public void WriteU32(ulong addr, uint val) {
        if (!TryResolveForWrite(addr, 4, out byte[]? buf, out int off, out bool ro) || buf is null) {
            throw new X64TrapException(ro ? $"Write protection fault at 0x{addr:X16}." : $"Access violation writing 4 bytes at 0x{addr:X16}.");
        }
        buf[off] = (byte)val;
        buf[off + 1] = (byte)(val >> 8);
        buf[off + 2] = (byte)(val >> 16);
        buf[off + 3] = (byte)(val >> 24);
    }

    public void WriteU64(ulong addr, ulong val) {
        if (!TryResolveForWrite(addr, 8, out byte[]? buf, out int off, out bool ro) || buf is null) {
            throw new X64TrapException(ro ? $"Write protection fault at 0x{addr:X16}." : $"Access violation writing 8 bytes at 0x{addr:X16}.");
        }
        WriteU64Direct(buf, off, val);
    }

    public byte[] ReadBytes(ulong addr, int len) {
        if (len == 0) {
            return Array.Empty<byte>();
        }
        if (!TryResolve(addr, len, out byte[]? buf, out int off) || buf is null) {
            throw new X64TrapException($"Access violation reading {len} bytes at 0x{addr:X16}.");
        }
        byte[] copy = new byte[len];
        Array.Copy(buf, off, copy, 0, len);
        return copy;
    }

    public void WriteBytes(ulong addr, byte[] src, int srcOffset, int len) {
        if (len == 0) {
            return;
        }
        if (srcOffset < 0 || srcOffset + len > src.Length) {
            throw new X64TrapException("Source buffer bounds error in x86-64 memory write.");
        }
        if (!TryResolveForWrite(addr, len, out byte[]? buf, out int off, out bool ro) || buf is null) {
            throw new X64TrapException(ro ? $"Write protection fault at 0x{addr:X16}." : $"Access violation writing {len} bytes at 0x{addr:X16}.");
        }
        Array.Copy(src, srcOffset, buf, off, len);
    }

    public void FillBytes(ulong addr, byte value, int len) {
        if (len <= 0) {
            return;
        }
        if (!TryResolveForWrite(addr, len, out byte[]? buf, out int off, out bool ro) || buf is null) {
            throw new X64TrapException(ro ? $"Write protection fault at 0x{addr:X16}." : $"Access violation filling {len} bytes at 0x{addr:X16}.");
        }
        Array.Fill(buf, value, off, len);
    }

    public string ReadAsciiZ(ulong addr, int maxLen = 4096) {
        if (addr == 0) {
            return string.Empty;
        }
        StringBuilder sb = new();
        for (int i = 0; i < maxLen; i++) {
            byte b = ReadU8(addr + (ulong)i);
            if (b == 0) {
                break;
            }
            sb.Append((char)b);
        }
        return sb.ToString();
    }

    public string ReadUtf16Z(ulong addr, int maxChars = 4096) {
        if (addr == 0) {
            return string.Empty;
        }
        StringBuilder sb = new();
        for (int i = 0; i < maxChars; i++) {
            ushort ch = ReadU16(addr + (ulong)(i * 2));
            if (ch == 0) {
                break;
            }
            sb.Append((char)ch);
        }
        return sb.ToString();
    }

    public int WriteAsciiZ(ulong addr, string text) {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        WriteBytes(addr, utf8, 0, utf8.Length);
        WriteU8(addr + (ulong)utf8.Length, 0);
        return utf8.Length;
    }

    public int WriteAsciiZBounded(ulong addr, string text, int maxBytesIncludingNull) {
        if (addr == 0 || maxBytesIncludingNull <= 0) {
            return 0;
        }
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        int copyLen = Math.Min(utf8.Length, maxBytesIncludingNull - 1);
        if (copyLen > 0) {
            WriteBytes(addr, utf8, 0, copyLen);
        }
        WriteU8(addr + (ulong)copyLen, 0);
        return copyLen;
    }

    public int WriteUtf16Z(ulong addr, string text) {
        if (addr == 0) {
            return 0;
        }
        for (int i = 0; i < text.Length; i++) {
            WriteU16(addr + (ulong)(i * 2), text[i]);
        }
        WriteU16(addr + (ulong)(text.Length * 2), 0);
        return text.Length;
    }

    public int WriteUtf16ZBounded(ulong addr, string text, int maxCharsIncludingNull) {
        if (addr == 0 || maxCharsIncludingNull <= 0) {
            return 0;
        }
        int copyLen = Math.Min(text.Length, maxCharsIncludingNull - 1);
        for (int i = 0; i < copyLen; i++) {
            WriteU16(addr + (ulong)(i * 2), text[i]);
        }
        WriteU16(addr + (ulong)(copyLen * 2), 0);
        return copyLen;
    }

    private static void WriteU64Direct(byte[] buf, int off, ulong val) {
        buf[off] = (byte)val;
        buf[off + 1] = (byte)(val >> 8);
        buf[off + 2] = (byte)(val >> 16);
        buf[off + 3] = (byte)(val >> 24);
        buf[off + 4] = (byte)(val >> 32);
        buf[off + 5] = (byte)(val >> 40);
        buf[off + 6] = (byte)(val >> 48);
        buf[off + 7] = (byte)(val >> 56);
    }
}
