#nullable enable

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Packed MS x64 ABI argument snapshot passed to Win32 API handlers
/// (RCX, RDX, R8, R9, plus stack slots 5..9).
/// </summary>
internal readonly struct Win32CallArgs {
    public Win32CallArgs(
        ulong a1,
        ulong a2,
        ulong a3,
        ulong a4,
        ulong a5,
        ulong a6,
        ulong a7,
        ulong a8,
        ulong a9
    ) {
        A1 = a1;
        A2 = a2;
        A3 = a3;
        A4 = a4;
        A5 = a5;
        A6 = a6;
        A7 = a7;
        A8 = a8;
        A9 = a9;
    }

    public ulong A1 { get; }
    public ulong A2 { get; }
    public ulong A3 { get; }
    public ulong A4 { get; }
    public ulong A5 { get; }
    public ulong A6 { get; }
    public ulong A7 { get; }
    public ulong A8 { get; }
    public ulong A9 { get; }
}
