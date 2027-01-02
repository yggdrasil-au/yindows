#nullable enable
using System;
using System.Collections.Generic;
using Xunit;
using yggdrasilKernel.Apps.FileExplorer;
using yggdrasilKernel.Apps.Settings;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.WindowManager;

namespace Yggdrasil.Core.Tests;

public sealed class Phase2WindowAndSettingsTests {
    /* :: :: AppRegistry & WindowManager Tests :: START :: */

    [Fact]
    public void AppRegistry_RegistersDeduplicatesAndRetrievesDescriptors() {
        AppRegistry registry = new();
        DummyAppDescriptor first = new("app.alpha", "Alpha", allowMultiple: false);
        DummyAppDescriptor replacement = new("APP.ALPHA", "Alpha Updated", allowMultiple: false);
        DummyAppDescriptor second = new("app.beta", "Beta", allowMultiple: true);

        registry.Register(first);
        registry.Register(second);
        registry.Register(replacement);

        IReadOnlyList<IAppDescriptor> all = registry.GetAll();
        Assert.Equal(2, all.Count);
        Assert.True(registry.TryGet("app.alpha", out IAppDescriptor? fetched));
        Assert.NotNull(fetched);
        Assert.Equal("Alpha Updated", fetched.DisplayName);
    }

    [Fact]
    public void WindowManager_SingletonFocusAndMinimizeRestoreWork() {
        FakeCompositor compositor = new(1920, 1080);
        WindowManagerService wm = new(compositor);
        wm.SetWorkArea(new UiRect(0, 0, 1920, 1017));

        DummyAppDescriptor singleton = new("yggdrasil.settings", "Settings", allowMultiple: false);
        int firstId = wm.OpenApp(singleton);
        int secondId = wm.OpenApp(singleton);

        Assert.Equal(firstId, secondId);
        Assert.Single(wm.GetWindows());
        Assert.Equal(firstId, wm.FocusedWindowId);

        Assert.True(wm.ToggleMinimize(firstId));
        Assert.Equal(WindowState.Minimized, wm.GetWindows()[0].State);
        Assert.Null(wm.FocusedWindowId);

        int thirdId = wm.OpenApp(singleton);
        Assert.Equal(firstId, thirdId);
        Assert.Equal(WindowState.Normal, wm.GetWindows()[0].State);
        Assert.Equal(firstId, wm.FocusedWindowId);
    }

    [Fact]
    public void WindowManager_MaximizeAndTitleBarDragRespectWorkArea() {
        FakeCompositor compositor = new(1280, 720);
        WindowManagerService wm = new(compositor);
        UiRect workArea = new(0, 0, 1280, 678);
        wm.SetWorkArea(workArea);

        DummyAppDescriptor app = new("app.doc", "Doc", allowMultiple: true);
        int id = wm.OpenApp(app);
        UiRect originalBounds = wm.GetWindows()[0].Bounds;

        Assert.True(wm.ToggleMaximize(id));
        Assert.Equal(WindowState.Maximized, wm.GetWindows()[0].State);
        Assert.Equal(workArea, wm.GetWindows()[0].Bounds);

        Assert.True(wm.ToggleMaximize(id));
        Assert.Equal(WindowState.Normal, wm.GetWindows()[0].State);
        Assert.Equal(originalBounds, wm.GetWindows()[0].Bounds);

        // Drag titlebar far above work area and past bottom edge to verify clamping.
        int dragStartX = originalBounds.X + 40;
        int dragStartY = originalBounds.Y + 12;
        wm.Update(CreatePointerInput(dragStartX, dragStartY, leftPressed: true, leftJustPressed: true), DateTime.UtcNow);
        wm.Update(CreatePointerInput(dragStartX, -400, leftPressed: true, leftJustPressed: false), DateTime.UtcNow);
        UiRect topClamped = wm.GetWindows()[0].Bounds;
        Assert.True(topClamped.Y >= workArea.Y);

        wm.Update(CreatePointerInput(dragStartX, 2000, leftPressed: true, leftJustPressed: false), DateTime.UtcNow);
        UiRect bottomClamped = wm.GetWindows()[0].Bounds;
        Assert.True(bottomClamped.Y <= workArea.Bottom - 16);

        wm.Update(CreatePointerInput(dragStartX, 2000, leftPressed: false, leftJustPressed: false), DateTime.UtcNow);
    }

    [Fact]
    public void WindowManager_ZOrderAndCloseAllLifecycle() {
        FakeCompositor compositor = new(1920, 1080);
        WindowManagerService wm = new(compositor);
        wm.SetWorkArea(new UiRect(0, 0, 1920, 1017));

        DummyAppDescriptor multi = new("app.note", "Note", allowMultiple: true);
        int id1 = wm.OpenApp(multi);
        int id2 = wm.OpenApp(multi);

        Assert.Equal(id2, wm.FocusedWindowId);
        Assert.True(wm.FocusWindow(id1));
        Assert.Equal(id1, wm.FocusedWindowId);

        wm.Render(compositor);
        Assert.True(compositor.ClipRectSetCount > 0);
        Assert.Null(compositor.ActiveClipRect);

        wm.CloseAll();
        Assert.False(wm.HasOpenWindows);
        Assert.Empty(wm.GetWindows());
        Assert.Null(wm.FocusedWindowId);
    }

    /* :: :: AppRegistry & WindowManager Tests :: END :: */
    // //
    /* :: :: Settings App Tests :: START :: */

    [Fact]
    public void SettingsClient_AppliesDisplayAndBackgroundAndTimeAndAccounts() {
        FakeDisplayController display = new(supportsSwitching: true);
        FakeRegistryService registry = new();
        FakeAssetService assets = new();
        ITimeService time = new FakeTimeService();
        FakeAccountService accounts = new();
        FakeSessionManager session = new(accounts.ActiveSystem);

        SettingsClient client = new(display, registry, assets, time, accounts, session);
        FakeWindowHost host = new();
        client.OnOpen(host, new UiRect(10, 40, 880, 520));

        // 1. Display resolution apply triggers persistence and live display refresh.
        Assert.True(client.ApplyResolutionByIndex(1));
        Assert.Equal(1920, registry.GetInt(@"HKLM\System\Display\Width", 0));
        Assert.Equal(1080, registry.GetInt(@"HKLM\System\Display\Height", 0));
        Assert.True(host.DisplayRefreshCount == 1);

        // 2. Personalization Desktop vs Lock Screen.
        Assert.True(client.ApplyBackgroundColor(forLockScreen: false, "#0078D7"));
        Assert.Equal(1, host.BackgroundRefreshCount);
        Assert.True(client.ApplyBackgroundColor(forLockScreen: true, "#1B1B2F"));
        Assert.Equal(1, host.BackgroundRefreshCount);

        // 3. Timezone change preserves default 12-hour clock; toggling 12h/24h persists.
        Assert.False(time.Use24HourClock);
        Assert.True(client.ApplyTimeZoneByIndex(0));
        Assert.False(time.Use24HourClock);
        Assert.True(client.SetClockFormat(true));
        Assert.True(time.Use24HourClock);
        Assert.True(client.SetClockFormat(false));
        Assert.False(time.Use24HourClock);

        // 4. Account CRUD, UAC-only admin creation, role/login toggling, and SYSTEM delete protection.
        Assert.False(client.DeleteSelectedAccount(0));
        Assert.True(client.CreateUserAccount("AdminAuth", "uac123", PrivilegeLevel.Admin, isInteractive: false));
        Assert.Equal(2, accounts.ListAccounts().Count);
        Assert.False(accounts.ListAccounts()[1].IsInteractive);
        Assert.Equal(PrivilegeLevel.Admin, accounts.ListAccounts()[1].PrivilegeLevel);

        Assert.True(client.ToggleSelectedAccountInteractive(1));
        Assert.True(accounts.ListAccounts()[1].IsInteractive);
        Assert.True(client.ToggleSelectedAccountRole(1));
        Assert.Equal(PrivilegeLevel.Standard, accounts.ListAccounts()[1].PrivilegeLevel);

        Assert.True(client.UpdateSelectedAccountPassword(1, "newpw"));
        Assert.True(client.DeleteSelectedAccount(1));
        Assert.Single(accounts.ListAccounts());
    }

    [Fact]
    public void SettingsClient_StandardUserCannotModifyOtherUsersOrCreateAccounts() {
        FakeDisplayController display = new(supportsSwitching: true);
        FakeRegistryService registry = new();
        FakeAssetService assets = new();
        ITimeService time = new FakeTimeService();
        FakeAccountService accounts = new();
        Assert.True(accounts.CreateAccount("alice", "pw", PrivilegeLevel.Standard, true, out _));
        UserAccount alice = accounts.FindByUsername("alice")!;
        FakeSessionManager session = new(alice);

        SettingsClient client = new(display, registry, assets, time, accounts, session);
        FakeWindowHost host = new();
        client.OnOpen(host, new UiRect(0, 0, 880, 520));

        // Standard user auto-selects their own account on open so self-password change works immediately.
        Assert.Equal(1, client.SelectedAccountIndex);

        // Standard user cannot change SYSTEM (index 0) password, create accounts, toggle roles, or delete accounts.
        Assert.False(client.UpdateSelectedAccountPassword(0, "hacked"));
        Assert.Contains("Administrator", client.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(client.CreateUserAccount("bob", "pw"));
        Assert.False(client.ToggleSelectedAccountRole(0));
        Assert.False(client.ToggleSelectedAccountInteractive(0));
        Assert.False(client.DeleteSelectedAccount(0));

        // Standard user CAN change their own password (index 1).
        Assert.True(client.UpdateSelectedAccountPassword(1, "newselfpw"));

        // Integrated UAC elevation: standard credentials and wrong password fail; UAC-Only admin succeeds.
        Assert.True(accounts.CreateAccount("AdminAuth", "uacpass", PrivilegeLevel.Admin, false, out _));
        Assert.False(client.TryElevateWithCredentials("alice", "newselfpw"));
        Assert.False(client.TryElevateWithCredentials("AdminAuth", "wrong"));
        Assert.True(client.TryElevateWithCredentials("AdminAuth", "uacpass"));
        Assert.True(client.IsUacElevated);
        Assert.True(client.IsActiveSessionElevated());
        Assert.True(client.CreateUserAccount("bob", "bobpw"));

        // Dropping UAC or closing resets elevation cleanly.
        client.DropElevation();
        Assert.False(client.IsUacElevated);
        Assert.False(client.CreateUserAccount("carol", "pw"));

        Assert.True(client.TryElevateWithCredentials("AdminAuth", "uacpass"));
        client.OnClose();
        Assert.False(client.IsUacElevated);
    }

    [Fact]
    public void SettingsClient_RebuildsButtonHitboxesWhenMovedBoundsRendered() {
        FakeDisplayController display = new(supportsSwitching: true);
        FakeRegistryService registry = new();
        FakeAssetService assets = new();
        ITimeService time = new FakeTimeService();
        FakeAccountService accounts = new();
        FakeSessionManager session = new(accounts.ActiveSystem);
        FakeCompositor compositor = new(1920, 1080);

        SettingsClient client = new(display, registry, assets, time, accounts, session);
        FakeWindowHost host = new();
        client.OnOpen(host, new UiRect(10, 40, 880, 520));
        client.Render(compositor, new UiRect(10, 40, 880, 520), true);

        // Simulate window moved right/down and rendered at new clientBounds before Update.
        UiRect movedBounds = new(400, 200, 880, 520);
        client.Render(compositor, movedBounds, true);

        // Click second sidebar nav item ("Personalization") at moved position.
        int scale = compositor.ScalePercent;
        int clickX = movedBounds.X + (40 * scale + 50) / 100;
        int clickY = movedBounds.Y + ((48 + 36 + 4 + 12) * scale + 50) / 100;
        client.Update(CreatePointerInput(clickX, clickY, true, true), DateTime.UtcNow, true);

        Assert.Equal(SettingsPage.Personalization, client.ActivePage);
    }

    [Fact]
    public void SettingsClient_BlocksDisplayApplyOnFirmwareAdapter() {
        FakeDisplayController firmwareDisplay = new(supportsSwitching: false);
        FakeRegistryService registry = new();
        FakeAssetService assets = new();
        ITimeService time = new FakeTimeService();
        FakeAccountService accounts = new();
        FakeSessionManager session = new(accounts.ActiveSystem);

        SettingsClient client = new(firmwareDisplay, registry, assets, time, accounts, session);
        FakeWindowHost host = new();
        client.OnOpen(host, new UiRect(0, 0, 880, 520));

        Assert.False(client.ApplyResolutionByIndex(0));
        Assert.Equal(0, host.DisplayRefreshCount);
        Assert.Contains("firmware", client.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SettingsClient_AppliesAndPersistsCustomDisplayScale_AndResetsToAuto() {
        FakeDisplayController firmwareDisplay = new(supportsSwitching: false);
        FakeRegistryService registry = new();
        FakeAssetService assets = new();
        ITimeService time = new FakeTimeService();
        FakeAccountService accounts = new();
        FakeSessionManager session = new(accounts.ActiveSystem);

        SettingsClient client = new(firmwareDisplay, registry, assets, time, accounts, session);
        FakeWindowHost host = new();
        client.OnOpen(host, new UiRect(0, 0, 880, 560));
        Assert.Null(client.GetConfiguredDisplayScale());

        // Custom display scale applies live even on firmware-managed adapters (e.g., QEMU VGA).
        Assert.True(client.ApplyDisplayScale(125));
        Assert.Equal(125, client.GetConfiguredDisplayScale());
        Assert.Equal(125, registry.GetInt(@"HKLM\System\Display\ScalePercent", 0));
        Assert.Equal(1, host.DisplayRefreshCount);
        Assert.Contains("125%", client.StatusMessage, StringComparison.OrdinalIgnoreCase);

        // Resetting back to Auto clears the registry key and triggers a live refresh.
        Assert.True(client.ApplyDisplayScale(null));
        Assert.Null(client.GetConfiguredDisplayScale());
        Assert.False(registry.TryGetEntry(@"HKLM\System\Display\ScalePercent", out _));
        Assert.Equal(2, host.DisplayRefreshCount);
        Assert.Contains("Auto", client.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    /* :: :: Settings App Tests :: END :: */
    // //
    /* :: :: EDID, Resize & FileExplorer Tests :: START :: */

    [Fact]
    public void EdidParser_ParsesValidBlockAndRejectsCorrupt() {
        byte[] bad = new byte[128];
        Assert.False(EdidParser.TryParse(bad, out _));

        byte[] edid = new byte[128];
        // EDID magic header
        edid[0] = 0x00;
        edid[1] = 0xFF;
        edid[2] = 0xFF;
        edid[3] = 0xFF;
        edid[4] = 0xFF;
        edid[5] = 0xFF;
        edid[6] = 0xFF;
        edid[7] = 0x00;
        // Manufacturer "QEM": Q(17), E(5), M(13) -> (17<<10)|(5<<5)|13 = 0x44AD
        edid[8] = 0x44;
        edid[9] = 0xAD;
        edid[10] = 0x34;
        edid[11] = 0x12; // ProductCode 0x1234
        edid[16] = 10;   // Week 10
        edid[17] = 36;   // Year 2026 (1990 + 36)
        edid[18] = 1;    // Version 1.4
        edid[19] = 4;
        edid[21] = 60;   // 60 cm
        edid[22] = 34;   // 34 cm

        // Descriptor 1 (offset 54): 2560x1440 @ 60Hz (~241.50 MHz pixel clock = 24150 * 10kHz = 0x5E56)
        edid[54] = 0x56;
        edid[55] = 0x5E;
        // hActive=2560 (0xA00), hBlank=160 (0x0A0)
        edid[56] = 0x00;
        edid[57] = 0xA0;
        edid[58] = 0xA0;
        // vActive=1440 (0x5A0), vBlank=41 (0x029)
        edid[59] = 0xA0;
        edid[60] = 0x29;
        edid[61] = 0x50;

        // Descriptor 2 (offset 72): Monitor Name 0xFC "QEMU Monitor"
        edid[75] = 0xFC;
        byte[] nameBytes = System.Text.Encoding.ASCII.GetBytes("QEMU Monitor\n");
        Array.Copy(nameBytes, 0, edid, 77, nameBytes.Length);

        Assert.True(EdidParser.TryParse(edid, out EdidInfo parsed));
        Assert.Equal("QEM", parsed.ManufacturerId);
        Assert.Equal((ushort)0x1234, parsed.ProductCode);
        Assert.Equal(2026, parsed.ManufactureYear);
        Assert.Equal(1, parsed.VersionMajor);
        Assert.Equal(4, parsed.VersionMinor);
        Assert.Equal(60, parsed.WidthCm);
        Assert.Equal(34, parsed.HeightCm);
        Assert.Equal(2560, parsed.PreferredWidth);
        Assert.Equal(1440, parsed.PreferredHeight);
        Assert.Equal(60, parsed.PreferredRefreshHz);
        Assert.Equal("QEMU Monitor", parsed.MonitorName);
    }

    [Fact]
    public void WindowManager_EdgeResizeAndResolutionRescaleWork() {
        FakeCompositor lowRes = new(1024, 768);
        WindowManagerService wm = new(lowRes);
        wm.SetWorkArea(new UiRect(0, 0, 1024, 734));

        DummyAppDescriptor app = new("app.resize", "ResizeApp", allowMultiple: false);
        wm.OpenApp(app);
        UiRect initialBounds = wm.GetWindows()[0].Bounds;

        // Drag bottom-right corner to expand width/height by +100, +80.
        int startX = initialBounds.Right - 2;
        int startY = initialBounds.Bottom - 2;
        wm.Update(CreatePointerInput(startX, startY, leftPressed: true, leftJustPressed: true), DateTime.UtcNow);
        wm.Update(CreatePointerInput(startX + 100, startY + 80, leftPressed: true, leftJustPressed: false), DateTime.UtcNow);
        wm.Update(CreatePointerInput(startX + 100, startY + 80, leftPressed: false, leftJustPressed: false), DateTime.UtcNow);

        UiRect resizedBounds = wm.GetWindows()[0].Bounds;
        Assert.Equal(initialBounds.Width + 100, resizedBounds.Width);
        Assert.Equal(initialBounds.Height + 80, resizedBounds.Height);

        // Simulated resolution switch to 2560x1440: rescale Normal window to higher DPI.
        FakeCompositor highRes = new(2560, 1440);
        WindowManagerService highWm = new(highRes);
        // Start at 1024x768 workArea first so SetWorkArea detects scale change cleanly.
        WindowManagerService transitionWm = new(new SwitchableScaleCompositor());
        transitionWm.SetWorkArea(new UiRect(0, 0, 1024, 734));
        transitionWm.OpenApp(app);
        UiRect beforeRescale = transitionWm.GetWindows()[0].Bounds;

        SwitchableScaleCompositor.Force2560 = true;
        transitionWm.SetWorkArea(new UiRect(0, 0, 2560, 1356));
        UiRect afterRescale = transitionWm.GetWindows()[0].Bounds;
        SwitchableScaleCompositor.Force2560 = false;

        Assert.True(afterRescale.Width > beforeRescale.Width);
        Assert.True(afterRescale.Height > beforeRescale.Height);
    }

    [Fact]
    public void FileExplorerClient_ListsDrivesNavigatesSortsAndInspects() {
        FakeExplorerFs fs = new();
        IExecutableDispatcher dispatcher = new yggdrasilKernel.OS.Execution.ExecutableDispatcher(
            new yggdrasilKernel.OS.Execution.BinaryHeaderDetector(fs),
            new IOsPersonality[] {
                new yggdrasilKernel.OS.Execution.WindowsPePersonality(),
                new yggdrasilKernel.OS.Execution.LinuxElfPersonality(),
                new yggdrasilKernel.OS.Execution.YggdrasilNativePersonality(),
            }
        );

        FileExplorerClient explorer = new(fs, fs, dispatcher);
        FakeWindowHost host = new();
        explorer.OnOpen(host, new UiRect(0, 0, 960, 560));

        // Starts on This PC listing drives with capacity metadata.
        Assert.Equal(string.Empty, explorer.CurrentPath);
        Assert.Equal(2, explorer.Items.Count);
        Assert.True(explorer.Items[0].IsDrive);
        Assert.Equal(1024UL * 1024 * 1024, explorer.Items[0].TotalBytes);

        // Open C:\ -> lists Windows directory before files.
        explorer.OpenItemAt(0);
        Assert.Equal(@"C:\", explorer.CurrentPath);
        Assert.True(explorer.CanGoBack);
        Assert.Equal(3, explorer.Items.Count);
        Assert.True(explorer.Items[0].IsDirectory);
        Assert.Equal("Windows", explorer.Items[0].Name);

        // Toggle sort to Size descending: larger file precedes smaller file after directory.
        explorer.CycleSortMode();
        Assert.Equal(ExplorerSortMode.Size, explorer.SortMode);
        Assert.Equal("big.bin", explorer.Items[1].Name);
        Assert.Equal("notes.txt", explorer.Items[2].Name);

        // Inspect a file and verify history Back -> Forward -> Up.
        explorer.OpenItemAt(1);
        Assert.Contains("big.bin", explorer.StatusText);

        Assert.True(explorer.GoBack());
        Assert.Equal(string.Empty, explorer.CurrentPath);
        Assert.True(explorer.CanGoForward);
        Assert.True(explorer.GoForward());
        Assert.Equal(@"C:\", explorer.CurrentPath);
        Assert.True(explorer.NavigateUp());
        Assert.Equal(string.Empty, explorer.CurrentPath);
    }

    [Fact]
    public void Fat32SpaceParser_ParsesValidBpbAndFsInfo_AndRejectsUnknownFreeCount() {
        byte[] sector0 = new byte[512];
        // BytesPerSector = 512 (0x0200), SectorsPerCluster = 8, Reserved = 32, NumFats = 2
        sector0[11] = 0x00;
        sector0[12] = 0x02;
        sector0[13] = 8;
        sector0[14] = 32;
        sector0[15] = 0;
        sector0[16] = 2;
        // TotalSectors32 = 209508352 (0x0C7CF800), FatSize32 = 204399 (0x00031E6F), FSInfo = 1
        uint totalSectors32 = 209508352u;
        uint fatSize32 = 204399u;
        sector0[32] = (byte)(totalSectors32 & 0xFF);
        sector0[33] = (byte)((totalSectors32 >> 8) & 0xFF);
        sector0[34] = (byte)((totalSectors32 >> 16) & 0xFF);
        sector0[35] = (byte)((totalSectors32 >> 24) & 0xFF);
        sector0[36] = (byte)(fatSize32 & 0xFF);
        sector0[37] = (byte)((fatSize32 >> 8) & 0xFF);
        sector0[38] = (byte)((fatSize32 >> 16) & 0xFF);
        sector0[39] = (byte)((fatSize32 >> 24) & 0xFF);
        sector0[48] = 1;
        sector0[510] = 0x55;
        sector0[511] = 0xAA;

        Assert.True(Fat32SpaceParser.TryParseBootSector(sector0, out Fat32BpbInfo bpb));
        Assert.Equal((ulong)4096, bpb.ClusterSizeBytes);
        Assert.Equal((ulong)1, bpb.FsInfoSector);

        byte[] fsInfo = new byte[512];
        // LeadSig 0x41615252
        fsInfo[0] = 0x52;
        fsInfo[1] = 0x52;
        fsInfo[2] = 0x61;
        fsInfo[3] = 0x41;
        // StructSig 0x61417272
        fsInfo[484] = 0x72;
        fsInfo[485] = 0x72;
        fsInfo[486] = 0x41;
        fsInfo[487] = 0x61;
        // FreeClusters = 26137438 (0x018ED35E)
        uint freeClusters = 26137438u;
        fsInfo[488] = (byte)(freeClusters & 0xFF);
        fsInfo[489] = (byte)((freeClusters >> 8) & 0xFF);
        fsInfo[490] = (byte)((freeClusters >> 16) & 0xFF);
        fsInfo[491] = (byte)((freeClusters >> 24) & 0xFF);
        // TrailSig 0xAA550000
        fsInfo[510] = 0x55;
        fsInfo[511] = 0xAA;

        Assert.True(Fat32SpaceParser.TryParseFsInfo(fsInfo, bpb, out ulong totalBytes, out ulong freeBytes));
        Assert.Equal(bpb.TotalDataBytes, totalBytes);
        Assert.Equal((ulong)freeClusters * 4096UL, freeBytes);

        // Unknown free cluster sentinel 0xFFFFFFFF must be rejected so fallback path runs.
        fsInfo[488] = 0xFF;
        fsInfo[489] = 0xFF;
        fsInfo[490] = 0xFF;
        fsInfo[491] = 0xFF;
        Assert.False(Fat32SpaceParser.TryParseFsInfo(fsInfo, bpb, out _, out _));
    }

    [Fact]
    public void WindowManager_EnforcesPerAppMinSize_OnResize() {
        FakeCompositor compositor = new(1280, 720);
        WindowManagerService wm = new(compositor);
        wm.SetWorkArea(new UiRect(0, 0, 1280, 686));

        DummyAppDescriptor app = new("app.settings.min", "SettingsMin", allowMultiple: false, minWidth: 680, minHeight: 460);
        wm.OpenApp(app);
        UiRect initial = wm.GetWindows()[0].Bounds;

        int startX = initial.Right - 2;
        int startY = initial.Bottom - 2;
        wm.Update(CreatePointerInput(startX, startY, leftPressed: true, leftJustPressed: true), DateTime.UtcNow);
        wm.Update(CreatePointerInput(initial.X + 200, initial.Y + 150, leftPressed: true, leftJustPressed: false), DateTime.UtcNow);
        wm.Update(CreatePointerInput(initial.X + 200, initial.Y + 150, leftPressed: false, leftJustPressed: false), DateTime.UtcNow);

        UiRect clamped = wm.GetWindows()[0].Bounds;
        Assert.Equal(680, clamped.Width);
        Assert.Equal(460, clamped.Height);
    }

    [Fact]
    public void SettingsClient_StatusBanner_ClearsOnPageSwitch_AndExpiresAfterFiveSeconds() {
        FakeDisplayController firmwareDisplay = new(supportsSwitching: false);
        FakeRegistryService registry = new();
        FakeAssetService assets = new();
        ITimeService time = new FakeTimeService();
        FakeAccountService accounts = new();
        FakeSessionManager session = new(accounts.ActiveSystem);

        SettingsClient client = new(firmwareDisplay, registry, assets, time, accounts, session);
        FakeWindowHost host = new();
        DateTime now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        client.OnOpen(host, new UiRect(0, 0, 880, 520));
        client.Update(CreatePointerInput(0, 0, false, false), now, true);
        Assert.Equal(string.Empty, client.StatusMessage);

        Assert.False(client.ApplyResolutionByIndex(0));
        Assert.False(string.IsNullOrEmpty(client.StatusMessage));

        client.Update(CreatePointerInput(0, 0, false, false), now.AddSeconds(4), true);
        Assert.False(string.IsNullOrEmpty(client.StatusMessage));

        client.Update(CreatePointerInput(0, 0, false, false), now.AddSeconds(5), true);
        Assert.Equal(string.Empty, client.StatusMessage);

        Assert.False(client.ApplyResolutionByIndex(0));
        Assert.False(string.IsNullOrEmpty(client.StatusMessage));
        client.SelectPage(SettingsPage.Accounts);
        Assert.Equal(string.Empty, client.StatusMessage);
    }

    [Fact]
    public void SettingsClient_LayoutAtMinSize_DoesNotOverflowSidebarOrOverlapStatusBanner() {
        FakeDisplayController display = new(supportsSwitching: true);
        FakeRegistryService registry = new();
        FakeAssetService assets = new();
        ITimeService time = new FakeTimeService();
        FakeAccountService accounts = new();
        FakeSessionManager session = new(accounts.ActiveSystem);
        SettingsClient client = new(display, registry, assets, time, accounts, session);
        FakeWindowHost host = new();
        UiRect minClientBounds = new(100, 80, 680, 428);
        client.OnOpen(host, minClientBounds);
        FakeCompositor compositor = new(1280, 720);

        int sidebarRight = minClientBounds.X + Math.Min(compositor.Scale(200), minClientBounds.Width / 2);
        int statusBannerTop = minClientBounds.Bottom - compositor.Scale(28);

        foreach (SettingsPage page in Enum.GetValues<SettingsPage>()) {
            client.SelectPage(page);
            client.Render(compositor, minClientBounds, true);
            IReadOnlyList<UiRect> rects = client.GetButtonBoundsSnapshot();
            int navCount = Enum.GetValues<SettingsPage>().Length;
            Assert.True(rects.Count >= navCount);

            // First navCount buttons are sidebar navigation buttons; remaining buttons belong to the active content pane.
            for (int i = 0; i < navCount; i++) {
                Assert.True(rects[i].X >= minClientBounds.X, $"Nav button {i} overflowed left on {page}.");
                Assert.True(rects[i].Right <= sidebarRight, $"Nav button {i} overflowed right into content on {page}.");
            }
            for (int i = navCount; i < rects.Count; i++) {
                Assert.True(rects[i].X >= sidebarRight, $"Content button {i} ({page}) overflowed into sidebar: {rects[i].X} < {sidebarRight}");
                Assert.True(rects[i].Right <= minClientBounds.Right, $"Content button {i} ({page}) overflowed right edge.");
                Assert.True(rects[i].Bottom <= statusBannerTop, $"Content button {i} ({page}) overlapped status banner: {rects[i].Bottom} > {statusBannerTop}");
            }
        }
    }

    [Fact]
    public void FileExplorerClient_ThisPc_NonBlockingScan_AndCachesOnRevisit() {
        FakeExplorerFs fs = new() { SimulatePendingScan = true };
        FileExplorerClient explorer = new(fs, fs);
        FakeWindowHost host = new();
        explorer.OnOpen(host, new UiRect(0, 0, 960, 560));

        // Opens immediately without blocking while drive scan is still running.
        Assert.Equal(2, explorer.Items.Count);
        Assert.True(explorer.Items[0].IsScanningSpace);
        Assert.Equal(1, fs.ScanRequests);
        Assert.Equal(0, fs.ForceRefreshRequests);

        // Background scan finishes -> Update polls RAM cache cleanly without disk re-scan.
        fs.SimulatePendingScan = false;
        explorer.Update(CreatePointerInput(0, 0, false, false), DateTime.UtcNow, true);
        Assert.False(explorer.Items[0].IsScanningSpace);
        Assert.Equal(1024UL * 1024 * 1024, explorer.Items[0].TotalBytes);

        // Navigating into C:\ and returning back to This PC does NOT force a rescan.
        explorer.OpenItemAt(0);
        Assert.Equal(@"C:\", explorer.CurrentPath);
        Assert.True(explorer.GoBack());
        Assert.Equal(string.Empty, explorer.CurrentPath);
        Assert.Equal(0, fs.ForceRefreshRequests);

        // Explicit Reload on This PC requests a force refresh.
        explorer.Refresh();
        Assert.Equal(1, fs.ForceRefreshRequests);
    }

    /* :: :: EDID, Resize & FileExplorer Tests :: END :: */
    // //
    /* :: :: Test Doubles :: START :: */

    private static UiInputSnapshot CreatePointerInput(int x, int y, bool leftPressed, bool leftJustPressed) {
        return new UiInputSnapshot(
            x,
            y,
            leftPressed,
            leftJustPressed,
            false,
            false,
            0,
            false,
            Array.Empty<UiKeyPress>()
        );
    }

    private sealed class DummyAppDescriptor : IAppDescriptor {
        private readonly bool _allowMultiple;
        private readonly int _minWidth;
        private readonly int _minHeight;

        public DummyAppDescriptor(string appId, string displayName, bool allowMultiple, int minWidth = 360, int minHeight = 260) {
            AppId = appId;
            DisplayName = displayName;
            _allowMultiple = allowMultiple;
            _minWidth = minWidth;
            _minHeight = minHeight;
        }

        public string AppId { get; }
        public string DisplayName { get; }
        public string Category => "Test";
        public bool AllowMultipleInstances => _allowMultiple;
        public int DefaultWidth => 640;
        public int DefaultHeight => 420;
        public int MinWidth => _minWidth;
        public int MinHeight => _minHeight;

        public IWindowClient CreateClient() => new DummyClient();
    }

    private sealed class DummyClient : IWindowClient {
        public void OnOpen(IWindowHost host, UiRect initialClientBounds) { }
        public void OnClose() { }
        public void OnResized(UiRect newClientBounds) { }
        public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) { }
        public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
            compositor.FillRect(new UiRect(clientBounds.X, clientBounds.Y, 10, 10), 0xFFFFFFFFu);
        }
    }

    private sealed class FakeCompositor : ICompositor {
        public FakeCompositor(int width, int height) {
            Width = width;
            Height = height;
            DirtyBounds = new UiRect(0, 0, width, height);
        }

        public int Width { get; }
        public int Height { get; }
        public bool IsDirty => true;
        public UiRect DirtyBounds { get; private set; }
        public bool HasTrueTypeFont => true;
        public int? CustomScalePercent { get; private set; }
        public int ScalePercent => yggdrasilKernel.UI.Core.UiScaling.ResolveScalePercent(Width, Height, CustomScalePercent);
        public UiRect? ActiveClipRect { get; private set; }
        public int ClipRectSetCount { get; private set; }

        public void SetScaleOverride(int? scalePercent) => CustomScalePercent = scalePercent;
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => yggdrasilKernel.UI.Core.UiScaling.Scale(logicalPx, ScalePercent);
        public int ScaleFont(int logicalPx) => yggdrasilKernel.UI.Core.UiScaling.ScaleFont(logicalPx, ScalePercent);
        public void SetClipRect(UiRect? clipRect) {
            ActiveClipRect = clipRect;
            if (clipRect.HasValue) {
                ClipRectSetCount++;
            }
        }
        public void BindDisplay() { }
        public void UnbindDisplay() { }
        public void SetFontBytes(byte[]? ttfBytes) { }
        public void SetCursorImage(int[] argbPixels, int width, int height) { }
        public void SetSolidBackground(uint argb) { }
        public void SetWallpaper(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0) { }
        public void Invalidate(UiRect rect) {
            DirtyBounds = rect;
        }
        public void InvalidateAll() {
            DirtyBounds = new UiRect(0, 0, Width, Height);
        }
        public void DrawBackground(UiRect rect) { }
        public void FillRect(UiRect rect, uint argb) { }
        public void DrawRectOutline(UiRect rect, uint argb, int thickness = 1) { }
        public void FillCircle(int centerX, int centerY, int radius, uint argb) { }
        public void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels) { }
        public void DrawScaledArgbImage(int x, int y, int dstWidth, int dstHeight, int srcWidth, int srcHeight, int[] argbPixels) { }
        public void DrawText(string text, int x, int y, int fontSize, uint argb) { }
        public int MeasureTextWidth(string text, int fontSize) => text.Length * (fontSize / 2);
        public int MeasureTextHeight(int fontSize) => fontSize;
        public void Present(int cursorX, int cursorY) { }
        public void PaceIdleFrame() { }
    }

    private sealed class FakeWindowHost : IWindowHost {
        public int WindowId => 1;
        public int DisplayRefreshCount { get; private set; }
        public int BackgroundRefreshCount { get; private set; }
        public string Title { get; private set; } = string.Empty;

        public void Invalidate() { }
        public void SetTitle(string title) => Title = title;
        public void RequestClose() { }
        public void RequestDisplayRefresh() => DisplayRefreshCount++;
        public void RequestDesktopBackgroundRefresh() => BackgroundRefreshCount++;
    }

    private sealed class FakeDisplayController : IDisplayModeController {
        private readonly bool _supportsSwitching;
        private int? _prefW;
        private int? _prefH;

        public FakeDisplayController(bool supportsSwitching) {
            _supportsSwitching = supportsSwitching;
        }

        public DisplayOwnerMode CurrentMode => DisplayOwnerMode.GraphicalCompositor;
        public int ScreenWidth => 1024;
        public int ScreenHeight => 768;

        public DisplayInfo GetDisplayInfo() {
            return new DisplayInfo(
                _supportsSwitching ? "VmwareSvgaDriver" : "Firmware",
                "display",
                1024,
                768,
                32,
                !_supportsSwitching,
                _supportsSwitching,
                _prefW,
                _prefH
            );
        }

        public IReadOnlyList<DisplayResolution> GetAvailableResolutions() {
            return new DisplayResolution[] {
                new(1024, 768, 32, 0),
                new(1920, 1080, 32, 0),
                new(2560, 1440, 32, 0),
            };
        }

        public void ConfigurePreferredResolution(int? width, int? height) {
            _prefW = width;
            _prefH = height;
        }

        public bool TrySelectResolution(int width, int height, out string message) {
            if (!_supportsSwitching) {
                message = "Firmware display cannot resize at runtime.";
                return false;
            }
            _prefW = width;
            _prefH = height;
            message = $"Set {width}x{height}.";
            return true;
        }

        public void ClearPreferredResolution() {
            _prefW = null;
            _prefH = null;
        }

        public void EnterBootMenu() { }
        public void EnterPreOsConsole(Action? consoleRedrawCallback = null) { }
        public void EnterGraphicalMode() { }
        public void EnterHaltedScreen(string message) { }
        public void DrainHardwareInput() { }
    }

    private sealed class FakeTimeService : ITimeService {
        private readonly TimeZoneSummary[] _zones = {
            new("AUS Eastern Standard Time", "(UTC+10:00) Canberra, Melbourne, Sydney"),
            new("UTC", "(UTC) Coordinated Universal Time"),
        };

        public string CurrentTimeZoneId { get; private set; } = "UTC";
        public string CurrentTimeZoneDisplayName { get; private set; } = "(UTC) Coordinated Universal Time";
        public bool Use24HourClock { get; private set; }
        public IReadOnlyList<TimeZoneSummary> GetAvailableTimeZones() => _zones;
        public DateTime GetUtcNow() => new(2026, 12, 13, 2, 0, 0, DateTimeKind.Utc);
        public DateTime GetLocalNow() => new(2026, 12, 13, 2, 0, 0, DateTimeKind.Unspecified);
        public DateTime ConvertUtcToLocal(DateTime utcTime) => utcTime;
        public void InitializeFromRegistry() { }

        public string FormatTime(DateTime localTime, bool includeSeconds = false) {
            if (Use24HourClock) {
                return includeSeconds ? $"{localTime:HH:mm:ss}" : $"{localTime:HH:mm}";
            }
            int h = localTime.Hour % 12;
            if (h == 0) {
                h = 12;
            }
            string m = localTime.Hour >= 12 ? "PM" : "AM";
            return includeSeconds ? $"{h}:{localTime.Minute:D2}:{localTime.Second:D2} {m}" : $"{h}:{localTime.Minute:D2} {m}";
        }

        public bool TrySetUse24HourClock(bool use24Hour, out string error) {
            Use24HourClock = use24Hour;
            error = string.Empty;
            return true;
        }

        public bool TrySetTimeZone(string timeZoneId, out string error) {
            for (int i = 0; i < _zones.Length; i++) {
                if (string.Equals(_zones[i].Id, timeZoneId, StringComparison.OrdinalIgnoreCase)) {
                    CurrentTimeZoneId = _zones[i].Id;
                    CurrentTimeZoneDisplayName = _zones[i].DisplayName;
                    error = string.Empty;
                    return true;
                }
            }
            error = "Unknown timezone.";
            return false;
        }

        public bool TrySetTimeZoneByIndex(int oneBasedIndex, out string error) {
            if (oneBasedIndex < 1 || oneBasedIndex > _zones.Length) {
                error = "Out of range.";
                return false;
            }
            return TrySetTimeZone(_zones[oneBasedIndex - 1].Id, out error);
        }
    }

    private sealed class FakeRegistryService : IRegistryService {
        private readonly Dictionary<string, RegistryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

        public bool IsVolatileFallback => false;
        public long Sequence => 1;
        public bool Load() => true;
        public bool Save() => true;

        public bool TryGetEntry(string key, out RegistryEntry? entry) => _entries.TryGetValue(key, out entry);
        public string GetString(string key, string defaultValue = "") => _entries.TryGetValue(key, out RegistryEntry? e) ? e.RawValue : defaultValue;
        public int GetInt(string key, int defaultValue = 0) => _entries.TryGetValue(key, out RegistryEntry? e) && int.TryParse(e.RawValue, out int v) ? v : defaultValue;
        public bool GetBool(string key, bool defaultValue = false) => _entries.TryGetValue(key, out RegistryEntry? e) && bool.TryParse(e.RawValue, out bool v) ? v : defaultValue;
        public void SetString(string key, string value) => _entries[key] = new RegistryEntry(key, RegistryValueType.String, value);
        public void SetInt(string key, int value) => _entries[key] = new RegistryEntry(key, RegistryValueType.Int32, value.ToString());
        public void SetBool(string key, bool value) => _entries[key] = new RegistryEntry(key, RegistryValueType.Boolean, value.ToString());
        public bool DeleteKey(string key) => _entries.Remove(key);
        public IReadOnlyList<RegistryEntry> ListEntries(string? prefix = null) => new List<RegistryEntry>(_entries.Values);
    }

    private sealed class FakeAssetService : IAssetService {
        private BackgroundSettings _desktop = new(BackgroundMode.SolidColor, 0xFF005A9Eu, string.Empty);
        private BackgroundSettings _lock = new(BackgroundMode.SolidColor, 0xFF005A9Eu, string.Empty);

        public BackgroundSettings GetDesktopBackgroundSettings() => _desktop;
        public BackgroundSettings GetLockScreenBackgroundSettings() => _lock;

        public bool SetDesktopBackgroundImage(string path, out string error) {
            error = string.Empty;
            _desktop = new BackgroundSettings(BackgroundMode.Image, 0xFF005A9Eu, path);
            return true;
        }

        public bool SetDesktopBackgroundColor(string hexColor, out string error) {
            error = string.Empty;
            _desktop = new BackgroundSettings(BackgroundMode.SolidColor, 0xFF0078D7u, string.Empty);
            return true;
        }

        public bool SetLockBackgroundImage(string path, out string error) {
            error = string.Empty;
            _lock = new BackgroundSettings(BackgroundMode.Image, 0xFF005A9Eu, path);
            return true;
        }

        public bool SetLockBackgroundColor(string hexColor, out string error) {
            error = string.Empty;
            _lock = new BackgroundSettings(BackgroundMode.SolidColor, 0xFF1B1B2Fu, string.Empty);
            return true;
        }

        public AssetLoadResult LoadFontBytes() => new(UiAssetKind.Font, false, string.Empty, null, 0, 0, null, "none");
        public AssetLoadResult LoadCursorImage() => new(UiAssetKind.Cursor, false, string.Empty, null, 0, 0, null, "none");
        public AssetLoadResult LoadStartLogoImage() => new(UiAssetKind.StartLogo, false, string.Empty, null, 0, 0, null, "none");
        public AssetLoadResult LoadWallpaperImage(UiAssetKind kind, string path) => new(kind, false, path, null, 0, 0, null, "none");
    }

    private sealed class FakeAccountService : IAccountService {
        private readonly List<UserAccount> _list = new();

        public FakeAccountService() {
            ActiveSystem = new UserAccount("S-1-5-18", "SYSTEM", PrivilegeLevel.System, true, string.Empty, string.Empty, 0);
            _list.Add(ActiveSystem);
        }

        public UserAccount ActiveSystem { get; }
        public bool IsVolatileFallback => false;
        public long Sequence => 1;
        public bool Load() => true;
        public bool Save() => true;
        public IReadOnlyList<UserAccount> ListAccounts() => _list;
        public UserAccount? FindByUsername(string username) => _list.Find(a => string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase));
        public UserAccount GetDefaultAccount() => ActiveSystem;
        public AuthResult Authenticate(string username, string? password) => new(true, ActiveSystem, "OK");

        public bool CreateAccount(string username, string? password, PrivilegeLevel privilegeLevel, bool isInteractive, out string error) {
            error = string.Empty;
            string trimmed = username.Trim();
            if (trimmed.Length == 0 || FindByUsername(trimmed) is not null) {
                error = "Invalid or duplicate username.";
                return false;
            }
            string secret = password ?? string.Empty;
            _list.Add(new UserAccount($"U-{_list.Count + 1}", trimmed, privilegeLevel, isInteractive, "salt", secret, string.IsNullOrEmpty(secret) ? 0 : 1));
            return true;
        }

        public bool SetPassword(string username, string? newPassword, out string error) {
            error = string.Empty;
            int idx = _list.FindIndex(a => string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) {
                error = "Not found";
                return false;
            }
            UserAccount existing = _list[idx];
            string secret = newPassword ?? string.Empty;
            _list[idx] = existing with { PasswordHashHex = secret, Pbkdf2Iterations = string.IsNullOrEmpty(secret) ? 0 : 1 };
            return true;
        }

        public bool DeleteAccount(string username, out string error) {
            error = string.Empty;
            int idx = _list.FindIndex(a => string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) {
                error = "Not found";
                return false;
            }
            _list.RemoveAt(idx);
            return true;
        }

        public bool VerifyCredentials(string username, string? password, out UserAccount? account, out string error) {
            account = FindByUsername(username);
            if (account is null) {
                error = "Not found";
                return false;
            }
            string expected = account.PasswordHashHex ?? string.Empty;
            string supplied = password ?? string.Empty;
            if (!string.Equals(expected, supplied, StringComparison.Ordinal)) {
                account = null;
                error = "Invalid username or password.";
                return false;
            }
            error = string.Empty;
            return true;
        }

        public bool UpdateAccount(string username, PrivilegeLevel privilegeLevel, bool isInteractive, out string error) {
            error = string.Empty;
            int idx = _list.FindIndex(a => string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) {
                error = "Not found";
                return false;
            }
            _list[idx] = _list[idx] with { PrivilegeLevel = privilegeLevel, IsInteractive = isInteractive };
            return true;
        }
    }

    private sealed class FakeSessionManager : ISessionManager {
        public FakeSessionManager(UserAccount active) {
            ActiveAccount = active;
        }

        public SessionState State => SessionState.Active;
        public UserAccount? ActiveAccount { get; private set; }
        public void SignIn(UserAccount account) => ActiveAccount = account;
        public void Lock() { }
        public void Unlock() { }
        public void SignOut() => ActiveAccount = null;
    }

    private sealed class SwitchableScaleCompositor : ICompositor {
        public static bool Force2560 { get; set; }
        public int Width => Force2560 ? 2560 : 1024;
        public int Height => Force2560 ? 1440 : 768;
        public bool IsDirty => true;
        public UiRect DirtyBounds => new(0, 0, Width, Height);
        public bool HasTrueTypeFont => true;
        public int? CustomScalePercent { get; private set; }
        public int ScalePercent => yggdrasilKernel.UI.Core.UiScaling.ResolveScalePercent(Width, Height, CustomScalePercent);
        public void SetScaleOverride(int? scalePercent) => CustomScalePercent = scalePercent;
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => yggdrasilKernel.UI.Core.UiScaling.Scale(logicalPx, ScalePercent);
        public int ScaleFont(int logicalPx) => yggdrasilKernel.UI.Core.UiScaling.ScaleFont(logicalPx, ScalePercent);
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
        public int MeasureTextWidth(string text, int fontSize) => text.Length * (fontSize / 2);
        public int MeasureTextHeight(int fontSize) => fontSize;
        public void Present(int cursorX, int cursorY) { }
        public void PaceIdleFrame() { }
    }

    private sealed class FakeExplorerFs : ISystemVolumeService, IFileSystemService {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase) {
            [@"C:\notes.txt"] = new byte[120],
            [@"C:\big.bin"] = new byte[4096],
        };

        public bool SimulatePendingScan { get; set; }
        public int ScanRequests { get; private set; }
        public int ForceRefreshRequests { get; private set; }

        public bool HasSystemVolume => true;
        public bool IsSystemVolumeReadOnly => false;
        public string? SystemDriveRoot => @"C:\";
        public IReadOnlyList<string> GetMountedDriveRoots() => new[] { @"C:\", @"E:\" };
        public bool IsDriveReadOnly(string driveRootOrPath) => driveRootOrPath.StartsWith("E:", StringComparison.OrdinalIgnoreCase);

        public bool TryGetDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes) {
            if (SimulatePendingScan) {
                totalBytes = 0;
                freeBytes = 0;
                return false;
            }
            totalBytes = 1024UL * 1024 * 1024;
            freeBytes = 768UL * 1024 * 1024;
            return true;
        }

        public bool TryGetCachedDriveSpace(string driveRoot, out ulong totalBytes, out ulong freeBytes, out bool isScanning) {
            if (SimulatePendingScan) {
                totalBytes = 0;
                freeBytes = 0;
                isScanning = true;
                return true;
            }
            totalBytes = 1024UL * 1024 * 1024;
            freeBytes = 768UL * 1024 * 1024;
            isScanning = false;
            return true;
        }

        public void RequestDriveSpaceScan(string? driveRoot = null, bool forceRefresh = false) {
            ScanRequests++;
            if (forceRefresh) {
                ForceRefreshRequests++;
            }
        }

        public string ResolveToVfsPath(string path) => path;
        public string ToDisplayPath(string path) => path;
        public bool FileExists(string path) => _files.ContainsKey(path);
        public bool DirectoryExists(string path) => path.Equals(@"C:\", StringComparison.OrdinalIgnoreCase) || path.Equals(@"C:\Windows", StringComparison.OrdinalIgnoreCase) || path.Equals(@"E:\", StringComparison.OrdinalIgnoreCase);
        public void EnsureDirectory(string path) { }
        public long GetFileLength(string path) => _files.TryGetValue(path, out byte[]? data) ? data.Length : 0L;
        public string ReadAllText(string path) => string.Empty;
        public void WriteAllText(string path, string content) { }
        public byte[] ReadAllBytes(string path) => _files.TryGetValue(path, out byte[]? data) ? data : Array.Empty<byte>();
        public byte[] ReadHeaderBytes(string path, int maxBytes) => ReadAllBytes(path);
        public void WriteAllBytes(string path, byte[] bytes) => _files[path] = bytes;
        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) { }
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) { }
        public void DeleteFile(string path) => _files.Remove(path);
        public void DeleteDirectory(string path, bool recursive = false) { }

        public string[] GetDirectories(string path, string searchPattern = "*") {
            return path.Equals(@"C:\", StringComparison.OrdinalIgnoreCase) ? new[] { @"C:\Windows" } : Array.Empty<string>();
        }

        public string[] GetFiles(string path, string searchPattern = "*") {
            return path.Equals(@"C:\", StringComparison.OrdinalIgnoreCase) ? new[] { @"C:\notes.txt", @"C:\big.bin" } : Array.Empty<string>();
        }
    }

    /* :: :: Test Doubles :: END :: */
}
