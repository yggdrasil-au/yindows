#nullable enable
using System;
using System.Text;

namespace yggdrasilKernel.OS.Execution.Wasm;

/// <summary>
/// Instantiated WebAssembly 1.0 module with sandboxed linear memory (hard-capped at 4 MiB),
/// mutable/immutable globals, indirect call table, and bound host import delegates.
/// </summary>
public sealed class WasmInstance {
    public const int PageSizeBytes = 65536;
    public const int HardMaxPages = WasmBinaryDecoder.HardMaxMemoryPages; // 64 pages = 4 MiB

    private readonly Func<WasmInstance, WasmValue[], WasmValue[]>?[] _importedFuncs;

    public WasmInstance(
        WasmModule module,
        Func<WasmInstance, WasmValue[], WasmValue[]>?[] importedFuncs
    ) {
        Module = module ?? throw new ArgumentNullException(nameof(module));
        _importedFuncs = importedFuncs ?? throw new ArgumentNullException(nameof(importedFuncs));

        int initPages = module.HasMemory ? Math.Clamp(module.MemoryInitialPages, 0, HardMaxPages) : 0;
        MaxMemoryPages = module.HasMemory ? Math.Clamp(module.MemoryMaxPages, initPages, HardMaxPages) : 0;
        Memory = initPages > 0 ? new byte[initPages * PageSizeBytes] : Array.Empty<byte>();

        Globals = new long[module.Globals.Length];
        GlobalTypes = new WasmValType[module.Globals.Length];
        GlobalMutable = new bool[module.Globals.Length];
        for (int i = 0; i < module.Globals.Length; i++) {
            Globals[i] = module.Globals[i].InitBits;
            GlobalTypes[i] = module.Globals[i].ValType;
            GlobalMutable[i] = module.Globals[i].IsMutable;
        }

        int tableSize = Math.Clamp(module.TableInitialSize, 0, WasmBinaryDecoder.MaxTableElements);
        FunctionTable = new int[tableSize];
        for (int i = 0; i < tableSize; i++) {
            FunctionTable[i] = -1;
        }
        for (int s = 0; s < module.Elements.Length; s++) {
            WasmElementSegment seg = module.Elements[s];
            for (int j = 0; j < seg.FuncIndices.Length; j++) {
                int idx = seg.TableOffset + j;
                if (idx >= 0 && idx < FunctionTable.Length) {
                    FunctionTable[idx] = seg.FuncIndices[j];
                }
            }
        }

        // Copy active data segments into linear memory with strict bounds checking.
        for (int i = 0; i < module.DataSegments.Length; i++) {
            WasmDataSegment seg = module.DataSegments[i];
            if (seg.Data.Length == 0) {
                continue;
            }
            if (seg.MemoryOffset < 0 || (long)seg.MemoryOffset + seg.Data.Length > Memory.Length) {
                throw new WasmTrapException($"Data segment {i} out of bounds (offset={seg.MemoryOffset}, len={seg.Data.Length}, mem={Memory.Length}).");
            }
            Array.Copy(seg.Data, 0, Memory, seg.MemoryOffset, seg.Data.Length);
        }
    }

    public WasmModule Module { get; }
    public byte[] Memory { get; private set; }
    public int MaxMemoryPages { get; }
    public int MemoryPages => Memory.Length / PageSizeBytes;
    public long[] Globals { get; }
    public WasmValType[] GlobalTypes { get; }
    public bool[] GlobalMutable { get; }
    public int[] FunctionTable { get; }

    public int MemoryGrow(int deltaPages) {
        if (deltaPages < 0) {
            return -1;
        }
        int current = MemoryPages;
        if (deltaPages == 0) {
            return current;
        }
        long target = (long)current + deltaPages;
        if (target > MaxMemoryPages || target > HardMaxPages) {
            return -1;
        }
        byte[] grown = new byte[(int)target * PageSizeBytes];
        if (Memory.Length > 0) {
            Array.Copy(Memory, 0, grown, 0, Memory.Length);
        }
        Memory = grown;
        return current;
    }

    public WasmFuncType GetFunctionType(int funcIndex) {
        if (funcIndex < 0) {
            throw new WasmTrapException($"Invalid function index {funcIndex}.");
        }
        if (funcIndex < Module.ImportedFunctionCount) {
            int importOrdinal = 0;
            for (int i = 0; i < Module.Imports.Length; i++) {
                if (Module.Imports[i].Kind != WasmImportKind.Function) {
                    continue;
                }
                if (importOrdinal == funcIndex) {
                    int ti = Module.Imports[i].TypeIndex;
                    if (ti < 0 || ti >= Module.Types.Length) {
                        throw new WasmTrapException($"Invalid import type index {ti}.");
                    }
                    return Module.Types[ti];
                }
                importOrdinal++;
            }
            throw new WasmTrapException($"Imported function index {funcIndex} not found.");
        }

        int localIdx = funcIndex - Module.ImportedFunctionCount;
        if (localIdx < 0 || localIdx >= Module.FunctionTypeIndices.Length) {
            throw new WasmTrapException($"Function index {funcIndex} out of bounds.");
        }
        int typeIndex = Module.FunctionTypeIndices[localIdx];
        if (typeIndex < 0 || typeIndex >= Module.Types.Length) {
            throw new WasmTrapException($"Function type index {typeIndex} out of bounds.");
        }
        return Module.Types[typeIndex];
    }

    public WasmValue[] InvokeImport(int funcIndex, WasmValue[] args) {
        if (funcIndex < 0 || funcIndex >= _importedFuncs.Length || _importedFuncs[funcIndex] is null) {
            throw new WasmTrapException($"Unbound WASM import at function index {funcIndex}.");
        }
        return _importedFuncs[funcIndex]!(this, args);
    }

    public bool TryFindExportedFunction(string name, out int funcIndex) {
        for (int i = 0; i < Module.Exports.Length; i++) {
            WasmExport exp = Module.Exports[i];
            if (exp.Kind == WasmExportKind.Function && string.Equals(exp.Name, name, StringComparison.Ordinal)) {
                funcIndex = exp.Index;
                return true;
            }
        }
        funcIndex = -1;
        return false;
    }

    public byte[] ReadBytes(int ptr, int len) {
        if (ptr < 0 || len < 0 || (long)ptr + len > Memory.Length) {
            throw new WasmTrapException($"Syscall memory read out of bounds (ptr={ptr}, len={len}, mem={Memory.Length}).");
        }
        if (len == 0) {
            return Array.Empty<byte>();
        }
        byte[] copy = new byte[len];
        Array.Copy(Memory, ptr, copy, 0, len);
        return copy;
    }

    public string ReadUtf8(int ptr, int len) {
        if (len == 0) {
            return string.Empty;
        }
        byte[] bytes = ReadBytes(ptr, len);
        return Encoding.UTF8.GetString(bytes);
    }

    public int WriteBytes(int ptr, byte[] src, int srcOffset, int len) {
        if (ptr < 0 || len < 0 || srcOffset < 0 || srcOffset + len > src.Length || (long)ptr + len > Memory.Length) {
            throw new WasmTrapException($"Syscall memory write out of bounds (ptr={ptr}, len={len}, mem={Memory.Length}).");
        }
        if (len > 0) {
            Array.Copy(src, srcOffset, Memory, ptr, len);
        }
        return len;
    }

    public int WriteUtf8(int ptr, int maxLen, string text) {
        if (maxLen <= 0 || string.IsNullOrEmpty(text)) {
            return 0;
        }
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        int toWrite = Math.Min(utf8.Length, maxLen);
        return WriteBytes(ptr, utf8, 0, toWrite);
    }
}
