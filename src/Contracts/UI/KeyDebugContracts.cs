#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.UI;

/// <summary>
/// Represents a single raw keyboard press or release event recorded by the key logger.
/// </summary>
public sealed record KeyDebugLogEntry(
    long Sequence,
    DateTime TimestampUtc,
    string KeyName,
    ConsoleKey ConsoleKey,
    char KeyChar,
    bool IsRelease,
    bool Shift,
    bool Control,
    bool Alt,
    bool WinKey,
    string DisplayText
);

/// <summary>
/// Represents a detected keyboard chord or shortcut combination recorded by the key logger.
/// </summary>
public sealed record KeyComboLogEntry(
    long Sequence,
    DateTime TimestampUtc,
    string Combination,
    string ActionLabel,
    bool HandledByOs
);

/// <summary>
/// Shared live keyboard logger service consumed by the Keyboard Debugger app,
/// InputRouter, and UiSessionHost shortcut dispatcher.
/// </summary>
public interface IKeyDebugLogService {
    long KeyPressVersion { get; }
    long ComboVersion { get; }
    bool CapsLockActive { get; }
    bool NumLockActive { get; }
    bool ScrollLockActive { get; }
    bool IsShiftHeld { get; }
    bool IsControlHeld { get; }
    bool IsAltHeld { get; }
    bool IsWinHeld { get; }

    void RecordKeyEvent(
        string keyName,
        ConsoleKey consoleKey,
        char keyChar,
        bool isRelease,
        bool shift,
        bool control,
        bool alt,
        bool winKey
    );

    void RecordCombination(string combination, string actionLabel, bool handledByOs);

    void UpdateLiveModifiers(
        bool shiftHeld,
        bool controlHeld,
        bool altHeld,
        bool winHeld,
        bool capsLock,
        bool numLock,
        bool scrollLock
    );

    bool IsKeyHighlighted(string keyName);
    IReadOnlyList<string> GetHighlightedKeys();
    IReadOnlyList<KeyDebugLogEntry> GetKeyPressEntries();
    IReadOnlyList<KeyComboLogEntry> GetComboEntries();
    void ClearKeyPressLog();
    void ClearComboLog();
}
