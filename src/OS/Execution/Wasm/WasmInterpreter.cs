#nullable enable
using System;

namespace yggdrasilKernel.OS.Execution.Wasm;

/// <summary>
/// Pure managed, fuel-limited, bounds-checked WebAssembly 1.0 MVP stack-machine interpreter.
/// Zero LINQ, zero reflection, zero BitOperations dependency (100% Cosmos NativeAOT-safe).
/// </summary>
public sealed class WasmInterpreter {
    private const int MaxValueStack = 4096;
    private const int MaxCallDepth = 128;
    private const int MaxControlDepth = 256;

    private struct ControlFrame {
        public byte Kind; // 0 = func/block, 1 = loop, 2 = if
        public int TargetPc; // end pc for block/if/func; start pc for loop
        public int EndPc;
        public int StackHeight;
        public int ResultCount;
    }

    private struct CallFrame {
        public int FuncIndex;
        public WasmFunctionBody Body;
        public int Pc;
        public long[] Locals;
        public int ControlBase;
        public int StackBase;
        public int ReturnCount;
    }

    public long TotalInstructionsExecuted { get; private set; }
    public long RemainingFuel { get; private set; }

    public WasmValue[] Invoke(WasmInstance instance, int funcIndex, WasmValue[] args, int maxFuel) {
        if (instance is null) {
            throw new ArgumentNullException(nameof(instance));
        }

        RemainingFuel = Math.Max(1, maxFuel);
        TotalInstructionsExecuted = 0;

        WasmFuncType entryType = instance.GetFunctionType(funcIndex);
        if (args.Length != entryType.ParamTypes.Length) {
            throw new WasmTrapException($"Argument count mismatch: expected {entryType.ParamTypes.Length}, got {args.Length}.");
        }

        if (funcIndex < instance.Module.ImportedFunctionCount) {
            return instance.InvokeImport(funcIndex, args);
        }

        long[] stack = new long[MaxValueStack];
        int sp = 0;
        ControlFrame[] control = new ControlFrame[MaxControlDepth];
        int cp = 0;
        CallFrame[] calls = new CallFrame[MaxCallDepth];
        int fp = 0;

        PushCallFrame(instance, funcIndex, args, ref stack, ref sp, ref control, ref cp, ref calls, ref fp);

        while (fp > 0) {
            ref CallFrame frame = ref calls[fp - 1];
            byte[] code = frame.Body.Code;

            if (frame.Pc >= code.Length) {
                PopFunctionReturn(instance, ref stack, ref sp, ref control, ref cp, ref calls, ref fp);
                continue;
            }

            if (--RemainingFuel <= 0) {
                throw new WasmTrapException("Instruction fuel exhausted (possible infinite loop).");
            }
            TotalInstructionsExecuted++;

            int opPos = frame.Pc;
            byte op = code[frame.Pc++];

            switch (op) {
                case 0x00: // unreachable
                    throw new WasmTrapException("Executed unreachable instruction.");

                case 0x01: // nop
                    break;

                case 0x02: { // block
                    WasmValType bt = WasmBinaryDecoder.ReadBlockType(code, ref frame.Pc);
                    int endPc = frame.Body.EndTargets[opPos];
                    if (cp >= MaxControlDepth) {
                        throw new WasmTrapException("Control stack overflow.");
                    }
                    control[cp++] = new ControlFrame {
                        Kind = 0,
                        TargetPc = endPc,
                        EndPc = endPc,
                        StackHeight = sp,
                        ResultCount = bt == WasmValType.Void ? 0 : 1,
                    };
                    break;
                }

                case 0x03: { // loop
                    WasmValType bt = WasmBinaryDecoder.ReadBlockType(code, ref frame.Pc);
                    int endPc = frame.Body.EndTargets[opPos];
                    if (cp >= MaxControlDepth) {
                        throw new WasmTrapException("Control stack overflow.");
                    }
                    control[cp++] = new ControlFrame {
                        Kind = 1,
                        TargetPc = frame.Pc,
                        EndPc = endPc,
                        StackHeight = sp,
                        ResultCount = bt == WasmValType.Void ? 0 : 1,
                    };
                    break;
                }

                case 0x04: { // if
                    WasmValType bt = WasmBinaryDecoder.ReadBlockType(code, ref frame.Pc);
                    int cond = PopI32(stack, ref sp);
                    int endPc = frame.Body.EndTargets[opPos];
                    int elsePc = frame.Body.ElseTargets[opPos];
                    if (cp >= MaxControlDepth) {
                        throw new WasmTrapException("Control stack overflow.");
                    }
                    if (cond != 0) {
                        control[cp++] = new ControlFrame {
                            Kind = 2,
                            TargetPc = endPc,
                            EndPc = endPc,
                            StackHeight = sp,
                            ResultCount = bt == WasmValType.Void ? 0 : 1,
                        };
                    } else if (elsePc >= 0) {
                        control[cp++] = new ControlFrame {
                            Kind = 2,
                            TargetPc = endPc,
                            EndPc = endPc,
                            StackHeight = sp,
                            ResultCount = bt == WasmValType.Void ? 0 : 1,
                        };
                        frame.Pc = elsePc + 1;
                    } else {
                        frame.Pc = endPc + 1;
                    }
                    break;
                }

                case 0x05: { // else (reached at end of true branch)
                    int endPc = frame.Body.EndTargets[opPos];
                    frame.Pc = endPc; // land on 'end' so pop executes cleanly
                    break;
                }

                case 0x0B: { // end
                    if (cp > frame.ControlBase + 1) {
                        cp--;
                    } else {
                        PopFunctionReturn(instance, ref stack, ref sp, ref control, ref cp, ref calls, ref fp);
                    }
                    break;
                }

                case 0x0C: { // br
                    int depth = (int)WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    ExecuteBranch(instance, depth, ref stack, ref sp, ref control, ref cp, ref calls, ref fp);
                    break;
                }

                case 0x0D: { // br_if
                    int depth = (int)WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    int cond = PopI32(stack, ref sp);
                    if (cond != 0) {
                        ExecuteBranch(instance, depth, ref stack, ref sp, ref control, ref cp, ref calls, ref fp);
                    }
                    break;
                }

                case 0x0E: { // br_table
                    uint count = WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    int idx = PopI32(stack, ref sp);
                    uint chosenDepth = 0;
                    uint defaultDepth = 0;
                    bool matched = false;
                    for (uint i = 0; i < count; i++) {
                        uint d = WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                        if (!matched && idx == (int)i) {
                            chosenDepth = d;
                            matched = true;
                        }
                    }
                    defaultDepth = WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    ExecuteBranch(instance, (int)(matched ? chosenDepth : defaultDepth), ref stack, ref sp, ref control, ref cp, ref calls, ref fp);
                    break;
                }

                case 0x0F: { // return
                    PopFunctionReturn(instance, ref stack, ref sp, ref control, ref cp, ref calls, ref fp);
                    break;
                }

                case 0x10: { // call
                    int targetFunc = (int)WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    InvokeFunctionFromCode(instance, targetFunc, ref stack, ref sp, ref control, ref cp, ref calls, ref fp);
                    break;
                }

                case 0x11: { // call_indirect
                    int expectedTypeIdx = (int)WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    _ = WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc); // table index (0 in MVP)
                    int elemIdx = PopI32(stack, ref sp);
                    if (elemIdx < 0 || elemIdx >= instance.FunctionTable.Length) {
                        throw new WasmTrapException($"call_indirect index {elemIdx} out of bounds.");
                    }
                    int targetFunc = instance.FunctionTable[elemIdx];
                    if (targetFunc < 0) {
                        throw new WasmTrapException($"call_indirect uninitialized table slot {elemIdx}.");
                    }
                    WasmFuncType actual = instance.GetFunctionType(targetFunc);
                    WasmFuncType expected = instance.Module.Types[expectedTypeIdx];
                    if (!TypesEqual(actual, expected)) {
                        throw new WasmTrapException("call_indirect signature mismatch.");
                    }
                    InvokeFunctionFromCode(instance, targetFunc, ref stack, ref sp, ref control, ref cp, ref calls, ref fp);
                    break;
                }

                case 0x1A: // drop
                    EnsurePop(sp, 1);
                    sp--;
                    break;

                case 0x1B: { // select
                    int c = PopI32(stack, ref sp);
                    long v2 = PopLong(stack, ref sp);
                    long v1 = PopLong(stack, ref sp);
                    PushLong(stack, ref sp, c != 0 ? v1 : v2);
                    break;
                }

                case 0x20: { // local.get
                    int localIdx = (int)WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    PushLong(stack, ref sp, frame.Locals[localIdx]);
                    break;
                }

                case 0x21: { // local.set
                    int localIdx = (int)WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    frame.Locals[localIdx] = PopLong(stack, ref sp);
                    break;
                }

                case 0x22: { // local.tee
                    int localIdx = (int)WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    EnsurePop(sp, 1);
                    frame.Locals[localIdx] = stack[sp - 1];
                    break;
                }

                case 0x23: { // global.get
                    int globalIdx = (int)WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    PushLong(stack, ref sp, instance.Globals[globalIdx]);
                    break;
                }

                case 0x24: { // global.set
                    int globalIdx = (int)WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    if (!instance.GlobalMutable[globalIdx]) {
                        throw new WasmTrapException($"Cannot mutate immutable global {globalIdx}.");
                    }
                    instance.Globals[globalIdx] = PopLong(stack, ref sp);
                    break;
                }

                // --- Memory Loads (0x28..0x35) ---
                case 0x28: { // i32.load
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushI32(stack, ref sp, ReadMemI32(instance, addr));
                    break;
                }
                case 0x29: { // i64.load
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushLong(stack, ref sp, ReadMemI64(instance, addr));
                    break;
                }
                case 0x2A: { // f32.load
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushI32(stack, ref sp, ReadMemI32(instance, addr));
                    break;
                }
                case 0x2B: { // f64.load
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushLong(stack, ref sp, ReadMemI64(instance, addr));
                    break;
                }
                case 0x2C: { // i32.load8_s
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushI32(stack, ref sp, (sbyte)ReadMemU8(instance, addr));
                    break;
                }
                case 0x2D: { // i32.load8_u
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushI32(stack, ref sp, ReadMemU8(instance, addr));
                    break;
                }
                case 0x2E: { // i32.load16_s
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushI32(stack, ref sp, (short)ReadMemU16(instance, addr));
                    break;
                }
                case 0x2F: { // i32.load16_u
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushI32(stack, ref sp, ReadMemU16(instance, addr));
                    break;
                }
                case 0x30: { // i64.load8_s
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushLong(stack, ref sp, (sbyte)ReadMemU8(instance, addr));
                    break;
                }
                case 0x31: { // i64.load8_u
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushLong(stack, ref sp, ReadMemU8(instance, addr));
                    break;
                }
                case 0x32: { // i64.load16_s
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushLong(stack, ref sp, (short)ReadMemU16(instance, addr));
                    break;
                }
                case 0x33: { // i64.load16_u
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushLong(stack, ref sp, ReadMemU16(instance, addr));
                    break;
                }
                case 0x34: { // i64.load32_s
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushLong(stack, ref sp, ReadMemI32(instance, addr));
                    break;
                }
                case 0x35: { // i64.load32_u
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    PushLong(stack, ref sp, (uint)ReadMemI32(instance, addr));
                    break;
                }

                // --- Memory Stores (0x36..0x3E) ---
                case 0x36: { // i32.store
                    int val = PopI32(stack, ref sp);
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    WriteMemI32(instance, addr, val);
                    break;
                }
                case 0x37: { // i64.store
                    long val = PopLong(stack, ref sp);
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    WriteMemI64(instance, addr, val);
                    break;
                }
                case 0x38: { // f32.store
                    int val = PopI32(stack, ref sp);
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    WriteMemI32(instance, addr, val);
                    break;
                }
                case 0x39: { // f64.store
                    long val = PopLong(stack, ref sp);
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    WriteMemI64(instance, addr, val);
                    break;
                }
                case 0x3A: { // i32.store8
                    int val = PopI32(stack, ref sp);
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    WriteMemU8(instance, addr, (byte)val);
                    break;
                }
                case 0x3B: { // i32.store16
                    int val = PopI32(stack, ref sp);
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    WriteMemU16(instance, addr, (ushort)val);
                    break;
                }
                case 0x3C: { // i64.store8
                    long val = PopLong(stack, ref sp);
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    WriteMemU8(instance, addr, (byte)val);
                    break;
                }
                case 0x3D: { // i64.store16
                    long val = PopLong(stack, ref sp);
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    WriteMemU16(instance, addr, (ushort)val);
                    break;
                }
                case 0x3E: { // i64.store32
                    long val = PopLong(stack, ref sp);
                    int addr = ReadMemAddr(code, ref frame.Pc, stack, ref sp);
                    WriteMemI32(instance, addr, unchecked((int)val));
                    break;
                }

                case 0x3F: // memory.size
                    _ = WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    PushI32(stack, ref sp, instance.MemoryPages);
                    break;

                case 0x40: { // memory.grow
                    _ = WasmBinaryDecoder.ReadVarUInt32(code, ref frame.Pc);
                    int delta = PopI32(stack, ref sp);
                    PushI32(stack, ref sp, instance.MemoryGrow(delta));
                    break;
                }

                // --- Constants ---
                case 0x41: // i32.const
                    PushI32(stack, ref sp, WasmBinaryDecoder.ReadVarInt32(code, ref frame.Pc));
                    break;
                case 0x42: // i64.const
                    PushLong(stack, ref sp, WasmBinaryDecoder.ReadVarInt64(code, ref frame.Pc));
                    break;
                case 0x43: { // f32.const
                    uint bits = ReadCodeU32Le(code, ref frame.Pc);
                    PushLong(stack, ref sp, bits);
                    break;
                }
                case 0x44: { // f64.const
                    long bits = ReadCodeI64Le(code, ref frame.Pc);
                    PushLong(stack, ref sp, bits);
                    break;
                }

                // --- i32 Comparisons ---
                case 0x45: PushI32(stack, ref sp, PopI32(stack, ref sp) == 0 ? 1 : 0); break; // i32.eqz
                case 0x46: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a == b ? 1 : 0); break; }
                case 0x47: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a != b ? 1 : 0); break; }
                case 0x48: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a < b ? 1 : 0); break; }
                case 0x49: { uint b = (uint)PopI32(stack, ref sp); uint a = (uint)PopI32(stack, ref sp); PushI32(stack, ref sp, a < b ? 1 : 0); break; }
                case 0x4A: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a > b ? 1 : 0); break; }
                case 0x4B: { uint b = (uint)PopI32(stack, ref sp); uint a = (uint)PopI32(stack, ref sp); PushI32(stack, ref sp, a > b ? 1 : 0); break; }
                case 0x4C: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a <= b ? 1 : 0); break; }
                case 0x4D: { uint b = (uint)PopI32(stack, ref sp); uint a = (uint)PopI32(stack, ref sp); PushI32(stack, ref sp, a <= b ? 1 : 0); break; }
                case 0x4E: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a >= b ? 1 : 0); break; }
                case 0x4F: { uint b = (uint)PopI32(stack, ref sp); uint a = (uint)PopI32(stack, ref sp); PushI32(stack, ref sp, a >= b ? 1 : 0); break; }

                // --- i64 Comparisons ---
                case 0x50: PushI32(stack, ref sp, PopLong(stack, ref sp) == 0 ? 1 : 0); break;
                case 0x51: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushI32(stack, ref sp, a == b ? 1 : 0); break; }
                case 0x52: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushI32(stack, ref sp, a != b ? 1 : 0); break; }
                case 0x53: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushI32(stack, ref sp, a < b ? 1 : 0); break; }
                case 0x54: { ulong b = (ulong)PopLong(stack, ref sp); ulong a = (ulong)PopLong(stack, ref sp); PushI32(stack, ref sp, a < b ? 1 : 0); break; }
                case 0x55: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushI32(stack, ref sp, a > b ? 1 : 0); break; }
                case 0x56: { ulong b = (ulong)PopLong(stack, ref sp); ulong a = (ulong)PopLong(stack, ref sp); PushI32(stack, ref sp, a > b ? 1 : 0); break; }
                case 0x57: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushI32(stack, ref sp, a <= b ? 1 : 0); break; }
                case 0x58: { ulong b = (ulong)PopLong(stack, ref sp); ulong a = (ulong)PopLong(stack, ref sp); PushI32(stack, ref sp, a <= b ? 1 : 0); break; }
                case 0x59: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushI32(stack, ref sp, a >= b ? 1 : 0); break; }
                case 0x5A: { ulong b = (ulong)PopLong(stack, ref sp); ulong a = (ulong)PopLong(stack, ref sp); PushI32(stack, ref sp, a >= b ? 1 : 0); break; }

                // --- f32 Comparisons ---
                case 0x5B: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushI32(stack, ref sp, a == b ? 1 : 0); break; }
                case 0x5C: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushI32(stack, ref sp, a != b ? 1 : 0); break; }
                case 0x5D: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushI32(stack, ref sp, a < b ? 1 : 0); break; }
                case 0x5E: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushI32(stack, ref sp, a > b ? 1 : 0); break; }
                case 0x5F: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushI32(stack, ref sp, a <= b ? 1 : 0); break; }
                case 0x60: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushI32(stack, ref sp, a >= b ? 1 : 0); break; }

                // --- f64 Comparisons ---
                case 0x61: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushI32(stack, ref sp, a == b ? 1 : 0); break; }
                case 0x62: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushI32(stack, ref sp, a != b ? 1 : 0); break; }
                case 0x63: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushI32(stack, ref sp, a < b ? 1 : 0); break; }
                case 0x64: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushI32(stack, ref sp, a > b ? 1 : 0); break; }
                case 0x65: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushI32(stack, ref sp, a <= b ? 1 : 0); break; }
                case 0x66: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushI32(stack, ref sp, a >= b ? 1 : 0); break; }

                // --- i32 Arithmetic & Bitwise ---
                case 0x67: PushI32(stack, ref sp, Clz32((uint)PopI32(stack, ref sp))); break;
                case 0x68: PushI32(stack, ref sp, Ctz32((uint)PopI32(stack, ref sp))); break;
                case 0x69: PushI32(stack, ref sp, PopCnt32((uint)PopI32(stack, ref sp))); break;
                case 0x6A: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, unchecked(a + b)); break; }
                case 0x6B: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, unchecked(a - b)); break; }
                case 0x6C: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, unchecked(a * b)); break; }
                case 0x6D: { // i32.div_s
                    int b = PopI32(stack, ref sp);
                    int a = PopI32(stack, ref sp);
                    if (b == 0) {
                        throw new WasmTrapException("Integer divide by zero (i32.div_s).");
                    }
                    if (a == int.MinValue && b == -1) {
                        throw new WasmTrapException("Integer overflow (i32.div_s).");
                    }
                    PushI32(stack, ref sp, a / b);
                    break;
                }
                case 0x6E: { // i32.div_u
                    uint b = (uint)PopI32(stack, ref sp);
                    uint a = (uint)PopI32(stack, ref sp);
                    if (b == 0) {
                        throw new WasmTrapException("Integer divide by zero (i32.div_u).");
                    }
                    PushI32(stack, ref sp, unchecked((int)(a / b)));
                    break;
                }
                case 0x6F: { // i32.rem_s
                    int b = PopI32(stack, ref sp);
                    int a = PopI32(stack, ref sp);
                    if (b == 0) {
                        throw new WasmTrapException("Integer remainder by zero (i32.rem_s).");
                    }
                    PushI32(stack, ref sp, a == int.MinValue && b == -1 ? 0 : a % b);
                    break;
                }
                case 0x70: { // i32.rem_u
                    uint b = (uint)PopI32(stack, ref sp);
                    uint a = (uint)PopI32(stack, ref sp);
                    if (b == 0) {
                        throw new WasmTrapException("Integer remainder by zero (i32.rem_u).");
                    }
                    PushI32(stack, ref sp, unchecked((int)(a % b)));
                    break;
                }
                case 0x71: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a & b); break; }
                case 0x72: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a | b); break; }
                case 0x73: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a ^ b); break; }
                case 0x74: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a << (b & 31)); break; }
                case 0x75: { int b = PopI32(stack, ref sp); int a = PopI32(stack, ref sp); PushI32(stack, ref sp, a >> (b & 31)); break; }
                case 0x76: { int b = PopI32(stack, ref sp); uint a = (uint)PopI32(stack, ref sp); PushI32(stack, ref sp, unchecked((int)(a >> (b & 31)))); break; }
                case 0x77: { int b = PopI32(stack, ref sp) & 31; uint a = (uint)PopI32(stack, ref sp); PushI32(stack, ref sp, unchecked((int)((a << b) | (a >> ((32 - b) & 31))))); break; }
                case 0x78: { int b = PopI32(stack, ref sp) & 31; uint a = (uint)PopI32(stack, ref sp); PushI32(stack, ref sp, unchecked((int)((a >> b) | (a << ((32 - b) & 31))))); break; }

                // --- i64 Arithmetic & Bitwise ---
                case 0x79: PushLong(stack, ref sp, Clz64((ulong)PopLong(stack, ref sp))); break;
                case 0x7A: PushLong(stack, ref sp, Ctz64((ulong)PopLong(stack, ref sp))); break;
                case 0x7B: PushLong(stack, ref sp, PopCnt64((ulong)PopLong(stack, ref sp))); break;
                case 0x7C: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushLong(stack, ref sp, unchecked(a + b)); break; }
                case 0x7D: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushLong(stack, ref sp, unchecked(a - b)); break; }
                case 0x7E: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushLong(stack, ref sp, unchecked(a * b)); break; }
                case 0x7F: { // i64.div_s
                    long b = PopLong(stack, ref sp);
                    long a = PopLong(stack, ref sp);
                    if (b == 0) {
                        throw new WasmTrapException("Integer divide by zero (i64.div_s).");
                    }
                    if (a == long.MinValue && b == -1) {
                        throw new WasmTrapException("Integer overflow (i64.div_s).");
                    }
                    PushLong(stack, ref sp, a / b);
                    break;
                }
                case 0x80: { // i64.div_u
                    ulong b = (ulong)PopLong(stack, ref sp);
                    ulong a = (ulong)PopLong(stack, ref sp);
                    if (b == 0) {
                        throw new WasmTrapException("Integer divide by zero (i64.div_u).");
                    }
                    PushLong(stack, ref sp, unchecked((long)(a / b)));
                    break;
                }
                case 0x81: { // i64.rem_s
                    long b = PopLong(stack, ref sp);
                    long a = PopLong(stack, ref sp);
                    if (b == 0) {
                        throw new WasmTrapException("Integer remainder by zero (i64.rem_s).");
                    }
                    PushLong(stack, ref sp, a == long.MinValue && b == -1 ? 0L : a % b);
                    break;
                }
                case 0x82: { // i64.rem_u
                    ulong b = (ulong)PopLong(stack, ref sp);
                    ulong a = (ulong)PopLong(stack, ref sp);
                    if (b == 0) {
                        throw new WasmTrapException("Integer remainder by zero (i64.rem_u).");
                    }
                    PushLong(stack, ref sp, unchecked((long)(a % b)));
                    break;
                }
                case 0x83: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushLong(stack, ref sp, a & b); break; }
                case 0x84: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushLong(stack, ref sp, a | b); break; }
                case 0x85: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushLong(stack, ref sp, a ^ b); break; }
                case 0x86: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushLong(stack, ref sp, a << ((int)b & 63)); break; }
                case 0x87: { long b = PopLong(stack, ref sp); long a = PopLong(stack, ref sp); PushLong(stack, ref sp, a >> ((int)b & 63)); break; }
                case 0x88: { long b = PopLong(stack, ref sp); ulong a = (ulong)PopLong(stack, ref sp); PushLong(stack, ref sp, unchecked((long)(a >> ((int)b & 63)))); break; }
                case 0x89: { int b = (int)PopLong(stack, ref sp) & 63; ulong a = (ulong)PopLong(stack, ref sp); PushLong(stack, ref sp, unchecked((long)((a << b) | (a >> ((64 - b) & 63))))); break; }
                case 0x8A: { int b = (int)PopLong(stack, ref sp) & 63; ulong a = (ulong)PopLong(stack, ref sp); PushLong(stack, ref sp, unchecked((long)((a >> b) | (a << ((64 - b) & 63))))); break; }

                // --- f32 Math ---
                case 0x8B: PushF32(stack, ref sp, MathF.Abs(PopF32(stack, ref sp))); break;
                case 0x8C: PushF32(stack, ref sp, -PopF32(stack, ref sp)); break;
                case 0x8D: PushF32(stack, ref sp, MathF.Ceiling(PopF32(stack, ref sp))); break;
                case 0x8E: PushF32(stack, ref sp, MathF.Floor(PopF32(stack, ref sp))); break;
                case 0x8F: PushF32(stack, ref sp, TruncF32(PopF32(stack, ref sp))); break;
                case 0x90: PushF32(stack, ref sp, RoundNearestF32(PopF32(stack, ref sp))); break;
                case 0x91: PushF32(stack, ref sp, MathF.Sqrt(PopF32(stack, ref sp))); break;
                case 0x92: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushF32(stack, ref sp, a + b); break; }
                case 0x93: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushF32(stack, ref sp, a - b); break; }
                case 0x94: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushF32(stack, ref sp, a * b); break; }
                case 0x95: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushF32(stack, ref sp, a / b); break; }
                case 0x96: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushF32(stack, ref sp, MathF.Min(a, b)); break; }
                case 0x97: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushF32(stack, ref sp, MathF.Max(a, b)); break; }
                case 0x98: { float b = PopF32(stack, ref sp); float a = PopF32(stack, ref sp); PushF32(stack, ref sp, MathF.CopySign(a, b)); break; }

                // --- f64 Math ---
                case 0x99: PushF64(stack, ref sp, Math.Abs(PopF64(stack, ref sp))); break;
                case 0x9A: PushF64(stack, ref sp, -PopF64(stack, ref sp)); break;
                case 0x9B: PushF64(stack, ref sp, Math.Ceiling(PopF64(stack, ref sp))); break;
                case 0x9C: PushF64(stack, ref sp, Math.Floor(PopF64(stack, ref sp))); break;
                case 0x9D: PushF64(stack, ref sp, Math.Truncate(PopF64(stack, ref sp))); break;
                case 0x9E: PushF64(stack, ref sp, Math.Round(PopF64(stack, ref sp))); break;
                case 0x9F: PushF64(stack, ref sp, Math.Sqrt(PopF64(stack, ref sp))); break;
                case 0xA0: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushF64(stack, ref sp, a + b); break; }
                case 0xA1: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushF64(stack, ref sp, a - b); break; }
                case 0xA2: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushF64(stack, ref sp, a * b); break; }
                case 0xA3: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushF64(stack, ref sp, a / b); break; }
                case 0xA4: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushF64(stack, ref sp, Math.Min(a, b)); break; }
                case 0xA5: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushF64(stack, ref sp, Math.Max(a, b)); break; }
                case 0xA6: { double b = PopF64(stack, ref sp); double a = PopF64(stack, ref sp); PushF64(stack, ref sp, Math.CopySign(a, b)); break; }

                // --- Conversions & Sign-Extensions ---
                case 0xA7: PushI32(stack, ref sp, unchecked((int)PopLong(stack, ref sp))); break; // i32.wrap_i64
                case 0xA8: PushI32(stack, ref sp, checked((int)PopF32(stack, ref sp))); break; // i32.trunc_f32_s
                case 0xA9: PushI32(stack, ref sp, unchecked((int)checked((uint)PopF32(stack, ref sp)))); break; // i32.trunc_f32_u
                case 0xAA: PushI32(stack, ref sp, checked((int)PopF64(stack, ref sp))); break; // i32.trunc_f64_s
                case 0xAB: PushI32(stack, ref sp, unchecked((int)checked((uint)PopF64(stack, ref sp)))); break; // i32.trunc_f64_u
                case 0xAC: PushLong(stack, ref sp, PopI32(stack, ref sp)); break; // i64.extend_i32_s
                case 0xAD: PushLong(stack, ref sp, (uint)PopI32(stack, ref sp)); break; // i64.extend_i32_u
                case 0xAE: PushLong(stack, ref sp, checked((long)PopF32(stack, ref sp))); break; // i64.trunc_f32_s
                case 0xAF: PushLong(stack, ref sp, unchecked((long)checked((ulong)PopF32(stack, ref sp)))); break; // i64.trunc_f32_u
                case 0xB0: PushLong(stack, ref sp, checked((long)PopF64(stack, ref sp))); break; // i64.trunc_f64_s
                case 0xB1: PushLong(stack, ref sp, unchecked((long)checked((ulong)PopF64(stack, ref sp)))); break; // i64.trunc_f64_u
                case 0xB2: PushF32(stack, ref sp, PopI32(stack, ref sp)); break; // f32.convert_i32_s
                case 0xB3: PushF32(stack, ref sp, (uint)PopI32(stack, ref sp)); break; // f32.convert_i32_u
                case 0xB4: PushF32(stack, ref sp, PopLong(stack, ref sp)); break; // f32.convert_i64_s
                case 0xB5: PushF32(stack, ref sp, (ulong)PopLong(stack, ref sp)); break; // f32.convert_i64_u
                case 0xB6: PushF32(stack, ref sp, (float)PopF64(stack, ref sp)); break; // f32.demote_f64
                case 0xB7: PushF64(stack, ref sp, PopI32(stack, ref sp)); break; // f64.convert_i32_s
                case 0xB8: PushF64(stack, ref sp, (uint)PopI32(stack, ref sp)); break; // f64.convert_i32_u
                case 0xB9: PushF64(stack, ref sp, PopLong(stack, ref sp)); break; // f64.convert_i64_s
                case 0xBA: PushF64(stack, ref sp, (ulong)PopLong(stack, ref sp)); break; // f64.convert_i64_u
                case 0xBB: PushF64(stack, ref sp, PopF32(stack, ref sp)); break; // f64.promote_f32
                case 0xBC: break; // i32.reinterpret_f32 (already 32-bit pattern in slot)
                case 0xBD: break; // i64.reinterpret_f64
                case 0xBE: break; // f32.reinterpret_i32
                case 0xBF: break; // f64.reinterpret_i64
                case 0xC0: PushI32(stack, ref sp, (sbyte)PopI32(stack, ref sp)); break; // i32.extend8_s
                case 0xC1: PushI32(stack, ref sp, (short)PopI32(stack, ref sp)); break; // i32.extend16_s
                case 0xC2: PushLong(stack, ref sp, (sbyte)PopLong(stack, ref sp)); break; // i64.extend8_s
                case 0xC3: PushLong(stack, ref sp, (short)PopLong(stack, ref sp)); break; // i64.extend16_s
                case 0xC4: PushLong(stack, ref sp, unchecked((int)PopLong(stack, ref sp))); break; // i64.extend32_s

                default:
                    throw new WasmTrapException($"Unsupported WASM opcode 0x{op:X2} at pc={opPos}.");
            }
        }

        WasmValue[] results = new WasmValue[entryType.ResultTypes.Length];
        for (int i = 0; i < results.Length; i++) {
            results[i] = new WasmValue(stack[i], entryType.ResultTypes[i]);
        }
        return results;
    }

    private static void PushCallFrame(
        WasmInstance instance,
        int funcIndex,
        WasmValue[] args,
        ref long[] stack,
        ref int sp,
        ref ControlFrame[] control,
        ref int cp,
        ref CallFrame[] calls,
        ref int fp
    ) {
        if (fp >= MaxCallDepth) {
            throw new WasmTrapException($"WASM call stack overflow (depth > {MaxCallDepth}).");
        }
        if (cp >= MaxControlDepth) {
            throw new WasmTrapException("WASM control stack overflow.");
        }

        WasmFuncType fType = instance.GetFunctionType(funcIndex);
        int localBodyIndex = funcIndex - instance.Module.ImportedFunctionCount;
        WasmFunctionBody body = instance.Module.Bodies[localBodyIndex];

        long[] locals = new long[fType.ParamTypes.Length + body.Locals.Length];
        for (int i = 0; i < args.Length; i++) {
            locals[i] = args[i].Bits;
        }

        int controlBase = cp;
        control[cp++] = new ControlFrame {
            Kind = 0,
            TargetPc = body.Code.Length,
            EndPc = body.Code.Length,
            StackHeight = sp,
            ResultCount = fType.ResultTypes.Length,
        };

        calls[fp++] = new CallFrame {
            FuncIndex = funcIndex,
            Body = body,
            Pc = 0,
            Locals = locals,
            ControlBase = controlBase,
            StackBase = sp,
            ReturnCount = fType.ResultTypes.Length,
        };
    }

    private static void InvokeFunctionFromCode(
        WasmInstance instance,
        int funcIndex,
        ref long[] stack,
        ref int sp,
        ref ControlFrame[] control,
        ref int cp,
        ref CallFrame[] calls,
        ref int fp
    ) {
        WasmFuncType targetType = instance.GetFunctionType(funcIndex);
        int paramCount = targetType.ParamTypes.Length;
        EnsurePop(sp, paramCount);

        WasmValue[] callArgs = paramCount == 0 ? Array.Empty<WasmValue>() : new WasmValue[paramCount];
        for (int i = paramCount - 1; i >= 0; i--) {
            callArgs[i] = new WasmValue(stack[--sp], targetType.ParamTypes[i]);
        }

        if (funcIndex < instance.Module.ImportedFunctionCount) {
            WasmValue[] retVals = instance.InvokeImport(funcIndex, callArgs);
            for (int i = 0; i < retVals.Length; i++) {
                PushLong(stack, ref sp, retVals[i].Bits);
            }
            return;
        }

        PushCallFrame(instance, funcIndex, callArgs, ref stack, ref sp, ref control, ref cp, ref calls, ref fp);
    }

    private static void ExecuteBranch(
        WasmInstance instance,
        int depth,
        ref long[] stack,
        ref int sp,
        ref ControlFrame[] control,
        ref int cp,
        ref CallFrame[] calls,
        ref int fp
    ) {
        ref CallFrame frame = ref calls[fp - 1];
        int targetIdx = cp - 1 - depth;
        if (targetIdx < frame.ControlBase) {
            throw new WasmTrapException($"Invalid branch depth {depth}.");
        }

        if (targetIdx == frame.ControlBase) {
            PopFunctionReturn(instance, ref stack, ref sp, ref control, ref cp, ref calls, ref fp);
            return;
        }

        ControlFrame target = control[targetIdx];
        if (target.Kind == 1) { // loop: jump back to start, drop intermediate stack
            sp = target.StackHeight;
            cp = targetIdx + 1;
            frame.Pc = target.TargetPc;
        } else { // block / if: unwind stack preserving result arity, jump past end
            int arity = target.ResultCount;
            if (arity > 0) {
                EnsurePop(sp, arity);
                long val = stack[sp - 1];
                sp = target.StackHeight;
                PushLong(stack, ref sp, val);
            } else {
                sp = target.StackHeight;
            }
            cp = targetIdx;
            frame.Pc = target.EndPc + 1;
        }
    }

    private static void PopFunctionReturn(
        WasmInstance instance,
        ref long[] stack,
        ref int sp,
        ref ControlFrame[] control,
        ref int cp,
        ref CallFrame[] calls,
        ref int fp
    ) {
        CallFrame finished = calls[--fp];
        int retCount = finished.ReturnCount;
        EnsurePop(sp, retCount);

        if (retCount == 1) {
            long val = stack[sp - 1];
            sp = finished.StackBase;
            PushLong(stack, ref sp, val);
        } else if (retCount > 1) {
            long[] ret = new long[retCount];
            for (int i = retCount - 1; i >= 0; i--) {
                ret[i] = stack[--sp];
            }
            sp = finished.StackBase;
            for (int i = 0; i < retCount; i++) {
                PushLong(stack, ref sp, ret[i]);
            }
        } else {
            sp = finished.StackBase;
        }

        cp = finished.ControlBase;
    }

    private static bool TypesEqual(WasmFuncType a, WasmFuncType b) {
        if (a.ParamTypes.Length != b.ParamTypes.Length || a.ResultTypes.Length != b.ResultTypes.Length) {
            return false;
        }
        for (int i = 0; i < a.ParamTypes.Length; i++) {
            if (a.ParamTypes[i] != b.ParamTypes[i]) {
                return false;
            }
        }
        for (int i = 0; i < a.ResultTypes.Length; i++) {
            if (a.ResultTypes[i] != b.ResultTypes[i]) {
                return false;
            }
        }
        return true;
    }

    private static int ReadMemAddr(byte[] code, ref int pc, long[] stack, ref int sp) {
        _ = WasmBinaryDecoder.ReadVarUInt32(code, ref pc); // align hint
        uint offset = WasmBinaryDecoder.ReadVarUInt32(code, ref pc);
        uint baseAddr = (uint)PopI32(stack, ref sp);
        ulong full = (ulong)baseAddr + offset;
        if (full > int.MaxValue) {
            throw new WasmTrapException($"Memory address overflow (base={baseAddr}, offset={offset}).");
        }
        return (int)full;
    }

    private static void CheckMemBounds(WasmInstance instance, int addr, int size) {
        if (addr < 0 || (long)addr + size > instance.Memory.Length) {
            throw new WasmTrapException($"Out-of-bounds memory access (addr={addr}, size={size}, mem={instance.Memory.Length}).");
        }
    }

    private static byte ReadMemU8(WasmInstance inst, int addr) {
        CheckMemBounds(inst, addr, 1);
        return inst.Memory[addr];
    }

    private static ushort ReadMemU16(WasmInstance inst, int addr) {
        CheckMemBounds(inst, addr, 2);
        return (ushort)(inst.Memory[addr] | (inst.Memory[addr + 1] << 8));
    }

    private static int ReadMemI32(WasmInstance inst, int addr) {
        CheckMemBounds(inst, addr, 4);
        byte[] m = inst.Memory;
        return m[addr] | (m[addr + 1] << 8) | (m[addr + 2] << 16) | (m[addr + 3] << 24);
    }

    private static long ReadMemI64(WasmInstance inst, int addr) {
        CheckMemBounds(inst, addr, 8);
        uint lo = unchecked((uint)ReadMemI32(inst, addr));
        uint hi = unchecked((uint)ReadMemI32(inst, addr + 4));
        return unchecked((long)(((ulong)hi << 32) | lo));
    }

    private static void WriteMemU8(WasmInstance inst, int addr, byte val) {
        CheckMemBounds(inst, addr, 1);
        inst.Memory[addr] = val;
    }

    private static void WriteMemU16(WasmInstance inst, int addr, ushort val) {
        CheckMemBounds(inst, addr, 2);
        inst.Memory[addr] = (byte)val;
        inst.Memory[addr + 1] = (byte)(val >> 8);
    }

    private static void WriteMemI32(WasmInstance inst, int addr, int val) {
        CheckMemBounds(inst, addr, 4);
        byte[] m = inst.Memory;
        m[addr] = (byte)val;
        m[addr + 1] = (byte)(val >> 8);
        m[addr + 2] = (byte)(val >> 16);
        m[addr + 3] = (byte)(val >> 24);
    }

    private static void WriteMemI64(WasmInstance inst, int addr, long val) {
        CheckMemBounds(inst, addr, 8);
        WriteMemI32(inst, addr, unchecked((int)val));
        WriteMemI32(inst, addr + 4, unchecked((int)(val >> 32)));
    }

    private static uint ReadCodeU32Le(byte[] code, ref int pc) {
        if (pc + 4 > code.Length) {
            throw new WasmTrapException("Truncated f32.const.");
        }
        uint v = (uint)(code[pc] | (code[pc + 1] << 8) | (code[pc + 2] << 16) | (code[pc + 3] << 24));
        pc += 4;
        return v;
    }

    private static long ReadCodeI64Le(byte[] code, ref int pc) {
        uint lo = ReadCodeU32Le(code, ref pc);
        uint hi = ReadCodeU32Le(code, ref pc);
        return unchecked((long)(((ulong)hi << 32) | lo));
    }

    private static void EnsurePop(int sp, int count) {
        if (sp < count) {
            throw new WasmTrapException("WASM value stack underflow.");
        }
    }

    private static void PushLong(long[] stack, ref int sp, long value) {
        if (sp >= MaxValueStack) {
            throw new WasmTrapException("WASM value stack overflow.");
        }
        stack[sp++] = value;
    }

    private static void PushI32(long[] stack, ref int sp, int value) {
        PushLong(stack, ref sp, (uint)value);
    }

    private static void PushF32(long[] stack, ref int sp, float value) {
        PushLong(stack, ref sp, (uint)BitConverter.SingleToInt32Bits(value));
    }

    private static void PushF64(long[] stack, ref int sp, double value) {
        PushLong(stack, ref sp, BitConverter.DoubleToInt64Bits(value));
    }

    private static long PopLong(long[] stack, ref int sp) {
        EnsurePop(sp, 1);
        return stack[--sp];
    }

    private static int PopI32(long[] stack, ref int sp) {
        EnsurePop(sp, 1);
        return unchecked((int)stack[--sp]);
    }

    private static float PopF32(long[] stack, ref int sp) {
        return BitConverter.Int32BitsToSingle(PopI32(stack, ref sp));
    }

    private static double PopF64(long[] stack, ref int sp) {
        return BitConverter.Int64BitsToDouble(PopLong(stack, ref sp));
    }

    // Pure managed bit-count helpers (avoid BitOperations plug dependencies).
    private static int Clz32(uint x) {
        if (x == 0) {
            return 32;
        }
        int n = 0;
        if ((x & 0xFFFF0000u) == 0) { n += 16; x <<= 16; }
        if ((x & 0xFF000000u) == 0) { n += 8; x <<= 8; }
        if ((x & 0xF0000000u) == 0) { n += 4; x <<= 4; }
        if ((x & 0xC0000000u) == 0) { n += 2; x <<= 2; }
        if ((x & 0x80000000u) == 0) { n += 1; }
        return n;
    }

    private static int Ctz32(uint x) {
        if (x == 0) {
            return 32;
        }
        int n = 0;
        if ((x & 0x0000FFFFu) == 0) { n += 16; x >>= 16; }
        if ((x & 0x000000FFu) == 0) { n += 8; x >>= 8; }
        if ((x & 0x0000000Fu) == 0) { n += 4; x >>= 4; }
        if ((x & 0x00000003u) == 0) { n += 2; x >>= 2; }
        if ((x & 0x00000001u) == 0) { n += 1; }
        return n;
    }

    private static int PopCnt32(uint x) {
        int c = 0;
        while (x != 0) {
            x &= x - 1;
            c++;
        }
        return c;
    }

    private static int Clz64(ulong x) {
        if (x == 0) {
            return 64;
        }
        uint hi = (uint)(x >> 32);
        return hi != 0 ? Clz32(hi) : 32 + Clz32((uint)x);
    }

    private static int Ctz64(ulong x) {
        if (x == 0) {
            return 64;
        }
        uint lo = (uint)x;
        return lo != 0 ? Ctz32(lo) : 32 + Ctz32((uint)(x >> 32));
    }

    private static float TruncF32(float x) {
        if (float.IsNaN(x) || float.IsInfinity(x) || x == 0f) {
            return x;
        }
        return x < 0f ? MathF.Ceiling(x) : MathF.Floor(x);
    }

    private static float RoundNearestF32(float x) {
        if (float.IsNaN(x) || float.IsInfinity(x) || x == 0f) {
            return x;
        }
        float f = MathF.Floor(x);
        float diff = x - f;
        if (diff > 0.5f) {
            return f + 1f;
        }
        if (diff < 0.5f) {
            return f;
        }
        // Round half to even (IEEE-754 / WebAssembly f32.nearest)
        float half = f * 0.5f;
        return half == MathF.Floor(half) ? f : f + 1f;
    }

    private static int PopCnt64(ulong x) {
        int c = 0;
        while (x != 0) {
            x &= x - 1;
            c++;
        }
        return c;
    }
}
