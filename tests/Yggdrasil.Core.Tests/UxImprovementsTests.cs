#nullable enable
using System;
using System.Collections.Generic;
using Xunit;
using yggdrasilKernel.Apps.Settings;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace Yggdrasil.Core.Tests;

public sealed class UxImprovementsTests {
    /* :: :: DirtyRegionTracker Tests :: START :: */

    [Fact]
    public void DirtyRegionTracker_KeepsDisjointRegionsSeparateAndMergesProximate() {
        DirtyRegionTracker tracker = new();
        tracker.Configure(1920, 1080);

        UiRect clockRect = new(1764, 1036, 156, 44);
        UiRect typingRect = new(120, 160, 220, 32);
        tracker.Invalidate(clockRect);
        tracker.Invalidate(typingRect);

        Assert.True(tracker.HasDirty);
        Assert.False(tracker.IsFullScreen);
        Assert.Equal(2, tracker.Count);
        Assert.True(tracker.ContainsRect(clockRect));
        Assert.True(tracker.ContainsRect(typingRect));
        Assert.False(tracker.ContainsRect(new UiRect(800, 400, 40, 40)));

        // Contained rect is deduplicated.
        tracker.Invalidate(new UiRect(140, 164, 40, 16));
        Assert.Equal(2, tracker.Count);

        // Nearby rect within merge margin expands typing rect.
        tracker.Invalidate(new UiRect(348, 160, 50, 32));
        Assert.Equal(2, tracker.Count);
        Assert.True(tracker.ContainsRect(new UiRect(120, 160, 278, 32)));
    }

    [Fact]
    public void DirtyRegionTracker_CollapsesToFullScreenOnAreaOrCountOverflow() {
        DirtyRegionTracker tracker = new();
        tracker.Configure(1000, 1000);

        // 9 disjoint tiny rects exceed MaxRegions (8) -> collapse to full screen.
        for (int i = 0; i < 9; i++) {
            tracker.Invalidate(new UiRect(i * 100, (i % 3) * 200, 20, 20));
        }

        Assert.True(tracker.IsFullScreen);
        Assert.Equal(1, tracker.Count);
        Assert.Equal(new UiRect(0, 0, 1000, 1000), tracker.BoundingBox);

        tracker.Clear();
        Assert.False(tracker.HasDirty);
        Assert.Equal(0, tracker.Count);

        // Single huge rect >= 65% area collapses to full screen.
        tracker.Invalidate(new UiRect(0, 0, 900, 800));
        Assert.True(tracker.IsFullScreen);
        Assert.Equal(new UiRect(0, 0, 1000, 1000), tracker.BoundingBox);
    }

    /* :: :: DirtyRegionTracker Tests :: END :: */
    // //
    /* :: :: LiveBackgroundSessionState Tests :: START :: */

    [Fact]
    public void LiveBackgroundSessionState_RampsUpOnLock_SettlesOnUnlock_AndResumesPhase() {
        LiveBackgroundSessionState state = new();
        DateTime t = new(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);

        state.EnterLockedOrLogin("procedural.aurora", BackgroundMode.LiveAnimated, t);
        Assert.Equal(LiveMotionState.RampingUp, state.MotionState);
        Assert.True(state.Advance(t, 15, isDesktopOccluded: false));

        // Step ~1.2s at 15 FPS -> ramps up to Running (rate = 1.0).
        for (int i = 0; i < 20; i++) {
            t = t.AddMilliseconds(70);
            state.Advance(t, 15, isDesktopOccluded: false);
        }
        Assert.Equal(LiveMotionState.Running, state.MotionState);
        Assert.InRange(state.MotionRate, 0.99, 1.0);
        double phaseBeforeUnlock = state.PhaseSeconds;
        Assert.True(phaseBeforeUnlock > 0.5);

        // Unlock with SettleOnUnlock -> smoothly decelerates to Settled over ~1.8s.
        state.EnterDesktop("procedural.aurora", BackgroundMode.LiveAnimated, LiveDesktopBehavior.SettleOnUnlock, t);
        Assert.Equal(LiveMotionState.Settling, state.MotionState);
        Assert.Equal(phaseBeforeUnlock, state.PhaseSeconds, 4);

        for (int i = 0; i < 32; i++) {
            t = t.AddMilliseconds(70);
            state.Advance(t, 15, isDesktopOccluded: false);
        }
        Assert.Equal(LiveMotionState.Settled, state.MotionState);
        Assert.Equal(0.0, state.MotionRate);
        double frozenPhase = state.PhaseSeconds;
        Assert.True(frozenPhase > phaseBeforeUnlock);

        // Subsequent settled ticks request zero redraws.
        t = t.AddSeconds(1);
        Assert.False(state.Advance(t, 15, isDesktopOccluded: false));
        Assert.Equal(frozenPhase, state.PhaseSeconds);

        // Re-locking resumes seamlessly from frozenPhase (does NOT reset to 0).
        state.EnterLockedOrLogin("procedural.aurora", BackgroundMode.LiveAnimated, t);
        Assert.Equal(LiveMotionState.RampingUp, state.MotionState);
        Assert.Equal(frozenPhase, state.PhaseSeconds, 6);
    }

    [Fact]
    public void LiveBackgroundSessionState_PausesAlwaysAnimateWhenDesktopOccluded() {
        LiveBackgroundSessionState state = new();
        DateTime t = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

        state.EnterDesktop("procedural.ocean", BackgroundMode.LiveAnimated, LiveDesktopBehavior.AlwaysAnimate, t);
        Assert.True(state.Advance(t, 15, isDesktopOccluded: false));

        t = t.AddMilliseconds(100);
        Assert.True(state.Advance(t, 15, isDesktopOccluded: false));
        double phaseBeforeOcclude = state.PhaseSeconds;

        t = t.AddMilliseconds(100);
        Assert.False(state.Advance(t, 15, isDesktopOccluded: true));
        Assert.Equal(phaseBeforeOcclude, state.PhaseSeconds);
    }

    /* :: :: LiveBackgroundSessionState Tests :: END :: */
    // //
    /* :: :: Procedural & Tier 2/3 Codec Tests :: START :: */

    [Fact]
    public void LiveBackgroundRenderer_AllBuiltInScenesProduceOpaquePixelsAndDistinctSolarHours() {
        const int w = 64;
        const int h = 36;
        int[] bufA = new int[w * h];
        int[] bufB = new int[w * h];

        string[] livePacks = { "procedural.aurora", "procedural.ocean", "procedural.cosmos" };
        foreach (string pack in livePacks) {
            LiveBackgroundRenderer.RenderProcedural(pack, 0.0, 12.0, bufA, w, h);
            LiveBackgroundRenderer.RenderProcedural(pack, 2.5, 12.0, bufB, w, h);

            Assert.Equal(0xFFu, ((uint)bufA[0]) >> 24);
            Assert.NotEqual(bufA, bufB);
        }

        LiveBackgroundRenderer.RenderProcedural("procedural.solar", 0.0, 0.0, bufA, w, h);   // Midnight
        LiveBackgroundRenderer.RenderProcedural("procedural.solar", 0.0, 13.0, bufB, w, h);  // Midday
        Assert.True(AverageLuma(bufB, w * 4) > AverageLuma(bufA, w * 4));
    }

    [Fact]
    public void DynamicManifestAndYbgLoopContainer_ParseAndRoundTripProperly() {
        string manifest = "# comment\n18.5|dusk.png\n6.0|dawn.png\n12|noon.png\ninvalid-line\n25|bad.png\n";
        Assert.True(LiveBackgroundRenderer.TryParseDynamicManifest(manifest, out List<DynamicKeyframeRef> refs));
        Assert.Equal(3, refs.Count);
        Assert.Equal(6.0, refs[0].Hour);
        Assert.Equal("dawn.png", refs[0].RelativePath);
        Assert.Equal(12.0, refs[1].Hour);
        Assert.Equal(18.5, refs[2].Hour);

        // Tier 3 YBG1 RLE round-trip
        int[] frame0 = new int[16 * 9];
        int[] frame1 = new int[16 * 9];
        for (int i = 0; i < frame0.Length; i++) {
            frame0[i] = i < 72 ? unchecked((int)0xFF0078D4u) : unchecked((int)0xFF102030u);
            frame1[i] = (i % 3 == 0) ? unchecked((int)0xFFE84030u) : unchecked((int)0xFF203040u);
        }

        byte[] encoded = YbgLoopContainer.EncodeRgb565Rle(16, 9, 12, new[] { frame0, frame1 });
        Assert.True(YbgLoopContainer.TryParse(encoded, out YbgLoopContainer? loop, out string err), err);
        Assert.NotNull(loop);
        Assert.Equal(16, loop.Width);
        Assert.Equal(9, loop.Height);
        Assert.Equal(2, loop.FrameCount);
        Assert.Equal(12, loop.Fps);

        int[] decoded = new int[16 * 9];
        Assert.True(loop.DecodeFrame(0, decoded));
        int topR = (decoded[0] >> 16) & 0xFF;
        int topG = (decoded[0] >> 8) & 0xFF;
        int topB = decoded[0] & 0xFF;
        Assert.Equal(0, topR);
        Assert.InRange(topG, 116, 124);
        Assert.InRange(topB, 206, 218);

        Assert.True(loop.DecodeFrame(1, decoded));
        Assert.True(((decoded[0] >> 16) & 0xFF) > 200);

        Assert.False(YbgLoopContainer.TryParse(new byte[] { 1, 2, 3, 4 }, out _, out _));
        byte[] badMagic = (byte[])encoded.Clone();
        badMagic[0] = (byte)'X';
        Assert.False(YbgLoopContainer.TryParse(badMagic, out _, out _));
    }

    /* :: :: Procedural & Tier 2/3 Codec Tests :: END :: */
    // //
    /* :: :: Settings Live Personalization Tests :: START :: */

    [Fact]
    public void SettingsClient_AppliesLiveScenesBehaviorAndFps() {
        LiveTestAssetService assets = new();
        LiveTestDisplay display = new();
        LiveTestRegistry registry = new();
        LiveTestTime time = new();
        LiveTestAccounts accounts = new();
        LiveTestSession session = new(accounts.SystemAccount);
        LiveTestWindowHost host = new();

        SettingsClient client = new(display, registry, assets, time, accounts, session);
        client.OnOpen(host, new UiRect(0, 0, 880, 520));

        Assert.True(client.ApplyLiveBackground(forLockScreen: false, "procedural.ocean", BackgroundMode.LiveAnimated));
        Assert.Equal(BackgroundMode.LiveAnimated, assets.GetDesktopBackgroundSettings().Mode);
        Assert.Equal("procedural.ocean", assets.GetDesktopBackgroundSettings().LivePackId);
        Assert.Equal(1, host.BackgroundRefreshCount);

        Assert.True(client.ApplyLiveBackground(forLockScreen: true, "procedural.solar", BackgroundMode.DynamicTimeOfDay));
        Assert.Equal(BackgroundMode.DynamicTimeOfDay, assets.GetLockScreenBackgroundSettings().Mode);
        Assert.Equal("procedural.solar", assets.GetLockScreenBackgroundSettings().LivePackId);
        Assert.Equal(1, host.BackgroundRefreshCount);

        Assert.True(client.ApplyLiveDesktopBehavior(LiveDesktopBehavior.AlwaysAnimate));
        Assert.Equal(LiveDesktopBehavior.AlwaysAnimate, assets.GetDesktopBackgroundSettings().DesktopBehavior);
        Assert.Equal(2, host.BackgroundRefreshCount);

        Assert.True(client.ApplyLiveTargetFps(60)); // Clamped to 30
        Assert.Equal(30, assets.GetDesktopBackgroundSettings().TargetFps);
        Assert.Equal(3, host.BackgroundRefreshCount);
    }

    /* :: :: Settings Live Personalization Tests :: END :: */
    // //
    /* :: :: Helpers & Fakes :: START :: */

    private static double AverageLuma(int[] pixels, int count) {
        double sum = 0;
        for (int i = 0; i < count; i++) {
            int p = pixels[i];
            sum += ((p >> 16) & 0xFF) * 0.299 + ((p >> 8) & 0xFF) * 0.587 + (p & 0xFF) * 0.114;
        }
        return sum / Math.Max(1, count);
    }

    private sealed class LiveTestWindowHost : IWindowHost {
        public int WindowId => 1;
        public int BackgroundRefreshCount { get; private set; }
        public void Invalidate() { }
        public void SetTitle(string title) { }
        public void RequestClose() { }
        public void RequestDisplayRefresh() { }
        public void RequestDesktopBackgroundRefresh() => BackgroundRefreshCount++;
    }

    private sealed class LiveTestAssetService : IAssetService {
        private BackgroundMode _desktopMode = BackgroundMode.Image;
        private string _desktopPack = "procedural.aurora";
        private BackgroundMode _lockMode = BackgroundMode.Image;
        private string _lockPack = "procedural.aurora";
        private LiveDesktopBehavior _behavior = LiveDesktopBehavior.SettleOnUnlock;
        private int _fps = 15;

        public BackgroundSettings GetDesktopBackgroundSettings() =>
            new(_desktopMode, 0xFF005A9Eu, string.Empty, _desktopPack, _behavior, _fps);

        public BackgroundSettings GetLockScreenBackgroundSettings() =>
            new(_lockMode, 0xFF004275u, string.Empty, _lockPack, _behavior, _fps);

        public bool SetDesktopBackgroundImage(string path, out string error) { _desktopMode = BackgroundMode.Image; error = string.Empty; return true; }
        public bool SetDesktopBackgroundColor(string hexColor, out string error) { _desktopMode = BackgroundMode.SolidColor; error = string.Empty; return true; }
        public bool SetLockBackgroundImage(string path, out string error) { _lockMode = BackgroundMode.Image; error = string.Empty; return true; }
        public bool SetLockBackgroundColor(string hexColor, out string error) { _lockMode = BackgroundMode.SolidColor; error = string.Empty; return true; }

        public bool SetDesktopLiveBackground(string packId, BackgroundMode mode, out string error) {
            _desktopPack = packId;
            _desktopMode = mode;
            error = string.Empty;
            return true;
        }

        public bool SetLockLiveBackground(string packId, BackgroundMode mode, out string error) {
            _lockPack = packId;
            _lockMode = mode;
            error = string.Empty;
            return true;
        }

        public bool SetLiveDesktopBehavior(LiveDesktopBehavior behavior, out string error) {
            _behavior = behavior;
            error = string.Empty;
            return true;
        }

        public bool SetLiveTargetFps(int fps, out string error) {
            _fps = Math.Clamp(fps, 5, 30);
            error = string.Empty;
            return true;
        }

        public AssetLoadResult LoadFontBytes() => new(UiAssetKind.Font, false, string.Empty, null, 0, 0, null, string.Empty);
        public AssetLoadResult LoadCursorImage() => new(UiAssetKind.Cursor, false, string.Empty, null, 0, 0, null, string.Empty);
        public AssetLoadResult LoadStartLogoImage() => new(UiAssetKind.StartLogo, false, string.Empty, null, 0, 0, null, string.Empty);
        public AssetLoadResult LoadWallpaperImage(UiAssetKind kind, string path) => new(kind, false, path, null, 0, 0, null, string.Empty);
    }

    private sealed class LiveTestDisplay : IDisplayModeController {
        public DisplayOwnerMode CurrentMode => DisplayOwnerMode.GraphicalCompositor;
        public int ScreenWidth => 1920;
        public int ScreenHeight => 1080;
        public DisplayInfo GetDisplayInfo() => new("Firmware", "display", 1920, 1080, 32, true, false, null, null);
        public void EnterBootMenu() { }
        public void EnterPreOsConsole(Action? consoleRedrawCallback = null) { }
        public void EnterGraphicalMode() { }
        public void EnterHaltedScreen(string message) { }
        public void DrainHardwareInput() { }
        public void ConfigurePreferredResolution(int? width, int? height) { }
        public void ClearPreferredResolution() { }
        public IReadOnlyList<DisplayResolution> GetAvailableResolutions() => new[] { new DisplayResolution(1920, 1080, 32, 0) };
        public bool TrySelectResolution(int width, int height, out string message) { message = string.Empty; return true; }
    }

    private sealed class LiveTestRegistry : IRegistryService {
        private readonly Dictionary<string, RegistryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        public bool IsVolatileFallback => false;
        public long Sequence => 1;
        public bool Load() => true;
        public bool Save() => true;
        public bool TryGetEntry(string key, out RegistryEntry? entry) => _entries.TryGetValue(key, out entry);
        public string GetString(string key, string defaultValue = "") => _entries.TryGetValue(key, out RegistryEntry? e) ? e.RawValue : defaultValue;
        public int GetInt(string key, int defaultValue = 0) => _entries.TryGetValue(key, out RegistryEntry? e) && int.TryParse(e.RawValue, out int n) ? n : defaultValue;
        public bool GetBool(string key, bool defaultValue = false) => _entries.TryGetValue(key, out RegistryEntry? e) && bool.TryParse(e.RawValue, out bool b) ? b : defaultValue;
        public void SetString(string key, string value) => _entries[key] = new RegistryEntry(key, RegistryValueType.String, value);
        public void SetInt(string key, int value) => _entries[key] = new RegistryEntry(key, RegistryValueType.Int32, value.ToString());
        public void SetBool(string key, bool value) => _entries[key] = new RegistryEntry(key, RegistryValueType.Boolean, value.ToString());
        public bool DeleteKey(string key) => _entries.Remove(key);
        public IReadOnlyList<RegistryEntry> ListEntries(string? prefix = null) => new List<RegistryEntry>(_entries.Values);
    }

    private sealed class LiveTestTime : ITimeService {
        public string CurrentTimeZoneId => "UTC";
        public string CurrentTimeZoneDisplayName => "(UTC) Coordinated Universal Time";
        public bool Use24HourClock => false;
        public IReadOnlyList<TimeZoneSummary> GetAvailableTimeZones() => Array.Empty<TimeZoneSummary>();
        public DateTime GetUtcNow() => new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        public DateTime GetLocalNow() => GetUtcNow();
        public DateTime ConvertUtcToLocal(DateTime utcTime) => utcTime;
        public string FormatTime(DateTime localTime, bool includeSeconds = false) => "12:00 PM";
        public bool TrySetTimeZone(string timeZoneId, out string error) { error = string.Empty; return true; }
        public bool TrySetTimeZoneByIndex(int oneBasedIndex, out string error) { error = string.Empty; return true; }
        public bool TrySetUse24HourClock(bool use24Hour, out string error) { error = string.Empty; return true; }
        public void InitializeFromRegistry() { }
    }

    private sealed class LiveTestAccounts : IAccountService {
        public UserAccount SystemAccount { get; } = new("S-1-5-18", "SYSTEM", PrivilegeLevel.System, true, string.Empty, string.Empty, 0);
        public bool IsVolatileFallback => false;
        public long Sequence => 1;
        public bool Load() => true;
        public bool Save() => true;
        public IReadOnlyList<UserAccount> ListAccounts() => new[] { SystemAccount };
        public UserAccount? FindByUsername(string username) => SystemAccount;
        public UserAccount GetDefaultAccount() => SystemAccount;
        public bool CreateAccount(string username, string? password, PrivilegeLevel privilegeLevel, bool isInteractive, out string error) { error = string.Empty; return true; }
        public bool SetPassword(string username, string? newPassword, out string error) { error = string.Empty; return true; }
        public bool DeleteAccount(string username, out string error) { error = string.Empty; return true; }
        public bool VerifyCredentials(string username, string? password, out UserAccount? account, out string error) { account = SystemAccount; error = string.Empty; return true; }
        public bool UpdateAccount(string username, PrivilegeLevel privilegeLevel, bool isInteractive, out string error) { error = string.Empty; return true; }
        public AuthResult Authenticate(string username, string? password) => new(true, SystemAccount, string.Empty);
    }

    private sealed class LiveTestSession : ISessionManager {
        public LiveTestSession(UserAccount account) { ActiveAccount = account; }
        public UserAccount? ActiveAccount { get; private set; }
        public SessionState State => SessionState.Active;
        public void SignIn(UserAccount account) => ActiveAccount = account;
        public void Lock() { }
        public void Unlock() { }
        public void SignOut() => ActiveAccount = null;
    }

    /* :: :: Helpers & Fakes :: END :: */
}
