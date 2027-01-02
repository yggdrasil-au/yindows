#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.OS.PowerShell;

public sealed class PsCmdletInvocation {
    public PsCmdletInvocation(
        string invokedName,
        IReadOnlyList<PsObject> pipelineInput,
        Dictionary<string, object?> namedParameters,
        HashSet<string> switchParameters,
        IReadOnlyList<object?> positionalArguments
    ) {
        InvokedName = invokedName;
        PipelineInput = pipelineInput;
        NamedParameters = namedParameters;
        SwitchParameters = switchParameters;
        PositionalArguments = positionalArguments;
    }

    public string InvokedName { get; }
    public IReadOnlyList<PsObject> PipelineInput { get; }
    public Dictionary<string, object?> NamedParameters { get; }
    public HashSet<string> SwitchParameters { get; }
    public IReadOnlyList<object?> PositionalArguments { get; }

    public bool HasSwitch(string name) {
        return SwitchParameters.Contains(name);
    }

    public bool TryGetNamed(string name, out object? value) {
        return NamedParameters.TryGetValue(name, out value);
    }
}

public sealed class PsCmdletContext {
    public PsCmdletContext(
        PsEvaluator evaluator,
        PsProviderRegistry providers,
        ISystemVolumeService volumes,
        IFileSystemService fileSystem,
        IRegistryService registry,
        IAccountService accounts,
        ISessionManager sessionManager,
        ITimeService time,
        IDisplayModeController displayMode,
        IExecutableDispatcher executableDispatcher,
        IWindowManager? windowManager,
        IKernelLog log,
        PsCmdletRegistry cmdletRegistry,
        IBootEnvironmentService? bootEnvironment = null,
        IProcessManager? processManager = null,
        INetworkService? network = null
    ) {
        Evaluator = evaluator;
        Providers = providers;
        Volumes = volumes;
        FileSystem = fileSystem;
        Registry = registry;
        Accounts = accounts;
        SessionManager = sessionManager;
        Time = time;
        DisplayMode = displayMode;
        ExecutableDispatcher = executableDispatcher;
        WindowManager = windowManager;
        Log = log;
        CmdletRegistry = cmdletRegistry;
        BootEnvironment = bootEnvironment;
        ProcessManager = processManager;
        Network = network;
    }

    public PsEvaluator Evaluator { get; }
    public PsProviderRegistry Providers { get; }
    public ISystemVolumeService Volumes { get; }
    public IFileSystemService FileSystem { get; }
    public IRegistryService Registry { get; }
    public IAccountService Accounts { get; }
    public ISessionManager SessionManager { get; }
    public ITimeService Time { get; }
    public IDisplayModeController DisplayMode { get; }
    public IExecutableDispatcher ExecutableDispatcher { get; }
    public IWindowManager? WindowManager { get; }
    public IKernelLog Log { get; }
    public PsCmdletRegistry CmdletRegistry { get; }
    public IBootEnvironmentService? BootEnvironment { get; }
    public IProcessManager? ProcessManager { get; }
    public INetworkService? Network { get; }

    public string CurrentLocation {
        get => Evaluator.CurrentLocation;
        set => Evaluator.CurrentLocation = value;
    }

    public bool Succeeded { get; private set; } = true;
    public bool ClearRequested { get; private set; }
    public bool ExitRequested { get; private set; }
    public List<PsOutputLine> ImmediateOutput { get; } = new();

    public void ResetTurnFlags() {
        Succeeded = true;
        ClearRequested = false;
        ExitRequested = false;
        ImmediateOutput.Clear();
    }

    public void WriteImmediate(string text, PsStreamKind kind = PsStreamKind.Output) {
        ImmediateOutput.Add(new PsOutputLine(text, kind));
    }

    public void WriteError(string message) {
        Succeeded = false;
        ImmediateOutput.Add(new PsOutputLine(message, PsStreamKind.Error));
    }

    public void RequestClear() => ClearRequested = true;
    public void RequestExit() => ExitRequested = true;
}

public sealed class PsEvaluator {
    private readonly Dictionary<string, object?> _variables = new(StringComparer.OrdinalIgnoreCase);
    private readonly PsCmdletRegistry _cmdlets;
    private readonly PsCmdletContext _context;

    public PsEvaluator(
        PsProviderRegistry providers,
        ISystemVolumeService volumes,
        IFileSystemService fileSystem,
        IRegistryService registry,
        IAccountService accounts,
        ISessionManager sessionManager,
        ITimeService time,
        IDisplayModeController displayMode,
        IExecutableDispatcher executableDispatcher,
        IWindowManager? windowManager,
        IKernelLog log,
        string versionString,
        string initialLocation,
        IBootEnvironmentService? bootEnvironment = null,
        IProcessManager? processManager = null,
        INetworkService? network = null
    ) {
        _cmdlets = PsBuiltInCmdlets.CreateRegistry();
        CurrentLocation = initialLocation;
        _context = new PsCmdletContext(
            this,
            providers,
            volumes,
            fileSystem,
            registry,
            accounts,
            sessionManager,
            time,
            displayMode,
            executableDispatcher,
            windowManager,
            log,
            _cmdlets,
            bootEnvironment,
            processManager,
            network
        );

        _variables["true"] = true;
        _variables["false"] = false;
        _variables["null"] = null;
        _variables["?"] = true;
        _variables["LASTEXITCODE"] = 0L;
        _variables["PSVersionTable"] = PsObject.Create(
            "Hashtable",
            new[] { "Name", "Value" },
            ("PSVersion", versionString),
            ("PSEdition", "YggdrasilCore"),
            ("OS", "YggdrasilOS"),
            ("Platform", "CosmosGen3"),
            ("DotNet", ".NET 10 NativeAOT")
        );
    }

    public string CurrentLocation { get; set; }

    public IReadOnlyDictionary<string, object?> Variables => _variables;

    public bool TryGetVariable(string name, out object? value) {
        if (string.Equals(name, "PWD", StringComparison.OrdinalIgnoreCase)) {
            value = CurrentLocation;
            return true;
        }
        if (string.Equals(name, "HOME", StringComparison.OrdinalIgnoreCase)) {
            string user = _context.SessionManager.ActiveAccount?.Username ?? "SYSTEM";
            value = $@"C:\Users\{user}";
            return true;
        }
        if (name.StartsWith("env:", StringComparison.OrdinalIgnoreCase)) {
            string envKey = name.Substring(4);
            if (string.Equals(envKey, "USERNAME", StringComparison.OrdinalIgnoreCase)) {
                value = _context.SessionManager.ActiveAccount?.Username ?? "SYSTEM";
                return true;
            }
            if (string.Equals(envKey, "OS", StringComparison.OrdinalIgnoreCase)) {
                value = "YggdrasilOS";
                return true;
            }
            if (string.Equals(envKey, "COMPUTERNAME", StringComparison.OrdinalIgnoreCase)) {
                value = "YGGDRASIL";
                return true;
            }
            if (string.Equals(envKey, "SystemRoot", StringComparison.OrdinalIgnoreCase)) {
                value = @"C:\Windows";
                return true;
            }
        }
        return _variables.TryGetValue(name, out value);
    }

    public void SetVariable(string name, object? value) {
        _variables[name] = value;
    }

    public bool RemoveVariable(string name) {
        return _variables.Remove(name);
    }

    public PsExecutionResult Evaluate(PsScriptBlockAst ast) {
        _context.ResetTurnFlags();
        List<PsOutputLine> renderedLines = new();
        List<PsObject> collectedObjects = new();

        for (int i = 0; i < ast.Statements.Count; i++) {
            PsStatementAst stmt = ast.Statements[i];
            if (stmt is PsAssignmentAst assign) {
                List<PsObject> rhs = EvaluatePipeline(assign.Value);
                object? assigned = rhs.Count switch {
                    0 => null,
                    1 => UnwrapSingle(rhs[0]),
                    _ => rhs.ToArray(),
                };
                SetVariable(assign.VariableName, assigned);
            } else if (stmt is PsPipelineAst pipeline) {
                List<PsObject> output = EvaluatePipeline(pipeline);
                for (int j = 0; j < output.Count; j++) {
                    collectedObjects.Add(output[j]);
                }
            }

            if (_context.ExitRequested) {
                break;
            }
        }

        for (int i = 0; i < _context.ImmediateOutput.Count; i++) {
            renderedLines.Add(_context.ImmediateOutput[i]);
        }

        List<PsOutputLine> formatted = PsFormatter.RenderDefault(collectedObjects);
        for (int i = 0; i < formatted.Count; i++) {
            renderedLines.Add(formatted[i]);
        }

        _variables["?"] = _context.Succeeded;
        _variables["LASTEXITCODE"] = _context.Succeeded ? 0L : 1L;
        return new PsExecutionResult(_context.Succeeded, _context.ClearRequested, _context.ExitRequested, renderedLines);
    }

    public List<PsObject> EvaluateScriptBlock(PsScriptBlockAst block, PsObject? pipelineItem) {
        bool hadUnder = _variables.TryGetValue("_", out object? prevUnder);
        bool hadPsItem = _variables.TryGetValue("PSItem", out object? prevPsItem);
        _variables["_"] = pipelineItem;
        _variables["PSItem"] = pipelineItem;

        try {
            List<PsObject> results = new();
            for (int i = 0; i < block.Statements.Count; i++) {
                PsStatementAst stmt = block.Statements[i];
                if (stmt is PsAssignmentAst assign) {
                    List<PsObject> rhs = EvaluatePipeline(assign.Value);
                    SetVariable(assign.VariableName, rhs.Count == 1 ? UnwrapSingle(rhs[0]) : rhs.Count == 0 ? null : rhs.ToArray());
                } else if (stmt is PsPipelineAst pipeline) {
                    List<PsObject> output = EvaluatePipeline(pipeline);
                    for (int j = 0; j < output.Count; j++) {
                        results.Add(output[j]);
                    }
                }
            }
            return results;
        } finally {
            if (hadUnder) {
                _variables["_"] = prevUnder;
            } else {
                _variables.Remove("_");
            }
            if (hadPsItem) {
                _variables["PSItem"] = prevPsItem;
            } else {
                _variables.Remove("PSItem");
            }
        }
    }

    public bool EvaluateComparison(string op, object? left, object? right) {
        string normalized = op.ToLowerInvariant();
        if (normalized is "-eq" or "eq") {
            return PsValueConverter.AreEqual(left, right);
        }
        if (normalized is "-ne" or "ne") {
            return !PsValueConverter.AreEqual(left, right);
        }
        if (normalized is "-gt" or "gt") {
            return PsValueConverter.CompareValues(left, right) > 0;
        }
        if (normalized is "-ge" or "ge") {
            return PsValueConverter.CompareValues(left, right) >= 0;
        }
        if (normalized is "-lt" or "lt") {
            return PsValueConverter.CompareValues(left, right) < 0;
        }
        if (normalized is "-le" or "le") {
            return PsValueConverter.CompareValues(left, right) <= 0;
        }
        if (normalized is "-like" or "like") {
            return PsValueConverter.MatchesWildcard(PsValueConverter.ToDisplayString(left), PsValueConverter.ToDisplayString(right));
        }
        if (normalized is "-notlike" or "notlike") {
            return !PsValueConverter.MatchesWildcard(PsValueConverter.ToDisplayString(left), PsValueConverter.ToDisplayString(right));
        }
        if (normalized is "-match" or "match") {
            string text = PsValueConverter.ToDisplayString(left);
            string pat = PsValueConverter.ToDisplayString(right);
            return pat.Contains('*') || pat.Contains('?')
                ? PsValueConverter.MatchesWildcard(text, pat)
                : text.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0;
        }
        if (normalized is "-notmatch" or "notmatch") {
            string text = PsValueConverter.ToDisplayString(left);
            string pat = PsValueConverter.ToDisplayString(right);
            bool matches = pat.Contains('*') || pat.Contains('?')
                ? PsValueConverter.MatchesWildcard(text, pat)
                : text.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0;
            return !matches;
        }
        if (normalized is "-contains" or "contains") {
            if (PsValueConverter.Unwrap(left) is IReadOnlyList<object?> list) {
                for (int i = 0; i < list.Count; i++) {
                    if (PsValueConverter.AreEqual(list[i], right)) {
                        return true;
                    }
                }
                return false;
            }
            return PsValueConverter.ToDisplayString(left).IndexOf(PsValueConverter.ToDisplayString(right), StringComparison.OrdinalIgnoreCase) >= 0;
        }
        if (normalized is "-notcontains" or "notcontains") {
            return !EvaluateComparison("-contains", left, right);
        }
        return false;
    }

    private List<PsObject> EvaluatePipeline(PsPipelineAst pipeline) {
        List<PsObject> stream = new();
        for (int i = 0; i < pipeline.Elements.Count; i++) {
            PsPipelineElementAst element = pipeline.Elements[i];
            if (element is PsExpressionPipelineElementAst exprElem) {
                object? val = EvaluateExpression(exprElem.Expression);
                stream = MaterializeToPipeline(val);
            } else if (element is PsCommandAst cmdAst) {
                stream = ExecuteCommand(cmdAst, stream);
            }
        }
        return stream;
    }

    private List<PsObject> ExecuteCommand(PsCommandAst cmdAst, List<PsObject> pipelineInput) {
        object? rawName = EvaluateExpression(cmdAst.CommandName);
        string invokedName = PsValueConverter.ToDisplayString(rawName).Trim();
        if (invokedName.Length == 0) {
            return new List<PsObject>();
        }

        if (invokedName.Length == 2 && char.IsLetter(invokedName[0]) && invokedName[1] == ':') {
            if (_context.Providers.TryResolvePath(CurrentLocation, invokedName + "\\", out PsResolvedPath drivePath, out string err)
                && _context.Providers.ContainerExists(drivePath)) {
                CurrentLocation = drivePath.DisplayPath;
                return new List<PsObject>();
            }
            _context.WriteError($"Set-Location: Cannot find drive '{invokedName}'.");
            return new List<PsObject>();
        }

        Dictionary<string, object?> named = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> switches = new(StringComparer.OrdinalIgnoreCase);
        List<object?> positional = new();

        for (int i = 0; i < cmdAst.Elements.Count; i++) {
            PsCommandElementAst el = cmdAst.Elements[i];
            if (el is PsCommandParameterAst p) {
                if (p.Argument is not null) {
                    named[p.Name] = EvaluateExpression(p.Argument);
                } else {
                    switches.Add(p.Name);
                }
            } else if (el is PsCommandArgumentAst a) {
                positional.Add(EvaluateExpression(a.Value));
            }
        }

        if (!_cmdlets.TryResolve(invokedName, out PsCmdletDefinition? def) || def is null) {
            if (TryExecuteDirectPath(invokedName, positional, out List<PsObject> directOut)) {
                return directOut;
            }
            _context.WriteError($"The term '{invokedName}' is not recognized as the name of a cmdlet or alias. Run 'Get-Command' for available cmdlets.");
            return new List<PsObject>();
        }

        PsCmdletInvocation invocation = new(invokedName, pipelineInput, named, switches, positional);
        return def.Handler(_context, invocation);
    }

    private bool TryExecuteDirectPath(string invokedName, List<object?> positional, out List<PsObject> output) {
        output = new List<PsObject>();
        if (_context.ProcessManager is null) {
            return false;
        }
        if (!_context.Providers.TryResolvePath(CurrentLocation, invokedName, out PsResolvedPath target, out _)
            || target.Provider != PsProviderKind.FileSystem
            || !_context.FileSystem.FileExists(target.DisplayPath)) {
            return false;
        }

        ExecutableProbeInfo probe = _context.ExecutableDispatcher.Inspect(target.DisplayPath);
        if (!probe.IsValidHeader
            || (probe.Format != ExecutableFormat.Wasm
                && probe.Format != ExecutableFormat.Pe32Plus
                && probe.Format != ExecutableFormat.Elf64)) {
            return false;
        }

        string[] args = new string[positional.Count];
        for (int i = 0; i < positional.Count; i++) {
            args[i] = PsValueConverter.ToDisplayString(positional[i]);
        }

        ProcessExecutionResult res = _context.ProcessManager.Launch(
            new ProcessStartRequest(target.DisplayPath, args, CurrentLocation, AllowGui: _context.WindowManager is not null)
        );
        EmitProcessResult(_context, res);
        _variables["LASTEXITCODE"] = (long)res.Process.ExitCode;
        return true;
    }

    internal static void EmitProcessResult(PsCmdletContext ctx, ProcessExecutionResult res) {
        if (!string.IsNullOrEmpty(res.StandardOutput)) {
            string[] lines = res.StandardOutput.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            for (int i = 0; i < lines.Length; i++) {
                ctx.WriteImmediate(lines[i], PsStreamKind.Output);
            }
        }
        if (!string.IsNullOrEmpty(res.StandardError)) {
            string[] errLines = res.StandardError.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            for (int i = 0; i < errLines.Length; i++) {
                ctx.WriteImmediate(errLines[i], PsStreamKind.Error);
            }
        }
        if (res.Process.Kind == ProcessKind.Gui && res.Succeeded) {
            ctx.WriteImmediate(res.DiagnosticMessage, PsStreamKind.Accent);
        }
        if (!res.Succeeded) {
            ctx.WriteError($"Process exited with status {res.Process.State} (code {res.Process.ExitCode}).");
        }
    }

    private object? EvaluateExpression(PsExpressionAst expr) {
        switch (expr) {
            case PsConstantAst c:
                return c.Value;
            case PsVariableAst v:
                return TryGetVariable(v.Name, out object? val) ? val : null;
            case PsExpandableStringAst exp: {
                StringBuilder sb = new();
                for (int i = 0; i < exp.Parts.Count; i++) {
                    PsExpandablePart part = exp.Parts[i];
                    if (part.LiteralText is not null) {
                        sb.Append(part.LiteralText);
                    } else if (part.Expression is not null) {
                        sb.Append(PsValueConverter.ToDisplayString(EvaluateExpression(part.Expression)));
                    }
                }
                return sb.ToString();
            }
            case PsArrayLiteralAst arr: {
                object?[] values = new object?[arr.Elements.Count];
                for (int i = 0; i < arr.Elements.Count; i++) {
                    values[i] = EvaluateExpression(arr.Elements[i]);
                }
                return values;
            }
            case PsSubExpressionAst sub: {
                List<PsObject> list = EvaluateScriptBlock(sub.ScriptBlock, TryGetVariable("_", out object? cur) ? PsObject.FromValue(cur) : null);
                if (list.Count == 0) {
                    return null;
                }
                if (list.Count == 1) {
                    return UnwrapSingle(list[0]);
                }
                object?[] items = new object?[list.Count];
                for (int i = 0; i < list.Count; i++) {
                    items[i] = list[i];
                }
                return items;
            }
            case PsScriptBlockExpressionAst sb:
                return sb.ScriptBlock;
            case PsUnaryAst u: {
                object? operand = EvaluateExpression(u.Operand);
                if (u.Operator == "-not") {
                    return !PsValueConverter.IsTrue(operand);
                }
                if (u.Operator == "-") {
                    if (PsValueConverter.TryToInt64(operand, out long l) && !(PsValueConverter.Unwrap(operand) is double)) {
                        return -l;
                    }
                    if (PsValueConverter.TryToDouble(operand, out double d)) {
                        return -d;
                    }
                }
                return null;
            }
            case PsBinaryAst b:
                return EvaluateBinary(b);
            case PsMemberAccessAst m: {
                object? target = EvaluateExpression(m.Target);
                if (target is null) {
                    return null;
                }
                if (target is PsObject ps && ps.TryGetProperty(m.MemberName, out object? prop)) {
                    return prop;
                }
                PsObject wrapped = PsObject.FromValue(target);
                return wrapped.TryGetProperty(m.MemberName, out object? wProp) ? wProp : null;
            }
            case PsIndexAst idx: {
                object? target = PsValueConverter.Unwrap(EvaluateExpression(idx.Target));
                object? indexVal = EvaluateExpression(idx.Index);
                if (target is IReadOnlyList<object?> list && PsValueConverter.TryToInt64(indexVal, out long li)) {
                    int pos = li < 0 ? list.Count + (int)li : (int)li;
                    return pos >= 0 && pos < list.Count ? list[pos] : null;
                }
                if (target is string s && PsValueConverter.TryToInt64(indexVal, out long si)) {
                    int pos = si < 0 ? s.Length + (int)si : (int)si;
                    return pos >= 0 && pos < s.Length ? s[pos].ToString() : null;
                }
                if (target is PsObject pso) {
                    string key = PsValueConverter.ToDisplayString(indexVal);
                    return pso.TryGetProperty(key, out object? pVal) ? pVal : null;
                }
                return null;
            }
            default:
                return null;
        }
    }

    private object? EvaluateBinary(PsBinaryAst b) {
        if (b.Operator == "-and") {
            return PsValueConverter.IsTrue(EvaluateExpression(b.Left))
                && PsValueConverter.IsTrue(EvaluateExpression(b.Right));
        }
        if (b.Operator == "-or") {
            return PsValueConverter.IsTrue(EvaluateExpression(b.Left))
                || PsValueConverter.IsTrue(EvaluateExpression(b.Right));
        }

        object? left = EvaluateExpression(b.Left);
        object? right = EvaluateExpression(b.Right);

        switch (b.Operator) {
            case "+":
                if (PsValueConverter.Unwrap(left) is string ls) {
                    return ls + PsValueConverter.ToDisplayString(right);
                }
                if (PsValueConverter.Unwrap(left) is IReadOnlyList<object?> la) {
                    List<object?> merged = new(la);
                    if (PsValueConverter.Unwrap(right) is IReadOnlyList<object?> ra) {
                        merged.AddRange(ra);
                    } else {
                        merged.Add(right);
                    }
                    return merged.ToArray();
                }
                return AddNumbers(left, right);
            case "-":
                return SubtractNumbers(left, right);
            case "*":
                if (PsValueConverter.Unwrap(left) is string rep && PsValueConverter.TryToInt64(right, out long count)) {
                    int c = (int)Math.Clamp(count, 0, 1024);
                    StringBuilder sb = new(rep.Length * c);
                    for (int i = 0; i < c; i++) {
                        sb.Append(rep);
                    }
                    return sb.ToString();
                }
                return MultiplyNumbers(left, right);
            case "/":
                if (PsValueConverter.TryToDouble(left, out double dl) && PsValueConverter.TryToDouble(right, out double dr)) {
                    if (dr == 0.0) {
                        _context.WriteError("RuntimeException: Attempted to divide by zero.");
                        return null;
                    }
                    return dl / dr;
                }
                return null;
            case "%":
                if (PsValueConverter.TryToInt64(left, out long ml) && PsValueConverter.TryToInt64(right, out long mr)) {
                    if (mr == 0) {
                        _context.WriteError("RuntimeException: Attempted to divide by zero.");
                        return null;
                    }
                    return ml % mr;
                }
                return null;
            default:
                return EvaluateComparison(b.Operator, left, right);
        }
    }

    private static object? AddNumbers(object? left, object? right) {
        if (PsValueConverter.Unwrap(left) is not double && PsValueConverter.Unwrap(right) is not double
            && PsValueConverter.TryToInt64(left, out long ll) && PsValueConverter.TryToInt64(right, out long lr)) {
            return ll + lr;
        }
        if (PsValueConverter.TryToDouble(left, out double dl) && PsValueConverter.TryToDouble(right, out double dr)) {
            return dl + dr;
        }
        return PsValueConverter.ToDisplayString(left) + PsValueConverter.ToDisplayString(right);
    }

    private static object? SubtractNumbers(object? left, object? right) {
        if (PsValueConverter.Unwrap(left) is not double && PsValueConverter.Unwrap(right) is not double
            && PsValueConverter.TryToInt64(left, out long ll) && PsValueConverter.TryToInt64(right, out long lr)) {
            return ll - lr;
        }
        if (PsValueConverter.TryToDouble(left, out double dl) && PsValueConverter.TryToDouble(right, out double dr)) {
            return dl - dr;
        }
        return null;
    }

    private static object? MultiplyNumbers(object? left, object? right) {
        if (PsValueConverter.Unwrap(left) is not double && PsValueConverter.Unwrap(right) is not double
            && PsValueConverter.TryToInt64(left, out long ll) && PsValueConverter.TryToInt64(right, out long lr)) {
            return ll * lr;
        }
        if (PsValueConverter.TryToDouble(left, out double dl) && PsValueConverter.TryToDouble(right, out double dr)) {
            return dl * dr;
        }
        return null;
    }

    private static object? UnwrapSingle(PsObject obj) {
        return obj.IsScalar ? obj.BaseObject : obj;
    }

    private static List<PsObject> MaterializeToPipeline(object? val) {
        List<PsObject> list = new();
        if (val is null) {
            return list;
        }
        if (val is IReadOnlyList<object?> arr && val is not string && val is not PsObject) {
            for (int i = 0; i < arr.Count; i++) {
                list.Add(PsObject.FromValue(arr[i]));
            }
            return list;
        }
        list.Add(PsObject.FromValue(val));
        return list;
    }
}
