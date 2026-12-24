#nullable enable
using System.Collections.Generic;

namespace yggdrasilKernel.OS.PowerShell;

public sealed record PsScriptBlockAst(IReadOnlyList<PsStatementAst> Statements);

public abstract record PsStatementAst;

public sealed record PsPipelineAst(IReadOnlyList<PsPipelineElementAst> Elements) : PsStatementAst;

public sealed record PsAssignmentAst(string VariableName, PsPipelineAst Value) : PsStatementAst;

public abstract record PsPipelineElementAst;

public sealed record PsCommandAst(
    PsExpressionAst CommandName,
    IReadOnlyList<PsCommandElementAst> Elements
) : PsPipelineElementAst;

public sealed record PsExpressionPipelineElementAst(PsExpressionAst Expression) : PsPipelineElementAst;

public abstract record PsCommandElementAst;

public sealed record PsCommandParameterAst(string Name, PsExpressionAst? Argument) : PsCommandElementAst;

public sealed record PsCommandArgumentAst(PsExpressionAst Value) : PsCommandElementAst;

public abstract record PsExpressionAst;

public sealed record PsConstantAst(object? Value) : PsExpressionAst;

public sealed record PsVariableAst(string Name) : PsExpressionAst;

public sealed record PsExpandablePart(string? LiteralText, PsExpressionAst? Expression);

public sealed record PsExpandableStringAst(IReadOnlyList<PsExpandablePart> Parts) : PsExpressionAst;

public sealed record PsArrayLiteralAst(IReadOnlyList<PsExpressionAst> Elements) : PsExpressionAst;

public sealed record PsUnaryAst(string Operator, PsExpressionAst Operand) : PsExpressionAst;

public sealed record PsBinaryAst(string Operator, PsExpressionAst Left, PsExpressionAst Right) : PsExpressionAst;

public sealed record PsMemberAccessAst(PsExpressionAst Target, string MemberName) : PsExpressionAst;

public sealed record PsIndexAst(PsExpressionAst Target, PsExpressionAst Index) : PsExpressionAst;

public sealed record PsSubExpressionAst(PsScriptBlockAst ScriptBlock) : PsExpressionAst;

public sealed record PsScriptBlockExpressionAst(PsScriptBlockAst ScriptBlock) : PsExpressionAst;
