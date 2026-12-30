#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.Terminal;

public sealed class TerminalClient : IWindowClient {
    /* :: :: Constants :: START :: */

    private const int MaxInputLength = 240;
    private const uint ViewportBackgroundArgb = 0xFF0C1424u;
    private const uint BarBackgroundArgb = 0xFF012456u;
    private const uint ControlSurfaceArgb = 0xFF1B3A6Bu;
    private const uint ControlHoverArgb = 0xFF2B5290u;
    private const uint AccentArgb = 0xFF0078D7u;
    private const uint BorderArgb = 0xFF284878u;
    private const uint TextPrimaryArgb = 0xFFEDF2FAu;
    private const uint TextMutedArgb = 0xFF9FB4D4u;
    private const uint LineCommandArgb = 0xFF7EC8E3u;
    private const uint LineHeaderArgb = 0xFFA5D8FFu;
    private const uint LineAccentArgb = 0xFF6CCB5Fu;
    private const uint LineWarningArgb = 0xFFF2C94Cu;
    private const uint LineErrorArgb = 0xFFFF6B6Bu;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    private enum ActionKind {
        None,
        Clear,
        PageUp,
        PageDown,
        InputBar,
    }

    private readonly record struct UiControl(UiRect Rect, ActionKind Kind);

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly IPowerShellEngine _engine;
    private readonly IPowerShellSession _session;
    private readonly IKernelLog _log;
    private readonly IClipboardService? _clipboard;
    private readonly IContextMenuService? _contextMenu;
    private readonly List<UiControl> _controls = new();

    private IWindowHost? _host;
    private UiRect _clientBounds;
    private int _lastScalePercent = 100;
    private int _hoveredControlIndex = -1;

    private readonly TextEditState _inputEdit = new(MaxInputLength);
    private string? _initialCommand;
    private readonly string? _initialTitle;
    private int _scrollOffsetFromTop;
    private bool _pinnedToBottom = true;
    private int _visibleLines = 18;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public TerminalClient(
        IPowerShellEngine engine,
        IKernelLog log,
        IClipboardService? clipboard = null,
        IContextMenuService? contextMenu = null,
        string? initialLocation = null,
        string? initialCommand = null,
        string? initialTitle = null
    ) {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _clipboard = clipboard;
        _contextMenu = contextMenu;
        _initialCommand = initialCommand;
        _initialTitle = initialTitle;
        _session = _engine.CreateSession(initialLocation);
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public string CurrentLocation => _session.CurrentLocation;
    public string Prompt => _session.Prompt;
    public IReadOnlyList<PsOutputLine> OutputLines => _session.Transcript;
    public string InputText => _inputEdit.Text;

    /* :: :: Properties :: END :: */
    // //
    /* :: :: IWindowClient :: START :: */

    public void OnOpen(IWindowHost host, UiRect initialClientBounds) {
        _host = host;
        _clientBounds = initialClientBounds;
        _pinnedToBottom = true;
        UpdateHostTitle();
        RebuildControls();
        _log.Info("PowerShell", "Opened Graphical PowerShell.");

        if (!string.IsNullOrWhiteSpace(_initialCommand)) {
            string cmd = _initialCommand;
            _initialCommand = null;
            _session.Execute(cmd);
            _pinnedToBottom = true;
            host.Invalidate();
        }
    }

    public void OnClose() {
        _controls.Clear();
        _hoveredControlIndex = -1;
        _host = null;
        _log.Info("PowerShell", "Closed Graphical PowerShell.");
    }

    public void OnResized(UiRect newClientBounds) {
        _clientBounds = newClientBounds;
        RebuildControls();
        _host?.Invalidate();
    }

    public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) {
        if (_clientBounds.Width <= 0 || _clientBounds.Height <= 0) {
            return;
        }

        if (_controls.Count == 0) {
            RebuildControls();
        }

        int nextHover = FindHoveredControlIndex(input.MouseX, input.MouseY);
        if (nextHover != _hoveredControlIndex) {
            _hoveredControlIndex = nextHover;
            _host?.Invalidate();
        }

        if (input.ScrollDelta != 0 && _clientBounds.Contains(input.MouseX, input.MouseY)) {
            ScrollLines(input.ScrollDelta > 0 ? -3 : 3);
        }

        if (input.LeftJustPressed && nextHover >= 0 && nextHover < _controls.Count) {
            ExecuteControl(_controls[nextHover]);
        }

        if (input.RightJustPressed && _contextMenu is not null && _clientBounds.Contains(input.MouseX, input.MouseY)) {
            bool hasClipText = _clipboard is not null && _clipboard.TryGetText(out _);
            bool hasOutput = _session.Transcript.Count > 0;
            _contextMenu.Show(input.MouseX, input.MouseY, new ContextMenuItem[] {
                new("copy-in", "Copy Input", "Ctrl+C", _clipboard is not null && _inputEdit.Text.Length > 0, false, () => {
                    string val = _inputEdit.HasSelection ? _inputEdit.GetSelectedText() : _inputEdit.Text;
                    _clipboard?.SetText(val);
                }),
                new("copy-out", "Copy Last Output Line", "", _clipboard is not null && hasOutput, false, () => {
                    if (_session.Transcript.Count > 0) {
                        _clipboard?.SetText(_session.Transcript[_session.Transcript.Count - 1].Text);
                    }
                }),
                new("paste", "Paste", "Ctrl+V", hasClipText, false, () => {
                    if (_clipboard is not null && _clipboard.TryGetText(out string pasted)) {
                        _inputEdit.InsertText(pasted);
                        _host?.Invalidate();
                    }
                }),
                new("selall", "Select All Input", "Ctrl+A", _inputEdit.Text.Length > 0, false, () => {
                    _inputEdit.SelectAll();
                    _host?.Invalidate();
                }),
                new("sep", string.Empty, string.Empty, false, true),
                new("clear", "Clear Transcript", "Ctrl+L", true, false, () => {
                    _session.ClearTranscript();
                    _scrollOffsetFromTop = 0;
                    _pinnedToBottom = true;
                    _host?.Invalidate();
                }),
            });
            return;
        }

        if (isFocused && input.Keys.Count > 0) {
            HandleKeyInput(input.Keys);
        }
    }

    public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
        bool boundsChanged = _clientBounds != clientBounds;
        _clientBounds = clientBounds;
        if (boundsChanged || _lastScalePercent != compositor.ScalePercent || _controls.Count == 0) {
            _lastScalePercent = compositor.ScalePercent;
            RebuildControls(compositor);
        }

        compositor.FillRect(clientBounds, ViewportBackgroundArgb);

        int topBarH = compositor.Scale(34);
        int promptBarH = compositor.Scale(34);
        UiRect topBar = new(clientBounds.X, clientBounds.Y, clientBounds.Width, topBarH);
        UiRect promptBar = new(clientBounds.X, clientBounds.Bottom - promptBarH, clientBounds.Width, promptBarH);
        UiRect viewport = new(
            clientBounds.X,
            topBar.Bottom,
            clientBounds.Width,
            Math.Max(1, promptBar.Y - topBar.Bottom)
        );

        compositor.FillRect(topBar, BarBackgroundArgb);
        compositor.FillRect(new UiRect(topBar.X, topBar.Bottom - 1, topBar.Width, 1), BorderArgb);
        compositor.FillRect(promptBar, BarBackgroundArgb);
        compositor.FillRect(new UiRect(promptBar.X, promptBar.Y, promptBar.Width, 1), BorderArgb);

        int font = compositor.ScaleFont(13);
        int btnFont = compositor.ScaleFont(12);
        int pad = compositor.Scale(12);

        int controlsLeft = topBar.Right - pad;
        for (int i = 0; i < _controls.Count; i++) {
            UiControl control = _controls[i];
            bool isHovered = _hoveredControlIndex == i;
            if (control.Kind == ActionKind.Clear) {
                DrawButton(compositor, control.Rect, "Clear", btnFont, isHovered);
                controlsLeft = Math.Min(controlsLeft, control.Rect.X - pad);
            } else if (control.Kind == ActionKind.PageUp) {
                DrawButton(compositor, control.Rect, "PgUp", btnFont, isHovered);
                controlsLeft = Math.Min(controlsLeft, control.Rect.X - pad);
            } else if (control.Kind == ActionKind.PageDown) {
                DrawButton(compositor, control.Rect, "PgDn", btnFont, isHovered);
                controlsLeft = Math.Min(controlsLeft, control.Rect.X - pad);
            }
        }

        int hdrY = topBar.Y + Math.Max(0, (topBarH - compositor.MeasureTextHeight(font)) / 2);
        int hdrMaxW = Math.Max(20, controlsLeft - (topBar.X + pad));
        compositor.DrawText(
            ClipText(compositor, $"PowerShell {_engine.VersionString}  |  {_session.CurrentLocation}", font, hdrMaxW),
            topBar.X + pad,
            hdrY,
            font,
            TextMutedArgb
        );

        try {
            compositor.SetClipRect(viewport);
            RenderViewport(compositor, viewport, font, pad);
        } finally {
            compositor.SetClipRect(clientBounds);
        }

        int promptY = promptBar.Y + Math.Max(0, (promptBarH - compositor.MeasureTextHeight(font)) / 2);
        int textX = promptBar.X + pad;
        int promptW = compositor.MeasureTextWidth(_session.Prompt, font);
        int textMaxW = Math.Max(20, promptBar.Width - pad * 2);
        string inputText = _inputEdit.Text;
        compositor.DrawText(_session.Prompt, textX, promptY, font, LineCommandArgb);

        int inputX = textX + promptW;
        int inputMaxW = Math.Max(12, textMaxW - promptW);
        string clippedInput = ClipText(compositor, inputText, font, inputMaxW);
        if (_inputEdit.HasSelection && clippedInput.Length > 0) {
            int selStart = Math.Clamp(_inputEdit.SelectionStart, 0, clippedInput.Length);
            int selEnd = Math.Clamp(_inputEdit.SelectionStart + _inputEdit.SelectionLength, selStart, clippedInput.Length);
            int sx0 = inputX + compositor.MeasureTextWidth(clippedInput.Substring(0, selStart), font);
            int sx1 = inputX + compositor.MeasureTextWidth(clippedInput.Substring(0, selEnd), font);
            compositor.FillRect(new UiRect(sx0, promptY, Math.Max(2, sx1 - sx0), compositor.MeasureTextHeight(font)), AccentArgb);
        }
        if (clippedInput.Length > 0) {
            compositor.DrawText(clippedInput, inputX, promptY, font, TextPrimaryArgb);
        }
        if (isFocused) {
            int caretPos = Math.Clamp(_inputEdit.CaretIndex, 0, clippedInput.Length);
            int caretX = inputX + compositor.MeasureTextWidth(clippedInput.Substring(0, caretPos), font);
            int ch = Math.Max(10, compositor.MeasureTextHeight(font));
            compositor.FillRect(new UiRect(Math.Min(promptBar.Right - pad, caretX), promptY, Math.Max(2, compositor.Scale(2)), ch), TextPrimaryArgb);
        }
    }

    /* :: :: IWindowClient :: END :: */
    // //
    /* :: :: Public Testable Operations :: START :: */

    public PsExecutionResult ExecuteCommand(string scriptText) {
        PsExecutionResult result = _session.Execute(scriptText);
        _pinnedToBottom = true;
        UpdateHostTitle();
        if (result.ExitRequested) {
            _host?.RequestClose();
            return result;
        }
        _host?.Invalidate();
        return result;
    }

    /* :: :: Public Testable Operations :: END :: */
    // //
    /* :: :: Rendering & Input Helpers :: START :: */

    private void RenderViewport(ICompositor compositor, UiRect viewport, int font, int pad) {
        IReadOnlyList<PsOutputLine> lines = _session.Transcript;
        int lineH = compositor.MeasureTextHeight(font) + compositor.Scale(4);
        int innerPad = compositor.Scale(8);
        _visibleLines = Math.Max(1, (viewport.Height - innerPad * 2) / Math.Max(1, lineH));

        int maxOffset = Math.Max(0, lines.Count - _visibleLines);
        if (_pinnedToBottom) {
            _scrollOffsetFromTop = maxOffset;
        } else {
            _scrollOffsetFromTop = Math.Clamp(_scrollOffsetFromTop, 0, maxOffset);
        }

        int textMaxW = Math.Max(20, viewport.Width - pad * 2);
        for (int row = 0; row < _visibleLines; row++) {
            int idx = _scrollOffsetFromTop + row;
            if (idx >= lines.Count) {
                break;
            }
            PsOutputLine line = lines[idx];
            uint color = line.Kind switch {
                PsStreamKind.Command => LineCommandArgb,
                PsStreamKind.Header => LineHeaderArgb,
                PsStreamKind.Accent => LineAccentArgb,
                PsStreamKind.Warning => LineWarningArgb,
                PsStreamKind.Error => LineErrorArgb,
                _ => TextPrimaryArgb,
            };
            compositor.DrawText(
                ClipText(compositor, line.Text, font, textMaxW),
                viewport.X + pad,
                viewport.Y + innerPad + row * lineH,
                font,
                color
            );
        }
    }

    private void RebuildControls(ICompositor? compositor = null) {
        _controls.Clear();
        if (_clientBounds.Width <= 0 || _clientBounds.Height <= 0) {
            return;
        }

        int scale = compositor?.ScalePercent ?? _lastScalePercent;
        int s(int px) => Math.Max(1, (px * scale + 50) / 100);

        int topBarH = s(34);
        int promptBarH = s(34);
        int gap = s(6);
        int btnW = s(62);
        int btnH = Math.Max(16, topBarH - s(8));
        int btnY = _clientBounds.Y + s(4);
        int rx = _clientBounds.Right - s(8);

        _controls.Add(new UiControl(new UiRect(rx - btnW, btnY, btnW, btnH), ActionKind.PageDown));
        rx -= btnW + gap;
        _controls.Add(new UiControl(new UiRect(rx - btnW, btnY, btnW, btnH), ActionKind.PageUp));
        rx -= btnW + gap;
        _controls.Add(new UiControl(new UiRect(rx - btnW, btnY, btnW, btnH), ActionKind.Clear));

        _controls.Add(new UiControl(new UiRect(_clientBounds.X, _clientBounds.Bottom - promptBarH, _clientBounds.Width, promptBarH), ActionKind.InputBar));
    }

    private int FindHoveredControlIndex(int mouseX, int mouseY) {
        for (int index = 0; index < _controls.Count; index++) {
            if (_controls[index].Rect.Contains(mouseX, mouseY)) {
                return index;
            }
        }
        return -1;
    }

    private void ExecuteControl(UiControl control) {
        switch (control.Kind) {
            case ActionKind.Clear:
                _session.ClearTranscript();
                _scrollOffsetFromTop = 0;
                _pinnedToBottom = true;
                _host?.Invalidate();
                break;
            case ActionKind.PageUp:
                ScrollLines(-Math.Max(1, _visibleLines - 1));
                break;
            case ActionKind.PageDown:
                ScrollLines(Math.Max(1, _visibleLines - 1));
                break;
            case ActionKind.InputBar:
                break;
        }
    }

    private void HandleKeyInput(IReadOnlyList<UiKeyPress> keys) {
        bool dirty = false;
        for (int i = 0; i < keys.Count; i++) {
            UiKeyPress key = keys[i];
            if (key.Key == ConsoleKey.Enter) {
                string toRun = _inputEdit.Text;
                _inputEdit.Clear();
                ExecuteCommand(toRun);
                return;
            }
            if (key.Control && !key.Alt && !key.IsWinKey && key.Key == ConsoleKey.L) {
                _session.ClearTranscript();
                _scrollOffsetFromTop = 0;
                _pinnedToBottom = true;
                dirty = true;
                continue;
            }
            if (key.Control && !key.Alt && !key.IsWinKey && key.Key == ConsoleKey.C && !_inputEdit.HasSelection) {
                if (_inputEdit.Text.Length > 0) {
                    _inputEdit.Clear();
                    dirty = true;
                }
                continue;
            }
            if (key.Key == ConsoleKey.Escape) {
                if (_inputEdit.Text.Length > 0) {
                    _inputEdit.Clear();
                    dirty = true;
                }
                continue;
            }
            if (key.Key == ConsoleKey.UpArrow) {
                _inputEdit.SetText(_session.RecallHistoryUp(), recordUndo: true);
                dirty = true;
                continue;
            }
            if (key.Key == ConsoleKey.DownArrow) {
                _inputEdit.SetText(_session.RecallHistoryDown(), recordUndo: true);
                dirty = true;
                continue;
            }
            if (key.Key == ConsoleKey.PageUp) {
                ScrollLines(-Math.Max(1, _visibleLines - 1));
                continue;
            }
            if (key.Key == ConsoleKey.PageDown) {
                ScrollLines(Math.Max(1, _visibleLines - 1));
                continue;
            }
            if (_inputEdit.HandleKey(
                    key,
                    pasteProvider: () => _clipboard is not null && _clipboard.TryGetText(out string p) ? p : null,
                    copySink: text => _clipboard?.SetText(text),
                    out bool _)) {
                dirty = true;
            }
        }

        if (dirty) {
            _host?.Invalidate();
        }
    }

    private void ScrollLines(int delta) {
        int maxOffset = Math.Max(0, _session.Transcript.Count - _visibleLines);
        int next = Math.Clamp(_scrollOffsetFromTop + delta, 0, maxOffset);
        _pinnedToBottom = next >= maxOffset;
        if (next != _scrollOffsetFromTop) {
            _scrollOffsetFromTop = next;
            _host?.Invalidate();
        }
    }

    private void UpdateHostTitle() {
        if (!string.IsNullOrWhiteSpace(_initialTitle)) {
            _host?.SetTitle($"PowerShell - {_initialTitle}");
            return;
        }
        _host?.SetTitle($"PowerShell - {_session.CurrentLocation}");
    }

    private static void DrawButton(ICompositor compositor, UiRect rect, string label, int fontSize, bool isHovered) {
        compositor.FillRect(rect, isHovered ? ControlHoverArgb : ControlSurfaceArgb);
        compositor.DrawRectOutline(rect, isHovered ? AccentArgb : BorderArgb, 1);
        int padX = Math.Max(3, compositor.Scale(4));
        string clipped = ClipText(compositor, label, fontSize, Math.Max(8, rect.Width - padX * 2));
        int tw = compositor.MeasureTextWidth(clipped, fontSize);
        int th = compositor.MeasureTextHeight(fontSize);
        compositor.DrawText(
            clipped,
            rect.X + Math.Max(padX, (rect.Width - tw) / 2),
            rect.Y + Math.Max(0, (rect.Height - th) / 2),
            fontSize,
            TextPrimaryArgb
        );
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

    /* :: :: Rendering & Input Helpers :: END :: */
}
