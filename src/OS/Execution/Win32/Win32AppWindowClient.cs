#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.OS.Execution.Win32;

public enum Win32GdiCommandKind {
    FillRect,
    Rectangle,
    TextOut,
    SetPixel,
}

public sealed record Win32GdiDrawCommand(
    Win32GdiCommandKind Kind,
    int X,
    int Y,
    int Width,
    int Height,
    uint Argb,
    uint StrokeArgb,
    string Text,
    uint BgArgb,
    bool TransparentBg
);

public sealed class Win32AppDescriptor : IAppDescriptor {
    private readonly int _pid;
    private readonly string _title;
    private readonly int _width;
    private readonly int _height;
    private readonly Win32AppWindowClient _client;

    public Win32AppDescriptor(int pid, string title, int width, int height, Win32AppWindowClient client) {
        _pid = pid;
        _title = string.IsNullOrWhiteSpace(title) ? "Windows Application" : title;
        _width = Math.Clamp(width, 280, 1280);
        _height = Math.Clamp(height, 180, 800);
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public string AppId => $"yggdrasil.win32.{_pid}";
    public string DisplayName => _title;
    public string Category => "Windows (PE32+)";
    public bool AllowMultipleInstances => false;
    public int DefaultWidth => _width;
    public int DefaultHeight => _height;
    public int MinWidth => 240;
    public int MinHeight => 160;
    public bool ShowInStartMenu => false;
    public bool ShowOnDesktop => false;

    public IWindowClient CreateClient() => _client;
}

/// <summary>
/// Retained-mode GDI window client for sandboxed PE32+ GUI applications using
/// CreateWindowExA/W + GetDC/BeginPaint + FillRect/Rectangle/TextOut/SetPixel.
/// </summary>
public sealed class Win32AppWindowClient : IWindowClient {
    private const int MaxCommands = 2048;
    private const uint DefaultBgArgb = 0xFF1F232Bu;
    private const uint TextMutedArgb = 0xFF8C97ABu;

    private readonly string _sandboxRoot;
    private readonly Action<ProcessState, int, string>? _onClosed;
    private readonly List<Win32GdiDrawCommand> _commands = new();
    private string _title;
    private IWindowHost? _host;
    private bool _closed;

    public Win32AppWindowClient(string title, string sandboxRoot, Action<ProcessState, int, string>? onClosed = null) {
        _title = string.IsNullOrWhiteSpace(title) ? "Windows Application" : title;
        _sandboxRoot = sandboxRoot ?? string.Empty;
        _onClosed = onClosed;
    }

    public string Title => _title;
    public int CommandCount => _commands.Count;

    public void SetTitle(string title) {
        _title = string.IsNullOrWhiteSpace(title) ? _title : title;
        _host?.SetTitle(_title);
    }

    public void AddCommand(Win32GdiDrawCommand cmd) {
        if (_commands.Count >= MaxCommands) {
            return;
        }
        _commands.Add(cmd);
        _host?.Invalidate();
    }

    public void ClearCommands() {
        _commands.Clear();
        _host?.Invalidate();
    }

    public void OnOpen(IWindowHost host, UiRect initialClientBounds) {
        _host = host;
        host.SetTitle(_title);
    }

    public void OnClose() {
        _host = null;
        if (!_closed) {
            _closed = true;
            _onClosed?.Invoke(ProcessState.Exited, 0, "Window closed.");
        }
    }

    public void OnResized(UiRect newClientBounds) {
        _host?.Invalidate();
    }

    public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) {
        if (isFocused) {
            for (int i = 0; i < input.Keys.Count; i++) {
                if (input.Keys[i].Key == ConsoleKey.Escape) {
                    if (!_closed) {
                        _closed = true;
                        _onClosed?.Invoke(ProcessState.Exited, 0, "Window dismissed with Esc.");
                        _host?.RequestClose();
                    }
                    return;
                }
            }
        }
    }

    public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
        compositor.FillRect(clientBounds, DefaultBgArgb);
        compositor.SetClipRect(clientBounds);

        int font13 = compositor.ScaleFont(13);
        for (int i = 0; i < _commands.Count; i++) {
            Win32GdiDrawCommand cmd = _commands[i];
            int dx = clientBounds.X + cmd.X;
            int dy = clientBounds.Y + cmd.Y;
            switch (cmd.Kind) {
                case Win32GdiCommandKind.FillRect:
                    compositor.FillRect(new UiRect(dx, dy, Math.Max(0, cmd.Width), Math.Max(0, cmd.Height)), cmd.Argb);
                    break;
                case Win32GdiCommandKind.Rectangle: {
                    UiRect rect = new(dx, dy, Math.Max(0, cmd.Width), Math.Max(0, cmd.Height));
                    compositor.FillRect(rect, cmd.Argb);
                    compositor.DrawRectOutline(rect, cmd.StrokeArgb, 1);
                    break;
                }
                case Win32GdiCommandKind.SetPixel:
                    compositor.FillRect(new UiRect(dx, dy, 1, 1), cmd.Argb);
                    break;
                case Win32GdiCommandKind.TextOut: {
                    if (!cmd.TransparentBg && cmd.Text.Length > 0) {
                        int tw = compositor.MeasureTextWidth(cmd.Text, font13);
                        int th = compositor.MeasureTextHeight(font13);
                        compositor.FillRect(new UiRect(dx, dy, tw, th), cmd.BgArgb);
                    }
                    compositor.DrawText(cmd.Text, dx, dy, font13, cmd.Argb);
                    break;
                }
            }
        }

        compositor.SetClipRect(null);

        if (_sandboxRoot.Length > 0) {
            int small = compositor.ScaleFont(11);
            int h = compositor.MeasureTextHeight(small);
            string badge = $"Win32 GDI Sandbox: {_sandboxRoot}";
            compositor.DrawText(badge, clientBounds.X + 8, clientBounds.Bottom - h - 6, small, TextMutedArgb);
        }
    }
}
