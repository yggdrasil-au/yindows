#nullable enable
using System;
using System.Text;
using yggdrasilKernel.OS.Execution.X64;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Implements msvcrt / ucrtbase / vcruntime / api-ms-win-crt-* APIs
/// (heap, string/memory, printf, sandboxed FILE* streams, ctype, and CRT startup stubs).
/// </summary>
internal static class Win32CrtApi {
    internal static ulong Invoke(Win32SandboxEnvironment env, string fn, in Win32CallArgs a) {
        X64VirtualMemory mem = env.Memory;
        switch (fn) {
            case "malloc":
                return mem.AllocateHeap(unchecked((int)a.A1), false);
            case "calloc":
                return mem.AllocateHeap(unchecked((int)(a.A1 * a.A2)), true);
            case "realloc":
                return mem.AllocateHeap(unchecked((int)a.A2), false);
            case "free":
            case "_initterm":
            case "_initterm_e":
            case "atexit":
                return 0;
            case "memcpy":
            case "memmove": {
                int len = unchecked((int)a.A3);
                if (len > 0) {
                    byte[] tmp = mem.ReadBytes(a.A2, len);
                    mem.WriteBytes(a.A1, tmp, 0, len);
                }
                return a.A1;
            }
            case "memset":
                mem.FillBytes(a.A1, (byte)a.A2, unchecked((int)a.A3));
                return a.A1;
            case "memcmp": {
                int len = unchecked((int)a.A3);
                byte[] x = mem.ReadBytes(a.A1, len);
                byte[] y = mem.ReadBytes(a.A2, len);
                for (int i = 0; i < len; i++) {
                    if (x[i] != y[i]) { return unchecked((ulong)(long)(x[i] - y[i])); }
                }
                return 0;
            }
            case "memchr": {
                int len = unchecked((int)a.A3);
                byte target = (byte)a.A2;
                for (int i = 0; i < len; i++) {
                    if (mem.ReadU8(a.A1 + (ulong)i) == target) { return a.A1 + (ulong)i; }
                }
                return 0;
            }
            case "strlen":
                return (ulong)mem.ReadAsciiZ(a.A1).Length;
            case "strnlen":
                return (ulong)Math.Min(mem.ReadAsciiZ(a.A1, Math.Clamp(unchecked((int)a.A2), 0, 4096)).Length, unchecked((int)a.A2));
            case "wcslen":
                return (ulong)mem.ReadUtf16Z(a.A1).Length;
            case "strcpy":
                mem.WriteAsciiZ(a.A1, mem.ReadAsciiZ(a.A2));
                return a.A1;
            case "strncpy": {
                string s = mem.ReadAsciiZ(a.A2);
                int n = unchecked((int)a.A3);
                byte[] bytes = Encoding.UTF8.GetBytes(s);
                int copy = Math.Min(bytes.Length, n);
                if (copy > 0) { mem.WriteBytes(a.A1, bytes, 0, copy); }
                if (copy < n) { mem.FillBytes(a.A1 + (ulong)copy, 0, n - copy); }
                return a.A1;
            }
            case "strcat":
                mem.WriteAsciiZ(a.A1, mem.ReadAsciiZ(a.A1) + mem.ReadAsciiZ(a.A2));
                return a.A1;
            case "strcmp":
                return unchecked((ulong)(long)string.CompareOrdinal(mem.ReadAsciiZ(a.A1), mem.ReadAsciiZ(a.A2)));
            case "strncmp": {
                string s1 = mem.ReadAsciiZ(a.A1), s2 = mem.ReadAsciiZ(a.A2);
                int n = unchecked((int)a.A3);
                if (s1.Length > n) { s1 = s1.Substring(0, n); }
                if (s2.Length > n) { s2 = s2.Substring(0, n); }
                return unchecked((ulong)(long)string.CompareOrdinal(s1, s2));
            }
            case "_stricmp":
                return unchecked((ulong)(long)string.Compare(mem.ReadAsciiZ(a.A1), mem.ReadAsciiZ(a.A2), StringComparison.OrdinalIgnoreCase));
            case "strchr": {
                string s = mem.ReadAsciiZ(a.A1);
                int idx = s.IndexOf((char)(byte)a.A2);
                return idx >= 0 ? a.A1 + (ulong)idx : 0;
            }
            case "strrchr": {
                string s = mem.ReadAsciiZ(a.A1);
                int idx = s.LastIndexOf((char)(byte)a.A2);
                return idx >= 0 ? a.A1 + (ulong)idx : 0;
            }
            case "strstr": {
                string hay = mem.ReadAsciiZ(a.A1), needle = mem.ReadAsciiZ(a.A2);
                int idx = hay.IndexOf(needle, StringComparison.Ordinal);
                return idx >= 0 ? a.A1 + (ulong)idx : 0;
            }
            case "wcscpy":
                mem.WriteUtf16Z(a.A1, mem.ReadUtf16Z(a.A2));
                return a.A1;
            case "wcscmp":
                return unchecked((ulong)(long)string.CompareOrdinal(mem.ReadUtf16Z(a.A1), mem.ReadUtf16Z(a.A2)));
            case "puts":
                env.AppendStdout(mem.ReadAsciiZ(a.A1) + "\n");
                return 1;
            case "putchar":
                env.AppendStdout(((char)(byte)a.A1).ToString());
                return (byte)a.A1;
            case "fputs": {
                string t = mem.ReadAsciiZ(a.A1);
                if (a.A2 == env.IobArrayVa + 2 * 48) { env.AppendStderr(t); } else { env.AppendStdout(t); }
                return 1;
            }
            case "printf": {
                string s = FormatSimplePrintf(mem, mem.ReadAsciiZ(a.A1), a.A2, a.A3, a.A4, a.A5);
                env.AppendStdout(s);
                return (ulong)s.Length;
            }
            case "fprintf": {
                string s = FormatSimplePrintf(mem, mem.ReadAsciiZ(a.A2), a.A3, a.A4, a.A5, a.A6);
                if (a.A1 == env.IobArrayVa + 2 * 48) { env.AppendStderr(s); } else { env.AppendStdout(s); }
                return (ulong)s.Length;
            }
            case "sprintf": {
                string s = FormatSimplePrintf(mem, mem.ReadAsciiZ(a.A2), a.A3, a.A4, a.A5, a.A6);
                return (ulong)mem.WriteAsciiZ(a.A1, s);
            }
            case "snprintf":
            case "_snprintf": {
                string s = FormatSimplePrintf(mem, mem.ReadAsciiZ(a.A3), a.A4, a.A5, a.A6, a.A7);
                mem.WriteAsciiZBounded(a.A1, s, unchecked((int)a.A2));
                return (ulong)s.Length;
            }
            case "atoi":
            case "atol": {
                string s = mem.ReadAsciiZ(a.A1).Trim();
                return long.TryParse(s, out long v) ? unchecked((ulong)v) : 0UL;
            }
            case "strtol":
            case "strtoul": {
                string s = mem.ReadAsciiZ(a.A1).Trim();
                return long.TryParse(s, out long v) ? unchecked((ulong)v) : 0UL;
            }
            case "abs": {
                int v = unchecked((int)a.A1);
                return (uint)(v < 0 ? -v : v);
            }
            case "rand":
                return env.NextRandomU32() & 0x7FFFu;
            case "srand":
                env.SeedRng((uint)a.A1);
                return 0;
            case "time":
            case "_time64": {
                ulong sec = env.GetCurrentEpochMs() / 1000UL;
                if (a.A1 != 0) { mem.WriteU64(a.A1, sec); }
                return sec;
            }
            case "__acrt_iob_func":
                if (env.IobArrayVa == 0) {
                    env.IobArrayVa = mem.AllocateHeap(48 * 4, true);
                }
                return env.IobArrayVa + (a.A1 & 3UL) * 48UL;
            case "__p___argc":
                if (env.ArgcVa == 0) {
                    env.ArgcVa = mem.AllocateHeap(16, true);
                    mem.WriteU32(env.ArgcVa, 1u);
                }
                return env.ArgcVa;
            case "__p___argv":
                if (env.ArgvVa == 0) {
                    env.ArgvVa = mem.AllocateHeap(32, true);
                    ulong strPtr = mem.AllocateHeap(env.AppFileName.Length + 4, true);
                    mem.WriteAsciiZ(strPtr, env.AppFileName);
                    mem.WriteU64(env.ArgvVa, strPtr);
                }
                return env.ArgvVa;
            case "exit":
            case "_exit":
                throw new Win32ExitException(unchecked((int)a.A1));
            case "abort":
                throw new Win32ExitException(3);

            // --- Sandboxed FILE* streams ---
            case "fopen": {
                string path = mem.ReadAsciiZ(a.A1);
                string mode = mem.ReadAsciiZ(a.A2);
                bool write = mode.IndexOf('w') >= 0 || mode.IndexOf('a') >= 0 || mode.IndexOf('+') >= 0;
                uint disp = mode.IndexOf('w') >= 0 ? Win32SandboxEnvironment.CreateAlways
                    : (mode.IndexOf('a') >= 0 ? Win32SandboxEnvironment.OpenAlways : Win32SandboxEnvironment.OpenExisting);
                uint acc = Win32SandboxEnvironment.GenericRead | (write ? Win32SandboxEnvironment.GenericWrite : 0u);
                ulong h = env.OpenSandboxedFile(path, acc, disp);
                if (h == Win32SandboxEnvironment.InvalidHandleValue || !env.Handles.TryGetValue(h, out OpenWin32File? file)) {
                    return 0;
                }
                env.Handles.Remove(h);
                if (mode.IndexOf('a') >= 0 && env.FileSystem.FileExists(file.HostPath)) {
                    file.Position = (int)Math.Min(int.MaxValue, env.FileSystem.GetFileLength(file.HostPath));
                }
                ulong fp = mem.AllocateHeap(48, true);
                if (fp == 0) { return 0; }
                env.CrtFiles[fp] = file;
                return fp;
            }
            case "fclose":
                return env.CrtFiles.Remove(a.A1) ? 0UL : unchecked((ulong)(-1L));
            case "fwrite": {
                int sz = unchecked((int)(a.A2 * a.A3));
                if (sz <= 0) { return 0; }
                byte[] bytes = mem.ReadBytes(a.A1, sz);
                if (!env.CrtFiles.TryGetValue(a.A4, out OpenWin32File? file)) {
                    if (a.A4 == env.IobArrayVa + 2 * 48) { env.AppendStderr(Encoding.UTF8.GetString(bytes)); }
                    else { env.AppendStdout(Encoding.UTF8.GetString(bytes)); }
                    return a.A3;
                }
                ulong tmp = mem.AllocateHeap(8, true);
                env.WriteToSandboxedFile(file, bytes, tmp);
                uint written = mem.ReadU32(tmp);
                return a.A2 > 0 ? written / a.A2 : 0;
            }
            case "fread": {
                int sz = unchecked((int)(a.A2 * a.A3));
                if (sz <= 0 || !env.CrtFiles.TryGetValue(a.A4, out OpenWin32File? file)) { return 0; }
                ulong tmp = mem.AllocateHeap(8, true);
                env.ReadFromSandboxedFile(file, a.A1, sz, tmp);
                uint read = mem.ReadU32(tmp);
                if (read == 0) { file.IsEof = true; }
                return a.A2 > 0 ? read / a.A2 : 0;
            }
            case "fseek": {
                if (!env.CrtFiles.TryGetValue(a.A1, out OpenWin32File? file)) { return unchecked((ulong)(-1L)); }
                long len = env.FileSystem.FileExists(file.HostPath) ? env.FileSystem.GetFileLength(file.HostPath) : 0;
                long next = unchecked((int)a.A3) switch {
                    0 => unchecked((long)a.A2),
                    1 => file.Position + unchecked((long)a.A2),
                    2 => len + unchecked((long)a.A2),
                    _ => -1,
                };
                if (next < 0) { return unchecked((ulong)(-1L)); }
                file.Position = (int)Math.Min(int.MaxValue, next);
                file.IsEof = false;
                return 0;
            }
            case "ftell":
                return env.CrtFiles.TryGetValue(a.A1, out OpenWin32File? tf) ? (ulong)tf.Position : unchecked((ulong)(-1L));
            case "fflush":
                return 0;
            case "feof":
                return env.CrtFiles.TryGetValue(a.A1, out OpenWin32File? ef) && ef.IsEof ? 1UL : 0UL;
            case "ferror":
                return 0;
            case "fgetc": {
                if (!env.CrtFiles.TryGetValue(a.A1, out OpenWin32File? gf)) { return unchecked((ulong)(-1L)); }
                ulong buf = mem.AllocateHeap(8, true);
                ulong cnt = mem.AllocateHeap(8, true);
                env.ReadFromSandboxedFile(gf, buf, 1, cnt);
                if (mem.ReadU32(cnt) == 0) { gf.IsEof = true; return unchecked((ulong)(-1L)); }
                return mem.ReadU8(buf);
            }
            case "fputc": {
                if (!env.CrtFiles.TryGetValue(a.A2, out OpenWin32File? pf)) {
                    env.AppendStdout(((char)(byte)a.A1).ToString());
                    return (byte)a.A1;
                }
                env.WriteToSandboxedFile(pf, new byte[] { (byte)a.A1 }, 0);
                return (byte)a.A1;
            }
            case "remove":
                return Win32Kernel32Api.Invoke(env, "DeleteFileA", a.A1, 0, 0, 0, 0, 0, 0) != 0 ? 0UL : unchecked((ulong)(-1L));
            case "rename":
                return Win32Kernel32Api.Invoke(env, "MoveFileA", a.A1, a.A2, 0, 0, 0, 0, 0) != 0 ? 0UL : unchecked((ulong)(-1L));

            // --- ctype & wide string helpers ---
            case "isalpha": { char c = (char)(byte)a.A1; return ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) ? 1UL : 0UL; }
            case "isdigit": { char c = (char)(byte)a.A1; return (c >= '0' && c <= '9') ? 1UL : 0UL; }
            case "isalnum": { char c = (char)(byte)a.A1; return ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) ? 1UL : 0UL; }
            case "isspace": { char c = (char)(byte)a.A1; return (c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\v' || c == '\f') ? 1UL : 0UL; }
            case "isupper": { char c = (char)(byte)a.A1; return (c >= 'A' && c <= 'Z') ? 1UL : 0UL; }
            case "islower": { char c = (char)(byte)a.A1; return (c >= 'a' && c <= 'z') ? 1UL : 0UL; }
            case "toupper": { char c = (char)(byte)a.A1; return (c >= 'a' && c <= 'z') ? (ulong)(c - 32) : (byte)a.A1; }
            case "tolower": { char c = (char)(byte)a.A1; return (c >= 'A' && c <= 'Z') ? (ulong)(c + 32) : (byte)a.A1; }
            case "wcsncmp": {
                string s1 = mem.ReadUtf16Z(a.A1), s2 = mem.ReadUtf16Z(a.A2);
                int n = unchecked((int)a.A3);
                if (s1.Length > n) { s1 = s1.Substring(0, n); }
                if (s2.Length > n) { s2 = s2.Substring(0, n); }
                return unchecked((ulong)(long)string.CompareOrdinal(s1, s2));
            }
            case "_wcsicmp":
                return unchecked((ulong)(long)string.Compare(mem.ReadUtf16Z(a.A1), mem.ReadUtf16Z(a.A2), StringComparison.OrdinalIgnoreCase));
            case "wcscat":
                mem.WriteUtf16Z(a.A1, mem.ReadUtf16Z(a.A1) + mem.ReadUtf16Z(a.A2));
                return a.A1;
            case "wcschr": {
                string s = mem.ReadUtf16Z(a.A1);
                int idx = s.IndexOf((char)(ushort)a.A2);
                return idx >= 0 ? a.A1 + (ulong)(idx * 2) : 0;
            }
            case "wcsrchr": {
                string s = mem.ReadUtf16Z(a.A1);
                int idx = s.LastIndexOf((char)(ushort)a.A2);
                return idx >= 0 ? a.A1 + (ulong)(idx * 2) : 0;
            }
            case "wcsstr": {
                string h = mem.ReadUtf16Z(a.A1), n = mem.ReadUtf16Z(a.A2);
                int idx = h.IndexOf(n, StringComparison.Ordinal);
                return idx >= 0 ? a.A1 + (ulong)(idx * 2) : 0;
            }
            case "_errno":
                if (env.CrtErrnoVa == 0) { env.CrtErrnoVa = mem.AllocateHeap(16, true); }
                return env.CrtErrnoVa;
            case "getenv": {
                string k = mem.ReadAsciiZ(a.A1);
                if (!env.Env.TryGetValue(k, out string? v) || v is null) { return 0; }
                ulong p = mem.AllocateHeap(v.Length + 4, true);
                if (p != 0) { mem.WriteAsciiZ(p, v); }
                return p;
            }
            case "_getcwd":
                mem.WriteAsciiZBounded(a.A1, env.CurrentDir, Math.Max(4, unchecked((int)a.A2)));
                return a.A1;
            case "_chdir":
                return Win32Kernel32Api.Invoke(env, "SetCurrentDirectoryA", a.A1, 0, 0, 0, 0, 0, 0) != 0 ? 0UL : unchecked((ulong)(-1L));
            case "_mkdir":
                return Win32Kernel32Api.Invoke(env, "CreateDirectoryA", a.A1, 0, 0, 0, 0, 0, 0) != 0 ? 0UL : unchecked((ulong)(-1L));
            case "_rmdir":
                return Win32Kernel32Api.Invoke(env, "RemoveDirectoryA", a.A1, 0, 0, 0, 0, 0, 0) != 0 ? 0UL : unchecked((ulong)(-1L));
            case "_access":
                return Win32Kernel32Api.Invoke(env, "GetFileAttributesA", a.A1, 0, 0, 0, 0, 0, 0) != 0xFFFF_FFFFu ? 0UL : unchecked((ulong)(-1L));

            default:
                throw new Win32TrapException($"Unimplemented CRT import '{fn}'.");
        }
    }

    internal static string FormatSimplePrintf(X64VirtualMemory mem, string fmt, ulong p1, ulong p2, ulong p3, ulong p4) {
        ulong[] args = { p1, p2, p3, p4 };
        int ai = 0;
        StringBuilder sb = new();
        for (int i = 0; i < fmt.Length; i++) {
            if (fmt[i] != '%' || i + 1 >= fmt.Length) {
                sb.Append(fmt[i]);
                continue;
            }
            i++;
            if (fmt[i] == '%') { sb.Append('%'); continue; }
            bool isLong = false;
            if (fmt[i] == 'l') {
                isLong = true;
                i++;
                if (i < fmt.Length && fmt[i] == 'l') { i++; }
            }
            if (i >= fmt.Length) { break; }
            char spec = fmt[i];
            ulong arg = ai < args.Length ? args[ai++] : 0UL;
            switch (spec) {
                case 'd':
                case 'i':
                    sb.Append(isLong ? unchecked((long)arg).ToString() : unchecked((int)arg).ToString());
                    break;
                case 'u':
                    sb.Append(isLong ? arg.ToString() : ((uint)arg).ToString());
                    break;
                case 'x':
                    sb.Append(isLong ? arg.ToString("x") : ((uint)arg).ToString("x"));
                    break;
                case 'X':
                    sb.Append(isLong ? arg.ToString("X") : ((uint)arg).ToString("X"));
                    break;
                case 'p':
                    sb.Append("0x").Append(arg.ToString("X16"));
                    break;
                case 's':
                    sb.Append(arg != 0 ? mem.ReadAsciiZ(arg) : "(null)");
                    break;
                case 'c':
                    sb.Append((char)(byte)arg);
                    break;
                default:
                    sb.Append('%').Append(spec);
                    break;
            }
        }
        return sb.ToString();
    }
}
