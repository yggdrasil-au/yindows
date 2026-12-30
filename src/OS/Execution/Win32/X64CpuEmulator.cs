#nullable enable
using System;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Pure managed, fuel-limited x86-64 user-mode CPU emulator for sandboxed PE32+ (.exe) execution.
/// Intercepts synthetic IAT thunk calls and dispatches them to Win32SandboxEnvironment.
/// Zero unsafe pointers, zero LINQ, zero reflection, zero float libc calls (Cosmos NativeAOT-safe).
/// </summary>
public sealed class X64CpuEmulator {
    // Register indices matching x86-64 ModR/M encoding.
    private const int RAX = 0, RCX = 1, RDX = 2, RBX = 3, RSP = 4, RBP = 5, RSI = 6, RDI = 7;

    // RFLAGS bits
    private const ulong FlagCF = 1UL << 0;
    private const ulong FlagPF = 1UL << 2;
    private const ulong FlagZF = 1UL << 6;
    private const ulong FlagSF = 1UL << 7;
    private const ulong FlagDF = 1UL << 10;
    private const ulong FlagOF = 1UL << 11;

    private readonly ulong[] _regs = new ulong[16];
    private readonly ulong[] _xmmLo = new ulong[16];
    private readonly ulong[] _xmmHi = new ulong[16];
    private ulong _rip;
    private ulong _rflags = 0x202UL; // IF set

    public long InstructionsExecuted { get; private set; }
    public int ExitCode { get; private set; }

    public int Run(Pe32PlusImage image, Win32SandboxEnvironment sandbox, int maxInstructions = 5_000_000) {
        if (image is null) {
            throw new ArgumentNullException(nameof(image));
        }
        if (sandbox is null) {
            throw new ArgumentNullException(nameof(sandbox));
        }

        Win32VirtualMemory mem = image.Memory;
        Array.Clear(_regs, 0, _regs.Length);
        Array.Clear(_xmmLo, 0, _xmmLo.Length);
        Array.Clear(_xmmHi, 0, _xmmHi.Length);
        _rflags = 0x202UL;
        _regs[RSP] = mem.InitialRsp;
        // Push sentinel return address so returning from entry point exits cleanly.
        Push64(mem, Win32VirtualMemory.EntryReturnSentinel);
        _rip = image.EntryPointVa;

        InstructionsExecuted = 0;
        long budget = Math.Max(1, maxInstructions);

        try {
            while (true) {
                if (_rip == Win32VirtualMemory.EntryReturnSentinel) {
                    ExitCode = unchecked((int)_regs[RAX]);
                    return ExitCode;
                }

                // Intercept synthetic Win32 API import thunk calls.
                if (_rip >= Win32VirtualMemory.ThunkBase && _rip < Win32VirtualMemory.ThunkEnd) {
                    if (!image.ImportThunks.TryGetValue(_rip, out (string Dll, string Func) target)) {
                        throw new Win32TrapException($"Invalid import thunk call at 0x{_rip:X16}.");
                    }
                    ulong retVal = sandbox.InvokeImport(target.Dll, target.Func, _regs, _regs[RSP]);
                    _regs[RAX] = retVal;
                    _rip = Pop64(mem);
                    continue;
                }

                if (--budget <= 0) {
                    throw new Win32TrapException("Instruction fuel exhausted (possible infinite loop).");
                }
                InstructionsExecuted++;

                StepInstruction(mem);
            }
        } catch (Win32ExitException ex) {
            ExitCode = ex.ExitCode;
            return ex.ExitCode;
        }
    }

    private void StepInstruction(Win32VirtualMemory mem) {
        ulong startRip = _rip;
        byte rex = 0;
        bool has66 = false;
        bool hasF2 = false;
        bool hasF3 = false;
        bool segGs = false;

        // Decode prefixes (legacy + REX)
        while (true) {
            byte b = FetchU8(mem);
            if (b == 0x66) { has66 = true; }
            else if (b == 0xF2) { hasF2 = true; }
            else if (b == 0xF3) { hasF3 = true; }
            else if (b == 0x65) { segGs = true; }
            else if (b == 0x64 || b == 0x26 || b == 0x2E || b == 0x36 || b == 0x3E || b == 0xF0) { /* ignore segment/lock prefix */ }
            else if (b >= 0x40 && b <= 0x4F) {
                rex = b;
            } else {
                // First opcode byte
                bool rexW = (rex & 0x08) != 0;
                int rexR = (rex & 0x04) != 0 ? 8 : 0;
                int rexX = (rex & 0x02) != 0 ? 8 : 0;
                int rexB = (rex & 0x01) != 0 ? 8 : 0;
                int opSize = rexW ? 8 : (has66 ? 2 : 4);

                DispatchPrimary(mem, startRip, b, opSize, rex, rexR, rexX, rexB, has66, hasF2, hasF3, segGs);
                return;
            }
        }
    }

    private void DispatchPrimary(
        Win32VirtualMemory mem,
        ulong startRip,
        byte op,
        int opSize,
        byte rex,
        int rexR,
        int rexX,
        int rexB,
        bool has66,
        bool hasF2,
        bool hasF3,
        bool segGs
    ) {
        switch (op) {
            case 0x90: // NOP / XCHG rAX, r8
                if (rexB != 0) {
                    ulong tmp = _regs[RAX];
                    ulong bVal = _regs[rexB];
                    if (opSize == 8) { _regs[RAX] = bVal; _regs[rexB] = tmp; }
                    else { SetReg(_regs, RAX, bVal, opSize); SetReg(_regs, rexB, tmp, opSize); }
                }
                return;

            case 0xFC: _rflags &= ~FlagDF; return; // CLD
            case 0xFD: _rflags |= FlagDF; return;  // STD

            case 0xCC: throw new Win32TrapException($"Executed INT3 breakpoint at 0x{startRip:X16}.");

            // --- Two-byte escape 0x0F ---
            case 0x0F:
                DispatchSecondary(mem, startRip, opSize, rex, rexR, rexX, rexB, has66, hasF2, hasF3, segGs);
                return;

            // --- PUSH / POP reg ---
            case >= 0x50 and <= 0x57:
                Push64(mem, _regs[(op - 0x50) | rexB]);
                return;
            case >= 0x58 and <= 0x5F:
                _regs[(op - 0x58) | rexB] = Pop64(mem);
                return;

            // --- PUSH imm8 / imm32 ---
            case 0x6A:
                Push64(mem, unchecked((ulong)(long)(sbyte)FetchU8(mem)));
                return;
            case 0x68:
                Push64(mem, unchecked((ulong)(long)unchecked((int)FetchU32(mem))));
                return;

            // --- MOV r8, imm8 ---
            case >= 0xB0 and <= 0xB7:
                SetReg8((op - 0xB0) | rexB, FetchU8(mem), rex != 0);
                return;

            // --- MOV r, imm (16/32/64) ---
            case >= 0xB8 and <= 0xBF: {
                int reg = (op - 0xB8) | rexB;
                if (opSize == 8) {
                    _regs[reg] = FetchU64(mem);
                } else if (opSize == 4) {
                    _regs[reg] = FetchU32(mem);
                } else {
                    SetReg(_regs, reg, FetchU16(mem), 2);
                }
                return;
            }

            // --- MOV r/m, r & r, r/m ---
            case 0x88: { // mov r/m8, r8
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                byte val = GetReg8(regField, rex != 0);
                if (isReg) { SetReg8(rmReg, val, rex != 0); } else { mem.WriteU8(addr, val); }
                return;
            }
            case 0x89: { // mov r/m, r
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong val = GetReg(_regs, regField, opSize);
                if (isReg) { SetReg(_regs, rmReg, val, opSize); } else { WriteMem(mem, addr, val, opSize); }
                return;
            }
            case 0x8A: { // mov r8, r/m8
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                byte val = isReg ? GetReg8(rmReg, rex != 0) : mem.ReadU8(addr);
                SetReg8(regField, val, rex != 0);
                return;
            }
            case 0x8B: { // mov r, r/m
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong val = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                SetReg(_regs, regField, val, opSize);
                return;
            }
            case 0x8D: { // LEA r, m
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out _, out int regField, out _, out ulong addr);
                SetReg(_regs, regField, addr, opSize);
                return;
            }
            case 0xC6: { // mov r/m8, imm8
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out _, out int rmReg, out ulong addr);
                byte imm = FetchU8(mem);
                if (isReg) { SetReg8(rmReg, imm, rex != 0); } else { mem.WriteU8(addr, imm); }
                return;
            }
            case 0xC7: { // mov r/m, imm32 (sign-extended for 64-bit)
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out _, out int rmReg, out ulong addr);
                ulong imm = opSize == 2 ? FetchU16(mem) : unchecked((ulong)(long)unchecked((int)FetchU32(mem)));
                if (isReg) { SetReg(_regs, rmReg, imm, opSize); } else { WriteMem(mem, addr, imm, opSize); }
                return;
            }
            case 0x63: { // MOVSXD r64, r/m32
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                int val = unchecked((int)(isReg ? GetReg(_regs, rmReg, 4) : mem.ReadU32(addr)));
                SetReg(_regs, regField, unchecked((ulong)(long)val), opSize);
                return;
            }
            case 0x86: { // XCHG r/m8, r8
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                byte a = GetReg8(regField, rex != 0);
                byte b = isReg ? GetReg8(rmReg, rex != 0) : mem.ReadU8(addr);
                SetReg8(regField, b, rex != 0);
                if (isReg) { SetReg8(rmReg, a, rex != 0); } else { mem.WriteU8(addr, a); }
                return;
            }
            case 0x87: { // XCHG r/m, r
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong a = GetReg(_regs, regField, opSize);
                ulong b = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                SetReg(_regs, regField, b, opSize);
                if (isReg) { SetReg(_regs, rmReg, a, opSize); } else { WriteMem(mem, addr, a, opSize); }
                return;
            }
            case >= 0x91 and <= 0x97: { // XCHG rAX, r
                int reg = (op - 0x90) | rexB;
                ulong a = GetReg(_regs, RAX, opSize);
                ulong b = GetReg(_regs, reg, opSize);
                SetReg(_regs, RAX, b, opSize);
                SetReg(_regs, reg, a, opSize);
                return;
            }

            // --- CDQE / CWDE / CQO / CDQ ---
            case 0x98:
                if (opSize == 8) { _regs[RAX] = unchecked((ulong)(long)unchecked((int)_regs[RAX])); }
                else if (opSize == 4) { _regs[RAX] = (uint)unchecked((int)(short)_regs[RAX]); }
                else { SetReg(_regs, RAX, unchecked((ushort)(short)(sbyte)_regs[RAX]), 2); }
                return;
            case 0x99:
                if (opSize == 8) { _regs[RDX] = ((long)_regs[RAX] < 0) ? ulong.MaxValue : 0UL; }
                else if (opSize == 4) { _regs[RDX] = (unchecked((int)_regs[RAX]) < 0) ? 0xFFFF_FFFFUL : 0UL; }
                else { SetReg(_regs, RDX, ((short)_regs[RAX] < 0) ? 0xFFFFUL : 0UL, 2); }
                return;

            // --- ALU reg/mem ops (0x00..0x3D) ---
            case 0x00: case 0x08: case 0x10: case 0x18: case 0x20: case 0x28: case 0x30: case 0x38: { // alu r/m8, r8
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                int aluOp = op >> 3;
                ulong dst = isReg ? GetReg8(rmReg, rex != 0) : mem.ReadU8(addr);
                ulong src = GetReg8(regField, rex != 0);
                ulong res = ExecuteAlu(aluOp, dst, src, 1, out bool writeBack);
                if (writeBack) {
                    if (isReg) { SetReg8(rmReg, (byte)res, rex != 0); } else { mem.WriteU8(addr, (byte)res); }
                }
                return;
            }
            case 0x01: case 0x09: case 0x11: case 0x19: case 0x21: case 0x29: case 0x31: case 0x39: { // alu r/m, r
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                int aluOp = op >> 3;
                ulong dst = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                ulong src = GetReg(_regs, regField, opSize);
                ulong res = ExecuteAlu(aluOp, dst, src, opSize, out bool writeBack);
                if (writeBack) {
                    if (isReg) { SetReg(_regs, rmReg, res, opSize); } else { WriteMem(mem, addr, res, opSize); }
                }
                return;
            }
            case 0x02: case 0x0A: case 0x12: case 0x1A: case 0x22: case 0x2A: case 0x32: case 0x3A: { // alu r8, r/m8
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                int aluOp = op >> 3;
                ulong dst = GetReg8(regField, rex != 0);
                ulong src = isReg ? GetReg8(rmReg, rex != 0) : mem.ReadU8(addr);
                ulong res = ExecuteAlu(aluOp, dst, src, 1, out bool writeBack);
                if (writeBack) { SetReg8(regField, (byte)res, rex != 0); }
                return;
            }
            case 0x03: case 0x0B: case 0x13: case 0x1B: case 0x23: case 0x2B: case 0x33: case 0x3B: { // alu r, r/m
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                int aluOp = op >> 3;
                ulong dst = GetReg(_regs, regField, opSize);
                ulong src = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                ulong res = ExecuteAlu(aluOp, dst, src, opSize, out bool writeBack);
                if (writeBack) { SetReg(_regs, regField, res, opSize); }
                return;
            }
            case 0x04: case 0x0C: case 0x14: case 0x1C: case 0x24: case 0x2C: case 0x34: case 0x3C: { // alu al, imm8
                int aluOp = op >> 3;
                ulong res = ExecuteAlu(aluOp, GetReg8(RAX, false), FetchU8(mem), 1, out bool writeBack);
                if (writeBack) { SetReg8(RAX, (byte)res, false); }
                return;
            }
            case 0x05: case 0x0D: case 0x15: case 0x1D: case 0x25: case 0x2D: case 0x35: case 0x3D: { // alu rAX, imm
                int aluOp = op >> 3;
                ulong imm = opSize == 2 ? FetchU16(mem) : unchecked((ulong)(long)unchecked((int)FetchU32(mem)));
                ulong res = ExecuteAlu(aluOp, GetReg(_regs, RAX, opSize), imm, opSize, out bool writeBack);
                if (writeBack) { SetReg(_regs, RAX, res, opSize); }
                return;
            }

            // --- Group 1 ALU imm ---
            case 0x80: case 0x82: { // alu r/m8, imm8
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int subOp, out int rmReg, out ulong addr);
                ulong dst = isReg ? GetReg8(rmReg, rex != 0) : mem.ReadU8(addr);
                byte imm = FetchU8(mem);
                ulong res = ExecuteAlu(subOp & 7, dst, imm, 1, out bool writeBack);
                if (writeBack) {
                    if (isReg) { SetReg8(rmReg, (byte)res, rex != 0); } else { mem.WriteU8(addr, (byte)res); }
                }
                return;
            }
            case 0x81: { // alu r/m, imm16/32
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int subOp, out int rmReg, out ulong addr);
                ulong dst = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                ulong imm = opSize == 2 ? FetchU16(mem) : unchecked((ulong)(long)unchecked((int)FetchU32(mem)));
                ulong res = ExecuteAlu(subOp & 7, dst, imm, opSize, out bool writeBack);
                if (writeBack) {
                    if (isReg) { SetReg(_regs, rmReg, res, opSize); } else { WriteMem(mem, addr, res, opSize); }
                }
                return;
            }
            case 0x83: { // alu r/m, sign-ext imm8
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int subOp, out int rmReg, out ulong addr);
                ulong dst = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                ulong imm = unchecked((ulong)(long)(sbyte)FetchU8(mem));
                ulong res = ExecuteAlu(subOp & 7, dst, imm, opSize, out bool writeBack);
                if (writeBack) {
                    if (isReg) { SetReg(_regs, rmReg, res, opSize); } else { WriteMem(mem, addr, res, opSize); }
                }
                return;
            }

            // --- TEST ---
            case 0x84: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong a = isReg ? GetReg8(rmReg, rex != 0) : mem.ReadU8(addr);
                ulong b = GetReg8(regField, rex != 0);
                UpdateLogicFlags(a & b, 1);
                return;
            }
            case 0x85: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong a = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                ulong b = GetReg(_regs, regField, opSize);
                UpdateLogicFlags(a & b, opSize);
                return;
            }
            case 0xA8:
                UpdateLogicFlags((ulong)(GetReg8(RAX, false) & FetchU8(mem)), 1);
                return;
            case 0xA9: {
                ulong imm = opSize == 2 ? FetchU16(mem) : unchecked((ulong)(long)unchecked((int)FetchU32(mem)));
                UpdateLogicFlags(GetReg(_regs, RAX, opSize) & imm, opSize);
                return;
            }

            // --- Shifts (Group 2) ---
            case 0xC0: case 0xC1: case 0xD0: case 0xD1: case 0xD2: case 0xD3: {
                bool isByte = (op & 1) == 0;
                int sz = isByte ? 1 : opSize;
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int subOp, out int rmReg, out ulong addr);
                int count = op switch {
                    0xC0 or 0xC1 => FetchU8(mem),
                    0xD0 or 0xD1 => 1,
                    _ => (int)(_regs[RCX] & 0xFF),
                };
                ulong dst = isReg ? (isByte ? GetReg8(rmReg, rex != 0) : GetReg(_regs, rmReg, sz)) : ReadMem(mem, addr, sz);
                ulong res = ExecuteShift(subOp & 7, dst, count, sz);
                if (isReg) {
                    if (isByte) { SetReg8(rmReg, (byte)res, rex != 0); } else { SetReg(_regs, rmReg, res, sz); }
                } else {
                    WriteMem(mem, addr, res, sz);
                }
                return;
            }

            // --- IMUL imm ---
            case 0x69: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong src = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                long imm = opSize == 2 ? (short)FetchU16(mem) : unchecked((int)FetchU32(mem));
                SetReg(_regs, regField, unchecked((ulong)(SignExtend(src, opSize) * imm)), opSize);
                return;
            }
            case 0x6B: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong src = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                long imm = (sbyte)FetchU8(mem);
                SetReg(_regs, regField, unchecked((ulong)(SignExtend(src, opSize) * imm)), opSize);
                return;
            }

            // --- Group 3 (TEST/NOT/NEG/MUL/IMUL/DIV/IDIV) ---
            case 0xF6: case 0xF7: {
                bool isByte = op == 0xF6;
                int sz = isByte ? 1 : opSize;
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int subOp, out int rmReg, out ulong addr);
                ulong val = isReg ? (isByte ? GetReg8(rmReg, rex != 0) : GetReg(_regs, rmReg, sz)) : ReadMem(mem, addr, sz);
                switch (subOp & 7) {
                    case 0: // TEST imm
                    case 1: {
                        ulong imm = isByte ? FetchU8(mem) : (sz == 2 ? FetchU16(mem) : unchecked((ulong)(long)unchecked((int)FetchU32(mem))));
                        UpdateLogicFlags(val & imm, sz);
                        return;
                    }
                    case 2: // NOT
                        val = ~val;
                        if (isReg) { if (isByte) SetReg8(rmReg, (byte)val, rex != 0); else SetReg(_regs, rmReg, val, sz); }
                        else { WriteMem(mem, addr, val, sz); }
                        return;
                    case 3: // NEG
                        val = ExecuteAlu(5, 0, val, sz, out _); // SUB 0, val
                        if (isReg) { if (isByte) SetReg8(rmReg, (byte)val, rex != 0); else SetReg(_regs, rmReg, val, sz); }
                        else { WriteMem(mem, addr, val, sz); }
                        return;
                    case 4: // MUL
                        ExecuteMul(val, sz, signed: false);
                        return;
                    case 5: // IMUL (1-operand)
                        ExecuteMul(val, sz, signed: true);
                        return;
                    case 6: // DIV
                        ExecuteDiv(val, sz, signed: false);
                        return;
                    case 7: // IDIV
                        ExecuteDiv(val, sz, signed: true);
                        return;
                }
                return;
            }

            // --- Group 4/5 (INC/DEC/CALL/JMP/PUSH indirect) ---
            case 0xFE: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int subOp, out int rmReg, out ulong addr);
                byte val = isReg ? GetReg8(rmReg, rex != 0) : mem.ReadU8(addr);
                ulong oldCf = _rflags & FlagCF;
                val = subOp switch {
                    0 => (byte)ExecuteAlu(0, val, 1, 1, out _),
                    1 => (byte)ExecuteAlu(5, val, 1, 1, out _),
                    _ => throw new Win32TrapException($"Unsupported 0xFE /{subOp} at 0x{startRip:X16}."),
                };
                _rflags = (_rflags & ~FlagCF) | oldCf;
                if (isReg) { SetReg8(rmReg, val, rex != 0); } else { mem.WriteU8(addr, val); }
                return;
            }
            case 0xFF: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int subOp, out int rmReg, out ulong addr);
                switch (subOp & 7) {
                    case 0: // INC
                    case 1: { // DEC
                        ulong val = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                        ulong oldCf = _rflags & FlagCF;
                        val = (subOp & 7) == 0 ? ExecuteAlu(0, val, 1, opSize, out _) : ExecuteAlu(5, val, 1, opSize, out _);
                        _rflags = (_rflags & ~FlagCF) | oldCf;
                        if (isReg) { SetReg(_regs, rmReg, val, opSize); } else { WriteMem(mem, addr, val, opSize); }
                        return;
                    }
                    case 2: { // CALL r/m64
                        ulong target = isReg ? _regs[rmReg] : mem.ReadU64(addr);
                        Push64(mem, _rip);
                        _rip = target;
                        return;
                    }
                    case 4: { // JMP r/m64
                        ulong target = isReg ? _regs[rmReg] : mem.ReadU64(addr);
                        _rip = target;
                        return;
                    }
                    case 6: { // PUSH r/m64
                        ulong val = isReg ? _regs[rmReg] : mem.ReadU64(addr);
                        Push64(mem, val);
                        return;
                    }
                    default:
                        throw new Win32TrapException($"Unsupported 0xFF /{subOp} at 0x{startRip:X16}.");
                }
            }

            // --- Control Flow ---
            case 0xE8: { // CALL rel32
                int rel = unchecked((int)FetchU32(mem));
                Push64(mem, _rip);
                _rip = unchecked(_rip + (ulong)(long)rel);
                return;
            }
            case 0xE9: { // JMP rel32
                int rel = unchecked((int)FetchU32(mem));
                _rip = unchecked(_rip + (ulong)(long)rel);
                return;
            }
            case 0xEB: { // JMP rel8
                sbyte rel = (sbyte)FetchU8(mem);
                _rip = unchecked(_rip + (ulong)(long)rel);
                return;
            }
            case >= 0x70 and <= 0x7F: { // Jcc rel8
                sbyte rel = (sbyte)FetchU8(mem);
                if (EvalCondition(op & 0x0F)) {
                    _rip = unchecked(_rip + (ulong)(long)rel);
                }
                return;
            }
            case 0xC3: // RET
                _rip = Pop64(mem);
                return;
            case 0xC2: { // RET imm16
                ushort popBytes = FetchU16(mem);
                _rip = Pop64(mem);
                _regs[RSP] += popBytes;
                return;
            }

            // --- String Ops (REP MOVS / STOS) ---
            case 0xA4: // MOVSB
                ExecRepMovs(mem, 1, hasF3);
                return;
            case 0xA5: // MOVSD / MOVSQ
                ExecRepMovs(mem, opSize == 8 ? 8 : (has66 ? 2 : 4), hasF3);
                return;
            case 0xAA: // STOSB
                ExecRepStos(mem, 1, hasF3);
                return;
            case 0xAB: // STOSD / STOSQ
                ExecRepStos(mem, opSize == 8 ? 8 : (has66 ? 2 : 4), hasF3);
                return;

            default:
                throw new Win32TrapException($"Unsupported x86-64 opcode 0x{op:X2} at 0x{startRip:X16}.");
        }
    }

    private void DispatchSecondary(
        Win32VirtualMemory mem,
        ulong startRip,
        int opSize,
        byte rex,
        int rexR,
        int rexX,
        int rexB,
        bool has66,
        bool hasF2,
        bool hasF3,
        bool segGs
    ) {
        byte op2 = FetchU8(mem);
        switch (op2) {
            case 0x0B: throw new Win32TrapException($"Executed UD2 at 0x{startRip:X16}.");

            case 0x1F: { // Multi-byte NOP
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out _, out _, out _, out _);
                return;
            }

            // Jcc rel32
            case >= 0x80 and <= 0x8F: {
                int rel = unchecked((int)FetchU32(mem));
                if (EvalCondition(op2 & 0x0F)) {
                    _rip = unchecked(_rip + (ulong)(long)rel);
                }
                return;
            }

            // CMOVcc r, r/m
            case >= 0x40 and <= 0x4F: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong src = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                if (EvalCondition(op2 & 0x0F)) {
                    SetReg(_regs, regField, src, opSize);
                }
                return;
            }

            // SETcc r/m8
            case >= 0x90 and <= 0x9F: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out _, out int rmReg, out ulong addr);
                byte val = EvalCondition(op2 & 0x0F) ? (byte)1 : (byte)0;
                if (isReg) { SetReg8(rmReg, val, rex != 0); } else { mem.WriteU8(addr, val); }
                return;
            }

            // MOVZX r, r/m8 | r/m16
            case 0xB6: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong val = isReg ? GetReg8(rmReg, rex != 0) : mem.ReadU8(addr);
                SetReg(_regs, regField, val, opSize);
                return;
            }
            case 0xB7: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong val = isReg ? GetReg(_regs, rmReg, 2) : mem.ReadU16(addr);
                SetReg(_regs, regField, val, opSize);
                return;
            }

            // MOVSX r, r/m8 | r/m16
            case 0xBE: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                sbyte val = unchecked((sbyte)(isReg ? GetReg8(rmReg, rex != 0) : mem.ReadU8(addr)));
                SetReg(_regs, regField, unchecked((ulong)(long)val), opSize);
                return;
            }
            case 0xBF: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                short val = unchecked((short)(isReg ? GetReg(_regs, rmReg, 2) : mem.ReadU16(addr)));
                SetReg(_regs, regField, unchecked((ulong)(long)val), opSize);
                return;
            }

            // IMUL r, r/m
            case 0xAF: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                long a = SignExtend(GetReg(_regs, regField, opSize), opSize);
                long b = SignExtend(isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize), opSize);
                SetReg(_regs, regField, unchecked((ulong)(a * b)), opSize);
                return;
            }

            // BT / BTS / BTR
            case 0xA3: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                int bit = (int)(GetReg(_regs, regField, opSize) & (opSize == 8 ? 63UL : 31UL));
                ulong val = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                SetFlag(FlagCF, ((val >> bit) & 1UL) != 0);
                return;
            }
            case 0xBA: {
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int subOp, out int rmReg, out ulong addr);
                int bit = FetchU8(mem) & (opSize == 8 ? 63 : 31);
                ulong val = isReg ? GetReg(_regs, rmReg, opSize) : ReadMem(mem, addr, opSize);
                SetFlag(FlagCF, ((val >> bit) & 1UL) != 0);
                if (subOp == 5) { val |= 1UL << bit; }
                else if (subOp == 6) { val &= ~(1UL << bit); }
                else if (subOp == 7) { val ^= 1UL << bit; }
                if (subOp >= 5) {
                    if (isReg) { SetReg(_regs, rmReg, val, opSize); } else { WriteMem(mem, addr, val, opSize); }
                }
                return;
            }

            // Basic SSE moves/zeroing emitted by rustc/clang for stack zeroing & struct copies
            case 0x10: // MOVUPS/MOVDQU xmm, xmm/m128
            case 0x28: // MOVAPS xmm, xmm/m128
            case 0x6F: { // MOVDQA/MOVDQU xmm, xmm/m128
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (isReg) {
                    _xmmLo[regField] = _xmmLo[rmReg];
                    _xmmHi[regField] = _xmmHi[rmReg];
                } else if (hasF3 && op2 == 0x10) {
                    _xmmLo[regField] = mem.ReadU32(addr);
                    _xmmHi[regField] = 0;
                } else if (hasF2 && op2 == 0x10) {
                    _xmmLo[regField] = mem.ReadU64(addr);
                    _xmmHi[regField] = 0;
                } else {
                    _xmmLo[regField] = mem.ReadU64(addr);
                    _xmmHi[regField] = mem.ReadU64(addr + 8);
                }
                return;
            }
            case 0x11: // MOVUPS/MOVDQU m128/xmm, xmm
            case 0x29: // MOVAPS m128/xmm, xmm
            case 0x7F: { // MOVDQA/MOVDQU m128/xmm, xmm
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (isReg) {
                    _xmmLo[rmReg] = _xmmLo[regField];
                    _xmmHi[rmReg] = _xmmHi[regField];
                } else if (hasF3 && op2 == 0x11) {
                    mem.WriteU32(addr, unchecked((uint)_xmmLo[regField]));
                } else if (hasF2 && op2 == 0x11) {
                    mem.WriteU64(addr, _xmmLo[regField]);
                } else {
                    mem.WriteU64(addr, _xmmLo[regField]);
                    mem.WriteU64(addr + 8, _xmmHi[regField]);
                }
                return;
            }
            case 0x57: // XORPS
            case 0xEF: { // PXOR
                DecodeModRm(mem, rexR, rexX, rexB, segGs, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (isReg) {
                    _xmmLo[regField] ^= _xmmLo[rmReg];
                    _xmmHi[regField] ^= _xmmHi[rmReg];
                } else {
                    _xmmLo[regField] ^= mem.ReadU64(addr);
                    _xmmHi[regField] ^= mem.ReadU64(addr + 8);
                }
                return;
            }

            // RDTSC (deterministic counter)
            case 0x31:
                _regs[RAX] = (ulong)InstructionsExecuted & 0xFFFF_FFFFUL;
                _regs[RDX] = (ulong)InstructionsExecuted >> 32;
                return;

            // Endbr64 / CPUID no-op
            case 0xA2:
                _regs[RAX] = 0; _regs[RBX] = 0; _regs[RCX] = 0; _regs[RDX] = 0;
                return;

            default:
                throw new Win32TrapException($"Unsupported x86-64 opcode 0x0F 0x{op2:X2} at 0x{startRip:X16}.");
        }
    }

    private void ExecRepMovs(Win32VirtualMemory mem, int width, bool repeat) {
        ulong step = (_rflags & FlagDF) != 0 ? unchecked((ulong)(-width)) : (ulong)width;
        ulong count = repeat ? _regs[RCX] : 1UL;
        while (count > 0) {
            ulong val = ReadMem(mem, _regs[RSI], width);
            WriteMem(mem, _regs[RDI], val, width);
            _regs[RSI] = unchecked(_regs[RSI] + step);
            _regs[RDI] = unchecked(_regs[RDI] + step);
            count--;
        }
        if (repeat) {
            _regs[RCX] = 0;
        }
    }

    private void ExecRepStos(Win32VirtualMemory mem, int width, bool repeat) {
        ulong step = (_rflags & FlagDF) != 0 ? unchecked((ulong)(-width)) : (ulong)width;
        ulong val = GetReg(_regs, RAX, width);
        ulong count = repeat ? _regs[RCX] : 1UL;
        while (count > 0) {
            WriteMem(mem, _regs[RDI], val, width);
            _regs[RDI] = unchecked(_regs[RDI] + step);
            count--;
        }
        if (repeat) {
            _regs[RCX] = 0;
        }
    }

    private ulong ExecuteAlu(int aluOp, ulong dst, ulong src, int size, out bool writeBack) {
        writeBack = aluOp != 7; // CMP does not write back
        ulong mask = MaskForSize(size);
        dst &= mask;
        src &= mask;
        ulong cfIn = (_rflags & FlagCF) != 0 ? 1UL : 0UL;

        switch (aluOp) {
            case 0: { // ADD
                ulong res = (dst + src) & mask;
                UpdateAddFlags(dst, src, res, size, false);
                return res;
            }
            case 1: { // OR
                ulong res = (dst | src) & mask;
                UpdateLogicFlags(res, size);
                return res;
            }
            case 2: { // ADC
                ulong res = (dst + src + cfIn) & mask;
                UpdateAddFlags(dst, src, res, size, cfIn != 0);
                return res;
            }
            case 3: { // SBB
                ulong res = unchecked(dst - src - cfIn) & mask;
                UpdateSubFlags(dst, src, res, size, cfIn != 0);
                return res;
            }
            case 4: { // AND
                ulong res = (dst & src) & mask;
                UpdateLogicFlags(res, size);
                return res;
            }
            case 5: // SUB
            case 7: { // CMP
                ulong res = unchecked(dst - src) & mask;
                UpdateSubFlags(dst, src, res, size, false);
                return res;
            }
            case 6: { // XOR
                ulong res = (dst ^ src) & mask;
                UpdateLogicFlags(res, size);
                return res;
            }
            default:
                return dst;
        }
    }

    private ulong ExecuteShift(int subOp, ulong dst, int rawCount, int size) {
        int bits = size * 8;
        int count = rawCount & (size == 8 ? 63 : 31);
        if (count == 0) {
            return dst & MaskForSize(size);
        }
        ulong mask = MaskForSize(size);
        dst &= mask;
        ulong res;
        switch (subOp) {
            case 0: // ROL
                res = ((dst << count) | (dst >> (bits - count))) & mask;
                SetFlag(FlagCF, (res & 1UL) != 0);
                return res;
            case 1: // ROR
                res = ((dst >> count) | (dst << (bits - count))) & mask;
                SetFlag(FlagCF, ((res >> (bits - 1)) & 1UL) != 0);
                return res;
            case 4: // SHL
            case 6:
                res = (dst << count) & mask;
                SetFlag(FlagCF, ((dst >> (bits - count)) & 1UL) != 0);
                UpdateSzpFlags(res, size);
                return res;
            case 5: // SHR
                res = (dst >> count) & mask;
                SetFlag(FlagCF, ((dst >> (count - 1)) & 1UL) != 0);
                UpdateSzpFlags(res, size);
                return res;
            case 7: { // SAR
                long sVal = SignExtend(dst, size);
                res = unchecked((ulong)(sVal >> count)) & mask;
                SetFlag(FlagCF, (((ulong)sVal >> (count - 1)) & 1UL) != 0);
                UpdateSzpFlags(res, size);
                return res;
            }
            default:
                throw new Win32TrapException($"Unsupported shift sub-opcode {subOp}.");
        }
    }

    private void ExecuteMul(ulong operand, int size, bool signed) {
        if (size == 1) {
            if (signed) {
                int r = (sbyte)_regs[RAX] * (sbyte)operand;
                SetReg(_regs, RAX, unchecked((ushort)r), 2);
            } else {
                uint r = (uint)((byte)_regs[RAX] * (byte)operand);
                SetReg(_regs, RAX, r, 2);
            }
        } else if (size == 2) {
            if (signed) {
                int r = (short)_regs[RAX] * (short)operand;
                SetReg(_regs, RAX, unchecked((ushort)r), 2);
                SetReg(_regs, RDX, unchecked((ushort)(r >> 16)), 2);
            } else {
                uint r = (uint)((ushort)_regs[RAX] * (ushort)operand);
                SetReg(_regs, RAX, r & 0xFFFFu, 2);
                SetReg(_regs, RDX, r >> 16, 2);
            }
        } else if (size == 4) {
            if (signed) {
                long r = (long)unchecked((int)_regs[RAX]) * unchecked((int)operand);
                _regs[RAX] = unchecked((uint)r);
                _regs[RDX] = unchecked((uint)(r >> 32));
            } else {
                ulong r = (uint)_regs[RAX] * (uint)operand;
                _regs[RAX] = r & 0xFFFF_FFFFUL;
                _regs[RDX] = r >> 32;
            }
        } else {
            // 64x64 -> 128-bit product (low in RAX, high in RDX)
            if (signed) {
                long a = unchecked((long)_regs[RAX]);
                long b = unchecked((long)operand);
                ulong lo = unchecked((ulong)(a * b));
                ulong hi = MulHighU64(_regs[RAX], operand);
                if (a < 0) { hi -= operand; }
                if (b < 0) { hi -= _regs[RAX]; }
                _regs[RAX] = lo;
                _regs[RDX] = hi;
            } else {
                _regs[RDX] = MulHighU64(_regs[RAX], operand);
                _regs[RAX] = unchecked(_regs[RAX] * operand);
            }
        }
    }

    private static ulong MulHighU64(ulong a, ulong b) {
        ulong aLo = a & 0xFFFF_FFFFUL;
        ulong aHi = a >> 32;
        ulong bLo = b & 0xFFFF_FFFFUL;
        ulong bHi = b >> 32;
        ulong p0 = aLo * bLo;
        ulong p1 = aLo * bHi;
        ulong p2 = aHi * bLo;
        ulong p3 = aHi * bHi;
        ulong mid = (p0 >> 32) + (p1 & 0xFFFF_FFFFUL) + (p2 & 0xFFFF_FFFFUL);
        return p3 + (p1 >> 32) + (p2 >> 32) + (mid >> 32);
    }

    private void ExecuteDiv(ulong divisor, int size, bool signed) {
        if ((divisor & MaskForSize(size)) == 0) {
            throw new Win32TrapException("Integer divide by zero in Win32 process.");
        }
        if (size <= 4) {
            if (signed) {
                long num = ((long)(uint)_regs[RDX] << 32) | (uint)_regs[RAX];
                int d = unchecked((int)divisor);
                SetReg(_regs, RAX, unchecked((ulong)(long)(int)(num / d)), size);
                SetReg(_regs, RDX, unchecked((ulong)(long)(int)(num % d)), size);
            } else {
                ulong num = (_regs[RDX] << 32) | (uint)_regs[RAX];
                uint d = (uint)divisor;
                SetReg(_regs, RAX, (uint)(num / d), size);
                SetReg(_regs, RDX, (uint)(num % d), size);
            }
        } else {
            // Fast 64-bit path when RDX is 0 (or sign extension of RAX)
            if (signed) {
                long num = unchecked((long)_regs[RAX]);
                long d = unchecked((long)divisor);
                _regs[RAX] = unchecked((ulong)(num / d));
                _regs[RDX] = unchecked((ulong)(num % d));
            } else if (_regs[RDX] == 0) {
                ulong num = _regs[RAX];
                _regs[RAX] = num / divisor;
                _regs[RDX] = num % divisor;
            } else {
                throw new Win32TrapException("128-bit unsigned division not supported yet.");
            }
        }
    }

    private void DecodeModRm(
        Win32VirtualMemory mem,
        int rexR,
        int rexX,
        int rexB,
        bool segGs,
        out bool isReg,
        out int regField,
        out int rmReg,
        out ulong addr
    ) {
        byte modrm = FetchU8(mem);
        int mod = (modrm >> 6) & 3;
        regField = ((modrm >> 3) & 7) | rexR;
        int rm = modrm & 7;
        rmReg = rm | rexB;

        if (mod == 3) {
            isReg = true;
            addr = 0;
            return;
        }

        isReg = false;
        if (rm == 4) { // SIB byte
            byte sib = FetchU8(mem);
            int scale = 1 << ((sib >> 6) & 3);
            int index = ((sib >> 3) & 7) | rexX;
            int baseRaw = sib & 7;
            int baseReg = baseRaw | rexB;

            ulong baseVal;
            if (baseRaw == 5 && mod == 0) {
                baseVal = unchecked((ulong)(long)unchecked((int)FetchU32(mem)));
            } else {
                baseVal = _regs[baseReg];
            }

            ulong idxVal = index == 4 ? 0UL : unchecked(_regs[index] * (ulong)scale);
            addr = unchecked(baseVal + idxVal);
        } else if (rm == 5 && mod == 0) { // RIP-relative
            int disp32 = unchecked((int)FetchU32(mem));
            addr = unchecked(_rip + (ulong)(long)disp32);
            if (segGs) {
                addr = unchecked(Win32VirtualMemory.TebBase + (uint)disp32);
            }
            return;
        } else {
            addr = _regs[rmReg];
        }

        if (mod == 1) {
            sbyte disp8 = (sbyte)FetchU8(mem);
            addr = unchecked(addr + (ulong)(long)disp8);
        } else if (mod == 2) {
            int disp32 = unchecked((int)FetchU32(mem));
            addr = unchecked(addr + (ulong)(long)disp32);
        }

        if (segGs) {
            addr = unchecked(Win32VirtualMemory.TebBase + (addr & 0xFFFu));
        }
    }

    private bool EvalCondition(int cc) {
        bool cf = (_rflags & FlagCF) != 0;
        bool pf = (_rflags & FlagPF) != 0;
        bool zf = (_rflags & FlagZF) != 0;
        bool sf = (_rflags & FlagSF) != 0;
        bool of = (_rflags & FlagOF) != 0;
        return cc switch {
            0x0 => of,
            0x1 => !of,
            0x2 => cf,
            0x3 => !cf,
            0x4 => zf,
            0x5 => !zf,
            0x6 => cf || zf,
            0x7 => !cf && !zf,
            0x8 => sf,
            0x9 => !sf,
            0xA => pf,
            0xB => !pf,
            0xC => sf != of,
            0xD => sf == of,
            0xE => zf || (sf != of),
            0xF => !zf && (sf == of),
            _ => false,
        };
    }

    private void UpdateAddFlags(ulong a, ulong b, ulong res, int size, bool carryIn) {
        ulong signBit = 1UL << (size * 8 - 1);
        ulong mask = MaskForSize(size);
        bool cf = carryIn ? (res <= a) : (res < a);
        bool of = (((a ^ res) & (b ^ res)) & signBit) != 0;
        SetFlag(FlagCF, cf);
        SetFlag(FlagOF, of);
        UpdateSzpFlags(res & mask, size);
    }

    private void UpdateSubFlags(ulong a, ulong b, ulong res, int size, bool borrowIn) {
        ulong signBit = 1UL << (size * 8 - 1);
        ulong mask = MaskForSize(size);
        bool cf = borrowIn ? (a <= b) : (a < b);
        bool of = (((a ^ b) & (a ^ res)) & signBit) != 0;
        SetFlag(FlagCF, cf);
        SetFlag(FlagOF, of);
        UpdateSzpFlags(res & mask, size);
    }

    private void UpdateLogicFlags(ulong res, int size) {
        SetFlag(FlagCF, false);
        SetFlag(FlagOF, false);
        UpdateSzpFlags(res & MaskForSize(size), size);
    }

    private void UpdateSzpFlags(ulong res, int size) {
        ulong signBit = 1UL << (size * 8 - 1);
        SetFlag(FlagZF, res == 0);
        SetFlag(FlagSF, (res & signBit) != 0);
        byte low = (byte)res;
        int parity = 1;
        for (int i = 0; i < 8; i++) {
            parity ^= (low >> i) & 1;
        }
        SetFlag(FlagPF, parity != 0);
    }

    private void SetFlag(ulong bit, bool value) {
        if (value) { _rflags |= bit; } else { _rflags &= ~bit; }
    }

    private byte FetchU8(Win32VirtualMemory mem) {
        byte v = mem.ReadU8(_rip);
        _rip++;
        return v;
    }

    private ushort FetchU16(Win32VirtualMemory mem) {
        ushort v = mem.ReadU16(_rip);
        _rip += 2;
        return v;
    }

    private uint FetchU32(Win32VirtualMemory mem) {
        uint v = mem.ReadU32(_rip);
        _rip += 4;
        return v;
    }

    private ulong FetchU64(Win32VirtualMemory mem) {
        ulong v = mem.ReadU64(_rip);
        _rip += 8;
        return v;
    }

    private void Push64(Win32VirtualMemory mem, ulong value) {
        _regs[RSP] -= 8;
        mem.WriteU64(_regs[RSP], value);
    }

    private ulong Pop64(Win32VirtualMemory mem) {
        ulong val = mem.ReadU64(_regs[RSP]);
        _regs[RSP] += 8;
        return val;
    }

    private static ulong ReadMem(Win32VirtualMemory mem, ulong addr, int size) => size switch {
        1 => mem.ReadU8(addr),
        2 => mem.ReadU16(addr),
        4 => mem.ReadU32(addr),
        _ => mem.ReadU64(addr),
    };

    private static void WriteMem(Win32VirtualMemory mem, ulong addr, ulong val, int size) {
        if (size == 1) { mem.WriteU8(addr, (byte)val); }
        else if (size == 2) { mem.WriteU16(addr, (ushort)val); }
        else if (size == 4) { mem.WriteU32(addr, unchecked((uint)val)); }
        else { mem.WriteU64(addr, val); }
    }

    private static ulong GetReg(ulong[] regs, int idx, int size) => regs[idx] & MaskForSize(size);

    private static void SetReg(ulong[] regs, int idx, ulong val, int size) {
        if (size == 8) { regs[idx] = val; }
        else if (size == 4) { regs[idx] = val & 0xFFFF_FFFFUL; } // 32-bit write zero-extends to 64-bit
        else if (size == 2) { regs[idx] = (regs[idx] & ~0xFFFFUL) | (val & 0xFFFFUL); }
        else { regs[idx] = (regs[idx] & ~0xFFUL) | (val & 0xFFUL); }
    }

    private byte GetReg8(int idx, bool hasRex) {
        if (!hasRex && idx >= 4 && idx <= 7) {
            return (byte)(_regs[idx - 4] >> 8); // AH/CH/DH/BH
        }
        return (byte)_regs[idx];
    }

    private void SetReg8(int idx, byte val, bool hasRex) {
        if (!hasRex && idx >= 4 && idx <= 7) {
            int r = idx - 4;
            _regs[r] = (_regs[r] & ~0xFF00UL) | ((ulong)val << 8);
            return;
        }
        _regs[idx] = (_regs[idx] & ~0xFFUL) | val;
    }

    private static ulong MaskForSize(int size) => size switch {
        1 => 0xFFUL,
        2 => 0xFFFFUL,
        4 => 0xFFFF_FFFFUL,
        _ => ulong.MaxValue,
    };

    private static long SignExtend(ulong val, int size) => size switch {
        1 => (sbyte)val,
        2 => (short)val,
        4 => unchecked((int)val),
        _ => unchecked((long)val),
    };
}
