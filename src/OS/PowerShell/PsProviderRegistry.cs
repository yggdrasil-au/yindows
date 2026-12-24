#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.PowerShell;

public enum PsProviderKind {
    FileSystem,
    Registry,
}

public readonly record struct PsResolvedPath(
    PsProviderKind Provider,
    string DisplayPath,
    string RegistryKeyPath,
    string WildcardPattern
);

public sealed class PsProviderRegistry {
    private readonly ISystemVolumeService _volumes;
    private readonly IFileSystemService _fileSystem;
    private readonly IRegistryService _registry;

    public PsProviderRegistry(
        ISystemVolumeService volumes,
        IFileSystemService fileSystem,
        IRegistryService registry
    ) {
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    public List<PsObject> GetDrives() {
        List<PsObject> result = new();
        _volumes.RequestDriveSpaceScan(driveRoot: null, forceRefresh: false);
        IReadOnlyList<string> roots = _volumes.GetMountedDriveRoots();
        for (int i = 0; i < roots.Count; i++) {
            string root = roots[i];
            string driveName = root.TrimEnd('\\', ':');
            bool readOnly = _volumes.IsDriveReadOnly(root);
            ulong usedMb = 0;
            ulong freeMb = 0;
            ulong totalMb = 0;
            if (_volumes.TryGetCachedDriveSpace(root, out ulong totalBytes, out ulong freeBytes, out bool isScanning)
                && totalBytes > 0
                && !isScanning) {
                ulong usedBytes = totalBytes >= freeBytes ? totalBytes - freeBytes : 0;
                usedMb = usedBytes / (1024UL * 1024);
                freeMb = freeBytes / (1024UL * 1024);
                totalMb = totalBytes / (1024UL * 1024);
            }

            result.Add(PsObject.Create(
                "PSDriveInfo",
                new[] { "Name", "Used(MiB)", "Free(MiB)", "Provider", "Root" },
                ("Name", driveName),
                ("Used(MiB)", (long)usedMb),
                ("Free(MiB)", (long)freeMb),
                ("Total(MiB)", (long)totalMb),
                ("Provider", readOnly ? "FileSystem (RO)" : "FileSystem"),
                ("Root", root),
                ("IsReadOnly", readOnly)
            ));
        }

        result.Add(PsObject.Create(
            "PSDriveInfo",
            new[] { "Name", "Used(MiB)", "Free(MiB)", "Provider", "Root" },
            ("Name", "HKLM"),
            ("Used(MiB)", 0L),
            ("Free(MiB)", 0L),
            ("Total(MiB)", 0L),
            ("Provider", "Registry"),
            ("Root", @"HKLM:\"),
            ("IsReadOnly", false)
        ));

        return result;
    }

    public bool TryResolvePath(string currentLocation, string? rawInput, out PsResolvedPath resolved, out string error) {
        error = string.Empty;
        string input = string.IsNullOrWhiteSpace(rawInput) ? currentLocation : rawInput.Trim();
        string cleaned = input.Replace('/', '\\');

        if (StartsWithRegistryDrive(cleaned)
            || (string.IsNullOrWhiteSpace(rawInput) && StartsWithRegistryDrive(currentLocation))
            || (!HasDrivePrefix(cleaned) && StartsWithRegistryDrive(currentLocation))) {
            string combined = BuildRegistryCombinedPath(currentLocation, cleaned);
            resolved = NormalizeRegistryPath(combined);
            return true;
        }

        string fsCombined = BuildFileSystemCombinedPath(currentLocation, cleaned);
        if (fsCombined.Length < 2 || !char.IsLetter(fsCombined[0]) || fsCombined[1] != ':') {
            resolved = default;
            error = $"Cannot resolve path '{input}'.";
            return false;
        }

        resolved = NormalizeFileSystemPath(fsCombined);
        return true;
    }

    public bool ContainerExists(PsResolvedPath path) {
        if (path.Provider == PsProviderKind.Registry) {
            if (path.RegistryKeyPath.Equals("HKLM", StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
            IReadOnlyList<RegistryEntry> entries = _registry.ListEntries(path.RegistryKeyPath);
            string exactPrefix = path.RegistryKeyPath + "\\";
            for (int i = 0; i < entries.Count; i++) {
                if (entries[i].Key.StartsWith(exactPrefix, StringComparison.OrdinalIgnoreCase)) {
                    return true;
                }
            }
            return false;
        }

        return _fileSystem.DirectoryExists(path.DisplayPath);
    }

    public bool PathExists(PsResolvedPath path) {
        if (path.WildcardPattern.Length > 0) {
            return GetChildItems(path).Count > 0;
        }

        if (path.Provider == PsProviderKind.Registry) {
            return ContainerExists(path) || _registry.TryGetEntry(path.RegistryKeyPath, out _);
        }

        return _fileSystem.DirectoryExists(path.DisplayPath) || _fileSystem.FileExists(path.DisplayPath);
    }

    public List<PsObject> GetChildItems(PsResolvedPath path) {
        if (path.Provider == PsProviderKind.Registry) {
            return GetRegistryChildKeys(path);
        }

        string baseDir = path.WildcardPattern.Length > 0
            ? ExtractParentDirectory(path.DisplayPath)
            : path.DisplayPath;
        string pattern = path.WildcardPattern.Length > 0 ? path.WildcardPattern : "*";

        List<PsObject> items = new();
        if (path.WildcardPattern.Length == 0 && _fileSystem.FileExists(path.DisplayPath)) {
            items.Add(CreateFileObject(path.DisplayPath));
            return items;
        }

        if (!_fileSystem.DirectoryExists(baseDir)) {
            throw new DirectoryNotFoundException($"Cannot find path '{baseDir}' because it does not exist.");
        }

        string[] dirs = _fileSystem.GetDirectories(baseDir);
        Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < dirs.Length; i++) {
            string name = ExtractLeafName(dirs[i]);
            if (pattern == "*" || PsValueConverter.MatchesWildcard(name, pattern)) {
                items.Add(PsObject.Create(
                    "DirectoryInfo",
                    new[] { "Mode", "Length", "Name" },
                    ("Mode", "d-----"),
                    ("Length", (object?)null),
                    ("Name", name),
                    ("FullName", EnsureTrailingSlash(dirs[i])),
                    ("DirectoryName", baseDir),
                    ("IsDirectory", true)
                ));
            }
        }

        string[] files = _fileSystem.GetFiles(baseDir);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < files.Length; i++) {
            string name = ExtractLeafName(files[i]);
            if (pattern == "*" || PsValueConverter.MatchesWildcard(name, pattern)) {
                items.Add(CreateFileObject(files[i]));
            }
        }

        return items;
    }

    public PsObject? GetRegistryProperties(PsResolvedPath path) {
        string regPath = path.RegistryKeyPath;
        if (_registry.TryGetEntry(regPath, out RegistryEntry? single) && single is not null) {
            string leaf = ExtractLeafName(single.Key);
            return PsObject.Create(
                "PSCustomObject",
                new[] { leaf, "PSPath" },
                (leaf, ConvertRegistryValue(single)),
                ("PSPath", path.DisplayPath)
            );
        }

        IReadOnlyList<RegistryEntry> entries = _registry.ListEntries(regPath);
        string prefix = regPath + "\\";
        Dictionary<string, object?> props = new(StringComparer.OrdinalIgnoreCase);
        List<string> displayProps = new();

        for (int i = 0; i < entries.Count; i++) {
            RegistryEntry e = entries[i];
            if (!e.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                continue;
            }
            string rest = e.Key.Substring(prefix.Length);
            if (!rest.Contains('\\')) {
                props[rest] = ConvertRegistryValue(e);
                displayProps.Add(rest);
            }
        }

        if (displayProps.Count == 0) {
            return null;
        }

        props["PSPath"] = path.DisplayPath;
        return new PsObject("PSCustomObject", null, displayProps, props);
    }

    public static string ExtractLeafName(string fullPath) {
        string trimmed = fullPath.TrimEnd('\\', '/');
        int idx = trimmed.LastIndexOfAny(new[] { '\\', '/' });
        return idx >= 0 && idx + 1 < trimmed.Length ? trimmed.Substring(idx + 1) : trimmed;
    }

    public static string ExtractParentDirectory(string fullPath) {
        string trimmed = fullPath.TrimEnd('\\', '/');
        if (trimmed.Length == 2 && trimmed[1] == ':') {
            return trimmed + "\\";
        }
        int idx = trimmed.LastIndexOf('\\');
        if (idx <= 0) {
            return trimmed + "\\";
        }
        if (idx == 2 && trimmed[1] == ':') {
            return trimmed.Substring(0, 3);
        }
        return trimmed.Substring(0, idx);
    }

    public static string EnsureTrailingSlash(string path) {
        return path.EndsWith("\\", StringComparison.Ordinal) ? path : path + "\\";
    }

    private PsObject CreateFileObject(string fullPath) {
        long len = 0;
        try {
            len = _fileSystem.GetFileLength(fullPath);
        } catch (IOException) {
            len = 0;
        }
        string name = ExtractLeafName(fullPath);
        string parent = ExtractParentDirectory(fullPath);
        return PsObject.Create(
            "FileInfo",
            new[] { "Mode", "Length", "Name" },
            ("Mode", "-a----"),
            ("Length", len),
            ("Name", name),
            ("FullName", fullPath),
            ("DirectoryName", parent),
            ("IsDirectory", false)
        );
    }

    private List<PsObject> GetRegistryChildKeys(PsResolvedPath path) {
        string regPath = path.RegistryKeyPath;
        IReadOnlyList<RegistryEntry> entries = _registry.ListEntries(regPath.Equals("HKLM", StringComparison.OrdinalIgnoreCase) ? null : regPath);
        string prefix = regPath + "\\";

        HashSet<string> childKeys = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<string>> childProperties = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < entries.Count; i++) {
            RegistryEntry e = entries[i];
            if (!e.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                continue;
            }
            string rest = e.Key.Substring(prefix.Length);
            int slash = rest.IndexOf('\\');
            if (slash < 0) {
                continue;
            }
            string childKey = rest.Substring(0, slash);
            if (path.WildcardPattern.Length > 0 && !PsValueConverter.MatchesWildcard(childKey, path.WildcardPattern)) {
                continue;
            }
            childKeys.Add(childKey);
            string afterChild = rest.Substring(slash + 1);
            if (!afterChild.Contains('\\')) {
                if (!childProperties.TryGetValue(childKey, out List<string>? valList)) {
                    valList = new List<string>();
                    childProperties[childKey] = valList;
                }
                valList.Add(afterChild);
            }
        }

        List<string> sortedKeys = new(childKeys);
        sortedKeys.Sort(StringComparer.OrdinalIgnoreCase);
        List<PsObject> result = new(sortedKeys.Count);
        for (int i = 0; i < sortedKeys.Count; i++) {
            string name = sortedKeys[i];
            string propertySummary = childProperties.TryGetValue(name, out List<string>? names)
                ? string.Join(", ", names)
                : string.Empty;
            string fullKey = regPath + "\\" + name;
            string display = @"HKLM:\" + (fullKey.Length > 5 ? fullKey.Substring(5) : string.Empty);
            result.Add(PsObject.Create(
                "RegistryKey",
                new[] { "Name", "Property" },
                ("Name", name),
                ("Property", propertySummary),
                ("PSPath", display),
                ("IsDirectory", true)
            ));
        }
        return result;
    }

    private static object ConvertRegistryValue(RegistryEntry entry) {
        if (entry.ValueType == RegistryValueType.Int32 && long.TryParse(entry.RawValue, out long l)) {
            return l;
        }
        if (entry.ValueType == RegistryValueType.Boolean && bool.TryParse(entry.RawValue, out bool b)) {
            return b;
        }
        return entry.RawValue;
    }

    private static bool StartsWithRegistryDrive(string path) {
        return path.StartsWith(@"HKLM:", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasDrivePrefix(string path) {
        return path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':';
    }

    private static string BuildRegistryCombinedPath(string currentLocation, string cleanedInput) {
        if (StartsWithRegistryDrive(cleanedInput)) {
            string sub = cleanedInput.Length > 5 ? cleanedInput.Substring(5).TrimStart('\\') : string.Empty;
            return sub.Length == 0 ? @"HKLM:\" : @"HKLM:\" + sub;
        }

        if (cleanedInput.StartsWith("\\", StringComparison.Ordinal)) {
            return @"HKLM:\" + cleanedInput.TrimStart('\\');
        }

        string curSub = currentLocation.Length > 6 ? currentLocation.Substring(6).TrimEnd('\\') : string.Empty;
        return curSub.Length == 0 ? @"HKLM:\" + cleanedInput : @"HKLM:\" + curSub + "\\" + cleanedInput;
    }

    private static PsResolvedPath NormalizeRegistryPath(string combined) {
        string afterDrive = combined.Length > 5 ? combined.Substring(5) : string.Empty;
        string[] segments = afterDrive.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        List<string> stack = new();
        for (int i = 0; i < segments.Length; i++) {
            string s = segments[i];
            if (s == ".") {
                continue;
            }
            if (s == "..") {
                if (stack.Count > 0) {
                    stack.RemoveAt(stack.Count - 1);
                }
                continue;
            }
            stack.Add(s);
        }

        string wildcard = string.Empty;
        if (stack.Count > 0 && (stack[stack.Count - 1].Contains('*') || stack[stack.Count - 1].Contains('?'))) {
            wildcard = stack[stack.Count - 1];
        }

        string rel = string.Join("\\", stack);
        string display = rel.Length == 0 ? @"HKLM:\" : @"HKLM:\" + rel;
        string regKey = rel.Length == 0 ? "HKLM" : @"HKLM\" + rel;
        return new PsResolvedPath(PsProviderKind.Registry, display, regKey, wildcard);
    }

    private static string BuildFileSystemCombinedPath(string currentLocation, string cleanedInput) {
        if (HasDrivePrefix(cleanedInput)) {
            char drive = char.ToUpperInvariant(cleanedInput[0]);
            string rest = cleanedInput.Length > 2 ? cleanedInput.Substring(2).TrimStart('\\') : string.Empty;
            return rest.Length == 0 ? $"{drive}:\\" : $"{drive}:\\{rest}";
        }

        string baseLoc = HasDrivePrefix(currentLocation) ? currentLocation : @"C:\";
        if (cleanedInput.StartsWith("\\", StringComparison.Ordinal)) {
            return $"{char.ToUpperInvariant(baseLoc[0])}:\\{cleanedInput.TrimStart('\\')}";
        }

        return baseLoc.EndsWith("\\", StringComparison.Ordinal)
            ? baseLoc + cleanedInput
            : baseLoc + "\\" + cleanedInput;
    }

    private static PsResolvedPath NormalizeFileSystemPath(string combined) {
        string driveRoot = char.ToUpperInvariant(combined[0]) + ":\\";
        string rest = combined.Length > 3 ? combined.Substring(3) : string.Empty;
        string[] segments = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        List<string> stack = new();
        for (int i = 0; i < segments.Length; i++) {
            string s = segments[i];
            if (s == ".") {
                continue;
            }
            if (s == "..") {
                if (stack.Count > 0) {
                    stack.RemoveAt(stack.Count - 1);
                }
                continue;
            }
            stack.Add(s);
        }

        string wildcard = string.Empty;
        if (stack.Count > 0 && (stack[stack.Count - 1].Contains('*') || stack[stack.Count - 1].Contains('?'))) {
            wildcard = stack[stack.Count - 1];
        }

        string display = stack.Count == 0 ? driveRoot : driveRoot + string.Join("\\", stack);
        return new PsResolvedPath(PsProviderKind.FileSystem, display, string.Empty, wildcard);
    }
}
