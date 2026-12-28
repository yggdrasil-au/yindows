#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Xunit;
using yggdrasilKernel.Apps.FileExplorer;
using yggdrasilKernel.Apps.Terminal;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Accounts;
using yggdrasilKernel.OS.Security;
using yggdrasilKernel.UI.Core;
using yggdrasilKernel.UI.WindowManager;

namespace Yggdrasil.Core.Tests;

public sealed class DesktopUxAndEncryptionTests {
    /* :: :: ChaCha20-Poly1305 & HKDF Tests :: START :: */

    [Fact]
    public void ChaCha20Poly1305_MatchesRfc8439TestVector_AndRejectsTamperedTagOrAad() {
        Assert.True(ManagedCrypto.TryFromHex("808182838485868788898a8b8c8d8e8f909192939495969798999a9b9c9d9e9f", out byte[] key));
        Assert.True(ManagedCrypto.TryFromHex("070000004041424344454647", out byte[] nonce));
        Assert.True(ManagedCrypto.TryFromHex("50515253c0c1c2c3c4c5c6c7", out byte[] aad));
        byte[] plaintext = Encoding.ASCII.GetBytes(
            "Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it."
        );
        byte[] ciphertext = new byte[plaintext.Length];
        byte[] tag = new byte[ChaCha20Poly1305.TagSize];

        ChaCha20Poly1305.Encrypt(key, nonce, plaintext, aad, ciphertext, tag);
        Assert.Equal("1ae10b594f09e26a7e902ecbd0600691", ManagedCrypto.ToHex(tag));

        byte[] decrypted = new byte[plaintext.Length];
        Assert.True(ChaCha20Poly1305.TryDecrypt(key, nonce, ciphertext, aad, tag, decrypted));
        Assert.Equal(plaintext, decrypted);

        // Tampered tag rejected and output cleared.
        byte[] badTag = (byte[])tag.Clone();
        badTag[0] ^= 0xFF;
        Assert.False(ChaCha20Poly1305.TryDecrypt(key, nonce, ciphertext, aad, badTag, decrypted));
        Assert.All(decrypted, b => Assert.Equal(0, b));

        // Tampered AAD rejected.
        byte[] badAad = (byte[])aad.Clone();
        badAad[0] ^= 0x01;
        Assert.False(ChaCha20Poly1305.TryDecrypt(key, nonce, ciphertext, badAad, tag, decrypted));
    }

    /* :: :: ChaCha20-Poly1305 & HKDF Tests :: END :: */
    // //
    /* :: :: UserVaultService Tests :: START :: */

    [Fact]
    public void UserVaultService_PersistsWrappedDek_SurvivesPasswordChange_AndZeroizesOnLockAndSignOut() {
        TestVolumeFs fs = new();
        TestClock clock = new();
        TestEntropy entropy = new();
        UserVaultService vault = new(fs, fs, entropy);

        UserAccount alice = new("alice-id", "Alice", PrivilegeLevel.Standard, true, "salt", "hash", 10000);
        Assert.True(vault.UnlockForSession(alice, "pass-one", out _));
        Assert.True(vault.Status.IsUnlocked);
        Assert.True(vault.Status.IsPasswordProtected);
        Assert.False(vault.Status.IsHardwareEntropyBacked);

        byte[] secret = Encoding.UTF8.GetBytes("Top secret clipboard entry");
        byte[] aad = Encoding.UTF8.GetBytes("clip|1");
        Assert.True(vault.TryEncrypt("clipboard", secret, aad, out byte[] ct));
        Assert.NotEqual(secret, ct);

        // Wrong domain fails decryption (HKDF domain separation).
        Assert.False(vault.TryDecrypt("history", ct, aad, out _));

        // Change password -> rewrap DEK -> old ciphertext remains decryptable.
        Assert.True(vault.TryRewrapOnPasswordChange(alice, "pass-one", "pass-two", out _));
        vault.LockSession();
        Assert.False(vault.Status.IsUnlocked);
        Assert.False(vault.TryDecrypt("clipboard", ct, aad, out _));

        Assert.True(vault.UnlockForSession(alice, "pass-two", out _));
        Assert.True(vault.TryDecrypt("clipboard", ct, aad, out byte[] roundTrip));
        Assert.Equal(secret, roundTrip);

        vault.ClearSession();
        Assert.False(vault.Status.IsUnlocked);
        Assert.Equal(string.Empty, vault.Status.AccountId);

        // Passwordless account opens ephemeral RAM-only vault.
        UserAccount sys = new("sys-id", "SYSTEM", PrivilegeLevel.System, true, string.Empty, string.Empty, 0);
        Assert.True(vault.UnlockForSession(sys, string.Empty, out _));
        Assert.True(vault.Status.IsUnlocked);
        Assert.False(vault.Status.IsPasswordProtected);
    }

    /* :: :: UserVaultService Tests :: END :: */
    // //
    /* :: :: ClipboardService Tests :: START :: */

    [Fact]
    public void ClipboardService_EncryptsEntries_ExpiresSensitiveSecrets_AndWipesOnSignOut() {
        TestVolumeFs fs = new();
        TestClock clock = new();
        TestEntropy entropy = new();
        UserVaultService vault = new(fs, fs, entropy);
        UserAccount alice = new("alice-id", "Alice", PrivilegeLevel.Standard, true, "salt", "hash", 10000);
        Assert.True(vault.UnlockForSession(alice, "secret123", out _));

        ClipboardService clip = new(vault, entropy, clock);
        Assert.True(clip.SetText("Hello Yggdrasil"));
        Assert.True(clip.TryGetText(out string got));
        Assert.Equal("Hello Yggdrasil", got);
        Assert.Single(clip.GetHistory());

        // Sensitive secret excluded from history and auto-expires.
        Assert.True(clip.SetText("api-key-999", isSensitive: true, ttlSeconds: 15));
        Assert.Single(clip.GetHistory());
        Assert.True(clip.TryGetText(out string sec));
        Assert.Equal("api-key-999", sec);

        clock.AdvanceSeconds(20);
        clip.PurgeExpired(clock.GetUtcNow());
        Assert.False(clip.TryGetText(out _));
        Assert.Equal(ClipboardContentKind.Empty, clip.CurrentKind);

        // History restore works while unlocked, blocked while locked.
        int firstId = clip.GetHistory()[0].EntryId;
        Assert.True(clip.RestoreHistoryEntry(firstId));
        Assert.True(clip.TryGetText(out string restored));
        Assert.Equal("Hello Yggdrasil", restored);

        clip.SetLocked(true);
        Assert.False(clip.TryGetText(out _));
        Assert.Empty(clip.GetHistory());

        clip.OnSignOut();
        Assert.Equal(ClipboardContentKind.Empty, clip.CurrentKind);
        Assert.Empty(clip.GetHistory());
    }

    /* :: :: ClipboardService Tests :: END :: */
    // //
    /* :: :: TextEditState Tests :: START :: */

    [Fact]
    public void TextEditState_SupportsSelectionWordJumpClipboardUndo_AndBlocksPasswordCopy() {
        string clipboardText = string.Empty;
        TextEditState edit = new(maxLength: 64);

        Assert.True(edit.InsertText("hello world"));
        Assert.Equal("hello world", edit.Text);
        Assert.Equal(11, edit.CaretIndex);

        // Word-left + shift select "world", copy, replace, undo.
        Assert.True(edit.HandleKey(new UiKeyPress(ConsoleKey.LeftArrow, '\0', Shift: true, Control: true, Alt: false, IsWinKey: false), () => clipboardText, s => clipboardText = s, out _));
        Assert.Equal("world", edit.GetSelectedText());
        Assert.True(edit.HandleKey(new UiKeyPress(ConsoleKey.C, '\0', false, Control: true, false, false), () => clipboardText, s => clipboardText = s, out _));
        Assert.Equal("world", clipboardText);

        Assert.True(edit.HandleKey(new UiKeyPress(ConsoleKey.X, '\0', false, Control: true, false, false), () => clipboardText, s => clipboardText = s, out bool cutChanged));
        Assert.True(cutChanged);
        Assert.Equal("hello ", edit.Text);

        Assert.True(edit.Undo());
        Assert.Equal("hello world", edit.Text);

        Assert.True(edit.HandleKey(new UiKeyPress(ConsoleKey.A, '\0', false, true, false, false), () => clipboardText, s => clipboardText = s, out _));
        Assert.Equal("hello world", edit.GetSelectedText());

        // Password mode blocks Copy/Cut and suppresses Undo.
        string leaked = "untouched";
        TextEditState pwd = new(maxLength: 32, isPassword: true);
        pwd.InsertText("hunter2");
        pwd.SelectAll();
        pwd.HandleKey(new UiKeyPress(ConsoleKey.C, '\0', false, true, false, false), () => clipboardText, s => leaked = s, out _);
        Assert.Equal("untouched", leaked);
        Assert.False(pwd.CanUndo);
    }

    /* :: :: TextEditState Tests :: END :: */
    // //
    /* :: :: ContextMenuOverlay Tests :: START :: */

    [Fact]
    public void ContextMenuOverlay_ClampsToScreen_NavigatesKeyboard_AndExecutesAction() {
        ContextMenuOverlay menu = new();
        bool invoked = false;
        menu.Show(1900, 1070, new ContextMenuItem[] {
            new("disabled", "Disabled", "", Enabled: false),
            new("sep", string.Empty, string.Empty, false, IsSeparator: true),
            new("go", "Open Item", "Enter", Enabled: true, IsSeparator: false, OnClick: () => invoked = true),
        });

        Assert.True(menu.IsOpen);
        UiInputSnapshot move = new(0, 0, false, false, false, false, 0, false, new[] {
            new UiKeyPress(ConsoleKey.DownArrow, '\0', false, false, false, false),
        });
        Assert.True(menu.Update(move, 1920, 1080, 100));
        Assert.True(menu.Bounds.Right <= 1920);
        Assert.True(menu.Bounds.Bottom <= 1080);

        UiInputSnapshot enter = new(0, 0, false, false, false, false, 0, false, new[] {
            new UiKeyPress(ConsoleKey.Enter, '\r', false, false, false, false),
        });
        Assert.True(menu.Update(enter, 1920, 1080, 100));
        Assert.True(invoked);
        Assert.False(menu.IsOpen);
    }

    /* :: :: ContextMenuOverlay Tests :: END :: */
    // //
    /* :: :: WindowManager Snapping, Alt+Tab & Show Desktop :: START :: */

    [Fact]
    public void WindowManager_SupportsSnappingAltTabAndShowDesktop() {
        TestCompositor comp = new(1920, 1080);
        WindowManagerService wm = new(comp);
        UiRect work = new(0, 0, 1920, 1036);
        wm.SetWorkArea(work);

        TestAppDesc app = new("test.app", "Test App");
        int w1 = wm.OpenApp(app);
        int w2 = wm.OpenApp(app);
        Assert.Equal(w2, wm.FocusedWindowId);

        Assert.True(wm.SnapWindow(w2, WindowSnapSide.Left));
        Assert.Equal(0, wm.GetWindows()[1].Bounds.X);
        Assert.Equal(work.Height, wm.GetWindows()[1].Bounds.Height);
        Assert.Equal(work.Width / 2, wm.GetWindows()[1].Bounds.Width);

        Assert.True(wm.SnapWindow(w2, WindowSnapSide.Right));
        Assert.Equal(work.Width - work.Width / 2, wm.GetWindows()[1].Bounds.X);

        Assert.True(wm.CycleFocus());
        Assert.Equal(w1, wm.FocusedWindowId);

        wm.ToggleShowDesktop();
        Assert.All(wm.GetWindows(), w => Assert.Equal(WindowState.Minimized, w.State));

        wm.ToggleShowDesktop();
        Assert.All(wm.GetWindows(), w => Assert.Equal(WindowState.Normal, w.State));
    }

    /* :: :: WindowManager Snapping, Alt+Tab & Show Desktop :: END :: */
    // //
    /* :: :: File Explorer Copy/Cut/Paste Tests :: START :: */

    [Fact]
    public void FileExplorer_CopiesAndPastesFilesViaEncryptedClipboard() {
        TestVolumeFs fs = new();
        fs.WriteAllText(@"C:\source.txt", "hello");
        TestClock clock = new();
        TestEntropy entropy = new();
        ClipboardService clip = new(vault: null, entropy, clock);
        ContextMenuOverlay menu = new();

        FileExplorerClient explorer = new(fs, fs, executableDispatcher: null, log: null, clip, menu);
        explorer.OnOpen(new DummyHost(), new UiRect(0, 0, 960, 600));
        explorer.NavigateTo(@"C:\");
        Assert.NotEmpty(explorer.Items);

        int fileIdx = -1;
        for (int i = 0; i < explorer.Items.Count; i++) {
            if (string.Equals(explorer.Items[i].Name, "source.txt", StringComparison.OrdinalIgnoreCase)) {
                fileIdx = i;
                break;
            }
        }
        Assert.True(fileIdx >= 0);

        // Select via direct keyboard down moves until source.txt selected.
        for (int i = 0; i <= fileIdx; i++) {
            explorer.Update(new UiInputSnapshot(0, 0, false, false, false, false, 0, false, new[] {
                new UiKeyPress(ConsoleKey.DownArrow, '\0', false, false, false, false),
            }), clock.GetUtcNow(), isFocused: true);
        }

        Assert.True(explorer.CopySelectedToClipboard(isCut: false));
        Assert.True(explorer.PasteFromClipboard());
        Assert.True(fs.FileExists(@"C:\source - Copy.txt"));
        Assert.Equal("hello", fs.ReadAllText(@"C:\source - Copy.txt"));
    }

    /* :: :: File Explorer Copy/Cut/Paste Tests :: END :: */
    // //
    /* :: :: Helpers & Fakes :: START :: */

    private sealed class TestClock : IClock {
        private DateTime _now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        public DateTime GetUtcNow() => _now;
        public string GetFormattedUtcTime() => _now.ToString("HH:mm:ss");
        public void AdvanceSeconds(int seconds) => _now = _now.AddSeconds(seconds);
    }

    private sealed class TestEntropy : IEntropyProvider {
        private ulong _seq = 0x123456789ABCDEF0UL;
        public bool IsHardwareBacked => false;
        public void StirEntropy(ulong sample) => _seq ^= sample + 0x9E3779B97F4A7C15UL;
        public void FillBytes(Span<byte> destination) {
            for (int i = 0; i < destination.Length; i++) {
                _seq = _seq * 6364136223846793005UL + 1442695040888963407UL;
                destination[i] = (byte)(_seq >> 32);
            }
        }
    }

    private sealed class TestVolumeFs : ISystemVolumeService, IFileSystemService {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase) { @"C:\" };

        public bool HasSystemVolume => true;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => @"C:\";
        public IReadOnlyList<string> GetMountedDriveRoots() => new[] { @"C:\" };
        public bool IsDriveReadOnly(string driveRootOrPath) => false;
        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) {
            totalBytes = 100 * 1024 * 1024;
            freeBytes = 80 * 1024 * 1024;
            return true;
        }
        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) {
            isScanning = false;
            return TryGetDriveSpace(driveRoot, out totalBytes, out freeBytes);
        }
        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) { }
        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;

        public bool FileExists(string path) => _files.ContainsKey(path);
        public bool DirectoryExists(string path) => _dirs.Contains(path);
        public void EnsureDirectory(string path) => _dirs.Add(path);
        public long GetFileLength(string path) => _files.TryGetValue(path, out byte[]? d) ? d.Length : 0;
        public string ReadAllText(string path) => Encoding.UTF8.GetString(_files[path]);
        public void WriteAllText(string path, string content) => _files[path] = Encoding.UTF8.GetBytes(content);
        public byte[] ReadAllBytes(string path) => (byte[])_files[path].Clone();
        public byte[] ReadHeaderBytes(string path, int maxBytes) => ReadAllBytes(path);
        public void WriteAllBytes(string path, byte[] bytes) => _files[path] = (byte[])bytes.Clone();
        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) => _files[destinationPath] = (byte[])_files[sourcePath].Clone();
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) {
            _files[destinationPath] = _files[sourcePath];
            _files.Remove(sourcePath);
        }
        public void DeleteFile(string path) => _files.Remove(path);
        public void DeleteDirectory(string path, bool recursive = false) => _dirs.Remove(path);
        public string[] GetFiles(string path, string searchPattern = "*") {
            List<string> results = new();
            string prefix = path.TrimEnd('\\') + "\\";
            foreach (string key in _files.Keys) {
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && key.IndexOf('\\', prefix.Length) < 0) {
                    results.Add(key);
                }
            }
            return results.ToArray();
        }
        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    private sealed class DummyHost : IWindowHost {
        public int WindowId => 1;
        public void Invalidate() { }
        public void SetTitle(string title) { }
        public void RequestClose() { }
        public void RequestDisplayRefresh() { }
        public void RequestDesktopBackgroundRefresh() { }
    }

    private sealed class TestAppDesc : IAppDescriptor {
        public TestAppDesc(string appId, string displayName) { AppId = appId; DisplayName = displayName; }
        public string AppId { get; }
        public string DisplayName { get; }
        public string Category => "Test";
        public bool AllowMultipleInstances => true;
        public int DefaultWidth => 600;
        public int DefaultHeight => 400;
        public int MinWidth => 360;
        public int MinHeight => 260;
        public IWindowClient CreateClient() => new EmptyClient();
    }

    private sealed class EmptyClient : IWindowClient {
        public void OnOpen(IWindowHost host, UiRect initialClientBounds) { }
        public void OnClose() { }
        public void OnResized(UiRect newClientBounds) { }
        public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) { }
        public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) { }
    }

    private sealed class TestCompositor : ICompositor {
        public TestCompositor(int w, int h) { Width = w; Height = h; }
        public int Width { get; }
        public int Height { get; }
        public bool IsDirty => false;
        public UiRect DirtyBounds => new(0, 0, 0, 0);
        public bool HasTrueTypeFont => false;
        public int ScalePercent => 100;
        public int? CustomScalePercent => null;
        public void SetScaleOverride(int? scalePercent) { }
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => logicalPx;
        public int ScaleFont(int logicalPx) => logicalPx;
        public void SetClipRect(UiRect? clipRect) { }
        public void BindDisplay() { }
        public void UnbindDisplay() { }
        public void SetFontBytes(byte[]? ttfBytes) { }
        public void SetCursorImage(int[] argbPixels, int width, int height) { }
        public void SetSolidBackground(uint argb) { }
        public void SetWallpaper(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0) { }
        public void Invalidate(UiRect rect) { }
        public void InvalidateAll() { }
        public void DrawBackground(UiRect rect) { }
        public void FillRect(UiRect rect, uint argb) { }
        public void DrawRectOutline(UiRect rect, uint argb, int thickness = 1) { }
        public void FillCircle(int centerX, int centerY, int radius, uint argb) { }
        public void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels) { }
        public void DrawScaledArgbImage(int x, int y, int dstWidth, int dstHeight, int srcWidth, int srcHeight, int[] argbPixels) { }
        public void DrawText(string text, int x, int y, int fontSize, uint argb) { }
        public int MeasureTextWidth(string text, int fontSize) => text.Length * 7;
        public int MeasureTextHeight(int fontSize) => fontSize + 2;
        public void Present(int cursorX, int cursorY) { }
        public void PaceIdleFrame() { }
    }

    /* :: :: Helpers & Fakes :: END :: */
}
