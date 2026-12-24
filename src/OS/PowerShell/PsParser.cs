#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace yggdrasilKernel.OS.PowerShell;

public sealed class PsParser {
    private readonly IReadOnlyList<PsToken> _tokens;
    private int _pos;

    private PsParser(IReadOnlyList<PsToken> tokens) {
        _tokens = tokens;
        _pos = 0;
    }

    public static bool TryParse(string scriptText, out PsScriptBlockAst ast, out string error) {
        ast = new PsScriptBlockAst(Array.Empty<PsStatementAst>());
        if (!PsLexer.TryTokenize(scriptText, out List<PsToken> tokens, out error)) {
            return false;
        }

        PsParser parser = new(tokens);
        return parser.TryParseScriptBlock(stopAtRBrace: false, stopAtRParen: false, out ast, out error);
    }

    private PsToken Current => _pos < _tokens.Count ? _tokens[_pos] : _tokens[_tokens.Count - 1];

    private PsToken Peek(int offset) {
        int idx = _pos + offset;
        return idx >= 0 && idx < _tokens.Count ? _tokens[idx] : _tokens[_tokens.Count - 1];
    }

    private PsToken Consume() {
        PsToken tok = Current;
        if (_pos < _tokens.Count - 1) {
            _pos++;
        }
        return tok;
    }

    private void SkipStatementSeparators() {
        while (Current.Kind == PsTokenKind.NewLine || Current.Kind == PsTokenKind.Semicolon) {
            Consume();
        }
    }

    private void SkipNewLines() {
        while (Current.Kind == PsTokenKind.NewLine) {
            Consume();
        }
    }

    private bool IsStatementTerminator(bool stopAtRBrace, bool stopAtRParen) {
        return Current.Kind == PsTokenKind.EndOfInput
            || Current.Kind == PsTokenKind.NewLine
            || Current.Kind == PsTokenKind.Semicolon
            || (stopAtRBrace && Current.Kind == PsTokenKind.RBrace)
            || (stopAtRParen && Current.Kind == PsTokenKind.RParen);
    }

    private bool IsPipelineTerminator(bool stopAtRBrace, bool stopAtRParen) {
        return IsStatementTerminator(stopAtRBrace, stopAtRParen) || Current.Kind == PsTokenKind.Pipe;
    }

    private bool TryParseScriptBlock(
        bool stopAtRBrace,
        bool stopAtRParen,
        out PsScriptBlockAst block,
        out string error
    ) {
        error = string.Empty;
        List<PsStatementAst> statements = new();
        SkipStatementSeparators();

        while (Current.Kind != PsTokenKind.EndOfInput) {
            if (stopAtRBrace && Current.Kind == PsTokenKind.RBrace) {
                break;
            }
            if (stopAtRParen && Current.Kind == PsTokenKind.RParen) {
                break;
            }

            if (!TryParseStatement(stopAtRBrace, stopAtRParen, out PsStatementAst? stmt, out error) || stmt is null) {
                block = new PsScriptBlockAst(statements);
                return false;
            }
            statements.Add(stmt);
            SkipStatementSeparators();
        }

        block = new PsScriptBlockAst(statements);
        return true;
    }

    private bool TryParseStatement(
        bool stopAtRBrace,
        bool stopAtRParen,
        out PsStatementAst? statement,
        out string error
    ) {
        statement = null;
        if (Current.Kind == PsTokenKind.Variable && Peek(1).Kind == PsTokenKind.Equals) {
            string varName = Consume().Text;
            Consume(); // '='
            SkipNewLines();
            if (!TryParsePipeline(stopAtRBrace, stopAtRParen, out PsPipelineAst? rhs, out error) || rhs is null) {
                return false;
            }
            statement = new PsAssignmentAst(varName, rhs);
            return true;
        }

        if (!TryParsePipeline(stopAtRBrace, stopAtRParen, out PsPipelineAst? pipeline, out error) || pipeline is null) {
            return false;
        }
        statement = pipeline;
        return true;
    }

    private bool TryParsePipeline(
        bool stopAtRBrace,
        bool stopAtRParen,
        out PsPipelineAst? pipeline,
        out string error
    ) {
        pipeline = null;
        List<PsPipelineElementAst> elements = new();

        if (!TryParsePipelineElement(stopAtRBrace, stopAtRParen, out PsPipelineElementAst? first, out error) || first is null) {
            return false;
        }
        elements.Add(first);

        while (Current.Kind == PsTokenKind.Pipe) {
            Consume(); // '|'
            SkipNewLines();
            if (!TryParsePipelineElement(stopAtRBrace, stopAtRParen, out PsPipelineElementAst? next, out error) || next is null) {
                return false;
            }
            elements.Add(next);
        }

        pipeline = new PsPipelineAst(elements);
        return true;
    }

    private bool TryParsePipelineElement(
        bool stopAtRBrace,
        bool stopAtRParen,
        out PsPipelineElementAst? element,
        out string error
    ) {
        element = null;
        if (IsStatementTerminator(stopAtRBrace, stopAtRParen) || Current.Kind == PsTokenKind.Pipe) {
            error = "ParserError: Empty pipeline element.";
            return false;
        }

        if (StartsExpressionMode()) {
            if (!TryParseExpression(stopAtComma: false, out PsExpressionAst? expr, out error) || expr is null) {
                return false;
            }
            element = new PsExpressionPipelineElementAst(expr);
            return true;
        }

        return TryParseCommand(stopAtRBrace, stopAtRParen, out element, out error);
    }

    private bool StartsExpressionMode() {
        PsToken first = Current;
        if (first.Kind is PsTokenKind.Variable
            or PsTokenKind.Number
            or PsTokenKind.SingleQuotedString
            or PsTokenKind.DoubleQuotedString
            or PsTokenKind.LParen
            or PsTokenKind.DollarLParen
            or PsTokenKind.LBrace
            or PsTokenKind.Bang) {
            return true;
        }

        if (first.Kind == PsTokenKind.Parameter && string.Equals(first.Text, "not", StringComparison.OrdinalIgnoreCase)) {
            return true;
        }

        PsToken second = Peek(1);
        if (IsBinaryOperatorToken(second)) {
            return true;
        }

        return false;
    }

    private bool TryParseCommand(
        bool stopAtRBrace,
        bool stopAtRParen,
        out PsPipelineElementAst? element,
        out string error
    ) {
        element = null;
        error = string.Empty;

        PsToken nameTok = Consume();
        if (nameTok.Kind != PsTokenKind.BareWord && nameTok.Kind != PsTokenKind.Star) {
            error = $"ParserError: Unexpected token '{nameTok.Text}' for command name.";
            return false;
        }

        PsExpressionAst cmdName = new PsConstantAst(nameTok.Text);
        List<PsCommandElementAst> cmdElements = new();

        while (!IsPipelineTerminator(stopAtRBrace, stopAtRParen)) {
            if (Current.Kind == PsTokenKind.Parameter) {
                string paramName = Consume().Text;
                PsExpressionAst? paramArg = null;
                if (!IsPipelineTerminator(stopAtRBrace, stopAtRParen) && Current.Kind != PsTokenKind.Parameter) {
                    if (!TryParseCommandArgument(stopAtRBrace, stopAtRParen, out paramArg, out error)) {
                        return false;
                    }
                }
                cmdElements.Add(new PsCommandParameterAst(paramName, paramArg));
                continue;
            }

            if (!TryParseCommandArgument(stopAtRBrace, stopAtRParen, out PsExpressionAst? argExpr, out error) || argExpr is null) {
                return false;
            }
            cmdElements.Add(new PsCommandArgumentAst(argExpr));
        }

        element = new PsCommandAst(cmdName, cmdElements);
        return true;
    }

    private bool TryParseCommandArgument(
        bool stopAtRBrace,
        bool stopAtRParen,
        out PsExpressionAst? argExpr,
        out string error
    ) {
        if (!TryParseSingleCommandArgument(stopAtRBrace, stopAtRParen, out PsExpressionAst? first, out error) || first is null) {
            argExpr = null;
            return false;
        }

        if (Current.Kind != PsTokenKind.Comma) {
            argExpr = first;
            return true;
        }

        List<PsExpressionAst> list = new() { first };
        while (Current.Kind == PsTokenKind.Comma) {
            Consume();
            SkipNewLines();
            if (!TryParseSingleCommandArgument(stopAtRBrace, stopAtRParen, out PsExpressionAst? next, out error) || next is null) {
                argExpr = null;
                return false;
            }
            list.Add(next);
        }

        argExpr = new PsArrayLiteralAst(list);
        return true;
    }

    private bool TryParseSingleCommandArgument(
        bool stopAtRBrace,
        bool stopAtRParen,
        out PsExpressionAst? argExpr,
        out string error
    ) {
        if (IsPipelineTerminator(stopAtRBrace, stopAtRParen)) {
            argExpr = null;
            error = "ParserError: Expected command argument.";
            return false;
        }

        PsToken tok = Current;
        if (tok.Kind is PsTokenKind.Variable
            or PsTokenKind.LParen
            or PsTokenKind.DollarLParen
            or PsTokenKind.LBrace
            or PsTokenKind.SingleQuotedString
            or PsTokenKind.DoubleQuotedString
            or PsTokenKind.Number) {
            return TryParsePostfix(out argExpr, out error);
        }

        if (tok.Kind is PsTokenKind.BareWord or PsTokenKind.Star or PsTokenKind.Slash or PsTokenKind.Minus or PsTokenKind.Plus or PsTokenKind.Dot) {
            Consume();
            argExpr = new PsConstantAst(tok.Text);
            error = string.Empty;
            return true;
        }

        argExpr = null;
        error = $"ParserError: Unexpected token '{tok.Text}' in command arguments.";
        return false;
    }

    private bool TryParseExpression(bool stopAtComma, out PsExpressionAst? expr, out string error) {
        if (!TryParseOr(out PsExpressionAst? first, out error) || first is null) {
            expr = null;
            return false;
        }

        if (stopAtComma || Current.Kind != PsTokenKind.Comma) {
            expr = first;
            return true;
        }

        List<PsExpressionAst> list = new() { first };
        while (Current.Kind == PsTokenKind.Comma) {
            Consume();
            SkipNewLines();
            if (!TryParseOr(out PsExpressionAst? next, out error) || next is null) {
                expr = null;
                return false;
            }
            list.Add(next);
        }
        expr = new PsArrayLiteralAst(list);
        return true;
    }

    private bool TryParseOr(out PsExpressionAst? expr, out string error) {
        if (!TryParseAnd(out expr, out error) || expr is null) {
            return false;
        }
        while (Current.Kind == PsTokenKind.Parameter && string.Equals(Current.Text, "or", StringComparison.OrdinalIgnoreCase)) {
            Consume();
            if (!TryParseAnd(out PsExpressionAst? right, out error) || right is null) {
                return false;
            }
            expr = new PsBinaryAst("-or", expr, right);
        }
        return true;
    }

    private bool TryParseAnd(out PsExpressionAst? expr, out string error) {
        if (!TryParseComparison(out expr, out error) || expr is null) {
            return false;
        }
        while (Current.Kind == PsTokenKind.Parameter && string.Equals(Current.Text, "and", StringComparison.OrdinalIgnoreCase)) {
            Consume();
            if (!TryParseComparison(out PsExpressionAst? right, out error) || right is null) {
                return false;
            }
            expr = new PsBinaryAst("-and", expr, right);
        }
        return true;
    }

    private bool TryParseComparison(out PsExpressionAst? expr, out string error) {
        if (!TryParseAdditive(out expr, out error) || expr is null) {
            return false;
        }
        while (IsComparisonOperatorToken(Current)) {
            string op = "-" + Consume().Text.ToLowerInvariant();
            if (!TryParseAdditive(out PsExpressionAst? right, out error) || right is null) {
                return false;
            }
            expr = new PsBinaryAst(op, expr, right);
        }
        return true;
    }

    private bool TryParseAdditive(out PsExpressionAst? expr, out string error) {
        if (!TryParseMultiplicative(out expr, out error) || expr is null) {
            return false;
        }
        while (Current.Kind == PsTokenKind.Plus || Current.Kind == PsTokenKind.Minus) {
            string op = Consume().Text;
            if (!TryParseMultiplicative(out PsExpressionAst? right, out error) || right is null) {
                return false;
            }
            expr = new PsBinaryAst(op, expr, right);
        }
        return true;
    }

    private bool TryParseMultiplicative(out PsExpressionAst? expr, out string error) {
        if (!TryParseUnary(out expr, out error) || expr is null) {
            return false;
        }
        while (Current.Kind == PsTokenKind.Star || Current.Kind == PsTokenKind.Slash || Current.Kind == PsTokenKind.Percent) {
            string op = Consume().Text;
            if (!TryParseUnary(out PsExpressionAst? right, out error) || right is null) {
                return false;
            }
            expr = new PsBinaryAst(op, expr, right);
        }
        return true;
    }

    private bool TryParseUnary(out PsExpressionAst? expr, out string error) {
        if (Current.Kind == PsTokenKind.Bang
            || (Current.Kind == PsTokenKind.Parameter && string.Equals(Current.Text, "not", StringComparison.OrdinalIgnoreCase))) {
            Consume();
            if (!TryParseUnary(out PsExpressionAst? operand, out error) || operand is null) {
                expr = null;
                return false;
            }
            expr = new PsUnaryAst("-not", operand);
            return true;
        }

        if (Current.Kind == PsTokenKind.Minus) {
            Consume();
            if (!TryParseUnary(out PsExpressionAst? operand, out error) || operand is null) {
                expr = null;
                return false;
            }
            expr = new PsUnaryAst("-", operand);
            return true;
        }

        return TryParsePostfix(out expr, out error);
    }

    private bool TryParsePostfix(out PsExpressionAst? expr, out string error) {
        if (!TryParsePrimary(out expr, out error) || expr is null) {
            return false;
        }

        while (true) {
            if (Current.Kind == PsTokenKind.Dot) {
                Consume();
                if (Current.Kind != PsTokenKind.BareWord) {
                    error = "ParserError: Expected member name after '.'.";
                    return false;
                }
                string member = Consume().Text;
                expr = new PsMemberAccessAst(expr, member);
                continue;
            }

            if (Current.Kind == PsTokenKind.LBracket) {
                Consume();
                if (!TryParseExpression(stopAtComma: true, out PsExpressionAst? idxExpr, out error) || idxExpr is null) {
                    return false;
                }
                if (Current.Kind != PsTokenKind.RBracket) {
                    error = "ParserError: Expected closing ']'.";
                    return false;
                }
                Consume();
                expr = new PsIndexAst(expr, idxExpr);
                continue;
            }

            break;
        }

        return true;
    }

    private bool TryParsePrimary(out PsExpressionAst? expr, out string error) {
        error = string.Empty;
        expr = null;
        PsToken tok = Current;

        switch (tok.Kind) {
            case PsTokenKind.Variable:
                Consume();
                expr = new PsVariableAst(tok.Text);
                return true;
            case PsTokenKind.Number:
                Consume();
                expr = ParseNumberConstant(tok.Text);
                return true;
            case PsTokenKind.SingleQuotedString:
                Consume();
                expr = new PsConstantAst(tok.Text);
                return true;
            case PsTokenKind.DoubleQuotedString:
                Consume();
                return TryParseExpandableString(tok.Text, out expr, out error);
            case PsTokenKind.BareWord:
                Consume();
                expr = new PsConstantAst(tok.Text);
                return true;
            case PsTokenKind.LParen:
                Consume();
                SkipNewLines();
                if (!TryParseExpression(stopAtComma: false, out expr, out error) || expr is null) {
                    return false;
                }
                SkipNewLines();
                if (Current.Kind != PsTokenKind.RParen) {
                    error = "ParserError: Missing closing ')'.";
                    return false;
                }
                Consume();
                return true;
            case PsTokenKind.DollarLParen:
                Consume();
                if (!TryParseScriptBlock(stopAtRBrace: false, stopAtRParen: true, out PsScriptBlockAst subBlock, out error)) {
                    return false;
                }
                if (Current.Kind != PsTokenKind.RParen) {
                    error = "ParserError: Missing closing ')' in '$(...)'.";
                    return false;
                }
                Consume();
                expr = new PsSubExpressionAst(subBlock);
                return true;
            case PsTokenKind.LBrace:
                Consume();
                if (!TryParseScriptBlock(stopAtRBrace: true, stopAtRParen: false, out PsScriptBlockAst scriptBlock, out error)) {
                    return false;
                }
                if (Current.Kind != PsTokenKind.RBrace) {
                    error = "ParserError: Missing closing '}' for script block.";
                    return false;
                }
                Consume();
                expr = new PsScriptBlockExpressionAst(scriptBlock);
                return true;
            default:
                error = $"ParserError: Unexpected token '{tok.Text}' ({tok.Kind}).";
                return false;
        }
    }

    private static PsExpressionAst ParseNumberConstant(string text) {
        if (text.Contains('.', StringComparison.Ordinal)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double dbl)) {
            return new PsConstantAst(dbl);
        }
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lng)) {
            return new PsConstantAst(lng);
        }
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double fallback)) {
            return new PsConstantAst(fallback);
        }
        return new PsConstantAst(text);
    }

    private static bool TryParseExpandableString(string raw, out PsExpressionAst? expr, out string error) {
        error = string.Empty;
        List<PsExpandablePart> parts = new();
        StringBuilder lit = new();
        int i = 0;

        while (i < raw.Length) {
            if (raw[i] == '\u0001' && i + 1 < raw.Length && raw[i + 1] == '$') {
                lit.Append('$');
                i += 2;
                continue;
            }

            if (raw[i] == '$' && i + 1 < raw.Length) {
                if (raw[i + 1] == '(') {
                    if (lit.Length > 0) {
                        parts.Add(new PsExpandablePart(lit.ToString(), null));
                        lit.Clear();
                    }
                    int subStart = i + 2;
                    if (!TryFindMatchingParen(raw, subStart, out int subEnd)) {
                        expr = null;
                        error = "ParserError: Unterminated '$(...)' subexpression in string.";
                        return false;
                    }
                    string inner = raw.Substring(subStart, subEnd - subStart);
                    if (!TryParse(inner, out PsScriptBlockAst subAst, out error)) {
                        expr = null;
                        return false;
                    }
                    parts.Add(new PsExpandablePart(null, new PsSubExpressionAst(subAst)));
                    i = subEnd + 1;
                    continue;
                }

                if (raw[i + 1] == '_' || raw[i + 1] == '?' || char.IsLetter(raw[i + 1])) {
                    if (lit.Length > 0) {
                        parts.Add(new PsExpandablePart(lit.ToString(), null));
                        lit.Clear();
                    }
                    int vStart = i + 1;
                    int vEnd = vStart;
                    if (raw[vEnd] == '?') {
                        vEnd++;
                    } else {
                        while (vEnd < raw.Length && (char.IsLetterOrDigit(raw[vEnd]) || raw[vEnd] == '_' || raw[vEnd] == ':')) {
                            vEnd++;
                        }
                    }
                    parts.Add(new PsExpandablePart(null, new PsVariableAst(raw.Substring(vStart, vEnd - vStart))));
                    i = vEnd;
                    continue;
                }
            }

            lit.Append(raw[i]);
            i++;
        }

        if (lit.Length > 0) {
            parts.Add(new PsExpandablePart(lit.ToString(), null));
        }

        if (parts.Count == 0) {
            expr = new PsConstantAst(string.Empty);
            return true;
        }
        if (parts.Count == 1 && parts[0].LiteralText is not null) {
            expr = new PsConstantAst(parts[0].LiteralText);
            return true;
        }

        expr = new PsExpandableStringAst(parts);
        return true;
    }

    private static bool TryFindMatchingParen(string text, int startAfterOpenParen, out int closeIndex) {
        int depth = 1;
        bool inSingle = false;
        bool inDouble = false;
        for (int i = startAfterOpenParen; i < text.Length; i++) {
            char c = text[i];
            if (inSingle) {
                if (c == '\'') {
                    inSingle = false;
                }
                continue;
            }
            if (inDouble) {
                if (c == '"') {
                    inDouble = false;
                }
                continue;
            }
            if (c == '\'') {
                inSingle = true;
            } else if (c == '"') {
                inDouble = true;
            } else if (c == '(') {
                depth++;
            } else if (c == ')') {
                depth--;
                if (depth == 0) {
                    closeIndex = i;
                    return true;
                }
            }
        }
        closeIndex = -1;
        return false;
    }

    private static bool IsBinaryOperatorToken(PsToken token) {
        return token.Kind is PsTokenKind.Plus
            or PsTokenKind.Minus
            or PsTokenKind.Star
            or PsTokenKind.Slash
            or PsTokenKind.Percent
            || IsComparisonOperatorToken(token)
            || (token.Kind == PsTokenKind.Parameter
                && (string.Equals(token.Text, "and", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(token.Text, "or", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsComparisonOperatorToken(PsToken token) {
        if (token.Kind != PsTokenKind.Parameter) {
            return false;
        }
        string name = token.Text.ToLowerInvariant();
        return name is "eq" or "ne" or "gt" or "ge" or "lt" or "le"
            or "like" or "notlike" or "contains" or "notcontains"
            or "match" or "notmatch";
    }
}
