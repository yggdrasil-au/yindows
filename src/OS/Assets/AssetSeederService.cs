#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Paths;

namespace yggdrasilKernel.OS.Assets;

public sealed class AssetSeederService : IAssetSeederService {
    private const string LogSource = "AssetSeeder";

    private readonly ISystemVolumeService _volumeService;
    private readonly IFileSystemService _fileSystem;
    private readonly IKernelLog? _log;

    public AssetSeederService(
        ISystemVolumeService volumeService,
        IFileSystemService fileSystem,
        IKernelLog? log = null
    ) {
        _volumeService = volumeService ?? throw new ArgumentNullException(nameof(volumeService));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _log = log;
    }

    public AssetSeedSummary SeedMissingAssets() {
        if (!_volumeService.HasSystemVolume || _volumeService.IsSystemVolumeReadOnly) {
            _log?.Warning(LogSource, "Skipping asset seeding: no writable system volume is mounted.");
            return new AssetSeedSummary(0, 0, 0, null);
        }

        string? systemRoot = _volumeService.SystemDriveRoot;
        if (string.IsNullOrWhiteSpace(systemRoot)) {
            _log?.Warning(LogSource, "Skipping asset seeding: system drive root is unavailable.");
            return new AssetSeedSummary(0, 0, 0, null);
        }

        string normalizedSystemRoot = NormalizeDriveRoot(systemRoot);
        IReadOnlyList<string> driveRoots = _volumeService.GetMountedDriveRoots();

        for (int driveIndex = 0; driveIndex < driveRoots.Count; driveIndex++) {
            string candidateRoot = NormalizeDriveRoot(driveRoots[driveIndex]);
            if (string.Equals(candidateRoot, normalizedSystemRoot, StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            string manifestPath = OsPaths.CombineDriveRelative(candidateRoot, OsPaths.SeedManifestFileName);
            if (!SafeFileExists(manifestPath)) {
                continue;
            }

            _log?.Info(LogSource, $"Found seed manifest at '{manifestPath}'.");
            return ProcessManifest(candidateRoot, normalizedSystemRoot, manifestPath);
        }

        _log?.Info(LogSource, "No asset seed manifest found on secondary drives.");
        return new AssetSeedSummary(0, 0, 0, null);
    }

    private AssetSeedSummary ProcessManifest(string seedRoot, string systemRoot, string manifestPath) {
        string manifestText;
        try {
            manifestText = _fileSystem.ReadAllText(manifestPath);
        } catch (IOException exception) {
            _log?.Error(LogSource, $"Failed reading seed manifest '{manifestPath}': {exception.Message}");
            return new AssetSeedSummary(0, 0, 1, seedRoot);
        } catch (UnauthorizedAccessException exception) {
            _log?.Error(LogSource, $"Access denied reading seed manifest '{manifestPath}': {exception.Message}");
            return new AssetSeedSummary(0, 0, 1, seedRoot);
        }

        int copied = 0;
        int skipped = 0;
        int failed = 0;

        string[] lines = manifestText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int index = 0; index < lines.Length; index++) {
            string rawLine = lines[index].Trim();
            if (rawLine.Length == 0 || rawLine[0] == '#') {
                continue;
            }

            if (!TryNormalizeRelativePath(rawLine, out string relativePath)) {
                failed++;
                _log?.Warning(LogSource, $"Rejected invalid manifest path '{rawLine}'.");
                continue;
            }

            string sourcePath = OsPaths.CombineDriveRelative(seedRoot, relativePath);
            string destinationPath = OsPaths.CombineDriveRelative(systemRoot, relativePath);

            if (SafeFileExists(destinationPath)) {
                skipped++;
                continue;
            }

            if (!SafeFileExists(sourcePath)) {
                failed++;
                _log?.Warning(LogSource, $"Missing source seed asset '{sourcePath}'.");
                continue;
            }

            try {
                string parentDir = OsPaths.GetParentDirectory(destinationPath);
                if (parentDir.Length > 0) {
                    _fileSystem.EnsureDirectory(parentDir);
                }
                _fileSystem.CopyFile(sourcePath, destinationPath, overwrite: false);
                copied++;
                _log?.Info(LogSource, $"Seeded asset '{destinationPath}'.");
            } catch (IOException exception) {
                failed++;
                _log?.Error(LogSource, $"Failed copying '{sourcePath}' to '{destinationPath}': {exception.Message}");
            } catch (UnauthorizedAccessException exception) {
                failed++;
                _log?.Error(LogSource, $"Access denied copying '{sourcePath}' to '{destinationPath}': {exception.Message}");
            } catch (NotSupportedException exception) {
                failed++;
                _log?.Error(LogSource, $"Unsupported copy operation for '{destinationPath}': {exception.Message}");
            }
        }

        _log?.Info(
            LogSource,
            $"Asset seeding complete from '{seedRoot}': copied={copied}, skipped={skipped}, failed={failed}."
        );
        return new AssetSeedSummary(copied, skipped, failed, seedRoot);
    }

    private bool SafeFileExists(string path) {
        try {
            return _fileSystem.FileExists(path);
        } catch (IOException exception) {
            _log?.Warning(LogSource, $"File check failed for '{path}': {exception.Message}");
            return false;
        } catch (UnauthorizedAccessException exception) {
            _log?.Warning(LogSource, $"Access denied checking '{path}': {exception.Message}");
            return false;
        }
    }

    private static string NormalizeDriveRoot(string driveRoot) {
        string normalized = driveRoot.Trim().Replace('/', '\\');
        if (!normalized.EndsWith('\\')) {
            normalized += "\\";
        }
        return normalized;
    }

    private static bool TryNormalizeRelativePath(string rawPath, out string relativePath) {
        string normalized = rawPath.Replace('/', '\\').Trim().TrimStart('\\');
        if (normalized.Length == 0 || normalized.Contains(':')) {
            relativePath = string.Empty;
            return false;
        }

        string[] segments = normalized.Split('\\');
        for (int index = 0; index < segments.Length; index++) {
            string segment = segments[index];
            if (segment.Length == 0 || segment == "." || segment == "..") {
                relativePath = string.Empty;
                return false;
            }
        }

        relativePath = normalized;
        return true;
    }
}
