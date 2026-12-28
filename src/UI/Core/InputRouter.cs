#nullable enable
using System;
using System.Collections.Generic;
using Cosmos.Kernel.System.Input;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.UI.Core;

public sealed class InputRouter : IInputService {
    /* :: :: Constants :: START :: */

    private const int MaxKeyReadsPerFrame = 256;
    private const int MaxDrainIterations = 2048;
    private const double WinChordWindowMs = 650.0;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly List<UiKeyPress> _frameKeys = new();
    private readonly IKeyDebugLogService? _keyDebugLog;
    private readonly Func<DateTime> _utcNowProvider;
    private int _screenWidth = 1920;
    private int _screenHeight = 1080;
    private bool _wasLeftPressed;
    private bool _wasRightPressed;
    private bool _isWinHeld;
    private bool _isLeftWinDown;
    private bool _isRightWinDown;
    private DateTime _winPressUtc = DateTime.MinValue;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructors :: START :: */

    public InputRouter(IKeyDebugLogService? keyDebugLog = null, Func<DateTime>? utcNowProvider = null) {
        _keyDebugLog = keyDebugLog;
        _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Public Methods :: START :: */

    public void ConfigureBounds(int screenWidth, int screenHeight) {
        _screenWidth = Math.Max(1, screenWidth);
        _screenHeight = Math.Max(1, screenHeight);
        MouseManager.SetScreenSize(_screenWidth, _screenHeight);
    }

    public UiInputSnapshot Poll() {
        _frameKeys.Clear();
        DateTime nowUtc = _utcNowProvider();

        // Guard against stuck Win state when Cosmos/host omits a Break scan code.
        if (_isWinHeld && _winPressUtc != DateTime.MinValue && (nowUtc - _winPressUtc).TotalMilliseconds > WinChordWindowMs) {
            _isWinHeld = false;
            _isLeftWinDown = false;
            _isRightWinDown = false;
        }

        int reads = 0;
        while (reads < MaxKeyReadsPerFrame && KeyboardManager.TryReadKey(out KeyEvent? keyEvent)) {
            reads++;
            if (keyEvent is null) {
                continue;
            }

            bool isRelease = keyEvent.Type == KeyEvent.KeyEventType.Break;
            bool isShift = (keyEvent.Modifiers & ConsoleModifiers.Shift) != 0 || KeyboardManager.ShiftPressed;
            bool isControl = (keyEvent.Modifiers & ConsoleModifiers.Control) != 0 || KeyboardManager.ControlPressed;
            bool isAlt = (keyEvent.Modifiers & ConsoleModifiers.Alt) != 0 || KeyboardManager.AltPressed;
            ConsoleKey mappedKey = MapConsoleKey(keyEvent.Key);
            string keyName = MapKeyName(keyEvent.Key);

            bool isWinPhysical = keyEvent.Key == Key.LWin || keyEvent.Key == Key.RWin;
            if (isWinPhysical) {
                if (isRelease) {
                    if (keyEvent.Key == Key.LWin) {
                        _isLeftWinDown = false;
                    } else {
                        _isRightWinDown = false;
                    }
                    _isWinHeld = _isLeftWinDown || _isRightWinDown;
                    _keyDebugLog?.RecordKeyEvent(keyName, mappedKey, '\0', true, isShift, isControl, isAlt, true);
                } else {
                    bool alreadyDown = _isWinHeld && _winPressUtc != DateTime.MinValue && (nowUtc - _winPressUtc).TotalMilliseconds <= WinChordWindowMs;
                    if (keyEvent.Key == Key.LWin) {
                        _isLeftWinDown = true;
                    } else {
                        _isRightWinDown = true;
                    }
                    _isWinHeld = true;
                    _winPressUtc = nowUtc;
                    _keyDebugLog?.RecordKeyEvent(keyName, mappedKey, '\0', false, isShift, isControl, isAlt, true);

                    // Emit bare Win immediately on first Make so Start Menu always responds even
                    // if the hypervisor or Cosmos does not deliver a Break scan code.
                    if (!alreadyDown) {
                        _frameKeys.Add(new UiKeyPress(mappedKey, '\0', isShift, isControl, isAlt, true));
                    }
                }
                continue;
            }

            if (isRelease) {
                _keyDebugLog?.RecordKeyEvent(keyName, mappedKey, keyEvent.KeyChar, true, isShift, isControl, isAlt, _isWinHeld);
                continue;
            }

            // If Ctrl or Alt is held, do not let a lingering Win window hijack Ctrl/Alt shortcuts.
            if (_isWinHeld && (isControl || isAlt)) {
                _isWinHeld = false;
                _isLeftWinDown = false;
                _isRightWinDown = false;
            }

            bool isWinChord = false;
            if (_isWinHeld) {
                if (_winPressUtc != DateTime.MinValue && (nowUtc - _winPressUtc).TotalMilliseconds <= WinChordWindowMs) {
                    isWinChord = true;
                } else {
                    _isWinHeld = false;
                    _isLeftWinDown = false;
                    _isRightWinDown = false;
                }
            }

            _keyDebugLog?.RecordKeyEvent(keyName, mappedKey, keyEvent.KeyChar, false, isShift, isControl, isAlt, isWinChord);

            // Pure modifier keys are logged above for live keyboard visualization,
            // but should not enter the text/shortcut key stream.
            if (IsPureModifier(keyEvent.Key)) {
                continue;
            }

            _frameKeys.Add(
                new UiKeyPress(
                    mappedKey,
                    keyEvent.KeyChar,
                    isShift,
                    isControl,
                    isAlt,
                    isWinChord
                )
            );
        }

        _keyDebugLog?.UpdateLiveModifiers(
            KeyboardManager.ShiftPressed,
            KeyboardManager.ControlPressed,
            KeyboardManager.AltPressed,
            _isWinHeld,
            KeyboardManager.CapsLock,
            KeyboardManager.NumLock,
            KeyboardManager.ScrollLock
        );

        int mouseX = Math.Clamp(MouseManager.X, 0, _screenWidth - 1);
        int mouseY = Math.Clamp(MouseManager.Y, 0, _screenHeight - 1);
        bool leftPressed = MouseManager.LeftButton;
        bool rightPressed = MouseManager.RightButton;
        bool leftJustPressed = leftPressed && !_wasLeftPressed;
        bool rightJustPressed = rightPressed && !_wasRightPressed;
        // Cosmos PS/2 MouseManager.ScrollDelta reports +1 for wheel down and -1 for wheel up.
        // Negate here to normalize UiInputSnapshot.ScrollDelta to Windows convention (+ = up, - = down).
        int rawScrollDelta = MouseManager.ScrollDelta;
        if (rawScrollDelta != 0) {
            MouseManager.ResetScrollDelta();
        }
        int scrollDelta = -rawScrollDelta;

        _wasLeftPressed = leftPressed;
        _wasRightPressed = rightPressed;

        UiKeyPress[] keysSnapshot = _frameKeys.Count == 0
            ? Array.Empty<UiKeyPress>()
            : _frameKeys.ToArray();

        return new UiInputSnapshot(
            mouseX,
            mouseY,
            leftPressed,
            leftJustPressed,
            rightPressed,
            rightJustPressed,
            scrollDelta,
            KeyboardManager.CapsLock,
            keysSnapshot
        );
    }

    public void DrainQueues() {
        int drained = 0;
        while (drained < MaxDrainIterations && KeyboardManager.TryReadKey(out _)) {
            drained++;
        }
        MouseManager.ResetScrollDelta();
        _wasLeftPressed = MouseManager.LeftButton;
        _wasRightPressed = MouseManager.RightButton;
        _isWinHeld = false;
        _isLeftWinDown = false;
        _isRightWinDown = false;
        _winPressUtc = DateTime.MinValue;
        _frameKeys.Clear();
    }

    /* :: :: Public Methods :: END :: */
    // //
    /* :: :: Key Mapping :: START :: */

    private static bool IsPureModifier(Key key) {
        return key == Key.LShift
            || key == Key.RShift
            || key == Key.LCtrl
            || key == Key.RCtrl
            || key == Key.LAlt
            || key == Key.RAlt
            || key == Key.AltGr
            || key == Key.LWin
            || key == Key.RWin;
    }

    private static string MapKeyName(Key key) {
        return key switch {
            Key.NoName => "Unknown",
            Key.Escape => "Esc",
            Key.PrintScreen => "PrtSc",
            Key.ScrollLock => "ScrLk",
            Key.PauseBreak => "Pause",
            Key.Backquote => "`",
            Key.D0 => "0",
            Key.D1 => "1",
            Key.D2 => "2",
            Key.D3 => "3",
            Key.D4 => "4",
            Key.D5 => "5",
            Key.D6 => "6",
            Key.D7 => "7",
            Key.D8 => "8",
            Key.D9 => "9",
            Key.Minus => "-",
            Key.Equal => "=",
            Key.Backslash => "\\",
            Key.Backspace => "Backspace",
            Key.Spacebar => "Space",
            Key.LBracket => "[",
            Key.RBracket => "]",
            Key.Semicolon => ";",
            Key.Apostrophe => "'",
            Key.Comma => ",",
            Key.Period => ".",
            Key.Slash => "/",
            Key.CapsLock => "CapsLock",
            Key.LShift => "LShift",
            Key.RShift => "RShift",
            Key.LCtrl => "LCtrl",
            Key.RCtrl => "RCtrl",
            Key.LAlt => "LAlt",
            Key.RAlt => "RAlt",
            Key.AltGr => "AltGr",
            Key.LWin => "LWin",
            Key.RWin => "RWin",
            Key.Menu => "Menu",
            Key.Insert => "Ins",
            Key.Home => "Home",
            Key.PageUp => "PgUp",
            Key.Delete => "Del",
            Key.End => "End",
            Key.PageDown => "PgDn",
            Key.UpArrow => "Up",
            Key.DownArrow => "Down",
            Key.LeftArrow => "Left",
            Key.RightArrow => "Right",
            Key.NumLock => "NumLock",
            Key.NumDivide => "Num/",
            Key.NumMultiply => "Num*",
            Key.NumMinus => "Num-",
            Key.NumPlus => "Num+",
            Key.NumPeriod => "Num.",
            Key.NumEnter => "NumEnter",
            Key.Num0 => "Num0",
            Key.Num1 => "Num1",
            Key.Num2 => "Num2",
            Key.Num3 => "Num3",
            Key.Num4 => "Num4",
            Key.Num5 => "Num5",
            Key.Num6 => "Num6",
            Key.Num7 => "Num7",
            Key.Num8 => "Num8",
            Key.Num9 => "Num9",
            _ => key.ToString(),
        };
    }

    private static ConsoleKey MapConsoleKey(Key key) {
        return key switch {
            Key.Escape => ConsoleKey.Escape,
            Key.F1 => ConsoleKey.F1,
            Key.F2 => ConsoleKey.F2,
            Key.F3 => ConsoleKey.F3,
            Key.F4 => ConsoleKey.F4,
            Key.F5 => ConsoleKey.F5,
            Key.F6 => ConsoleKey.F6,
            Key.F7 => ConsoleKey.F7,
            Key.F8 => ConsoleKey.F8,
            Key.F9 => ConsoleKey.F9,
            Key.F10 => ConsoleKey.F10,
            Key.F11 => ConsoleKey.F11,
            Key.F12 => ConsoleKey.F12,
            Key.PrintScreen => ConsoleKey.PrintScreen,
            Key.PauseBreak => ConsoleKey.Pause,
            Key.D0 => ConsoleKey.D0,
            Key.D1 => ConsoleKey.D1,
            Key.D2 => ConsoleKey.D2,
            Key.D3 => ConsoleKey.D3,
            Key.D4 => ConsoleKey.D4,
            Key.D5 => ConsoleKey.D5,
            Key.D6 => ConsoleKey.D6,
            Key.D7 => ConsoleKey.D7,
            Key.D8 => ConsoleKey.D8,
            Key.D9 => ConsoleKey.D9,
            Key.Backspace => ConsoleKey.Backspace,
            Key.Tab => ConsoleKey.Tab,
            Key.Enter => ConsoleKey.Enter,
            Key.NumEnter => ConsoleKey.Enter,
            Key.Spacebar => ConsoleKey.Spacebar,
            Key.A => ConsoleKey.A,
            Key.B => ConsoleKey.B,
            Key.C => ConsoleKey.C,
            Key.D => ConsoleKey.D,
            Key.E => ConsoleKey.E,
            Key.F => ConsoleKey.F,
            Key.G => ConsoleKey.G,
            Key.H => ConsoleKey.H,
            Key.I => ConsoleKey.I,
            Key.J => ConsoleKey.J,
            Key.K => ConsoleKey.K,
            Key.L => ConsoleKey.L,
            Key.M => ConsoleKey.M,
            Key.N => ConsoleKey.N,
            Key.O => ConsoleKey.O,
            Key.P => ConsoleKey.P,
            Key.Q => ConsoleKey.Q,
            Key.R => ConsoleKey.R,
            Key.S => ConsoleKey.S,
            Key.T => ConsoleKey.T,
            Key.U => ConsoleKey.U,
            Key.V => ConsoleKey.V,
            Key.W => ConsoleKey.W,
            Key.X => ConsoleKey.X,
            Key.Y => ConsoleKey.Y,
            Key.Z => ConsoleKey.Z,
            Key.LWin => ConsoleKey.LeftWindows,
            Key.RWin => ConsoleKey.RightWindows,
            Key.Menu => ConsoleKey.Applications,
            Key.Insert => ConsoleKey.Insert,
            Key.Home => ConsoleKey.Home,
            Key.PageUp => ConsoleKey.PageUp,
            Key.Delete => ConsoleKey.Delete,
            Key.End => ConsoleKey.End,
            Key.PageDown => ConsoleKey.PageDown,
            Key.UpArrow => ConsoleKey.UpArrow,
            Key.DownArrow => ConsoleKey.DownArrow,
            Key.LeftArrow => ConsoleKey.LeftArrow,
            Key.RightArrow => ConsoleKey.RightArrow,
            Key.Num0 => ConsoleKey.NumPad0,
            Key.Num1 => ConsoleKey.NumPad1,
            Key.Num2 => ConsoleKey.NumPad2,
            Key.Num3 => ConsoleKey.NumPad3,
            Key.Num4 => ConsoleKey.NumPad4,
            Key.Num5 => ConsoleKey.NumPad5,
            Key.Num6 => ConsoleKey.NumPad6,
            Key.Num7 => ConsoleKey.NumPad7,
            Key.Num8 => ConsoleKey.NumPad8,
            Key.Num9 => ConsoleKey.NumPad9,
            Key.NumDivide => ConsoleKey.Divide,
            Key.NumMultiply => ConsoleKey.Multiply,
            Key.NumMinus => ConsoleKey.Subtract,
            Key.NumPlus => ConsoleKey.Add,
            Key.NumPeriod => ConsoleKey.Decimal,
            Key.Minus => ConsoleKey.OemMinus,
            Key.Equal => ConsoleKey.OemPlus,
            Key.LBracket => ConsoleKey.Oem4,
            Key.RBracket => ConsoleKey.Oem6,
            Key.Backslash => ConsoleKey.Oem5,
            Key.Semicolon => ConsoleKey.Oem1,
            Key.Apostrophe => ConsoleKey.Oem7,
            Key.Comma => ConsoleKey.OemComma,
            Key.Period => ConsoleKey.OemPeriod,
            Key.Slash => ConsoleKey.Oem2,
            Key.Backquote => ConsoleKey.Oem3,
            _ => ConsoleKey.None,
        };
    }

    /* :: :: Key Mapping :: END :: */
}
