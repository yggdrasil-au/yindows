#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.DiskManagement;

/// <summary>
/// Reimplementation of Windows 10 C:\Windows\System32\diskmgmt.msc (MMC 2.0 Disk Management),
/// driven directly by MscConsoleParser decoding the real staged .msc XML and BinaryStorage blobs.
/// </summary>
public sealed class DiskManagementClient : IWindowClient {
    /* :: :: Constants :: START :: */

    private const string MscAssetPath = @"C:\Windows\System32\diskmgmt.msc";

    private const uint BgArgb = 0xFF191C21u;
    private const uint PaneBgArgb = 0xFF20242Bu;
    private const uint HeaderBgArgb = 0xFF2A2F38u;
    private const uint ToolbarBgArgb = 0xFF252931u;
    private const uint BorderArgb = 0xFF3E4552u;
    private const uint SelectedArgb = 0xFF005A9Eu;
    private const uint HoverArgb = 0xFF2E3542u;
    private const uint AccentArgb = 0xFF0078D7u;
    private const uint TextPrimaryArgb = 0xFFF2F4F8u;
    private const uint TextSecondaryArgb = 0xFFB8C0CCu;
    private const uint TextMutedArgb = 0xFF8C96A6u;
    private const uint OkColorArgb = 0xFF6CCB5Fu;
    private const uint WarnColorArgb = 0xFFF4B942u;
    private const uint ErrorColorArgb = 0xFFE86A6Au;
    private const uint DiskLeftCardArgb = 0xFF2B303Au;
    private const uint PartCardBgArgb = 0xFF1E2229u;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private enum ScopeNode {
        VolumesAndGraphical = 0,
        DiskList = 1,
        ConsoleInspector = 2,
    }

    private readonly record struct VolumeRow(
        int DiskIndex,
        int SlotIndex,
        int PartitionIndex,
        string VolumeName,
        string Layout,
        string Type,
        string FileSystem,
        string Status,
        ulong CapacityBytes,
        ulong FreeBytes,
        bool IsUnallocated,
        bool IsReadOnly,
        bool IsSystem,
        string? DriveLetter
    );

    private readonly record struct ClickRect(UiRect Rect, Action OnClick, Action<int, int>? OnRightClick = null);

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly IDiskManagementService _diskMgmt;
    private readonly IAssetService _assets;
    private readonly ISystemVolumeService _volumes;
    private readonly IContextMenuService? _contextMenu;
    private readonly IKernelLog? _log;

    private IWindowHost? _host;
    private DiskManagementMscDocument _mscDoc = DiskManagementMscDocument.CreateDefault();
    private DiskDetailInfo[] _disks = Array.Empty<DiskDetailInfo>();
    private readonly List<VolumeRow> _volumeRows = new();
    private readonly List<ClickRect> _hitRegions = new();

    private ScopeNode _activeNode = ScopeNode.VolumesAndGraphical;
    private int _selectedDiskIndex = -1;
    private int _selectedSlotIndex = -1;
    private int _selectedPartIndex = -1;
    private int _selectedVolumeRowIndex = -1;
    private int _volumeScrollOffset;
    private int _diskScrollOffset;
    private int _volumeVisibleRows = 1;
    private int _diskVisibleRows = 1;
    private UiRect _topPaneRect;
    private UiRect _bottomPaneRect;

    private string _statusMessage = "Ready";
    private uint _statusColor = TextSecondaryArgb;
    private bool _confirmPending;
    private string _confirmPrompt = string.Empty;
    private Action? _pendingConfirmedAction;
    private bool _letterPromptOpen;
    private readonly TextEditState _letterEdit = new(maxLength: 2, initialText: "E");

    private UiRect _rescanBtn;
    private UiRect _toggleViewBtn;
    private UiRect _confirmYesBtn;
    private UiRect _confirmNoBtn;
    private UiRect _letterApplyBtn;
    private UiRect _letterCancelBtn;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructors :: START :: */

    public DiskManagementClient(
        IDiskManagementService diskMgmt,
        IAssetService assets,
        ISystemVolumeService volumes,
        IContextMenuService? contextMenu = null,
        IKernelLog? log = null
    ) {
        _diskMgmt = diskMgmt ?? throw new ArgumentNullException(nameof(diskMgmt));
        _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _contextMenu = contextMenu;
        _log = log;
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Public Properties (Testability) :: START :: */

    public DiskManagementMscDocument LoadedMscDocument => _mscDoc;
    public int DiskCount => _disks.Length;
    public int VolumeRowCount => _volumeRows.Count;
    public int SelectedDiskIndex => _selectedDiskIndex;
    public int SelectedSlotIndex => _selectedSlotIndex;
    public int VolumeScrollOffset => _volumeScrollOffset;
    public int DiskScrollOffset => _diskScrollOffset;
    public bool IsSelectedRegionUnallocated {
        get {
            if (_selectedDiskIndex < 0 || _selectedSlotIndex < 0) {
                return false;
            }
            for (int d = 0; d < _disks.Length; d++) {
                if (_disks[d].DiskIndex == _selectedDiskIndex) {
                    if (_selectedSlotIndex < _disks[d].Partitions.Length) {
                        return _disks[d].Partitions[_selectedSlotIndex].IsUnallocated;
                    }
                    return false;
                }
            }
            return false;
        }
    }

    /* :: :: Public Properties (Testability) :: END :: */
    // //
    /* :: :: IWindowClient :: START :: */

    public void OnOpen(IWindowHost host, UiRect initialClientBounds) {
        _host = host;
        LoadMscConfiguration();
        RefreshInventory();
        host.SetTitle("Disk Management");
        _log?.Info("DiskManagement", $"Opened Disk Management (MSC loaded={_mscDoc.LoadedFromFile}, blobs={_mscDoc.Blobs.Length}, disks={_disks.Length}).");
    }

    public void OnClose() {
        _host = null;
        _confirmPending = false;
        _pendingConfirmedAction = null;
        _letterPromptOpen = false;
        _log?.Info("DiskManagement", "Closed Disk Management.");
    }

    public void OnResized(UiRect newClientBounds) {
        _host?.Invalidate();
    }

    public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) {
        if (!isFocused) {
            return;
        }

        if (_letterPromptOpen) {
            for (int i = 0; i < input.Keys.Count; i++) {
                UiKeyPress key = input.Keys[i];
                if (key.Key == ConsoleKey.Escape) {
                    _letterPromptOpen = false;
                    _host?.Invalidate();
                    return;
                }
                if (key.Key == ConsoleKey.Enter) {
                    ApplyPendingDriveLetter();
                    return;
                }
                if (_letterEdit.HandleKey(key, null, null, out _)) {
                    _host?.Invalidate();
                }
            }
        }

        if (input.ScrollDelta != 0) {
            int step = input.ScrollDelta > 0 ? -1 : 1;
            if (_activeNode == ScopeNode.VolumesAndGraphical) {
                if (_bottomPaneRect.Contains(input.MouseX, input.MouseY)) {
                    int maxDiskScroll = Math.Max(0, _disks.Length - Math.Max(1, _diskVisibleRows));
                    _diskScrollOffset = Math.Clamp(_diskScrollOffset + step, 0, maxDiskScroll);
                    _host?.Invalidate();
                } else if (_topPaneRect.Contains(input.MouseX, input.MouseY)) {
                    int maxVolScroll = Math.Max(0, _volumeRows.Count - Math.Max(1, _volumeVisibleRows));
                    _volumeScrollOffset = Math.Clamp(_volumeScrollOffset + step, 0, maxVolScroll);
                    _host?.Invalidate();
                }
            } else if (_activeNode == ScopeNode.DiskList) {
                int maxDiskScroll = Math.Max(0, _disks.Length - Math.Max(1, _diskVisibleRows));
                _diskScrollOffset = Math.Clamp(_diskScrollOffset + step, 0, maxDiskScroll);
                _host?.Invalidate();
            }
        }

        if (input.LeftJustPressed) {
            if (_confirmPending) {
                if (_confirmYesBtn.Contains(input.MouseX, input.MouseY)) {
                    Action? act = _pendingConfirmedAction;
                    _confirmPending = false;
                    _pendingConfirmedAction = null;
                    act?.Invoke();
                    _host?.Invalidate();
                    return;
                }
                if (_confirmNoBtn.Contains(input.MouseX, input.MouseY)) {
                    _confirmPending = false;
                    _pendingConfirmedAction = null;
                    SetStatus("Operation cancelled.", TextSecondaryArgb);
                    return;
                }
            }

            if (_letterPromptOpen) {
                if (_letterApplyBtn.Contains(input.MouseX, input.MouseY)) {
                    ApplyPendingDriveLetter();
                    return;
                }
                if (_letterCancelBtn.Contains(input.MouseX, input.MouseY)) {
                    _letterPromptOpen = false;
                    SetStatus("Drive letter change cancelled.", TextSecondaryArgb);
                    return;
                }
            }

            if (_rescanBtn.Contains(input.MouseX, input.MouseY)) {
                _diskMgmt.RescanDisks();
                RefreshInventory();
                SetStatus("Rescanned disks and volumes.", OkColorArgb);
                return;
            }
            if (_toggleViewBtn.Contains(input.MouseX, input.MouseY)) {
                _activeNode = _activeNode == ScopeNode.VolumesAndGraphical
                    ? ScopeNode.DiskList
                    : ScopeNode.VolumesAndGraphical;
                _volumeScrollOffset = 0;
                _diskScrollOffset = 0;
                _host?.Invalidate();
                return;
            }

            for (int i = _hitRegions.Count - 1; i >= 0; i--) {
                if (_hitRegions[i].Rect.Contains(input.MouseX, input.MouseY)) {
                    _hitRegions[i].OnClick();
                    _host?.Invalidate();
                    return;
                }
            }
        }

        if (input.RightJustPressed && _contextMenu is not null) {
            for (int i = _hitRegions.Count - 1; i >= 0; i--) {
                if (_hitRegions[i].OnRightClick is not null && _hitRegions[i].Rect.Contains(input.MouseX, input.MouseY)) {
                    _hitRegions[i].OnClick();
                    _hitRegions[i].OnRightClick!(input.MouseX, input.MouseY);
                    _host?.Invalidate();
                    return;
                }
            }
        }
    }

    public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
        _hitRegions.Clear();
        compositor.FillRect(clientBounds, BgArgb);

        int smallFont = compositor.ScaleFont(11);
        int bodyFont = compositor.ScaleFont(12);
        int pad = compositor.Scale(8);

        // Top toolbar
        int toolbarH = compositor.Scale(34);
        UiRect toolbar = new(clientBounds.X, clientBounds.Y, clientBounds.Width, toolbarH);
        compositor.FillRect(toolbar, ToolbarBgArgb);
        compositor.FillRect(new UiRect(toolbar.X, toolbar.Bottom - 1, toolbar.Width, 1), BorderArgb);

        int btnH = Math.Max(20, toolbarH - compositor.Scale(10));
        int btnY = toolbar.Y + (toolbarH - btnH) / 2;
        int curX = toolbar.X + pad;

        if (_mscDoc.SmallIcon is not null) {
            compositor.DrawScaledArgbImage(curX, toolbar.Y + (toolbarH - 16) / 2, 16, 16, _mscDoc.SmallIcon.Width, _mscDoc.SmallIcon.Height, _mscDoc.SmallIcon.ArgbPixels);
            curX += 22;
        }

        string titleText = _mscDoc.LoadedFromFile
            ? $"diskmgmt.msc (MMC {_mscDoc.ConsoleVersion}, {_mscDoc.Blobs.Length} blobs)"
            : $"diskmgmt.msc (Built-in MMC {_mscDoc.ConsoleVersion} profile)";
        int titleMaxW = Math.Max(80, toolbar.Width - compositor.Scale(260));
        int titleY = toolbar.Y + Math.Max(0, (toolbarH - compositor.MeasureTextHeight(smallFont)) / 2);
        compositor.DrawText(ClipText(compositor, titleText, smallFont, titleMaxW), curX, titleY, smallFont, TextSecondaryArgb);

        int rescanW = compositor.Scale(96);
        int viewW = compositor.Scale(116);
        _rescanBtn = new UiRect(toolbar.Right - pad - rescanW, btnY, rescanW, btnH);
        _toggleViewBtn = new UiRect(_rescanBtn.X - pad - viewW, btnY, viewW, btnH);
        DrawButton(compositor, _rescanBtn, "Rescan Disks", smallFont, false);
        DrawButton(compositor, _toggleViewBtn, _activeNode == ScopeNode.DiskList ? "Volume View" : "Disk List View", smallFont, false);

        // Status bar at bottom
        int statusH = compositor.Scale(24);
        UiRect statusBar = new(clientBounds.X, clientBounds.Bottom - statusH, clientBounds.Width, statusH);
        compositor.FillRect(statusBar, ToolbarBgArgb);
        compositor.FillRect(new UiRect(statusBar.X, statusBar.Y, statusBar.Width, 1), BorderArgb);
        int sy = statusBar.Y + Math.Max(0, (statusH - compositor.MeasureTextHeight(smallFont)) / 2);
        compositor.DrawText(ClipText(compositor, _statusMessage, smallFont, Math.Max(20, statusBar.Width - pad * 2)), statusBar.X + pad, sy, smallFont, _statusColor);

        // Legend bar directly above status bar (decoded directly from Blob [6])
        int legendH = compositor.Scale(26);
        UiRect legendBar = new(clientBounds.X, statusBar.Y - legendH, clientBounds.Width, legendH);
        RenderLegendBar(compositor, legendBar, smallFont);

        // Optional confirmation or drive-letter bar above legend
        int extraBottomH = 0;
        if (_confirmPending) {
            extraBottomH = compositor.Scale(34);
            RenderConfirmBar(compositor, new UiRect(clientBounds.X, legendBar.Y - extraBottomH, clientBounds.Width, extraBottomH), smallFont);
        } else if (_letterPromptOpen) {
            extraBottomH = compositor.Scale(34);
            RenderLetterPromptBar(compositor, new UiRect(clientBounds.X, legendBar.Y - extraBottomH, clientBounds.Width, extraBottomH), smallFont);
        }

        int bodyTop = toolbar.Bottom;
        int bodyH = Math.Max(60, legendBar.Y - extraBottomH - bodyTop);

        // Left Scope Pane using real ScopePaneWidth (145px) from diskmgmt.msc XML
        int scopeW = Math.Clamp(compositor.Scale(_mscDoc.ScopePaneWidth), compositor.Scale(125), compositor.Scale(200));
        UiRect scopePane = new(clientBounds.X, bodyTop, scopeW, bodyH);
        UiRect mainPane = new(scopePane.Right + 1, bodyTop, Math.Max(80, clientBounds.Width - scopeW - 1), bodyH);
        compositor.FillRect(scopePane, PaneBgArgb);
        compositor.FillRect(new UiRect(scopePane.Right, bodyTop, 1, bodyH), BorderArgb);
        RenderScopePane(compositor, scopePane, smallFont);

        if (_activeNode == ScopeNode.ConsoleInspector) {
            _topPaneRect = new UiRect(0, 0, 0, 0);
            _bottomPaneRect = new UiRect(0, 0, 0, 0);
            RenderConsoleInspector(compositor, mainPane, smallFont, bodyFont);
        } else if (_activeNode == ScopeNode.DiskList) {
            _topPaneRect = new UiRect(0, 0, 0, 0);
            _bottomPaneRect = mainPane;
            RenderDiskListPane(compositor, mainPane, smallFont, bodyFont);
        } else {
            int splitY = mainPane.Y + Math.Max(80, mainPane.Height * 42 / 100);
            UiRect topPane = new(mainPane.X, mainPane.Y, mainPane.Width, splitY - mainPane.Y);
            UiRect bottomPane = new(mainPane.X, splitY + 1, mainPane.Width, Math.Max(60, mainPane.Bottom - splitY - 1));
            _topPaneRect = topPane;
            _bottomPaneRect = bottomPane;
            compositor.FillRect(new UiRect(mainPane.X, splitY, mainPane.Width, 1), BorderArgb);

            RenderVolumeListPane(compositor, topPane, smallFont);
            RenderGraphicalDiskMap(compositor, bottomPane, smallFont);
        }
    }

    /* :: :: IWindowClient :: END :: */
    // //
    /* :: :: Rendering Helpers :: START :: */

    private void RenderScopePane(ICompositor compositor, UiRect pane, int fontSize) {
        int pad = compositor.Scale(6);
        int rowH = compositor.Scale(26);
        int y = pane.Y + pad;

        compositor.DrawText("Console Root", pane.X + pad, y + 4, fontSize, TextMutedArgb);
        y += rowH;

        (ScopeNode Node, string Label)[] nodes = {
            (ScopeNode.VolumesAndGraphical, "Disk Management"),
            (ScopeNode.DiskList, "Disk List (7 col)"),
            (ScopeNode.ConsoleInspector, "MSC Blob Inspector"),
        };

        for (int i = 0; i < nodes.Length; i++) {
            ScopeNode target = nodes[i].Node;
            UiRect row = new(pane.X + 4, y, Math.Max(20, pane.Width - 8), rowH);
            bool selected = _activeNode == target;
            if (selected) {
                compositor.FillRect(row, SelectedArgb);
            }
            int ty = row.Y + Math.Max(0, (row.Height - compositor.MeasureTextHeight(fontSize)) / 2);
            compositor.DrawText(ClipText(compositor, nodes[i].Label, fontSize, row.Width - 10), row.X + 8, ty, fontSize, selected ? 0xFFFFFFFFu : TextPrimaryArgb);
            _hitRegions.Add(new ClickRect(row, () => {
                _activeNode = target;
                _volumeScrollOffset = 0;
                _diskScrollOffset = 0;
            }));
            y += rowH + 2;
        }
    }

    private void RenderVolumeListPane(ICompositor compositor, UiRect pane, int fontSize) {
        compositor.FillRect(pane, PaneBgArgb);
        int hdrH = compositor.Scale(24);
        int rowH = compositor.Scale(22);
        UiRect header = new(pane.X, pane.Y, pane.Width, hdrH);
        compositor.FillRect(header, HeaderBgArgb);
        compositor.FillRect(new UiRect(header.X, header.Bottom - 1, header.Width, 1), BorderArgb);

        // 10-column Volume List matching Blob [6] array at 0x1B0.
        string[] colNames = { "Volume", "Layout", "Type", "File System", "Status", "Capacity", "Free Space", "% Free", "Fault Tolerance", "Overhead" };
        int[] weights = _mscDoc.VolumeListColumnWidths.Length == 10
            ? _mscDoc.VolumeListColumnWidths
            : new[] { 129, 76, 68, 86, 77, 96, 66, 91, 120, 77 };

        int totalWeight = 0;
        for (int i = 0; i < weights.Length; i++) {
            totalWeight += Math.Max(20, weights[i]);
        }

        int[] colX = new int[10];
        int[] colW = new int[10];
        int cx = header.X + 4;
        for (int i = 0; i < 10; i++) {
            colX[i] = cx;
            colW[i] = Math.Max(24, (header.Width - 8) * Math.Max(20, weights[i]) / Math.Max(1, totalWeight));
            compositor.DrawText(ClipText(compositor, colNames[i], fontSize, colW[i] - 4), cx, header.Y + 4, fontSize, TextSecondaryArgb);
            cx += colW[i];
        }

        int y = header.Bottom + 1;
        int maxRows = Math.Max(1, (pane.Bottom - y) / rowH);
        _volumeVisibleRows = maxRows;
        _volumeScrollOffset = Math.Clamp(_volumeScrollOffset, 0, Math.Max(0, _volumeRows.Count - maxRows));
        int shown = 0;
        for (int i = _volumeScrollOffset; i < _volumeRows.Count && shown < maxRows; i++, shown++) {
            VolumeRow row = _volumeRows[i];
            UiRect rect = new(pane.X, y, pane.Width, rowH);
            bool selected = i == _selectedVolumeRowIndex;
            if (selected) {
                compositor.FillRect(rect, SelectedArgb);
            } else if ((shown & 1) == 1) {
                compositor.FillRect(rect, 0xFF242830u);
            }

            string freePct = row.CapacityBytes > 0 ? $"{(row.FreeBytes * 100UL) / row.CapacityBytes}%" : "0%";
            string[] vals = {
                row.VolumeName,
                row.Layout,
                row.Type,
                row.FileSystem,
                row.Status,
                FormatBytes(row.CapacityBytes),
                FormatBytes(row.FreeBytes),
                freePct,
                "No",
                "0%",
            };

            int ty = rect.Y + Math.Max(0, (rowH - compositor.MeasureTextHeight(fontSize)) / 2);
            for (int c = 0; c < 10; c++) {
                compositor.DrawText(ClipText(compositor, vals[c], fontSize, colW[c] - 4), colX[c], ty, fontSize, selected ? 0xFFFFFFFFu : TextPrimaryArgb);
            }

            int rowIdx = i;
            _hitRegions.Add(new ClickRect(
                rect,
                () => {
                    _selectedVolumeRowIndex = rowIdx;
                    _selectedDiskIndex = row.DiskIndex;
                    _selectedSlotIndex = row.SlotIndex;
                    _selectedPartIndex = row.PartitionIndex;
                    SetStatus($"Selected Disk {row.DiskIndex} — {row.VolumeName} ({FormatBytes(row.CapacityBytes)}, {row.Status})", TextSecondaryArgb);
                },
                (mx, my) => OpenPartitionContextMenu(mx, my, row.DiskIndex, row.PartitionIndex, row.IsUnallocated, row.IsReadOnly, row.IsSystem, row.DriveLetter)
            ));
            y += rowH;
        }
    }

    private void RenderDiskListPane(ICompositor compositor, UiRect pane, int smallFont, int bodyFont) {
        compositor.FillRect(pane, PaneBgArgb);
        int hdrH = compositor.Scale(26);
        int rowH = compositor.Scale(26);
        UiRect header = new(pane.X, pane.Y, pane.Width, hdrH);
        compositor.FillRect(header, HeaderBgArgb);
        compositor.FillRect(new UiRect(header.X, header.Bottom - 1, header.Width, 1), BorderArgb);

        // 7-column Disk List matching Blob [6] array at 0x0C0.
        string[] cols = { "Disk", "Type", "Status", "Capacity", "Unallocated", "Style", "Device" };
        int[] weights = _mscDoc.DiskListColumnWidths.Length == 7
            ? _mscDoc.DiskListColumnWidths
            : new[] { 106, 95, 92, 145, 69, 109, 100 };

        int totalW = 0;
        for (int i = 0; i < weights.Length; i++) {
            totalW += Math.Max(20, weights[i]);
        }
        int[] colX = new int[7];
        int[] colW = new int[7];
        int cx = header.X + 6;
        for (int i = 0; i < 7; i++) {
            colX[i] = cx;
            colW[i] = Math.Max(30, (header.Width - 12) * Math.Max(20, weights[i]) / Math.Max(1, totalW));
            compositor.DrawText(ClipText(compositor, cols[i], smallFont, colW[i] - 4), cx, header.Y + 5, smallFont, TextSecondaryArgb);
            cx += colW[i];
        }

        int y = header.Bottom + 2;
        int maxDiskRows = Math.Max(1, (pane.Bottom - y) / rowH);
        _diskVisibleRows = maxDiskRows;
        _diskScrollOffset = Math.Clamp(_diskScrollOffset, 0, Math.Max(0, _disks.Length - maxDiskRows));
        for (int d = _diskScrollOffset; d < _disks.Length && y + rowH <= pane.Bottom; d++) {
            DiskDetailInfo disk = _disks[d];
            UiRect row = new(pane.X, y, pane.Width, rowH);
            bool sel = disk.DiskIndex == _selectedDiskIndex && _selectedSlotIndex == -1;
            if (sel) {
                compositor.FillRect(row, SelectedArgb);
            }
            string[] vals = {
                $"Disk {disk.DiskIndex}",
                disk.MediaType,
                disk.Status,
                FormatBytes(disk.TotalBytes),
                FormatBytes(disk.UnallocatedBytes),
                disk.PartitionTable,
                disk.DeviceName,
            };
            int ty = row.Y + Math.Max(0, (rowH - compositor.MeasureTextHeight(bodyFont)) / 2);
            for (int c = 0; c < 7; c++) {
                compositor.DrawText(ClipText(compositor, vals[c], bodyFont, colW[c] - 4), colX[c], ty, bodyFont, sel ? 0xFFFFFFFFu : TextPrimaryArgb);
            }
            int diskIdx = disk.DiskIndex;
            _hitRegions.Add(new ClickRect(
                row,
                () => {
                    _selectedDiskIndex = diskIdx;
                    _selectedSlotIndex = -1;
                    _selectedPartIndex = -1;
                    _selectedVolumeRowIndex = -1;
                    SetStatus($"Selected Disk {diskIdx} ({disk.DeviceName}, {FormatBytes(disk.TotalBytes)}, {disk.PartitionTable})", TextSecondaryArgb);
                },
                (mx, my) => OpenDiskContextMenu(mx, my, disk)
            ));
            y += rowH;
        }
    }

    private void RenderGraphicalDiskMap(ICompositor compositor, UiRect pane, int fontSize) {
        compositor.FillRect(pane, BgArgb);
        int pad = compositor.Scale(8);
        int cardH = compositor.Scale(68);
        int leftW = compositor.Scale(132);
        int barH = compositor.Scale(14);
        int rowStride = cardH + pad;
        int visibleDiskRows = Math.Max(1, (pane.Height - pad) / Math.Max(1, rowStride));
        _diskVisibleRows = visibleDiskRows;
        _diskScrollOffset = Math.Clamp(_diskScrollOffset, 0, Math.Max(0, _disks.Length - visibleDiskRows));

        int y = pane.Y + pad;

        if (_disks.Length == 0) {
            compositor.DrawText("No physical disks detected.", pane.X + pad, y + 6, fontSize, TextMutedArgb);
            return;
        }

        ulong maxDiskBytes = 1024UL * 1024UL;
        for (int i = 0; i < _disks.Length; i++) {
            if (_disks[i].TotalBytes > maxDiskBytes) {
                maxDiskBytes = _disks[i].TotalBytes;
            }
        }

        int fullTrackW = Math.Max(60, pane.Right - pad - (pane.X + pad + leftW + 6));
        int minPartPx = compositor.Scale(58);
        int gap = 3;

        for (int d = _diskScrollOffset; d < _disks.Length && y + cardH <= pane.Bottom - 2; d++) {
            DiskDetailInfo disk = _disks[d];
            UiRect leftCard = new(pane.X + pad, y, leftW, cardH);
            bool diskSel = _selectedDiskIndex == disk.DiskIndex && _selectedSlotIndex == -1;
            compositor.FillRect(leftCard, diskSel ? SelectedArgb : DiskLeftCardArgb);
            compositor.DrawRectOutline(leftCard, diskSel ? AccentArgb : BorderArgb, diskSel ? 2 : 1);

            int lh = compositor.MeasureTextHeight(fontSize);
            compositor.DrawText($"Disk {disk.DiskIndex}", leftCard.X + 6, leftCard.Y + 4, fontSize, TextPrimaryArgb);
            compositor.DrawText(ClipText(compositor, $"{disk.MediaType} {disk.PartitionTable}", fontSize, leftW - 12), leftCard.X + 6, leftCard.Y + 6 + lh, fontSize, TextSecondaryArgb);
            compositor.DrawText(ClipText(compositor, FormatBytes(disk.TotalBytes), fontSize, leftW - 12), leftCard.X + 6, leftCard.Y + 8 + lh * 2, fontSize, TextSecondaryArgb);
            compositor.DrawText(ClipText(compositor, disk.Status, fontSize, leftW - 12), leftCard.X + 6, leftCard.Y + 10 + lh * 3, fontSize, disk.IsReadOnly ? WarnColorArgb : OkColorArgb);

            _hitRegions.Add(new ClickRect(
                leftCard,
                () => {
                    _selectedDiskIndex = disk.DiskIndex;
                    _selectedSlotIndex = -1;
                    _selectedPartIndex = -1;
                    _selectedVolumeRowIndex = -1;
                    SetStatus($"Selected Disk {disk.DiskIndex} ({disk.DeviceName}, {FormatBytes(disk.TotalBytes)}, {disk.PartitionTable})", TextSecondaryArgb);
                },
                (mx, my) => OpenDiskContextMenu(mx, my, disk)
            ));

            // Scale disk bar length according to capacity using logarithmic scaling,
            // and scale regions within each disk using logarithmic scaling.
            int trackX = leftCard.Right + 6;
            int partCount = Math.Max(1, disk.Partitions.Length);
            int totalGap = gap * Math.Max(0, partCount - 1);
            int minDiskTrackPx = Math.Min(fullTrackW, Math.Max(compositor.Scale(140), partCount * minPartPx + totalGap));
            int diskTrackW = ComputeLogScaledDiskWidth(disk.TotalBytes, maxDiskBytes, fullTrackW, minDiskTrackPx);
            int usableW = Math.Max(partCount * 16, diskTrackW - totalGap);
            int[] widths = ComputeLogScaledRegionWidths(disk.Partitions, usableW, minPartPx);

            int px = trackX;
            for (int p = 0; p < disk.Partitions.Length; p++) {
                PartitionDetailInfo part = disk.Partitions[p];
                int pw = widths[p];
                if (px + pw > pane.Right - pad) {
                    pw = Math.Max(16, pane.Right - pad - px);
                }
                UiRect card = new(px, y, pw, cardH);
                bool partSel = _selectedDiskIndex == disk.DiskIndex && _selectedSlotIndex == p;

                uint stripArgb = _mscDoc.GetArgbForRegionType(part.RegionTypeId);
                compositor.FillRect(card, partSel ? 0xFF28374Au : PartCardBgArgb);
                compositor.FillRect(new UiRect(card.X, card.Y, card.Width, barH), stripArgb);
                if (partSel && part.IsUnallocated) {
                    // Subtle inner frame to clearly indicate a selected unallocated space.
                    int innerX = card.X + 3;
                    int innerY = card.Y + barH + 2;
                    int innerW = Math.Max(2, card.Width - 6);
                    int innerH = Math.Max(2, card.Height - barH - 5);
                    compositor.DrawRectOutline(new UiRect(innerX, innerY, innerW, innerH), 0xFF4F82A8u, 1);
                }
                compositor.DrawRectOutline(card, partSel ? AccentArgb : BorderArgb, partSel ? 2 : 1);

                string line1 = part.IsUnallocated
                    ? "Unallocated"
                    : !string.IsNullOrEmpty(part.DriveLetter)
                        ? $"{part.VolumeLabel} ({part.DriveLetter}:)"
                        : part.Role;
                string line2 = FormatBytes(part.TotalBytes) + (part.FileSystem.Length > 0 ? $" {part.FileSystem}" : string.Empty);
                string line3 = part.Status;

                int textY = card.Y + barH + 4;
                compositor.DrawText(ClipText(compositor, line1, fontSize, Math.Max(8, pw - 8)), card.X + 4, textY, fontSize, TextPrimaryArgb);
                compositor.DrawText(ClipText(compositor, line2, fontSize, Math.Max(8, pw - 8)), card.X + 4, textY + lh + 1, fontSize, TextSecondaryArgb);
                compositor.DrawText(ClipText(compositor, line3, fontSize, Math.Max(8, pw - 8)), card.X + 4, textY + (lh + 1) * 2, fontSize, TextMutedArgb);

                int capturedDisk = disk.DiskIndex;
                int capturedSlot = p;
                int capturedPart = part.PartitionIndex;
                ulong capturedBytes = part.TotalBytes;
                ulong capturedStart = part.StartSector;
                string capturedLabel = line1;
                string capturedStatus = part.Status;
                bool isUnalloc = part.IsUnallocated;
                bool isRo = part.IsReadOnly;
                bool isSys = part.IsSystem;
                string? drvLetter = part.DriveLetter;
                _hitRegions.Add(new ClickRect(
                    card,
                    () => {
                        _selectedDiskIndex = capturedDisk;
                        _selectedSlotIndex = capturedSlot;
                        _selectedPartIndex = capturedPart;
                        _selectedVolumeRowIndex = FindVolumeRowIndex(capturedDisk, capturedSlot);
                        string statusMsg = isUnalloc
                            ? $"Selected Disk {capturedDisk} — Unallocated ({FormatBytes(capturedBytes)}, Start LBA {capturedStart})"
                            : $"Selected Disk {capturedDisk} — {capturedLabel} ({FormatBytes(capturedBytes)}, {capturedStatus})";
                        SetStatus(statusMsg, TextSecondaryArgb);
                    },
                    (mx, my) => OpenPartitionContextMenu(mx, my, capturedDisk, capturedPart, isUnalloc, isRo, isSys, drvLetter)
                ));

                px += pw + gap;
            }

            y += rowStride;
        }
    }

    private void RenderConsoleInspector(ICompositor compositor, UiRect pane, int smallFont, int bodyFont) {
        compositor.FillRect(pane, PaneBgArgb);
        int pad = compositor.Scale(10);
        int lh = compositor.MeasureTextHeight(smallFont) + 3;
        int y = pane.Y + pad;

        compositor.DrawText($"MMC Console File: {MscAssetPath}", pane.X + pad, y, bodyFont, TextPrimaryArgb);
        y += lh + 6;
        compositor.DrawText($"Source: {(_mscDoc.LoadedFromFile ? "Loaded from disk/Live ISO" : "Built-in exact default mirror")}", pane.X + pad, y, smallFont, OkColorArgb);
        y += lh;
        compositor.DrawText($"Version: {_mscDoc.ConsoleVersion}   Mode: {_mscDoc.ProgramMode}   ScopePaneWidth: {_mscDoc.ScopePaneWidth}px", pane.X + pad, y, smallFont, TextSecondaryArgb);
        y += lh;
        compositor.DrawText($"ConsoleFileID: {_mscDoc.ConsoleFileId}", pane.X + pad, y, smallFont, TextSecondaryArgb);
        y += lh;
        compositor.DrawText($"Snapin CLSIDs: {string.Join(", ", _mscDoc.SnapinClsids)}", pane.X + pad, y, smallFont, TextSecondaryArgb);
        y += lh;
        compositor.DrawText($"ComponentData: v{_mscDoc.ComponentDataVersion} flags={_mscDoc.ComponentDataFlags}  |  View: v{_mscDoc.ViewVersion} top={_mscDoc.TopPaneMode} bottom={_mscDoc.BottomPaneMode}", pane.X + pad, y, smallFont, TextSecondaryArgb);
        y += lh;
        compositor.DrawText($"Disk Cols: [{string.Join(", ", _mscDoc.DiskListColumnWidths)}]   Vol Cols: [{string.Join(", ", _mscDoc.VolumeListColumnWidths)}]", pane.X + pad, y, smallFont, TextSecondaryArgb);
        y += lh;
        compositor.DrawText("Scaling: Disks = Capacity (Logarithmic), Regions = Logarithmic", pane.X + pad, y, smallFont, TextSecondaryArgb);
        y += lh + 8;

        compositor.DrawText($"Decoded BinaryStorage Blobs ({_mscDoc.Blobs.Length}):", pane.X + pad, y, bodyFont, TextPrimaryArgb);
        y += lh + 4;
        for (int i = 0; i < _mscDoc.Blobs.Length && y + lh <= pane.Bottom - pad; i++) {
            MscBinaryBlobInfo b = _mscDoc.Blobs[i];
            string line = $"  [{b.Index,2}] {(string.IsNullOrEmpty(b.Name) ? "(unnamed)" : b.Name),-24} {b.ByteLength,6} B   {b.KindSummary}";
            compositor.DrawText(ClipText(compositor, line, smallFont, pane.Width - pad * 2), pane.X + pad, y, smallFont, TextSecondaryArgb);
            y += lh;
        }
    }

    private void RenderLegendBar(ICompositor compositor, UiRect bar, int fontSize) {
        compositor.FillRect(bar, ToolbarBgArgb);
        compositor.FillRect(new UiRect(bar.X, bar.Y, bar.Width, 1), BorderArgb);

        int x = bar.X + compositor.Scale(8);
        int swatch = Math.Max(10, compositor.Scale(12));
        int sy = bar.Y + (bar.Height - swatch) / 2;
        int ty = bar.Y + Math.Max(0, (bar.Height - compositor.MeasureTextHeight(fontSize)) / 2);

        int[] showTypes = { 0, 1, 2, 4, 5, 21, 22, 24, 23, 25 };
        for (int i = 0; i < showTypes.Length; i++) {
            string label = _mscDoc.GetLabelForRegionType(showTypes[i]);
            int lw = compositor.MeasureTextWidth(label, fontSize);
            if (x + swatch + 4 + lw > bar.Right - 8) {
                break;
            }
            uint argb = _mscDoc.GetArgbForRegionType(showTypes[i]);
            compositor.FillRect(new UiRect(x, sy, swatch, swatch), argb);
            compositor.DrawRectOutline(new UiRect(x, sy, swatch, swatch), BorderArgb, 1);
            x += swatch + 4;
            compositor.DrawText(label, x, ty, fontSize, TextSecondaryArgb);
            x += lw + 12;
        }
    }

    private void RenderConfirmBar(ICompositor compositor, UiRect bar, int fontSize) {
        compositor.FillRect(bar, 0xFF3E2626u);
        compositor.FillRect(new UiRect(bar.X, bar.Y, bar.Width, 1), ErrorColorArgb);
        int pad = compositor.Scale(8);
        int btnH = Math.Max(20, bar.Height - 10);
        int btnY = bar.Y + (bar.Height - btnH) / 2;
        _confirmNoBtn = new UiRect(bar.Right - pad - 68, btnY, 68, btnH);
        _confirmYesBtn = new UiRect(_confirmNoBtn.X - 6 - 78, btnY, 78, btnH);
        DrawButton(compositor, _confirmYesBtn, "Confirm", fontSize, true);
        DrawButton(compositor, _confirmNoBtn, "Cancel", fontSize, false);
        int ty = bar.Y + Math.Max(0, (bar.Height - compositor.MeasureTextHeight(fontSize)) / 2);
        compositor.DrawText(ClipText(compositor, _confirmPrompt, fontSize, Math.Max(40, _confirmYesBtn.X - bar.X - pad * 2)), bar.X + pad, ty, fontSize, 0xFFFFFFFFu);
    }

    private void RenderLetterPromptBar(ICompositor compositor, UiRect bar, int fontSize) {
        compositor.FillRect(bar, 0xFF203042u);
        compositor.FillRect(new UiRect(bar.X, bar.Y, bar.Width, 1), AccentArgb);
        int pad = compositor.Scale(8);
        int btnH = Math.Max(20, bar.Height - 10);
        int btnY = bar.Y + (bar.Height - btnH) / 2;
        _letterCancelBtn = new UiRect(bar.Right - pad - 68, btnY, 68, btnH);
        _letterApplyBtn = new UiRect(_letterCancelBtn.X - 6 - 68, btnY, 68, btnH);
        DrawButton(compositor, _letterApplyBtn, "Apply", fontSize, true);
        DrawButton(compositor, _letterCancelBtn, "Cancel", fontSize, false);

        string prompt = $"Assign drive letter for Disk {_selectedDiskIndex} part {_selectedPartIndex}: ";
        int ty = bar.Y + Math.Max(0, (bar.Height - compositor.MeasureTextHeight(fontSize)) / 2);
        compositor.DrawText(prompt, bar.X + pad, ty, fontSize, TextPrimaryArgb);
        int boxX = bar.X + pad + compositor.MeasureTextWidth(prompt, fontSize);
        UiRect box = new(boxX, btnY, 54, btnH);
        compositor.FillRect(box, 0xFF141416u);
        compositor.DrawRectOutline(box, AccentArgb, 1);
        compositor.DrawText(_letterEdit.Text, box.X + 6, ty, fontSize, TextPrimaryArgb);
    }

    /* :: :: Rendering Helpers :: END :: */
    // //
    /* :: :: Context Menus & Actions :: START :: */

    private void OpenDiskContextMenu(int x, int y, DiskDetailInfo disk) {
        if (_contextMenu is null) {
            return;
        }
        int idx = disk.DiskIndex;
        List<ContextMenuItem> items = new() {
            new("init_gpt", "Initialize Disk (GPT Bootable)...", "", !disk.IsReadOnly, false, () => {
                _confirmPending = true;
                _confirmPrompt = $"WARNING: Erase Disk {idx} ({disk.DeviceName}) and create ESP+BIOS+Meta+Data GPT layout?";
                _pendingConfirmedAction = () => {
                    bool ok = _diskMgmt.PrepareAndFormatBootableDisk(idx, out string? _, out bool _, out string msg);
                    RefreshInventory();
                    SetStatus(msg, ok ? OkColorArgb : ErrorColorArgb);
                };
            }),
            new("sep", string.Empty, string.Empty, false, true),
            new("rescan", "Rescan Disks", "F5", true, false, () => {
                _diskMgmt.RescanDisks();
                RefreshInventory();
                SetStatus("Rescanned disks.", OkColorArgb);
            }),
        };
        _contextMenu.Show(x, y, items);
    }

    private void OpenPartitionContextMenu(
        int x,
        int y,
        int diskIndex,
        int partIndex,
        bool isUnallocated,
        bool isReadOnly,
        bool isSystem,
        string? driveLetter
    ) {
        if (_contextMenu is null) {
            return;
        }
        List<ContextMenuItem> items = new();
        if (isUnallocated) {
            items.Add(new ContextMenuItem("init_from_unalloc", "Initialize Disk (GPT Bootable)...", "", !isReadOnly, false, () => {
                _confirmPending = true;
                _confirmPrompt = $"WARNING: Erase Disk {diskIndex} and create ESP+BIOS+Meta+Data GPT layout?";
                _pendingConfirmedAction = () => {
                    bool ok = _diskMgmt.PrepareAndFormatBootableDisk(diskIndex, out string? _, out bool _, out string msg);
                    RefreshInventory();
                    SetStatus(msg, ok ? OkColorArgb : ErrorColorArgb);
                };
            }));
        } else {
            bool canModify = !isReadOnly && !isSystem && partIndex >= 0;
            items.Add(new ContextMenuItem("assign_letter", "Change Drive Letter...", "", canModify, false, () => {
                _selectedDiskIndex = diskIndex;
                _selectedPartIndex = partIndex;
                _letterEdit.SetText(string.IsNullOrEmpty(driveLetter) ? "E" : driveLetter);
                _letterPromptOpen = true;
                SetStatus("Enter 1-2 letter drive name and press Apply.", TextSecondaryArgb);
            }));
            items.Add(new ContextMenuItem("format_fat32", "Format (FAT32)...", "", canModify, false, () => {
                _confirmPending = true;
                _confirmPrompt = $"WARNING: Format Disk {diskIndex} partition {partIndex} as FAT32? All data will be lost.";
                _pendingConfirmedAction = () => {
                    bool ok = _diskMgmt.TryFormatPartition(diskIndex, partIndex, "FAT32", out string msg);
                    RefreshInventory();
                    SetStatus(msg, ok ? OkColorArgb : ErrorColorArgb);
                };
            }));
        }
        items.Add(new ContextMenuItem("sep", string.Empty, string.Empty, false, true));
        items.Add(new ContextMenuItem("rescan", "Rescan Disks", "F5", true, false, () => {
            _diskMgmt.RescanDisks();
            RefreshInventory();
            SetStatus("Rescanned disks.", OkColorArgb);
        }));
        _contextMenu.Show(x, y, items);
    }

    private void ApplyPendingDriveLetter() {
        string letter = _letterEdit.Text.Trim().ToUpperInvariant();
        _letterPromptOpen = false;
        if (_diskMgmt.TryAssignDriveLetter(_selectedDiskIndex, _selectedPartIndex, letter, out string msg)) {
            RefreshInventory();
            SetStatus(msg, OkColorArgb);
        } else {
            SetStatus(msg, ErrorColorArgb);
        }
    }

    private void LoadMscConfiguration() {
        if (_assets.TryReadTextAsset(MscAssetPath, out string xml) && !string.IsNullOrWhiteSpace(xml)) {
            _mscDoc = MscConsoleParser.ParseDiskManagementMsc(xml);
            return;
        }
        _mscDoc = DiskManagementMscDocument.CreateDefault();
    }

    private void RefreshInventory() {
        _disks = _diskMgmt.GetDetailedDiskInventory();
        _volumeRows.Clear();

        if (_disks.Length == 0) {
            // Fallback to basic PhysicalDiskInfo if host service does not implement detailed inventory.
            PhysicalDiskInfo[] basic = _diskMgmt.GetPhysicalDisks();
            for (int i = 0; i < basic.Length; i++) {
                PhysicalDiskInfo d = basic[i];
                _volumeRows.Add(new VolumeRow(
                    d.DiskIndex,
                    -1,
                    -1,
                    d.MountedDriveLetters.Length > 0 ? $"({d.MountedDriveLetters[0]}:)" : d.DeviceName,
                    "Simple",
                    "Basic",
                    "FAT32",
                    d.HasYindowsInstall ? "Healthy (Boot)" : "Healthy",
                    d.TotalBytes,
                    0,
                    false,
                    false,
                    false,
                    d.MountedDriveLetters.Length > 0 ? d.MountedDriveLetters[0] : null
                ));
            }
            return;
        }

        for (int d = 0; d < _disks.Length; d++) {
            DiskDetailInfo disk = _disks[d];
            for (int p = 0; p < disk.Partitions.Length; p++) {
                PartitionDetailInfo part = disk.Partitions[p];
                if (part.IsUnallocated && disk.Partitions.Length > 1) {
                    continue;
                }
                string name = part.IsUnallocated
                    ? $"Disk {disk.DiskIndex} Unallocated"
                    : !string.IsNullOrEmpty(part.DriveLetter)
                        ? $"{part.VolumeLabel} ({part.DriveLetter}:)"
                        : part.Role;
                _volumeRows.Add(new VolumeRow(
                    disk.DiskIndex,
                    p,
                    part.PartitionIndex,
                    name,
                    "Simple",
                    disk.MediaType,
                    part.FileSystem,
                    part.Status,
                    part.TotalBytes,
                    part.FreeBytes,
                    part.IsUnallocated,
                    part.IsReadOnly,
                    part.IsSystem,
                    part.DriveLetter
                ));
            }
        }
    }

    private int FindVolumeRowIndex(int diskIndex, int slotIndex) {
        for (int i = 0; i < _volumeRows.Count; i++) {
            if (_volumeRows[i].DiskIndex == diskIndex && _volumeRows[i].SlotIndex == slotIndex) {
                return i;
            }
        }
        return -1;
    }

    private void SetStatus(string message, uint color) {
        _statusMessage = message;
        _statusColor = color;
        _host?.Invalidate();
    }

    /* :: :: Context Menus & Actions :: END :: */
    // //
    /* :: :: Utilities :: START :: */

    public static int ComputeLogScaledDiskWidth(ulong diskBytes, ulong maxDiskBytes, int maxTrackPx, int minTrackPx) {
        int safeMax = Math.Max(1, maxTrackPx);
        int safeMin = Math.Clamp(minTrackPx, 1, safeMax);
        if (maxDiskBytes == 0 || diskBytes >= maxDiskBytes) {
            return safeMax;
        }

        double diskMiB = Math.Max(1.0, diskBytes / (1024.0 * 1024.0));
        double maxMiB = Math.Max(1.0, maxDiskBytes / (1024.0 * 1024.0));
        double denom = Math.Log10(1.0 + maxMiB);
        double ratio = denom > 0.0 ? Math.Log10(1.0 + diskMiB) / denom : 1.0;
        return Math.Clamp((int)Math.Round(safeMax * ratio), safeMin, safeMax);
    }

    public static int[] ComputeLogScaledRegionWidths(PartitionDetailInfo[] parts, int usableTrackPx, int minPartPx) {
        if (parts.Length == 0) {
            return Array.Empty<int>();
        }

        int safeUsable = Math.Max(parts.Length, usableTrackPx);
        int effectiveMin = Math.Min(Math.Max(1, minPartPx), Math.Max(1, safeUsable / parts.Length));
        int remaining = Math.Max(0, safeUsable - effectiveMin * parts.Length);

        double[] weights = new double[parts.Length];
        double totalWeight = 0.0;
        int maxWeightIndex = 0;
        for (int i = 0; i < parts.Length; i++) {
            double mib = Math.Max(0.25, parts[i].TotalBytes / (1024.0 * 1024.0));
            double w = Math.Log10(1.0 + mib * 4.0);
            weights[i] = w;
            totalWeight += w;
            if (w > weights[maxWeightIndex]) {
                maxWeightIndex = i;
            }
        }

        int[] widths = new int[parts.Length];
        int used = 0;
        for (int i = 0; i < parts.Length; i++) {
            int extra = totalWeight > 0.0
                ? (int)Math.Round(remaining * (weights[i] / totalWeight))
                : remaining / parts.Length;
            widths[i] = effectiveMin + extra;
            used += widths[i];
        }

        int diff = safeUsable - used;
        if (diff != 0) {
            widths[maxWeightIndex] = Math.Max(effectiveMin, widths[maxWeightIndex] + diff);
        }
        return widths;
    }

    private static void DrawButton(ICompositor compositor, UiRect rect, string label, int fontSize, bool primary) {
        compositor.FillRect(rect, primary ? AccentArgb : HeaderBgArgb);
        compositor.DrawRectOutline(rect, primary ? AccentArgb : BorderArgb, 1);
        int tw = compositor.MeasureTextWidth(label, fontSize);
        int th = compositor.MeasureTextHeight(fontSize);
        compositor.DrawText(label, rect.X + Math.Max(4, (rect.Width - tw) / 2), rect.Y + Math.Max(0, (rect.Height - th) / 2), fontSize, TextPrimaryArgb);
    }

    private static string FormatBytes(ulong bytes) {
        if (bytes >= 1024UL * 1024UL * 1024UL) {
            return $"{(bytes / (1024.0 * 1024.0 * 1024.0)):0.0} GB";
        }
        if (bytes >= 1024UL * 1024UL) {
            return $"{(bytes / (1024.0 * 1024.0)):0.0} MB";
        }
        if (bytes >= 1024UL) {
            return $"{(bytes / 1024.0):0.0} KB";
        }
        return $"{bytes} B";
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

    /* :: :: Utilities :: END :: */
}
