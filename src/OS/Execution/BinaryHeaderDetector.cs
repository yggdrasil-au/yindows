#nullable enable
using System;
using System.IO;
using System.Text;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.Execution;

public sealed class BinaryHeaderDetector : IExecutableFormatDetector {
    public const int MaxHeaderBytes = 4096;
    private const string YappManifestMagic = "# YAPP-MANIFEST";
    private const string LogSource = "BinaryDetector";

    private readonly IFileSystemService? _fileSystem;
    private readonly IKernelLog? _log;

    public BinaryHeaderDetector(IFileSystemService? fileSystem = null, IKernelLog? log = null) {
        _fileSystem = fileSystem;
        _log = log;
    }

    public ExecutableProbeInfo InspectFile(string path) {
        string safePath = path ?? string.Empty;
        if (_fileSystem is null) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                "Unknown",
                "None",
                false,
                "No file system service configured."
            );
        }

        if (string.IsNullOrWhiteSpace(safePath)) {
            return new ExecutableProbeInfo(
                string.Empty,
                ExecutableFormat.Unknown,
                "Unknown",
                "None",
                false,
                "Executable path is empty."
            );
        }

        try {
            if (!_fileSystem.FileExists(safePath)) {
                return new ExecutableProbeInfo(
                    safePath,
                    ExecutableFormat.Unknown,
                    "Unknown",
                    "None",
                    false,
                    "File not found."
                );
            }

            byte[] headerBytes = _fileSystem.ReadHeaderBytes(safePath, MaxHeaderBytes);
            return InspectHeader(safePath, headerBytes);
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"I/O error inspecting '{safePath}': {exception.Message}");
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                "Unknown",
                "None",
                false,
                $"I/O error reading executable header: {exception.Message}"
            );
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied inspecting '{safePath}': {exception.Message}");
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                "Unknown",
                "None",
                false,
                $"Access denied reading executable header: {exception.Message}"
            );
        }
    }

    public ExecutableProbeInfo InspectHeader(string path, byte[] headerBytes) {
        string safePath = path ?? string.Empty;
        if (headerBytes is null || headerBytes.Length == 0) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                "Unknown",
                "None",
                false,
                "File or header buffer is empty."
            );
        }

        int len = Math.Min(headerBytes.Length, MaxHeaderBytes);

        if (len >= 4
            && headerBytes[0] == 0x00
            && headerBytes[1] == 0x61
            && headerBytes[2] == 0x73
            && headerBytes[3] == 0x6D) {
            return InspectWasmHeader(safePath, headerBytes, len);
        }

        if (len >= 4
            && headerBytes[0] == 0x7F
            && headerBytes[1] == (byte)'E'
            && headerBytes[2] == (byte)'L'
            && headerBytes[3] == (byte)'F') {
            return InspectElfHeader(safePath, headerBytes, len);
        }

        if (len >= 2
            && headerBytes[0] == (byte)'M'
            && headerBytes[1] == (byte)'Z') {
            return InspectPeHeader(safePath, headerBytes, len);
        }

        if (TryInspectYappManifest(safePath, headerBytes, len, out ExecutableProbeInfo manifestInfo)) {
            return manifestInfo;
        }

        return new ExecutableProbeInfo(
            safePath,
            ExecutableFormat.Unknown,
            "Unknown",
            "None",
            false,
            "Unrecognized executable format."
        );
    }

    private static ExecutableProbeInfo InspectWasmHeader(string safePath, byte[] data, int len) {
        if (len < 8) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Wasm,
                "wasm32",
                "WebAssembly 1.0",
                false,
                "Truncated WebAssembly header (< 8 bytes)."
            );
        }

        uint version = ReadUInt32Le(data, 4);
        if (version != 1u) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Wasm,
                "wasm32",
                "WebAssembly",
                false,
                $"Unsupported WebAssembly version {version} (expected 1)."
            );
        }

        return new ExecutableProbeInfo(
            safePath,
            ExecutableFormat.Wasm,
            "wasm32",
            "WebAssembly 1.0",
            true,
            "Valid WebAssembly 1.0 binary module."
        );
    }

    private static ExecutableProbeInfo InspectElfHeader(string safePath, byte[] data, int len) {
        if (len < 6) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                "Unknown",
                "Linux/POSIX ELF",
                false,
                "Truncated ELF identification header."
            );
        }

        byte eiClass = data[4];
        ExecutableFormat format = eiClass switch {
            1 => ExecutableFormat.Elf32,
            2 => ExecutableFormat.Elf64,
            _ => ExecutableFormat.Unknown,
        };

        if (format == ExecutableFormat.Unknown) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                "Unknown",
                "Linux/POSIX ELF",
                false,
                $"Unsupported ELF class (0x{eiClass:X2})."
            );
        }

        byte eiData = data[5];
        if (eiData != 1 && eiData != 2) {
            return new ExecutableProbeInfo(
                safePath,
                format,
                "Unknown",
                "Linux/POSIX ELF",
                false,
                $"Unsupported ELF byte order (0x{eiData:X2})."
            );
        }

        bool littleEndian = eiData == 1;
        int requiredSize = eiClass == 2 ? 64 : 52;
        if (len < requiredSize) {
            string partialArch = len >= 20
                ? MapElfMachine(ReadUInt16(data, 18, littleEndian))
                : "Unknown";
            return new ExecutableProbeInfo(
                safePath,
                format,
                partialArch,
                "Linux/POSIX ELF",
                false,
                $"Truncated ELF header ({len} < {requiredSize} bytes)."
            );
        }

        ushort elfType = ReadUInt16(data, 16, littleEndian);
        ushort machine = ReadUInt16(data, 18, littleEndian);
        string arch = MapElfMachine(machine);
        string subsystem = elfType switch {
            1 => "ELF Relocatable",
            2 => "ELF Executable",
            3 => "ELF Shared Object",
            4 => "ELF Core",
            _ => "Linux/POSIX ELF",
        };

        return new ExecutableProbeInfo(
            safePath,
            format,
            arch,
            subsystem,
            true,
            $"Valid {format} header."
        );
    }

    private static ExecutableProbeInfo InspectPeHeader(string safePath, byte[] data, int len) {
        if (len < 64) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                "Unknown",
                "Windows PE",
                false,
                "Truncated DOS MZ header."
            );
        }

        uint eLfaNew = ReadUInt32Le(data, 0x3C);
        if (eLfaNew < 64u || (ulong)eLfaNew + 26UL > (ulong)len) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                "Unknown",
                "Windows PE",
                false,
                $"PE e_lfanew (0x{eLfaNew:X8}) is out of bounds for {len}-byte header."
            );
        }

        int peOffset = (int)eLfaNew;
        if (data[peOffset] != (byte)'P'
            || data[peOffset + 1] != (byte)'E'
            || data[peOffset + 2] != 0
            || data[peOffset + 3] != 0) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                "Unknown",
                "Windows PE",
                false,
                "Missing PE\\0\\0 signature at e_lfanew."
            );
        }

        ushort machine = ReadUInt16Le(data, peOffset + 4);
        ushort sizeOfOptionalHeader = ReadUInt16Le(data, peOffset + 20);
        string arch = MapPeMachine(machine);

        if (sizeOfOptionalHeader < 2 || (ulong)peOffset + 26UL > (ulong)len) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                arch,
                "Windows PE",
                false,
                "PE optional header is missing or truncated."
            );
        }

        ushort optMagic = ReadUInt16Le(data, peOffset + 24);
        ExecutableFormat format = optMagic switch {
            0x010B => ExecutableFormat.Pe32,
            0x020B => ExecutableFormat.Pe32Plus,
            _ => ExecutableFormat.Unknown,
        };

        if (format == ExecutableFormat.Unknown) {
            return new ExecutableProbeInfo(
                safePath,
                ExecutableFormat.Unknown,
                arch,
                "Windows PE",
                false,
                $"Unsupported PE optional header magic (0x{optMagic:X4})."
            );
        }

        string subsystem = "Windows PE";
        if (sizeOfOptionalHeader >= 70 && (ulong)peOffset + 24UL + 70UL <= (ulong)len) {
            ushort subValue = ReadUInt16Le(data, peOffset + 24 + 68);
            subsystem = subValue switch {
                1 => "Windows Native",
                2 => "Windows GUI",
                3 => "Windows CUI",
                9 => "Windows CE",
                10 => "EFI Application",
                _ => $"Windows Subsystem {subValue}",
            };
        }

        return new ExecutableProbeInfo(
            safePath,
            format,
            arch,
            subsystem,
            true,
            $"Valid {format} header."
        );
    }

    private static bool TryInspectYappManifest(
        string safePath,
        byte[] data,
        int len,
        out ExecutableProbeInfo probeInfo
    ) {
        int startOffset = 0;
        if (len >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) {
            startOffset = 3;
        }

        string text = Encoding.UTF8.GetString(data, startOffset, len - startOffset);
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        if (lines.Length == 0 || !lines[0].Trim().Equals(YappManifestMagic, StringComparison.Ordinal)) {
            probeInfo = default!;
            return false;
        }

        string arch = "Neutral";
        string subsystem = "Yggdrasil Native Package";
        for (int index = 1; index < lines.Length; index++) {
            string line = lines[index].Trim();
            if (line.StartsWith("arch=", StringComparison.OrdinalIgnoreCase)) {
                string val = line.Substring(5).Trim();
                if (val.Length > 0) {
                    arch = val;
                }
            } else if (line.StartsWith("subsystem=", StringComparison.OrdinalIgnoreCase)) {
                string val = line.Substring(10).Trim();
                if (val.Length > 0) {
                    subsystem = val;
                }
            }
        }

        probeInfo = new ExecutableProbeInfo(
            safePath,
            ExecutableFormat.YggdrasilNativeManifest,
            arch,
            subsystem,
            true,
            "Valid Yggdrasil native package manifest."
        );
        return true;
    }

    private static ushort ReadUInt16(byte[] data, int offset, bool littleEndian) {
        if (littleEndian) {
            return ReadUInt16Le(data, offset);
        }
        return (ushort)((data[offset] << 8) | data[offset + 1]);
    }

    private static ushort ReadUInt16Le(byte[] data, int offset) {
        return (ushort)(data[offset] | (data[offset + 1] << 8));
    }

    private static uint ReadUInt32Le(byte[] data, int offset) {
        return (uint)(data[offset]
            | (data[offset + 1] << 8)
            | (data[offset + 2] << 16)
            | (data[offset + 3] << 24));
    }

    private static string MapPeMachine(ushort machine) {
        return machine switch {
            0x014C => "x86",
            0x8664 => "x86-64",
            0xAA64 => "ARM64",
            0x01C0 => "ARM",
            0x01C4 => "ARM Thumb-2",
            _ => $"Machine(0x{machine:X4})",
        };
    }

    private static string MapElfMachine(ushort machine) {
        return machine switch {
            0x03 => "x86",
            0x3E => "x86-64",
            0x28 => "ARM",
            0xB7 => "ARM64",
            0xF3 => "RISC-V",
            _ => $"Machine(0x{machine:X4})",
        };
    }
}
