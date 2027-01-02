#nullable enable
using System;

namespace yggdrasilKernel.OS.Execution.X64;

public sealed partial class X64CpuEmulator {
    private bool TryDispatchSse(X64VirtualMemory mem, byte op2, in DecodedPrefixes p) {
        switch (op2) {
            case 0x10:
            case 0x28:
            case 0x6F: {
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (isReg) {
                    if (p.HasF3 && op2 == 0x10) {
                        _xmmLo[regField] = (_xmmLo[regField] & 0xFFFF_FFFF_0000_0000UL) | (_xmmLo[rmReg] & 0xFFFF_FFFFUL);
                    } else if (p.HasF2 && op2 == 0x10) {
                        _xmmLo[regField] = _xmmLo[rmReg];
                    } else {
                        _xmmLo[regField] = _xmmLo[rmReg];
                        _xmmHi[regField] = _xmmHi[rmReg];
                    }
                } else if (p.HasF3 && op2 == 0x10) {
                    _xmmLo[regField] = mem.ReadU32(addr);
                    _xmmHi[regField] = 0;
                } else if (p.HasF2 && op2 == 0x10) {
                    _xmmLo[regField] = mem.ReadU64(addr);
                    _xmmHi[regField] = 0;
                } else {
                    _xmmLo[regField] = mem.ReadU64(addr);
                    _xmmHi[regField] = mem.ReadU64(addr + 8);
                }
                return true;
            }
            case 0x11:
            case 0x29:
            case 0x7F: {
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (isReg) {
                    if (p.HasF3 && op2 == 0x11) {
                        _xmmLo[rmReg] = (_xmmLo[rmReg] & 0xFFFF_FFFF_0000_0000UL) | (_xmmLo[regField] & 0xFFFF_FFFFUL);
                    } else if (p.HasF2 && op2 == 0x11) {
                        _xmmLo[rmReg] = _xmmLo[regField];
                    } else {
                        _xmmLo[rmReg] = _xmmLo[regField];
                        _xmmHi[rmReg] = _xmmHi[regField];
                    }
                } else if (p.HasF3 && op2 == 0x11) {
                    mem.WriteU32(addr, unchecked((uint)_xmmLo[regField]));
                } else if (p.HasF2 && op2 == 0x11) {
                    mem.WriteU64(addr, _xmmLo[regField]);
                } else {
                    mem.WriteU64(addr, _xmmLo[regField]);
                    mem.WriteU64(addr + 8, _xmmHi[regField]);
                }
                return true;
            }
            case 0x6E: { // MOVD / MOVQ xmm, r/m
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                _xmmLo[regField] = p.OpSize == 8
                    ? (isReg ? _regs[rmReg] : mem.ReadU64(addr))
                    : (isReg ? (uint)_regs[rmReg] : mem.ReadU32(addr));
                _xmmHi[regField] = 0;
                return true;
            }
            case 0x7E: { // MOVD/MOVQ r/m, xmm OR MOVQ xmm, xmm/m64 (F3)
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (p.HasF3) {
                    _xmmLo[regField] = isReg ? _xmmLo[rmReg] : mem.ReadU64(addr);
                    _xmmHi[regField] = 0;
                } else if (p.OpSize == 8) {
                    if (isReg) { _regs[rmReg] = _xmmLo[regField]; } else { mem.WriteU64(addr, _xmmLo[regField]); }
                } else {
                    uint lo = unchecked((uint)_xmmLo[regField]);
                    if (isReg) { _regs[rmReg] = lo; } else { mem.WriteU32(addr, lo); }
                }
                return true;
            }
            case 0xD6: { // MOVQ xmm/m64, xmm
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (isReg) {
                    _xmmLo[rmReg] = _xmmLo[regField];
                    _xmmHi[rmReg] = 0;
                } else {
                    mem.WriteU64(addr, _xmmLo[regField]);
                }
                return true;
            }

            // --- SSE/SSE2 Bitwise ---
            case 0x57: // XORPS / XORPD
            case 0xEF: { // PXOR
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (isReg) {
                    _xmmLo[regField] ^= _xmmLo[rmReg];
                    _xmmHi[regField] ^= _xmmHi[rmReg];
                } else {
                    _xmmLo[regField] ^= mem.ReadU64(addr);
                    _xmmHi[regField] ^= mem.ReadU64(addr + 8);
                }
                return true;
            }
            case 0xEB: { // POR
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (isReg) {
                    _xmmLo[regField] |= _xmmLo[rmReg];
                    _xmmHi[regField] |= _xmmHi[rmReg];
                } else {
                    _xmmLo[regField] |= mem.ReadU64(addr);
                    _xmmHi[regField] |= mem.ReadU64(addr + 8);
                }
                return true;
            }
            case 0xDB: { // PAND
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (isReg) {
                    _xmmLo[regField] &= _xmmLo[rmReg];
                    _xmmHi[regField] &= _xmmHi[rmReg];
                } else {
                    _xmmLo[regField] &= mem.ReadU64(addr);
                    _xmmHi[regField] &= mem.ReadU64(addr + 8);
                }
                return true;
            }
            case 0xDF: { // PANDN
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (isReg) {
                    _xmmLo[regField] = (~_xmmLo[regField]) & _xmmLo[rmReg];
                    _xmmHi[regField] = (~_xmmHi[regField]) & _xmmHi[rmReg];
                } else {
                    _xmmLo[regField] = (~_xmmLo[regField]) & mem.ReadU64(addr);
                    _xmmHi[regField] = (~_xmmHi[regField]) & mem.ReadU64(addr + 8);
                }
                return true;
            }

            // --- Scalar SSE/SSE2 Arithmetic (pure managed BitConverter) ---
            case 0x58: // ADDSS / ADDSD
            case 0x59: // MULSS / MULSD
            case 0x5C: // SUBSS / SUBSD
            case 0x5E: { // DIVSS / DIVSD
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (p.HasF2) {
                    double a = BitConverter.Int64BitsToDouble(unchecked((long)_xmmLo[regField]));
                    double b = BitConverter.Int64BitsToDouble(unchecked((long)(isReg ? _xmmLo[rmReg] : mem.ReadU64(addr))));
                    double r = op2 switch { 0x58 => a + b, 0x59 => a * b, 0x5C => a - b, _ => a / b };
                    _xmmLo[regField] = unchecked((ulong)BitConverter.DoubleToInt64Bits(r));
                } else {
                    float a = BitConverter.Int32BitsToSingle(unchecked((int)_xmmLo[regField]));
                    float b = BitConverter.Int32BitsToSingle(unchecked((int)(isReg ? _xmmLo[rmReg] : mem.ReadU32(addr))));
                    float r = op2 switch { 0x58 => a + b, 0x59 => a * b, 0x5C => a - b, _ => a / b };
                    _xmmLo[regField] = (_xmmLo[regField] & 0xFFFF_FFFF_0000_0000UL) | (uint)BitConverter.SingleToInt32Bits(r);
                }
                return true;
            }
            case 0x2E: // UCOMISS / UCOMISD
            case 0x2F: { // COMISS / COMISD
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                double a, b;
                if (p.Has66) {
                    a = BitConverter.Int64BitsToDouble(unchecked((long)_xmmLo[regField]));
                    b = BitConverter.Int64BitsToDouble(unchecked((long)(isReg ? _xmmLo[rmReg] : mem.ReadU64(addr))));
                } else {
                    a = BitConverter.Int32BitsToSingle(unchecked((int)_xmmLo[regField]));
                    b = BitConverter.Int32BitsToSingle(unchecked((int)(isReg ? _xmmLo[rmReg] : mem.ReadU32(addr))));
                }
                SetFlag(FlagOF, false);
                SetFlag(FlagSF, false);
                SetFlag(FlagAF, false);
                if (double.IsNaN(a) || double.IsNaN(b)) {
                    SetFlag(FlagZF, true); SetFlag(FlagPF, true); SetFlag(FlagCF, true);
                } else if (a > b) {
                    SetFlag(FlagZF, false); SetFlag(FlagPF, false); SetFlag(FlagCF, false);
                } else if (a < b) {
                    SetFlag(FlagZF, false); SetFlag(FlagPF, false); SetFlag(FlagCF, true);
                } else {
                    SetFlag(FlagZF, true); SetFlag(FlagPF, false); SetFlag(FlagCF, false);
                }
                return true;
            }
            case 0x2A: { // CVTSI2SS / CVTSI2SD
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                long src = p.OpSize == 8
                    ? unchecked((long)(isReg ? _regs[rmReg] : mem.ReadU64(addr)))
                    : unchecked((int)(isReg ? _regs[rmReg] : mem.ReadU32(addr)));
                if (p.HasF2) {
                    _xmmLo[regField] = unchecked((ulong)BitConverter.DoubleToInt64Bits((double)src));
                } else {
                    float f = (float)src;
                    _xmmLo[regField] = (_xmmLo[regField] & 0xFFFF_FFFF_0000_0000UL) | (uint)BitConverter.SingleToInt32Bits(f);
                }
                return true;
            }
            case 0x2C: { // CVTTSS2SI / CVTTSD2SI
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (p.HasF2) {
                    double d = BitConverter.Int64BitsToDouble(unchecked((long)(isReg ? _xmmLo[rmReg] : mem.ReadU64(addr))));
                    SetReg(_regs, regField, p.OpSize == 8 ? unchecked((ulong)(long)d) : unchecked((uint)(int)d), p.OpSize);
                } else {
                    float f = BitConverter.Int32BitsToSingle(unchecked((int)(isReg ? _xmmLo[rmReg] : mem.ReadU32(addr))));
                    SetReg(_regs, regField, p.OpSize == 8 ? unchecked((ulong)(long)f) : unchecked((uint)(int)f), p.OpSize);
                }
                return true;
            }
            case 0x5A: { // CVTSS2SD / CVTSD2SS
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                if (p.HasF2) {
                    double d = BitConverter.Int64BitsToDouble(unchecked((long)(isReg ? _xmmLo[rmReg] : mem.ReadU64(addr))));
                    float f = (float)d;
                    _xmmLo[regField] = (_xmmLo[regField] & 0xFFFF_FFFF_0000_0000UL) | (uint)BitConverter.SingleToInt32Bits(f);
                } else {
                    float f = BitConverter.Int32BitsToSingle(unchecked((int)(isReg ? _xmmLo[rmReg] : mem.ReadU32(addr))));
                    _xmmLo[regField] = unchecked((ulong)BitConverter.DoubleToInt64Bits((double)f));
                }
                return true;
            }

            // --- SSE2 Integer SIMD ---
            case 0x74: { // PCMPEQB
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong bLo = isReg ? _xmmLo[rmReg] : mem.ReadU64(addr);
                ulong bHi = isReg ? _xmmHi[rmReg] : mem.ReadU64(addr + 8);
                ulong rLo = 0, rHi = 0;
                for (int i = 0; i < 8; i++) {
                    if (((_xmmLo[regField] >> (i * 8)) & 0xFFUL) == ((bLo >> (i * 8)) & 0xFFUL)) { rLo |= 0xFFUL << (i * 8); }
                    if (((_xmmHi[regField] >> (i * 8)) & 0xFFUL) == ((bHi >> (i * 8)) & 0xFFUL)) { rHi |= 0xFFUL << (i * 8); }
                }
                _xmmLo[regField] = rLo;
                _xmmHi[regField] = rHi;
                return true;
            }
            case 0x76: { // PCMPEQD
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong bLo = isReg ? _xmmLo[rmReg] : mem.ReadU64(addr);
                ulong bHi = isReg ? _xmmHi[rmReg] : mem.ReadU64(addr + 8);
                ulong rLo = 0, rHi = 0;
                if ((uint)_xmmLo[regField] == (uint)bLo) { rLo |= 0xFFFF_FFFFUL; }
                if ((_xmmLo[regField] >> 32) == (bLo >> 32)) { rLo |= 0xFFFF_FFFF_0000_0000UL; }
                if ((uint)_xmmHi[regField] == (uint)bHi) { rHi |= 0xFFFF_FFFFUL; }
                if ((_xmmHi[regField] >> 32) == (bHi >> 32)) { rHi |= 0xFFFF_FFFF_0000_0000UL; }
                _xmmLo[regField] = rLo;
                _xmmHi[regField] = rHi;
                return true;
            }
            case 0xD7: { // PMOVMSKB
                DecodeModRm(mem, in p, out _, out int regField, out int rmReg, out _);
                uint mask = 0;
                for (int i = 0; i < 8; i++) {
                    if (((_xmmLo[rmReg] >> (i * 8 + 7)) & 1UL) != 0) { mask |= 1u << i; }
                    if (((_xmmHi[rmReg] >> (i * 8 + 7)) & 1UL) != 0) { mask |= 1u << (i + 8); }
                }
                _regs[regField] = mask;
                return true;
            }
            case 0x70: { // PSHUFD
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                byte imm = FetchU8(mem);
                ulong sLo = isReg ? _xmmLo[rmReg] : mem.ReadU64(addr);
                ulong sHi = isReg ? _xmmHi[rmReg] : mem.ReadU64(addr + 8);
                uint d0 = PickDword(sLo, sHi, imm & 3);
                uint d1 = PickDword(sLo, sHi, (imm >> 2) & 3);
                uint d2 = PickDword(sLo, sHi, (imm >> 4) & 3);
                uint d3 = PickDword(sLo, sHi, (imm >> 6) & 3);
                _xmmLo[regField] = d0 | ((ulong)d1 << 32);
                _xmmHi[regField] = d2 | ((ulong)d3 << 32);
                return true;
            }
            case 0x60: { // PUNPCKLBW
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong a = _xmmLo[regField];
                ulong b = isReg ? _xmmLo[rmReg] : mem.ReadU64(addr);
                ulong rLo = 0, rHi = 0;
                for (int i = 0; i < 4; i++) {
                    rLo |= ((a >> (i * 8)) & 0xFFUL) << (i * 16);
                    rLo |= ((b >> (i * 8)) & 0xFFUL) << (i * 16 + 8);
                    rHi |= ((a >> ((i + 4) * 8)) & 0xFFUL) << (i * 16);
                    rHi |= ((b >> ((i + 4) * 8)) & 0xFFUL) << (i * 16 + 8);
                }
                _xmmLo[regField] = rLo;
                _xmmHi[regField] = rHi;
                return true;
            }
            case 0x61: { // PUNPCKLWD
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong a = _xmmLo[regField];
                ulong b = isReg ? _xmmLo[rmReg] : mem.ReadU64(addr);
                ulong rLo = 0, rHi = 0;
                for (int i = 0; i < 2; i++) {
                    rLo |= ((a >> (i * 16)) & 0xFFFFUL) << (i * 32);
                    rLo |= ((b >> (i * 16)) & 0xFFFFUL) << (i * 32 + 16);
                    rHi |= ((a >> ((i + 2) * 16)) & 0xFFFFUL) << (i * 32);
                    rHi |= ((b >> ((i + 2) * 16)) & 0xFFFFUL) << (i * 32 + 16);
                }
                _xmmLo[regField] = rLo;
                _xmmHi[regField] = rHi;
                return true;
            }
            case 0x62: { // PUNPCKLDQ
                DecodeModRm(mem, in p, out bool isReg, out int regField, out int rmReg, out ulong addr);
                ulong a = _xmmLo[regField];
                ulong b = isReg ? _xmmLo[rmReg] : mem.ReadU64(addr);
                _xmmLo[regField] = (a & 0xFFFF_FFFFUL) | ((b & 0xFFFF_FFFFUL) << 32);
                _xmmHi[regField] = (a >> 32) | ((b >> 32) << 32);
                return true;
            }
            case 0x73: { // PSLLDQ / PSRLDQ
                DecodeModRm(mem, in p, out _, out int subOp, out int rmReg, out _);
                int shiftBytes = Math.Min(16, (int)FetchU8(mem));
                if (subOp == 7) {
                    Shift128LeftBytes(ref _xmmLo[rmReg], ref _xmmHi[rmReg], shiftBytes);
                } else if (subOp == 3) {
                    Shift128RightBytes(ref _xmmLo[rmReg], ref _xmmHi[rmReg], shiftBytes);
                }
                return true;
            }
            default:
                return false;
        }
    }

    private static uint PickDword(ulong lo, ulong hi, int idx) => idx switch {
        0 => (uint)lo,
        1 => (uint)(lo >> 32),
        2 => (uint)hi,
        _ => (uint)(hi >> 32),
    };

    private static void Shift128LeftBytes(ref ulong lo, ref ulong hi, int bytes) {
        if (bytes == 0) { return; }
        if (bytes >= 16) { lo = 0; hi = 0; return; }
        int bits = bytes * 8;
        if (bytes >= 8) {
            hi = lo << (bits - 64);
            lo = 0;
        } else {
            hi = (hi << bits) | (lo >> (64 - bits));
            lo <<= bits;
        }
    }

    private static void Shift128RightBytes(ref ulong lo, ref ulong hi, int bytes) {
        if (bytes == 0) { return; }
        if (bytes >= 16) { lo = 0; hi = 0; return; }
        int bits = bytes * 8;
        if (bytes >= 8) {
            lo = hi >> (bits - 64);
            hi = 0;
        } else {
            lo = (lo >> bits) | (hi << (64 - bits));
            hi >>= bits;
        }
    }
}
