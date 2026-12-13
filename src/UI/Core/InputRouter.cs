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

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly List<UiKeyPress> _frameKeys = new();
    private int _screenWidth = 1920;
    private int _screenHeight = 1080;
    private bool _wasLeftPressed;
    private bool _wasRightPressed;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Public Methods :: START :: */

    public void ConfigureBounds(int screenWidth, int screenHeight) {
        _screenWidth = Math.Max(1, screenWidth);
        _screenHeight = Math.Max(1, screenHeight);
        MouseManager.SetScreenSize(_screenWidth, _screenHeight);
    }

    public UiInputSnapshot Poll() {
        _frameKeys.Clear();

        int reads = 0;
        while (reads < MaxKeyReadsPerFrame && KeyboardManager.TryReadKey(out KeyEvent? keyEvent)) {
            reads++;
            if (keyEvent is null || keyEvent.Type == KeyEvent.KeyEventType.Break) {
                continue;
            }

            bool shift = (keyEvent.Modifiers & ConsoleModifiers.Shift) != 0 || KeyboardManager.ShiftPressed;
            bool control = (keyEvent.Modifiers & ConsoleModifiers.Control) != 0 || KeyboardManager.ControlPressed;
            bool alt = (keyEvent.Modifiers & ConsoleModifiers.Alt) != 0 || KeyboardManager.AltPressed;
            bool isWinKey = keyEvent.Key == Key.LWin || keyEvent.Key == Key.RWin;

            _frameKeys.Add(
                new UiKeyPress(
                    MapConsoleKey(keyEvent.Key),
                    keyEvent.KeyChar,
                    shift,
                    control,
                    alt,
                    isWinKey
                )
            );
        }

        int mouseX = Math.Clamp(MouseManager.X, 0, _screenWidth - 1);
        int mouseY = Math.Clamp(MouseManager.Y, 0, _screenHeight - 1);
        bool leftPressed = MouseManager.LeftButton;
        bool rightPressed = MouseManager.RightButton;
        bool leftJustPressed = leftPressed && !_wasLeftPressed;
        bool rightJustPressed = rightPressed && !_wasRightPressed;
        int scrollDelta = MouseManager.ScrollDelta;

        if (scrollDelta != 0) {
            MouseManager.ResetScrollDelta();
        }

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
        _frameKeys.Clear();
    }

    /* :: :: Public Methods :: END :: */
    // //
    /* :: :: Key Mapping :: START :: */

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
