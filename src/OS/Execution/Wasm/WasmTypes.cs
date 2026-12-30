#nullable enable
using System;

namespace yggdrasilKernel.OS.Execution.Wasm;

public enum WasmValType : byte {
    Void = 0x40,
    F64 = 0x7C,
    F32 = 0x7D,
    I64 = 0x7E,
    I32 = 0x7F,
}

public readonly struct WasmValue {
    public readonly long Bits;
    public readonly WasmValType Type;

    public WasmValue(long bits, WasmValType type) {
        Bits = bits;
        Type = type;
    }

    public static WasmValue FromI32(int value) => new((uint)value, WasmValType.I32);
    public static WasmValue FromU32(uint value) => new(value, WasmValType.I32);
    public static WasmValue FromI64(long value) => new(value, WasmValType.I64);
    public static WasmValue FromU64(ulong value) => new(unchecked((long)value), WasmValType.I64);
    public static WasmValue FromF32(float value) => new((uint)BitConverter.SingleToInt32Bits(value), WasmValType.F32);
    public static WasmValue FromF64(double value) => new(BitConverter.DoubleToInt64Bits(value), WasmValType.F64);

    public int AsI32() => unchecked((int)Bits);
    public uint AsU32() => unchecked((uint)Bits);
    public long AsI64() => Bits;
    public ulong AsU64() => unchecked((ulong)Bits);
    public float AsF32() => BitConverter.Int32BitsToSingle(unchecked((int)Bits));
    public double AsF64() => BitConverter.Int64BitsToDouble(Bits);
}

public enum WasmImportKind : byte {
    Function = 0x00,
    Table = 0x01,
    Memory = 0x02,
    Global = 0x03,
}

public enum WasmExportKind : byte {
    Function = 0x00,
    Table = 0x01,
    Memory = 0x02,
    Global = 0x03,
}

public sealed class WasmFuncType {
    public WasmFuncType(WasmValType[] paramTypes, WasmValType[] resultTypes) {
        ParamTypes = paramTypes;
        ResultTypes = resultTypes;
    }

    public WasmValType[] ParamTypes { get; }
    public WasmValType[] ResultTypes { get; }
}

public sealed class WasmImport {
    public WasmImport(string moduleName, string fieldName, WasmImportKind kind, int typeIndex) {
        ModuleName = moduleName;
        FieldName = fieldName;
        Kind = kind;
        TypeIndex = typeIndex;
    }

    public string ModuleName { get; }
    public string FieldName { get; }
    public WasmImportKind Kind { get; }
    public int TypeIndex { get; }
}

public sealed class WasmExport {
    public WasmExport(string name, WasmExportKind kind, int index) {
        Name = name;
        Kind = kind;
        Index = index;
    }

    public string Name { get; }
    public WasmExportKind Kind { get; }
    public int Index { get; }
}

public sealed class WasmGlobalDef {
    public WasmGlobalDef(WasmValType valType, bool isMutable, long initBits) {
        ValType = valType;
        IsMutable = isMutable;
        InitBits = initBits;
    }

    public WasmValType ValType { get; }
    public bool IsMutable { get; }
    public long InitBits { get; }
}

public sealed class WasmDataSegment {
    public WasmDataSegment(int memoryOffset, byte[] data) {
        MemoryOffset = memoryOffset;
        Data = data;
    }

    public int MemoryOffset { get; }
    public byte[] Data { get; }
}

public sealed class WasmElementSegment {
    public WasmElementSegment(int tableOffset, int[] funcIndices) {
        TableOffset = tableOffset;
        FuncIndices = funcIndices;
    }

    public int TableOffset { get; }
    public int[] FuncIndices { get; }
}

public sealed class WasmFunctionBody {
    public WasmFunctionBody(
        WasmValType[] locals,
        byte[] code,
        int[] endTargets,
        int[] elseTargets
    ) {
        Locals = locals;
        Code = code;
        EndTargets = endTargets;
        ElseTargets = elseTargets;
    }

    public WasmValType[] Locals { get; }
    public byte[] Code { get; }
    public int[] EndTargets { get; }
    public int[] ElseTargets { get; }
}

public sealed class WasmModule {
    public WasmFuncType[] Types { get; set; } = Array.Empty<WasmFuncType>();
    public WasmImport[] Imports { get; set; } = Array.Empty<WasmImport>();
    public int[] FunctionTypeIndices { get; set; } = Array.Empty<int>();
    public WasmFunctionBody[] Bodies { get; set; } = Array.Empty<WasmFunctionBody>();
    public int TableInitialSize { get; set; }
    public int TableMaxSize { get; set; }
    public bool HasMemory { get; set; }
    public int MemoryInitialPages { get; set; }
    public int MemoryMaxPages { get; set; } = 64;
    public WasmGlobalDef[] Globals { get; set; } = Array.Empty<WasmGlobalDef>();
    public WasmExport[] Exports { get; set; } = Array.Empty<WasmExport>();
    public int? StartFunctionIndex { get; set; }
    public WasmElementSegment[] Elements { get; set; } = Array.Empty<WasmElementSegment>();
    public WasmDataSegment[] DataSegments { get; set; } = Array.Empty<WasmDataSegment>();
    public int ImportedFunctionCount { get; set; }
}

public sealed class WasmTrapException : Exception {
    public WasmTrapException(string message) : base(message) { }
}

public sealed class WasmExitException : Exception {
    public WasmExitException(int exitCode) : base($"Process exited with code {exitCode}.") {
        ExitCode = exitCode;
    }

    public int ExitCode { get; }
}
