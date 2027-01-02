#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace yggdrasilKernel.OS.Execution.Wasm;

/// <summary>
/// Pure managed, bounds-checked, NativeAOT-safe WebAssembly 1.0 binary decoder.
/// Precomputes structured branch jump tables (end/else targets) once at load time.
/// </summary>
public static class WasmBinaryDecoder {
    public const int HardMaxMemoryPages = 64; // 4 MiB hard cap per sandboxed process
    public const int MaxTableElements = 4096;
    private const int MaxControlNesting = 512;

    public static WasmModule Decode(byte[] bytes) {
        if (bytes is null || bytes.Length < 8) {
            throw new WasmTrapException("WASM binary is empty or truncated (< 8 bytes).");
        }
        if (bytes[0] != 0x00 || bytes[1] != 0x61 || bytes[2] != 0x73 || bytes[3] != 0x6D) {
            throw new WasmTrapException("Invalid WASM magic header (expected \\0asm).");
        }
        uint version = ReadUInt32Le(bytes, 4);
        if (version != 1u) {
            throw new WasmTrapException($"Unsupported WASM binary version {version} (expected 1).");
        }

        WasmModule module = new();
        List<WasmImport> imports = new();
        List<int> funcTypeIndices = new();
        List<WasmGlobalDef> globals = new();
        List<WasmExport> exports = new();
        List<WasmElementSegment> elements = new();
        List<WasmDataSegment> dataSegments = new();
        List<WasmFunctionBody> bodies = new();
        int importedFuncCount = 0;

        int pos = 8;
        while (pos < bytes.Length) {
            byte sectionId = bytes[pos++];
            uint sectionSizeU = ReadVarUInt32(bytes, ref pos);
            if (sectionSizeU > (uint)(bytes.Length - pos)) {
                throw new WasmTrapException($"WASM section {sectionId} length {sectionSizeU} exceeds buffer.");
            }
            int sectionEnd = pos + (int)sectionSizeU;

            switch (sectionId) {
                case 0: // Custom
                    pos = sectionEnd;
                    break;

                case 1: // Type
                    DecodeTypeSection(bytes, ref pos, sectionEnd, module);
                    break;

                case 2: // Import
                    DecodeImportSection(bytes, ref pos, sectionEnd, imports, ref importedFuncCount, module);
                    break;

                case 3: // Function
                    DecodeFunctionSection(bytes, ref pos, sectionEnd, funcTypeIndices);
                    break;

                case 4: // Table
                    DecodeTableSection(bytes, ref pos, sectionEnd, module);
                    break;

                case 5: // Memory
                    DecodeMemorySection(bytes, ref pos, sectionEnd, module);
                    break;

                case 6: // Global
                    DecodeGlobalSection(bytes, ref pos, sectionEnd, globals);
                    break;

                case 7: // Export
                    DecodeExportSection(bytes, ref pos, sectionEnd, exports);
                    break;

                case 8: // Start
                    module.StartFunctionIndex = (int)ReadVarUInt32(bytes, ref pos);
                    break;

                case 9: // Element
                    DecodeElementSection(bytes, ref pos, sectionEnd, elements);
                    break;

                case 10: // Code
                    DecodeCodeSection(bytes, ref pos, sectionEnd, bodies);
                    break;

                case 11: // Data
                    DecodeDataSection(bytes, ref pos, sectionEnd, dataSegments);
                    break;

                default:
                    throw new WasmTrapException($"Unknown WASM section id {sectionId}.");
            }

            if (pos != sectionEnd) {
                pos = sectionEnd;
            }
        }

        if (funcTypeIndices.Count != bodies.Count) {
            throw new WasmTrapException($"Function section count ({funcTypeIndices.Count}) does not match Code section count ({bodies.Count}).");
        }

        module.Imports = imports.ToArray();
        module.ImportedFunctionCount = importedFuncCount;
        module.FunctionTypeIndices = funcTypeIndices.ToArray();
        module.Globals = globals.ToArray();
        module.Exports = exports.ToArray();
        module.Elements = elements.ToArray();
        module.DataSegments = dataSegments.ToArray();
        module.Bodies = bodies.ToArray();
        return module;
    }

    private static void DecodeTypeSection(byte[] data, ref int pos, int end, WasmModule module) {
        int count = (int)ReadVarUInt32(data, ref pos);
        WasmFuncType[] types = new WasmFuncType[count];
        for (int i = 0; i < count; i++) {
            EnsureAvailable(data, pos, 1, end);
            byte form = data[pos++];
            if (form != 0x60) {
                throw new WasmTrapException($"Invalid func type form 0x{form:X2} (expected 0x60).");
            }
            int paramCount = (int)ReadVarUInt32(data, ref pos);
            WasmValType[] paramTypes = new WasmValType[paramCount];
            for (int p = 0; p < paramCount; p++) {
                paramTypes[p] = ReadValType(data, ref pos, end);
            }
            int resultCount = (int)ReadVarUInt32(data, ref pos);
            WasmValType[] resultTypes = new WasmValType[resultCount];
            for (int r = 0; r < resultCount; r++) {
                resultTypes[r] = ReadValType(data, ref pos, end);
            }
            types[i] = new WasmFuncType(paramTypes, resultTypes);
        }
        module.Types = types;
    }

    private static void DecodeImportSection(
        byte[] data,
        ref int pos,
        int end,
        List<WasmImport> imports,
        ref int importedFuncCount,
        WasmModule module
    ) {
        int count = (int)ReadVarUInt32(data, ref pos);
        for (int i = 0; i < count; i++) {
            string modName = ReadString(data, ref pos, end);
            string fieldName = ReadString(data, ref pos, end);
            EnsureAvailable(data, pos, 1, end);
            WasmImportKind kind = (WasmImportKind)data[pos++];
            int typeIndex = -1;
            switch (kind) {
                case WasmImportKind.Function:
                    typeIndex = (int)ReadVarUInt32(data, ref pos);
                    importedFuncCount++;
                    break;
                case WasmImportKind.Table:
                    EnsureAvailable(data, pos, 1, end);
                    pos++; // elemtype
                    ReadLimits(data, ref pos, end, out int tMin, out int tMax);
                    module.TableInitialSize = Math.Min(tMin, MaxTableElements);
                    module.TableMaxSize = Math.Min(tMax, MaxTableElements);
                    break;
                case WasmImportKind.Memory:
                    ReadLimits(data, ref pos, end, out int mMin, out int mMax);
                    module.HasMemory = true;
                    module.MemoryInitialPages = Math.Clamp(mMin, 0, HardMaxMemoryPages);
                    module.MemoryMaxPages = Math.Clamp(mMax, module.MemoryInitialPages, HardMaxMemoryPages);
                    break;
                case WasmImportKind.Global:
                    _ = ReadValType(data, ref pos, end);
                    EnsureAvailable(data, pos, 1, end);
                    pos++; // mutability
                    break;
                default:
                    throw new WasmTrapException($"Unsupported WASM import kind {(byte)kind}.");
            }
            imports.Add(new WasmImport(modName, fieldName, kind, typeIndex));
        }
    }

    private static void DecodeFunctionSection(byte[] data, ref int pos, int end, List<int> funcTypeIndices) {
        int count = (int)ReadVarUInt32(data, ref pos);
        for (int i = 0; i < count; i++) {
            if (pos >= end) {
                throw new WasmTrapException("Truncated WASM function section.");
            }
            funcTypeIndices.Add((int)ReadVarUInt32(data, ref pos));
        }
    }

    private static void DecodeTableSection(byte[] data, ref int pos, int end, WasmModule module) {
        int count = (int)ReadVarUInt32(data, ref pos);
        for (int i = 0; i < count; i++) {
            EnsureAvailable(data, pos, 1, end);
            byte elemType = data[pos++];
            if (elemType != 0x70) {
                throw new WasmTrapException($"Unsupported table element type 0x{elemType:X2}.");
            }
            ReadLimits(data, ref pos, end, out int min, out int max);
            if (i == 0) {
                module.TableInitialSize = Math.Clamp(min, 0, MaxTableElements);
                module.TableMaxSize = Math.Clamp(max, module.TableInitialSize, MaxTableElements);
            }
        }
    }

    private static void DecodeMemorySection(byte[] data, ref int pos, int end, WasmModule module) {
        int count = (int)ReadVarUInt32(data, ref pos);
        for (int i = 0; i < count; i++) {
            ReadLimits(data, ref pos, end, out int min, out int max);
            if (min > HardMaxMemoryPages) {
                throw new WasmTrapException($"WASM requested initial memory ({min} pages) exceeds sandbox cap ({HardMaxMemoryPages} pages = 4 MiB).");
            }
            if (i == 0) {
                module.HasMemory = true;
                module.MemoryInitialPages = Math.Clamp(min, 0, HardMaxMemoryPages);
                module.MemoryMaxPages = Math.Clamp(max, module.MemoryInitialPages, HardMaxMemoryPages);
            }
        }
    }

    private static void DecodeGlobalSection(byte[] data, ref int pos, int end, List<WasmGlobalDef> globals) {
        int count = (int)ReadVarUInt32(data, ref pos);
        for (int i = 0; i < count; i++) {
            WasmValType valType = ReadValType(data, ref pos, end);
            EnsureAvailable(data, pos, 1, end);
            bool isMutable = data[pos++] == 0x01;
            long initBits = EvaluateConstInitExpr(data, ref pos, end);
            globals.Add(new WasmGlobalDef(valType, isMutable, initBits));
        }
    }

    private static void DecodeExportSection(byte[] data, ref int pos, int end, List<WasmExport> exports) {
        int count = (int)ReadVarUInt32(data, ref pos);
        for (int i = 0; i < count; i++) {
            string name = ReadString(data, ref pos, end);
            EnsureAvailable(data, pos, 1, end);
            WasmExportKind kind = (WasmExportKind)data[pos++];
            int index = (int)ReadVarUInt32(data, ref pos);
            exports.Add(new WasmExport(name, kind, index));
        }
    }

    private static void DecodeElementSection(byte[] data, ref int pos, int end, List<WasmElementSegment> elements) {
        int count = (int)ReadVarUInt32(data, ref pos);
        for (int i = 0; i < count; i++) {
            _ = ReadVarUInt32(data, ref pos); // table index (always 0 in MVP)
            int offset = unchecked((int)EvaluateConstInitExpr(data, ref pos, end));
            int elemCount = (int)ReadVarUInt32(data, ref pos);
            int[] funcs = new int[elemCount];
            for (int e = 0; e < elemCount; e++) {
                funcs[e] = (int)ReadVarUInt32(data, ref pos);
            }
            elements.Add(new WasmElementSegment(offset, funcs));
        }
    }

    private static void DecodeCodeSection(byte[] data, ref int pos, int end, List<WasmFunctionBody> bodies) {
        int count = (int)ReadVarUInt32(data, ref pos);
        for (int i = 0; i < count; i++) {
            uint bodySizeU = ReadVarUInt32(data, ref pos);
            if (bodySizeU > (uint)(end - pos)) {
                throw new WasmTrapException("Truncated WASM function body.");
            }
            int bodyEnd = pos + (int)bodySizeU;
            int localDeclCount = (int)ReadVarUInt32(data, ref pos);
            List<WasmValType> locals = new();
            for (int l = 0; l < localDeclCount; l++) {
                int runCount = (int)ReadVarUInt32(data, ref pos);
                if (runCount < 0 || runCount > 4096 || locals.Count + runCount > 4096) {
                    throw new WasmTrapException("Too many locals in WASM function.");
                }
                WasmValType type = ReadValType(data, ref pos, bodyEnd);
                for (int k = 0; k < runCount; k++) {
                    locals.Add(type);
                }
            }

            int codeLen = bodyEnd - pos;
            if (codeLen <= 0) {
                throw new WasmTrapException("Empty WASM function body.");
            }
            byte[] code = new byte[codeLen];
            Array.Copy(data, pos, code, 0, codeLen);
            pos = bodyEnd;

            PrecomputeControlTargets(code, out int[] endTargets, out int[] elseTargets);
            bodies.Add(new WasmFunctionBody(locals.ToArray(), code, endTargets, elseTargets));
        }
    }

    private static void DecodeDataSection(byte[] data, ref int pos, int end, List<WasmDataSegment> segments) {
        int count = (int)ReadVarUInt32(data, ref pos);
        for (int i = 0; i < count; i++) {
            _ = ReadVarUInt32(data, ref pos); // memory index (always 0 in MVP)
            int memOffset = unchecked((int)EvaluateConstInitExpr(data, ref pos, end));
            uint dataLenU = ReadVarUInt32(data, ref pos);
            if (dataLenU > (uint)(end - pos)) {
                throw new WasmTrapException("Truncated WASM data segment.");
            }
            byte[] payload = new byte[dataLenU];
            Array.Copy(data, pos, payload, 0, (int)dataLenU);
            pos += (int)dataLenU;
            segments.Add(new WasmDataSegment(memOffset, payload));
        }
    }

    private static long EvaluateConstInitExpr(byte[] data, ref int pos, int end) {
        EnsureAvailable(data, pos, 1, end);
        byte op = data[pos++];
        long value;
        switch (op) {
            case 0x41: // i32.const
                value = (uint)ReadVarInt32(data, ref pos);
                break;
            case 0x42: // i64.const
                value = ReadVarInt64(data, ref pos);
                break;
            case 0x43: // f32.const
                EnsureAvailable(data, pos, 4, end);
                value = ReadUInt32Le(data, pos);
                pos += 4;
                break;
            case 0x44: // f64.const
                EnsureAvailable(data, pos, 8, end);
                value = ReadInt64Le(data, pos);
                pos += 8;
                break;
            default:
                throw new WasmTrapException($"Unsupported init expr opcode 0x{op:X2}.");
        }
        EnsureAvailable(data, pos, 1, end);
        byte term = data[pos++];
        if (term != 0x0B) {
            throw new WasmTrapException($"Expected end (0x0B) in init expr, got 0x{term:X2}.");
        }
        return value;
    }

    private static void PrecomputeControlTargets(byte[] code, out int[] endTargets, out int[] elseTargets) {
        int len = code.Length;
        endTargets = new int[len];
        elseTargets = new int[len];
        for (int i = 0; i < len; i++) {
            endTargets[i] = -1;
            elseTargets[i] = -1;
        }

        int[] stack = new int[MaxControlNesting];
        int sp = 0;

        int pos = 0;
        while (pos < len) {
            int opStart = pos;
            byte op = code[pos++];
            switch (op) {
                case 0x02: // block
                case 0x03: // loop
                case 0x04: // if
                    if (sp >= MaxControlNesting) {
                        throw new WasmTrapException("WASM control block nesting exceeds limit.");
                    }
                    stack[sp++] = opStart;
                    ReadBlockType(code, ref pos);
                    break;

                case 0x05: // else
                    if (sp == 0) {
                        throw new WasmTrapException("Unmatched 'else' opcode in WASM body.");
                    }
                    elseTargets[stack[sp - 1]] = opStart;
                    break;

                case 0x0B: // end
                    if (sp > 0) {
                        int openPos = stack[--sp];
                        endTargets[openPos] = opStart;
                        if (elseTargets[openPos] >= 0) {
                            endTargets[elseTargets[openPos]] = opStart;
                        }
                    }
                    break;

                case 0x0C: // br
                case 0x0D: // br_if
                case 0x10: // call
                case 0x20: // local.get
                case 0x21: // local.set
                case 0x22: // local.tee
                case 0x23: // global.get
                case 0x24: // global.set
                case 0x3F: // memory.size
                case 0x40: // memory.grow
                    _ = ReadVarUInt32(code, ref pos);
                    break;

                case 0x0E: { // br_table
                    uint tableCount = ReadVarUInt32(code, ref pos);
                    for (uint t = 0; t <= tableCount; t++) {
                        _ = ReadVarUInt32(code, ref pos);
                    }
                    break;
                }

                case 0x11: // call_indirect
                    _ = ReadVarUInt32(code, ref pos);
                    _ = ReadVarUInt32(code, ref pos);
                    break;

                case >= 0x28 and <= 0x3E: // memory load/store
                    _ = ReadVarUInt32(code, ref pos); // align
                    _ = ReadVarUInt32(code, ref pos); // offset
                    break;

                case 0x41: // i32.const
                    _ = ReadVarInt32(code, ref pos);
                    break;
                case 0x42: // i64.const
                    _ = ReadVarInt64(code, ref pos);
                    break;
                case 0x43: // f32.const
                    pos += 4;
                    if (pos > len) {
                        throw new WasmTrapException("Truncated f32.const operand.");
                    }
                    break;
                case 0x44: // f64.const
                    pos += 8;
                    if (pos > len) {
                        throw new WasmTrapException("Truncated f64.const operand.");
                    }
                    break;

                default:
                    // Zero-immediate opcode (validated during execution)
                    break;
            }
        }

        if (sp != 0) {
            throw new WasmTrapException("Unclosed block/loop/if in WASM function body.");
        }
    }

    public static WasmValType ReadBlockType(byte[] data, ref int pos) {
        if (pos >= data.Length) {
            throw new WasmTrapException("Truncated WASM blocktype.");
        }
        byte b = data[pos++];
        return b switch {
            0x40 => WasmValType.Void,
            0x7F => WasmValType.I32,
            0x7E => WasmValType.I64,
            0x7D => WasmValType.F32,
            0x7C => WasmValType.F64,
            _ => throw new WasmTrapException($"Unsupported blocktype byte 0x{b:X2}."),
        };
    }

    public static uint ReadVarUInt32(byte[] data, ref int pos) {
        uint result = 0;
        int shift = 0;
        while (true) {
            if (pos >= data.Length) {
                throw new WasmTrapException("Unexpected EOF reading LEB128 u32.");
            }
            byte b = data[pos++];
            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) {
                return result;
            }
            shift += 7;
            if (shift >= 35) {
                throw new WasmTrapException("LEB128 u32 overflow.");
            }
        }
    }

    public static int ReadVarInt32(byte[] data, ref int pos) {
        int result = 0;
        int shift = 0;
        byte b;
        while (true) {
            if (pos >= data.Length) {
                throw new WasmTrapException("Unexpected EOF reading LEB128 i32.");
            }
            b = data[pos++];
            result |= (b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) == 0) {
                break;
            }
            if (shift >= 35) {
                throw new WasmTrapException("LEB128 i32 overflow.");
            }
        }
        if (shift < 32 && (b & 0x40) != 0) {
            result |= ~0 << shift;
        }
        return result;
    }

    public static long ReadVarInt64(byte[] data, ref int pos) {
        long result = 0;
        int shift = 0;
        byte b;
        while (true) {
            if (pos >= data.Length) {
                throw new WasmTrapException("Unexpected EOF reading LEB128 i64.");
            }
            b = data[pos++];
            result |= (long)(b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) == 0) {
                break;
            }
            if (shift >= 70) {
                throw new WasmTrapException("LEB128 i64 overflow.");
            }
        }
        if (shift < 64 && (b & 0x40) != 0) {
            result |= ~0L << shift;
        }
        return result;
    }

    private static WasmValType ReadValType(byte[] data, ref int pos, int end) {
        EnsureAvailable(data, pos, 1, end);
        byte b = data[pos++];
        return b switch {
            0x7F => WasmValType.I32,
            0x7E => WasmValType.I64,
            0x7D => WasmValType.F32,
            0x7C => WasmValType.F64,
            _ => throw new WasmTrapException($"Invalid WASM value type 0x{b:X2}."),
        };
    }

    private static void ReadLimits(byte[] data, ref int pos, int end, out int min, out int max) {
        EnsureAvailable(data, pos, 1, end);
        byte flags = data[pos++];
        min = (int)ReadVarUInt32(data, ref pos);
        if ((flags & 0x01) != 0) {
            max = (int)ReadVarUInt32(data, ref pos);
        } else {
            max = HardMaxMemoryPages;
        }
    }

    private static string ReadString(byte[] data, ref int pos, int end) {
        uint lenU = ReadVarUInt32(data, ref pos);
        if (lenU > (uint)(end - pos)) {
            throw new WasmTrapException("Truncated WASM UTF-8 string.");
        }
        string s = Encoding.UTF8.GetString(data, pos, (int)lenU);
        pos += (int)lenU;
        return s;
    }

    private static void EnsureAvailable(byte[] data, int pos, int count, int limit) {
        if (pos < 0 || pos + count > limit || pos + count > data.Length) {
            throw new WasmTrapException("Unexpected EOF in WASM binary.");
        }
    }

    private static uint ReadUInt32Le(byte[] data, int offset) {
        return (uint)(data[offset]
            | (data[offset + 1] << 8)
            | (data[offset + 2] << 16)
            | (data[offset + 3] << 24));
    }

    private static long ReadInt64Le(byte[] data, int offset) {
        uint lo = ReadUInt32Le(data, offset);
        uint hi = ReadUInt32Le(data, offset + 4);
        return unchecked((long)(((ulong)hi << 32) | lo));
    }
}
