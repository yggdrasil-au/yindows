#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.UI.Core;

/// <summary>
/// Thread-safe-enough single-core live keyboard event and shortcut logger with
/// independent bounded buffers (200 entries each) and a 450 ms key highlight window.
/// </summary>
public sealed class KeyDebugLogService : IKeyDebugLogService {
    /* :: :: Constants :: START :: */

    public const int MaxEntries = 200;
    public const double HighlightDurationMs = 450.0;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly Func<DateTime> _utcNowProvider;
    private readonly List<KeyDebugLogEntry> _keyPresses = new();
    private readonly List<KeyComboLogEntry> _combos = new();
    private readonly Dictionary<string, DateTime> _highlightExpiryUtc = new(StringComparer.OrdinalIgnoreCase);

    private long _nextKeySeq = 1;
    private long _nextComboSeq = 1;
    private long _keyPressVersion;
    private long _comboVersion;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructors :: START :: */

    public KeyDebugLogService(Func<DateTime>? utcNowProvider = null) {
        _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public long KeyPressVersion => _keyPressVersion;
    public long ComboVersion => _comboVersion;
    public bool CapsLockActive { get; private set; }
    public bool NumLockActive { get; private set; }
    public bool ScrollLockActive { get; private set; }
    public bool IsShiftHeld { get; private set; }
    public bool IsControlHeld { get; private set; }
    public bool IsAltHeld { get; private set; }
    public bool IsWinHeld { get; private set; }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Recording :: START :: */

    public void RecordKeyEvent(
        string keyName,
        ConsoleKey consoleKey,
        char keyChar,
        bool isRelease,
        bool shift,
        bool control,
        bool alt,
        bool winKey
    ) {
        if (string.IsNullOrWhiteSpace(keyName)) {
            return;
        }

        DateTime now = _utcNowProvider();
        string normalizedName = keyName.Trim();

        if (!isRelease) {
            _highlightExpiryUtc[normalizedName] = now.AddMilliseconds(HighlightDurationMs);
        }

        string display = FormatKeyDisplay(normalizedName, keyChar, isRelease, shift, control, alt, winKey);
        _keyPresses.Add(new KeyDebugLogEntry(
            _nextKeySeq++,
            now,
            normalizedName,
            consoleKey,
            keyChar,
            isRelease,
            shift,
            control,
            alt,
            winKey,
            display
        ));

        if (_keyPresses.Count > MaxEntries) {
            _keyPresses.RemoveAt(0);
        }
        _keyPressVersion++;

        // Automatically record raw modifier chords even before OS shortcut handling so
        // users can see host-blocked or unhandled combinations in the Combos pane.
        bool hasModifier = shift || control || alt || winKey;
        if (!isRelease && hasModifier && !IsPureModifierKey(normalizedName)) {
            string comboText = FormatComboText(normalizedName, shift, control, alt, winKey);
            RecordCombination(comboText, "Detected", handledByOs: false);
        }
    }

    public void RecordCombination(string combination, string actionLabel, bool handledByOs) {
        if (string.IsNullOrWhiteSpace(combination)) {
            return;
        }

        DateTime now = _utcNowProvider();
        string trimmedCombo = combination.Trim();
        string trimmedAction = string.IsNullOrWhiteSpace(actionLabel) ? "Detected" : actionLabel.Trim();

        // If the previous entry is the exact same raw auto-detected chord within 50 ms
        // and the caller is now upgrading it to handledByOs=true, update it in place.
        if (handledByOs && _combos.Count > 0) {
            KeyComboLogEntry last = _combos[_combos.Count - 1];
            if (!last.HandledByOs
                && string.Equals(last.Combination, trimmedCombo, StringComparison.OrdinalIgnoreCase)
                && Math.Abs((now - last.TimestampUtc).TotalMilliseconds) <= 100.0) {
                _combos[_combos.Count - 1] = last with {
                    ActionLabel = trimmedAction,
                    HandledByOs = true,
                };
                _comboVersion++;
                return;
            }
        }

        _combos.Add(new KeyComboLogEntry(
            _nextComboSeq++,
            now,
            trimmedCombo,
            trimmedAction,
            handledByOs
        ));

        if (_combos.Count > MaxEntries) {
            _combos.RemoveAt(0);
        }
        _comboVersion++;
    }

    public void UpdateLiveModifiers(
        bool shiftHeld,
        bool controlHeld,
        bool altHeld,
        bool winHeld,
        bool capsLock,
        bool numLock,
        bool scrollLock
    ) {
        IsShiftHeld = shiftHeld;
        IsControlHeld = controlHeld;
        IsAltHeld = altHeld;
        IsWinHeld = winHeld;
        CapsLockActive = capsLock;
        NumLockActive = numLock;
        ScrollLockActive = scrollLock;
    }

    /* :: :: Recording :: END :: */
    // //
    /* :: :: Query & Clear :: START :: */

    public bool IsKeyHighlighted(string keyName) {
        if (string.IsNullOrWhiteSpace(keyName)) {
            return false;
        }

        if (_highlightExpiryUtc.TryGetValue(keyName, out DateTime expiresAt)) {
            if (_utcNowProvider() <= expiresAt) {
                return true;
            }
            _highlightExpiryUtc.Remove(keyName);
        }

        return false;
    }

    public IReadOnlyList<string> GetHighlightedKeys() {
        DateTime now = _utcNowProvider();
        List<string> active = new();
        List<string>? expired = null;

        foreach (KeyValuePair<string, DateTime> kvp in _highlightExpiryUtc) {
            if (now <= kvp.Value) {
                active.Add(kvp.Key);
            } else {
                expired ??= new List<string>();
                expired.Add(kvp.Key);
            }
        }

        if (expired is not null) {
            for (int i = 0; i < expired.Count; i++) {
                _highlightExpiryUtc.Remove(expired[i]);
            }
        }

        return active;
    }

    public IReadOnlyList<KeyDebugLogEntry> GetKeyPressEntries() {
        return _keyPresses.Count == 0 ? Array.Empty<KeyDebugLogEntry>() : _keyPresses.ToArray();
    }

    public IReadOnlyList<KeyComboLogEntry> GetComboEntries() {
        return _combos.Count == 0 ? Array.Empty<KeyComboLogEntry>() : _combos.ToArray();
    }

    public void ClearKeyPressLog() {
        _keyPresses.Clear();
        _keyPressVersion++;
    }

    public void ClearComboLog() {
        _combos.Clear();
        _comboVersion++;
    }

    /* :: :: Query & Clear :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    public static string FormatComboText(string keyName, bool shift, bool control, bool alt, bool winKey) {
        List<string> parts = new(5);
        if (winKey) {
            parts.Add("Win");
        }
        if (control) {
            parts.Add("Ctrl");
        }
        if (alt) {
            parts.Add("Alt");
        }
        if (shift) {
            parts.Add("Shift");
        }
        parts.Add(keyName);
        return string.Join("+", parts);
    }

    private static string FormatKeyDisplay(
        string keyName,
        char keyChar,
        bool isRelease,
        bool shift,
        bool control,
        bool alt,
        bool winKey
    ) {
        string dir = isRelease ? "UP  " : "DOWN";
        string charTag = keyChar >= ' ' && keyChar <= '~' ? $" '{keyChar}'" : string.Empty;
        string mods = string.Empty;
        if (winKey) {
            mods += "W";
        }
        if (control) {
            mods += "C";
        }
        if (alt) {
            mods += "A";
        }
        if (shift) {
            mods += "S";
        }
        string modTag = mods.Length > 0 ? $" [{mods}]" : string.Empty;
        return $"{dir} {keyName}{charTag}{modTag}";
    }

    private static bool IsPureModifierKey(string keyName) {
        return string.Equals(keyName, "LShift", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyName, "RShift", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyName, "LCtrl", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyName, "RCtrl", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyName, "LAlt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyName, "RAlt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyName, "AltGr", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyName, "LWin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(keyName, "RWin", StringComparison.OrdinalIgnoreCase);
    }

    /* :: :: Helpers :: END :: */
}
