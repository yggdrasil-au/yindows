#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace yggdrasilKernel.OS.PowerShell;

public enum PsTokenKind {
    EndOfInput,
    NewLine,
    Semicolon,
    Pipe,
    LParen,
    RParen,
    LBrace,
    RBrace,
    LBracket,
    RBracket,
    Comma,
    Dot,
    Equals,
    DollarLParen,
    Variable,
    Parameter,
    Number,
    SingleQuotedString,
    DoubleQuotedString,
    BareWord,
    Plus,
    Minus,
    Star,
    Slash,
    Percent,
    Bang,
}

public readonly record struct PsToken(
    PsTokenKind Kind,
    string Text,
    int StartOffset,
    int EndOffset
);

public static class PsLexer {
    public static bool TryTokenize(string source, out List<PsToken> tokens, out string error) {
        tokens = new List<PsToken>();
        error = string.Empty;
        string input = source ?? string.Empty;
        int len = input.Length;
        int i = 0;

        while (i < len) {
            char ch = input[i];
            if (ch == ' ' || ch == '\t' || ch == '\r') {
                i++;
                continue;
            }

            if (ch == '\n') {
                tokens.Add(new PsToken(PsTokenKind.NewLine, "\n", i, i + 1));
                i++;
                continue;
            }

            if (ch == '#') {
                while (i < len && input[i] != '\n') {
                    i++;
                }
                continue;
            }

            int start = i;
            bool adjacentToPrev = tokens.Count > 0 && tokens[tokens.Count - 1].EndOffset == start;
            PsTokenKind prevKind = tokens.Count > 0 ? tokens[tokens.Count - 1].Kind : PsTokenKind.EndOfInput;

            if (prevKind == PsTokenKind.Dot && adjacentToPrev && (char.IsLetter(ch) || ch == '_')) {
                while (i < len && (char.IsLetterOrDigit(input[i]) || input[i] == '_')) {
                    i++;
                }
                tokens.Add(new PsToken(PsTokenKind.BareWord, input.Substring(start, i - start), start, i));
                continue;
            }

            if (ch == '.' && adjacentToPrev && IsMemberPrefixToken(prevKind)) {
                i++;
                tokens.Add(new PsToken(PsTokenKind.Dot, ".", start, i));
                continue;
            }

            switch (ch) {
                case ';':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.Semicolon, ";", start, i));
                    continue;
                case '|':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.Pipe, "|", start, i));
                    continue;
                case '(':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.LParen, "(", start, i));
                    continue;
                case ')':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.RParen, ")", start, i));
                    continue;
                case '{':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.LBrace, "{", start, i));
                    continue;
                case '}':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.RBrace, "}", start, i));
                    continue;
                case '[':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.LBracket, "[", start, i));
                    continue;
                case ']':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.RBracket, "]", start, i));
                    continue;
                case ',':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.Comma, ",", start, i));
                    continue;
                case '=':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.Equals, "=", start, i));
                    continue;
                case '+':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.Plus, "+", start, i));
                    continue;
                case '*':
                    if (i + 1 >= len || char.IsWhiteSpace(input[i + 1]) || (tokens.Count > 0 && IsExprValueToken(prevKind))) {
                        i++;
                        tokens.Add(new PsToken(PsTokenKind.Star, "*", start, i));
                        continue;
                    }
                    break;
                case '%':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.Percent, "%", start, i));
                    continue;
                case '!':
                    i++;
                    tokens.Add(new PsToken(PsTokenKind.Bang, "!", start, i));
                    continue;
                case '/':
                    if (i + 1 >= len || char.IsWhiteSpace(input[i + 1]) || (tokens.Count > 0 && IsExprValueToken(prevKind))) {
                        i++;
                        tokens.Add(new PsToken(PsTokenKind.Slash, "/", start, i));
                        continue;
                    }
                    break;
            }

            if (ch == '\'') {
                if (!TryReadSingleQuoted(input, ref i, out string literal, out error)) {
                    return false;
                }
                tokens.Add(new PsToken(PsTokenKind.SingleQuotedString, literal, start, i));
                continue;
            }

            if (ch == '"') {
                if (!TryReadDoubleQuoted(input, ref i, out string rawContent, out error)) {
                    return false;
                }
                tokens.Add(new PsToken(PsTokenKind.DoubleQuotedString, rawContent, start, i));
                continue;
            }

            if (ch == '$') {
                if (i + 1 < len && input[i + 1] == '(') {
                    i += 2;
                    tokens.Add(new PsToken(PsTokenKind.DollarLParen, "$(", start, i));
                    continue;
                }
                if (i + 1 < len && (input[i + 1] == '_' || input[i + 1] == '?' || char.IsLetter(input[i + 1]))) {
                    i++;
                    if (input[i] == '?') {
                        i++;
                        tokens.Add(new PsToken(PsTokenKind.Variable, "?", start, i));
                        continue;
                    }
                    while (i < len && (char.IsLetterOrDigit(input[i]) || input[i] == '_' || input[i] == ':')) {
                        i++;
                    }
                    tokens.Add(new PsToken(PsTokenKind.Variable, input.Substring(start + 1, i - (start + 1)), start, i));
                    continue;
                }
            }

            if (ch == '-') {
                if (i + 1 < len && char.IsDigit(input[i + 1]) && !(adjacentToPrev && IsExprValueToken(prevKind))) {
                    i++;
                    ReadNumberBody(input, ref i);
                    tokens.Add(new PsToken(PsTokenKind.Number, input.Substring(start, i - start), start, i));
                    continue;
                }
                if (i + 1 < len && (char.IsLetter(input[i + 1]) || input[i + 1] == '_')) {
                    i++;
                    while (i < len && (char.IsLetterOrDigit(input[i]) || input[i] == '_' || input[i] == '-')) {
                        i++;
                    }
                    string paramName = input.Substring(start + 1, i - (start + 1));
                    if (i < len && input[i] == ':') {
                        i++;
                    }
                    tokens.Add(new PsToken(PsTokenKind.Parameter, paramName, start, i));
                    continue;
                }
                i++;
                tokens.Add(new PsToken(PsTokenKind.Minus, "-", start, i));
                continue;
            }

            if (char.IsDigit(ch) && IsStandaloneNumberStart(input, i)) {
                ReadNumberBody(input, ref i);
                tokens.Add(new PsToken(PsTokenKind.Number, input.Substring(start, i - start), start, i));
                continue;
            }

            while (i < len && !IsBareWordStop(input[i], tokens, i)) {
                i++;
            }
            if (i == start) {
                i++;
            }
            tokens.Add(new PsToken(PsTokenKind.BareWord, input.Substring(start, i - start), start, i));
        }

        tokens.Add(new PsToken(PsTokenKind.EndOfInput, string.Empty, len, len));
        return true;
    }

    private static bool IsMemberPrefixToken(PsTokenKind kind) {
        return kind is PsTokenKind.Variable
            or PsTokenKind.RParen
            or PsTokenKind.RBracket
            or PsTokenKind.SingleQuotedString
            or PsTokenKind.DoubleQuotedString
            or PsTokenKind.BareWord;
    }

    private static bool IsExprValueToken(PsTokenKind kind) {
        return kind is PsTokenKind.Number
            or PsTokenKind.Variable
            or PsTokenKind.RParen
            or PsTokenKind.RBracket
            or PsTokenKind.SingleQuotedString
            or PsTokenKind.DoubleQuotedString;
    }

    private static bool IsStandaloneNumberStart(string input, int start) {
        int probe = start;
        ReadNumberBody(input, ref probe);
        if (probe >= input.Length) {
            return true;
        }
        char next = input[probe];
        return char.IsWhiteSpace(next)
            || next == ';' || next == '|' || next == ')' || next == ']' || next == '}'
            || next == ',' || next == '+' || next == '-' || next == '*' || next == '/' || next == '%';
    }

    private static void ReadNumberBody(string input, ref int index) {
        bool seenDot = false;
        while (index < input.Length) {
            char c = input[index];
            if (char.IsDigit(c)) {
                index++;
                continue;
            }
            if (c == '.' && !seenDot && index + 1 < input.Length && char.IsDigit(input[index + 1])) {
                seenDot = true;
                index++;
                continue;
            }
            break;
        }
    }

    private static bool IsBareWordStop(char c, List<PsToken> tokens, int index) {
        return c == ' ' || c == '\t' || c == '\r' || c == '\n'
            || c == ';' || c == '|' || c == '(' || c == ')' || c == '{' || c == '}'
            || c == '[' || c == ']' || c == ',' || c == '=' || c == '+' || c == '%'
            || c == '\'' || c == '"' || c == '#';
    }

    private static bool TryReadSingleQuoted(string input, ref int index, out string text, out string error) {
        error = string.Empty;
        StringBuilder sb = new();
        index++; // skip opening '
        while (index < input.Length) {
            char c = input[index++];
            if (c == '\'') {
                if (index < input.Length && input[index] == '\'') {
                    sb.Append('\'');
                    index++;
                    continue;
                }
                text = sb.ToString();
                return true;
            }
            sb.Append(c);
        }

        text = string.Empty;
        error = "TerminatorExpectedAtEndOfString: Missing closing single quote (').";
        return false;
    }

    private static bool TryReadDoubleQuoted(string input, ref int index, out string rawContent, out string error) {
        error = string.Empty;
        StringBuilder sb = new();
        index++; // skip opening "
        while (index < input.Length) {
            char c = input[index++];
            if (c == '`') {
                if (index >= input.Length) {
                    sb.Append('`');
                    break;
                }
                char esc = input[index++];
                switch (esc) {
                    case 'n':
                        sb.Append('\n');
                        break;
                    case 'r':
                        sb.Append('\r');
                        break;
                    case 't':
                        sb.Append('\t');
                        break;
                    case '0':
                        sb.Append('\0');
                        break;
                    case '$':
                        sb.Append('\u0001');
                        sb.Append('$');
                        break;
                    default:
                        sb.Append(esc);
                        break;
                }
                continue;
            }
            if (c == '"') {
                rawContent = sb.ToString();
                return true;
            }
            sb.Append(c);
        }

        rawContent = string.Empty;
        error = "TerminatorExpectedAtEndOfString: Missing closing double quote (\").";
        return false;
    }
}
