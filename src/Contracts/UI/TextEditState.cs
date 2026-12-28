#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.UI;

/// <summary>
/// Reusable single-line text editor state with caret navigation, word jumps,
/// selection anchor, bounded undo/redo stack, clipboard integration, and
/// masked-password copy/cut suppression.
/// </summary>
public sealed class TextEditState {
    /* :: :: Constants :: START :: */

    private const int MaxUndoEntries = 32;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Fields :: START :: */

    private readonly List<string> _undoStack = new();
    private readonly List<string> _redoStack = new();
    private string _text = string.Empty;
    private int _caretIndex;
    private int _selectionAnchor;

    /* :: :: Fields :: END :: */
    // //
    /* :: :: Constructor :: START :: */

    public TextEditState(int maxLength = 256, bool isPassword = false, string initialText = "") {
        MaxLength = Math.Max(1, maxLength);
        IsPassword = isPassword;
        if (!string.IsNullOrEmpty(initialText)) {
            _text = initialText.Length > MaxLength ? initialText.Substring(0, MaxLength) : initialText;
            _caretIndex = _text.Length;
            _selectionAnchor = _caretIndex;
        }
    }

    /* :: :: Constructor :: END :: */
    // //
    /* :: :: Properties :: START :: */

    public string Text => _text;
    public int CaretIndex => _caretIndex;
    public int SelectionAnchor => _selectionAnchor;
    public bool HasSelection => _caretIndex != _selectionAnchor;
    public int SelectionStart => Math.Min(_caretIndex, _selectionAnchor);
    public int SelectionLength => Math.Abs(_caretIndex - _selectionAnchor);
    public int MaxLength { get; }
    public bool IsPassword { get; }
    public bool CanUndo => !IsPassword && _undoStack.Count > 0;
    public bool CanRedo => !IsPassword && _redoStack.Count > 0;

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Operations :: START :: */

    public void SetText(string? text, bool recordUndo = false) {
        string next = text ?? string.Empty;
        if (next.Length > MaxLength) {
            next = next.Substring(0, MaxLength);
        }
        if (recordUndo && !string.Equals(_text, next, StringComparison.Ordinal)) {
            PushUndoSnapshot();
        }
        _text = next;
        _caretIndex = _text.Length;
        _selectionAnchor = _caretIndex;
    }

    public void Clear(bool recordUndo = false) {
        SetText(string.Empty, recordUndo);
        if (!recordUndo) {
            _undoStack.Clear();
            _redoStack.Clear();
        }
    }

    public void SetCaret(int index, bool extendSelection = false) {
        int clamped = Math.Clamp(index, 0, _text.Length);
        _caretIndex = clamped;
        if (!extendSelection) {
            _selectionAnchor = clamped;
        }
    }

    public void SelectAll() {
        _selectionAnchor = 0;
        _caretIndex = _text.Length;
    }

    public string GetSelectedText() {
        if (!HasSelection) {
            return string.Empty;
        }
        return _text.Substring(SelectionStart, SelectionLength);
    }

    public bool DeleteSelection() {
        if (!HasSelection) {
            return false;
        }
        PushUndoSnapshot();
        DeleteSelectionInternal();
        return true;
    }

    public bool InsertText(string? inserted) {
        if (string.IsNullOrEmpty(inserted)) {
            return false;
        }

        // Sanitize control chars and newlines for single-line input.
        char[] filtered = new char[inserted.Length];
        int count = 0;
        for (int i = 0; i < inserted.Length; i++) {
            char ch = inserted[i];
            if (ch >= ' ' && ch <= '~') {
                filtered[count++] = ch;
            }
        }
        if (count == 0) {
            return false;
        }

        int avail = MaxLength - (_text.Length - SelectionLength);
        if (avail <= 0) {
            return false;
        }
        int take = Math.Min(count, avail);
        string piece = new(filtered, 0, take);

        PushUndoSnapshot();
        if (HasSelection) {
            DeleteSelectionInternal();
        }
        _text = _text.Insert(_caretIndex, piece);
        _caretIndex += piece.Length;
        _selectionAnchor = _caretIndex;
        return true;
    }

    public bool Undo() {
        if (!CanUndo) {
            return false;
        }
        _redoStack.Add(_text);
        if (_redoStack.Count > MaxUndoEntries) {
            _redoStack.RemoveAt(0);
        }
        _text = _undoStack[_undoStack.Count - 1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _caretIndex = _text.Length;
        _selectionAnchor = _caretIndex;
        return true;
    }

    public bool Redo() {
        if (!CanRedo) {
            return false;
        }
        _undoStack.Add(_text);
        if (_undoStack.Count > MaxUndoEntries) {
            _undoStack.RemoveAt(0);
        }
        _text = _redoStack[_redoStack.Count - 1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        _caretIndex = _text.Length;
        _selectionAnchor = _caretIndex;
        return true;
    }

    /// <summary>
    /// Handles a key press for text editing. Returns true if the key was consumed
    /// by this edit control; sets textChanged when the text buffer mutated.
    /// </summary>
    public bool HandleKey(
        UiKeyPress key,
        Func<string?>? pasteProvider,
        Action<string>? copySink,
        out bool textChanged
    ) {
        textChanged = false;

        if (key.Control && !key.Alt && !key.IsWinKey) {
            switch (key.Key) {
                case ConsoleKey.A:
                    SelectAll();
                    return true;
                case ConsoleKey.C:
                    if (!IsPassword && HasSelection && copySink is not null) {
                        copySink(GetSelectedText());
                    }
                    return true;
                case ConsoleKey.X:
                    if (!IsPassword && HasSelection) {
                        copySink?.Invoke(GetSelectedText());
                        textChanged = DeleteSelection();
                    }
                    return true;
                case ConsoleKey.V:
                    if (pasteProvider is not null) {
                        string? pasted = pasteProvider();
                        if (!string.IsNullOrEmpty(pasted)) {
                            textChanged = InsertText(pasted);
                        }
                    }
                    return true;
                case ConsoleKey.Z:
                    textChanged = Undo();
                    return true;
                case ConsoleKey.Y:
                    textChanged = Redo();
                    return true;
                case ConsoleKey.Backspace:
                    if (HasSelection) {
                        textChanged = DeleteSelection();
                    } else if (_caretIndex > 0) {
                        int wordStart = FindWordLeft(_text, _caretIndex);
                        PushUndoSnapshot();
                        _text = _text.Remove(wordStart, _caretIndex - wordStart);
                        _caretIndex = wordStart;
                        _selectionAnchor = _caretIndex;
                        textChanged = true;
                    }
                    return true;
                case ConsoleKey.LeftArrow:
                    SetCaret(FindWordLeft(_text, _caretIndex), extendSelection: key.Shift);
                    return true;
                case ConsoleKey.RightArrow:
                    SetCaret(FindWordRight(_text, _caretIndex), extendSelection: key.Shift);
                    return true;
            }
            return false;
        }

        if (key.Alt || key.IsWinKey) {
            return false;
        }

        switch (key.Key) {
            case ConsoleKey.LeftArrow:
                if (!key.Shift && HasSelection) {
                    SetCaret(SelectionStart, extendSelection: false);
                } else {
                    SetCaret(_caretIndex - 1, extendSelection: key.Shift);
                }
                return true;
            case ConsoleKey.RightArrow:
                if (!key.Shift && HasSelection) {
                    SetCaret(SelectionStart + SelectionLength, extendSelection: false);
                } else {
                    SetCaret(_caretIndex + 1, extendSelection: key.Shift);
                }
                return true;
            case ConsoleKey.Home:
                SetCaret(0, extendSelection: key.Shift);
                return true;
            case ConsoleKey.End:
                SetCaret(_text.Length, extendSelection: key.Shift);
                return true;
            case ConsoleKey.Backspace:
                if (HasSelection) {
                    textChanged = DeleteSelection();
                } else if (_caretIndex > 0) {
                    PushUndoSnapshot();
                    _text = _text.Remove(_caretIndex - 1, 1);
                    _caretIndex--;
                    _selectionAnchor = _caretIndex;
                    textChanged = true;
                }
                return true;
            case ConsoleKey.Delete:
                if (HasSelection) {
                    textChanged = DeleteSelection();
                } else if (_caretIndex < _text.Length) {
                    PushUndoSnapshot();
                    _text = _text.Remove(_caretIndex, 1);
                    _selectionAnchor = _caretIndex;
                    textChanged = true;
                }
                return true;
            default:
                if (key.KeyChar >= ' ' && key.KeyChar <= '~') {
                    textChanged = InsertText(key.KeyChar.ToString());
                    return true;
                }
                return false;
        }
    }

    /* :: :: Operations :: END :: */
    // //
    /* :: :: Helpers :: START :: */

    private void DeleteSelectionInternal() {
        int start = SelectionStart;
        int len = SelectionLength;
        _text = _text.Remove(start, len);
        _caretIndex = start;
        _selectionAnchor = start;
    }

    private void PushUndoSnapshot() {
        if (IsPassword) {
            return;
        }
        _redoStack.Clear();
        if (_undoStack.Count > 0 && string.Equals(_undoStack[_undoStack.Count - 1], _text, StringComparison.Ordinal)) {
            return;
        }
        _undoStack.Add(_text);
        if (_undoStack.Count > MaxUndoEntries) {
            _undoStack.RemoveAt(0);
        }
    }

    private static int FindWordLeft(string text, int index) {
        int pos = Math.Clamp(index, 0, text.Length);
        while (pos > 0 && IsWordSeparator(text[pos - 1])) {
            pos--;
        }
        while (pos > 0 && !IsWordSeparator(text[pos - 1])) {
            pos--;
        }
        return pos;
    }

    private static int FindWordRight(string text, int index) {
        int pos = Math.Clamp(index, 0, text.Length);
        while (pos < text.Length && !IsWordSeparator(text[pos])) {
            pos++;
        }
        while (pos < text.Length && IsWordSeparator(text[pos])) {
            pos++;
        }
        return pos;
    }

    private static bool IsWordSeparator(char ch) {
        return ch == ' ' || ch == '\\' || ch == '/' || ch == '.' || ch == '-' || ch == '_' || ch == ':' || ch == ';';
    }

    /* :: :: Helpers :: END :: */
}
