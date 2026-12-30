#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.OS.Execution.Win32;

public sealed class Win32DialogAppDescriptor : IAppDescriptor {
    private readonly int _pid;
    private readonly string _caption;
    private readonly Win32DialogWindowClient _client;

    public Win32DialogAppDescriptor(int pid, string caption, Win32DialogWindowClient client) {
        _pid = pid;
        _caption = string.IsNullOrWhiteSpace(caption) ? "Windows Application" : caption;
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public string AppId => $"yggdrasil.win32.{_pid}";
    public string DisplayName => _caption;
    public string Category => "Windows (PE32+)";
    public bool AllowMultipleInstances => false;
    public int DefaultWidth => 460;
    public int DefaultHeight => 220;
    public int MinWidth => 340;
    public int MinHeight => 180;
    public bool ShowInStartMenu => false;
    public bool ShowOnDesktop => false;

    public IWindowClient CreateClient() => _client;
}

/// <summary>
/// Renders a Windows-style MessageBox dialog opened by a sandboxed PE32+ executable
/// via user32.dll!MessageBoxA / MessageBoxW.
/// </summary>
public sealed class Win32DialogWindowClient : IWindowClient {
    private const uint BgArgb = 0xFF20242Cu;
    private const uint FooterArgb = 0xFF181B22u;
    private const uint AccentArgb = 0xFF0078D7u;
    private const uint AccentHoverArgb = 0xFF1A8CE6u;
    private const uint BorderArgb = 0xFF3E4554u;
    private const uint TextPrimaryArgb = 0xFFF4F6FAu;
    private const uint TextMutedArgb = 0xFF9AA4B6u;

    private readonly string _caption;
    private readonly string _message;
    private readonly string _sandboxRoot;
    private readonly Action<ProcessState, int, string> _onClosed;

    private IWindowHost? _host;
    private UiRect _okBtn;
    private bool _hoverOk;
    private bool _closed;

    public Win32DialogWindowClient(
        string caption,
        string message,
        string sandboxRoot,
        Action<ProcessState, int, string> onClosed
    ) {
        _caption = string.IsNullOrWhiteSpace(caption) ? "Windows Application" : caption;
        _message = message ?? string.Empty;
        _sandboxRoot = sandboxRoot ?? string.Empty;
        _onClosed = onClosed;
    }

    public string Caption => _caption;
    public string Message => _message;

    public void OnOpen(IWindowHost host, UiRect initialClientBounds) {
        _host = host;
        host.SetTitle(_caption);
    }

    public void OnClose() {
        _host = null;
        if (!_closed) {
            _closed = true;
            _onClosed?.Invoke(ProcessState.Exited, 0, "Dialog dismissed.");
        }
    }

    public void OnResized(UiRect newClientBounds) {
        _host?.Invalidate();
    }

    public void Update(UiInputSnapshot input, DateTime localNow, bool isFocused) {
        bool hover = _okBtn.Contains(input.MouseX, input.MouseY);
        if (hover != _hoverOk) {
            _hoverOk = hover;
            _host?.Invalidate();
        }

        if (input.LeftJustPressed && hover) {
            Dismiss();
            return;
        }

        if (isFocused) {
            for (int i = 0; i < input.Keys.Count; i++) {
                ConsoleKey k = input.Keys[i].Key;
                if (k == ConsoleKey.Enter || k == ConsoleKey.Escape) {
                    Dismiss();
                    return;
                }
            }
        }
    }

    public void Render(ICompositor compositor, UiRect clientBounds, bool isFocused) {
        compositor.FillRect(clientBounds, BgArgb);

        int pad = compositor.Scale(18);
        int footerH = compositor.Scale(52);
        UiRect footer = new(clientBounds.X, clientBounds.Bottom - footerH, clientBounds.Width, footerH);
        compositor.FillRect(footer, FooterArgb);
        compositor.FillRect(new UiRect(footer.X, footer.Y, footer.Width, 1), BorderArgb);

        int iconSize = compositor.Scale(32);
        int iconX = clientBounds.X + pad;
        int iconY = clientBounds.Y + pad + 4;
        compositor.FillCircle(iconX + iconSize / 2, iconY + iconSize / 2, iconSize / 2, AccentArgb);
        int iFont = compositor.ScaleFont(16);
        int iw = compositor.MeasureTextWidth("i", iFont);
        int ih = compositor.MeasureTextHeight(iFont);
        compositor.DrawText("i", iconX + (iconSize - iw) / 2, iconY + (iconSize - ih) / 2, iFont, 0xFFFFFFFFu);

        int textX = iconX + iconSize + compositor.Scale(14);
        int textMaxW = Math.Max(40, clientBounds.Right - textX - pad);
        int bodyFont = compositor.ScaleFont(13);
        int smallFont = compositor.ScaleFont(11);
        int lineH = compositor.MeasureTextHeight(bodyFont) + 4;

        List<string> lines = WrapLines(compositor, _message, bodyFont, textMaxW);
        int y = clientBounds.Y + pad;
        for (int i = 0; i < lines.Count && y + lineH <= footer.Y - 22; i++) {
            compositor.DrawText(lines[i], textX, y, bodyFont, TextPrimaryArgb);
            y += lineH;
        }

        string tag = $"Win32 Sandbox: {_sandboxRoot}";
        compositor.DrawText(ClipText(compositor, tag, smallFont, Math.Max(40, clientBounds.Width - pad * 2)), clientBounds.X + pad, footer.Y - compositor.MeasureTextHeight(smallFont) - 8, smallFont, TextMutedArgb);

        int btnW = compositor.Scale(88);
        int btnH = compositor.Scale(30);
        _okBtn = new UiRect(footer.Right - pad - btnW, footer.Y + (footer.Height - btnH) / 2, btnW, btnH);
        compositor.FillRect(_okBtn, _hoverOk ? AccentHoverArgb : AccentArgb);
        compositor.DrawRectOutline(_okBtn, BorderArgb, 1);
        int okW = compositor.MeasureTextWidth("OK", bodyFont);
        int okH = compositor.MeasureTextHeight(bodyFont);
        compositor.DrawText("OK", _okBtn.X + (btnW - okW) / 2, _okBtn.Y + (btnH - okH) / 2, bodyFont, 0xFFFFFFFFu);
    }

    private void Dismiss() {
        if (_closed) {
            return;
        }
        _closed = true;
        _onClosed?.Invoke(ProcessState.Exited, 0, "Dialog OK clicked.");
        _host?.RequestClose();
    }

    private static List<string> WrapLines(ICompositor compositor, string text, int fontSize, int maxWidth) {
        List<string> result = new();
        string[] rawLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < rawLines.Length; i++) {
            string line = rawLines[i];
            if (line.Length == 0 || compositor.MeasureTextWidth(line, fontSize) <= maxWidth) {
                result.Add(line);
                continue;
            }
            string[] words = line.Split(' ');
            string current = string.Empty;
            for (int w = 0; w < words.Length; w++) {
                string candidate = current.Length == 0 ? words[w] : current + " " + words[w];
                if (compositor.MeasureTextWidth(candidate, fontSize) <= maxWidth) {
                    current = candidate;
                } else {
                    if (current.Length > 0) {
                        result.Add(current);
                    }
                    current = words[w];
                }
            }
            if (current.Length > 0) {
                result.Add(current);
            }
        }
        return result;
    }

    private static string ClipText(ICompositor compositor, string text, int fontSize, int maxWidth) {
        if (compositor.MeasureTextWidth(text, fontSize) <= maxWidth) {
            return text;
        }
        int len = text.Length;
        while (len > 1 && compositor.MeasureTextWidth(text.Substring(0, len) + "...", fontSize) > maxWidth) {
            len--;
        }
        return len > 1 ? text.Substring(0, len) + "..." : text;
    }
}
