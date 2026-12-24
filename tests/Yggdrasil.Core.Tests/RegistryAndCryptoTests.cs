#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.OS.Accounts;
using yggdrasilKernel.OS.Paths;
using yggdrasilKernel.OS.Registry;
using yggdrasilKernel.OS.Time;

namespace Yggdrasil.Core.Tests;

public sealed class RegistryAndCryptoTests {
    /* :: :: RegistryDocument Tests :: START :: */

    [Fact]
    public void RegistryDocument_RoundTrip_PreservesTypesAndEscapedCharacters() {
        List<RegistryEntry> input = new() {
            new RegistryEntry(@"HKLM\Boot\TimeoutSeconds", RegistryValueType.Int32, "-15"),
            new RegistryEntry(@"HKLM\Boot\Enabled", RegistryValueType.Boolean, "true"),
            new RegistryEntry(@"HKLM\System\Note", RegistryValueType.String, "Line1\nLine2\r\n100% Ready%0A"),
            new RegistryEntry(@"HKLM\System\Empty", RegistryValueType.String, string.Empty),
        };

        string document = RegistryDocument.Serialize(42UL, input);
        bool parsed = RegistryDocument.TryParse(document, out ulong sequence, out List<RegistryEntry> output, out string error);

        Assert.True(parsed, error);
        Assert.Equal(42UL, sequence);
        Assert.Equal(4, output.Count);

        Dictionary<string, RegistryEntry> byKey = new(StringComparer.OrdinalIgnoreCase);
        foreach (RegistryEntry entry in output) {
            byKey[entry.Key] = entry;
        }

        Assert.Equal(RegistryValueType.Int32, byKey[@"HKLM\Boot\TimeoutSeconds"].ValueType);
        Assert.Equal("-15", byKey[@"HKLM\Boot\TimeoutSeconds"].RawValue);
        Assert.Equal(RegistryValueType.Boolean, byKey[@"HKLM\Boot\Enabled"].ValueType);
        Assert.Equal("true", byKey[@"HKLM\Boot\Enabled"].RawValue);
        Assert.Equal(RegistryValueType.String, byKey[@"HKLM\System\Note"].ValueType);
        Assert.Equal("Line1\nLine2\r\n100% Ready%0A", byKey[@"HKLM\System\Note"].RawValue);
        Assert.Equal(string.Empty, byKey[@"HKLM\System\Empty"].RawValue);
    }

    [Fact]
    public void RegistryDocument_DetectsCrc32CorruptionAndMalformedHeaders() {
        List<RegistryEntry> input = new() {
            new RegistryEntry(@"HKLM\System\TimeZone", RegistryValueType.String, "UTC"),
        };

        string valid = RegistryDocument.Serialize(7UL, input);
        string tamperedBody = valid.Replace("str:UTC", "str:PST", StringComparison.Ordinal);

        Assert.False(RegistryDocument.TryParse(tamperedBody, out _, out List<RegistryEntry> entries, out string error));
        Assert.Contains("CRC32 mismatch", error, StringComparison.Ordinal);
        Assert.Empty(entries);

        string badMagic = valid.Replace("# YREG01", "# YREG99", StringComparison.Ordinal);
        Assert.False(RegistryDocument.TryParse(badMagic, out _, out _, out _));

        string badVersion = valid.Replace("version=1", "version=99", StringComparison.Ordinal);
        Assert.False(RegistryDocument.TryParse(badVersion, out _, out _, out _));

        Assert.False(RegistryDocument.TryParse(string.Empty, out _, out _, out _));
    }

    [Fact]
    public void OsRegistryService_DualSlotSelection_PicksHigherSequenceAndRecoversFromCorruptSlot() {
        InMemoryVolumeAndFs store = new();
        string slotA = RegistryDocument.Serialize(5UL, new[] {
            new RegistryEntry(OsRegistryKeys.SystemTimeZone, RegistryValueType.String, "UTC"),
            new RegistryEntry(OsRegistryKeys.BootTimeoutSeconds, RegistryValueType.Int32, "10"),
        });
        string slotB = RegistryDocument.Serialize(6UL, new[] {
            new RegistryEntry(OsRegistryKeys.SystemTimeZone, RegistryValueType.String, "Pacific Standard Time"),
            new RegistryEntry(OsRegistryKeys.BootTimeoutSeconds, RegistryValueType.Int32, "4"),
        });

        store.Files[OsPaths.SystemRegistrySlotA] = Encoding.UTF8.GetBytes(slotA);
        store.Files[OsPaths.SystemRegistrySlotB] = Encoding.UTF8.GetBytes(slotB);

        OsRegistryService registry = new(store, store);
        Assert.True(registry.Load());
        Assert.False(registry.IsVolatileFallback);
        Assert.Equal(6L, registry.Sequence);
        Assert.Equal("Pacific Standard Time", registry.GetString(OsRegistryKeys.SystemTimeZone));
        Assert.Equal(4, registry.GetInt(OsRegistryKeys.BootTimeoutSeconds));

        // Corrupt slot B (higher sequence) and verify automatic recovery from valid slot A.
        store.Files[OsPaths.SystemRegistrySlotB] = Encoding.UTF8.GetBytes(slotB.Replace("Pacific Standard Time", "Corrupted Zone", StringComparison.Ordinal));
        OsRegistryService recovered = new(store, store);
        Assert.True(recovered.Load());
        Assert.Equal(5L, recovered.Sequence);
        Assert.Equal("UTC", recovered.GetString(OsRegistryKeys.SystemTimeZone));
        Assert.Equal(10, recovered.GetInt(OsRegistryKeys.BootTimeoutSeconds));

        // Saving after loading slot A writes to inactive slot B with incremented sequence.
        recovered.SetString(OsRegistryKeys.SystemTimeZone, "Tokyo Standard Time");
        Assert.True(recovered.Save());
        Assert.Equal(6L, recovered.Sequence);
        Assert.True(RegistryDocument.TryParse(
            Encoding.UTF8.GetString(store.Files[OsPaths.SystemRegistrySlotB]),
            out ulong savedSeq,
            out _,
            out string parseError
        ), parseError);
        Assert.Equal(6UL, savedSeq);
    }

    [Fact]
    public void OsRegistryService_BothSlotsCorruptOrDiskless_FallsBackToDefaultsSafely() {
        InMemoryVolumeAndFs corruptStore = new();
        corruptStore.Files[OsPaths.SystemRegistrySlotA] = Encoding.UTF8.GetBytes("corrupt-a");
        corruptStore.Files[OsPaths.SystemRegistrySlotB] = Encoding.UTF8.GetBytes("corrupt-b");

        OsRegistryService corruptRegistry = new(corruptStore, corruptStore);
        Assert.False(corruptRegistry.Load());
        Assert.Equal(10, corruptRegistry.GetInt(OsRegistryKeys.BootTimeoutSeconds));
        Assert.Equal("UTC", corruptRegistry.GetString(OsRegistryKeys.SystemTimeZone));

        InMemoryVolumeAndFs disklessStore = new() { HasSystemVolume = false, SystemDriveRoot = null };
        OsRegistryService disklessRegistry = new(disklessStore, disklessStore);
        Assert.False(disklessRegistry.Load());
        Assert.True(disklessRegistry.IsVolatileFallback);
        Assert.False(disklessRegistry.Save());
        Assert.Equal(10, disklessRegistry.GetInt(OsRegistryKeys.BootTimeoutSeconds));
    }

    /* :: :: RegistryDocument Tests :: END :: */
    // //
    /* :: :: AccountStoreSerializer & AccountService Tests :: START :: */

    [Fact]
    public void AccountStoreSerializer_RoundTrip_PreservesSystemAndPasswordedUser() {
        byte[] salt = new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF, 0x10, 0x32, 0x54, 0x76, 0x98, 0xBA, 0xDC, 0xFE };
        byte[] derived = ManagedPbkdf2.DeriveKey("ygg-secret", salt, 100, ManagedPbkdf2.DerivedKeySizeBytes);

        List<UserAccount> input = new() {
            new UserAccount("00000000-0000-0000-0000-000000000001", "SYSTEM", PrivilegeLevel.System, true, string.Empty, string.Empty, 0),
            new UserAccount("11111111-2222-4333-8444-555555555555", "alice|admin%1", PrivilegeLevel.Admin, true, ManagedCrypto.ToHex(salt), ManagedCrypto.ToHex(derived), 100),
        };

        string document = AccountStoreSerializer.Serialize(9UL, input);
        bool parsed = AccountStoreSerializer.TryParse(document, out ulong sequence, out List<UserAccount> output, out string error);

        Assert.True(parsed, error);
        Assert.Equal(9UL, sequence);
        Assert.Equal(2, output.Count);

        Assert.Equal("SYSTEM", output[0].Username);
        Assert.Equal(PrivilegeLevel.System, output[0].PrivilegeLevel);
        Assert.False(output[0].HasPassword);

        Assert.Equal("alice|admin%1", output[1].Username);
        Assert.Equal(PrivilegeLevel.Admin, output[1].PrivilegeLevel);
        Assert.True(output[1].HasPassword);
        Assert.Equal(100, output[1].Pbkdf2Iterations);
        Assert.Equal(ManagedCrypto.ToHex(derived), output[1].PasswordHashHex);
    }

    [Fact]
    public void AccountStoreSerializer_RejectsCrc32Tampering() {
        List<UserAccount> input = new() {
            new UserAccount("00000000-0000-0000-0000-000000000001", "SYSTEM", PrivilegeLevel.System, true, string.Empty, string.Empty, 0),
            new UserAccount("11111111-2222-4333-8444-555555555555", "bob", PrivilegeLevel.Standard, true, "00112233445566778899aabbccddeeff", "ffeeddccbbaa99887766554433221100ffeeddccbbaa99887766554433221100", 10000),
        };

        string serialized = AccountStoreSerializer.Serialize(3UL, input);
        string tampered = serialized.Replace("|Standard|", "|Admin|", StringComparison.Ordinal);

        Assert.False(AccountStoreSerializer.TryParse(tampered, out _, out List<UserAccount> parsed, out string error));
        Assert.Contains("CRC32 mismatch", error, StringComparison.Ordinal);
        Assert.Empty(parsed);
    }

    [Fact]
    public void AccountService_SeedsNonDeletableSystemAndVerifiesPasswords() {
        InMemoryVolumeAndFs store = new();
        FixedClock clock = new(new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc));
        AccountService accounts = new(store, store, clock);

        Assert.True(accounts.Load());
        Assert.Single(accounts.ListAccounts());
        Assert.True(accounts.Authenticate("SYSTEM", null).Succeeded);
        Assert.False(accounts.Authenticate("SYSTEM", "wrong").Succeeded);
        Assert.False(accounts.DeleteAccount("SYSTEM", out _));

        Assert.True(accounts.CreateAccount("Operator", "CorrectHorseBattery!", PrivilegeLevel.Admin, true, out string createErr), createErr);
        Assert.True(accounts.Save());

        AccountService reloaded = new(store, store, clock);
        Assert.True(reloaded.Load());
        Assert.True(reloaded.Authenticate("operator", "CorrectHorseBattery!").Succeeded);
        Assert.False(reloaded.Authenticate("operator", "WrongPassword").Succeeded);
        Assert.False(reloaded.Authenticate("operator", null).Succeeded);

        // Non-interactive UAC/elevation account cannot sign in interactively, but verifies credentials for UAC.
        Assert.True(reloaded.CreateAccount("AdminAuth", "ElevateMe!", PrivilegeLevel.Admin, false, out string uacErr), uacErr);
        Assert.False(reloaded.Authenticate("AdminAuth", "ElevateMe!").Succeeded);
        Assert.True(reloaded.VerifyCredentials("AdminAuth", "ElevateMe!", out UserAccount? verified, out _));
        Assert.NotNull(verified);
        Assert.Equal(PrivilegeLevel.Admin, verified.PrivilegeLevel);
        Assert.False(verified.IsInteractive);

        // Toggle SYSTEM to non-interactive now that another interactive account exists, while blocking dropping the last interactive user.
        Assert.True(reloaded.UpdateAccount("SYSTEM", PrivilegeLevel.System, false, out string sysUpdateErr), sysUpdateErr);
        Assert.False(reloaded.UpdateAccount("Operator", PrivilegeLevel.Admin, false, out _));
    }

    /* :: :: AccountStoreSerializer & AccountService Tests :: END :: */
    // //
    /* :: :: ManagedCrypto Tests :: START :: */

    [Fact]
    public void ManagedSha256_MatchesStandardNistVectors() {
        byte[] abcDigest = ManagedSha256.ComputeHash(Encoding.ASCII.GetBytes("abc"));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", ManagedCrypto.ToHex(abcDigest));

        byte[] emptyDigest = ManagedSha256.ComputeHash(Array.Empty<byte>());
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", ManagedCrypto.ToHex(emptyDigest));
    }

    [Fact]
    public void ManagedHmacSha256_MatchesRfc4231Vector() {
        byte[] key = new byte[20];
        Array.Fill(key, (byte)0x0B);
        byte[] message = Encoding.ASCII.GetBytes("Hi There");

        byte[] mac = ManagedHmacSha256.ComputeHash(key, message);
        Assert.Equal("b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7", ManagedCrypto.ToHex(mac));
    }

    [Fact]
    public void ManagedPbkdf2_MatchesRfc6070VectorAndSupportsVerification() {
        byte[] rfcKey = ManagedPbkdf2.DeriveKey(
            Encoding.ASCII.GetBytes("password"),
            Encoding.ASCII.GetBytes("salt"),
            1,
            32
        );
        Assert.Equal("120fb6cffcf8b32c43e7225256c4f837a86548c92ccc35480805987cb70be17b", ManagedCrypto.ToHex(rfcKey));

        byte[] salt = Encoding.UTF8.GetBytes("0123456789abcdef");
        byte[] expected = ManagedPbkdf2.DeriveKey("correct-pass", salt, ManagedPbkdf2.DefaultIterations, 32);
        byte[] positive = ManagedPbkdf2.DeriveKey("correct-pass", salt, ManagedPbkdf2.DefaultIterations, 32);
        byte[] negative = ManagedPbkdf2.DeriveKey("wrong-pass", salt, ManagedPbkdf2.DefaultIterations, 32);

        Assert.True(ManagedCrypto.FixedTimeEquals(expected, positive));
        Assert.False(ManagedCrypto.FixedTimeEquals(expected, negative));
    }

    [Fact]
    public void ManagedCrypto_FixedTimeEquals_HandlesEqualDifferentAndLengthMismatch() {
        byte[] a = new byte[] { 1, 2, 3, 4 };
        byte[] b = new byte[] { 1, 2, 3, 4 };
        byte[] c = new byte[] { 1, 2, 3, 5 };
        byte[] shorter = new byte[] { 1, 2, 3 };

        Assert.True(ManagedCrypto.FixedTimeEquals(a, b));
        Assert.False(ManagedCrypto.FixedTimeEquals(a, c));
        Assert.False(ManagedCrypto.FixedTimeEquals(a, shorter));
        Assert.True(ManagedCrypto.FixedTimeEquals(ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty));
    }

    /* :: :: ManagedCrypto Tests :: END :: */
    // //
    /* :: :: TimeZones & TimeService Tests :: START :: */

    [Theory]
    [InlineData("UTC")]
    [InlineData("Pacific Standard Time")]
    [InlineData("Tokyo Standard Time")]
    [InlineData("AUS Eastern Standard Time")]
    public void TimeZones_ConvertUtcToLocal_ClampsMinAndMaxWithoutThrowing(string timeZoneId) {
        Assert.True(TimeZones.TryFind(timeZoneId, out TimeZoneDefinition? zone));
        Assert.NotNull(zone);

        DateTime minLocal = TimeZones.ConvertUtcToLocal(DateTime.MinValue, zone);
        DateTime maxLocal = TimeZones.ConvertUtcToLocal(DateTime.MaxValue, zone);

        Assert.InRange(minLocal.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
        Assert.InRange(maxLocal.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);

        if (zone.BaseUtcOffsetMinutes < 0) {
            Assert.Equal(DateTime.MinValue.Ticks, minLocal.Ticks);
        } else if (zone.BaseUtcOffsetMinutes > 0) {
            Assert.Equal(DateTime.MaxValue.Ticks, maxLocal.Ticks);
        }
    }

    [Fact]
    public void TimeService_MigratesLegacyTimeZoneFileOnceIntoRegistry() {
        InMemoryVolumeAndFs store = new();
        store.Files[OsPaths.LegacyTimeZonePath] = Encoding.UTF8.GetBytes("Tokyo Standard Time\r\n");

        OsRegistryService registry = new(store, store);
        Assert.True(registry.Load());

        FixedClock clock = new(new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc));
        TimeService timeService = new(clock, registry, store, store);
        timeService.InitializeFromRegistry();

        Assert.Equal("Tokyo Standard Time", timeService.CurrentTimeZoneId);
        Assert.Equal("Tokyo Standard Time", registry.GetString(OsRegistryKeys.SystemTimeZone));
        Assert.Equal(new DateTime(2026, 12, 12, 9, 0, 0), timeService.GetLocalNow());
    }

    [Fact]
    public void TimeService_DefaultsTo12HourClockAndPreservesAcrossTimeZoneChange() {
        InMemoryVolumeAndFs store = new();
        OsRegistryService registry = new(store, store);
        Assert.True(registry.Load());

        FixedClock clock = new(new DateTime(2026, 12, 13, 2, 5, 0, DateTimeKind.Utc));
        TimeService timeService = new(clock, registry, store, store);
        timeService.InitializeFromRegistry();

        Assert.False(timeService.Use24HourClock);
        Assert.Equal("2:05 AM", timeService.FormatTime(timeService.GetLocalNow()));

        // Changing timezone must keep 12-hour clock format intact (Dec 13 is UTC+11 AEDT -> 13:05 -> 1:05 PM).
        Assert.True(timeService.TrySetTimeZone("AUS Eastern Standard Time", out string tzErr), tzErr);
        Assert.False(timeService.Use24HourClock);
        Assert.Equal("1:05 PM", timeService.FormatTime(timeService.GetLocalNow()));

        // Persisting 24-hour clock survives reload and timezone switch.
        Assert.True(timeService.TrySetUse24HourClock(true, out string fmtErr), fmtErr);
        Assert.Equal("13:05", timeService.FormatTime(timeService.GetLocalNow()));

        TimeService reloaded = new(clock, registry, store, store);
        reloaded.InitializeFromRegistry();
        Assert.True(reloaded.Use24HourClock);
        Assert.True(reloaded.TrySetUse24HourClock(false, out _));
        Assert.Equal("1:05 PM", reloaded.FormatTime(reloaded.GetLocalNow()));
    }

    /* :: :: TimeZones & TimeService Tests :: END :: */
    // //
    /* :: :: Test Doubles :: START :: */

    private sealed class FixedClock : IClock {
        private readonly DateTime _utcNow;

        public FixedClock(DateTime utcNow) {
            _utcNow = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        }

        public DateTime GetUtcNow() => _utcNow;

        public string GetFormattedUtcTime() => _utcNow.ToString("yyyy-MM-dd HH:mm:ss");
    }

    private sealed class InMemoryVolumeAndFs : ISystemVolumeService, IFileSystemService {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool HasSystemVolume { get; set; } = true;
        public bool IsSystemVolumeReadOnly { get; set; }
        public string? SystemDriveRoot { get; set; } = @"C:\";

        public IReadOnlyList<string> GetMountedDriveRoots() {
            return SystemDriveRoot is null ? Array.Empty<string>() : new[] { SystemDriveRoot };
        }

        public bool IsDriveReadOnly(string driveRootOrPath) => IsSystemVolumeReadOnly;

        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) {
            totalBytes = 512UL * 1024 * 1024;
            freeBytes = 256UL * 1024 * 1024;
            return HasSystemVolume;
        }

        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) {
            totalBytes = 512UL * 1024 * 1024;
            freeBytes = 256UL * 1024 * 1024;
            isScanning = false;
            return HasSystemVolume;
        }

        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }

        public string ResolveToVfsPath(string path) => path;

        public string ToDisplayPath(string path) => path;

        public bool FileExists(string path) => Files.ContainsKey(path);

        public bool DirectoryExists(string path) => Directories.Contains(path);

        public void EnsureDirectory(string path) => Directories.Add(path);

        public long GetFileLength(string path) => Files.TryGetValue(path, out byte[]? data) ? data.Length : 0L;

        public string ReadAllText(string path) {
            if (!Files.TryGetValue(path, out byte[]? data)) {
                throw new FileNotFoundException("Not found", path);
            }
            return Encoding.UTF8.GetString(data);
        }

        public void WriteAllText(string path, string content) {
            Files[path] = Encoding.UTF8.GetBytes(content);
        }

        public byte[] ReadAllBytes(string path) {
            if (!Files.TryGetValue(path, out byte[]? data)) {
                throw new FileNotFoundException("Not found", path);
            }
            return data;
        }

        public byte[] ReadHeaderBytes(string path, int maxBytes) {
            byte[] data = ReadAllBytes(path);
            int len = Math.Min(data.Length, maxBytes);
            byte[] result = new byte[len];
            Array.Copy(data, 0, result, 0, len);
            return result;
        }

        public void WriteAllBytes(string path, byte[] bytes) => Files[path] = bytes;

        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) {
            if (!overwrite && Files.ContainsKey(destinationPath)) {
                throw new IOException("Destination exists.");
            }
            Files[destinationPath] = ReadAllBytes(sourcePath);
        }

        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) {
            CopyFile(sourcePath, destinationPath, overwrite);
            Files.Remove(sourcePath);
        }

        public void DeleteFile(string path) => Files.Remove(path);

        public void DeleteDirectory(string path, bool recursive = false) => Directories.Remove(path);

        public string[] GetFiles(string path, string searchPattern = "*") => Array.Empty<string>();

        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    /* :: :: Test Doubles :: END :: */
}
