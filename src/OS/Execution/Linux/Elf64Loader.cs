#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Linux;

public sealed class LinuxTrapException : X64TrapException {
    public LinuxTrapException(string message) : base(message) { }
}

public sealed class LinuxExitException : X64ExitException {
    public LinuxExitException(int exitCode) : base(exitCode) { }
}

public sealed class Elf64Image {
    public Elf64Image(
        ulong loadBase,
        ulong entryPointVa,
        ulong initialRsp,
        ulong programHeadersVa,
        ushort programHeaderEntrySize,
        ushort programHeaderCount,
        int imageSizeBytes,
        bool isPie,
        X64VirtualMemory memory
    ) {
        LoadBase = loadBase;
        EntryPointVa = entryPointVa;
        InitialRsp = initialRsp;
        ProgramHeadersVa = programHeadersVa;
        ProgramHeaderEntrySize = programHeaderEntrySize;
        ProgramHeaderCount = programHeaderCount;
        ImageSizeBytes = imageSizeBytes;
        IsPie = isPie;
        Memory = memory;
    }

    public ulong LoadBase { get; }
    public ulong EntryPointVa { get; }
    public ulong InitialRsp { get; }
    public ulong ProgramHeadersVa { get; }
    public ushort ProgramHeaderEntrySize { get; }
    public ushort ProgramHeaderCount { get; }
    public int ImageSizeBytes { get; }
    public bool IsPie { get; }
    public X64VirtualMemory Memory { get; }
}

/// <summary>
/// Pure managed ELF64 (x86-64) loader that maps PT_LOAD segments into an isolated
/// X64VirtualMemory instance, applies R_X86_64_RELATIVE relocations for PIE binaries,
/// and constructs a genuine System V AMD64 initial stack (argc/argv/envp/auxv).
/// </summary>
public static class Elf64Loader {
    public const int MaxTotalImageBytes = 4 * 1024 * 1024;
    private const ulong PieDefaultBase = 0x0000_0000_0040_0000UL;
    private const uint PtLoad = 1u;
    private const uint PtPhdr = 6u;
    private const uint PtDynamic = 2u;
    private const ushort EtExec = 2;
    private const ushort EtDyn = 3;
    private const ushort EmX86_64 = 0x003E;
    private const ulong R_X86_64_RELATIVE = 8UL;

    public static Elf64Image Load(
        byte[] fileBytes,
        string executablePath,
        string[]? arguments = null,
        string[]? environment = null
    ) {
        if (fileBytes is null || fileBytes.Length < 64) {
            throw new LinuxTrapException("ELF64 binary is empty or truncated.");
        }
        if (fileBytes[0] != 0x7F || fileBytes[1] != (byte)'E' || fileBytes[2] != (byte)'L' || fileBytes[3] != (byte)'F') {
            throw new LinuxTrapException("Invalid ELF magic header.");
        }
        if (fileBytes[4] != 2) {
            throw new LinuxTrapException($"Unsupported ELF class {fileBytes[4]} (expected ELF64 / 2).");
        }
        if (fileBytes[5] != 1) {
            throw new LinuxTrapException("Only little-endian ELF64 binaries are supported.");
        }

        ushort eType = ReadU16(fileBytes, 16);
        ushort eMachine = ReadU16(fileBytes, 18);
        if (eMachine != EmX86_64) {
            throw new LinuxTrapException($"Unsupported ELF machine 0x{eMachine:X4} (expected x86-64 / 0x003E).");
        }
        if (eType != EtExec && eType != EtDyn) {
            throw new LinuxTrapException($"Unsupported ELF type {eType} (expected ET_EXEC=2 or ET_DYN=3).");
        }

        ulong eEntry = ReadU64(fileBytes, 24);
        ulong ePhoff = ReadU64(fileBytes, 32);
        ushort ePhentsize = ReadU16(fileBytes, 54);
        ushort ePhnum = ReadU16(fileBytes, 56);

        if (ePhentsize < 56 || ePhnum == 0 || ePhoff + (ulong)(ePhentsize * ePhnum) > (ulong)fileBytes.Length) {
            throw new LinuxTrapException("ELF64 program headers are missing or out of bounds.");
        }

        bool isPie = eType == EtDyn;
        ulong baseOffset = isPie ? PieDefaultBase : 0UL;

        // Pass 1: find contiguous address bounds across PT_LOAD segments.
        ulong minVa = ulong.MaxValue;
        ulong maxVa = 0;
        ulong phdrVa = 0;
        ulong dynVa = 0;
        ulong dynSize = 0;

        for (int i = 0; i < ePhnum; i++) {
            int off = (int)ePhoff + i * ePhentsize;
            uint pType = ReadU32(fileBytes, off + 0);
            ulong pOffset = ReadU64(fileBytes, off + 8);
            ulong pVaddr = ReadU64(fileBytes, off + 16);
            ulong pFilesz = ReadU64(fileBytes, off + 32);
            ulong pMemsz = ReadU64(fileBytes, off + 40);

            if (pType == PtPhdr) {
                phdrVa = unchecked(baseOffset + pVaddr);
                continue;
            }
            if (pType == PtDynamic) {
                dynVa = unchecked(baseOffset + pVaddr);
                dynSize = pMemsz;
                continue;
            }
            if (pType != PtLoad || pMemsz == 0) {
                continue;
            }
            if (pFilesz > pMemsz || pOffset + pFilesz > (ulong)fileBytes.Length) {
                throw new LinuxTrapException($"ELF64 PT_LOAD segment {i} exceeds file bounds.");
            }
            ulong segStart = unchecked(baseOffset + pVaddr);
            ulong segEnd = unchecked(segStart + pMemsz);
            if (segStart < minVa) { minVa = segStart; }
            if (segEnd > maxVa) { maxVa = segEnd; }
        }

        if (minVa == ulong.MaxValue || maxVa <= minVa) {
            throw new LinuxTrapException("ELF64 contains no loadable PT_LOAD segments.");
        }

        // Page-align mapping base downward.
        ulong mapBase = minVa & ~0xFFFUL;
        ulong span = (maxVa - mapBase + 4095UL) & ~4095UL;
        if (span == 0 || span > MaxTotalImageBytes) {
            throw new LinuxTrapException($"ELF64 image span ({span} bytes) exceeds sandbox limit ({MaxTotalImageBytes} bytes).");
        }

        byte[] mapped = new byte[(int)span];

        // Pass 2: copy PT_LOAD segment bytes into contiguous managed image buffer (BSS stays zeroed).
        for (int i = 0; i < ePhnum; i++) {
            int off = (int)ePhoff + i * ePhentsize;
            uint pType = ReadU32(fileBytes, off + 0);
            if (pType != PtLoad) { continue; }
            ulong pOffset = ReadU64(fileBytes, off + 8);
            ulong pVaddr = ReadU64(fileBytes, off + 16);
            ulong pFilesz = ReadU64(fileBytes, off + 32);
            if (pFilesz == 0) { continue; }

            ulong dstOff = unchecked(baseOffset + pVaddr - mapBase);
            if (dstOff + pFilesz > (ulong)mapped.Length) {
                throw new LinuxTrapException($"ELF64 segment {i} overflows mapped buffer.");
            }
            Array.Copy(fileBytes, (int)pOffset, mapped, (int)dstOff, (int)pFilesz);
        }

        X64VirtualMemory memory = new(mapBase, mapped);
        if (phdrVa == 0) {
            phdrVa = unchecked(mapBase + ePhoff);
        }

        // Apply R_X86_64_RELATIVE relocations for ET_DYN PIE binaries if PT_DYNAMIC is present.
        if (isPie && dynVa != 0 && dynSize >= 16) {
            ApplyRelativeRelocations(memory, dynVa, dynSize, baseOffset);
        }

        ulong entryVa = unchecked(baseOffset + eEntry);
        string[] argv = BuildArgv(executablePath, arguments);
        string[] envp = environment ?? new[] {
            "HOME=/root",
            "USER=root",
            "LOGNAME=root",
            "SHELL=/bin/sh",
            "PATH=/usr/local/bin:/usr/bin:/bin",
            "TERM=xterm-256color",
            "LANG=C.UTF-8",
            "PWD=/",
        };

        ulong initialRsp = BuildSysVInitialStack(memory, argv, envp, phdrVa, ePhentsize, ePhnum, entryVa);

        return new Elf64Image(
            mapBase,
            entryVa,
            initialRsp,
            phdrVa,
            ePhentsize,
            ePhnum,
            mapped.Length,
            isPie,
            memory
        );
    }

    private static void ApplyRelativeRelocations(X64VirtualMemory memory, ulong dynVa, ulong dynSize, ulong loadBias) {
        ulong relaVa = 0;
        ulong relaSz = 0;
        ulong relaEnt = 24;
        ulong end = dynVa + dynSize;
        for (ulong p = dynVa; p + 16 <= end; p += 16) {
            long tag = unchecked((long)memory.ReadU64(p));
            ulong val = memory.ReadU64(p + 8);
            if (tag == 0) { break; }
            if (tag == 7) { relaVa = val; }      // DT_RELA
            else if (tag == 8) { relaSz = val; } // DT_RELASZ
            else if (tag == 9) { relaEnt = val; }// DT_RELAENT
        }
        if (relaVa == 0 || relaSz == 0 || relaEnt < 24) {
            return;
        }
        ulong tableVa = memory.IsMapped(relaVa, 1) ? relaVa : unchecked(loadBias + relaVa);
        for (ulong off = 0; off + 24 <= relaSz; off += relaEnt) {
            ulong rOffset = memory.ReadU64(tableVa + off);
            ulong rInfo = memory.ReadU64(tableVa + off + 8);
            long rAddend = unchecked((long)memory.ReadU64(tableVa + off + 16));
            uint rType = (uint)(rInfo & 0xFFFF_FFFFUL);
            if (rType == R_X86_64_RELATIVE) {
                ulong target = unchecked(loadBias + rOffset);
                if (memory.IsMapped(target, 8)) {
                    memory.WriteU64(target, unchecked(loadBias + (ulong)rAddend));
                }
            }
        }
    }

    private static string[] BuildArgv(string exePath, string[]? args) {
        int count = 1 + (args?.Length ?? 0);
        string[] argv = new string[count];
        argv[0] = string.IsNullOrWhiteSpace(exePath) ? "/app" : exePath;
        if (args is not null) {
            for (int i = 0; i < args.Length; i++) {
                argv[i + 1] = args[i] ?? string.Empty;
            }
        }
        return argv;
    }

    private static ulong BuildSysVInitialStack(
        X64VirtualMemory memory,
        string[] argv,
        string[] envp,
        ulong phdrVa,
        ushort phentSize,
        ushort phnum,
        ulong entryVa
    ) {
        // Place strings & AT_RANDOM 16-byte buffer near the top of the stack.
        ulong sp = X64VirtualMemory.DefaultStackBase + (ulong)X64VirtualMemory.StackSize - 64UL;

        // 16 random bytes for AT_RANDOM
        sp -= 16;
        ulong atRandomVa = sp;
        byte[] randBytes = new byte[] {
            0x59, 0x47, 0x47, 0x44, 0x52, 0x41, 0x53, 0x49,
            0x4C, 0x36, 0x34, 0x45, 0x4C, 0x46, 0x21, 0x99
        };
        memory.WriteBytes(atRandomVa, randBytes, 0, randBytes.Length);

        ulong[] argvPtrs = new ulong[argv.Length];
        for (int i = argv.Length - 1; i >= 0; i--) {
            byte[] utf8 = Encoding.UTF8.GetBytes(argv[i]);
            sp -= (ulong)(utf8.Length + 1);
            if (utf8.Length > 0) {
                memory.WriteBytes(sp, utf8, 0, utf8.Length);
            }
            memory.WriteU8(sp + (ulong)utf8.Length, 0);
            argvPtrs[i] = sp;
        }

        ulong[] envpPtrs = new ulong[envp.Length];
        for (int i = envp.Length - 1; i >= 0; i--) {
            byte[] utf8 = Encoding.UTF8.GetBytes(envp[i]);
            sp -= (ulong)(utf8.Length + 1);
            if (utf8.Length > 0) {
                memory.WriteBytes(sp, utf8, 0, utf8.Length);
            }
            memory.WriteU8(sp + (ulong)utf8.Length, 0);
            envpPtrs[i] = sp;
        }

        // Align down to 16 bytes.
        sp &= ~0xFUL;

        // Compute number of 8-byte slots to ensure final RSP is 16-byte aligned.
        int auxPairs = 12; // 11 entries + AT_NULL
        int totalSlots = 1 + argvPtrs.Length + 1 + envpPtrs.Length + 1 + auxPairs * 2;
        if ((totalSlots & 1) != 0) {
            sp -= 8;
        }

        void PushU64(ulong v) {
            sp -= 8;
            memory.WriteU64(sp, v);
        }

        void PushAux(ulong type, ulong val) {
            PushU64(val);
            PushU64(type);
        }

        // auxv (pushed in reverse order so AT_NULL is last)
        PushAux(0, 0);                    // AT_NULL
        PushAux(17, 100);                 // AT_CLKTCK
        PushAux(25, atRandomVa);          // AT_RANDOM
        PushAux(14, 1000);                // AT_EGID
        PushAux(13, 1000);                // AT_GID
        PushAux(12, 1000);                // AT_EUID
        PushAux(11, 1000);                // AT_UID
        PushAux(9, entryVa);              // AT_ENTRY
        PushAux(6, 4096);                 // AT_PAGESZ
        PushAux(5, phnum);                // AT_PHNUM
        PushAux(4, phentSize);            // AT_PHENT
        PushAux(3, phdrVa);               // AT_PHDR

        // envp NULL terminator + pointers
        PushU64(0);
        for (int i = envpPtrs.Length - 1; i >= 0; i--) {
            PushU64(envpPtrs[i]);
        }

        // argv NULL terminator + pointers
        PushU64(0);
        for (int i = argvPtrs.Length - 1; i >= 0; i--) {
            PushU64(argvPtrs[i]);
        }

        // argc
        PushU64((ulong)argvPtrs.Length);

        return sp;
    }

    private static ushort ReadU16(byte[] b, int off) => (ushort)(b[off] | (b[off + 1] << 8));
    private static uint ReadU32(byte[] b, int off) => (uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24));
    private static ulong ReadU64(byte[] b, int off) => ((ulong)ReadU32(b, off + 4) << 32) | ReadU32(b, off);
}
