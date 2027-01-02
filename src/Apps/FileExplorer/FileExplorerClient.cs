#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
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
    bool IsScanningSpace = false,
    DriveSpaceState SpaceState = DriveSpaceState.Unknown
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
    private const uint DangerAccentArgb = 0xFFC42B1Cu;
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
    private const int MaxPromptLength = 128;
    private const int MaxPreviewBytes = 65536;
    private const int MaxPreviewLines = 400;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private enum PromptMode {
        None = 0,
        NewFolder = 1,
        RenameFile = 2,
        ConfirmDelete = 3,
    }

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
        NewFolder,
        RenameSelected,
        DeleteSelected,
        ScrollPrev,
        ScrollNext,
        PromptInputBox,
        PromptConfirm,
        PromptCancel,
        PreviewScrollUp,
        PreviewScrollDown,
        PreviewClose,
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
    private readonly IClipboardService? _clipboard;
    private readonly IContextMenuService? _contextMenu;
    private readonly IProcessManager? _processManager;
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
    private readonly TextEditState _addressEdit = new(MaxAddressLength, initialText: "This PC");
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
    private PromptMode _promptMode = PromptMode.None;
    private readonly TextEditState _promptEdit = new(MaxPromptLength);
    private string _promptTargetPath = string.Empty;
    private string _promptTargetName = string.Empty;
    private bool _promptTargetIsDirectory;

    private bool _previewOpen;
    private string _previewTitle = string.Empty;
    private readonly List<string> _previewLines = new();
    private int _previewScrollOffset;
    private int _previewVisibleLines = 1;

    private int _gridColumns = 1;
    private int _visibleRows = 1;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public FileExplorerClient(
        ISystemVolumeService volumes,
        IFileSystemService fileSystem,
        IExecutableDispatcher? executableDispatcher = null,
        IKernelLog? log = null,
        IClipboardService? clipboard = null,
        IContextMenuService? contextMenu = null,
        IProcessManager? processManager = null
    ) {
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _executableDispatcher = executableDispatcher;
        _log = log;
        _clipboard = clipboard;
        _contextMenu = contextMenu;
        _processManager = processManager;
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
    public bool IsPreviewOpen => _previewOpen;
    public string PreviewTitle => _previewTitle;
    public IReadOnlyList<string> PreviewLines => _previewLines;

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
            if (_previewOpen) {
                ScrollPreview(input.ScrollDelta > 0 ? -3 : 3);
            } else {
                ScrollBy(input.ScrollDelta > 0 ? -1 : 1);
            }
        }

        if (input.LeftJustPressed) {
            if (nextHover >= 0 && nextHover < _controls.Count) {
                ExecuteControl(_controls[nextHover], localNow);
            } else {
                _addressBarFocused = false;
                _host?.Invalidate();
            }
        }

        if (input.RightJustPressed && _contextMenu is not null && !_previewOpen && _clientBounds.Contains(input.MouseX, input.MouseY)) {
            ShowExplorerContextMenu(input.MouseX, input.MouseY, nextHover);
            return;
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
        int promptH = _promptMode != PromptMode.None ? compositor.Scale(34) : 0;
        int statusH = compositor.Scale(26);
        int sidebarW = Math.Min(compositor.Scale(196), Math.Max(compositor.Scale(120), clientBounds.Width / 4));

        UiRect topBarRect = new(clientBounds.X + pad, clientBounds.Y + pad, Math.Max(1, clientBounds.Width - pad * 2), topBarH);
        UiRect subBarRect = new(clientBounds.X + pad, topBarRect.Bottom + pad / 2, Math.Max(1, clientBounds.Width - pad * 2), subBarH);
        int bodyTop = subBarRect.Bottom + pad / 2;
        if (promptH > 0) {
            UiRect promptRect = new(clientBounds.X + pad, bodyTop, Math.Max(1, clientBounds.Width - pad * 2), promptH);
            compositor.FillRect(promptRect, ToolbarSurfaceArgb);
            compositor.DrawRectOutline(promptRect, AccentArgb, 1);
            bodyTop = promptRect.Bottom + pad / 2;
        }

        UiRect bodyRect = new(clientBounds.X, bodyTop, clientBounds.Width, Math.Max(1, clientBounds.Bottom - statusH - bodyTop));
        UiRect sidebarRect = new(bodyRect.X, bodyRect.Y, sidebarW, bodyRect.Height);
        UiRect contentRect = new(sidebarRect.Right, bodyRect.Y, Math.Max(1, bodyRect.Width - sidebarW), bodyRect.Height);
        UiRect statusRect = new(clientBounds.X, clientBounds.Bottom - statusH, clientBounds.Width, statusH);

        compositor.FillRect(topBarRect, ToolbarSurfaceArgb);
        compositor.FillRect(subBarRect, ToolbarSurfaceArgb);
        compositor.FillRect(sidebarRect, SidebarBackgroundArgb);
        compositor.FillRect(new UiRect(sidebarRect.Right - 1, sidebarRect.Y, 1, sidebarRect.Height), DividerArgb);

        RenderControls(compositor, sidebarRect, contentRect, clientBounds);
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

    public void ClosePreview() {
        if (!_previewOpen) {
            return;
        }

        _previewOpen = false;
        _previewTitle = string.Empty;
        _previewLines.Clear();
        _previewScrollOffset = 0;
        _controlsDirty = true;
        _host?.Invalidate();
    }

    public bool CreateFolder(string folderName) {
        if (_currentPath.Length == 0) {
            _statusText = "Select a drive first before creating a folder.";
            _host?.Invalidate();
            return false;
        }

        if (_volumes.IsDriveReadOnly(_currentPath)) {
            _statusText = "Cannot create a folder on a read-only drive.";
            _host?.Invalidate();
            return false;
        }

        string trimmed = folderName.Trim();
        if (!IsValidEntryName(trimmed)) {
            _statusText = "Invalid folder name.";
            _host?.Invalidate();
            return false;
        }

        string targetPath = CombineChildPath(_currentPath, trimmed);
        if (ProtectedSystemPaths.IsProtectedSystemFile(targetPath)) {
            _statusText = ProtectedSystemPaths.GetProtectionReason(targetPath);
            _host?.Invalidate();
            return false;
        }
        try {
            if (_fileSystem.DirectoryExists(targetPath) || _fileSystem.FileExists(targetPath)) {
                _statusText = $"An item named '{trimmed}' already exists.";
                _host?.Invalidate();
                return false;
            }

            _fileSystem.EnsureDirectory(targetPath);
            CancelPrompt();
            ReloadCurrentLocation();
            SelectItemByName(trimmed);
            _statusText = $"Created folder '{trimmed}'.";
            _host?.Invalidate();
            return true;
        } catch (IOException ex) {
            _log?.Warning("FileExplorer", $"CreateFolder failed for '{targetPath}': {ex.Message}");
            _statusText = $"Create folder failed: {ex.Message}";
        } catch (UnauthorizedAccessException ex) {
            _log?.Warning("FileExplorer", $"CreateFolder denied for '{targetPath}': {ex.Message}");
            _statusText = $"Access denied: {ex.Message}";
        } catch (ArgumentException ex) {
            _log?.Warning("FileExplorer", $"CreateFolder invalid path '{targetPath}': {ex.Message}");
            _statusText = $"Invalid path: {ex.Message}";
        } catch (NotSupportedException ex) {
            _log?.Warning("FileExplorer", $"CreateFolder unsupported '{targetPath}': {ex.Message}");
            _statusText = $"Unsupported operation: {ex.Message}";
        }

        _host?.Invalidate();
        return false;
    }

    public bool RenameSelectedFile(string newName) {
        if (_currentPath.Length == 0) {
            _statusText = "Cannot rename a drive on This PC.";
            _host?.Invalidate();
            return false;
        }

        if (_volumes.IsDriveReadOnly(_currentPath)) {
            _statusText = "Cannot rename items on a read-only drive.";
            _host?.Invalidate();
            return false;
        }

        if (_selectedIndex < 0 || _selectedIndex >= _items.Count) {
            _statusText = "Select a file to rename.";
            _host?.Invalidate();
            return false;
        }

        ExplorerEntry selected = _items[_selectedIndex];
        if (selected.IsDrive || selected.IsDirectory) {
            _statusText = "Directory rename is not supported yet.";
            _host?.Invalidate();
            return false;
        }
        if (ProtectedSystemPaths.IsProtectedSystemFile(selected.FullPath)) {
            _statusText = ProtectedSystemPaths.GetProtectionReason(selected.FullPath);
            _host?.Invalidate();
            return false;
        }

        string trimmed = newName.Trim();
        if (!IsValidEntryName(trimmed)) {
            _statusText = "Invalid file name.";
            _host?.Invalidate();
            return false;
        }

        if (string.Equals(selected.Name, trimmed, StringComparison.OrdinalIgnoreCase)) {
            CancelPrompt();
            return true;
        }

        string destinationPath = CombineChildPath(_currentPath, trimmed);
        if (ProtectedSystemPaths.IsProtectedSystemFile(destinationPath)) {
            _statusText = ProtectedSystemPaths.GetProtectionReason(destinationPath);
            _host?.Invalidate();
            return false;
        }
        try {
            if (_fileSystem.FileExists(destinationPath) || _fileSystem.DirectoryExists(destinationPath)) {
                _statusText = $"An item named '{trimmed}' already exists.";
                _host?.Invalidate();
                return false;
            }

            _fileSystem.MoveFile(selected.FullPath, destinationPath, overwrite: false);
            CancelPrompt();
            ReloadCurrentLocation();
            SelectItemByName(trimmed);
            _statusText = $"Renamed '{selected.Name}' to '{trimmed}'.";
            _host?.Invalidate();
            return true;
        } catch (IOException ex) {
            _log?.Warning("FileExplorer", $"Rename failed '{selected.FullPath}' -> '{destinationPath}': {ex.Message}");
            _statusText = $"Rename failed: {ex.Message}";
        } catch (UnauthorizedAccessException ex) {
            _log?.Warning("FileExplorer", $"Rename denied '{selected.FullPath}': {ex.Message}");
            _statusText = $"Access denied: {ex.Message}";
        } catch (ArgumentException ex) {
            _log?.Warning("FileExplorer", $"Rename invalid path '{destinationPath}': {ex.Message}");
            _statusText = $"Invalid name: {ex.Message}";
        } catch (NotSupportedException ex) {
            _log?.Warning("FileExplorer", $"Rename unsupported '{destinationPath}': {ex.Message}");
            _statusText = $"Unsupported operation: {ex.Message}";
        }

        _host?.Invalidate();
        return false;
    }

    public bool DeleteSelectedItem() {
        if (_currentPath.Length == 0) {
            _statusText = "Cannot delete a drive on This PC.";
            _host?.Invalidate();
            return false;
        }

        if (_volumes.IsDriveReadOnly(_currentPath)) {
            _statusText = "Cannot delete items on a read-only drive.";
            _host?.Invalidate();
            return false;
        }

        if (_selectedIndex < 0 || _selectedIndex >= _items.Count) {
            _statusText = "Select an item to delete.";
            _host?.Invalidate();
            return false;
        }

        ExplorerEntry selected = _items[_selectedIndex];
        if (selected.IsDrive) {
            _statusText = "Cannot delete a mounted drive.";
            _host?.Invalidate();
            return false;
        }
        if (ProtectedSystemPaths.IsProtectedSystemFile(selected.FullPath)) {
            _statusText = ProtectedSystemPaths.GetProtectionReason(selected.FullPath);
            _host?.Invalidate();
            return false;
        }

        try {
            if (selected.IsDirectory) {
                _fileSystem.DeleteDirectory(selected.FullPath, recursive: true);
            } else {
                _fileSystem.DeleteFile(selected.FullPath);
            }

            if (_previewOpen) {
                ClosePreview();
            }

            CancelPrompt();
            _selectedIndex = -1;
            ReloadCurrentLocation();
            _statusText = $"Deleted '{selected.Name}'.";
            _host?.Invalidate();
            return true;
        } catch (IOException ex) {
            _log?.Warning("FileExplorer", $"Delete failed '{selected.FullPath}': {ex.Message}");
            _statusText = $"Delete failed: {ex.Message}";
        } catch (UnauthorizedAccessException ex) {
            _log?.Warning("FileExplorer", $"Delete denied '{selected.FullPath}': {ex.Message}");
            _statusText = $"Access denied: {ex.Message}";
        } catch (ArgumentException ex) {
            _log?.Warning("FileExplorer", $"Delete invalid path '{selected.FullPath}': {ex.Message}");
            _statusText = $"Invalid path: {ex.Message}";
        } catch (NotSupportedException ex) {
            _log?.Warning("FileExplorer", $"Delete unsupported '{selected.FullPath}': {ex.Message}");
            _statusText = $"Unsupported operation: {ex.Message}";
        }

        _host?.Invalidate();
        return false;
    }

    /* :: :: Navigation & Operations :: END :: */
    // //
    /* :: :: Data Loading & Sorting :: START :: */

    public bool CopySelectedToClipboard(bool isCut) {
        if (_clipboard is null || _currentPath.Length == 0 || _selectedIndex < 0 || _selectedIndex >= _items.Count) {
            return false;
        }

        ExplorerEntry selected = _items[_selectedIndex];
        if (selected.IsDrive || selected.IsDirectory) {
            _statusText = "Copy/Cut currently supports files only.";
            _host?.Invalidate();
            return false;
        }
        if (isCut && (_volumes.IsDriveReadOnly(selected.FullPath) || ProtectedSystemPaths.IsProtectedSystemFile(selected.FullPath))) {
            _statusText = ProtectedSystemPaths.IsProtectedSystemFile(selected.FullPath)
                ? ProtectedSystemPaths.GetProtectionReason(selected.FullPath)
                : "Cannot cut files from a read-only drive.";
            _host?.Invalidate();
            return false;
        }

        bool ok = _clipboard.SetFiles(new[] { selected.FullPath }, isMove: isCut);
        _statusText = ok
            ? $"{(isCut ? "Cut" : "Copied")} '{selected.Name}' to encrypted clipboard."
            : "Clipboard is locked or unavailable.";
        _host?.Invalidate();
        return ok;
    }

    public bool PasteFromClipboard() {
        if (_clipboard is null || _currentPath.Length == 0) {
            return false;
        }
        if (_volumes.IsDriveReadOnly(_currentPath)) {
            _statusText = "Cannot paste onto a read-only drive.";
            _host?.Invalidate();
            return false;
        }
        if (!_clipboard.TryGetFiles(out ClipboardFileDrop? drop) || drop is null || drop.Paths.Length == 0) {
            _statusText = "Clipboard does not contain files to paste.";
            _host?.Invalidate();
            return false;
        }

        int successCount = 0;
        string lastErr = string.Empty;
        string destDir = _currentPath.TrimEnd('\\');
        for (int i = 0; i < drop.Paths.Length; i++) {
            string src = drop.Paths[i];
            if (!_fileSystem.FileExists(src)) {
                lastErr = $"Source not found: {src}";
                continue;
            }
            if (drop.IsMove && ProtectedSystemPaths.IsProtectedSystemFile(src)) {
                lastErr = ProtectedSystemPaths.GetProtectionReason(src);
                continue;
            }
            int lastSlash = src.LastIndexOf('\\');
            string fileName = lastSlash >= 0 ? src.Substring(lastSlash + 1) : src;
            string dest = destDir + "\\" + fileName;

            if (string.Equals(src, dest, StringComparison.OrdinalIgnoreCase)) {
                if (drop.IsMove) {
                    continue;
                }
                int dot = fileName.LastIndexOf('.');
                string stem = dot > 0 ? fileName.Substring(0, dot) : fileName;
                string ext = dot > 0 ? fileName.Substring(dot) : string.Empty;
                dest = destDir + "\\" + stem + " - Copy" + ext;
            }

            try {
                if (drop.IsMove) {
                    _fileSystem.MoveFile(src, dest, overwrite: false);
                } else {
                    _fileSystem.CopyFile(src, dest, overwrite: false);
                }
                successCount++;
            } catch (System.IO.IOException ex) {
                lastErr = ex.Message;
            } catch (UnauthorizedAccessException ex) {
                lastErr = ex.Message;
            } catch (NotSupportedException ex) {
                lastErr = ex.Message;
            }
        }

        if (successCount > 0 && drop.IsMove) {
            _clipboard.Clear();
        }
        if (successCount > 0) {
            ReloadCurrentLocation();
            _statusText = $"{(drop.IsMove ? "Moved" : "Pasted")} {successCount} file(s).";
        } else {
            _statusText = string.IsNullOrEmpty(lastErr) ? "Nothing pasted." : $"Paste failed: {lastErr}";
        }
        _host?.Invalidate();
        return successCount > 0;
    }

    private void ShowExplorerContextMenu(int x, int y, int hoverControlIdx) {
        if (_contextMenu is null) {
            return;
        }
        if (hoverControlIdx >= 0 && hoverControlIdx < _controls.Count && _controls[hoverControlIdx].Kind == ActionKind.ItemTile) {
            _selectedIndex = _controls[hoverControlIdx].Index;
            _host?.Invalidate();
            bool hasSelection = _selectedIndex >= 0 && _selectedIndex < _items.Count;
            if (hasSelection) {
                ExplorerEntry item = _items[_selectedIndex];
                bool isWritable = _currentPath.Length > 0 && !_volumes.IsDriveReadOnly(_currentPath);
                bool canMutate = isWritable && !item.IsDrive && !ProtectedSystemPaths.IsProtectedSystemFile(item.FullPath);
                bool canPaste = isWritable && _clipboard is not null && _clipboard.TryGetFiles(out _);
                bool isRunnable = !item.IsDrive && !item.IsDirectory
                    && (item.Name.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase)
                        || item.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        || item.Name.EndsWith(".elf", StringComparison.OrdinalIgnoreCase));
                List<ContextMenuItem> itemMenu = new();
                if (isRunnable && _processManager is not null) {
                    itemMenu.Add(new("run_exec", "Run Executable", "Enter", true, false, () => OpenItemAt(_selectedIndex)));
                    itemMenu.Add(new("sep0", string.Empty, string.Empty, false, true));
                }
                itemMenu.Add(new("open", "Open", "Enter", true, false, () => OpenItemAt(_selectedIndex)));
                itemMenu.Add(new("sep1", string.Empty, string.Empty, false, true));
                itemMenu.Add(new("cut", "Cut", "Ctrl+X", canMutate && !item.IsDirectory && _clipboard is not null, false, () => CopySelectedToClipboard(true)));
                itemMenu.Add(new("copy", "Copy", "Ctrl+C", !item.IsDrive && !item.IsDirectory && _clipboard is not null, false, () => CopySelectedToClipboard(false)));
                itemMenu.Add(new("paste", "Paste", "Ctrl+V", canPaste, false, () => PasteFromClipboard()));
                itemMenu.Add(new("sep2", string.Empty, string.Empty, false, true));
                itemMenu.Add(new("rename", "Rename", "F2", canMutate && !item.IsDirectory, false, BeginRenamePrompt));
                itemMenu.Add(new("delete", "Delete", "Del", canMutate, false, BeginDeletePrompt));
                _contextMenu.Show(x, y, itemMenu);
                return;
            }
        }

        bool writableDir = _currentPath.Length > 0 && !_volumes.IsDriveReadOnly(_currentPath);
        bool dirCanPaste = writableDir && _clipboard is not null && _clipboard.TryGetFiles(out _);
        _contextMenu.Show(x, y, new ContextMenuItem[] {
            new("paste", "Paste", "Ctrl+V", dirCanPaste, false, () => PasteFromClipboard()),
            new("newdir", "New Folder", "", writableDir, false, BeginNewFolderPrompt),
            new("sep", string.Empty, string.Empty, false, true),
            new("refresh", "Refresh", "F5", true, false, () => ReloadCurrentLocation(forceRefresh: true)),
            new("view", _isGridMode ? "Switch to List View" : "Switch to Grid View", "", true, false, () => {
                _isGridMode = !_isGridMode;
                _controlsDirty = true;
                _host?.Invalidate();
            }),
        });
    }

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
        _addressEdit.SetText(_currentPath.Length == 0 ? "This PC" : _currentPath);
        _addressBarFocused = false;
        _previewOpen = false;
        _previewTitle = string.Empty;
        _previewLines.Clear();
        _previewScrollOffset = 0;
        CancelPrompt(invalidate: false);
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
                DriveSpaceInfo spaceInfo = _volumes.GetDriveSpaceInfo(root);
                if (spaceInfo.State == DriveSpaceState.Unknown) {
                    _volumes.TryGetDriveSpace(root, out _, out _);
                    spaceInfo = _volumes.GetDriveSpaceInfo(root);
                }
                bool isScanning = spaceInfo.State == DriveSpaceState.Scanning;
                if (isScanning) {
                    _hasPendingDriveSpaceScan = true;
                }
                _items.Add(new ExplorerEntry(
                    IsDrive: true,
                    IsDirectory: true,
                    Name: readOnly ? $"{root} (Read-Only)" : root,
                    FullPath: root,
                    SizeBytes: (long)spaceInfo.TotalBytes,
                    TotalBytes: spaceInfo.TotalBytes,
                    FreeBytes: spaceInfo.State == DriveSpaceState.Known ? spaceInfo.FreeBytes : 0UL,
                    IsReadOnly: readOnly,
                    IsScanningSpace: isScanning,
                    SpaceState: spaceInfo.State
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

            DriveSpaceInfo spaceInfo = _volumes.GetDriveSpaceInfo(entry.FullPath);
            bool isScanning = spaceInfo.State == DriveSpaceState.Scanning;
            ulong totalBytes = spaceInfo.TotalBytes;
            ulong freeBytes = spaceInfo.State == DriveSpaceState.Known ? spaceInfo.FreeBytes : 0UL;

            if (isScanning) {
                anyScanning = true;
            }

            if (entry.TotalBytes != totalBytes || entry.FreeBytes != freeBytes || entry.IsScanningSpace != isScanning || entry.SpaceState != spaceInfo.State) {
                _items[index] = entry with {
                    SizeBytes = (long)totalBytes,
                    TotalBytes = totalBytes,
                    FreeBytes = freeBytes,
                    IsScanningSpace = isScanning,
                    SpaceState = spaceInfo.State,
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
        string ext = ExtractExtension(entry.Name);
        if (ext.Equals(".msc", StringComparison.OrdinalIgnoreCase)) {
            try {
                string xml = _fileSystem.ReadAllText(entry.FullPath);
                DiskManagementMscDocument doc = MscConsoleParser.ParseDiskManagementMsc(xml);
                _previewOpen = true;
                _previewTitle = $"{entry.Name} (MMC {doc.ConsoleVersion} Console)";
                _previewScrollOffset = 0;
                _previewLines.Clear();
                _previewLines.Add($"MMC Console Version : {doc.ConsoleVersion}  ({doc.ProgramMode})");
                _previewLines.Add($"ConsoleFileID       : {doc.ConsoleFileId}");
                _previewLines.Add($"ScopePaneWidth      : {doc.ScopePaneWidth}px");
                _previewLines.Add($"Snapin CLSIDs       : {doc.SnapinClsids.Length}");
                for (int i = 0; i < doc.SnapinClsids.Length; i++) {
                    _previewLines.Add($"  [{i}] {doc.SnapinClsids[i]}");
                }
                _previewLines.Add($"BinaryStorage Blobs : {doc.Blobs.Length}");
                for (int i = 0; i < doc.Blobs.Length; i++) {
                    MscBinaryBlobInfo b = doc.Blobs[i];
                    _previewLines.Add($"  [{b.Index}] {b.Name} ({b.ByteLength} B) - {b.KindSummary}");
                }
                _previewLines.Add($"Disk List Columns   : [{string.Join(", ", doc.DiskListColumnWidths)}]");
                _previewLines.Add($"Volume List Columns : [{string.Join(", ", doc.VolumeListColumnWidths)}]");
                _previewLines.Add($"Legend Entries      : {doc.LegendEntries.Length}");
                for (int i = 0; i < doc.LegendEntries.Length; i++) {
                    DiskMgmtLegendEntry lg = doc.LegendEntries[i];
                    _previewLines.Add($"  Type {lg.RegionTypeId,2}: {lg.Label,-20} COLORREF=0x{lg.Win32ColorRef:X8} ResId={lg.StringResId}");
                }
                _controlsDirty = true;
                _statusText = $"{entry.Name}  ({FormatBytes(entry.SizeBytes)})  |  MMC {doc.ConsoleVersion} ({doc.Blobs.Length} binary blobs)";
                _host?.Invalidate();
                return;
            } catch (IOException ex) {
                _log?.Warning("FileExplorer", $"Failed reading .msc '{entry.FullPath}': {ex.Message}");
            } catch (UnauthorizedAccessException ex) {
                _log?.Warning("FileExplorer", $"Access denied reading .msc '{entry.FullPath}': {ex.Message}");
            }
        }

        ExecutableProbeInfo? probe = null;
        if (_executableDispatcher is not null) {
            ExecutionDispatchResult dispatch = _executableDispatcher.Dispatch(entry.FullPath);
            probe = dispatch.ProbeInfo;
            if ((probe.Format == ExecutableFormat.Wasm
                    || probe.Format == ExecutableFormat.Pe32Plus
                    || probe.Format == ExecutableFormat.Elf64)
                && probe.IsValidHeader
                && _processManager is not null) {
                RunWasmExecutable(entry);
                return;
            }
            if (probe.IsValidHeader) {
                ClosePreview();
                _statusText = $"{entry.Name}  ({FormatBytes(entry.SizeBytes)})  |  {probe.Format} {probe.TargetArchitecture} ({probe.SubsystemHint})";
                _host?.Invalidate();
                return;
            }
        }

        if (TryOpenTextPreview(entry, probe)) {
            return;
        }

        _statusText = probe is not null
            ? $"{entry.Name}  ({FormatBytes(entry.SizeBytes)})  |  Data file"
            : $"{entry.Name}  ({FormatBytes(entry.SizeBytes)})";
        _host?.Invalidate();
    }

    private void RunWasmExecutable(ExplorerEntry entry) {
        if (_processManager is null) {
            return;
        }
        string workDir = string.IsNullOrWhiteSpace(_currentPath) ? @"C:\" : _currentPath;
        ProcessExecutionResult res = _processManager.Launch(
            new ProcessStartRequest(entry.FullPath, Array.Empty<string>(), workDir, AllowGui: true, SpawnConsoleHost: true)
        );
        if (res.Succeeded && res.Process.WindowId is int winId) {
            ClosePreview();
            _statusText = res.Process.Kind == ProcessKind.Gui
                ? $"Launched GUI app '{entry.Name}' (PID {res.Process.Pid})"
                : $"Launched '{entry.Name}' in PowerShell (Window #{winId})";
            _host?.Invalidate();
            return;
        }

        _previewOpen = true;
        _previewTitle = $"{entry.Name} [PID {res.Process.Pid} | {res.Process.State} | exit={res.Process.ExitCode}]";
        _previewScrollOffset = 0;
        _previewLines.Clear();
        _previewLines.Add($"Runtime : WebAssembly 1.0  ({res.Process.InstructionsExecuted} instructions, {res.Process.LinearMemoryBytes / 1024} KiB memory)");
        _previewLines.Add($"Status  : {res.Process.State}  (ExitCode={res.Process.ExitCode})");
        _previewLines.Add(string.Empty);
        if (!string.IsNullOrEmpty(res.StandardOutput)) {
            _previewLines.Add("--- STDOUT ---");
            string[] outLines = res.StandardOutput.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            for (int i = 0; i < outLines.Length; i++) {
                _previewLines.Add(outLines[i]);
            }
        }
        if (!string.IsNullOrEmpty(res.StandardError)) {
            _previewLines.Add("--- STDERR ---");
            string[] errLines = res.StandardError.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            for (int i = 0; i < errLines.Length; i++) {
                _previewLines.Add(errLines[i]);
            }
        }
        _controlsDirty = true;
        _statusText = $"Ran '{entry.Name}' (PID {res.Process.Pid}, {res.Process.State}, exit={res.Process.ExitCode})";
        _host?.Invalidate();
    }

    private bool TryOpenTextPreview(ExplorerEntry entry, ExecutableProbeInfo? probe) {
        bool isKnownText = IsKnownTextExtension(entry.Name);
        if (!isKnownText && (entry.SizeBytes > MaxPreviewBytes || (probe is not null && probe.Format != ExecutableFormat.Unknown))) {
            return false;
        }

        try {
            byte[] sample = _fileSystem.ReadHeaderBytes(entry.FullPath, Math.Min(256, (int)Math.Max(0, entry.SizeBytes)));
            if (!isKnownText && ContainsBinaryNullByte(sample)) {
                return false;
            }

            string text;
            bool truncated = entry.SizeBytes > MaxPreviewBytes;
            if (!truncated) {
                text = _fileSystem.ReadAllText(entry.FullPath);
            } else {
                byte[] head = _fileSystem.ReadHeaderBytes(entry.FullPath, MaxPreviewBytes);
                text = Encoding.UTF8.GetString(head);
            }

            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] split = normalized.Split('\n');
            _previewLines.Clear();
            int count = Math.Min(split.Length, MaxPreviewLines);
            for (int i = 0; i < count; i++) {
                _previewLines.Add(split[i].Replace("\t", "    "));
            }
            if (split.Length > MaxPreviewLines || truncated) {
                _previewLines.Add("[... truncated for preview ...]");
            }
            if (_previewLines.Count == 0) {
                _previewLines.Add("(Empty file)");
            }

            _previewOpen = true;
            _previewTitle = $"{entry.Name} ({FormatBytes(entry.SizeBytes)})";
            _previewScrollOffset = 0;
            _controlsDirty = true;
            _statusText = $"Previewing {entry.Name} ({_previewLines.Count} line(s)). Press Esc or Close to return.";
            _host?.Invalidate();
            return true;
        } catch (IOException ex) {
            _log?.Warning("FileExplorer", $"Preview failed for '{entry.FullPath}': {ex.Message}");
            _statusText = $"Preview failed: {ex.Message}";
        } catch (UnauthorizedAccessException ex) {
            _log?.Warning("FileExplorer", $"Preview denied for '{entry.FullPath}': {ex.Message}");
            _statusText = $"Access denied: {ex.Message}";
        } catch (ArgumentException ex) {
            _log?.Warning("FileExplorer", $"Preview invalid path '{entry.FullPath}': {ex.Message}");
            _statusText = $"Invalid path: {ex.Message}";
        } catch (NotSupportedException ex) {
            _log?.Warning("FileExplorer", $"Preview unsupported '{entry.FullPath}': {ex.Message}");
            _statusText = $"Unsupported operation: {ex.Message}";
        }

        _host?.Invalidate();
        return false;
    }

    /* :: :: Data Loading & Sorting :: END :: */
    // //
    /* :: :: Rendering Helpers :: START :: */

    private void RenderControls(ICompositor compositor, UiRect sidebarRect, UiRect contentRect, UiRect clientBounds) {
        int btnFont = compositor.ScaleFont(13);
        int smallFont = compositor.ScaleFont(12);
        int sidePad = compositor.Scale(12);
        bool isRoot = _currentPath.Length == 0;
        bool isWritable = !isRoot && !_volumes.IsDriveReadOnly(_currentPath);
        bool hasSelection = _selectedIndex >= 0 && _selectedIndex < _items.Count;
        bool selectedProtected = hasSelection && ProtectedSystemPaths.IsProtectedSystemFile(_items[_selectedIndex].FullPath);
        bool canRename = isWritable && hasSelection && !selectedProtected && !_items[_selectedIndex].IsDirectory && !_items[_selectedIndex].IsDrive;
        bool canDelete = isWritable && hasSelection && !selectedProtected && !_items[_selectedIndex].IsDrive;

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
                    DrawToolbarButton(compositor, control.Rect, $"Sort: {_sortMode}", btnFont, isHovered, !isRoot && !_previewOpen);
                    break;
                case ActionKind.ToggleView:
                    DrawToolbarButton(compositor, control.Rect, _isGridMode ? "View: Grid" : "View: List", btnFont, isHovered, !isRoot && !_previewOpen);
                    break;
                case ActionKind.OpenSelected:
                    DrawToolbarButton(compositor, control.Rect, "Open", btnFont, isHovered, hasSelection && !_previewOpen);
                    break;
                case ActionKind.NewFolder:
                    DrawToolbarButton(compositor, control.Rect, "New Dir", btnFont, isHovered, isWritable && !_previewOpen);
                    break;
                case ActionKind.RenameSelected:
                    DrawToolbarButton(compositor, control.Rect, "Rename", btnFont, isHovered, canRename && !_previewOpen);
                    break;
                case ActionKind.DeleteSelected:
                    DrawToolbarButton(compositor, control.Rect, "Delete", btnFont, isHovered, canDelete && !_previewOpen);
                    break;
                case ActionKind.ScrollPrev:
                    DrawToolbarButton(compositor, control.Rect, "Prev", btnFont, isHovered, _previewOpen ? _previewScrollOffset > 0 : _scrollRowOffset > 0);
                    break;
                case ActionKind.ScrollNext:
                    DrawToolbarButton(compositor, control.Rect, "Next", btnFont, isHovered, _previewOpen ? _previewScrollOffset + _previewVisibleLines < _previewLines.Count : CanScrollNext());
                    break;
                case ActionKind.PromptInputBox:
                    DrawPromptBarInput(compositor, control.Rect, btnFont);
                    break;
                case ActionKind.PromptConfirm:
                    DrawToolbarButton(
                        compositor,
                        control.Rect,
                        _promptMode == PromptMode.ConfirmDelete ? "Delete" : "Confirm",
                        btnFont,
                        isHovered,
                        true,
                        _promptMode == PromptMode.ConfirmDelete ? DangerAccentArgb : AccentArgb
                    );
                    break;
                case ActionKind.PromptCancel:
                    DrawToolbarButton(compositor, control.Rect, "Cancel", btnFont, isHovered, true);
                    break;
            }
        }

        try {
            compositor.SetClipRect(sidebarRect);
            compositor.DrawText("Locations", sidebarRect.X + sidePad, sidebarRect.Y + compositor.Scale(8), smallFont, TextMutedArgb);
            for (int index = 0; index < _controls.Count; index++) {
                UiControl control = _controls[index];
                bool isHovered = _hoveredControlIndex == index;
                if (control.Kind == ActionKind.SidebarThisPc) {
                    DrawSidebarItem(compositor, control.Rect, "This PC", btnFont, isRoot, isHovered, DriveIconArgb);
                } else if (control.Kind == ActionKind.SidebarDrive && control.Index >= 0 && control.Index < _sidebarDrives.Count) {
                    string drv = _sidebarDrives[control.Index];
                    bool active = _currentPath.StartsWith(drv, StringComparison.OrdinalIgnoreCase);
                    string label = _volumes.IsDriveReadOnly(drv) ? $"{drv} (RO)" : drv;
                    DrawSidebarItem(compositor, control.Rect, label, btnFont, active, isHovered, DriveIconArgb);
                }
            }

            compositor.SetClipRect(contentRect);
            if (_previewOpen) {
                RenderPreviewPane(compositor, contentRect);
            } else {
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
                    if (control.Kind == ActionKind.ItemTile && control.Index >= 0 && control.Index < _items.Count) {
                        RenderExplorerItem(compositor, control.Rect, _items[control.Index], control.Index == _selectedIndex, _hoveredControlIndex == index);
                    }
                }
            }
        } finally {
            compositor.SetClipRect(clientBounds);
        }
    }

    private void RenderPreviewPane(ICompositor compositor, UiRect contentRect) {
        int hdrH = compositor.Scale(34);
        int pad = compositor.Scale(10);
        int hdrFont = compositor.ScaleFont(13);
        int codeFont = compositor.ScaleFont(12);
        UiRect headerRect = new(contentRect.X, contentRect.Y, contentRect.Width, hdrH);
        compositor.FillRect(headerRect, ToolbarSurfaceArgb);
        compositor.FillRect(new UiRect(headerRect.X, headerRect.Bottom - 1, headerRect.Width, 1), DividerArgb);

        int btnsLeft = headerRect.Right - compositor.Scale(12);
        for (int i = 0; i < _controls.Count; i++) {
            UiControl c = _controls[i];
            bool isHovered = _hoveredControlIndex == i;
            if (c.Kind == ActionKind.PreviewScrollUp) {
                DrawToolbarButton(compositor, c.Rect, "Up", codeFont, isHovered, _previewScrollOffset > 0);
                btnsLeft = Math.Min(btnsLeft, c.Rect.X - pad);
            } else if (c.Kind == ActionKind.PreviewScrollDown) {
                DrawToolbarButton(compositor, c.Rect, "Down", codeFont, isHovered, _previewScrollOffset + _previewVisibleLines < _previewLines.Count);
                btnsLeft = Math.Min(btnsLeft, c.Rect.X - pad);
            } else if (c.Kind == ActionKind.PreviewClose) {
                DrawToolbarButton(compositor, c.Rect, "Close", codeFont, isHovered, true, AccentArgb);
                btnsLeft = Math.Min(btnsLeft, c.Rect.X - pad);
            }
        }

        int titleMaxW = Math.Max(20, btnsLeft - (headerRect.X + pad));
        int titleY = headerRect.Y + Math.Max(0, (hdrH - compositor.MeasureTextHeight(hdrFont)) / 2);
        compositor.DrawText(ClipText(compositor, _previewTitle, hdrFont, titleMaxW), headerRect.X + pad, titleY, hdrFont, TextPrimaryArgb);

        int lineH = compositor.MeasureTextHeight(codeFont) + compositor.Scale(4);
        int textTop = headerRect.Bottom + compositor.Scale(6);
        int availH = Math.Max(lineH, contentRect.Bottom - textTop - compositor.Scale(4));
        _previewVisibleLines = Math.Max(1, availH / Math.Max(1, lineH));
        int numColW = compositor.Scale(44);
        int textX = contentRect.X + pad + numColW;
        int textMaxW = Math.Max(20, contentRect.Right - textX - pad);

        for (int row = 0; row < _previewVisibleLines; row++) {
            int lineIdx = _previewScrollOffset + row;
            if (lineIdx >= _previewLines.Count) {
                break;
            }
            int y = textTop + row * lineH;
            string lineNum = (lineIdx + 1).ToString("000", CultureInfo.InvariantCulture);
            compositor.DrawText(lineNum, contentRect.X + pad, y, codeFont, TextMutedArgb);
            compositor.DrawText(ClipText(compositor, _previewLines[lineIdx], codeFont, textMaxW), textX, y, codeFont, TextPrimaryArgb);
        }
    }

    private void DrawPromptBarInput(ICompositor compositor, UiRect rect, int fontSize) {
        if (_promptMode == PromptMode.ConfirmDelete) {
            int textY = rect.Y + Math.Max(0, (rect.Height - compositor.MeasureTextHeight(fontSize)) / 2);
            string kind = _promptTargetIsDirectory ? "folder" : "file";
            string msg = $"Confirm delete {kind}: '{_promptTargetName}'?";
            compositor.DrawText(ClipText(compositor, msg, fontSize, Math.Max(16, rect.Width - 8)), rect.X + 4, textY, fontSize, WarningBarArgb);
            return;
        }

        string label = _promptMode == PromptMode.NewFolder ? "New folder: " : "Rename to: ";
        DrawEditableTextBox(compositor, rect, label, _promptEdit, fontSize, isFocused: true);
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

            if (entry.IsScanningSpace || entry.SpaceState == DriveSpaceState.Scanning) {
                string scanLabel = entry.TotalBytes > 0
                    ? $"Scanning space ({FormatBytes((long)entry.TotalBytes)} total)..."
                    : "Scanning capacity...";
                compositor.DrawText(ClipText(compositor, scanLabel, subFont, textW), textX, barY + barH + compositor.Scale(4), subFont, TextSecondaryArgb);
            } else if (entry.SpaceState == DriveSpaceState.Failed) {
                string failLabel = entry.TotalBytes > 0
                    ? $"Free space unavailable ({FormatBytes((long)entry.TotalBytes)} total)"
                    : "Free space unavailable (scan failed)";
                compositor.DrawText(ClipText(compositor, failLabel, subFont, textW), textX, barY + barH + compositor.Scale(4), subFont, WarningBarArgb);
            } else if (entry.SpaceState == DriveSpaceState.Known && entry.TotalBytes > 0) {
                ulong usedBytes = entry.TotalBytes >= entry.FreeBytes ? entry.TotalBytes - entry.FreeBytes : 0;
                int pct = (int)Math.Clamp((usedBytes * 100UL) / entry.TotalBytes, 0UL, 100UL);
                int fillW = (int)((long)trackRect.Width * pct / 100L);
                if (fillW > 0) {
                    compositor.FillRect(new UiRect(trackRect.X, trackRect.Y, fillW, trackRect.Height), pct >= 85 ? WarningBarArgb : AccentArgb);
                }
                string usageText = $"{FormatBytes((long)usedBytes)} used of {FormatBytes((long)entry.TotalBytes)}";
                compositor.DrawText(ClipText(compositor, usageText, subFont, textW), textX, barY + barH + compositor.Scale(4), subFont, TextSecondaryArgb);
            } else {
                compositor.DrawText(ClipText(compositor, "Mounted volume", subFont, textW), textX, barY + barH + compositor.Scale(4), subFont, TextSecondaryArgb);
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

        string typeLabel = entry.IsDirectory
            ? "Folder"
            : ProtectedSystemPaths.IsProtectedSystemFile(entry.FullPath)
                ? "System File"
                : GetFileTypeLabel(entry.Name);
        int typeMaxW = Math.Max(20, sizeX - typeX - compositor.Scale(8));
        compositor.DrawText(ClipText(compositor, typeLabel, rowFont, typeMaxW), typeX, textY, rowFont, isSelected ? TextPrimaryArgb : TextSecondaryArgb);

        if (!entry.IsDirectory) {
            string sizeLabel = FormatBytes(entry.SizeBytes);
            int sizeMaxW = Math.Max(16, rect.Right - sizeX - compositor.Scale(6));
            compositor.DrawText(ClipText(compositor, sizeLabel, rowFont, sizeMaxW), sizeX, textY, rowFont, isSelected ? TextPrimaryArgb : TextSecondaryArgb);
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
        DrawEditableTextBox(compositor, rect, string.Empty, _addressEdit, fontSize, _addressBarFocused);
    }

    private static void DrawEditableTextBox(
        ICompositor compositor,
        UiRect rect,
        string prefix,
        TextEditState edit,
        int fontSize,
        bool isFocused
    ) {
        compositor.FillRect(rect, InputBgArgb);
        compositor.DrawRectOutline(rect, isFocused ? AccentArgb : BorderArgb, 1);
        int pad = compositor.Scale(8);
        int textH = compositor.MeasureTextHeight(fontSize);
        int textY = rect.Y + Math.Max(0, (rect.Height - textH) / 2);
        int maxW = Math.Max(16, rect.Width - pad * 2);

        int prefixW = prefix.Length > 0 ? compositor.MeasureTextWidth(prefix, fontSize) : 0;
        int valueX = rect.X + pad + prefixW;
        int valueAvailW = Math.Max(8, maxW - prefixW);

        string value = edit.Text;
        int caretClamped = Math.Clamp(edit.CaretIndex, 0, value.Length);
        int scrollOffset = 0;
        if (value.Length > 0) {
            while (scrollOffset < caretClamped
                && compositor.MeasureTextWidth(value.Substring(scrollOffset, caretClamped - scrollOffset), fontSize) > valueAvailW) {
                scrollOffset++;
            }
        }

        string visibleValue = scrollOffset < value.Length ? value.Substring(scrollOffset) : string.Empty;
        visibleValue = ClipText(compositor, visibleValue, fontSize, valueAvailW);

        if (isFocused && edit.HasSelection && value.Length > 0) {
            int selStart = Math.Clamp(edit.SelectionStart, 0, value.Length);
            int selEnd = Math.Clamp(edit.SelectionStart + edit.SelectionLength, 0, value.Length);
            int drawStart = Math.Max(selStart, scrollOffset);
            int drawEnd = Math.Min(selEnd, scrollOffset + visibleValue.Length);
            if (drawEnd > drawStart) {
                int startRel = drawStart - scrollOffset;
                int lenRel = drawEnd - drawStart;
                int x1 = valueX + compositor.MeasureTextWidth(value.Substring(scrollOffset, startRel), fontSize);
                int selW = Math.Max(2, compositor.MeasureTextWidth(value.Substring(drawStart, lenRel), fontSize));
                int clampedSelW = Math.Min(selW, Math.Max(0, rect.Right - pad - x1));
                if (clampedSelW > 0) {
                    compositor.FillRect(new UiRect(x1, textY, clampedSelW, Math.Max(4, textH)), AccentArgb);
                }
            }
        }

        if (prefix.Length > 0) {
            compositor.DrawText(prefix, rect.X + pad, textY, fontSize, TextSecondaryArgb);
        }
        if (visibleValue.Length > 0) {
            compositor.DrawText(visibleValue, valueX, textY, fontSize, TextPrimaryArgb);
        }

        if (isFocused) {
            int caretRel = Math.Clamp(caretClamped - scrollOffset, 0, visibleValue.Length);
            int caretX = valueX + (caretRel > 0 ? compositor.MeasureTextWidth(value.Substring(scrollOffset, caretRel), fontSize) : 0);
            caretX = Math.Clamp(caretX, rect.X + pad, rect.Right - pad);
            compositor.FillRect(new UiRect(caretX, textY, 2, Math.Max(4, textH)), TextPrimaryArgb);
        }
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
        int padX = Math.Max(3, compositor.Scale(4));
        string clipped = ClipText(compositor, label, fontSize, Math.Max(8, rect.Width - padX * 2));
        int tw = compositor.MeasureTextWidth(clipped, fontSize);
        int th = compositor.MeasureTextHeight(fontSize);
        compositor.DrawText(
            clipped,
            rect.X + Math.Max(padX, (rect.Width - tw) / 2),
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
        int pageBtnW = s(52);
        int rightEdge = subBar.Right - s(4) - pageBtnW * 2 - navGap * 2;
        _controls.Add(new UiControl(new UiRect(subBar.Right - s(4) - pageBtnW * 2 - navGap, subY, pageBtnW, subBtnH), ActionKind.ScrollPrev, 0));
        _controls.Add(new UiControl(new UiRect(subBar.Right - s(4) - pageBtnW, subY, pageBtnW, subBtnH), ActionKind.ScrollNext, 0));

        int sx = subBar.X + s(4);
        int availLeftW = Math.Max(120, rightEdge - sx);
        int[] leftPref = { s(86), s(84), s(60), s(74), s(72), s(68) };
        ActionKind[] leftKinds = {
            ActionKind.CycleSort,
            ActionKind.ToggleView,
            ActionKind.OpenSelected,
            ActionKind.NewFolder,
            ActionKind.RenameSelected,
            ActionKind.DeleteSelected,
        };
        int prefTotal = 0;
        for (int i = 0; i < leftPref.Length; i++) {
            prefTotal += leftPref[i];
        }
        int gaps = navGap * (leftPref.Length - 1);
        if (prefTotal + gaps <= availLeftW) {
            for (int i = 0; i < leftKinds.Length; i++) {
                _controls.Add(new UiControl(new UiRect(sx, subY, leftPref[i], subBtnH), leftKinds[i], 0));
                sx += leftPref[i] + navGap;
            }
        } else {
            int remW = Math.Max(leftKinds.Length, availLeftW - gaps);
            for (int i = 0; i < leftKinds.Length; i++) {
                int w = i == leftKinds.Length - 1
                    ? Math.Max(16, rightEdge - sx)
                    : Math.Max(16, remW * leftPref[i] / prefTotal);
                _controls.Add(new UiControl(new UiRect(sx, subY, w, subBtnH), leftKinds[i], 0));
                sx += w + navGap;
            }
        }

        int bodyY = subBar.Bottom + pad / 2;
        if (_promptMode != PromptMode.None) {
            int promptH = s(34);
            UiRect promptBar = new(_clientBounds.X + pad, bodyY, Math.Max(1, _clientBounds.Width - pad * 2), promptH);
            int pBtnY = promptBar.Y + s(4);
            int pBtnH = Math.Max(16, promptH - s(8));
            int pConfirmW = s(76);
            int pCancelW = s(72);
            int inputW = Math.Max(60, promptBar.Width - s(16) - pConfirmW - pCancelW - navGap * 2);
            _controls.Add(new UiControl(new UiRect(promptBar.X + s(4), pBtnY, inputW, pBtnH), ActionKind.PromptInputBox, 0));
            _controls.Add(new UiControl(new UiRect(promptBar.Right - s(4) - pCancelW - navGap - pConfirmW, pBtnY, pConfirmW, pBtnH), ActionKind.PromptConfirm, 0));
            _controls.Add(new UiControl(new UiRect(promptBar.Right - s(4) - pCancelW, pBtnY, pCancelW, pBtnH), ActionKind.PromptCancel, 0));
            bodyY = promptBar.Bottom + pad / 2;
        }

        // Sidebar Locations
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

        // Content Items or Text Preview Header
        int contentX = _clientBounds.X + sidebarW;
        int contentW = Math.Max(1, _clientBounds.Width - sidebarW);
        if (_previewOpen) {
            int hdrH = s(34);
            int pvy = bodyY + s(4);
            int pvh = Math.Max(16, hdrH - s(8));
            int closeW = s(64);
            int scW = s(52);
            int pvx = contentX + contentW - s(8);
            _controls.Add(new UiControl(new UiRect(pvx - closeW, pvy, closeW, pvh), ActionKind.PreviewClose, 0));
            pvx -= closeW + navGap;
            _controls.Add(new UiControl(new UiRect(pvx - scW, pvy, scW, pvh), ActionKind.PreviewScrollDown, 0));
            pvx -= scW + navGap;
            _controls.Add(new UiControl(new UiRect(pvx - scW, pvy, scW, pvh), ActionKind.PreviewScrollUp, 0));
            return;
        }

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
            int tileH = s(104);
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
                _addressEdit.SetText(_currentPath);
                _host?.Invalidate();
                break;
            case ActionKind.GoAddress:
                NavigateTo(_addressEdit.Text);
                break;
            case ActionKind.CycleSort:
                if (!_previewOpen) {
                    CycleSortMode();
                }
                break;
            case ActionKind.ToggleView:
                if (!_previewOpen) {
                    SetViewMode(!_isGridMode);
                }
                break;
            case ActionKind.OpenSelected:
                if (!_previewOpen) {
                    OpenItemAt(_selectedIndex);
                }
                break;
            case ActionKind.NewFolder:
                BeginNewFolderPrompt();
                break;
            case ActionKind.RenameSelected:
                BeginRenamePrompt();
                break;
            case ActionKind.DeleteSelected:
                BeginDeletePrompt();
                break;
            case ActionKind.ScrollPrev:
                if (_previewOpen) {
                    ScrollPreview(-Math.Max(1, _previewVisibleLines - 1));
                } else {
                    ScrollBy(-1);
                }
                break;
            case ActionKind.ScrollNext:
                if (_previewOpen) {
                    ScrollPreview(Math.Max(1, _previewVisibleLines - 1));
                } else {
                    ScrollBy(1);
                }
                break;
            case ActionKind.PromptInputBox:
                break;
            case ActionKind.PromptConfirm:
                ConfirmPrompt();
                break;
            case ActionKind.PromptCancel:
                CancelPrompt();
                break;
            case ActionKind.PreviewScrollUp:
                ScrollPreview(-3);
                break;
            case ActionKind.PreviewScrollDown:
                ScrollPreview(3);
                break;
            case ActionKind.PreviewClose:
                ClosePreview();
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
            if (_promptMode != PromptMode.None) {
                if (key.Key == ConsoleKey.Enter) {
                    ConfirmPrompt();
                } else if (key.Key == ConsoleKey.Escape) {
                    CancelPrompt();
                } else if (_promptMode != PromptMode.ConfirmDelete && _promptEdit.HandleKey(
                    key,
                    pasteProvider: () => _clipboard is not null && _clipboard.TryGetText(out string p) ? p : null,
                    copySink: text => _clipboard?.SetText(text),
                    out bool _)) {
                    _host?.Invalidate();
                }
                continue;
            }

            if (_addressBarFocused) {
                if (key.Key == ConsoleKey.Enter) {
                    NavigateTo(_addressEdit.Text);
                } else if (key.Key == ConsoleKey.Escape) {
                    _addressBarFocused = false;
                    _addressEdit.SetText(_currentPath.Length == 0 ? "This PC" : _currentPath);
                    _host?.Invalidate();
                } else if (_addressEdit.HandleKey(
                    key,
                    pasteProvider: () => _clipboard is not null && _clipboard.TryGetText(out string p) ? p : null,
                    copySink: text => _clipboard?.SetText(text),
                    out bool _)) {
                    _host?.Invalidate();
                }
                continue;
            }

            if (_previewOpen) {
                if (key.Key == ConsoleKey.Escape) {
                    ClosePreview();
                } else if (key.Key == ConsoleKey.UpArrow) {
                    ScrollPreview(-1);
                } else if (key.Key == ConsoleKey.DownArrow) {
                    ScrollPreview(1);
                } else if (key.Key == ConsoleKey.PageUp) {
                    ScrollPreview(-Math.Max(1, _previewVisibleLines - 1));
                } else if (key.Key == ConsoleKey.PageDown) {
                    ScrollPreview(Math.Max(1, _previewVisibleLines - 1));
                }
                continue;
            }

            if (key.Control && !key.Alt && !key.IsWinKey) {
                if (key.Key == ConsoleKey.C) {
                    CopySelectedToClipboard(isCut: false);
                    continue;
                }
                if (key.Key == ConsoleKey.X) {
                    CopySelectedToClipboard(isCut: true);
                    continue;
                }
                if (key.Key == ConsoleKey.V) {
                    PasteFromClipboard();
                    continue;
                }
            }

            if (key.Key == ConsoleKey.F5) {
                ReloadCurrentLocation(forceRefresh: true);
            } else if (key.Key == ConsoleKey.Backspace) {
                NavigateUp();
            } else if (key.Key == ConsoleKey.Enter && _selectedIndex >= 0) {
                OpenItemAt(_selectedIndex);
            } else if (key.Key == ConsoleKey.F2 && _selectedIndex >= 0) {
                BeginRenamePrompt();
            } else if (key.Key == ConsoleKey.Delete && _selectedIndex >= 0) {
                BeginDeletePrompt();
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

    private void BeginNewFolderPrompt() {
        if (_currentPath.Length == 0 || _volumes.IsDriveReadOnly(_currentPath) || _previewOpen) {
            return;
        }
        _promptMode = PromptMode.NewFolder;
        _promptEdit.Clear();
        _promptTargetPath = string.Empty;
        _promptTargetName = string.Empty;
        _promptTargetIsDirectory = false;
        _controlsDirty = true;
        _host?.Invalidate();
    }

    private void BeginRenamePrompt() {
        if (_currentPath.Length == 0
            || _volumes.IsDriveReadOnly(_currentPath)
            || _previewOpen
            || _selectedIndex < 0
            || _selectedIndex >= _items.Count) {
            return;
        }

        ExplorerEntry selected = _items[_selectedIndex];
        if (selected.IsDrive || selected.IsDirectory) {
            _statusText = "Directory rename is not supported yet.";
            _host?.Invalidate();
            return;
        }
        if (ProtectedSystemPaths.IsProtectedSystemFile(selected.FullPath)) {
            _statusText = ProtectedSystemPaths.GetProtectionReason(selected.FullPath);
            _host?.Invalidate();
            return;
        }

        _promptMode = PromptMode.RenameFile;
        _promptEdit.SetText(selected.Name);
        _promptTargetPath = selected.FullPath;
        _promptTargetName = selected.Name;
        _promptTargetIsDirectory = false;
        _controlsDirty = true;
        _host?.Invalidate();
    }

    private void BeginDeletePrompt() {
        if (_currentPath.Length == 0
            || _volumes.IsDriveReadOnly(_currentPath)
            || _previewOpen
            || _selectedIndex < 0
            || _selectedIndex >= _items.Count) {
            return;
        }

        ExplorerEntry selected = _items[_selectedIndex];
        if (selected.IsDrive) {
            return;
        }
        if (ProtectedSystemPaths.IsProtectedSystemFile(selected.FullPath)) {
            _statusText = ProtectedSystemPaths.GetProtectionReason(selected.FullPath);
            _host?.Invalidate();
            return;
        }

        _promptMode = PromptMode.ConfirmDelete;
        _promptEdit.Clear();
        _promptTargetPath = selected.FullPath;
        _promptTargetName = selected.Name;
        _promptTargetIsDirectory = selected.IsDirectory;
        _controlsDirty = true;
        _host?.Invalidate();
    }

    private void ConfirmPrompt() {
        switch (_promptMode) {
            case PromptMode.NewFolder:
                CreateFolder(_promptEdit.Text);
                break;
            case PromptMode.RenameFile:
                RenameSelectedFile(_promptEdit.Text);
                break;
            case PromptMode.ConfirmDelete:
                DeleteSelectedItem();
                break;
        }
    }

    private void CancelPrompt(bool invalidate = true) {
        if (_promptMode == PromptMode.None) {
            return;
        }
        _promptMode = PromptMode.None;
        _promptEdit.Clear();
        _promptTargetPath = string.Empty;
        _promptTargetName = string.Empty;
        _promptTargetIsDirectory = false;
        _controlsDirty = true;
        if (invalidate) {
            _host?.Invalidate();
        }
    }

    private void ScrollPreview(int deltaLines) {
        int maxOffset = Math.Max(0, _previewLines.Count - _previewVisibleLines);
        int next = Math.Clamp(_previewScrollOffset + deltaLines, 0, maxOffset);
        if (next != _previewScrollOffset) {
            _previewScrollOffset = next;
            _host?.Invalidate();
        }
    }

    private void SelectItemByName(string name) {
        for (int index = 0; index < _items.Count; index++) {
            if (string.Equals(_items[index].Name, name, StringComparison.OrdinalIgnoreCase)) {
                _selectedIndex = index;
                EnsureSelectionVisible();
                return;
            }
        }
    }

    private static string CombineChildPath(string directoryPath, string childName) {
        return EnsureTrailingSlash(directoryPath) + childName;
    }

    private static bool IsValidEntryName(string name) {
        if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..") {
            return false;
        }
        for (int index = 0; index < name.Length; index++) {
            char c = name[index];
            if (c < ' ' || c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|') {
                return false;
            }
        }
        return true;
    }

    private static bool IsKnownTextExtension(string fileName) {
        string ext = ExtractExtension(fileName);
        if (ext.Length == 0) {
            return false;
        }
        return ext.Equals(".txt", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".md", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".reg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".a", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".b", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".log", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".xml", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".msc", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ini", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cfg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".conf", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cs", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ps1", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".sh", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".csv", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsBinaryNullByte(byte[] sample) {
        for (int i = 0; i < sample.Length; i++) {
            if (sample[i] == 0) {
                return true;
            }
        }
        return false;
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
