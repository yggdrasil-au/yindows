#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.SystemMonitor;

public enum SystemMonitorTab {
    Overview = 0,
    Windows = 1,
    Storage = 2,
    KernelLog = 3,
    Processes = 4,
}

public sealed class SystemMonitorClient : IWindowClient {
    /* :: :: Constants :: START :: */

    private const uint SidebarSurfaceArgb = 0xFF252528u;
    private const uint ContentSurfaceArgb = 0xFF1E1E20u;
    private const uint CardSurfaceArgb = 0xFF28282Cu;
    private const uint ItemSurfaceArgb = 0xFF2D2D32u;
    private const uint ItemSelectedArgb = 0xFF005A9Eu;
    private const uint ItemHoverArgb = 0xFF3A3A40u;
    private const uint AccentArgb = 0xFF0078D7u;
    private const uint AccentHoverArgb = 0xFF1A8CE6u;
    private const uint DangerAccentArgb = 0xFFC42B1Cu;
    private const uint BorderArgb = 0xFF424248u;
    private const uint TrackArgb = 0xFF3F3F46u;
    private const uint TextPrimaryArgb = 0xFFFFFFFFu;
    private const uint TextSecondaryArgb = 0xFFB8B8C0u;
    private const uint TextMutedArgb = 0xFF888890u;
    private const uint LevelDebugArgb = 0xFF8A8A94u;
    private const uint LevelInfoArgb = 0xFF6CCB5Fu;
    private const uint LevelWarningArgb = 0xFFF2C94Cu;
    private const uint LevelErrorArgb = 0xFFFF6B6Bu;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private enum ActionKind {
        None,
        NavTab,
        SelectWindow,
        WindowsPrevPage,
        WindowsNextPage,
        FocusWindow,
        ToggleMinimizeWindow,
        CloseWindow,
        RefreshStorage,
        LogFilterAll,
        LogFilterInfo,
        LogFilterWarning,
        LogFilterError,
        LogToggleAutoFollow,
        LogScrollUp,
        LogScrollDown,
        SelectProcess,
        KillProcess,
        ClearExitedProcesses,
    }

    private readonly record struct UiActionButton(UiRect Rect, ActionKind Kind, int Index);

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly IClock _clock;
    private readonly IKernelLog _log;
    private readonly ISystemVolumeService _volumes;
    private readonly IDisplayModeController _displayMode;
    private readonly ISessionManager _sessionManager;
    private readonly IRegistryService _registry;
    private readonly IWindowManager _windowManager;
    private readonly IBootEnvironmentService? _bootEnvironment;
    private readonly IProcessManager? _processManager;
    private readonly INetworkService? _network;
    private readonly List<UiActionButton> _buttons = new();

    private IWindowHost? _host;
    private UiRect _clientBounds;
    private int _lastScalePercent = 100;
    private DateTime _openedUtc = DateTime.MinValue;
    private int _lastRefreshSecond = -1;

    private SystemMonitorTab _activeTab = SystemMonitorTab.Overview;
    private int _hoveredButtonIndex = -1;

    private int _selectedWindowIndex;
    private int _windowsPageIndex;
    private int _windowsVisibleCount = 6;
    private int _lastWindowCount = -1;
    private int _selectedProcessIndex;
    private int _lastProcessCount = -1;
    private string _processStatusMsg = string.Empty;

    private LogLevel? _minimumLogLevel;
    private bool _autoFollowLog = true;
    private int _logScrollOffset;
    private int _logVisibleLines = 12;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public SystemMonitorClient(
        IClock clock,
        IKernelLog log,
        ISystemVolumeService volumes,
        IDisplayModeController displayMode,
        ISessionManager sessionManager,
        IRegistryService registry,
        IWindowManager windowManager,
        IBootEnvironmentService? bootEnvironment = null,
        IProcessManager? processManager = null,
        INetworkService? network = null
    ) {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _displayMode = displayMode ?? throw new ArgumentNullException(nameof(displayMode));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _bootEnvironment = bootEnvironment;
        _processManager = processManager;
        _network = network;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public SystemMonitorTab ActiveTab => _activeTab;
    public LogLevel? MinimumLogLevel => _minimumLogLevel;
    public bool AutoFollowLog => _autoFollowLog;
    public int SelectedWindowIndex => _selectedWindowIndex;

    public IReadOnlyList<UiRect> GetButtonBoundsSnapshot() {
        UiRect[] snapshot = new UiRect[_buttons.Count];
        for (int i = 0; i < _buttons.Count; i++) {
            snapshot[i] = _buttons[i].Rect;
        }
        return snapshot;
    }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: IWindowClient :: START :: */

    public void OnOpen(IWindowHost host, UiRect initialClientBounds) {
        _host = host;
        _clientBounds = initialClientBounds;
        _openedUtc = _clock.GetUtcNow();
        _lastRefreshSecond = -1;
        _lastWindowCount = -1;
        _host.SetTitle("System Monitor");
        _volumes.RequestDriveSpaceScan(driveRoot: null, forceRefresh: false);
        RebuildButtons();
        _log.Info("SystemMonitor", "Opened System Monitor.");
    }

    public void OnClose() {
        _buttons.Clear();
        _hoveredButtonIndex = -1;
        _host = null;
        _log.Info("SystemMonitor", "Closed System Monitor.");
    }

    public void OnResized(UiRect newClientBounds) {
        _clientBounds = newClientBounds;
        RebuildButtons();
        _host?.Invalidate();
    }

    public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) {
        if (localNow.Second != _lastRefreshSecond) {
            _lastRefreshSecond = localNow.Second;
            if (_activeTab == SystemMonitorTab.Windows && _windowManager.GetWindows().Count != _lastWindowCount) {
                RebuildButtons();
            }
            _host?.Invalidate();
        }

        if (_clientBounds.Width <= 0 || _clientBounds.Height <= 0) {
            return;
        }

        if (_buttons.Count == 0) {
            RebuildButtons();
        }

        int nextHover = FindHoveredButtonIndex(input.MouseX, input.MouseY);
        if (nextHover != _hoveredButtonIndex) {
            _hoveredButtonIndex = nextHover;
            _host?.Invalidate();
        }

        if (input.ScrollDelta != 0 && _clientBounds.Contains(input.MouseX, input.MouseY)) {
            if (_activeTab == SystemMonitorTab.KernelLog) {
                ScrollLog(input.ScrollDelta > 0 ? -3 : 3);
            } else if (_activeTab == SystemMonitorTab.Windows) {
                if (input.ScrollDelta > 0 && _windowsPageIndex > 0) {
                    _windowsPageIndex--;
                    RebuildButtons();
                    _host?.Invalidate();
                } else if (input.ScrollDelta < 0) {
                    int total = _windowManager.GetWindows().Count;
                    if ((_windowsPageIndex + 1) * Math.Max(1, _windowsVisibleCount) < total) {
                        _windowsPageIndex++;
                        RebuildButtons();
                        _host?.Invalidate();
                    }
                }
            }
        }

        if (input.LeftJustPressed && nextHover >= 0 && nextHover < _buttons.Count) {
            ExecuteButton(_buttons[nextHover]);
        }

        if (isFocused && input.Keys.Count > 0 && _activeTab == SystemMonitorTab.KernelLog) {
            for (int i = 0; i < input.Keys.Count; i++) {
                ConsoleKey key = input.Keys[i].Key;
                if (key == ConsoleKey.UpArrow) {
                    ScrollLog(-1);
                } else if (key == ConsoleKey.DownArrow) {
                    ScrollLog(1);
                } else if (key == ConsoleKey.PageUp) {
                    ScrollLog(-Math.Max(1, _logVisibleLines - 1));
                } else if (key == ConsoleKey.PageDown) {
                    ScrollLog(Math.Max(1, _logVisibleLines - 1));
                }
            }
        }
    }

    public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
        bool boundsChanged = _clientBounds != clientBounds;
        int winCount = _activeTab == SystemMonitorTab.Windows ? _windowManager.GetWindows().Count : _lastWindowCount;
        _clientBounds = clientBounds;
        if (boundsChanged || _lastScalePercent != compositor.ScalePercent || _buttons.Count == 0 || winCount != _lastWindowCount) {
            _lastScalePercent = compositor.ScalePercent;
            RebuildButtons(compositor);
        }

        int sidebarWidth = Math.Min(compositor.Scale(188), clientBounds.Width / 2);
        UiRect sidebarRect = new(clientBounds.X, clientBounds.Y, sidebarWidth, clientBounds.Height);
        UiRect contentRect = new(sidebarRect.Right, clientBounds.Y, Math.Max(1, clientBounds.Width - sidebarRect.Width), clientBounds.Height);

        compositor.FillRect(sidebarRect, SidebarSurfaceArgb);
        compositor.FillRect(contentRect, ContentSurfaceArgb);
        compositor.FillRect(new UiRect(sidebarRect.Right - 1, clientBounds.Y, 1, clientBounds.Height), BorderArgb);

        try {
            compositor.SetClipRect(sidebarRect);
            RenderSidebar(compositor, sidebarRect);

            compositor.SetClipRect(contentRect);
            switch (_activeTab) {
                case SystemMonitorTab.Overview:
                    RenderOverviewTab(compositor, contentRect);
                    break;
                case SystemMonitorTab.Windows:
                    RenderWindowsTab(compositor, contentRect);
                    break;
                case SystemMonitorTab.Storage:
                    RenderStorageTab(compositor, contentRect);
                    break;
                case SystemMonitorTab.KernelLog:
                    RenderKernelLogTab(compositor, contentRect);
                    break;
                case SystemMonitorTab.Processes:
                    RenderProcessesTab(compositor, contentRect);
                    break;
            }
        } finally {
            compositor.SetClipRect(clientBounds);
        }
    }

    /* :: :: IWindowClient :: END :: */
    // //
    /* :: :: Public Testable Operations :: START :: */

    public void SelectTab(SystemMonitorTab tab) {
        _activeTab = tab;
        _hoveredButtonIndex = -1;
        if (tab == SystemMonitorTab.Storage) {
            _volumes.RequestDriveSpaceScan(driveRoot: null, forceRefresh: false);
        }
        RebuildButtons();
        _host?.Invalidate();
    }

    public void SetLogFilter(LogLevel? minLevel) {
        _minimumLogLevel = minLevel;
        _logScrollOffset = 0;
        _host?.Invalidate();
    }

    public IReadOnlyList<LogEntry> GetFilteredLogEntries() {
        IReadOnlyList<LogEntry> recent = _log.GetRecentEntries(512);
        if (!_minimumLogLevel.HasValue) {
            return recent;
        }

        LogLevel min = _minimumLogLevel.Value;
        List<LogEntry> filtered = new(recent.Count);
        for (int i = 0; i < recent.Count; i++) {
            if (recent[i].Level >= min) {
                filtered.Add(recent[i]);
            }
        }
        return filtered;
    }

    public bool FocusSelectedWindow() {
        IReadOnlyList<WindowSnapshot> windows = _windowManager.GetWindows();
        if (_selectedWindowIndex < 0 || _selectedWindowIndex >= windows.Count) {
            return false;
        }
        bool ok = _windowManager.FocusWindow(windows[_selectedWindowIndex].WindowId);
        RebuildButtons();
        _host?.Invalidate();
        return ok;
    }

    public bool ToggleMinimizeSelectedWindow() {
        IReadOnlyList<WindowSnapshot> windows = _windowManager.GetWindows();
        if (_selectedWindowIndex < 0 || _selectedWindowIndex >= windows.Count) {
            return false;
        }
        bool ok = _windowManager.ToggleMinimize(windows[_selectedWindowIndex].WindowId);
        RebuildButtons();
        _host?.Invalidate();
        return ok;
    }

    public bool CloseSelectedWindow() {
        IReadOnlyList<WindowSnapshot> windows = _windowManager.GetWindows();
        if (_selectedWindowIndex < 0 || _selectedWindowIndex >= windows.Count) {
            return false;
        }
        int targetId = windows[_selectedWindowIndex].WindowId;
        bool ok = _windowManager.CloseWindow(targetId);
        int remaining = _windowManager.GetWindows().Count;
        if (_selectedWindowIndex >= remaining) {
            _selectedWindowIndex = Math.Max(0, remaining - 1);
        }
        RebuildButtons();
        _host?.Invalidate();
        return ok;
    }

    /* :: :: Public Testable Operations :: END :: */
    // //
    /* :: :: Rendering Helpers :: START :: */

    private void RenderSidebar(ICompositor compositor, UiRect sidebarRect) {
        int pad = compositor.Scale(14);
        int headerFont = compositor.ScaleFont(16);
        int navFont = compositor.ScaleFont(14);
        int accentW = Math.Max(3, compositor.Scale(4));

        compositor.DrawText(
            ClipText(compositor, "System Monitor", headerFont, Math.Max(20, sidebarRect.Width - pad * 2)),
            sidebarRect.X + pad,
            sidebarRect.Y + pad,
            headerFont,
            TextPrimaryArgb
        );

        string[] labels = { "Overview", "Windows", "Storage", "Kernel Log", "Processes" };
        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton btn = _buttons[index];
            if (btn.Kind != ActionKind.NavTab) {
                continue;
            }

            bool isSelected = (int)_activeTab == btn.Index;
            bool isHovered = _hoveredButtonIndex == index;
            if (isSelected) {
                compositor.FillRect(btn.Rect, ItemSelectedArgb);
                compositor.FillRect(new UiRect(btn.Rect.X, btn.Rect.Y, accentW, btn.Rect.Height), AccentHoverArgb);
            } else if (isHovered) {
                compositor.FillRect(btn.Rect, ItemHoverArgb);
            }

            int textH = compositor.MeasureTextHeight(navFont);
            int textY = btn.Rect.Y + Math.Max(0, (btn.Rect.Height - textH) / 2);
            int maxW = Math.Max(16, btn.Rect.Width - pad - compositor.Scale(6));
            compositor.DrawText(ClipText(compositor, labels[btn.Index], navFont, maxW), btn.Rect.X + pad, textY, navFont, TextPrimaryArgb);
        }
    }

    private void RenderOverviewTab(ICompositor compositor, UiRect contentRect) {
        int pad = compositor.Scale(18);
        int titleFont = compositor.ScaleFont(20);
        int cardTitleFont = compositor.ScaleFont(13);
        int bodyFont = compositor.ScaleFont(13);

        int y = contentRect.Y + pad;
        compositor.DrawText("System Overview", contentRect.X + pad, y, titleFont, TextPrimaryArgb);
        y += compositor.MeasureTextHeight(titleFont) + compositor.Scale(12);

        DateTime utcNow = _clock.GetUtcNow();
        TimeSpan uptime = _openedUtc != DateTime.MinValue && utcNow >= _openedUtc
            ? utcNow - _openedUtc
            : TimeSpan.Zero;
        DisplayInfo display = _displayMode.GetDisplayInfo();
        UserAccount? active = _sessionManager.ActiveAccount;
        IReadOnlyList<WindowSnapshot> windows = _windowManager.GetWindows();
        IReadOnlyList<string> drives = _volumes.GetMountedDriveRoots();
        IReadOnlyList<LogEntry> logs = _log.GetRecentEntries(512);
        IReadOnlyList<RegistryEntry> regEntries = _registry.ListEntries();

        string edidLine = display.Edid.HasValue
            ? $"EDID: {display.Edid.Value.MonitorName} [{display.Edid.Value.ManufacturerId}] {display.Edid.Value.PreferredWidth}x{display.Edid.Value.PreferredHeight}@{display.Edid.Value.PreferredRefreshHz}Hz"
            : $"Adapter: {display.DeviceName} ({(display.SupportsModeSwitching ? "VMSVGA" : "Firmware")})";

        string userLine = active is not null
            ? $"{active.Username} ({active.PrivilegeLevel}, {(active.IsInteractive ? "Login" : "UAC-Only")})"
            : "Signed Out";

        BootEnvironmentInfo? bootInfo = _bootEnvironment?.GetInfo();
        string bootTag = bootInfo is not null
            ? $"Boot: {bootInfo.Mode} ({(bootInfo.IsLiveBootMedia ? $"Live ISO, {bootInfo.EmbeddedAssetCount} backups" : "Installed")})"
            : $"Session State: {_sessionManager.State}";

        string networkTag = FormatNetworkOverviewSummary();
        string[] cards = {
            "Session & Kernel",
            $"Session Uptime: {(int)uptime.TotalHours:00}:{uptime.Minutes:00}:{uptime.Seconds:00}   |   UTC: {utcNow:yyyy-MM-dd HH:mm:ss}",
            $"User: {userLine}   |   {bootTag}",
            "Display & Compositor",
            $"Mode: {display.Width}x{display.Height} ({display.ColorFormat})   |   Scale: {compositor.ScalePercent}%   |   Refresh: {(display.RefreshRateHz > 0 ? $"{display.RefreshRateHz} Hz" : "Auto")}",
            edidLine,
            "Windows, Storage & Network",
            $"Open Windows: {windows.Count} (Focused Id: {(_windowManager.FocusedWindowId?.ToString(CultureInfo.InvariantCulture) ?? "None")})   |   Drives: {drives.Count}   |   {networkTag}",
            $"OsRegistry: {regEntries.Count} keys (seq={_registry.Sequence}, {(_registry.IsVolatileFallback ? "Volatile" : "A/B Persisted")})   |   Kernel Log: {logs.Count}/512",
        };

        int cardPad = compositor.Scale(12);
        int lineH = compositor.MeasureTextHeight(bodyFont) + compositor.Scale(5);
        int cardH = cardPad * 2 + compositor.MeasureTextHeight(cardTitleFont) + lineH * 2 + compositor.Scale(6);
        int cardGap = compositor.Scale(10);
        int cardW = Math.Max(40, contentRect.Width - pad * 2);

        for (int c = 0; c < 3; c++) {
            int cy = y + c * (cardH + cardGap);
            if (cy + cardH > contentRect.Bottom - compositor.Scale(8)) {
                break;
            }
            UiRect cardRect = new(contentRect.X + pad, cy, cardW, cardH);
            compositor.FillRect(cardRect, CardSurfaceArgb);
            compositor.DrawRectOutline(cardRect, BorderArgb, 1);

            int textMaxW = Math.Max(20, cardW - cardPad * 2);
            int ty = cy + cardPad;
            compositor.DrawText(ClipText(compositor, cards[c * 3], cardTitleFont, textMaxW), cardRect.X + cardPad, ty, cardTitleFont, AccentHoverArgb);
            ty += compositor.MeasureTextHeight(cardTitleFont) + compositor.Scale(6);
            compositor.DrawText(ClipText(compositor, cards[c * 3 + 1], bodyFont, textMaxW), cardRect.X + cardPad, ty, bodyFont, TextPrimaryArgb);
            ty += lineH;
            compositor.DrawText(ClipText(compositor, cards[c * 3 + 2], bodyFont, textMaxW), cardRect.X + cardPad, ty, bodyFont, TextSecondaryArgb);
        }
    }

    private string FormatNetworkOverviewSummary() {
        if (_network is null) {
            return "Network: N/A";
        }
        NetworkStatusSummary status = _network.GetStatus();
        return status.State switch {
            NetworkConnectionState.Connected when !string.IsNullOrWhiteSpace(status.IpAddress) => $"Network: Connected ({status.IpAddress})",
            NetworkConnectionState.Connected => "Network: Connected",
            NetworkConnectionState.Configuring => "Network: Configuring",
            NetworkConnectionState.Disconnected => "Network: Disconnected",
            _ => "Network: No Adapter",
        };
    }

    private void RenderWindowsTab(ICompositor compositor, UiRect contentRect) {
        int pad = compositor.Scale(18);
        int titleFont = compositor.ScaleFont(20);
        int bodyFont = compositor.ScaleFont(13);

        int y = contentRect.Y + pad;
        compositor.DrawText("Open Windows", contentRect.X + pad, y, titleFont, TextPrimaryArgb);
        y += compositor.MeasureTextHeight(titleFont) + compositor.Scale(6);

        IReadOnlyList<WindowSnapshot> windows = _windowManager.GetWindows();
        compositor.DrawText(
            ClipText(compositor, $"{windows.Count} active window(s) tracked by UI.WindowManager", bodyFont, Math.Max(20, contentRect.Width - pad * 2)),
            contentRect.X + pad,
            y,
            bodyFont,
            TextSecondaryArgb
        );

        bool hasSelection = _selectedWindowIndex >= 0 && _selectedWindowIndex < windows.Count;
        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton btn = _buttons[index];
            bool isHovered = _hoveredButtonIndex == index;
            if (btn.Kind == ActionKind.SelectWindow && btn.Index < windows.Count) {
                WindowSnapshot w = windows[btn.Index];
                bool isSelected = btn.Index == _selectedWindowIndex;
                string focusTag = w.IsFocused ? " [Focused]" : string.Empty;
                string rowText = $"#{w.WindowId}  {w.Title}  ({w.State}, {w.Bounds.Width}x{w.Bounds.Height}){focusTag}";
                DrawListRow(compositor, btn.Rect, rowText, bodyFont, isSelected, isHovered);
            } else if (btn.Kind == ActionKind.WindowsPrevPage) {
                DrawActionButton(compositor, btn.Rect, "Prev", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.WindowsNextPage) {
                DrawActionButton(compositor, btn.Rect, "Next", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.FocusWindow) {
                DrawActionButton(compositor, btn.Rect, "Focus", bodyFont, isHovered, hasSelection);
            } else if (btn.Kind == ActionKind.ToggleMinimizeWindow) {
                DrawActionButton(compositor, btn.Rect, "Min / Restore", bodyFont, isHovered, false);
            } else if (btn.Kind == ActionKind.CloseWindow) {
                DrawActionButton(compositor, btn.Rect, "Close", bodyFont, isHovered, false, DangerAccentArgb);
            }
        }
    }

    private void RenderStorageTab(ICompositor compositor, UiRect contentRect) {
        int pad = compositor.Scale(18);
        int titleFont = compositor.ScaleFont(20);
        int bodyFont = compositor.ScaleFont(13);
        int subFont = compositor.ScaleFont(12);

        int y = contentRect.Y + pad;
        compositor.DrawText("Storage & Volumes", contentRect.X + pad, y, titleFont, TextPrimaryArgb);
        y += compositor.MeasureTextHeight(titleFont) + compositor.Scale(6);
        compositor.DrawText(
            ClipText(compositor, $"System Drive: {_volumes.SystemDriveRoot ?? "None"}  |  O(1) FAT32 FSInfo + RAM Cache", bodyFont, Math.Max(20, contentRect.Width - pad * 2)),
            contentRect.X + pad,
            y,
            bodyFont,
            TextSecondaryArgb
        );
        y += compositor.MeasureTextHeight(bodyFont) + compositor.Scale(14);

        IReadOnlyList<string> roots = _volumes.GetMountedDriveRoots();
        int cardW = Math.Max(40, contentRect.Width - pad * 2);
        int headerH = compositor.MeasureTextHeight(bodyFont);
        int subH = compositor.MeasureTextHeight(subFont);
        int gap = compositor.Scale(10);
        int barH = Math.Max(6, compositor.Scale(8));
        int cardPad = compositor.Scale(10);
        int cardH = cardPad * 2 + headerH + barH + subH + compositor.Scale(12);
        int btnReserve = compositor.Scale(48);

        for (int i = 0; i < roots.Count; i++) {
            int cy = y + i * (cardH + gap);
            if (cy + cardH > contentRect.Bottom - btnReserve) {
                break;
            }

            string root = roots[i];
            bool ro = _volumes.IsDriveReadOnly(root);
            DriveSpaceInfo space = _volumes.GetDriveSpaceInfo(root);
            if (space.State == DriveSpaceState.Unknown) {
                _volumes.TryGetDriveSpace(root, out _, out _);
                space = _volumes.GetDriveSpaceInfo(root);
            }

            UiRect card = new(contentRect.X + pad, cy, cardW, cardH);
            compositor.FillRect(card, CardSurfaceArgb);
            compositor.DrawRectOutline(card, BorderArgb, 1);

            int textMaxW = Math.Max(20, cardW - cardPad * 2);
            string header = ro ? $"{root}  [Read-Only]" : $"{root}  [Read/Write]";
            int headerY = cy + cardPad;
            compositor.DrawText(ClipText(compositor, header, bodyFont, textMaxW), card.X + cardPad, headerY, bodyFont, TextPrimaryArgb);

            int barY = headerY + headerH + compositor.Scale(6);
            UiRect track = new(card.X + cardPad, barY, textMaxW, barH);
            compositor.FillRect(track, TrackArgb);

            string detail;
            if (space.State == DriveSpaceState.Scanning) {
                detail = "Scanning volume capacity...";
            } else if (space.State == DriveSpaceState.Failed) {
                detail = space.TotalBytes > 0
                    ? $"Free space unavailable (scan failed) / {FormatBytes((long)space.TotalBytes)} total"
                    : "Free space unavailable (scan failed)";
            } else if (space.State == DriveSpaceState.Known && space.TotalBytes > 0) {
                ulong usedBytes = space.TotalBytes >= space.FreeBytes ? space.TotalBytes - space.FreeBytes : 0;
                int pct = (int)Math.Clamp((usedBytes * 100UL) / space.TotalBytes, 0UL, 100UL);
                int fillW = (int)((long)track.Width * pct / 100L);
                if (fillW > 0) {
                    compositor.FillRect(new UiRect(track.X, track.Y, fillW, track.Height), pct >= 85 ? LevelWarningArgb : AccentArgb);
                }
                detail = $"{FormatBytes((long)usedBytes)} used / {FormatBytes((long)space.FreeBytes)} free / {FormatBytes((long)space.TotalBytes)} total ({pct}%)";
            } else {
                detail = "Mounted filesystem volume";
            }
            int detailY = barY + barH + compositor.Scale(6);
            compositor.DrawText(ClipText(compositor, detail, subFont, textMaxW), card.X + cardPad, detailY, subFont, TextSecondaryArgb);
        }

        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton btn = _buttons[index];
            if (btn.Kind == ActionKind.RefreshStorage) {
                DrawActionButton(compositor, btn.Rect, "Refresh Space", bodyFont, _hoveredButtonIndex == index, true);
            }
        }
    }

    private void RenderKernelLogTab(ICompositor compositor, UiRect contentRect) {
        int pad = compositor.Scale(18);
        int titleFont = compositor.ScaleFont(20);
        int btnFont = compositor.ScaleFont(12);
        int logFont = compositor.ScaleFont(12);

        int y = contentRect.Y + pad;
        compositor.DrawText("Kernel Log Ring Buffer", contentRect.X + pad, y, titleFont, TextPrimaryArgb);

        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton btn = _buttons[index];
            bool isHovered = _hoveredButtonIndex == index;
            switch (btn.Kind) {
                case ActionKind.LogFilterAll:
                    DrawActionButton(compositor, btn.Rect, "All", btnFont, isHovered, !_minimumLogLevel.HasValue);
                    break;
                case ActionKind.LogFilterInfo:
                    DrawActionButton(compositor, btn.Rect, "Info+", btnFont, isHovered, _minimumLogLevel == LogLevel.Info);
                    break;
                case ActionKind.LogFilterWarning:
                    DrawActionButton(compositor, btn.Rect, "Warn+", btnFont, isHovered, _minimumLogLevel == LogLevel.Warning);
                    break;
                case ActionKind.LogFilterError:
                    DrawActionButton(compositor, btn.Rect, "Error", btnFont, isHovered, _minimumLogLevel == LogLevel.Error);
                    break;
                case ActionKind.LogToggleAutoFollow:
                    DrawActionButton(compositor, btn.Rect, _autoFollowLog ? "Follow: On" : "Follow: Off", btnFont, isHovered, _autoFollowLog);
                    break;
                case ActionKind.LogScrollUp:
                    DrawActionButton(compositor, btn.Rect, "Up", btnFont, isHovered, false);
                    break;
                case ActionKind.LogScrollDown:
                    DrawActionButton(compositor, btn.Rect, "Down", btnFont, isHovered, false);
                    break;
            }
        }

        int listTop = contentRect.Y + pad + compositor.MeasureTextHeight(titleFont) + compositor.Scale(48);
        int listH = Math.Max(40, contentRect.Bottom - pad - listTop);
        UiRect logBox = new(contentRect.X + pad, listTop, Math.Max(40, contentRect.Width - pad * 2), listH);
        compositor.FillRect(logBox, 0xFF141416u);
        compositor.DrawRectOutline(logBox, BorderArgb, 1);

        IReadOnlyList<LogEntry> entries = GetFilteredLogEntries();
        int lineH = compositor.MeasureTextHeight(logFont) + compositor.Scale(4);
        _logVisibleLines = Math.Max(1, (logBox.Height - compositor.Scale(10)) / Math.Max(1, lineH));
        int maxScroll = Math.Max(0, entries.Count - _logVisibleLines);
        if (_autoFollowLog) {
            _logScrollOffset = maxScroll;
        } else {
            _logScrollOffset = Math.Clamp(_logScrollOffset, 0, maxScroll);
        }

        int innerPad = compositor.Scale(8);
        int textMaxW = Math.Max(20, logBox.Width - innerPad * 2);
        for (int row = 0; row < _logVisibleLines; row++) {
            int idx = _logScrollOffset + row;
            if (idx >= entries.Count) {
                break;
            }
            LogEntry entry = entries[idx];
            string formatted = $"[{entry.TimestampUtc:HH:mm:ss}][{FormatLevelTag(entry.Level)}][{entry.Source}] {entry.Message}";
            uint color = entry.Level switch {
                LogLevel.Error => LevelErrorArgb,
                LogLevel.Warning => LevelWarningArgb,
                LogLevel.Debug => LevelDebugArgb,
                _ => LevelInfoArgb,
            };
            compositor.DrawText(
                ClipText(compositor, formatted, logFont, textMaxW),
                logBox.X + innerPad,
                logBox.Y + compositor.Scale(6) + row * lineH,
                logFont,
                color
            );
        }
    }

    private static void DrawListRow(
        ICompositor compositor,
        UiRect rect,
        string text,
        int fontSize,
        bool isSelected,
        bool isHovered
    ) {
        uint fill = isSelected ? ItemSelectedArgb : isHovered ? ItemHoverArgb : ItemSurfaceArgb;
        compositor.FillRect(rect, fill);
        compositor.DrawRectOutline(rect, isSelected ? AccentArgb : BorderArgb, 1);
        int pad = compositor.Scale(10);
        int textY = rect.Y + Math.Max(0, (rect.Height - compositor.MeasureTextHeight(fontSize)) / 2);
        compositor.DrawText(ClipText(compositor, text, fontSize, Math.Max(16, rect.Width - pad * 2)), rect.X + pad, textY, fontSize, TextPrimaryArgb);
    }

    private static void DrawActionButton(
        ICompositor compositor,
        UiRect rect,
        string label,
        int fontSize,
        bool isHovered,
        bool isPrimary,
        uint? primaryFillArgb = null
    ) {
        uint primary = primaryFillArgb ?? AccentArgb;
        uint fill = isPrimary
            ? (isHovered ? AccentHoverArgb : primary)
            : (isHovered ? ItemHoverArgb : ItemSurfaceArgb);
        compositor.FillRect(rect, fill);
        compositor.DrawRectOutline(rect, isPrimary ? primary : BorderArgb, 1);
        string clipped = ClipText(compositor, label, fontSize, Math.Max(10, rect.Width - 8));
        int tw = compositor.MeasureTextWidth(clipped, fontSize);
        int th = compositor.MeasureTextHeight(fontSize);
        compositor.DrawText(
            clipped,
            rect.X + Math.Max(4, (rect.Width - tw) / 2),
            rect.Y + Math.Max(0, (rect.Height - th) / 2),
            fontSize,
            TextPrimaryArgb
        );
    }

    /* :: :: Rendering Helpers :: END :: */
    // //
    /* :: :: Layout & Input Helpers :: START :: */

    private void AddResponsiveRow(
        int startX,
        int y,
        int totalW,
        int height,
        int gap,
        (ActionKind Kind, int PreferredW)[] items,
        int splitRightAfterIndex = -1
    ) {
        if (items.Length == 0 || totalW <= 0) {
            return;
        }

        int totalGaps = gap * Math.Max(0, items.Length - 1);
        int prefSum = 0;
        for (int i = 0; i < items.Length; i++) {
            prefSum += items[i].PreferredW;
        }

        if (prefSum + totalGaps <= totalW) {
            if (splitRightAfterIndex >= 0 && splitRightAfterIndex < items.Length - 1) {
                int lx = startX;
                for (int i = 0; i <= splitRightAfterIndex; i++) {
                    _buttons.Add(new UiActionButton(new UiRect(lx, y, items[i].PreferredW, height), items[i].Kind, 0));
                    lx += items[i].PreferredW + gap;
                }

                int rightW = 0;
                for (int i = splitRightAfterIndex + 1; i < items.Length; i++) {
                    rightW += items[i].PreferredW;
                    if (i > splitRightAfterIndex + 1) {
                        rightW += gap;
                    }
                }
                int rx = startX + totalW - rightW;
                for (int i = splitRightAfterIndex + 1; i < items.Length; i++) {
                    _buttons.Add(new UiActionButton(new UiRect(rx, y, items[i].PreferredW, height), items[i].Kind, 0));
                    rx += items[i].PreferredW + gap;
                }
            } else {
                int x = startX;
                for (int i = 0; i < items.Length; i++) {
                    _buttons.Add(new UiActionButton(new UiRect(x, y, items[i].PreferredW, height), items[i].Kind, 0));
                    x += items[i].PreferredW + gap;
                }
            }
            return;
        }

        int availItemsW = Math.Max(items.Length, totalW - totalGaps);
        int cx = startX;
        int remainingW = availItemsW;
        for (int i = 0; i < items.Length; i++) {
            int w;
            if (i == items.Length - 1) {
                w = Math.Max(1, startX + totalW - cx);
            } else {
                w = prefSum > 0
                    ? Math.Max(1, Math.Min(remainingW - (items.Length - 1 - i), availItemsW * items[i].PreferredW / prefSum))
                    : Math.Max(1, availItemsW / items.Length);
                remainingW -= w;
            }
            _buttons.Add(new UiActionButton(new UiRect(cx, y, w, height), items[i].Kind, 0));
            cx += w + gap;
        }
    }

    private void RebuildButtons(ICompositor? compositor = null) {
        _buttons.Clear();
        if (_clientBounds.Width <= 0 || _clientBounds.Height <= 0) {
            return;
        }

        int scale = compositor?.ScalePercent ?? _lastScalePercent;
        int s(int px) => Math.Max(1, (px * scale + 50) / 100);

        int sidebarWidth = Math.Min(s(188), _clientBounds.Width / 2);
        int navPad = s(10);
        int navY = _clientBounds.Y + s(48);
        int navH = s(36);
        int navGap = s(4);
        for (int i = 0; i < 5; i++) {
            _buttons.Add(new UiActionButton(
                new UiRect(_clientBounds.X + navPad, navY + i * (navH + navGap), Math.Max(20, sidebarWidth - navPad * 2), navH),
                ActionKind.NavTab,
                i
            ));
        }

        UiRect content = new(_clientBounds.X + sidebarWidth, _clientBounds.Y, Math.Max(1, _clientBounds.Width - sidebarWidth), _clientBounds.Height);
        int pad = Math.Min(s(18), Math.Max(4, content.Width / 10));
        int contentW = Math.Max(40, content.Width - pad * 2);
        int gap = s(8);

        if (_activeTab == SystemMonitorTab.Windows) {
            IReadOnlyList<WindowSnapshot> windows = _windowManager.GetWindows();
            _lastWindowCount = windows.Count;
            int rowY = content.Y + s(82);
            int rowH = s(32);
            int rowGap = s(6);
            int btnH = s(32);
            int btnY = Math.Min(content.Bottom - pad - btnH, Math.Max(rowY + rowH + s(6), content.Bottom - pad - btnH));

            _windowsVisibleCount = Math.Clamp((btnY - s(6) - rowY) / (rowH + rowGap), 1, 8);
            int maxPage = windows.Count > 0 ? (windows.Count - 1) / _windowsVisibleCount : 0;
            if (_windowsPageIndex > maxPage) {
                _windowsPageIndex = maxPage;
            }
            if (windows.Count > 0 && _selectedWindowIndex >= windows.Count) {
                _selectedWindowIndex = windows.Count - 1;
            }

            int start = _windowsPageIndex * _windowsVisibleCount;
            for (int i = 0; i < _windowsVisibleCount && start + i < windows.Count; i++) {
                _buttons.Add(new UiActionButton(new UiRect(content.X + pad, rowY + i * (rowH + rowGap), contentW, rowH), ActionKind.SelectWindow, start + i));
            }

            AddResponsiveRow(
                content.X + pad,
                btnY,
                contentW,
                btnH,
                gap,
                new[] {
                    (ActionKind.WindowsPrevPage, s(66)),
                    (ActionKind.WindowsNextPage, s(66)),
                    (ActionKind.FocusWindow, s(76)),
                    (ActionKind.ToggleMinimizeWindow, s(112)),
                    (ActionKind.CloseWindow, s(76)),
                },
                splitRightAfterIndex: 1
            );
        } else if (_activeTab == SystemMonitorTab.Storage) {
            int btnH = s(32);
            int btnY = content.Bottom - pad - btnH;
            AddResponsiveRow(
                content.X + pad,
                btnY,
                contentW,
                btnH,
                gap,
                new[] { (ActionKind.RefreshStorage, s(144)) }
            );
        } else if (_activeTab == SystemMonitorTab.KernelLog) {
            int barY = content.Y + pad + s(32);
            int barH = s(28);
            AddResponsiveRow(
                content.X + pad,
                barY,
                contentW,
                barH,
                s(6),
                new[] {
                    (ActionKind.LogFilterAll, s(50)),
                    (ActionKind.LogFilterInfo, s(56)),
                    (ActionKind.LogFilterWarning, s(62)),
                    (ActionKind.LogFilterError, s(60)),
                    (ActionKind.LogToggleAutoFollow, s(96)),
                    (ActionKind.LogScrollUp, s(48)),
                    (ActionKind.LogScrollDown, s(58)),
                },
                splitRightAfterIndex: 4
            );
        } else if (_activeTab == SystemMonitorTab.Processes && _processManager is not null) {
            IReadOnlyList<ProcessInfo> procs = _processManager.GetProcesses();
            _lastProcessCount = procs.Count;
            int rowY = content.Y + s(82);
            int rowH = s(30);
            int rowGap = s(4);
            int btnH = s(32);
            int btnY = content.Bottom - pad - btnH;
            int maxRows = Math.Clamp((btnY - s(24) - rowY) / (rowH + rowGap), 1, 10);
            if (procs.Count > 0 && _selectedProcessIndex >= procs.Count) {
                _selectedProcessIndex = procs.Count - 1;
            }
            for (int i = 0; i < Math.Min(procs.Count, maxRows); i++) {
                _buttons.Add(new UiActionButton(new UiRect(content.X + pad, rowY + i * (rowH + rowGap), contentW, rowH), ActionKind.SelectProcess, i));
            }
            AddResponsiveRow(
                content.X + pad,
                btnY,
                contentW,
                btnH,
                gap,
                new[] {
                    (ActionKind.KillProcess, s(124)),
                    (ActionKind.ClearExitedProcesses, s(124)),
                }
            );
        }
    }

    private int FindHoveredButtonIndex(int mouseX, int mouseY) {
        for (int index = 0; index < _buttons.Count; index++) {
            if (_buttons[index].Rect.Contains(mouseX, mouseY)) {
                return index;
            }
        }
        return -1;
    }

    private void ExecuteButton(UiActionButton button) {
        switch (button.Kind) {
            case ActionKind.NavTab:
                SelectTab((SystemMonitorTab)button.Index);
                break;
            case ActionKind.SelectWindow:
                _selectedWindowIndex = button.Index;
                _host?.Invalidate();
                break;
            case ActionKind.WindowsPrevPage:
                if (_windowsPageIndex > 0) {
                    _windowsPageIndex--;
                    RebuildButtons();
                    _host?.Invalidate();
                }
                break;
            case ActionKind.WindowsNextPage: {
                int total = _windowManager.GetWindows().Count;
                if ((_windowsPageIndex + 1) * Math.Max(1, _windowsVisibleCount) < total) {
                    _windowsPageIndex++;
                    RebuildButtons();
                    _host?.Invalidate();
                }
                break;
            }
            case ActionKind.FocusWindow:
                FocusSelectedWindow();
                break;
            case ActionKind.ToggleMinimizeWindow:
                ToggleMinimizeSelectedWindow();
                break;
            case ActionKind.CloseWindow:
                CloseSelectedWindow();
                break;
            case ActionKind.RefreshStorage:
                _volumes.RequestDriveSpaceScan(driveRoot: null, forceRefresh: true);
                _host?.Invalidate();
                break;
            case ActionKind.LogFilterAll:
                SetLogFilter(null);
                break;
            case ActionKind.LogFilterInfo:
                SetLogFilter(LogLevel.Info);
                break;
            case ActionKind.LogFilterWarning:
                SetLogFilter(LogLevel.Warning);
                break;
            case ActionKind.LogFilterError:
                SetLogFilter(LogLevel.Error);
                break;
            case ActionKind.LogToggleAutoFollow:
                _autoFollowLog = !_autoFollowLog;
                _host?.Invalidate();
                break;
            case ActionKind.LogScrollUp:
                ScrollLog(-Math.Max(1, _logVisibleLines / 2));
                break;
            case ActionKind.LogScrollDown:
                ScrollLog(Math.Max(1, _logVisibleLines / 2));
                break;
            case ActionKind.SelectProcess:
                _selectedProcessIndex = button.Index;
                _host?.Invalidate();
                break;
            case ActionKind.KillProcess:
                if (_processManager is not null) {
                    IReadOnlyList<ProcessInfo> procs = _processManager.GetProcesses();
                    if (_selectedProcessIndex >= 0 && _selectedProcessIndex < procs.Count) {
                        _processManager.KillProcess(procs[_selectedProcessIndex].Pid, out string msg);
                        _processStatusMsg = msg;
                        RebuildButtons();
                        _host?.Invalidate();
                    }
                }
                break;
            case ActionKind.ClearExitedProcesses:
                if (_processManager is not null) {
                    _processManager.ClearExitedProcesses();
                    _selectedProcessIndex = 0;
                    _processStatusMsg = "Cleared exited processes.";
                    RebuildButtons();
                    _host?.Invalidate();
                }
                break;
        }
    }

    private void RenderProcessesTab(ICompositor compositor, UiRect contentRect) {
        int pad = compositor.Scale(18);
        int titleFont = compositor.ScaleFont(20);
        int bodyFont = compositor.ScaleFont(13);
        int subFont = compositor.ScaleFont(12);

        int y = contentRect.Y + pad;
        compositor.DrawText("External Processes", contentRect.X + pad, y, titleFont, TextPrimaryArgb);
        y += compositor.MeasureTextHeight(titleFont) + compositor.Scale(6);

        if (_processManager is null) {
            compositor.DrawText("Process manager unavailable.", contentRect.X + pad, y, bodyFont, TextSecondaryArgb);
            return;
        }

        IReadOnlyList<ProcessInfo> procs = _processManager.GetProcesses();
        if (procs.Count != _lastProcessCount) {
            RebuildButtons();
        }
        compositor.DrawText($"{procs.Count} process(es) tracked  |  WebAssembly 1.0 sandboxed runtime", contentRect.X + pad, y, subFont, TextSecondaryArgb);

        if (procs.Count == 0) {
            compositor.DrawText(
                @"Run a .wasm executable from PowerShell ('run C:\Yindows\Samples\hello.wasm') or File Explorer.",
                contentRect.X + pad,
                contentRect.Y + compositor.Scale(88),
                bodyFont,
                TextMutedArgb
            );
        }

        bool hasRunningSelected = false;
        for (int index = 0; index < _buttons.Count; index++) {
            UiActionButton btn = _buttons[index];
            bool isHovered = _hoveredButtonIndex == index;
            if (btn.Kind == ActionKind.SelectProcess && btn.Index >= 0 && btn.Index < procs.Count) {
                ProcessInfo p = procs[btn.Index];
                bool isSel = btn.Index == _selectedProcessIndex;
                if (isSel && p.State == ProcessState.Running) {
                    hasRunningSelected = true;
                }
                uint fill = isSel ? ItemSelectedArgb : isHovered ? ItemHoverArgb : ItemSurfaceArgb;
                compositor.FillRect(btn.Rect, fill);
                compositor.DrawRectOutline(btn.Rect, isSel ? AccentArgb : BorderArgb, 1);
                string rowText = $"PID {p.Pid,-4}  {p.Name,-14}  {p.Kind,-7}  {p.State,-10}  exit={p.ExitCode,-3}  {p.LinearMemoryBytes / 1024} KiB  {p.InstructionsExecuted} insns";
                int ty = btn.Rect.Y + Math.Max(0, (btn.Rect.Height - compositor.MeasureTextHeight(subFont)) / 2);
                compositor.DrawText(ClipText(compositor, rowText, subFont, Math.Max(20, btn.Rect.Width - 16)), btn.Rect.X + 8, ty, subFont, TextPrimaryArgb);
            } else if (btn.Kind == ActionKind.KillProcess) {
                DrawActionButton(compositor, btn.Rect, "Kill Process", bodyFont, isHovered, false, hasRunningSelected ? DangerAccentArgb : ItemSurfaceArgb);
            } else if (btn.Kind == ActionKind.ClearExitedProcesses) {
                DrawActionButton(compositor, btn.Rect, "Clear Exited", bodyFont, isHovered, false);
            }
        }

        if (!string.IsNullOrEmpty(_processStatusMsg)) {
            compositor.DrawText(
                ClipText(compositor, _processStatusMsg, subFont, Math.Max(20, contentRect.Width - pad * 2)),
                contentRect.X + pad,
                contentRect.Bottom - pad - compositor.Scale(52),
                subFont,
                LevelInfoArgb
            );
        }
    }

    private void ScrollLog(int deltaLines) {
        _autoFollowLog = false;
        int total = GetFilteredLogEntries().Count;
        int maxScroll = Math.Max(0, total - _logVisibleLines);
        int next = Math.Clamp(_logScrollOffset + deltaLines, 0, maxScroll);
        if (next != _logScrollOffset) {
            _logScrollOffset = next;
            _host?.Invalidate();
        }
    }

    private static string FormatLevelTag(LogLevel level) {
        return level switch {
            LogLevel.Debug => "DBG",
            LogLevel.Info => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            _ => "LOG",
        };
    }

    private static string FormatBytes(long bytes) {
        if (bytes < 0) {
            bytes = 0;
        }
        if (bytes < 1024) {
            return $"{bytes} B";
        }
        if (bytes < 1024L * 1024) {
            return $"{(bytes / 1024.0):0.0} KiB";
        }
        if (bytes < 1024L * 1024 * 1024) {
            return $"{(bytes / (1024.0 * 1024.0)):0.0} MiB";
        }
        return $"{(bytes / (1024.0 * 1024.0 * 1024.0)):0.0} GiB";
    }

    private static string ClipText(ICompositor compositor, string text, int fontSize, int maxWidth) {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0) {
            return string.Empty;
        }
        if (compositor.MeasureTextWidth(text, fontSize) <= maxWidth) {
            return text;
        }
        int len = text.Length;
        while (len > 1 && compositor.MeasureTextWidth(text.Substring(0, len) + "...", fontSize) > maxWidth) {
            len--;
        }
        return len > 1 ? text.Substring(0, len) + "..." : text.Substring(0, 1);
    }

    /* :: :: Layout & Input Helpers :: END :: */
}
