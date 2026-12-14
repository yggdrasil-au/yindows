#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.FileExplorer;

public enum ExplorerSortMode {
    Name = 0,
    Size = 1,
    Type = 2,
}

public sealed record ExplorerEntry(
    bool IsDrive,
    bool IsDirectory,
    string Name,
    string FullPath,
    long SizeBytes,
    ulong TotalBytes,
    ulong FreeBytes,
    bool IsReadOnly,
    bool IsScanningSpace = false
);

public sealed class FileExplorerClient : IWindowClient {
    /* :: :: Constants :: START :: */

    private const uint MainBackgroundArgb = 0xFF1E1E1Eu;
    private const uint SidebarBackgroundArgb = 0xFF202020u;
    private const uint ToolbarSurfaceArgb = 0xFF252525u;
    private const uint TileSurfaceArgb = 0xFF2A2A2Au;
    private const uint HoverSurfaceArgb = 0xFF2E2E34u;
    private const uint SelectedSurfaceArgb = 0xFF005A9Eu;
    private const uint ControlSurfaceArgb = 0xFF2D2D32u;
    private const uint ControlHoverArgb = 0xFF3A3A40u;
    private const uint AccentArgb = 0xFF0078D7u;
    private const uint WarningBarArgb = 0xFFD83B01u;
    private const uint ProgressTrackArgb = 0xFF404040u;
    private const uint BorderArgb = 0xFF3A3A3Au;
    private const uint DividerArgb = 0xFF303030u;
    private const uint InputBgArgb = 0xFF141416u;
    private const uint FolderIconArgb = 0xFFE8B931u;
    private const uint DriveIconArgb = 0xFF7EC8E3u;
    private const uint FileIconArgb = 0xFF9CDCFEu;
    private const uint TextPrimaryArgb = 0xFFFFFFFFu;
    private const uint TextSecondaryArgb = 0xFFAAAAAAu;
    private const uint TextMutedArgb = 0xFF808080u;
    private const int MaxAddressLength = 240;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private enum ActionKind {
        None,
        Back,
        Forward,
        Up,
        Refresh,
        AddressBox,
        GoAddress,
        CycleSort,
        ToggleView,
        OpenSelected,
        ScrollPrev,
        ScrollNext,
        SidebarThisPc,
        SidebarDrive,
        ItemTile,
    }

    private readonly record struct UiControl(UiRect Rect, ActionKind Kind, int Index);

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly ISystemVolumeService _volumes;
    private readonly IFileSystemService _fileSystem;
    private readonly IExecutableDispatcher? _executableDispatcher;
    private readonly IKernelLog? _log;
    private readonly List<string> _backStack = new();
    private readonly List<string> _forwardStack = new();
    private readonly List<string> _sidebarDrives = new();
    private readonly List<ExplorerEntry> _items = new();
    private readonly List<UiControl> _controls = new();

    private IWindowHost? _host;
    private UiRect _clientBounds;
    private int _lastScalePercent = 100;
    private bool _controlsDirty = true;

    private string _currentPath = string.Empty;
    private string _addressText = "This PC";
    private bool _addressBarFocused;
    private ExplorerSortMode _sortMode = ExplorerSortMode.Name;
    private bool _isGridMode;
    private int _scrollRowOffset;
    private int _selectedIndex = -1;
    private int _hoveredControlIndex = -1;
    private int _lastClickedItemIndex = -1;
    private DateTime _lastClickTime = DateTime.MinValue;
    private string _statusText = "Ready.";

    private bool _hasPendingDriveSpaceScan;

    private int _gridColumns = 1;
    private int _visibleRows = 1;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public FileExplorerClient(
        ISystemVolumeService volumes,
        IFileSystemService fileSystem,
        IExecutableDispatcher? executableDispatcher = null,
        IKernelLog? log = null
    ) {
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _executableDispatcher = executableDispatcher;
        _log = log;
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public string CurrentPath => _currentPath;
    public IReadOnlyList<ExplorerEntry> Items => _items;
    public int SelectedIndex => _selectedIndex;
    public bool IsGridMode => _isGridMode;
    public ExplorerSortMode SortMode => _sortMode;
    public string StatusText => _statusText;
    public bool CanGoBack => _backStack.Count > 0;
    public bool CanGoForward => _forwardStack.Count > 0;

    /* :: :: Properties :: END :: */
    // //
    /* :: :: IWindowClient :: START :: */

    public void OnOpen(IWindowHost host, UiRect initialClientBounds) {
        _host = host;
        _clientBounds = initialClientBounds;
        _controlsDirty = true;
        NavigateInternal(string.Empty, recordHistory: false);
        _log?.Info("FileExplorer", "Opened File Explorer.");
    }

    public void OnClose() {
        _controls.Clear();
        _items.Clear();
        _backStack.Clear();
        _forwardStack.Clear();
        _host = null;
        _log?.Info("FileExplorer", "Closed File Explorer.");
    }

    public void OnResized(UiRect newClientBounds) {
        _clientBounds = newClientBounds;
        _controlsDirty = true;
        _host?.Invalidate();
    }

    public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) {
        if (_currentPath.Length == 0 && _hasPendingDriveSpaceScan) {
            PollDriveSpaceCache();
        }

        if (_clientBounds.Width <= 0 || _clientBounds.Height <= 0) {
            return;
        }

        if (_controlsDirty || _controls.Count == 0) {
            RebuildControls();
        }

        int nextHover = FindControlIndex(input.MouseX, input.MouseY);
        if (nextHover != _hoveredControlIndex) {
            _hoveredControlIndex = nextHover;
            _host?.Invalidate();
        }

        if (input.ScrollDelta != 0 && _clientBounds.Contains(input.MouseX, input.MouseY)) {
            ScrollBy(input.ScrollDelta > 0 ? -1 : 1);
        }

        if (input.LeftJustPressed) {
            if (nextHover >= 0 && nextHover < _controls.Count) {
                ExecuteControl(_controls[nextHover], localNow);
            } else {
                _addressBarFocused = false;
                _host?.Invalidate();
            }
        }

        if (isFocused && input.Keys.Count > 0) {
            HandleKeyboard(input.Keys, localNow);
        }
    }

    public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
        bool boundsChanged = _clientBounds != clientBounds;
        _clientBounds = clientBounds;
        if (boundsChanged || _controlsDirty || _lastScalePercent != compositor.ScalePercent || _controls.Count == 0) {
            _lastScalePercent = compositor.ScalePercent;
            RebuildControls(compositor);
        }

        compositor.FillRect(clientBounds, MainBackgroundArgb);

        int pad = compositor.Scale(8);
        int topBarH = compositor.Scale(38);
        int subBarH = compositor.Scale(34);
        int statusH = compositor.Scale(26);
        int sidebarW = Math.Min(compositor.Scale(196), Math.Max(compositor.Scale(120), clientBounds.Width / 4));

        UiRect topBarRect = new(clientBounds.X + pad, clientBounds.Y + pad, Math.Max(1, clientBounds.Width - pad * 2), topBarH);
        UiRect subBarRect = new(clientBounds.X + pad, topBarRect.Bottom + pad / 2, Math.Max(1, clientBounds.Width - pad * 2), subBarH);
        UiRect bodyRect = new(clientBounds.X, subBarRect.Bottom + pad / 2, clientBounds.Width, Math.Max(1, clientBounds.Bottom - statusH - (subBarRect.Bottom + pad / 2)));
        UiRect sidebarRect = new(bodyRect.X, bodyRect.Y, sidebarW, bodyRect.Height);
        UiRect contentRect = new(sidebarRect.Right, bodyRect.Y, Math.Max(1, bodyRect.Width - sidebarW), bodyRect.Height);
        UiRect statusRect = new(clientBounds.X, clientBounds.Bottom - statusH, clientBounds.Width, statusH);

        compositor.FillRect(topBarRect, ToolbarSurfaceArgb);
        compositor.FillRect(subBarRect, ToolbarSurfaceArgb);
        compositor.FillRect(sidebarRect, SidebarBackgroundArgb);
        compositor.FillRect(new UiRect(sidebarRect.Right - 1, sidebarRect.Y, 1, sidebarRect.Height), DividerArgb);

        RenderControls(compositor, sidebarRect, contentRect);
        RenderStatusBar(compositor, statusRect);
    }

    /* :: :: IWindowClient :: END :: */
    // //
    /* :: :: Navigation & Operations :: START :: */

    public void NavigateTo(string path) {
        NavigateInternal(path, recordHistory: true);
    }

    public bool GoBack() {
        if (_backStack.Count == 0) {
            return false;
        }

        string previous = _backStack[_backStack.Count - 1];
        _backStack.RemoveAt(_backStack.Count - 1);
        _forwardStack.Add(_currentPath);
        NavigateInternal(previous, recordHistory: false);
        return true;
    }

    public bool GoForward() {
        if (_forwardStack.Count == 0) {
            return false;
        }

        string next = _forwardStack[_forwardStack.Count - 1];
        _forwardStack.RemoveAt(_forwardStack.Count - 1);
        _backStack.Add(_currentPath);
        NavigateInternal(next, recordHistory: false);
        return true;
    }

    public bool NavigateUp() {
        if (string.IsNullOrEmpty(_currentPath)) {
            return false;
        }

        string trimmed = _currentPath.TrimEnd('\\', '/');
        int lastSep = trimmed.LastIndexOf('\\');
        if (lastSep <= 0 || trimmed.EndsWith(":", StringComparison.Ordinal)) {
            NavigateTo(string.Empty);
            return true;
        }

        string parent = trimmed.Substring(0, lastSep + 1);
        NavigateTo(parent);
        return true;
    }

    public void Refresh() {
        ReloadCurrentLocation(forceRefresh: true);
    }

    public void SetViewMode(bool gridMode) {
        if (_isGridMode == gridMode) {
            return;
        }

        _isGridMode = gridMode;
        _scrollRowOffset = 0;
        _controlsDirty = true;
        _host?.Invalidate();
    }

    public void CycleSortMode() {
        _sortMode = (ExplorerSortMode)(((int)_sortMode + 1) % 3);
        SortItems();
        _controlsDirty = true;
        _host?.Invalidate();
    }

    public void OpenItemAt(int index) {
        if (index < 0 || index >= _items.Count) {
            return;
        }

        ExplorerEntry entry = _items[index];
        if (entry.IsDrive || entry.IsDirectory) {
            NavigateTo(entry.FullPath);
            return;
        }

        InspectFile(entry);
    }

    /* :: :: Navigation & Operations :: END :: */
    // //
    /* :: :: Data Loading & Sorting :: START :: */

    private void NavigateInternal(string rawPath, bool recordHistory) {
        string normalized = NormalizePath(rawPath);
        if (normalized.Length > 0 && !_fileSystem.DirectoryExists(normalized)) {
            _statusText = $"Directory not found: {normalized}";
            _host?.Invalidate();
            return;
        }

        if (recordHistory && !string.Equals(_currentPath, normalized, StringComparison.OrdinalIgnoreCase)) {
            _backStack.Add(_currentPath);
            _forwardStack.Clear();
        }

        _currentPath = normalized;
        _addressText = _currentPath.Length == 0 ? "This PC" : _currentPath;
        _addressBarFocused = false;
        _scrollRowOffset = 0;
        _selectedIndex = -1;
        _lastClickedItemIndex = -1;

        string titleLocation = _currentPath.Length == 0 ? "This PC" : _currentPath;
        _host?.SetTitle($"File Explorer - {titleLocation}");
        ReloadCurrentLocation();
    }

    private void ReloadCurrentLocation(bool forceRefresh = false) {
        _sidebarDrives.Clear();
        IReadOnlyList<string> roots = _volumes.GetMountedDriveRoots();
        for (int index = 0; index < roots.Count; index++) {
            _sidebarDrives.Add(roots[index]);
        }

        _items.Clear();
        _hasPendingDriveSpaceScan = false;
        if (_currentPath.Length == 0) {
            _volumes.RequestDriveSpaceScan(driveRoot: null, forceRefresh: forceRefresh);
            for (int index = 0; index < _sidebarDrives.Count; index++) {
                string root = _sidebarDrives[index];
                bool readOnly = _volumes.IsDriveReadOnly(root);
                bool hasCached = _volumes.TryGetCachedDriveSpace(root, out ulong totalBytes, out ulong freeBytes, out bool isScanning);
                if (!hasCached && !isScanning) {
                    _volumes.TryGetDriveSpace(root, out totalBytes, out freeBytes);
                }
                if (isScanning) {
                    _hasPendingDriveSpaceScan = true;
                }
                _items.Add(new ExplorerEntry(
                    IsDrive: true,
                    IsDirectory: true,
                    Name: readOnly ? $"{root} (Read-Only)" : root,
                    FullPath: root,
                    SizeBytes: (long)totalBytes,
                    TotalBytes: totalBytes,
                    FreeBytes: freeBytes,
                    IsReadOnly: readOnly,
                    IsScanningSpace: isScanning
                ));
            }
            _statusText = _hasPendingDriveSpaceScan
                ? $"{_items.Count} drive(s) mounted (scanning space...)."
                : $"{_items.Count} drive(s) mounted.";
        } else {
            try {
                string[] dirs = _fileSystem.GetDirectories(_currentPath);
                for (int index = 0; index < dirs.Length; index++) {
                    string full = dirs[index];
                    string name = ExtractLeafName(full);
                    _items.Add(new ExplorerEntry(
                        IsDrive: false,
                        IsDirectory: true,
                        Name: name,
                        FullPath: EnsureTrailingSlash(full),
                        SizeBytes: 0,
                        TotalBytes: 0,
                        FreeBytes: 0,
                        IsReadOnly: false
                    ));
                }

                string[] files = _fileSystem.GetFiles(_currentPath);
                for (int index = 0; index < files.Length; index++) {
                    string full = files[index];
                    string name = ExtractLeafName(full);
                    long len = 0;
                    try {
                        len = _fileSystem.GetFileLength(full);
                    } catch (IOException ex) {
                        _log?.Warning("FileExplorer", $"Length lookup failed for '{full}': {ex.Message}");
                    } catch (UnauthorizedAccessException ex) {
                        _log?.Warning("FileExplorer", $"Access denied reading length '{full}': {ex.Message}");
                    }

                    _items.Add(new ExplorerEntry(
                        IsDrive: false,
                        IsDirectory: false,
                        Name: name,
                        FullPath: full,
                        SizeBytes: len,
                        TotalBytes: 0,
                        FreeBytes: 0,
                        IsReadOnly: false
                    ));
                }

                SortItems();
                _statusText = $"{_items.Count} item(s)";
            } catch (IOException ex) {
                _log?.Warning("FileExplorer", $"I/O error listing '{_currentPath}': {ex.Message}");
                _statusText = $"Error reading '{_currentPath}': {ex.Message}";
            } catch (UnauthorizedAccessException ex) {
                _log?.Warning("FileExplorer", $"Access denied listing '{_currentPath}': {ex.Message}");
                _statusText = $"Access denied: '{_currentPath}'";
            } catch (ArgumentException ex) {
                _log?.Warning("FileExplorer", $"Invalid path '{_currentPath}': {ex.Message}");
                _statusText = $"Invalid path: '{_currentPath}'";
            } catch (NotSupportedException ex) {
                _log?.Warning("FileExplorer", $"Unsupported path '{_currentPath}': {ex.Message}");
                _statusText = $"Unsupported path: '{_currentPath}'";
            }
        }

        if (_selectedIndex >= _items.Count) {
            _selectedIndex = _items.Count - 1;
        }
        _controlsDirty = true;
        _host?.Invalidate();
    }

    private void PollDriveSpaceCache() {
        bool anyScanning = false;
        bool changed = false;
        for (int index = 0; index < _items.Count; index++) {
            ExplorerEntry entry = _items[index];
            if (!entry.IsDrive || !entry.IsScanningSpace) {
                continue;
            }

            bool hasCached = _volumes.TryGetCachedDriveSpace(entry.FullPath, out ulong totalBytes, out ulong freeBytes, out bool isScanning);
            if (!hasCached && !isScanning) {
                isScanning = false;
            }

            if (isScanning) {
                anyScanning = true;
            }

            if (entry.TotalBytes != totalBytes || entry.FreeBytes != freeBytes || entry.IsScanningSpace != isScanning) {
                _items[index] = entry with {
                    SizeBytes = (long)totalBytes,
                    TotalBytes = totalBytes,
                    FreeBytes = freeBytes,
                    IsScanningSpace = isScanning,
                };
                changed = true;
            }
        }

        _hasPendingDriveSpaceScan = anyScanning;
        if (changed) {
            _statusText = anyScanning
                ? $"{_items.Count} drive(s) mounted (scanning space...)."
                : $"{_items.Count} drive(s) mounted.";
            _host?.Invalidate();
        }
    }

    private void SortItems() {
        _items.Sort((left, right) => {
            if (left.IsDrive != right.IsDrive) {
                return left.IsDrive ? -1 : 1;
            }
            if (left.IsDirectory != right.IsDirectory) {
                return left.IsDirectory ? -1 : 1;
            }

            if (_sortMode == ExplorerSortMode.Size && !left.IsDirectory) {
                int sizeCmp = right.SizeBytes.CompareTo(left.SizeBytes);
                if (sizeCmp != 0) {
                    return sizeCmp;
                }
            } else if (_sortMode == ExplorerSortMode.Type && !left.IsDirectory) {
                string extL = ExtractExtension(left.Name);
                string extR = ExtractExtension(right.Name);
                int extCmp = string.Compare(extL, extR, StringComparison.OrdinalIgnoreCase);
                if (extCmp != 0) {
                    return extCmp;
                }
            }

            return string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
        });
    }

    private void InspectFile(ExplorerEntry entry) {
        if (_executableDispatcher is null) {
            _statusText = $"{entry.Name}  ({FormatBytes(entry.SizeBytes)})";
            _host?.Invalidate();
            return;
        }

        ExecutionDispatchResult dispatch = _executableDispatcher.Dispatch(entry.FullPath);
        ExecutableProbeInfo probe = dispatch.ProbeInfo;
        if (probe.IsValidHeader) {
            _statusText = $"{entry.Name}  ({FormatBytes(entry.SizeBytes)})  |  {probe.Format} {probe.TargetArchitecture} ({probe.SubsystemHint})";
        } else {
            _statusText = $"{entry.Name}  ({FormatBytes(entry.SizeBytes)})  |  Data file";
        }
        _host?.Invalidate();
    }

    /* :: :: Data Loading & Sorting :: END :: */
    // //
    /* :: :: Rendering Helpers :: START :: */

    private void RenderControls(ICompositor compositor, UiRect sidebarRect, UiRect contentRect) {
        int btnFont = compositor.ScaleFont(13);
        int smallFont = compositor.ScaleFont(12);
        int sidePad = compositor.Scale(12);

        compositor.DrawText("Locations", sidebarRect.X + sidePad, sidebarRect.Y + compositor.Scale(8), smallFont, TextMutedArgb);

        bool isRoot = _currentPath.Length == 0;
        if (!isRoot && !_isGridMode) {
            int hdrH = compositor.Scale(28);
            UiRect headerRect = new(contentRect.X, contentRect.Y, contentRect.Width, hdrH);
            compositor.FillRect(headerRect, ToolbarSurfaceArgb);
            GetDetailColumnPositions(headerRect, compositor, out int nameX, out int typeX, out int sizeX);
            int hy = headerRect.Y + Math.Max(0, (headerRect.Height - compositor.MeasureTextHeight(smallFont)) / 2);
            compositor.DrawText("Name", nameX, hy, smallFont, TextSecondaryArgb);
            compositor.DrawText("Type", typeX, hy, smallFont, TextSecondaryArgb);
            compositor.DrawText("Size", sizeX, hy, smallFont, TextSecondaryArgb);
        }

        for (int index = 0; index < _controls.Count; index++) {
            UiControl control = _controls[index];
            bool isHovered = _hoveredControlIndex == index;
            switch (control.Kind) {
                case ActionKind.Back:
                    DrawToolbarButton(compositor, control.Rect, "<", btnFont, isHovered, CanGoBack);
                    break;
                case ActionKind.Forward:
                    DrawToolbarButton(compositor, control.Rect, ">", btnFont, isHovered, CanGoForward);
                    break;
                case ActionKind.Up:
                    DrawToolbarButton(compositor, control.Rect, "^", btnFont, isHovered, !isRoot);
                    break;
                case ActionKind.Refresh:
                    DrawToolbarButton(compositor, control.Rect, "Reload", btnFont, isHovered, true);
                    break;
                case ActionKind.AddressBox:
                    DrawAddressBar(compositor, control.Rect, btnFont);
                    break;
                case ActionKind.GoAddress:
                    DrawToolbarButton(compositor, control.Rect, "Go", btnFont, isHovered, true, AccentArgb);
                    break;
                case ActionKind.CycleSort:
                    DrawToolbarButton(compositor, control.Rect, $"Sort: {_sortMode}", btnFont, isHovered, !isRoot);
                    break;
                case ActionKind.ToggleView:
                    DrawToolbarButton(compositor, control.Rect, _isGridMode ? "View: Grid" : "View: List", btnFont, isHovered, !isRoot);
                    break;
                case ActionKind.OpenSelected:
                    DrawToolbarButton(compositor, control.Rect, "Open", btnFont, isHovered, _selectedIndex >= 0 && _selectedIndex < _items.Count);
                    break;
                case ActionKind.ScrollPrev:
                    DrawToolbarButton(compositor, control.Rect, "Prev", btnFont, isHovered, _scrollRowOffset > 0);
                    break;
                case ActionKind.ScrollNext:
                    DrawToolbarButton(compositor, control.Rect, "Next", btnFont, isHovered, CanScrollNext());
                    break;
                case ActionKind.SidebarThisPc:
                    DrawSidebarItem(compositor, control.Rect, "This PC", btnFont, isRoot, isHovered, DriveIconArgb);
                    break;
                case ActionKind.SidebarDrive:
                    if (control.Index >= 0 && control.Index < _sidebarDrives.Count) {
                        string drv = _sidebarDrives[control.Index];
                        bool active = _currentPath.StartsWith(drv, StringComparison.OrdinalIgnoreCase);
                        string label = _volumes.IsDriveReadOnly(drv) ? $"{drv} (RO)" : drv;
                        DrawSidebarItem(compositor, control.Rect, label, btnFont, active, isHovered, DriveIconArgb);
                    }
                    break;
                case ActionKind.ItemTile:
                    if (control.Index >= 0 && control.Index < _items.Count) {
                        RenderExplorerItem(compositor, control.Rect, _items[control.Index], control.Index == _selectedIndex, isHovered);
                    }
                    break;
            }
        }
    }

    private void RenderExplorerItem(
        ICompositor compositor,
        UiRect rect,
        ExplorerEntry entry,
        bool isSelected,
        bool isHovered
    ) {
        if (entry.IsDrive) {
            uint fill = isSelected ? SelectedSurfaceArgb : isHovered ? HoverSurfaceArgb : TileSurfaceArgb;
            compositor.FillRect(rect, fill);
            compositor.DrawRectOutline(rect, isSelected ? AccentArgb : BorderArgb, 1);

            int iconSize = compositor.Scale(28);
            int iconPad = compositor.Scale(14);
            DrawDriveIcon(compositor, new UiRect(rect.X + iconPad, rect.Y + (rect.Height - iconSize) / 2, iconSize, iconSize));

            int textX = rect.X + iconPad + iconSize + compositor.Scale(12);
            int textW = Math.Max(20, rect.Right - textX - compositor.Scale(12));
            int nameFont = compositor.ScaleFont(14);
            int subFont = compositor.ScaleFont(12);

            compositor.DrawText(ClipText(compositor, entry.Name, nameFont, textW), textX, rect.Y + compositor.Scale(10), nameFont, TextPrimaryArgb);

            int barY = rect.Y + compositor.Scale(34);
            int barH = Math.Max(6, compositor.Scale(8));
            UiRect trackRect = new(textX, barY, textW, barH);
            compositor.FillRect(trackRect, ProgressTrackArgb);

            if (entry.IsScanningSpace) {
                string scanLabel = entry.TotalBytes > 0
                    ? $"Scanning space ({FormatBytes((long)entry.TotalBytes)} total)..."
                    : "Scanning capacity...";
                compositor.DrawText(ClipText(compositor, scanLabel, subFont, textW), textX, barY + barH + compositor.Scale(4), subFont, TextSecondaryArgb);
            } else if (entry.TotalBytes > 0) {
                ulong usedBytes = entry.TotalBytes >= entry.FreeBytes ? entry.TotalBytes - entry.FreeBytes : 0;
                int pct = (int)Math.Clamp((usedBytes * 100UL) / entry.TotalBytes, 0UL, 100UL);
                int fillW = (int)((long)trackRect.Width * pct / 100L);
                if (fillW > 0) {
                    compositor.FillRect(new UiRect(trackRect.X, trackRect.Y, fillW, trackRect.Height), pct >= 85 ? WarningBarArgb : AccentArgb);
                }
                string usageText = $"{FormatBytes((long)usedBytes)} used of {FormatBytes((long)entry.TotalBytes)}";
                compositor.DrawText(ClipText(compositor, usageText, subFont, textW), textX, barY + barH + compositor.Scale(4), subFont, TextSecondaryArgb);
            } else {
                compositor.DrawText("Mounted volume", textX, barY + barH + compositor.Scale(4), subFont, TextSecondaryArgb);
            }
            return;
        }

        if (_isGridMode) {
            uint fill = isSelected ? SelectedSurfaceArgb : isHovered ? HoverSurfaceArgb : MainBackgroundArgb;
            compositor.FillRect(rect, fill);
            if (isSelected || isHovered) {
                compositor.DrawRectOutline(rect, isSelected ? AccentArgb : BorderArgb, 1);
            }

            int iconSize = compositor.Scale(34);
            UiRect iconRect = new(rect.X + (rect.Width - iconSize) / 2, rect.Y + compositor.Scale(10), iconSize, iconSize);
            if (entry.IsDirectory) {
                DrawFolderIcon(compositor, iconRect);
            } else {
                DrawFileIcon(compositor, iconRect);
            }

            int font = compositor.ScaleFont(12);
            string label = ClipText(compositor, entry.Name, font, Math.Max(16, rect.Width - compositor.Scale(8)));
            int lw = compositor.MeasureTextWidth(label, font);
            compositor.DrawText(label, rect.X + Math.Max(4, (rect.Width - lw) / 2), iconRect.Bottom + compositor.Scale(10), font, TextPrimaryArgb);
            return;
        }

        // List detail row
        if (isSelected || isHovered) {
            compositor.FillRect(rect, isSelected ? SelectedSurfaceArgb : HoverSurfaceArgb);
        }

        int rowFont = compositor.ScaleFont(13);
        int textH = compositor.MeasureTextHeight(rowFont);
        int textY = rect.Y + Math.Max(0, (rect.Height - textH) / 2);
        int iconS = Math.Max(12, compositor.Scale(16));
        UiRect rowIconRect = new(rect.X + compositor.Scale(8), rect.Y + Math.Max(0, (rect.Height - iconS) / 2), iconS, iconS);
        if (entry.IsDirectory) {
            DrawFolderIcon(compositor, rowIconRect);
        } else {
            DrawFileIcon(compositor, rowIconRect);
        }

        GetDetailColumnPositions(rect, compositor, out int nameX, out int typeX, out int sizeX);
        int nameMaxW = Math.Max(20, typeX - nameX - compositor.Scale(8));
        compositor.DrawText(ClipText(compositor, entry.Name, rowFont, nameMaxW), nameX, textY, rowFont, TextPrimaryArgb);

        string typeLabel = entry.IsDirectory ? "Folder" : GetFileTypeLabel(entry.Name);
        int typeMaxW = Math.Max(20, sizeX - typeX - compositor.Scale(8));
        compositor.DrawText(ClipText(compositor, typeLabel, rowFont, typeMaxW), typeX, textY, rowFont, isSelected ? TextPrimaryArgb : TextSecondaryArgb);

        if (!entry.IsDirectory) {
            string sizeLabel = FormatBytes(entry.SizeBytes);
            compositor.DrawText(sizeLabel, sizeX, textY, rowFont, isSelected ? TextPrimaryArgb : TextSecondaryArgb);
        }
    }

    private void RenderStatusBar(ICompositor compositor, UiRect statusRect) {
        compositor.FillRect(statusRect, ToolbarSurfaceArgb);
        compositor.FillRect(new UiRect(statusRect.X, statusRect.Y, statusRect.Width, 1), DividerArgb);

        int font = compositor.ScaleFont(12);
        int pad = compositor.Scale(12);
        int y = statusRect.Y + Math.Max(0, (statusRect.Height - compositor.MeasureTextHeight(font)) / 2);
        string text = ClipText(compositor, _statusText, font, Math.Max(20, statusRect.Width - pad * 2));
        compositor.DrawText(text, statusRect.X + pad, y, font, TextSecondaryArgb);
    }

    private void DrawAddressBar(ICompositor compositor, UiRect rect, int fontSize) {
        compositor.FillRect(rect, InputBgArgb);
        compositor.DrawRectOutline(rect, _addressBarFocused ? AccentArgb : BorderArgb, 1);
        int pad = compositor.Scale(8);
        int textY = rect.Y + Math.Max(0, (rect.Height - compositor.MeasureTextHeight(fontSize)) / 2);
        string display = _addressBarFocused ? $"{_addressText}_" : _addressText;
        compositor.DrawText(ClipText(compositor, display, fontSize, Math.Max(16, rect.Width - pad * 2)), rect.X + pad, textY, fontSize, TextPrimaryArgb);
    }

    private static void DrawToolbarButton(
        ICompositor compositor,
        UiRect rect,
        string label,
        int fontSize,
        bool isHovered,
        bool isEnabled,
        uint? overrideFill = null
    ) {
        uint fill = overrideFill ?? (isHovered && isEnabled ? ControlHoverArgb : ControlSurfaceArgb);
        compositor.FillRect(rect, fill);
        compositor.DrawRectOutline(rect, isHovered && isEnabled ? AccentArgb : BorderArgb, 1);
        int tw = compositor.MeasureTextWidth(label, fontSize);
        int th = compositor.MeasureTextHeight(fontSize);
        compositor.DrawText(
            label,
            rect.X + Math.Max(4, (rect.Width - tw) / 2),
            rect.Y + Math.Max(0, (rect.Height - th) / 2),
            fontSize,
            isEnabled ? TextPrimaryArgb : TextMutedArgb
        );
    }

    private static void DrawSidebarItem(
        ICompositor compositor,
        UiRect rect,
        string label,
        int fontSize,
        bool isSelected,
        bool isHovered,
        uint dotArgb
    ) {
        if (isSelected || isHovered) {
            compositor.FillRect(rect, isSelected ? SelectedSurfaceArgb : HoverSurfaceArgb);
        }

        int dotSize = Math.Max(8, compositor.Scale(10));
        compositor.FillRect(new UiRect(rect.X + compositor.Scale(8), rect.Y + (rect.Height - dotSize) / 2, dotSize, dotSize), dotArgb);
        int textX = rect.X + compositor.Scale(24);
        int textY = rect.Y + Math.Max(0, (rect.Height - compositor.MeasureTextHeight(fontSize)) / 2);
        compositor.DrawText(ClipText(compositor, label, fontSize, Math.Max(16, rect.Right - textX - 4)), textX, textY, fontSize, TextPrimaryArgb);
    }

    private static void DrawFolderIcon(ICompositor compositor, UiRect rect) {
        int tabW = Math.Max(6, rect.Width * 2 / 5);
        int tabH = Math.Max(3, rect.Height / 5);
        compositor.FillRect(new UiRect(rect.X, rect.Y + tabH / 2, tabW, tabH), FolderIconArgb);
        compositor.FillRect(new UiRect(rect.X, rect.Y + tabH, rect.Width, Math.Max(4, rect.Height - tabH)), FolderIconArgb);
    }

    private static void DrawFileIcon(ICompositor compositor, UiRect rect) {
        int inset = Math.Max(2, rect.Width / 6);
        UiRect page = new(rect.X + inset, rect.Y, Math.Max(4, rect.Width - inset * 2), rect.Height);
        compositor.FillRect(page, FileIconArgb);
        compositor.DrawRectOutline(page, MainBackgroundArgb, 1);
    }

    private static void DrawDriveIcon(ICompositor compositor, UiRect rect) {
        int h = Math.Max(8, rect.Height * 2 / 3);
        UiRect body = new(rect.X, rect.Y + (rect.Height - h) / 2, rect.Width, h);
        compositor.FillRect(body, ControlSurfaceArgb);
        compositor.DrawRectOutline(body, DriveIconArgb, 1);
        int led = Math.Max(3, rect.Width / 6);
        compositor.FillRect(new UiRect(body.Right - led * 2, body.Y + (body.Height - led) / 2, led, led), DriveIconArgb);
    }

    private static void GetDetailColumnPositions(UiRect rowRect, ICompositor compositor, out int nameX, out int typeX, out int sizeX) {
        nameX = rowRect.X + compositor.Scale(34);
        sizeX = Math.Max(nameX + compositor.Scale(140), rowRect.Right - compositor.Scale(96));
        typeX = Math.Max(nameX + compositor.Scale(90), sizeX - compositor.Scale(120));
    }

    /* :: :: Rendering Helpers :: END :: */
    // //
    /* :: :: Layout & Interaction Helpers :: START :: */

    private void RebuildControls(ICompositor? compositor = null) {
        _controls.Clear();
        _controlsDirty = false;
        if (_clientBounds.Width <= 0 || _clientBounds.Height <= 0) {
            return;
        }

        int scale = compositor?.ScalePercent ?? _lastScalePercent;
        int s(int px) => Math.Max(1, (px * scale + 50) / 100);

        int pad = s(8);
        int topBarH = s(38);
        int subBarH = s(34);
        int statusH = s(26);
        UiRect topBar = new(_clientBounds.X + pad, _clientBounds.Y + pad, Math.Max(1, _clientBounds.Width - pad * 2), topBarH);
        UiRect subBar = new(_clientBounds.X + pad, topBar.Bottom + pad / 2, Math.Max(1, _clientBounds.Width - pad * 2), subBarH);

        int navBtnW = s(32);
        int navGap = s(4);
        int btnY = topBar.Y + s(4);
        int btnH = Math.Max(16, topBarH - s(8));
        int x = topBar.X + s(4);

        _controls.Add(new UiControl(new UiRect(x, btnY, navBtnW, btnH), ActionKind.Back, 0));
        x += navBtnW + navGap;
        _controls.Add(new UiControl(new UiRect(x, btnY, navBtnW, btnH), ActionKind.Forward, 0));
        x += navBtnW + navGap;
        _controls.Add(new UiControl(new UiRect(x, btnY, navBtnW, btnH), ActionKind.Up, 0));
        x += navBtnW + navGap;

        int reloadW = s(64);
        _controls.Add(new UiControl(new UiRect(x, btnY, reloadW, btnH), ActionKind.Refresh, 0));
        x += reloadW + navGap * 2;

        int goW = s(44);
        int addrW = Math.Max(60, topBar.Right - s(4) - goW - navGap - x);
        _controls.Add(new UiControl(new UiRect(x, btnY, addrW, btnH), ActionKind.AddressBox, 0));
        _controls.Add(new UiControl(new UiRect(x + addrW + navGap, btnY, goW, btnH), ActionKind.GoAddress, 0));

        // Secondary toolbar
        int subY = subBar.Y + s(4);
        int subBtnH = Math.Max(16, subBarH - s(8));
        int sx = subBar.X + s(4);
        int sortW = s(96);
        int viewW = s(96);
        int openW = s(72);
        _controls.Add(new UiControl(new UiRect(sx, subY, sortW, subBtnH), ActionKind.CycleSort, 0));
        sx += sortW + navGap;
        _controls.Add(new UiControl(new UiRect(sx, subY, viewW, subBtnH), ActionKind.ToggleView, 0));
        sx += viewW + navGap;
        _controls.Add(new UiControl(new UiRect(sx, subY, openW, subBtnH), ActionKind.OpenSelected, 0));

        int pageBtnW = s(58);
        _controls.Add(new UiControl(new UiRect(subBar.Right - s(4) - pageBtnW * 2 - navGap, subY, pageBtnW, subBtnH), ActionKind.ScrollPrev, 0));
        _controls.Add(new UiControl(new UiRect(subBar.Right - s(4) - pageBtnW, subY, pageBtnW, subBtnH), ActionKind.ScrollNext, 0));

        // Sidebar Locations
        int bodyY = subBar.Bottom + pad / 2;
        int bodyH = Math.Max(1, _clientBounds.Bottom - statusH - bodyY);
        int sidebarW = Math.Min(s(196), Math.Max(s(120), _clientBounds.Width / 4));
        int sideItemX = _clientBounds.X + s(6);
        int sideItemW = Math.Max(40, sidebarW - s(12));
        int sideItemH = s(30);
        int sideY = bodyY + s(32);

        _controls.Add(new UiControl(new UiRect(sideItemX, sideY, sideItemW, sideItemH), ActionKind.SidebarThisPc, 0));
        sideY += sideItemH + s(6);
        for (int i = 0; i < _sidebarDrives.Count; i++) {
            if (sideY + sideItemH > bodyY + bodyH - 4) {
                break;
            }
            _controls.Add(new UiControl(new UiRect(sideItemX, sideY, sideItemW, sideItemH), ActionKind.SidebarDrive, i));
            sideY += sideItemH + s(2);
        }

        // Content Items
        int contentX = _clientBounds.X + sidebarW;
        int contentW = Math.Max(1, _clientBounds.Width - sidebarW);
        bool isRoot = _currentPath.Length == 0;
        int itemsTop = isRoot || _isGridMode ? bodyY + s(8) : bodyY + s(32);
        int itemsBottom = bodyY + bodyH - s(4);
        int availH = Math.Max(1, itemsBottom - itemsTop);

        if (isRoot) {
            int tileW = s(300);
            int tileH = s(70);
            int gap = s(10);
            int innerW = Math.Max(tileW, contentW - s(16));
            _gridColumns = Math.Max(1, (innerW + gap) / (tileW + gap));
            _visibleRows = Math.Max(1, availH / (tileH + gap));
            BuildGridItemControls(contentX + s(8), itemsTop, tileW, tileH, gap);
        } else if (_isGridMode) {
            int tileW = s(104);
            int tileH = s(98);
            int gap = s(8);
            int innerW = Math.Max(tileW, contentW - s(16));
            _gridColumns = Math.Max(1, (innerW + gap) / (tileW + gap));
            _visibleRows = Math.Max(1, availH / (tileH + gap));
            BuildGridItemControls(contentX + s(8), itemsTop, tileW, tileH, gap);
        } else {
            _gridColumns = 1;
            int rowH = s(28);
            int gap = s(2);
            _visibleRows = Math.Max(1, availH / (rowH + gap));
            int startIndex = _scrollRowOffset;
            for (int r = 0; r < _visibleRows && startIndex + r < _items.Count; r++) {
                _controls.Add(new UiControl(
                    new UiRect(contentX + s(4), itemsTop + r * (rowH + gap), Math.Max(40, contentW - s(8)), rowH),
                    ActionKind.ItemTile,
                    startIndex + r
                ));
            }
        }
    }

    private void BuildGridItemControls(int startX, int startY, int tileW, int tileH, int gap) {
        int startIndex = _scrollRowOffset * _gridColumns;
        int maxVisible = _visibleRows * _gridColumns;
        for (int i = 0; i < maxVisible && startIndex + i < _items.Count; i++) {
            int row = i / _gridColumns;
            int col = i % _gridColumns;
            _controls.Add(new UiControl(
                new UiRect(startX + col * (tileW + gap), startY + row * (tileH + gap), tileW, tileH),
                ActionKind.ItemTile,
                startIndex + i
            ));
        }
    }

    private int FindControlIndex(int mouseX, int mouseY) {
        for (int index = 0; index < _controls.Count; index++) {
            if (_controls[index].Rect.Contains(mouseX, mouseY)) {
                return index;
            }
        }
        return -1;
    }

    private void ExecuteControl(UiControl control, DateTime localNow) {
        if (control.Kind != ActionKind.AddressBox) {
            _addressBarFocused = false;
        }

        switch (control.Kind) {
            case ActionKind.Back:
                GoBack();
                break;
            case ActionKind.Forward:
                GoForward();
                break;
            case ActionKind.Up:
                NavigateUp();
                break;
            case ActionKind.Refresh:
                Refresh();
                break;
            case ActionKind.AddressBox:
                _addressBarFocused = true;
                _addressText = _currentPath;
                _host?.Invalidate();
                break;
            case ActionKind.GoAddress:
                NavigateTo(_addressText);
                break;
            case ActionKind.CycleSort:
                CycleSortMode();
                break;
            case ActionKind.ToggleView:
                SetViewMode(!_isGridMode);
                break;
            case ActionKind.OpenSelected:
                OpenItemAt(_selectedIndex);
                break;
            case ActionKind.ScrollPrev:
                ScrollBy(-1);
                break;
            case ActionKind.ScrollNext:
                ScrollBy(1);
                break;
            case ActionKind.SidebarThisPc:
                NavigateTo(string.Empty);
                break;
            case ActionKind.SidebarDrive:
                if (control.Index >= 0 && control.Index < _sidebarDrives.Count) {
                    NavigateTo(_sidebarDrives[control.Index]);
                }
                break;
            case ActionKind.ItemTile:
                HandleItemClick(control.Index, localNow);
                break;
        }
    }

    private void HandleItemClick(int index, DateTime localNow) {
        if (index < 0 || index >= _items.Count) {
            return;
        }

        bool isDoubleClick = _lastClickedItemIndex == index
            && (localNow - _lastClickTime).TotalMilliseconds <= 600;

        _selectedIndex = index;
        _lastClickedItemIndex = index;
        _lastClickTime = localNow;

        if (isDoubleClick) {
            _lastClickedItemIndex = -1;
            OpenItemAt(index);
            return;
        }

        ExplorerEntry selected = _items[index];
        _statusText = selected.IsDirectory
            ? $"{selected.Name}  (Folder)"
            : $"{selected.Name}  ({FormatBytes(selected.SizeBytes)})  — double-click or Open to inspect";
        _host?.Invalidate();
    }

    private void HandleKeyboard(IReadOnlyList<UiKeyPress> keys, DateTime localNow) {
        for (int index = 0; index < keys.Count; index++) {
            UiKeyPress key = keys[index];
            if (_addressBarFocused) {
                if (key.Key == ConsoleKey.Enter) {
                    NavigateTo(_addressText);
                } else if (key.Key == ConsoleKey.Escape) {
                    _addressBarFocused = false;
                    _addressText = _currentPath.Length == 0 ? "This PC" : _currentPath;
                    _host?.Invalidate();
                } else if (key.Key == ConsoleKey.Backspace && _addressText.Length > 0) {
                    _addressText = _addressText.Substring(0, _addressText.Length - 1);
                    _host?.Invalidate();
                } else if (key.KeyChar >= ' ' && key.KeyChar <= '~' && _addressText.Length < MaxAddressLength) {
                    _addressText += key.KeyChar;
                    _host?.Invalidate();
                }
                continue;
            }

            if (key.Key == ConsoleKey.Backspace) {
                NavigateUp();
            } else if (key.Key == ConsoleKey.Enter && _selectedIndex >= 0) {
                OpenItemAt(_selectedIndex);
            } else if (key.Key == ConsoleKey.UpArrow && _items.Count > 0) {
                _selectedIndex = Math.Max(0, _selectedIndex <= 0 ? 0 : _selectedIndex - 1);
                EnsureSelectionVisible();
                _host?.Invalidate();
            } else if (key.Key == ConsoleKey.DownArrow && _items.Count > 0) {
                _selectedIndex = Math.Min(_items.Count - 1, _selectedIndex < 0 ? 0 : _selectedIndex + 1);
                EnsureSelectionVisible();
                _host?.Invalidate();
            }
        }
    }

    private void ScrollBy(int deltaRows) {
        int totalRows = (_items.Count + _gridColumns - 1) / Math.Max(1, _gridColumns);
        int maxOffset = Math.Max(0, totalRows - _visibleRows);
        int next = Math.Clamp(_scrollRowOffset + deltaRows, 0, maxOffset);
        if (next != _scrollRowOffset) {
            _scrollRowOffset = next;
            _controlsDirty = true;
            _host?.Invalidate();
        }
    }

    private bool CanScrollNext() {
        int totalRows = (_items.Count + _gridColumns - 1) / Math.Max(1, _gridColumns);
        return _scrollRowOffset + _visibleRows < totalRows;
    }

    private void EnsureSelectionVisible() {
        if (_selectedIndex < 0) {
            return;
        }
        int row = _selectedIndex / Math.Max(1, _gridColumns);
        if (row < _scrollRowOffset) {
            _scrollRowOffset = row;
            _controlsDirty = true;
        } else if (row >= _scrollRowOffset + _visibleRows) {
            _scrollRowOffset = Math.Max(0, row - _visibleRows + 1);
            _controlsDirty = true;
        }
    }

    private static string NormalizePath(string rawPath) {
        if (string.IsNullOrWhiteSpace(rawPath)
            || string.Equals(rawPath.Trim(), "This PC", StringComparison.OrdinalIgnoreCase)) {
            return string.Empty;
        }

        string normalized = rawPath.Trim().Replace('/', '\\');
        if (normalized.Length == 2 && normalized[1] == ':') {
            return char.ToUpperInvariant(normalized[0]) + ":\\";
        }
        if (normalized.Length >= 3 && normalized[1] == ':') {
            normalized = char.ToUpperInvariant(normalized[0]) + normalized.Substring(1);
        }
        return normalized.Length == 3 && normalized.EndsWith(":\\", StringComparison.Ordinal)
            ? normalized
            : normalized.TrimEnd('\\');
    }

    private static string EnsureTrailingSlash(string path) {
        return path.EndsWith("\\", StringComparison.Ordinal) ? path : path + "\\";
    }

    private static string ExtractLeafName(string fullPath) {
        string trimmed = fullPath.TrimEnd('\\', '/');
        int idx = trimmed.LastIndexOfAny(new[] { '\\', '/' });
        return idx >= 0 && idx + 1 < trimmed.Length ? trimmed.Substring(idx + 1) : trimmed;
    }

    private static string ExtractExtension(string fileName) {
        int idx = fileName.LastIndexOf('.');
        return idx >= 0 ? fileName.Substring(idx) : string.Empty;
    }

    private static string GetFileTypeLabel(string fileName) {
        string ext = ExtractExtension(fileName);
        return ext.Length > 1 ? $"{ext.Substring(1).ToUpperInvariant()} File" : "File";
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
        if (compositor.MeasureTextWidth(text, fontSize) <= maxWidth) {
            return text;
        }

        int len = text.Length;
        while (len > 1 && compositor.MeasureTextWidth(text.Substring(0, len) + "...", fontSize) > maxWidth) {
            len--;
        }
        return len > 1 ? text.Substring(0, len) + "..." : text.Substring(0, 1);
    }

    /* :: :: Layout & Interaction Helpers :: END :: */
}
