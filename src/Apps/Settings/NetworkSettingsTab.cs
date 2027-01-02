#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.Apps.Settings;

/// <summary>
/// Network &amp; Internet page controller and renderer for Settings.
/// Uses Contracts only (zero Cosmos dependencies, zero LINQ, zero reflection).
/// </summary>
public sealed class NetworkSettingsTab {
    /* :: :: Constants :: START :: */

    private const string NetworkEnabledKey = @"HKLM\System\Network\Enabled";
    private const string NetworkModeKey = @"HKLM\System\Network\Mode";
    private const string NetworkIpKey = @"HKLM\System\Network\IpAddress";
    private const string NetworkMaskKey = @"HKLM\System\Network\SubnetMask";
    private const string NetworkGatewayKey = @"HKLM\System\Network\Gateway";
    private const string NetworkDnsKey = @"HKLM\System\Network\DnsServers";
    private const string DefaultPingTarget = "10.0.2.2";

    private const uint CardSurfaceArgb = 0xFF2A2A2Eu;
    private const uint ItemSurfaceArgb = 0xFF2D2D32u;
    private const uint ItemHoverArgb = 0xFF3A3A40u;
    private const uint AccentArgb = 0xFF0078D7u;
    private const uint AccentHoverArgb = 0xFF1A8CE6u;
    private const uint BorderArgb = 0xFF424248u;
    private const uint TextPrimaryArgb = 0xFFFFFFFFu;
    private const uint TextSecondaryArgb = 0xFFB8B8C0u;
    private const uint StatusSuccessArgb = 0xFF6CCB5Fu;
    private const uint StatusWarningArgb = 0xFFF2C94Cu;
    private const uint StatusErrorArgb = 0xFFFF6B6Bu;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Types :: START :: */

    public enum FieldId {
        None = 0,
        IpAddress = 1,
        SubnetMask = 2,
        Gateway = 3,
        DnsServers = 4,
        DiagTarget = 5,
    }

    private enum BtnKind {
        ToggleEnabled,
        RenewDhcp,
        ReleaseDhcp,
        ModeDhcp,
        ModeStatic,
        FieldIp,
        FieldMask,
        FieldGateway,
        FieldDns,
        ApplySave,
        FieldDiagTarget,
        RunPing,
        RunDns,
    }

    private readonly record struct TabButton(UiRect Rect, BtnKind Kind);

    /* :: :: Types :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly INetworkService? _network;
    private readonly IRegistryService _registry;
    private readonly Func<bool> _isElevated;
    private readonly Action<string, uint> _setStatus;
    private readonly Action _invalidate;
    private readonly IClipboardService? _clipboard;
    private readonly IContextMenuService? _contextMenu;

    private readonly List<TabButton> _buttons = new();
    private readonly TextEditState _ipEdit = new(15);
    private readonly TextEditState _maskEdit = new(15);
    private readonly TextEditState _gatewayEdit = new(15);
    private readonly TextEditState _dnsEdit = new(63);
    private readonly TextEditState _diagTargetEdit = new(63);

    private FieldId _focusedField = FieldId.IpAddress;
    private NetworkConfigMode _editMode = NetworkConfigMode.Dhcp;
    private int _hoveredIndex = -1;
    private string _diagResult = string.Empty;
    private uint _diagResultColor = TextSecondaryArgb;
    private UiRect _statusCardRect;
    private int _diagHeaderY;
    private int _diagResultY;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public NetworkSettingsTab(
        INetworkService? network,
        IRegistryService registry,
        Func<bool> isElevated,
        Action<string, uint> setStatus,
        Action invalidate,
        IClipboardService? clipboard = null,
        IContextMenuService? contextMenu = null
    ) {
        _network = network;
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _isElevated = isElevated ?? throw new ArgumentNullException(nameof(isElevated));
        _setStatus = setStatus ?? throw new ArgumentNullException(nameof(setStatus));
        _invalidate = invalidate ?? throw new ArgumentNullException(nameof(invalidate));
        _clipboard = clipboard;
        _contextMenu = contextMenu;
        _diagTargetEdit.SetText(DefaultPingTarget);
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public FieldId FocusedField => _focusedField;
    public NetworkConfigMode EditMode => _editMode;
    public string DiagnosticResult => _diagResult;
    public TextEditState IpEdit => _ipEdit;
    public TextEditState MaskEdit => _maskEdit;
    public TextEditState GatewayEdit => _gatewayEdit;
    public TextEditState DnsEdit => _dnsEdit;
    public TextEditState DiagTargetEdit => _diagTargetEdit;

    public void SetEditMode(NetworkConfigMode mode) {
        _editMode = mode;
        _invalidate();
    }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Public Operations :: START :: */

    public void SyncFromService() {
        _hoveredIndex = -1;
        if (_network is null) {
            _editMode = NetworkConfigMode.Dhcp;
            _maskEdit.SetText("255.255.255.0");
            return;
        }

        NetworkStatusSummary status = _network.GetStatus();
        _editMode = status.Mode;
        _ipEdit.SetText(status.IpAddress);
        _maskEdit.SetText(string.IsNullOrWhiteSpace(status.SubnetMask) ? "255.255.255.0" : status.SubnetMask);
        _gatewayEdit.SetText(status.DefaultGateway);
        _dnsEdit.SetText(status.DnsServers.Length > 0 ? string.Join(",", status.DnsServers) : string.Empty);

        if (string.IsNullOrWhiteSpace(_diagTargetEdit.Text)) {
            _diagTargetEdit.SetText(!string.IsNullOrWhiteSpace(status.DefaultGateway) ? status.DefaultGateway : DefaultPingTarget);
        }
    }

    public bool ToggleAdapterEnabled() {
        if (!EnsureServiceAndElevation()) {
            return false;
        }

        NetworkStatusSummary status = _network!.GetStatus();
        bool enableNext = status.State == NetworkConnectionState.Unavailable || status.State == NetworkConnectionState.Disconnected;
        bool ok = _network.SetEnabled(enableNext, out string msg);
        if (ok) {
            _registry.SetBool(NetworkEnabledKey, enableNext);
            PersistRegistry();
            SyncFromService();
        }
        _setStatus(msg, ok ? StatusSuccessArgb : StatusWarningArgb);
        _invalidate();
        return ok;
    }

    public bool RenewDhcp() {
        if (!EnsureServiceAndElevation()) {
            return false;
        }

        bool ok = _network!.RenewDhcp(out string msg);
        if (ok) {
            _registry.SetBool(NetworkEnabledKey, true);
            _registry.SetString(NetworkModeKey, "Dhcp");
            PersistRegistry();
            SyncFromService();
        }
        _setStatus(msg, ok ? StatusSuccessArgb : StatusWarningArgb);
        _invalidate();
        return ok;
    }

    public bool ReleaseDhcp() {
        if (!EnsureServiceAndElevation()) {
            return false;
        }

        bool ok = _network!.ReleaseDhcp(out string msg);
        if (ok) {
            SyncFromService();
        }
        _setStatus(msg, ok ? StatusSuccessArgb : StatusWarningArgb);
        _invalidate();
        return ok;
    }

    public bool ApplyAndSaveConfig() {
        if (!EnsureServiceAndElevation()) {
            return false;
        }

        if (_editMode == NetworkConfigMode.Dhcp) {
            return ApplyDhcpAndSave();
        }
        return ApplyStaticAndSave();
    }

    public NetworkPingReply RunPing() {
        if (_network is null) {
            NetworkPingReply missing = new(false, _diagTargetEdit.Text, string.Empty, 1, 0, "Network service unavailable.");
            SetDiag(missing.Message, StatusErrorArgb);
            return missing;
        }

        string target = _diagTargetEdit.Text.Trim();
        if (target.Length == 0) {
            target = DefaultPingTarget;
            _diagTargetEdit.SetText(target);
        }

        NetworkPingReply reply = _network.PingOnce(target, sequence: 1, timeoutMs: 2000);
        string text = reply.Succeeded
            ? $"Ping {reply.ResolvedIp}: reply in {reply.RoundTripMs} ms"
            : $"Ping {target} failed: {reply.Message}";
        SetDiag(text, reply.Succeeded ? StatusSuccessArgb : StatusWarningArgb);
        return reply;
    }

    public NetworkDnsResult RunDnsLookup() {
        if (_network is null) {
            NetworkDnsResult missing = new(false, _diagTargetEdit.Text, Array.Empty<string>(), string.Empty, "Network service unavailable.");
            SetDiag(missing.Message, StatusErrorArgb);
            return missing;
        }

        string host = _diagTargetEdit.Text.Trim();
        if (host.Length == 0) {
            NetworkDnsResult empty = new(false, string.Empty, Array.Empty<string>(), string.Empty, "Enter a hostname first.");
            SetDiag(empty.Message, StatusWarningArgb);
            return empty;
        }

        NetworkDnsResult result = _network.ResolveHost(host, timeoutMs: 3000);
        string text = result.Succeeded && result.Addresses.Length > 0
            ? $"DNS {result.HostName} -> {string.Join(", ", result.Addresses)}"
            : $"DNS {host} failed: {result.Message}";
        SetDiag(text, result.Succeeded ? StatusSuccessArgb : StatusWarningArgb);
        return result;
    }

    public void RebuildLayout(UiRect content, int scalePercent, Func<int, int> measureH) {
        _buttons.Clear();
        int s(int px) => Math.Max(1, (px * scalePercent + 50) / 100);

        int pad = Math.Min(s(18), Math.Max(4, content.Width / 10));
        int contentW = Math.Max(80, content.Width - pad * 2);
        int x = content.X + pad;
        int gap = s(6);
        int titleH = measureH(20);
        int bodyH = measureH(13);

        int cardY = content.Y + pad + titleH + s(8);
        int cardH = s(18) + (bodyH + s(3)) * 3;
        _statusCardRect = new UiRect(x, cardY, contentW, cardH);

        int btnY = cardY + cardH + s(10);
        int btnH = s(28);
        AddRowButtons(x, btnY, contentW, btnH, gap, new[] {
            BtnKind.ToggleEnabled,
            BtnKind.RenewDhcp,
            BtnKind.ReleaseDhcp,
        });

        int modeY = btnY + btnH + s(8);
        int modeW = Math.Max(60, (contentW - gap) / 2);
        _buttons.Add(new TabButton(new UiRect(x, modeY, modeW, btnH), BtnKind.ModeDhcp));
        _buttons.Add(new TabButton(new UiRect(x + modeW + gap, modeY, contentW - modeW - gap, btnH), BtnKind.ModeStatic));

        int fieldY = modeY + btnH + s(10);
        int fieldH = s(28);
        int colW = Math.Max(40, (contentW - gap) / 2);
        _buttons.Add(new TabButton(new UiRect(x, fieldY, colW, fieldH), BtnKind.FieldIp));
        _buttons.Add(new TabButton(new UiRect(x + colW + gap, fieldY, contentW - colW - gap, fieldH), BtnKind.FieldMask));

        int fieldY2 = fieldY + fieldH + s(6);
        _buttons.Add(new TabButton(new UiRect(x, fieldY2, colW, fieldH), BtnKind.FieldGateway));
        _buttons.Add(new TabButton(new UiRect(x + colW + gap, fieldY2, contentW - colW - gap, fieldH), BtnKind.FieldDns));

        int applyY = fieldY2 + fieldH + s(8);
        _buttons.Add(new TabButton(new UiRect(x, applyY, Math.Min(s(160), contentW), btnH), BtnKind.ApplySave));

        _diagHeaderY = applyY + btnH + s(12);
        int diagY = _diagHeaderY + bodyH + s(5);
        int actionBtnW = Math.Clamp(s(92), 56, Math.Max(56, contentW / 4));
        int diagInputW = Math.Max(60, contentW - actionBtnW * 2 - gap * 2);
        _buttons.Add(new TabButton(new UiRect(x, diagY, diagInputW, fieldH), BtnKind.FieldDiagTarget));
        _buttons.Add(new TabButton(new UiRect(x + diagInputW + gap, diagY, actionBtnW, fieldH), BtnKind.RunPing));
        _buttons.Add(new TabButton(new UiRect(x + diagInputW + gap * 2 + actionBtnW, diagY, actionBtnW, fieldH), BtnKind.RunDns));

        _diagResultY = diagY + fieldH + s(8);
    }

    public bool HandlePointer(UiInputSnapshot input) {
        int nextHover = FindHoveredIndex(input.MouseX, input.MouseY);
        bool changed = false;
        if (nextHover != _hoveredIndex) {
            _hoveredIndex = nextHover;
            changed = true;
        }

        if (input.LeftJustPressed && nextHover >= 0 && nextHover < _buttons.Count) {
            ExecuteButton(_buttons[nextHover].Kind);
            return true;
        }

        if (input.RightJustPressed && _contextMenu is not null && nextHover >= 0 && nextHover < _buttons.Count) {
            FieldId field = ButtonToField(_buttons[nextHover].Kind);
            if (field != FieldId.None) {
                ShowFieldContextMenu(input.MouseX, input.MouseY, field);
                return true;
            }
        }
        return changed;
    }

    public bool HandleKeyInput(IReadOnlyList<UiKeyPress> keys) {
        bool changed = false;
        for (int i = 0; i < keys.Count; i++) {
            UiKeyPress key = keys[i];
            if (key.Key == ConsoleKey.Tab) {
                _focusedField = NextField(_focusedField);
                changed = true;
                continue;
            }

            if (key.Key == ConsoleKey.Enter && _focusedField == FieldId.DiagTarget) {
                RunPing();
                changed = true;
                continue;
            }

            TextEditState? edit = GetEditForField(_focusedField);
            if (edit is not null && edit.HandleKey(
                    key,
                    pasteProvider: () => _clipboard is not null && _clipboard.TryGetText(out string p) ? p : null,
                    copySink: text => _clipboard?.SetText(text),
                    out bool _)) {
                changed = true;
            }
        }
        return changed;
    }

    public void Render(ICompositor compositor, UiRect contentRect) {
        int pad = Math.Min(compositor.Scale(18), Math.Max(4, contentRect.Width / 10));
        int maxW = Math.Max(40, contentRect.Width - pad * 2);
        int titleFont = compositor.ScaleFont(20);
        int bodyFont = compositor.ScaleFont(13);
        int smallFont = compositor.ScaleFont(12);

        compositor.DrawText(ClipText(compositor, "Network & Internet", titleFont, maxW), contentRect.X + pad, contentRect.Y + pad, titleFont, TextPrimaryArgb);
        RenderStatusCard(compositor, bodyFont);

        if (_diagHeaderY > 0) {
            compositor.DrawText("Quick Diagnostics", contentRect.X + pad, _diagHeaderY, bodyFont, TextSecondaryArgb);
        }

        NetworkStatusSummary status = GetSafeStatus();
        for (int i = 0; i < _buttons.Count; i++) {
            RenderButton(compositor, _buttons[i], _hoveredIndex == i, smallFont, status);
        }

        if (_diagResult.Length > 0 && _diagResultY > 0) {
            compositor.DrawText(ClipText(compositor, _diagResult, smallFont, maxW), contentRect.X + pad, _diagResultY, smallFont, _diagResultColor);
        }
    }

    /* :: :: Public Operations :: END :: */
    // //
    /* :: :: Private Helpers :: START :: */

    private bool EnsureServiceAndElevation() {
        if (_network is null) {
            _setStatus("Network service unavailable.", StatusErrorArgb);
            return false;
        }
        if (!_isElevated()) {
            _setStatus("Administrator privilege required to change network settings.", StatusWarningArgb);
            return false;
        }
        return true;
    }

    private bool ApplyDhcpAndSave() {
        string dnsCsv = _dnsEdit.Text.Trim();
        bool ok = _network!.RenewDhcp(out string msg);
        if (ok) {
            _registry.SetBool(NetworkEnabledKey, true);
            _registry.SetString(NetworkModeKey, "Dhcp");
            if (dnsCsv.Length > 0) {
                string[] dns = NetworkProtocolHelpers.ParseDnsServerList(dnsCsv);
                if (dns.Length > 0) {
                    _network.SetDnsServers(dns, out _);
                    _registry.SetString(NetworkDnsKey, string.Join(",", dns));
                }
            }
            PersistRegistry();
            SyncFromService();
        }
        _setStatus(msg, ok ? StatusSuccessArgb : StatusWarningArgb);
        _invalidate();
        return ok;
    }

    private bool ApplyStaticAndSave() {
        string ip = _ipEdit.Text.Trim();
        string mask = string.IsNullOrWhiteSpace(_maskEdit.Text) ? "255.255.255.0" : _maskEdit.Text.Trim();
        string gw = _gatewayEdit.Text.Trim();
        string[] dns = NetworkProtocolHelpers.ParseDnsServerList(_dnsEdit.Text);
        string? primaryDns = dns.Length > 0 ? dns[0] : null;

        bool ok = _network!.ConfigureStaticIpv4(ip, mask, gw, primaryDns, out string msg);
        if (ok) {
            if (dns.Length > 1) {
                _network.SetDnsServers(dns, out _);
            }
            _registry.SetBool(NetworkEnabledKey, true);
            _registry.SetString(NetworkModeKey, "Static");
            _registry.SetString(NetworkIpKey, ip);
            _registry.SetString(NetworkMaskKey, mask);
            _registry.SetString(NetworkGatewayKey, gw);
            _registry.SetString(NetworkDnsKey, dns.Length > 0 ? string.Join(",", dns) : string.Empty);
            PersistRegistry();
            SyncFromService();
        }
        _setStatus(msg, ok ? StatusSuccessArgb : StatusErrorArgb);
        _invalidate();
        return ok;
    }

    private void PersistRegistry() {
        if (!_registry.IsVolatileFallback) {
            _registry.Save();
        }
    }

    private void SetDiag(string message, uint color) {
        _diagResult = message;
        _diagResultColor = color;
        _invalidate();
    }

    private void ExecuteButton(BtnKind kind) {
        switch (kind) {
            case BtnKind.ToggleEnabled:
                ToggleAdapterEnabled();
                break;
            case BtnKind.RenewDhcp:
                RenewDhcp();
                break;
            case BtnKind.ReleaseDhcp:
                ReleaseDhcp();
                break;
            case BtnKind.ModeDhcp:
                _editMode = NetworkConfigMode.Dhcp;
                _invalidate();
                break;
            case BtnKind.ModeStatic:
                _editMode = NetworkConfigMode.Static;
                _invalidate();
                break;
            case BtnKind.ApplySave:
                ApplyAndSaveConfig();
                break;
            case BtnKind.RunPing:
                RunPing();
                break;
            case BtnKind.RunDns:
                RunDnsLookup();
                break;
            default:
                FieldId field = ButtonToField(kind);
                if (field != FieldId.None) {
                    _focusedField = field;
                    _invalidate();
                }
                break;
        }
    }

    private void RenderStatusCard(ICompositor compositor, int bodyFont) {
        if (_statusCardRect.Width <= 0 || _statusCardRect.Height <= 0) {
            return;
        }

        compositor.FillRect(_statusCardRect, CardSurfaceArgb);
        compositor.DrawRectOutline(_statusCardRect, BorderArgb, 1);

        NetworkStatusSummary s = GetSafeStatus();
        uint badgeColor = s.State switch {
            NetworkConnectionState.Connected => StatusSuccessArgb,
            NetworkConnectionState.Configuring => StatusWarningArgb,
            NetworkConnectionState.Disconnected => StatusWarningArgb,
            _ => TextSecondaryArgb,
        };

        int padX = compositor.Scale(12);
        int padY = compositor.Scale(8);
        int lineH = compositor.MeasureTextHeight(bodyFont) + compositor.Scale(3);
        int maxW = Math.Max(20, _statusCardRect.Width - padX * 2);
        int ty = _statusCardRect.Y + padY;

        string adapterLabel = string.IsNullOrWhiteSpace(s.PrimaryAdapterName) ? "No adapter" : s.PrimaryAdapterName;
        string macText = string.IsNullOrWhiteSpace(s.MacAddress) ? "-" : s.MacAddress;
        compositor.DrawText(ClipText(compositor, $"{s.State}  |  {adapterLabel}  ({macText})", bodyFont, maxW), _statusCardRect.X + padX, ty, bodyFont, badgeColor);
        ty += lineH;

        string ipText = string.IsNullOrWhiteSpace(s.IpAddress) ? "-" : s.IpAddress;
        string maskText = string.IsNullOrWhiteSpace(s.SubnetMask) ? "-" : s.SubnetMask;
        string gwText = string.IsNullOrWhiteSpace(s.DefaultGateway) ? "-" : s.DefaultGateway;
        compositor.DrawText(ClipText(compositor, $"IPv4: {ipText}   Mask: {maskText}   GW: {gwText}", bodyFont, maxW), _statusCardRect.X + padX, ty, bodyFont, TextPrimaryArgb);
        ty += lineH;

        string dnsText = s.DnsServers.Length > 0 ? string.Join(", ", s.DnsServers) : "-";
        compositor.DrawText(ClipText(compositor, $"DNS: {dnsText}   Host: {s.HostName}   Mode: {s.Mode}", bodyFont, maxW), _statusCardRect.X + padX, ty, bodyFont, TextSecondaryArgb);
    }

    private void RenderButton(ICompositor compositor, TabButton btn, bool hovered, int font, NetworkStatusSummary status) {
        switch (btn.Kind) {
            case BtnKind.ToggleEnabled: {
                bool isUp = status.State == NetworkConnectionState.Connected || status.State == NetworkConnectionState.Configuring;
                DrawBtn(compositor, btn.Rect, isUp ? "Disable" : "Enable", font, hovered, false);
                break;
            }
            case BtnKind.RenewDhcp:
                DrawBtn(compositor, btn.Rect, "Renew DHCP", font, hovered, false);
                break;
            case BtnKind.ReleaseDhcp:
                DrawBtn(compositor, btn.Rect, "Release", font, hovered, false);
                break;
            case BtnKind.ModeDhcp:
                DrawBtn(compositor, btn.Rect, "Mode: DHCP", font, hovered, _editMode == NetworkConfigMode.Dhcp);
                break;
            case BtnKind.ModeStatic:
                DrawBtn(compositor, btn.Rect, "Mode: Static IPv4", font, hovered, _editMode == NetworkConfigMode.Static);
                break;
            case BtnKind.FieldIp:
                DrawInput(compositor, btn.Rect, "IP: ", _ipEdit, font, _focusedField == FieldId.IpAddress);
                break;
            case BtnKind.FieldMask:
                DrawInput(compositor, btn.Rect, "Mask: ", _maskEdit, font, _focusedField == FieldId.SubnetMask);
                break;
            case BtnKind.FieldGateway:
                DrawInput(compositor, btn.Rect, "GW: ", _gatewayEdit, font, _focusedField == FieldId.Gateway);
                break;
            case BtnKind.FieldDns:
                DrawInput(compositor, btn.Rect, "DNS: ", _dnsEdit, font, _focusedField == FieldId.DnsServers);
                break;
            case BtnKind.ApplySave:
                DrawBtn(compositor, btn.Rect, "Apply & Save", font, hovered, true);
                break;
            case BtnKind.FieldDiagTarget:
                DrawInput(compositor, btn.Rect, "Target: ", _diagTargetEdit, font, _focusedField == FieldId.DiagTarget);
                break;
            case BtnKind.RunPing:
                DrawBtn(compositor, btn.Rect, "Ping", font, hovered, false);
                break;
            case BtnKind.RunDns:
                DrawBtn(compositor, btn.Rect, "DNS Lookup", font, hovered, false);
                break;
        }
    }

    private void ShowFieldContextMenu(int mouseX, int mouseY, FieldId field) {
        _focusedField = field;
        TextEditState? edit = GetEditForField(field);
        if (edit is null || _contextMenu is null) {
            return;
        }
        bool canPaste = _clipboard is not null && _clipboard.TryGetText(out _);
        _contextMenu.Show(mouseX, mouseY, new ContextMenuItem[] {
            new("cut", "Cut", "Ctrl+X", edit.HasSelection && _clipboard is not null, false, () => {
                _clipboard?.SetText(edit.GetSelectedText());
                edit.DeleteSelection();
                _invalidate();
            }),
            new("copy", "Copy", "Ctrl+C", edit.HasSelection && _clipboard is not null, false, () => {
                _clipboard?.SetText(edit.GetSelectedText());
            }),
            new("paste", "Paste", "Ctrl+V", canPaste, false, () => {
                if (_clipboard is not null && _clipboard.TryGetText(out string p)) {
                    edit.InsertText(p);
                    _invalidate();
                }
            }),
            new("selall", "Select All", "Ctrl+A", edit.Text.Length > 0, false, () => {
                edit.SelectAll();
                _invalidate();
            }),
        });
    }

    private void AddRowButtons(int x, int y, int totalW, int height, int gap, BtnKind[] kinds) {
        int avail = Math.Max(kinds.Length, totalW - gap * (kinds.Length - 1));
        int rem = avail;
        int cx = x;
        for (int i = 0; i < kinds.Length; i++) {
            int w = i == kinds.Length - 1 ? Math.Max(16, x + totalW - cx) : Math.Max(16, rem / (kinds.Length - i));
            rem -= w;
            _buttons.Add(new TabButton(new UiRect(cx, y, w, height), kinds[i]));
            cx += w + gap;
        }
    }

    private int FindHoveredIndex(int mouseX, int mouseY) {
        for (int i = 0; i < _buttons.Count; i++) {
            if (_buttons[i].Rect.Contains(mouseX, mouseY)) {
                return i;
            }
        }
        return -1;
    }

    private NetworkStatusSummary GetSafeStatus() {
        if (_network is null) {
            return new NetworkStatusSummary(false, NetworkConnectionState.Unavailable, string.Empty, string.Empty, NetworkConfigMode.Dhcp, string.Empty, string.Empty, string.Empty, Array.Empty<string>(), "yggdrasil", 0, "Network service unavailable.");
        }
        return _network.GetStatus();
    }

    private TextEditState? GetEditForField(FieldId field) {
        return field switch {
            FieldId.IpAddress => _ipEdit,
            FieldId.SubnetMask => _maskEdit,
            FieldId.Gateway => _gatewayEdit,
            FieldId.DnsServers => _dnsEdit,
            FieldId.DiagTarget => _diagTargetEdit,
            _ => null,
        };
    }

    private static FieldId ButtonToField(BtnKind kind) {
        return kind switch {
            BtnKind.FieldIp => FieldId.IpAddress,
            BtnKind.FieldMask => FieldId.SubnetMask,
            BtnKind.FieldGateway => FieldId.Gateway,
            BtnKind.FieldDns => FieldId.DnsServers,
            BtnKind.FieldDiagTarget => FieldId.DiagTarget,
            _ => FieldId.None,
        };
    }

    private static FieldId NextField(FieldId current) {
        return current switch {
            FieldId.IpAddress => FieldId.SubnetMask,
            FieldId.SubnetMask => FieldId.Gateway,
            FieldId.Gateway => FieldId.DnsServers,
            FieldId.DnsServers => FieldId.DiagTarget,
            _ => FieldId.IpAddress,
        };
    }

    private static void DrawBtn(ICompositor compositor, UiRect rect, string label, int font, bool hovered, bool primary) {
        uint fill = primary ? (hovered ? AccentHoverArgb : AccentArgb) : (hovered ? ItemHoverArgb : ItemSurfaceArgb);
        compositor.FillRect(rect, fill);
        compositor.DrawRectOutline(rect, primary ? AccentHoverArgb : BorderArgb, 1);
        int padX = Math.Max(4, compositor.Scale(6));
        string clipped = ClipText(compositor, label, font, Math.Max(12, rect.Width - padX * 2));
        int tx = rect.X + Math.Max(padX, (rect.Width - compositor.MeasureTextWidth(clipped, font)) / 2);
        int ty = rect.Y + Math.Max(0, (rect.Height - compositor.MeasureTextHeight(font)) / 2);
        compositor.DrawText(clipped, tx, ty, font, TextPrimaryArgb);
    }

    private static void DrawInput(ICompositor compositor, UiRect rect, string prefix, TextEditState edit, int font, bool focused) {
        compositor.FillRect(rect, 0xFF141416u);
        compositor.DrawRectOutline(rect, focused ? AccentArgb : BorderArgb, focused ? 2 : 1);
        int pad = compositor.Scale(6);
        int textH = compositor.MeasureTextHeight(font);
        int textY = rect.Y + Math.Max(0, (rect.Height - textH) / 2);
        int prefixW = compositor.MeasureTextWidth(prefix, font);
        int availW = Math.Max(8, rect.Width - pad * 2 - prefixW);
        compositor.DrawText(prefix, rect.X + pad, textY, font, TextSecondaryArgb);
        string shown = ClipText(compositor, edit.Text, font, availW);
        if (shown.Length > 0) {
            compositor.DrawText(shown, rect.X + pad + prefixW, textY, font, TextPrimaryArgb);
        }
        if (focused) {
            int caret = Math.Clamp(edit.CaretIndex, 0, shown.Length);
            int cx = rect.X + pad + prefixW + (caret > 0 ? compositor.MeasureTextWidth(shown.Substring(0, caret), font) : 0);
            compositor.FillRect(new UiRect(Math.Clamp(cx, rect.X + pad, rect.Right - pad), textY, 2, Math.Max(4, textH)), TextPrimaryArgb);
        }
    }

    private static string ClipText(ICompositor compositor, string text, int font, int maxW) {
        if (string.IsNullOrEmpty(text) || maxW <= 0) {
            return string.Empty;
        }
        if (compositor.MeasureTextWidth(text, font) <= maxW) {
            return text;
        }
        int len = text.Length;
        while (len > 1 && compositor.MeasureTextWidth(text.Substring(0, len) + "...", font) > maxW) {
            len--;
        }
        return len > 1 ? text.Substring(0, len) + "..." : text.Substring(0, 1);
    }

    /* :: :: Private Helpers :: END :: */
}
