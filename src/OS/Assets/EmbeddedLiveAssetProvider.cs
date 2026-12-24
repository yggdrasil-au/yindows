#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.Assets;

public sealed class EmbeddedLiveAssetProvider : ILiveAssetProvider {
    private const string ResourcePrefix = "Yggdrasil.LiveAssets.";
    private const string ManifestFileName = ".yggdrasil-seed-manifest.txt";
    private const long MaxAssetFileBytes = 16L * 1024L * 1024L;

    private readonly Assembly _assembly;
    private readonly Dictionary<string, string> _resourceMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _relativePaths = new();

    public EmbeddedLiveAssetProvider(Assembly? assembly = null) {
        _assembly = assembly ?? typeof(EmbeddedLiveAssetProvider).Assembly;
        IndexResources();
    }

    public bool HasEmbeddedAssets => _relativePaths.Count > 0;

    public IReadOnlyList<string> GetAvailableRelativePaths() => _relativePaths;

    public bool TryReadAsset(string relativePath, out byte[] bytes) {
        bytes = Array.Empty<byte>();
        string normalized = NormalizeRelativePath(relativePath);
        if (normalized.Length == 0 || !_resourceMap.TryGetValue(normalized, out string? resourceName)) {
            return false;
        }

        using Stream? stream = _assembly.GetManifestResourceStream(resourceName);
        if (stream is null) {
            return false;
        }

        long length = stream.Length;
        if (length <= 0 || length > MaxAssetFileBytes) {
            return false;
        }

        byte[] buffer = new byte[(int)length];
        int totalRead = 0;
        while (totalRead < buffer.Length) {
            int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
            if (read <= 0) {
                break;
            }
            totalRead += read;
        }

        if (totalRead != buffer.Length) {
            return false;
        }

        bytes = buffer;
        return true;
    }

    private void IndexResources() {
        string[] names = _assembly.GetManifestResourceNames();
        for (int i = 0; i < names.Length; i++) {
            string name = names[i];
            if (!name.StartsWith(ResourcePrefix, StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            string rel = NormalizeRelativePath(name.Substring(ResourcePrefix.Length));
            if (rel.Length == 0 || string.Equals(rel, ManifestFileName, StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            if (!_resourceMap.ContainsKey(rel)) {
                _resourceMap[rel] = name;
                _relativePaths.Add(rel);
            }
        }
    }

    private static string NormalizeRelativePath(string? rawPath) {
        if (string.IsNullOrWhiteSpace(rawPath)) {
            return string.Empty;
        }

        string normalized = rawPath.Trim().Replace('/', '\\').TrimStart('\\');
        if (normalized.StartsWith(@"Build\LiveAssets\", StringComparison.OrdinalIgnoreCase)) {
            normalized = normalized.Substring(@"Build\LiveAssets\".Length);
        }
        return normalized;
    }
}
