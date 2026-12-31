#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.Execution.Win32;

/// <summary>
/// Private per-sandbox Windows Registry hive stored under
/// C:\Yindows\Compat\Windows\&lt;SandboxId&gt;\reg\sandbox.reg.
/// Never touches the host YggdrasilOS OsRegistry.
/// </summary>
public sealed class Win32SandboxRegistry {
    public const ulong HkeyClassesRoot = 0x8000_0000UL;
    public const ulong HkeyCurrentUser = 0x8000_0001UL;
    public const ulong HkeyLocalMachine = 0x8000_0002UL;
    public const ulong HkeyUsers = 0x8000_0003UL;
    public const ulong HkeyCurrentConfig = 0x8000_0005UL;

    public const uint RegNone = 0;
    public const uint RegSz = 1;
    public const uint RegExpandSz = 2;
    public const uint RegBinary = 3;
    public const uint RegDword = 4;
    public const uint RegMultiSz = 7;
    public const uint RegQword = 11;

    private sealed class RegEntry {
        public RegEntry(uint type, byte[] data) {
            Type = type;
            Data = data;
        }
        public uint Type { get; set; }
        public byte[] Data { get; set; }
    }

    private readonly string _hivePath;
    private readonly IFileSystemService _fileSystem;
    private readonly ISystemVolumeService _volumes;
    private readonly Dictionary<string, Dictionary<string, RegEntry>> _keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ulong, string> _handles = new();
    private ulong _nextHandle = 0x4000UL;
    private bool _loaded;

    public Win32SandboxRegistry(string sandboxRoot, IFileSystemService fileSystem, ISystemVolumeService volumes) {
        _hivePath = sandboxRoot + @"reg\sandbox.reg";
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        SeedDefaults();
    }

    public string HivePath => _hivePath;

    private void SeedDefaults() {
        EnsureKeyPath(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        SetValueInternal(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName", RegSz, Encoding.UTF8.GetBytes("YggdrasilOS Win32 Sandbox\0"));
        SetValueInternal(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild", RegSz, Encoding.UTF8.GetBytes("19045\0"));
        SetValueInternal(@"HKCU\Software", string.Empty, RegNone, Array.Empty<byte>());
    }

    private void EnsureLoaded() {
        if (_loaded) {
            return;
        }
        _loaded = true;
        try {
            if (!_fileSystem.FileExists(_hivePath)) {
                return;
            }
            string text = _fileSystem.ReadAllText(_hivePath);
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++) {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) {
                    continue;
                }
                string[] parts = line.Split('|');
                if (parts.Length < 1) {
                    continue;
                }
                string keyPath = parts[0];
                EnsureKeyPath(keyPath);
                if (parts.Length >= 4) {
                    string valName = UnescapeField(parts[1]);
                    if (uint.TryParse(parts[2], out uint regType)) {
                        byte[] data = parts[3].Length > 0 ? Convert.FromBase64String(parts[3]) : Array.Empty<byte>();
                        SetValueInternal(keyPath, valName, regType, data);
                    }
                }
            }
        } catch (IOException) {
            // Keep defaults if unreadable.
        } catch (FormatException) {
            // Ignore malformed lines.
        }
    }

    private void Save() {
        if (_volumes.IsDriveReadOnly(_hivePath)) {
            return;
        }
        try {
            int sep = _hivePath.LastIndexOf('\\');
            if (sep > 2) {
                _fileSystem.EnsureDirectory(_hivePath.Substring(0, sep));
            }
            StringBuilder sb = new();
            sb.Append("# YREG01 Win32 Sandbox Private Hive\n");
            foreach (KeyValuePair<string, Dictionary<string, RegEntry>> kv in _keys) {
                if (kv.Value.Count == 0) {
                    sb.Append(kv.Key).Append('\n');
                    continue;
                }
                foreach (KeyValuePair<string, RegEntry> val in kv.Value) {
                    sb.Append(kv.Key)
                        .Append('|')
                        .Append(EscapeField(val.Key))
                        .Append('|')
                        .Append(val.Value.Type)
                        .Append('|')
                        .Append(val.Value.Data.Length > 0 ? Convert.ToBase64String(val.Value.Data) : string.Empty)
                        .Append('\n');
                }
            }
            _fileSystem.WriteAllText(_hivePath, sb.ToString());
        } catch (IOException) {
            // Ignore persistence errors in volatile/read-only runs.
        } catch (UnauthorizedAccessException) {
            // Ignore persistence errors in restricted runs.
        }
    }

    public uint OpenKey(ulong rootHandle, string subKey, out ulong outHandle) {
        EnsureLoaded();
        outHandle = 0;
        if (!TryResolveFullPath(rootHandle, subKey, out string fullPath)) {
            return 6; // ERROR_INVALID_HANDLE
        }
        if (!_keys.ContainsKey(fullPath)) {
            return 2; // ERROR_FILE_NOT_FOUND
        }
        outHandle = AllocateHandle(fullPath);
        return 0;
    }

    public uint CreateKey(ulong rootHandle, string subKey, out ulong outHandle, out uint disposition) {
        EnsureLoaded();
        outHandle = 0;
        disposition = 0;
        if (!TryResolveFullPath(rootHandle, subKey, out string fullPath)) {
            return 6;
        }
        bool existed = _keys.ContainsKey(fullPath);
        EnsureKeyPath(fullPath);
        disposition = existed ? 2u : 1u; // REG_OPENED_EXISTING_KEY : REG_CREATED_NEW_KEY
        if (!existed) {
            Save();
        }
        outHandle = AllocateHandle(fullPath);
        return 0;
    }

    public uint SetValue(ulong hKey, string valueName, uint type, byte[] data) {
        EnsureLoaded();
        if (!TryResolveHandlePath(hKey, out string keyPath)) {
            return 6;
        }
        EnsureKeyPath(keyPath);
        SetValueInternal(keyPath, valueName ?? string.Empty, type, data ?? Array.Empty<byte>());
        Save();
        return 0;
    }

    public uint QueryValue(ulong hKey, string valueName, out uint type, out byte[] data) {
        EnsureLoaded();
        type = RegNone;
        data = Array.Empty<byte>();
        if (!TryResolveHandlePath(hKey, out string keyPath)) {
            return 6;
        }
        if (!_keys.TryGetValue(keyPath, out Dictionary<string, RegEntry>? vals)) {
            return 2;
        }
        if (!vals.TryGetValue(valueName ?? string.Empty, out RegEntry? entry)) {
            return 2;
        }
        type = entry.Type;
        data = entry.Data;
        return 0;
    }

    public uint DeleteValue(ulong hKey, string valueName) {
        EnsureLoaded();
        if (!TryResolveHandlePath(hKey, out string keyPath)) {
            return 6;
        }
        if (!_keys.TryGetValue(keyPath, out Dictionary<string, RegEntry>? vals)) {
            return 2;
        }
        if (!vals.Remove(valueName ?? string.Empty)) {
            return 2;
        }
        Save();
        return 0;
    }

    public uint DeleteKey(ulong rootHandle, string subKey) {
        EnsureLoaded();
        if (!TryResolveFullPath(rootHandle, subKey, out string fullPath)) {
            return 6;
        }
        if (!_keys.Remove(fullPath)) {
            return 2;
        }
        Save();
        return 0;
    }

    public uint EnumKey(ulong hKey, uint index, out string subKeyName) {
        EnsureLoaded();
        subKeyName = string.Empty;
        if (!TryResolveHandlePath(hKey, out string keyPath)) {
            return 6;
        }
        string prefix = keyPath.TrimEnd('\\') + "\\";
        List<string> children = new();
        foreach (string k in _keys.Keys) {
            if (!k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                continue;
            }
            string rem = k.Substring(prefix.Length);
            int slash = rem.IndexOf('\\');
            string child = slash >= 0 ? rem.Substring(0, slash) : rem;
            if (child.Length == 0) {
                continue;
            }
            bool exists = false;
            for (int i = 0; i < children.Count; i++) {
                if (string.Equals(children[i], child, StringComparison.OrdinalIgnoreCase)) {
                    exists = true;
                    break;
                }
            }
            if (!exists) {
                children.Add(child);
            }
        }
        if (index >= (uint)children.Count) {
            return 259; // ERROR_NO_MORE_ITEMS
        }
        subKeyName = children[(int)index];
        return 0;
    }

    public uint EnumValue(ulong hKey, uint index, out string valueName, out uint type, out byte[] data) {
        EnsureLoaded();
        valueName = string.Empty;
        type = RegNone;
        data = Array.Empty<byte>();
        if (!TryResolveHandlePath(hKey, out string keyPath)) {
            return 6;
        }
        if (!_keys.TryGetValue(keyPath, out Dictionary<string, RegEntry>? vals)) {
            return 259;
        }
        uint cur = 0;
        foreach (KeyValuePair<string, RegEntry> kv in vals) {
            if (cur == index) {
                valueName = kv.Key;
                type = kv.Value.Type;
                data = kv.Value.Data;
                return 0;
            }
            cur++;
        }
        return 259; // ERROR_NO_MORE_ITEMS
    }

    public uint CloseKey(ulong hKey) {
        if (IsRootHandle(hKey)) {
            return 0;
        }
        return _handles.Remove(hKey) ? 0u : 6u;
    }

    private ulong AllocateHandle(string fullPath) {
        ulong h = _nextHandle++;
        _handles[h] = fullPath;
        return h;
    }

    private void EnsureKeyPath(string fullPath) {
        string norm = fullPath.TrimEnd('\\');
        if (!_keys.ContainsKey(norm)) {
            _keys[norm] = new Dictionary<string, RegEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SetValueInternal(string keyPath, string valueName, uint type, byte[] data) {
        EnsureKeyPath(keyPath);
        byte[] copy = new byte[data.Length];
        if (data.Length > 0) {
            Array.Copy(data, copy, data.Length);
        }
        _keys[keyPath.TrimEnd('\\')][valueName] = new RegEntry(type, copy);
    }

    private bool TryResolveHandlePath(ulong handle, out string fullPath) {
        if (TryRootName(handle, out string rootName)) {
            fullPath = rootName;
            return true;
        }
        if (_handles.TryGetValue(handle, out string? mapped) && mapped is not null) {
            fullPath = mapped;
            return true;
        }
        fullPath = string.Empty;
        return false;
    }

    private bool TryResolveFullPath(ulong rootHandle, string subKey, out string fullPath) {
        if (!TryResolveHandlePath(rootHandle, out string basePath)) {
            fullPath = string.Empty;
            return false;
        }
        string clean = (subKey ?? string.Empty).Replace('/', '\\').Trim('\\');
        fullPath = clean.Length == 0 ? basePath : $"{basePath}\\{clean}";
        return true;
    }

    private static bool IsRootHandle(ulong h) => TryRootName(h, out _);

    private static bool TryRootName(ulong handle, out string name) {
        switch (handle) {
            case HkeyClassesRoot: name = "HKCR"; return true;
            case HkeyCurrentUser: name = "HKCU"; return true;
            case HkeyLocalMachine: name = "HKLM"; return true;
            case HkeyUsers: name = "HKU"; return true;
            case HkeyCurrentConfig: name = "HKCC"; return true;
            default: name = string.Empty; return false;
        }
    }

    private static string EscapeField(string s) => s.Replace("|", "\\p").Replace("\n", "\\n");
    private static string UnescapeField(string s) => s.Replace("\\n", "\n").Replace("\\p", "|");
}
