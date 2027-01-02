#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.OS.PowerShell;

public sealed class PowerShellSession : IPowerShellSession {
    private const int MaxTranscriptLines = 500;
    private const int MaxHistoryEntries = 50;

    private readonly PsEvaluator _evaluator;
    private readonly List<PsOutputLine> _transcript = new();
    private readonly List<string> _history = new();
    private int _historyCursor;

    public PowerShellSession(
        string versionString,
        string initialLocation,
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
        IBootEnvironmentService? bootEnvironment = null,
        IProcessManager? processManager = null,
        INetworkService? network = null
    ) {
        PsProviderRegistry providers = new(volumes, fileSystem, registry);
        _evaluator = new PsEvaluator(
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
            versionString,
            initialLocation,
            bootEnvironment,
            processManager,
            network
        );

        AppendLine($"Yggdrasil PowerShell {versionString}", PsStreamKind.Accent);
        AppendLine("Type 'Get-Help' (or 'help') for cmdlets, aliases, pipelines, and HKLM:\\ usage.", PsStreamKind.Output);
    }

    public string CurrentLocation => _evaluator.CurrentLocation;
    public string Prompt => $"PS {CurrentLocation}> ";
    public IReadOnlyList<PsOutputLine> Transcript => _transcript;
    public IReadOnlyList<string> History => _history;

    public PsExecutionResult Execute(string scriptText) {
        string trimmed = (scriptText ?? string.Empty).Trim();
        AppendLine($"{Prompt}{trimmed}", PsStreamKind.Command);
        if (trimmed.Length == 0) {
            return new PsExecutionResult(true, false, false, Array.Empty<PsOutputLine>());
        }

        if (_history.Count == 0 || !string.Equals(_history[_history.Count - 1], trimmed, StringComparison.Ordinal)) {
            _history.Add(trimmed);
            if (_history.Count > MaxHistoryEntries) {
                _history.RemoveAt(0);
            }
        }
        _historyCursor = _history.Count;

        if (!PsParser.TryParse(trimmed, out PsScriptBlockAst ast, out string parseError)) {
            PsOutputLine errLine = new(parseError, PsStreamKind.Error);
            AppendLine(errLine.Text, errLine.Kind);
            return new PsExecutionResult(false, false, false, new[] { errLine });
        }

        PsExecutionResult result = _evaluator.Evaluate(ast);
        if (result.ClearRequested) {
            _transcript.Clear();
        }
        for (int i = 0; i < result.Output.Count; i++) {
            AppendLine(result.Output[i].Text, result.Output[i].Kind);
        }
        return result;
    }

    public string RecallHistoryUp() {
        if (_history.Count == 0) {
            return string.Empty;
        }
        _historyCursor = _historyCursor > 0 ? _historyCursor - 1 : 0;
        return _history[_historyCursor];
    }

    public string RecallHistoryDown() {
        if (_history.Count == 0 || _historyCursor >= _history.Count - 1) {
            _historyCursor = _history.Count;
            return string.Empty;
        }
        _historyCursor++;
        return _history[_historyCursor];
    }

    public void ClearTranscript() {
        _transcript.Clear();
    }

    private void AppendLine(string text, PsStreamKind kind) {
        _transcript.Add(new PsOutputLine(text, kind));
        while (_transcript.Count > MaxTranscriptLines) {
            _transcript.RemoveAt(0);
        }
    }
}
