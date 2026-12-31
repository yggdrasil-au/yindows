#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

public sealed class Win32TrapException : X64TrapException {
    public Win32TrapException(string message) : base(message) { }
}

public sealed class Win32ExitException : X64ExitException {
    public Win32ExitException(int exitCode) : base(exitCode) { }
}

public sealed class Pe32PlusImage {
    private int _nextThunkIndex;

    public Pe32PlusImage(
        ulong imageBase,
        ulong entryPointVa,
        int sizeOfImage,
        ushort subsystem,
        X64VirtualMemory memory,
        Dictionary<ulong, (string Dll, string Func)> importThunks
    ) {
        ImageBase = imageBase;
        EntryPointVa = entryPointVa;
        SizeOfImage = sizeOfImage;
        Subsystem = subsystem;
        Memory = memory;
        ImportThunks = importThunks;
        _nextThunkIndex = importThunks.Count;
    }

    public ulong ImageBase { get; }
    public ulong EntryPointVa { get; }
    public int SizeOfImage { get; }
    public ushort Subsystem { get; } // 2 = WINDOWS GUI, 3 = WINDOWS CUI
    public bool IsGuiSubsystem => Subsystem == 2;
    public X64VirtualMemory Memory { get; }
    public Dictionary<ulong, (string Dll, string Func)> ImportThunks { get; }

    public ulong RegisterDynamicThunk(string dllName, string funcName) {
        foreach (KeyValuePair<ulong, (string Dll, string Func)> kv in ImportThunks) {
            if (string.Equals(kv.Value.Dll, dllName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(kv.Value.Func, funcName, StringComparison.Ordinal)) {
                return kv.Key;
            }
        }
        ulong va = X64VirtualMemory.ThunkBase + (ulong)(_nextThunkIndex * 8);
        if (va >= X64VirtualMemory.ThunkEnd) {
            return 0;
        }
        _nextThunkIndex++;
        ImportThunks[va] = (dllName, funcName);
        return va;
    }
}

/// <summary>
/// Pure managed PE32+ (x86-64) loader that maps headers/sections into an isolated
/// Win32VirtualMemory sandbox and binds IAT imports to synthetic thunk addresses.
/// </summary>
public static class Pe32PlusLoader {
    public const int MaxImageBytes = 4 * 1024 * 1024;
    private const ushort MachineAmd64 = 0x8664;
    private const ushort OptMagicPe32Plus = 0x020B;

    public static ushort PeekSubsystem(byte[] fileBytes) {
        if (fileBytes is null || fileBytes.Length < 64) {
            return 0;
        }
        if (fileBytes[0] != (byte)'M' || fileBytes[1] != (byte)'Z') {
            return 0;
        }
        uint peOffU = ReadU32(fileBytes, 0x3C);
        if (peOffU < 64 || (ulong)peOffU + 24UL + 70UL > (ulong)fileBytes.Length) {
            return 0;
        }
        int peOff = (int)peOffU;
        if (fileBytes[peOff] != (byte)'P' || fileBytes[peOff + 1] != (byte)'E' || fileBytes[peOff + 2] != 0 || fileBytes[peOff + 3] != 0) {
            return 0;
        }
        if (ReadU16(fileBytes, peOff + 24) != OptMagicPe32Plus) {
            return 0;
        }
        return ReadU16(fileBytes, peOff + 24 + 68);
    }

    public static Pe32PlusImage Load(byte[] fileBytes) {
        if (fileBytes is null || fileBytes.Length < 128) {
            throw new Win32TrapException("PE32+ binary is empty or truncated.");
        }
        if (fileBytes[0] != (byte)'M' || fileBytes[1] != (byte)'Z') {
            throw new Win32TrapException("Invalid DOS MZ signature.");
        }

        uint peOffU = ReadU32(fileBytes, 0x3C);
        if (peOffU < 64 || (ulong)peOffU + 24UL > (ulong)fileBytes.Length) {
            throw new Win32TrapException("Invalid PE e_lfanew offset.");
        }
        int peOff = (int)peOffU;
        if (fileBytes[peOff] != (byte)'P' || fileBytes[peOff + 1] != (byte)'E' || fileBytes[peOff + 2] != 0 || fileBytes[peOff + 3] != 0) {
            throw new Win32TrapException("Missing PE\\0\\0 signature.");
        }

        ushort machine = ReadU16(fileBytes, peOff + 4);
        if (machine != MachineAmd64) {
            throw new Win32TrapException($"Unsupported PE machine type 0x{machine:X4} (only x86-64 / 0x8664 is supported).");
        }

        ushort numSections = ReadU16(fileBytes, peOff + 6);
        ushort sizeOfOptHeader = ReadU16(fileBytes, peOff + 20);
        int optOff = peOff + 24;
        if (sizeOfOptHeader < 112 || optOff + sizeOfOptHeader > fileBytes.Length) {
            throw new Win32TrapException("PE32+ optional header is truncated.");
        }

        ushort magic = ReadU16(fileBytes, optOff);
        if (magic != OptMagicPe32Plus) {
            throw new Win32TrapException($"Unsupported PE optional magic 0x{magic:X4} (expected PE32+ 0x020B).");
        }

        uint entryPointRva = ReadU32(fileBytes, optOff + 16);
        ulong imageBase = ReadU64(fileBytes, optOff + 24);
        uint sizeOfImage = ReadU32(fileBytes, optOff + 56);
        uint sizeOfHeaders = ReadU32(fileBytes, optOff + 60);
        ushort subsystem = ReadU16(fileBytes, optOff + 68);
        uint numRvaAndSizes = ReadU32(fileBytes, optOff + 108);

        if (sizeOfImage == 0 || sizeOfImage > MaxImageBytes) {
            throw new Win32TrapException($"PE32+ SizeOfImage ({sizeOfImage} B) exceeds sandbox limit ({MaxImageBytes} B).");
        }

        byte[] mapped = new byte[sizeOfImage];
        int headerCopy = (int)Math.Min(sizeOfHeaders, Math.Min((uint)fileBytes.Length, sizeOfImage));
        if (headerCopy > 0) {
            Array.Copy(fileBytes, 0, mapped, 0, headerCopy);
        }

        int secTableOff = optOff + sizeOfOptHeader;
        for (int s = 0; s < numSections; s++) {
            int off = secTableOff + s * 40;
            if (off + 40 > fileBytes.Length) {
                throw new Win32TrapException($"Section header {s} out of bounds.");
            }
            uint virtualAddress = ReadU32(fileBytes, off + 12);
            uint sizeOfRawData = ReadU32(fileBytes, off + 16);
            uint pointerToRawData = ReadU32(fileBytes, off + 20);

            if (sizeOfRawData == 0 || pointerToRawData == 0) {
                continue;
            }
            if ((ulong)pointerToRawData + sizeOfRawData > (ulong)fileBytes.Length) {
                throw new Win32TrapException($"Section {s} raw data exceeds file length.");
            }
            if (virtualAddress >= sizeOfImage) {
                continue;
            }
            uint copyLen = Math.Min(sizeOfRawData, sizeOfImage - virtualAddress);
            Array.Copy(fileBytes, (int)pointerToRawData, mapped, (int)virtualAddress, (int)copyLen);
        }

        X64VirtualMemory memory = new(imageBase, mapped);
        Dictionary<ulong, (string Dll, string Func)> thunks = new();

        // Parse Import Directory (DataDirectory[1]) if present.
        if (numRvaAndSizes > 1 && optOff + 112 + 16 <= fileBytes.Length) {
            uint importDirRva = ReadU32(fileBytes, optOff + 112 + 8);
            uint importDirSize = ReadU32(fileBytes, optOff + 112 + 12);
            if (importDirRva != 0 && importDirSize >= 20) {
                BindImports(mapped, imageBase, importDirRva, thunks);
            }
        }

        return new Pe32PlusImage(
            imageBase,
            imageBase + entryPointRva,
            (int)sizeOfImage,
            subsystem,
            memory,
            thunks
        );
    }

    private static void BindImports(
        byte[] mapped,
        ulong imageBase,
        uint importDirRva,
        Dictionary<ulong, (string Dll, string Func)> thunks
    ) {
        int descOff = (int)importDirRva;
        int thunkIndex = 0;

        while (descOff + 20 <= mapped.Length) {
            uint origFirstThunk = ReadU32(mapped, descOff);
            uint nameRva = ReadU32(mapped, descOff + 12);
            uint firstThunk = ReadU32(mapped, descOff + 16);

            if (origFirstThunk == 0 && nameRva == 0 && firstThunk == 0) {
                break;
            }

            string dllName = ReadAsciiZFromImage(mapped, (int)nameRva);
            uint intRva = origFirstThunk != 0 ? origFirstThunk : firstThunk;
            int intOff = (int)intRva;
            int iatOff = (int)firstThunk;

            while (intOff + 8 <= mapped.Length && iatOff + 8 <= mapped.Length) {
                ulong entry = ReadU64(mapped, intOff);
                if (entry == 0) {
                    break;
                }

                string funcName;
                if ((entry & 0x8000_0000_0000_0000UL) != 0) {
                    funcName = $"Ordinal#{entry & 0xFFFFUL}";
                } else {
                    int hintNameRva = (int)(entry & 0x7FFF_FFFFUL);
                    // Skip 2-byte hint before ASCII function name.
                    funcName = ReadAsciiZFromImage(mapped, hintNameRva + 2);
                }

                ulong syntheticThunkVa = X64VirtualMemory.ThunkBase + (ulong)(thunkIndex * 8);
                thunkIndex++;
                thunks[syntheticThunkVa] = (dllName, funcName);
                WriteU64(mapped, iatOff, syntheticThunkVa);

                intOff += 8;
                iatOff += 8;
            }

            descOff += 20;
        }
    }

    private static string ReadAsciiZFromImage(byte[] image, int offset) {
        if (offset < 0 || offset >= image.Length) {
            return string.Empty;
        }
        StringBuilder sb = new();
        for (int i = offset; i < image.Length && i < offset + 256; i++) {
            byte b = image[i];
            if (b == 0) {
                break;
            }
            sb.Append((char)b);
        }
        return sb.ToString();
    }

    private static ushort ReadU16(byte[] b, int off) => (ushort)(b[off] | (b[off + 1] << 8));
    private static uint ReadU32(byte[] b, int off) => (uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24));
    private static ulong ReadU64(byte[] b, int off) => ((ulong)ReadU32(b, off + 4) << 32) | ReadU32(b, off);
    private static void WriteU64(byte[] b, int off, ulong v) {
        b[off] = (byte)v;
        b[off + 1] = (byte)(v >> 8);
        b[off + 2] = (byte)(v >> 16);
        b[off + 3] = (byte)(v >> 24);
        b[off + 4] = (byte)(v >> 32);
        b[off + 5] = (byte)(v >> 40);
        b[off + 6] = (byte)(v >> 48);
        b[off + 7] = (byte)(v >> 56);
    }
}
