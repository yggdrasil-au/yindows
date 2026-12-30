#nullable enable
using System;
using System.Text;

namespace yggdrasilKernel.OS.Execution.Win32;

public sealed class Win32TrapException : Exception {
    public Win32TrapException(string message) : base(message) { }
}

public sealed class Win32ExitException : Exception {
    public Win32ExitException(int exitCode) : base($"Process exited with code {exitCode}.") {
        ExitCode = exitCode;
    }

    public int ExitCode { get; }
}

/// <summary>
/// Isolated, bounds-checked virtual address space for a single sandboxed PE32+ (x86-64) process.
/// Maps four strictly managed regions: Image, Heap, Stack, and a minimal TEB/PEB page.
/// Zero raw pointers into kernel memory.
/// </summary>
public sealed class Win32VirtualMemory {
    public const ulong DefaultStackBase = 0x0000_0000_7FF0_0000UL;
    public const int StackSize = 128 * 1024;
    public const ulong DefaultHeapBase = 0x0000_0000_2000_0000UL;
    public const int HeapSize = 1024 * 1024;
    public const ulong TebBase = 0x0000_0000_7FFE_0000UL;
    public const int TebSize = 4096;
    public const ulong ThunkBase = 0x0000_7FFF_0000_0000UL;
    public const ulong ThunkEnd = 0x0000_7FFF_0010_0000UL;
    public const ulong EntryReturnSentinel = 0x0000_7FFF_FFFF_FFF0UL;

    private int _heapCursor;

    public Win32VirtualMemory(ulong imageBase, byte[] imageBytes) {
        ImageBase = imageBase;
        ImageBytes = imageBytes ?? throw new ArgumentNullException(nameof(imageBytes));
        StackBytes = new byte[StackSize];
        HeapBytes = new byte[HeapSize];
        TebBytes = new byte[TebSize];

        // Populate minimal TEB self-pointer and stack limits for GS-relative reads.
        WriteU64Direct(TebBytes, 0x08, DefaultStackBase + (ulong)StackSize); // StackBase (top)
        WriteU64Direct(TebBytes, 0x10, DefaultStackBase); // StackLimit (bottom)
        WriteU64Direct(TebBytes, 0x30, TebBase); // NtTib.Self
    }

    public ulong ImageBase { get; }
    public byte[] ImageBytes { get; }
    public byte[] StackBytes { get; }
    public byte[] HeapBytes { get; }
    public byte[] TebBytes { get; }

    public int TotalAllocatedBytes => ImageBytes.Length + StackBytes.Length + HeapBytes.Length + TebBytes.Length;
    public ulong InitialRsp => DefaultStackBase + (ulong)StackSize - 0x40UL; // 16-byte aligned with room above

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
        if (zeroInit) {
            Array.Clear(HeapBytes, offset, aligned);
        }
        return DefaultHeapBase + (ulong)offset;
    }

    private bool TryResolve(ulong addr, int len, out byte[]? buffer, out int offset) {
        buffer = null;
        offset = 0;
        if (len < 0) {
            return false;
        }

        if (addr >= ImageBase && addr - ImageBase <= (ulong)ImageBytes.Length) {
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

        return false;
    }

    public byte ReadU8(ulong addr) {
        if (!TryResolve(addr, 1, out byte[]? buf, out int off) || buf is null) {
            throw new Win32TrapException($"Access violation reading 1 byte at 0x{addr:X16}.");
        }
        return buf[off];
    }

    public ushort ReadU16(ulong addr) {
        if (!TryResolve(addr, 2, out byte[]? buf, out int off) || buf is null) {
            throw new Win32TrapException($"Access violation reading 2 bytes at 0x{addr:X16}.");
        }
        return (ushort)(buf[off] | (buf[off + 1] << 8));
    }

    public uint ReadU32(ulong addr) {
        if (!TryResolve(addr, 4, out byte[]? buf, out int off) || buf is null) {
            throw new Win32TrapException($"Access violation reading 4 bytes at 0x{addr:X16}.");
        }
        return (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));
    }

    public ulong ReadU64(ulong addr) {
        if (!TryResolve(addr, 8, out byte[]? buf, out int off) || buf is null) {
            throw new Win32TrapException($"Access violation reading 8 bytes at 0x{addr:X16}.");
        }
        uint lo = (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));
        uint hi = (uint)(buf[off + 4] | (buf[off + 5] << 8) | (buf[off + 6] << 16) | (buf[off + 7] << 24));
        return ((ulong)hi << 32) | lo;
    }

    public void WriteU8(ulong addr, byte val) {
        if (!TryResolve(addr, 1, out byte[]? buf, out int off) || buf is null) {
            throw new Win32TrapException($"Access violation writing 1 byte at 0x{addr:X16}.");
        }
        buf[off] = val;
    }

    public void WriteU16(ulong addr, ushort val) {
        if (!TryResolve(addr, 2, out byte[]? buf, out int off) || buf is null) {
            throw new Win32TrapException($"Access violation writing 2 bytes at 0x{addr:X16}.");
        }
        buf[off] = (byte)val;
        buf[off + 1] = (byte)(val >> 8);
    }

    public void WriteU32(ulong addr, uint val) {
        if (!TryResolve(addr, 4, out byte[]? buf, out int off) || buf is null) {
            throw new Win32TrapException($"Access violation writing 4 bytes at 0x{addr:X16}.");
        }
        buf[off] = (byte)val;
        buf[off + 1] = (byte)(val >> 8);
        buf[off + 2] = (byte)(val >> 16);
        buf[off + 3] = (byte)(val >> 24);
    }

    public void WriteU64(ulong addr, ulong val) {
        if (!TryResolve(addr, 8, out byte[]? buf, out int off) || buf is null) {
            throw new Win32TrapException($"Access violation writing 8 bytes at 0x{addr:X16}.");
        }
        WriteU64Direct(buf, off, val);
    }

    public byte[] ReadBytes(ulong addr, int len) {
        if (len == 0) {
            return Array.Empty<byte>();
        }
        if (!TryResolve(addr, len, out byte[]? buf, out int off) || buf is null) {
            throw new Win32TrapException($"Access violation reading {len} bytes at 0x{addr:X16}.");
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
            throw new Win32TrapException("Source buffer bounds error in Win32 memory write.");
        }
        if (!TryResolve(addr, len, out byte[]? buf, out int off) || buf is null) {
            throw new Win32TrapException($"Access violation writing {len} bytes at 0x{addr:X16}.");
        }
        Array.Copy(src, srcOffset, buf, off, len);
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
