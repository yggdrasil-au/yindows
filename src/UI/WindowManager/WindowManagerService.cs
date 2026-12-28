#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace yggdrasilKernel.UI.WindowManager;

public sealed class WindowManagerService : IWindowManager {
    /* :: :: Constants :: START :: */

    private const uint FocusedBorderArgb = 0xFF0078D7u;
    private const uint UnfocusedBorderArgb = 0xFF4F4F4Fu;
    private const uint FocusedTitleBarArgb = 0xFF202020u;
    private const uint UnfocusedTitleBarArgb = 0xFF2C2C2Cu;
    private const uint ClientBackgroundArgb = 0xFF1F1F1Fu;
    private const uint ChromeButtonHoverArgb = 0xFF3A3A3Au;
    private const uint CloseButtonHoverArgb = 0xFFE81123u;
    private const uint ChromeGlyphFocusedArgb = 0xFFFFFFFFu;
    private const uint ChromeGlyphUnfocusedArgb = 0xFFAAAAAAu;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private enum ChromeButtonKind {
        None,
        Minimize,
        Maximize,
        Close,
    }

    [Flags]
    private enum ResizeEdge {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
    }

    private sealed class WindowEntry {
        public WindowEntry(
            int id,
            string appId,
            string title,
            bool allowMultipleInstances,
            int defaultWidth,
            int defaultHeight,
            int minWidth,
            int minHeight,
            UiRect bounds,
            IWindowClient client,
            WindowHostAdapter host
        ) {
            Id = id;
            AppId = appId;
            Title = title;
            AllowMultipleInstances = allowMultipleInstances;
            DefaultWidth = defaultWidth;
            DefaultHeight = defaultHeight;
            MinWidth = Math.Max(360, minWidth);
            MinHeight = Math.Max(260, minHeight);
            Bounds = bounds;
            NormalBounds = bounds;
            Client = client;
            Host = host;
            State = WindowState.Normal;
        }

        public int Id { get; }
        public string AppId { get; }
        public string Title { get; set; }
        public bool AllowMultipleInstances { get; }
        public int DefaultWidth { get; }
        public int DefaultHeight { get; }
        public int MinWidth { get; }
        public int MinHeight { get; }
        public UiRect Bounds { get; set; }
        public UiRect NormalBounds { get; set; }
        public UiRect ClientBounds { get; set; }
        public WindowState State { get; set; }
        public IWindowClient Client { get; }
        public WindowHostAdapter Host { get; }
    }

    private sealed class WindowHostAdapter : IWindowHost {
        private readonly WindowManagerService _owner;

        public WindowHostAdapter(WindowManagerService owner, int windowId) {
            _owner = owner;
            WindowId = windowId;
        }

        public int WindowId { get; }

        public void Invalidate() => _owner.InvalidateWindow(WindowId);
        public void SetTitle(string title) => _owner.SetWindowTitle(WindowId, title);
        public void RequestClose() => _owner.EnqueueClose(WindowId);
        public void RequestDisplayRefresh() => _owner.RequestDisplayRefresh();
        public void RequestDesktopBackgroundRefresh() => _owner.RequestBackgroundRefresh();
    }

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly ICompositor _compositor;
    private readonly IKernelLog? _log;
    private readonly IContextMenuService? _contextMenu;
    private readonly List<WindowEntry> _windows = new();
    private readonly List<WindowEntry> _zOrder = new();
    private readonly List<int> _pendingCloseIds = new();
    private readonly List<int> _showDesktopHiddenIds = new();

    private UiRect _workArea;
    private int _nextWindowId = 1;
    private int? _focusedWindowId;
    private int? _draggingWindowId;
    private int _dragOffsetX;
    private int _dragOffsetY;
    private int? _resizingWindowId;
    private ResizeEdge _resizeEdges = ResizeEdge.None;
    private UiRect _resizeStartBounds;
    private int _resizeAnchorX;
    private int _resizeAnchorY;
    private int _lastScalePercent;
    private int? _hoveredWindowId;
    private ChromeButtonKind _hoveredButton = ChromeButtonKind.None;
    private bool _displayRefreshRequested;
    private bool _backgroundRefreshRequested;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public WindowManagerService(ICompositor compositor, IKernelLog? log = null, IContextMenuService? contextMenu = null) {
        _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        _log = log;
        _contextMenu = contextMenu;
        _workArea = new UiRect(0, 0, Math.Max(640, compositor.Width), Math.Max(420, compositor.Height - 42));
        _lastScalePercent = GetScalePercent();
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: IWindowManager :: START :: */

    public bool HasOpenWindows => _windows.Count > 0;
    public int? FocusedWindowId => _focusedWindowId;

    public IReadOnlyList<WindowSnapshot> GetWindows() {
        WindowSnapshot[] snapshots = new WindowSnapshot[_windows.Count];
        for (int index = 0; index < _windows.Count; index++) {
            WindowEntry entry = _windows[index];
            snapshots[index] = new WindowSnapshot(
                entry.Id,
                entry.AppId,
                entry.Title,
                entry.Bounds,
                entry.ClientBounds,
                entry.State,
                _focusedWindowId == entry.Id
            );
        }
        return snapshots;
    }

    public void SetWorkArea(UiRect workArea) {
        if (workArea.Width <= 0 || workArea.Height <= 0) {
            return;
        }

        _workArea = workArea;
        int newScale = GetScalePercent();
        bool scaleChanged = _lastScalePercent > 0 && newScale != _lastScalePercent;

        for (int index = 0; index < _windows.Count; index++) {
            WindowEntry entry = _windows[index];
            UiRect oldClient = entry.ClientBounds;
            int minW = UiScaling.Scale(entry.MinWidth, newScale);
            int minH = UiScaling.Scale(entry.MinHeight, newScale);

            if (entry.State == WindowState.Maximized) {
                entry.Bounds = _workArea;
            } else if (scaleChanged && entry.State == WindowState.Normal) {
                int w = Math.Clamp(UiScaling.Scale(entry.DefaultWidth, newScale), Math.Min(minW, _workArea.Width), _workArea.Width);
                int h = Math.Clamp(UiScaling.Scale(entry.DefaultHeight, newScale), Math.Min(minH, _workArea.Height), _workArea.Height);
                int x = _workArea.X + Math.Max(0, (_workArea.Width - w) / 2);
                int y = _workArea.Y + Math.Max(0, (_workArea.Height - h) / 2);
                UiRect scaledBounds = ClampWindowBounds(new UiRect(x, y, w, h));
                entry.Bounds = scaledBounds;
                entry.NormalBounds = scaledBounds;
            } else {
                int clampedMinW = Math.Min(minW, _workArea.Width);
                int clampedMinH = Math.Min(minH, _workArea.Height);
                int w = Math.Clamp(entry.Bounds.Width, clampedMinW, _workArea.Width);
                int h = Math.Clamp(entry.Bounds.Height, clampedMinH, _workArea.Height);
                UiRect clamped = ClampWindowBounds(new UiRect(entry.Bounds.X, entry.Bounds.Y, w, h));
                entry.Bounds = clamped;
                entry.NormalBounds = clamped;
            }

            entry.ClientBounds = ComputeClientBounds(entry.Bounds);
            if (oldClient != entry.ClientBounds) {
                entry.Client.OnResized(entry.ClientBounds);
            }
        }

        _lastScalePercent = newScale;
        _compositor.Invalidate(_workArea);
    }

    public int OpenApp(IAppDescriptor descriptor) {
        if (descriptor is null) {
            throw new ArgumentNullException(nameof(descriptor));
        }

        if (!descriptor.AllowMultipleInstances) {
            WindowEntry? existing = FindByAppId(descriptor.AppId);
            if (existing is not null) {
                if (existing.State == WindowState.Minimized) {
                    existing.State = WindowState.Normal;
                    existing.Bounds = ClampWindowBounds(existing.NormalBounds);
                    existing.ClientBounds = ComputeClientBounds(existing.Bounds);
                }
                FocusWindow(existing.Id);
                return existing.Id;
            }
        }

        int scale = GetScalePercent();
        int minW = UiScaling.Scale(Math.Max(360, descriptor.MinWidth), scale);
        int minH = UiScaling.Scale(Math.Max(260, descriptor.MinHeight), scale);
        int width = Math.Clamp(UiScaling.Scale(descriptor.DefaultWidth, scale), Math.Min(minW, _workArea.Width), _workArea.Width);
        int height = Math.Clamp(UiScaling.Scale(descriptor.DefaultHeight, scale), Math.Min(minH, _workArea.Height), _workArea.Height);

        int cascade = (_windows.Count % 6) * UiScaling.Scale(28, scale);
        int x = _workArea.X + Math.Max(0, (_workArea.Width - width) / 2) + cascade - UiScaling.Scale(28, scale);
        int y = _workArea.Y + Math.Max(0, (_workArea.Height - height) / 2) + cascade - UiScaling.Scale(28, scale);
        UiRect bounds = ClampWindowBounds(new UiRect(x, y, width, height));

        int id = _nextWindowId++;
        IWindowClient client = descriptor.CreateClient();
        WindowHostAdapter host = new(this, id);
        WindowEntry entry = new(
            id,
            descriptor.AppId,
            descriptor.DisplayName,
            descriptor.AllowMultipleInstances,
            descriptor.DefaultWidth,
            descriptor.DefaultHeight,
            descriptor.MinWidth,
            descriptor.MinHeight,
            bounds,
            client,
            host
        );
        entry.ClientBounds = ComputeClientBounds(bounds);

        _windows.Add(entry);
        _zOrder.Add(entry);
        _focusedWindowId = id;

        client.OnOpen(host, entry.ClientBounds);
        _compositor.Invalidate(entry.Bounds);
        _log?.Info("WindowManager", $"Opened '{entry.Title}' (id={id}, {bounds.Width}x{bounds.Height}).");
        return id;
    }

    public bool CloseWindow(int windowId) {
        WindowEntry? entry = FindById(windowId);
        if (entry is null) {
            return false;
        }

        UiRect oldBounds = entry.Bounds;
        if (_draggingWindowId == windowId) {
            _draggingWindowId = null;
        }
        if (_resizingWindowId == windowId) {
            _resizingWindowId = null;
            _resizeEdges = ResizeEdge.None;
        }
        if (_hoveredWindowId == windowId) {
            _hoveredWindowId = null;
            _hoveredButton = ChromeButtonKind.None;
        }

        entry.Client.OnClose();
        _windows.Remove(entry);
        _zOrder.Remove(entry);

        if (_focusedWindowId == windowId) {
            _focusedWindowId = FindTopVisibleWindowId();
            if (_focusedWindowId.HasValue) {
                InvalidateWindow(_focusedWindowId.Value);
            }
        }

        if (entry.State != WindowState.Minimized) {
            _compositor.Invalidate(oldBounds);
        }

        _log?.Info("WindowManager", $"Closed window '{entry.Title}' (id={windowId}).");
        return true;
    }

    public bool FocusWindow(int windowId) {
        WindowEntry? entry = FindById(windowId);
        if (entry is null) {
            return false;
        }

        if (entry.State == WindowState.Minimized) {
            UiRect restored = entry.NormalBounds.Width > 0 && entry.NormalBounds.Height > 0
                ? ClampWindowBounds(entry.NormalBounds)
                : ClampWindowBounds(entry.Bounds);
            entry.State = WindowState.Normal;
            entry.Bounds = restored;
            entry.ClientBounds = ComputeClientBounds(restored);
        }

        int? previousFocused = _focusedWindowId;
        _focusedWindowId = windowId;
        PromoteToTop(entry);

        if (previousFocused.HasValue && previousFocused.Value != windowId) {
            InvalidateWindow(previousFocused.Value);
        }
        _compositor.Invalidate(entry.Bounds);
        return true;
    }

    public bool ToggleMinimize(int windowId) {
        WindowEntry? entry = FindById(windowId);
        if (entry is null) {
            return false;
        }

        if (entry.State == WindowState.Minimized) {
            return FocusWindow(windowId);
        }

        if (entry.State == WindowState.Normal) {
            entry.NormalBounds = entry.Bounds;
        }
        UiRect oldBounds = entry.Bounds;
        entry.State = WindowState.Minimized;
        if (_draggingWindowId == windowId) {
            _draggingWindowId = null;
        }
        if (_resizingWindowId == windowId) {
            _resizingWindowId = null;
            _resizeEdges = ResizeEdge.None;
        }

        if (_focusedWindowId == windowId) {
            _focusedWindowId = FindTopVisibleWindowId();
            if (_focusedWindowId.HasValue) {
                InvalidateWindow(_focusedWindowId.Value);
            }
        }

        _compositor.Invalidate(oldBounds);
        return true;
    }

    public bool ToggleMaximize(int windowId) {
        WindowEntry? entry = FindById(windowId);
        if (entry is null) {
            return false;
        }

        UiRect oldBounds = entry.Bounds;
        if (entry.State == WindowState.Maximized) {
            entry.State = WindowState.Normal;
            entry.Bounds = ClampWindowBounds(entry.NormalBounds);
        } else {
            if (entry.State == WindowState.Normal) {
                entry.NormalBounds = entry.Bounds;
            }
            entry.State = WindowState.Maximized;
            entry.Bounds = _workArea;
        }

        entry.ClientBounds = ComputeClientBounds(entry.Bounds);
        entry.Client.OnResized(entry.ClientBounds);
        FocusWindow(windowId);
        _compositor.Invalidate(oldBounds);
        _compositor.Invalidate(entry.Bounds);
        return true;
    }

    public bool SnapWindow(int windowId, WindowSnapSide side) {
        WindowEntry? entry = FindById(windowId);
        if (entry is null) {
            return false;
        }

        if (side == WindowSnapSide.Maximize) {
            return entry.State == WindowState.Maximized || ToggleMaximize(windowId);
        }
        if (side == WindowSnapSide.Restore) {
            if (entry.State == WindowState.Minimized) {
                return FocusWindow(windowId);
            }
            if (entry.State == WindowState.Maximized) {
                return ToggleMaximize(windowId);
            }
            UiRect oldB = entry.Bounds;
            entry.Bounds = ClampWindowBounds(entry.NormalBounds);
            entry.ClientBounds = ComputeClientBounds(entry.Bounds);
            entry.Client.OnResized(entry.ClientBounds);
            _compositor.Invalidate(oldB);
            _compositor.Invalidate(entry.Bounds);
            return true;
        }

        UiRect oldBounds = entry.Bounds;
        if (entry.State == WindowState.Normal) {
            entry.NormalBounds = entry.Bounds;
        }
        entry.State = WindowState.Normal;
        int halfW = Math.Max(360, _workArea.Width / 2);
        entry.Bounds = side == WindowSnapSide.Left
            ? new UiRect(_workArea.X, _workArea.Y, halfW, _workArea.Height)
            : new UiRect(_workArea.X + _workArea.Width - halfW, _workArea.Y, halfW, _workArea.Height);
        entry.ClientBounds = ComputeClientBounds(entry.Bounds);
        entry.Client.OnResized(entry.ClientBounds);
        FocusWindow(windowId);
        _compositor.Invalidate(oldBounds);
        _compositor.Invalidate(entry.Bounds);
        return true;
    }

    public bool CycleFocus(bool reverse = false) {
        if (_windows.Count == 0) {
            return false;
        }

        int currentIdx = -1;
        if (_focusedWindowId.HasValue) {
            for (int i = 0; i < _windows.Count; i++) {
                if (_windows[i].Id == _focusedWindowId.Value) {
                    currentIdx = i;
                    break;
                }
            }
        }

        int step = reverse ? -1 : 1;
        int nextIdx = currentIdx < 0
            ? 0
            : ((currentIdx + step) % _windows.Count + _windows.Count) % _windows.Count;
        return FocusWindow(_windows[nextIdx].Id);
    }

    public void ToggleShowDesktop() {
        bool anyVisible = false;
        for (int i = 0; i < _windows.Count; i++) {
            if (_windows[i].State != WindowState.Minimized) {
                anyVisible = true;
                break;
            }
        }

        if (anyVisible) {
            _showDesktopHiddenIds.Clear();
            for (int i = 0; i < _windows.Count; i++) {
                if (_windows[i].State != WindowState.Minimized) {
                    _showDesktopHiddenIds.Add(_windows[i].Id);
                    ToggleMinimize(_windows[i].Id);
                }
            }
            return;
        }

        for (int i = 0; i < _showDesktopHiddenIds.Count; i++) {
            FocusWindow(_showDesktopHiddenIds[i]);
        }
        _showDesktopHiddenIds.Clear();
    }

    public void ClearFocus() {
        if (!_focusedWindowId.HasValue) {
            return;
        }

        int previous = _focusedWindowId.Value;
        _focusedWindowId = null;
        InvalidateWindow(previous);
    }

    public void CloseAll() {
        _draggingWindowId = null;
        _resizingWindowId = null;
        _resizeEdges = ResizeEdge.None;
        _hoveredWindowId = null;
        _hoveredButton = ChromeButtonKind.None;
        _focusedWindowId = null;
        _pendingCloseIds.Clear();

        while (_windows.Count > 0) {
            WindowEntry entry = _windows[_windows.Count - 1];
            entry.Client.OnClose();
            _windows.RemoveAt(_windows.Count - 1);
        }
        _zOrder.Clear();
        _showDesktopHiddenIds.Clear();
        _compositor.Invalidate(_workArea);
    }

    public bool ConsumeDisplayRefreshRequest() {
        bool requested = _displayRefreshRequested;
        _displayRefreshRequested = false;
        return requested;
    }

    public bool ConsumeBackgroundRefreshRequest() {
        bool requested = _backgroundRefreshRequested;
        _backgroundRefreshRequested = false;
        return requested;
    }

    public bool Update(UiInputSnapshot input, DateTime localNow) {
        if (_resizingWindowId.HasValue) {
            WindowEntry? resizing = FindById(_resizingWindowId.Value);
            if (resizing is null || !input.LeftPressed) {
                _resizingWindowId = null;
                _resizeEdges = ResizeEdge.None;
            } else {
                ApplyResizeDrag(resizing, input.MouseX, input.MouseY);
                FlushPendingCloses();
                return true;
            }
        }

        if (_draggingWindowId.HasValue) {
            WindowEntry? dragged = FindById(_draggingWindowId.Value);
            if (dragged is null || !input.LeftPressed) {
                _draggingWindowId = null;
            } else {
                MoveDraggedWindow(dragged, input.MouseX - _dragOffsetX, input.MouseY - _dragOffsetY);
                FlushPendingCloses();
                return true;
            }
        }

        WindowEntry? topAtPointer = FindTopVisibleWindowAt(input.MouseX, input.MouseY);
        ChromeButtonKind hoverButton = ChromeButtonKind.None;
        if (topAtPointer is not null) {
            hoverButton = HitTestChromeButton(topAtPointer, input.MouseX, input.MouseY);
        }
        UpdateChromeHover(topAtPointer?.Id, hoverButton);

        if (input.RightJustPressed && topAtPointer is not null && _contextMenu is not null) {
            UiRect titleBarRect = GetTitleBarRect(topAtPointer.Bounds);
            if (titleBarRect.Contains(input.MouseX, input.MouseY)) {
                FocusWindow(topAtPointer.Id);
                int winId = topAtPointer.Id;
                WindowState state = topAtPointer.State;
                _contextMenu.Show(input.MouseX, input.MouseY, new ContextMenuItem[] {
                    new("restore", "Restore", "", state != WindowState.Normal, false, () => SnapWindow(winId, WindowSnapSide.Restore)),
                    new("snap-l", "Snap Left", "Win+Left", true, false, () => SnapWindow(winId, WindowSnapSide.Left)),
                    new("snap-r", "Snap Right", "Win+Right", true, false, () => SnapWindow(winId, WindowSnapSide.Right)),
                    new("min", "Minimize", "Win+Down", state != WindowState.Minimized, false, () => ToggleMinimize(winId)),
                    new("max", "Maximize", "Win+Up", state != WindowState.Maximized, false, () => SnapWindow(winId, WindowSnapSide.Maximize)),
                    new("sep", string.Empty, string.Empty, false, true, null),
                    new("close", "Close", "Alt+F4", true, false, () => EnqueueClose(winId)),
                });
                FlushPendingCloses();
                return true;
            }
        }

        bool chromeConsumedClick = false;
        if (input.LeftJustPressed) {
            if (topAtPointer is not null) {
                FocusWindow(topAtPointer.Id);
                if (hoverButton == ChromeButtonKind.Close) {
                    CloseWindow(topAtPointer.Id);
                    FlushPendingCloses();
                    return true;
                }
                if (hoverButton == ChromeButtonKind.Maximize) {
                    ToggleMaximize(topAtPointer.Id);
                    FlushPendingCloses();
                    return true;
                }
                if (hoverButton == ChromeButtonKind.Minimize) {
                    ToggleMinimize(topAtPointer.Id);
                    FlushPendingCloses();
                    return true;
                }

                ResizeEdge hitEdge = HitTestResizeEdge(topAtPointer, input.MouseX, input.MouseY);
                if (hitEdge != ResizeEdge.None) {
                    BeginResizeDrag(topAtPointer, hitEdge, input.MouseX, input.MouseY);
                    FlushPendingCloses();
                    return true;
                }

                UiRect titleBarRect = GetTitleBarRect(topAtPointer.Bounds);
                if (titleBarRect.Contains(input.MouseX, input.MouseY)) {
                    BeginTitleBarDrag(topAtPointer, input.MouseX, input.MouseY);
                    chromeConsumedClick = true;
                }
            } else if (_workArea.Contains(input.MouseX, input.MouseY)) {
                ClearFocus();
                return false;
            }
        }

        WindowEntry[] visibleSnapshot = SnapshotVisibleWindows();
        UiInputSnapshot idlePointerSnapshot = new(
            -1,
            -1,
            false,
            false,
            false,
            false,
            0,
            input.CapsLockActive,
            Array.Empty<UiKeyPress>()
        );

        for (int index = 0; index < visibleSnapshot.Length; index++) {
            WindowEntry entry = visibleSnapshot[index];
            bool isFocused = _focusedWindowId == entry.Id;
            bool isPointerTarget = topAtPointer is not null && topAtPointer.Id == entry.Id && !chromeConsumedClick;

            UiInputSnapshot clientInput;
            if (isPointerTarget) {
                clientInput = isFocused || input.Keys.Count == 0
                    ? input
                    : new UiInputSnapshot(
                        input.MouseX,
                        input.MouseY,
                        input.LeftPressed,
                        input.LeftJustPressed,
                        input.RightPressed,
                        input.RightJustPressed,
                        input.ScrollDelta,
                        input.CapsLockActive,
                        Array.Empty<UiKeyPress>()
                    );
            } else if (isFocused && input.Keys.Count > 0) {
                clientInput = new UiInputSnapshot(
                    -1,
                    -1,
                    false,
                    false,
                    false,
                    false,
                    0,
                    input.CapsLockActive,
                    input.Keys
                );
            } else {
                clientInput = idlePointerSnapshot;
            }

            entry.Client.Update(clientInput, localNow, isFocused);
        }

        FlushPendingCloses();

        return topAtPointer is not null || (_focusedWindowId.HasValue && input.Keys.Count > 0);
    }

    public void Render(ICompositor compositor) {
        UiRect dirty = compositor.DirtyBounds;
        bool hasDirty = dirty.Width > 0 && dirty.Height > 0;

        for (int index = 0; index < _zOrder.Count; index++) {
            WindowEntry entry = _zOrder[index];
            if (entry.State == WindowState.Minimized) {
                continue;
            }

            if (hasDirty && !entry.Bounds.Intersects(dirty)) {
                continue;
            }

            bool isFocused = _focusedWindowId == entry.Id;
            RenderWindowChrome(compositor, entry, isFocused);

            compositor.FillRect(entry.ClientBounds, ClientBackgroundArgb);
            compositor.SetClipRect(entry.ClientBounds);
            try {
                entry.Client.Render(compositor, entry.ClientBounds, isFocused);
            } finally {
                compositor.SetClipRect(null);
            }
        }
    }

    /* :: :: IWindowManager :: END :: */
    // //
    /* :: :: Internal Host Helpers :: START :: */

    private void RequestDisplayRefresh() {
        _displayRefreshRequested = true;
    }

    private void RequestBackgroundRefresh() {
        _backgroundRefreshRequested = true;
    }

    private void InvalidateWindow(int windowId) {
        WindowEntry? entry = FindById(windowId);
        if (entry is not null && entry.State != WindowState.Minimized) {
            _compositor.Invalidate(entry.Bounds);
        }
    }

    private void SetWindowTitle(int windowId, string title) {
        WindowEntry? entry = FindById(windowId);
        if (entry is null || string.IsNullOrWhiteSpace(title) || string.Equals(entry.Title, title, StringComparison.Ordinal)) {
            return;
        }

        entry.Title = title;
        if (entry.State != WindowState.Minimized) {
            _compositor.Invalidate(GetTitleBarRect(entry.Bounds));
        }
    }

    private void EnqueueClose(int windowId) {
        if (!_pendingCloseIds.Contains(windowId)) {
            _pendingCloseIds.Add(windowId);
        }
    }

    private void FlushPendingCloses() {
        while (_pendingCloseIds.Count > 0) {
            int windowId = _pendingCloseIds[0];
            _pendingCloseIds.RemoveAt(0);
            CloseWindow(windowId);
        }
    }

    /* :: :: Internal Host Helpers :: END :: */
    // //
    /* :: :: Chrome & Geometry Helpers :: START :: */

    private int GetScalePercent() {
        return _compositor.ScalePercent > 0 ? _compositor.ScalePercent : UiScaling.ComputeScalePercent(_workArea.Width, _workArea.Height);
    }

    private int GetTitleBarHeight() => UiScaling.Scale(34, GetScalePercent());
    private int GetBorderThickness() => GetScalePercent() >= 150 ? 2 : 1;
    private int GetChromeButtonWidth() => UiScaling.Scale(44, GetScalePercent());

    private UiRect ComputeClientBounds(UiRect windowBounds) {
        int border = GetBorderThickness();
        int titleH = GetTitleBarHeight();
        return new UiRect(
            windowBounds.X + border,
            windowBounds.Y + border + titleH,
            Math.Max(1, windowBounds.Width - border * 2),
            Math.Max(1, windowBounds.Height - border * 2 - titleH)
        );
    }

    private UiRect GetTitleBarRect(UiRect windowBounds) {
        int border = GetBorderThickness();
        return new UiRect(
            windowBounds.X + border,
            windowBounds.Y + border,
            Math.Max(1, windowBounds.Width - border * 2),
            GetTitleBarHeight()
        );
    }

    private void GetChromeButtonRects(
        UiRect windowBounds,
        out UiRect minimizeRect,
        out UiRect maximizeRect,
        out UiRect closeRect
    ) {
        UiRect titleBar = GetTitleBarRect(windowBounds);
        int btnW = Math.Min(GetChromeButtonWidth(), Math.Max(16, titleBar.Width / 4));
        int btnH = titleBar.Height;

        closeRect = new UiRect(titleBar.Right - btnW, titleBar.Y, btnW, btnH);
        maximizeRect = new UiRect(closeRect.X - btnW, titleBar.Y, btnW, btnH);
        minimizeRect = new UiRect(maximizeRect.X - btnW, titleBar.Y, btnW, btnH);
    }

    private ChromeButtonKind HitTestChromeButton(WindowEntry entry, int x, int y) {
        GetChromeButtonRects(entry.Bounds, out UiRect minRect, out UiRect maxRect, out UiRect closeRect);
        if (closeRect.Contains(x, y)) {
            return ChromeButtonKind.Close;
        }
        if (maxRect.Contains(x, y)) {
            return ChromeButtonKind.Maximize;
        }
        if (minRect.Contains(x, y)) {
            return ChromeButtonKind.Minimize;
        }
        return ChromeButtonKind.None;
    }

    private UiRect ClampWindowBounds(UiRect bounds) {
        int minVisibleX = Math.Min(bounds.Width, UiScaling.Scale(80, GetScalePercent()));
        int minX = _workArea.X - (bounds.Width - minVisibleX);
        int maxX = _workArea.Right - minVisibleX;
        int minY = _workArea.Y;
        int maxY = Math.Max(_workArea.Y, _workArea.Bottom - GetTitleBarHeight());

        int x = Math.Clamp(bounds.X, minX, Math.Max(minX, maxX));
        int y = Math.Clamp(bounds.Y, minY, maxY);
        return new UiRect(x, y, bounds.Width, bounds.Height);
    }

    private void BeginTitleBarDrag(WindowEntry entry, int mouseX, int mouseY) {
        if (entry.State == WindowState.Maximized) {
            UiRect normal = entry.NormalBounds;
            if (normal.Width <= 0 || normal.Height <= 0) {
                normal = new UiRect(entry.Bounds.X, entry.Bounds.Y, Math.Max(400, _workArea.Width / 2), Math.Max(300, _workArea.Height / 2));
            }
            float ratio = entry.Bounds.Width > 0 ? (float)(mouseX - entry.Bounds.X) / entry.Bounds.Width : 0.5f;
            int newX = mouseX - (int)(normal.Width * ratio);
            int newY = mouseY - GetTitleBarHeight() / 2;
            UiRect oldBounds = entry.Bounds;
            entry.State = WindowState.Normal;
            entry.Bounds = ClampWindowBounds(new UiRect(newX, newY, normal.Width, normal.Height));
            entry.NormalBounds = entry.Bounds;
            entry.ClientBounds = ComputeClientBounds(entry.Bounds);
            entry.Client.OnResized(entry.ClientBounds);
            _compositor.Invalidate(oldBounds);
            _compositor.Invalidate(entry.Bounds);
        }

        _draggingWindowId = entry.Id;
        _dragOffsetX = mouseX - entry.Bounds.X;
        _dragOffsetY = mouseY - entry.Bounds.Y;
    }

    private void MoveDraggedWindow(WindowEntry entry, int targetX, int targetY) {
        UiRect oldBounds = entry.Bounds;
        UiRect nextBounds = ClampWindowBounds(new UiRect(targetX, targetY, oldBounds.Width, oldBounds.Height));
        if (nextBounds == oldBounds) {
            return;
        }

        entry.Bounds = nextBounds;
        entry.NormalBounds = nextBounds;
        entry.ClientBounds = ComputeClientBounds(nextBounds);
        entry.Client.OnResized(entry.ClientBounds);

        int unionX0 = Math.Min(oldBounds.X, nextBounds.X);
        int unionY0 = Math.Min(oldBounds.Y, nextBounds.Y);
        int unionX1 = Math.Max(oldBounds.Right, nextBounds.Right);
        int unionY1 = Math.Max(oldBounds.Bottom, nextBounds.Bottom);
        _compositor.Invalidate(new UiRect(unionX0, unionY0, unionX1 - unionX0, unionY1 - unionY0));
    }

    private void UpdateChromeHover(int? windowId, ChromeButtonKind button) {
        if (_hoveredWindowId == windowId && _hoveredButton == button) {
            return;
        }

        if (_hoveredWindowId.HasValue && _hoveredButton != ChromeButtonKind.None) {
            WindowEntry? oldEntry = FindById(_hoveredWindowId.Value);
            if (oldEntry is not null && oldEntry.State != WindowState.Minimized) {
                _compositor.Invalidate(GetTitleBarRect(oldEntry.Bounds));
            }
        }

        _hoveredWindowId = windowId;
        _hoveredButton = button;

        if (_hoveredWindowId.HasValue && _hoveredButton != ChromeButtonKind.None) {
            WindowEntry? newEntry = FindById(_hoveredWindowId.Value);
            if (newEntry is not null && newEntry.State != WindowState.Minimized) {
                _compositor.Invalidate(GetTitleBarRect(newEntry.Bounds));
            }
        }
    }

    private void RenderWindowChrome(ICompositor compositor, WindowEntry entry, bool isFocused) {
        int scale = GetScalePercent();
        int border = GetBorderThickness();
        UiRect titleBar = GetTitleBarRect(entry.Bounds);

        compositor.FillRect(titleBar, isFocused ? FocusedTitleBarArgb : UnfocusedTitleBarArgb);
        compositor.DrawRectOutline(entry.Bounds, isFocused ? FocusedBorderArgb : UnfocusedBorderArgb, border);

        GetChromeButtonRects(entry.Bounds, out UiRect minRect, out UiRect maxRect, out UiRect closeRect);
        int titleFont = UiScaling.ScaleFont(14, scale);
        int titlePad = UiScaling.Scale(12, scale);
        int titleMaxW = Math.Max(20, minRect.X - titleBar.X - titlePad * 2);
        string title = ClipTitle(compositor, entry.Title, titleFont, titleMaxW);
        int textH = compositor.MeasureTextHeight(titleFont);
        int textY = titleBar.Y + Math.Max(0, (titleBar.Height - textH) / 2);

        compositor.DrawText(
            title,
            titleBar.X + titlePad,
            textY,
            titleFont,
            isFocused ? ChromeGlyphFocusedArgb : ChromeGlyphUnfocusedArgb
        );

        uint glyphColor = isFocused ? ChromeGlyphFocusedArgb : ChromeGlyphUnfocusedArgb;
        bool hoverThis = _hoveredWindowId == entry.Id;

        if (hoverThis && _hoveredButton == ChromeButtonKind.Minimize) {
            compositor.FillRect(minRect, ChromeButtonHoverArgb);
        }
        if (hoverThis && _hoveredButton == ChromeButtonKind.Maximize) {
            compositor.FillRect(maxRect, ChromeButtonHoverArgb);
        }
        if (hoverThis && _hoveredButton == ChromeButtonKind.Close) {
            compositor.FillRect(closeRect, CloseButtonHoverArgb);
        }

        int lineThick = Math.Max(1, UiScaling.Scale(2, scale));
        int glyphSize = Math.Max(6, UiScaling.Scale(10, scale));

        int minCx = minRect.X + minRect.Width / 2;
        int minCy = minRect.Y + minRect.Height / 2 + glyphSize / 4;
        compositor.FillRect(new UiRect(minCx - glyphSize / 2, minCy, glyphSize, lineThick), glyphColor);

        int maxLeft = maxRect.X + (maxRect.Width - glyphSize) / 2;
        int maxTop = maxRect.Y + (maxRect.Height - glyphSize) / 2;
        if (entry.State == WindowState.Maximized) {
            int small = Math.Max(5, glyphSize - Math.Max(2, lineThick));
            compositor.DrawRectOutline(new UiRect(maxLeft + Math.Max(2, lineThick), maxTop, small, small), glyphColor, 1);
            compositor.DrawRectOutline(new UiRect(maxLeft, maxTop + Math.Max(2, lineThick), small, small), glyphColor, 1);
        } else {
            compositor.DrawRectOutline(new UiRect(maxLeft, maxTop, glyphSize, glyphSize), glyphColor, Math.Max(1, lineThick / 2));
        }

        int closeLeft = closeRect.X + (closeRect.Width - glyphSize) / 2;
        int closeTop = closeRect.Y + (closeRect.Height - glyphSize) / 2;
        DrawDiagonalCross(compositor, closeLeft, closeTop, glyphSize, lineThick, hoverThis && _hoveredButton == ChromeButtonKind.Close ? ChromeGlyphFocusedArgb : glyphColor);

        if (entry.State == WindowState.Normal) {
            int dot = Math.Max(2, UiScaling.Scale(2, scale));
            int pad = border + dot;
            int gx = entry.Bounds.Right - pad - dot;
            int gy = entry.Bounds.Bottom - pad - dot;
            uint gripColor = isFocused ? 0xFF787880u : 0xFF55555Au;
            compositor.FillRect(new UiRect(gx, gy, dot, dot), gripColor);
            compositor.FillRect(new UiRect(gx - dot * 2, gy, dot, dot), gripColor);
            compositor.FillRect(new UiRect(gx, gy - dot * 2, dot, dot), gripColor);
        }
    }

    private ResizeEdge HitTestResizeEdge(WindowEntry entry, int x, int y) {
        if (entry.State != WindowState.Normal || !entry.Bounds.Contains(x, y)) {
            return ResizeEdge.None;
        }

        int scale = GetScalePercent();
        int grab = Math.Max(6, UiScaling.Scale(6, scale));
        int cornerGrab = grab * 2;
        if (x >= entry.Bounds.Right - cornerGrab && y >= entry.Bounds.Bottom - cornerGrab) {
            return ResizeEdge.Right | ResizeEdge.Bottom;
        }

        ResizeEdge edges = ResizeEdge.None;
        if (x - entry.Bounds.X < grab) {
            edges |= ResizeEdge.Left;
        } else if (entry.Bounds.Right - 1 - x < grab) {
            edges |= ResizeEdge.Right;
        }

        GetChromeButtonRects(entry.Bounds, out UiRect minRect, out _, out UiRect closeRect);
        bool inChromeButtons = y < minRect.Bottom && x >= minRect.X && x < closeRect.Right;
        if (!inChromeButtons && y - entry.Bounds.Y < grab) {
            edges |= ResizeEdge.Top;
        } else if (entry.Bounds.Bottom - 1 - y < grab) {
            edges |= ResizeEdge.Bottom;
        }

        return edges;
    }

    private void BeginResizeDrag(WindowEntry entry, ResizeEdge edges, int mouseX, int mouseY) {
        _resizingWindowId = entry.Id;
        _resizeEdges = edges;
        _resizeStartBounds = entry.Bounds;
        _resizeAnchorX = mouseX;
        _resizeAnchorY = mouseY;
    }

    private void ApplyResizeDrag(WindowEntry entry, int mouseX, int mouseY) {
        int scale = GetScalePercent();
        int minW = Math.Min(_workArea.Width, UiScaling.Scale(entry.MinWidth, scale));
        int minH = Math.Min(_workArea.Height, UiScaling.Scale(entry.MinHeight, scale));
        int dx = mouseX - _resizeAnchorX;
        int dy = mouseY - _resizeAnchorY;

        int left = _resizeStartBounds.X;
        int top = _resizeStartBounds.Y;
        int right = _resizeStartBounds.Right;
        int bottom = _resizeStartBounds.Bottom;

        if ((_resizeEdges & ResizeEdge.Left) != 0) {
            left = Math.Clamp(_resizeStartBounds.X + dx, _workArea.X, right - minW);
        }
        if ((_resizeEdges & ResizeEdge.Right) != 0) {
            right = Math.Clamp(_resizeStartBounds.Right + dx, left + minW, _workArea.Right);
        }
        if ((_resizeEdges & ResizeEdge.Top) != 0) {
            top = Math.Clamp(_resizeStartBounds.Y + dy, _workArea.Y, bottom - minH);
        }
        if ((_resizeEdges & ResizeEdge.Bottom) != 0) {
            bottom = Math.Clamp(_resizeStartBounds.Bottom + dy, top + minH, _workArea.Bottom);
        }

        UiRect oldBounds = entry.Bounds;
        UiRect nextBounds = new(left, top, Math.Max(minW, right - left), Math.Max(minH, bottom - top));
        if (nextBounds == oldBounds) {
            return;
        }

        entry.Bounds = nextBounds;
        entry.NormalBounds = nextBounds;
        entry.ClientBounds = ComputeClientBounds(nextBounds);
        entry.Client.OnResized(entry.ClientBounds);

        int unionX0 = Math.Min(oldBounds.X, nextBounds.X);
        int unionY0 = Math.Min(oldBounds.Y, nextBounds.Y);
        int unionX1 = Math.Max(oldBounds.Right, nextBounds.Right);
        int unionY1 = Math.Max(oldBounds.Bottom, nextBounds.Bottom);
        _compositor.Invalidate(new UiRect(unionX0, unionY0, unionX1 - unionX0, unionY1 - unionY0));
    }

    private static void DrawDiagonalCross(ICompositor compositor, int x, int y, int size, int thickness, uint color) {
        for (int i = 0; i < size; i++) {
            compositor.FillRect(new UiRect(x + i, y + i, thickness, thickness), color);
            compositor.FillRect(new UiRect(x + (size - 1 - i), y + i, thickness, thickness), color);
        }
    }

    private static string ClipTitle(ICompositor compositor, string title, int fontSize, int maxWidth) {
        if (compositor.MeasureTextWidth(title, fontSize) <= maxWidth) {
            return title;
        }

        int len = title.Length;
        while (len > 1 && compositor.MeasureTextWidth(title.Substring(0, len) + "...", fontSize) > maxWidth) {
            len--;
        }
        return len > 1 ? title.Substring(0, len) + "..." : title.Substring(0, 1);
    }

    /* :: :: Chrome & Geometry Helpers :: END :: */
    // //
    /* :: :: Lookup Helpers :: START :: */

    private WindowEntry? FindById(int windowId) {
        for (int index = 0; index < _windows.Count; index++) {
            if (_windows[index].Id == windowId) {
                return _windows[index];
            }
        }
        return null;
    }

    private WindowEntry? FindByAppId(string appId) {
        for (int index = 0; index < _windows.Count; index++) {
            if (string.Equals(_windows[index].AppId, appId, StringComparison.OrdinalIgnoreCase)) {
                return _windows[index];
            }
        }
        return null;
    }

    private WindowEntry? FindTopVisibleWindowAt(int x, int y) {
        for (int index = _zOrder.Count - 1; index >= 0; index--) {
            WindowEntry entry = _zOrder[index];
            if (entry.State != WindowState.Minimized && entry.Bounds.Contains(x, y)) {
                return entry;
            }
        }
        return null;
    }

    private int? FindTopVisibleWindowId() {
        for (int index = _zOrder.Count - 1; index >= 0; index--) {
            if (_zOrder[index].State != WindowState.Minimized) {
                return _zOrder[index].Id;
            }
        }
        return null;
    }

    private void PromoteToTop(WindowEntry entry) {
        if (_zOrder.Count > 0 && ReferenceEquals(_zOrder[_zOrder.Count - 1], entry)) {
            return;
        }
        _zOrder.Remove(entry);
        _zOrder.Add(entry);
    }

    private WindowEntry[] SnapshotVisibleWindows() {
        List<WindowEntry> visible = new(_zOrder.Count);
        for (int index = 0; index < _zOrder.Count; index++) {
            if (_zOrder[index].State != WindowState.Minimized) {
                visible.Add(_zOrder[index]);
            }
        }
        return visible.ToArray();
    }

    /* :: :: Lookup Helpers :: END :: */
}
