#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.OS.PowerShell;

public delegate List<PsObject> PsCmdletHandler(PsCmdletContext context, PsCmdletInvocation invocation);

public sealed record PsCmdletDefinition(
    string Name,
    string Category,
    string Syntax,
    string Summary,
    PsCmdletHandler Handler
);

public sealed class PsCmdletRegistry {
    private readonly Dictionary<string, PsCmdletDefinition> _cmdlets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);

    public void Register(
        string name,
        string category,
        string syntax,
        string summary,
        PsCmdletHandler handler,
        params string[] aliases
    ) {
        PsCmdletDefinition def = new(name, category, syntax, summary, handler);
        _cmdlets[name] = def;
        for (int i = 0; i < aliases.Length; i++) {
            _aliases[aliases[i]] = name;
        }
    }

    public bool TryResolve(string nameOrAlias, out PsCmdletDefinition? definition) {
        if (_cmdlets.TryGetValue(nameOrAlias, out definition)) {
            return true;
        }
        if (_aliases.TryGetValue(nameOrAlias, out string? target)
            && _cmdlets.TryGetValue(target, out definition)) {
            return true;
        }
        definition = null;
        return false;
    }

    public IReadOnlyDictionary<string, PsCmdletDefinition> GetCmdlets() => _cmdlets;
    public IReadOnlyDictionary<string, string> GetAliases() => _aliases;
}

public static class PsBuiltInCmdlets {
    public static PsCmdletRegistry CreateRegistry() {
        PsCmdletRegistry r = new();

        // Pipeline & Formatting
        r.Register("Where-Object", "Pipeline", "Where-Object { script } | Where-Object <Prop> -op <Value>", "Filters objects from the pipeline.", HandleWhereObject, "where", "?");
        r.Register("Select-Object", "Pipeline", "Select-Object [-Property <props>] [-First <n>] [-Last <n>] [-Skip <n>] [-ExpandProperty <prop>]", "Selects properties or subsets of pipeline objects.", HandleSelectObject, "select");
        r.Register("Sort-Object", "Pipeline", "Sort-Object [-Property <prop>] [-Descending]", "Sorts pipeline objects.", HandleSortObject, "sort");
        r.Register("ForEach-Object", "Pipeline", "ForEach-Object { script } | ForEach-Object -MemberName <name>", "Performs an operation against each pipeline object.", HandleForEachObject, "foreach", "%");
        r.Register("Measure-Object", "Pipeline", "Measure-Object [-Property <prop>] [-Sum] [-Average] [-Minimum] [-Maximum]", "Calculates count and numeric statistics on objects.", HandleMeasureObject, "measure");
        r.Register("Format-Table", "Formatting", "Format-Table [-Property <props>]", "Formats output as a table.", HandleFormatTable, "ft");
        r.Register("Format-List", "Formatting", "Format-List [-Property <props>]", "Formats output as a property list.", HandleFormatList, "fl");
        r.Register("Out-String", "Formatting", "Out-String", "Converts objects into text lines.", HandleOutString);

        // Output & Shell Introspection
        r.Register("Write-Output", "Utility", "Write-Output <object...>", "Writes objects to the pipeline.", HandleWriteOutput, "echo", "write");
        r.Register("Write-Host", "Utility", "Write-Host <object...> [-ForegroundColor <Green|Yellow|Red|Cyan>]", "Writes text directly to the console host.", HandleWriteHost);
        r.Register("Write-Warning", "Utility", "Write-Warning <message>", "Writes a warning line.", HandleWriteWarning);
        r.Register("Write-Error", "Utility", "Write-Error <message>", "Writes an error line.", HandleWriteError);
        r.Register("Clear-Host", "Shell", "Clear-Host", "Clears the terminal screen.", HandleClearHost, "clear", "cls");
        r.Register("Get-Command", "Shell", "Get-Command [pattern]", "Lists built-in PowerShell cmdlets.", HandleGetCommand, "gcm");
        r.Register("Get-Alias", "Shell", "Get-Alias [pattern]", "Lists cmdlet aliases.", HandleGetAlias, "gal");
        r.Register("Get-Help", "Shell", "Get-Help [cmdlet]", "Displays command help.", HandleGetHelp, "help", "man");
        r.Register("Get-Variable", "Shell", "Get-Variable [pattern]", "Lists session variables.", HandleGetVariable, "gv");
        r.Register("Set-Variable", "Shell", "Set-Variable -Name <name> -Value <val>", "Sets a session variable.", HandleSetVariable, "sv");
        r.Register("Remove-Variable", "Shell", "Remove-Variable <name>", "Removes a session variable.", HandleRemoveVariable, "rv");

        // FileSystem & Registry Providers
        r.Register("Get-PSDrive", "Providers", "Get-PSDrive", "Lists mounted FileSystem and Registry drives.", HandleGetPsDrive, "gdr", "df", "drives");
        r.Register("Get-Location", "Providers", "Get-Location", "Gets the current working location.", HandleGetLocation, "gl", "pwd");
        r.Register("Set-Location", "Providers", "Set-Location <path>", "Changes the current working drive or folder/key.", HandleSetLocation, "sl", "cd", "chdir");
        r.Register("Get-ChildItem", "Providers", "Get-ChildItem [path]", "Lists files, folders, or HKLM registry subkeys.", HandleGetChildItem, "gci", "ls", "dir");
        r.Register("Get-Content", "Providers", "Get-Content <path> [-TotalCount <n>]", "Reads lines from a file.", HandleGetContent, "gc", "cat", "type");
        r.Register("Set-Content", "Providers", "Set-Content <path> <value>", "Writes or overwrites a file.", HandleSetContent, "sc");
        r.Register("Add-Content", "Providers", "Add-Content <path> <value>", "Appends content to a file.", HandleAddContent, "ac");
        r.Register("New-Item", "Providers", "New-Item <path> [-ItemType Directory|File] [-Value <text>]", "Creates a directory or file.", HandleNewItem, "ni", "mkdir", "md");
        r.Register("Remove-Item", "Providers", "Remove-Item <path> [-Recurse]", "Deletes a file or folder.", HandleRemoveItem, "ri", "rm", "del", "rmdir", "rd");
        r.Register("Copy-Item", "Providers", "Copy-Item <source> <destination> [-Force]", "Copies a file.", HandleCopyItem, "cpi", "cp", "copy");
        r.Register("Move-Item", "Providers", "Move-Item <source> <destination> [-Force]", "Moves or renames a file.", HandleMoveItem, "mi", "mv", "move", "ren", "rename");
        r.Register("Test-Path", "Providers", "Test-Path <path>", "Tests whether a file, folder, or registry path exists.", HandleTestPath);
        r.Register("Get-ItemProperty", "Providers", "Get-ItemProperty [path]", "Reads OsRegistry properties at an HKLM:\\ path.", HandleGetItemProperty, "gp");
        r.Register("Set-ItemProperty", "Providers", "Set-ItemProperty -Path <path> -Name <key> -Value <val> [-Type String|Int32|Boolean]", "Writes an OsRegistry property (requires Admin/System).", HandleSetItemProperty, "sp");
        r.Register("Remove-ItemProperty", "Providers", "Remove-ItemProperty -Path <path> -Name <key>", "Deletes an OsRegistry property (requires Admin/System).", HandleRemoveItemProperty, "rp");

        // YggdrasilOS Native System Cmdlets
        r.Register("Get-Date", "System", "Get-Date", "Gets local date, time, UTC, and timezone.", HandleGetDate, "date", "time");
        r.Register("Get-Display", "System", "Get-Display", "Gets display adapter mode and EDID telemetry.", HandleGetDisplay, "display");
        r.Register("Get-LocalUser", "System", "Get-LocalUser", "Lists local OS user and UAC-only accounts.", HandleGetLocalUser);
        r.Register("Get-WhoAmI", "System", "Get-WhoAmI", "Gets the active signed-in session account.", HandleGetWhoAmI, "whoami");
        r.Register("Get-Window", "System", "Get-Window", "Lists open graphical windows.", HandleGetWindow, "ps", "gps");
        r.Register("Stop-Window", "System", "Stop-Window <id>", "Closes an open window by WindowId.", HandleStopWindow, "kill");
        r.Register("Get-KernelLog", "System", "Get-KernelLog [-Last <n>]", "Gets recent structured kernel log entries.", HandleGetKernelLog, "klog");
        r.Register("Get-BootInfo", "System", "Get-BootInfo", "Gets Live vs Installed boot mode and embedded asset status.", HandleGetBootInfo, "bootinfo");
        r.Register("Test-Executable", "System", "Test-Executable <path>", "Inspects PE/ELF/WASM/YAPP executable headers.", HandleTestExecutable, "inspect");
        r.Register("Start-Process", "Processes", "Start-Process <path> [args...]", "Executes a sandboxed external binary (.wasm).", HandleStartProcess, "run", "exec");
        r.Register("Get-Process", "Processes", "Get-Process", "Lists running and recent external processes.", HandleGetProcess, "gproc");
        r.Register("Stop-Process", "Processes", "Stop-Process <pid>", "Terminates a running external process by PID.", HandleStopProcess, "killproc");
        PsNetworkCmdlets.Register(r);
        r.Register("Exit-Session", "Shell", "Exit-Session", "Closes the PowerShell window or returns to PreOS.", HandleExitSession, "exit", "quit");

        return r;
    }

    private static List<PsObject> HandleWhereObject(PsCmdletContext ctx, PsCmdletInvocation inv) {
        List<PsObject> output = new();
        if (inv.PipelineInput.Count == 0) {
            return output;
        }

        if (TryGetScriptBlockArg(inv, out PsScriptBlockAst? block) && block is not null) {
            for (int i = 0; i < inv.PipelineInput.Count; i++) {
                PsObject item = inv.PipelineInput[i];
                List<PsObject> evalResult = ctx.Evaluator.EvaluateScriptBlock(block, item);
                bool keep = false;
                for (int r = 0; r < evalResult.Count; r++) {
                    if (PsValueConverter.IsTrue(evalResult[r])) {
                        keep = true;
                        break;
                    }
                }
                if (keep) {
                    output.Add(item);
                }
            }
            return output;
        }

        string? propName = inv.PositionalArguments.Count >= 1
            ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0])
            : (inv.TryGetNamed("Property", out object? p) ? PsValueConverter.ToDisplayString(p) : null);

        if (string.IsNullOrWhiteSpace(propName)) {
            ctx.WriteError("Where-Object: Specify a { scriptblock } or comparison syntax (<Property> -eq <Value>).");
            return output;
        }

        string? op = null;
        object? rhs = null;
        foreach (KeyValuePair<string, object?> kv in inv.NamedParameters) {
            if (!string.Equals(kv.Key, "Property", StringComparison.OrdinalIgnoreCase)) {
                op = kv.Key;
                rhs = kv.Value;
                break;
            }
        }
        if (op is null) {
            foreach (string sw in inv.SwitchParameters) {
                op = sw;
                break;
            }
        }

        for (int i = 0; i < inv.PipelineInput.Count; i++) {
            PsObject item = inv.PipelineInput[i];
            item.TryGetProperty(propName, out object? lhs);
            bool keep = op is null
                ? PsValueConverter.IsTrue(lhs)
                : ctx.Evaluator.EvaluateComparison(op, lhs, rhs);
            if (keep) {
                output.Add(item);
            }
        }
        return output;
    }

    private static List<PsObject> HandleSelectObject(PsCmdletContext ctx, PsCmdletInvocation inv) {
        IReadOnlyList<PsObject> input = inv.PipelineInput;
        int skip = GetIntArg(inv, "Skip", 0);
        int start = Math.Clamp(skip, 0, input.Count);
        int count = input.Count - start;

        if (inv.TryGetNamed("First", out object? firstObj) && PsValueConverter.TryToInt64(firstObj, out long firstN)) {
            count = Math.Clamp((int)firstN, 0, count);
        } else if (inv.TryGetNamed("Last", out object? lastObj) && PsValueConverter.TryToInt64(lastObj, out long lastN)) {
            int take = Math.Clamp((int)lastN, 0, count);
            start = start + count - take;
            count = take;
        }

        if (inv.TryGetNamed("ExpandProperty", out object? expandObj)) {
            string expandName = PsValueConverter.ToDisplayString(expandObj);
            List<PsObject> expanded = new();
            for (int i = 0; i < count; i++) {
                if (input[start + i].TryGetProperty(expandName, out object? val) && val is not null) {
                    expanded.Add(PsObject.FromValue(val));
                }
            }
            return expanded;
        }

        List<string>? props = GetStringListArg(inv, "Property", 0);
        List<PsObject> result = new(count);
        for (int i = 0; i < count; i++) {
            PsObject item = input[start + i];
            if (props is null || props.Count == 0) {
                result.Add(item);
                continue;
            }

            Dictionary<string, object?> map = new(StringComparer.OrdinalIgnoreCase);
            for (int p = 0; p < props.Count; p++) {
                string key = props[p];
                item.TryGetProperty(key, out object? val);
                map[key] = val;
            }
            result.Add(new PsObject("Selected.PSCustomObject", null, props, map));
        }
        return result;
    }

    private static List<PsObject> HandleSortObject(PsCmdletContext ctx, PsCmdletInvocation inv) {
        List<PsObject> list = new(inv.PipelineInput);
        string? prop = inv.TryGetNamed("Property", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);
        bool desc = inv.HasSwitch("Descending");

        list.Sort((left, right) => {
            object? lv = left;
            object? rv = right;
            if (!string.IsNullOrWhiteSpace(prop)) {
                left.TryGetProperty(prop, out lv);
                right.TryGetProperty(prop, out rv);
            }
            int cmp = PsValueConverter.CompareValues(lv, rv);
            return desc ? -cmp : cmp;
        });
        return list;
    }

    private static List<PsObject> HandleForEachObject(PsCmdletContext ctx, PsCmdletInvocation inv) {
        List<PsObject> output = new();
        if (inv.TryGetNamed("MemberName", out object? memObj)) {
            string mem = PsValueConverter.ToDisplayString(memObj);
            for (int i = 0; i < inv.PipelineInput.Count; i++) {
                if (inv.PipelineInput[i].TryGetProperty(mem, out object? val) && val is not null) {
                    output.Add(PsObject.FromValue(val));
                }
            }
            return output;
        }

        if (!TryGetScriptBlockArg(inv, out PsScriptBlockAst? block) || block is null) {
            ctx.WriteError("ForEach-Object: Specify a { scriptblock } or -MemberName.");
            return output;
        }

        for (int i = 0; i < inv.PipelineInput.Count; i++) {
            List<PsObject> res = ctx.Evaluator.EvaluateScriptBlock(block, inv.PipelineInput[i]);
            for (int r = 0; r < res.Count; r++) {
                output.Add(res[r]);
            }
        }
        return output;
    }

    private static List<PsObject> HandleMeasureObject(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? prop = inv.TryGetNamed("Property", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);

        bool wantSum = inv.HasSwitch("Sum");
        bool wantAvg = inv.HasSwitch("Average");
        bool wantMin = inv.HasSwitch("Minimum");
        bool wantMax = inv.HasSwitch("Maximum");
        bool computeNumeric = !string.IsNullOrWhiteSpace(prop) || wantSum || wantAvg || wantMin || wantMax;

        long count = inv.PipelineInput.Count;
        double sum = 0;
        double min = 0;
        double max = 0;
        long numericCount = 0;

        if (computeNumeric) {
            for (int i = 0; i < inv.PipelineInput.Count; i++) {
                object? raw = inv.PipelineInput[i];
                if (!string.IsNullOrWhiteSpace(prop)) {
                    inv.PipelineInput[i].TryGetProperty(prop, out raw);
                }
                if (raw is not null && PsValueConverter.TryToDouble(raw, out double num)) {
                    sum += num;
                    if (numericCount == 0) {
                        min = num;
                        max = num;
                    } else {
                        if (num < min) {
                            min = num;
                        }
                        if (num > max) {
                            max = num;
                        }
                    }
                    numericCount++;
                }
            }
        }

        double? avg = numericCount > 0 ? sum / numericCount : null;
        return new List<PsObject> {
            PsObject.Create(
                "GenericMeasureInfo",
                new[] { "Count", "Sum", "Average", "Minimum", "Maximum", "Property" },
                ("Count", count),
                ("Sum", computeNumeric ? sum : (object?)null),
                ("Average", computeNumeric ? avg : null),
                ("Minimum", numericCount > 0 ? min : (object?)null),
                ("Maximum", numericCount > 0 ? max : (object?)null),
                ("Property", prop ?? string.Empty)
            ),
        };
    }

    private static List<PsObject> HandleFormatTable(PsCmdletContext ctx, PsCmdletInvocation inv) {
        List<string>? props = GetStringListArg(inv, "Property", 0);
        PsFormattedBlock block = PsFormatter.FormatTable(inv.PipelineInput, props);
        return new List<PsObject> { PsObject.FromValue(block) };
    }

    private static List<PsObject> HandleFormatList(PsCmdletContext ctx, PsCmdletInvocation inv) {
        List<string>? props = GetStringListArg(inv, "Property", 0);
        PsFormattedBlock block = PsFormatter.FormatList(inv.PipelineInput, props);
        return new List<PsObject> { PsObject.FromValue(block) };
    }

    private static List<PsObject> HandleOutString(PsCmdletContext ctx, PsCmdletInvocation inv) {
        List<PsOutputLine> lines = PsFormatter.RenderDefault(inv.PipelineInput);
        StringBuilder sb = new();
        for (int i = 0; i < lines.Count; i++) {
            if (i > 0) {
                sb.Append('\n');
            }
            sb.Append(lines[i].Text);
        }
        return new List<PsObject> { PsObject.FromValue(sb.ToString()) };
    }

    private static List<PsObject> HandleWriteOutput(PsCmdletContext ctx, PsCmdletInvocation inv) {
        List<PsObject> output = new();
        for (int i = 0; i < inv.PositionalArguments.Count; i++) {
            object? arg = inv.PositionalArguments[i];
            if (arg is IReadOnlyList<object?> arr && arg is not string && arg is not PsObject) {
                for (int j = 0; j < arr.Count; j++) {
                    output.Add(PsObject.FromValue(arr[j]));
                }
            } else {
                output.Add(PsObject.FromValue(arg));
            }
        }
        if (output.Count == 0 && inv.PipelineInput.Count > 0) {
            output.AddRange(inv.PipelineInput);
        }
        return output;
    }

    private static List<PsObject> HandleWriteHost(PsCmdletContext ctx, PsCmdletInvocation inv) {
        PsStreamKind kind = PsStreamKind.Output;
        if (inv.TryGetNamed("ForegroundColor", out object? colorObj)) {
            string c = PsValueConverter.ToDisplayString(colorObj).ToLowerInvariant();
            kind = c switch {
                "green" or "cyan" => PsStreamKind.Accent,
                "yellow" => PsStreamKind.Warning,
                "red" => PsStreamKind.Error,
                _ => PsStreamKind.Output,
            };
        }

        StringBuilder sb = new();
        for (int i = 0; i < inv.PositionalArguments.Count; i++) {
            if (i > 0) {
                sb.Append(' ');
            }
            sb.Append(PsValueConverter.ToDisplayString(inv.PositionalArguments[i]));
        }
        ctx.WriteImmediate(sb.ToString(), kind);
        return new List<PsObject>();
    }

    private static List<PsObject> HandleWriteWarning(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string msg = JoinPositional(inv);
        ctx.WriteImmediate($"WARNING: {msg}", PsStreamKind.Warning);
        return new List<PsObject>();
    }

    private static List<PsObject> HandleWriteError(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string msg = JoinPositional(inv);
        ctx.WriteError($"Write-Error: {msg}");
        return new List<PsObject>();
    }

    private static List<PsObject> HandleClearHost(PsCmdletContext ctx, PsCmdletInvocation inv) {
        ctx.RequestClear();
        return new List<PsObject>();
    }

    private static List<PsObject> HandleGetCommand(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? pattern = inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null;
        IReadOnlyDictionary<string, PsCmdletDefinition> map = ctx.CmdletRegistry.GetCmdlets();
        List<string> names = new(map.Keys);
        names.Sort(StringComparer.OrdinalIgnoreCase);

        List<PsObject> result = new();
        for (int i = 0; i < names.Count; i++) {
            if (!string.IsNullOrWhiteSpace(pattern) && !MatchesFilter(names[i], pattern)) {
                continue;
            }
            PsCmdletDefinition def = map[names[i]];
            result.Add(PsObject.Create(
                "CmdletInfo",
                new[] { "Name", "Category", "Syntax" },
                ("Name", def.Name),
                ("Category", def.Category),
                ("Syntax", def.Syntax),
                ("Summary", def.Summary)
            ));
        }
        return result;
    }

    private static List<PsObject> HandleGetAlias(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? pattern = inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null;
        IReadOnlyDictionary<string, string> map = ctx.CmdletRegistry.GetAliases();
        List<string> names = new(map.Keys);
        names.Sort(StringComparer.OrdinalIgnoreCase);

        List<PsObject> result = new();
        for (int i = 0; i < names.Count; i++) {
            string alias = names[i];
            string defName = map[alias];
            if (!string.IsNullOrWhiteSpace(pattern) && !MatchesFilter(alias, pattern) && !MatchesFilter(defName, pattern)) {
                continue;
            }
            result.Add(PsObject.Create(
                "AliasInfo",
                new[] { "Name", "ResolvedCommand" },
                ("Name", alias),
                ("ResolvedCommand", defName)
            ));
        }
        return result;
    }

    private static List<PsObject> HandleGetHelp(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (inv.PositionalArguments.Count > 0) {
            string target = PsValueConverter.ToDisplayString(inv.PositionalArguments[0]);
            if (ctx.CmdletRegistry.TryResolve(target, out PsCmdletDefinition? def) && def is not null) {
                return new List<PsObject> {
                    PsObject.Create(
                        "HelpInfo",
                        new[] { "Name", "Category", "Syntax", "Summary" },
                        ("Name", def.Name),
                        ("Category", def.Category),
                        ("Syntax", def.Syntax),
                        ("Summary", def.Summary)
                    ),
                };
            }
            ctx.WriteError($"Get-Help: Could not find help topic '{target}'.");
            return new List<PsObject>();
        }

        ctx.WriteImmediate("Yggdrasil PowerShell 7 (Wave 1 Object-Pipeline Core)", PsStreamKind.Accent);
        ctx.WriteImmediate("Navigation: Get-PSDrive (df), Set-Location (cd), Get-ChildItem (ls/dir), Set-Location HKLM:\\System", PsStreamKind.Output);
        ctx.WriteImmediate("Files:      Get-Content (cat), Set-Content (sc), Add-Content (ac), New-Item (mkdir), Remove-Item (rm), Copy-Item (cp), Move-Item (mv)", PsStreamKind.Output);
        ctx.WriteImmediate("Pipelines:  Where-Object (where/?), Select-Object (select), Sort-Object (sort), ForEach-Object (%), Measure-Object, ft, fl", PsStreamKind.Output);
        ctx.WriteImmediate("System:     Get-Date, Get-Display, Get-WhoAmI, Get-LocalUser, Get-Window (ps), Stop-Window (kill), Get-KernelLog (klog), Test-Executable", PsStreamKind.Output);
        ctx.WriteImmediate("Run 'Get-Command' or 'Get-Alias' for full listings, or 'Get-Help <cmdlet>' for details.", PsStreamKind.Accent);
        return new List<PsObject>();
    }

    private static List<PsObject> HandleGetVariable(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? pattern = inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null;
        List<string> keys = new(ctx.Evaluator.Variables.Keys);
        keys.Sort(StringComparer.OrdinalIgnoreCase);

        List<PsObject> result = new();
        for (int i = 0; i < keys.Count; i++) {
            string k = keys[i];
            if (!string.IsNullOrWhiteSpace(pattern) && !MatchesFilter(k, pattern)) {
                continue;
            }
            result.Add(PsObject.Create(
                "PSVariable",
                new[] { "Name", "Value" },
                ("Name", k),
                ("Value", ctx.Evaluator.Variables[k])
            ));
        }
        return result;
    }

    private static List<PsObject> HandleSetVariable(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? name = inv.TryGetNamed("Name", out object? n)
            ? PsValueConverter.ToDisplayString(n)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);
        if (string.IsNullOrWhiteSpace(name)) {
            ctx.WriteError("Set-Variable: -Name is required.");
            return new List<PsObject>();
        }
        object? val = inv.TryGetNamed("Value", out object? v)
            ? v
            : (inv.PositionalArguments.Count > 1 ? inv.PositionalArguments[1] : null);
        ctx.Evaluator.SetVariable(name, val);
        return new List<PsObject>();
    }

    private static List<PsObject> HandleRemoveVariable(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? name = inv.TryGetNamed("Name", out object? n)
            ? PsValueConverter.ToDisplayString(n)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);
        if (!string.IsNullOrWhiteSpace(name)) {
            ctx.Evaluator.RemoveVariable(name);
        }
        return new List<PsObject>();
    }

    private static List<PsObject> HandleGetPsDrive(PsCmdletContext ctx, PsCmdletInvocation inv) {
        return ctx.Providers.GetDrives();
    }

    private static List<PsObject> HandleGetLocation(PsCmdletContext ctx, PsCmdletInvocation inv) {
        return new List<PsObject> {
            PsObject.Create(
                "PathInfo",
                new[] { "Path" },
                ("Path", ctx.CurrentLocation)
            ),
        };
    }

    private static List<PsObject> HandleSetLocation(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);

        if (string.IsNullOrWhiteSpace(rawPath)) {
            return new List<PsObject>();
        }

        if (!ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out string resolveErr)) {
            ctx.WriteError($"Set-Location: {resolveErr}");
            return new List<PsObject>();
        }

        try {
            if (!ctx.Providers.ContainerExists(target)) {
                ctx.WriteError($"Set-Location: Cannot find path '{target.DisplayPath}' because it does not exist.");
                return new List<PsObject>();
            }
            ctx.CurrentLocation = target.DisplayPath;
        } catch (IOException ex) {
            ctx.Log.Warning("PowerShell", $"Set-Location failed for '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Set-Location: {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            ctx.Log.Warning("PowerShell", $"Set-Location denied for '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Set-Location: {ex.Message}");
        }

        return new List<PsObject>();
    }

    private static List<PsObject> HandleGetChildItem(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);

        if (!ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out string err)) {
            ctx.WriteError($"Get-ChildItem: {err}");
            return new List<PsObject>();
        }

        try {
            return ctx.Providers.GetChildItems(target);
        } catch (DirectoryNotFoundException ex) {
            ctx.WriteError($"Get-ChildItem: {ex.Message}");
        } catch (IOException ex) {
            ctx.Log.Warning("PowerShell", $"Get-ChildItem I/O error on '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Get-ChildItem: {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            ctx.Log.Warning("PowerShell", $"Get-ChildItem access denied on '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Get-ChildItem: {ex.Message}");
        }

        return new List<PsObject>();
    }

    private static List<PsObject> HandleGetContent(PsCmdletContext ctx, PsCmdletInvocation inv) {
        List<PsObject> lines = new();
        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);

        if (string.IsNullOrWhiteSpace(rawPath)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out string err)) {
            ctx.WriteError("Get-Content: Valid file path is required.");
            return lines;
        }
        if (target.Provider != PsProviderKind.FileSystem) {
            ctx.WriteError("Get-Content: Supported on FileSystem paths only (use Get-ItemProperty for HKLM:\\).");
            return lines;
        }

        try {
            if (!ctx.FileSystem.FileExists(target.DisplayPath)) {
                ctx.WriteError($"Get-Content: Cannot find path '{target.DisplayPath}' because it does not exist.");
                return lines;
            }

            long len = ctx.FileSystem.GetFileLength(target.DisplayPath);
            byte[] header = ctx.FileSystem.ReadHeaderBytes(target.DisplayPath, Math.Min(256, (int)Math.Max(0, len)));
            for (int i = 0; i < header.Length; i++) {
                if (header[i] == 0) {
                    ctx.WriteError($"Get-Content: '{target.DisplayPath}' appears to be binary ({len} bytes). Use 'Test-Executable' to inspect headers.");
                    return lines;
                }
            }

            string text = len <= 65536
                ? ctx.FileSystem.ReadAllText(target.DisplayPath)
                : Encoding.UTF8.GetString(ctx.FileSystem.ReadHeaderBytes(target.DisplayPath, 65536));

            string[] split = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int limit = split.Length;
            if (inv.TryGetNamed("TotalCount", out object? tc) && PsValueConverter.TryToInt64(tc, out long tcn)) {
                limit = Math.Clamp((int)tcn, 0, limit);
            } else if (inv.TryGetNamed("First", out object? fc) && PsValueConverter.TryToInt64(fc, out long fcn)) {
                limit = Math.Clamp((int)fcn, 0, limit);
            }

            for (int i = 0; i < limit; i++) {
                lines.Add(PsObject.FromValue(split[i]));
            }
            return lines;
        } catch (IOException ex) {
            ctx.Log.Warning("PowerShell", $"Get-Content I/O error on '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Get-Content: {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            ctx.Log.Warning("PowerShell", $"Get-Content denied on '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Get-Content: {ex.Message}");
        }

        return lines;
    }

    private static List<PsObject> HandleSetContent(PsCmdletContext ctx, PsCmdletInvocation inv) {
        WriteFileContent(ctx, inv, append: false, cmdName: "Set-Content");
        return new List<PsObject>();
    }

    private static List<PsObject> HandleAddContent(PsCmdletContext ctx, PsCmdletInvocation inv) {
        WriteFileContent(ctx, inv, append: true, cmdName: "Add-Content");
        return new List<PsObject>();
    }

    private static void WriteFileContent(PsCmdletContext ctx, PsCmdletInvocation inv, bool append, string cmdName) {
        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);

        if (string.IsNullOrWhiteSpace(rawPath)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out string err)) {
            ctx.WriteError($"{cmdName}: Valid file path is required.");
            return;
        }
        if (target.Provider != PsProviderKind.FileSystem) {
            ctx.WriteError($"{cmdName}: Supported on FileSystem paths only.");
            return;
        }
        if (ctx.Volumes.IsDriveReadOnly(target.DisplayPath)) {
            ctx.WriteError($"{cmdName}: Drive is read-only ({target.DisplayPath}).");
            return;
        }
        if (ProtectedSystemPaths.IsProtectedSystemFile(target.DisplayPath)) {
            ctx.WriteError($"{cmdName}: {ProtectedSystemPaths.GetProtectionReason(target.DisplayPath)}");
            return;
        }

        StringBuilder contentBuilder = new();
        if (inv.TryGetNamed("Value", out object? namedVal)) {
            contentBuilder.Append(PsValueConverter.ToDisplayString(namedVal));
        } else if (inv.PositionalArguments.Count > 1) {
            for (int i = 1; i < inv.PositionalArguments.Count; i++) {
                if (i > 1) {
                    contentBuilder.Append('\n');
                }
                contentBuilder.Append(PsValueConverter.ToDisplayString(inv.PositionalArguments[i]));
            }
        } else if (inv.PipelineInput.Count > 0) {
            for (int i = 0; i < inv.PipelineInput.Count; i++) {
                if (i > 0) {
                    contentBuilder.Append('\n');
                }
                contentBuilder.Append(PsValueConverter.ToDisplayString(inv.PipelineInput[i]));
            }
        } else {
            ctx.WriteError($"{cmdName}: Specify -Value or pipe content into {cmdName}.");
            return;
        }

        try {
            string newText = contentBuilder.ToString();
            if (append && ctx.FileSystem.FileExists(target.DisplayPath)) {
                string existing = ctx.FileSystem.ReadAllText(target.DisplayPath);
                if (existing.Length > 0 && !existing.EndsWith("\n", StringComparison.Ordinal)) {
                    existing += "\n";
                }
                ctx.FileSystem.WriteAllText(target.DisplayPath, existing + newText);
            } else {
                ctx.FileSystem.WriteAllText(target.DisplayPath, newText);
            }
        } catch (IOException ex) {
            ctx.Log.Warning("PowerShell", $"{cmdName} I/O error on '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"{cmdName}: {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            ctx.Log.Warning("PowerShell", $"{cmdName} denied on '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"{cmdName}: {ex.Message}");
        }
    }

    private static List<PsObject> HandleNewItem(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);

        if (string.IsNullOrWhiteSpace(rawPath)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out string err)) {
            ctx.WriteError("New-Item: Valid path is required.");
            return new List<PsObject>();
        }
        if (target.Provider != PsProviderKind.FileSystem) {
            ctx.WriteError("New-Item: Registry keys are created via Set-ItemProperty.");
            return new List<PsObject>();
        }
        if (ctx.Volumes.IsDriveReadOnly(target.DisplayPath)) {
            ctx.WriteError($"New-Item: Drive is read-only ({target.DisplayPath}).");
            return new List<PsObject>();
        }
        if (ProtectedSystemPaths.IsProtectedSystemFile(target.DisplayPath)) {
            ctx.WriteError($"New-Item: {ProtectedSystemPaths.GetProtectionReason(target.DisplayPath)}");
            return new List<PsObject>();
        }

        bool isDirectory = inv.InvokedName.Equals("mkdir", StringComparison.OrdinalIgnoreCase)
            || inv.InvokedName.Equals("md", StringComparison.OrdinalIgnoreCase);

        if (inv.TryGetNamed("ItemType", out object? typeObj)) {
            string typeStr = PsValueConverter.ToDisplayString(typeObj);
            if (typeStr.Equals("Directory", StringComparison.OrdinalIgnoreCase)
                || typeStr.Equals("Folder", StringComparison.OrdinalIgnoreCase)) {
                isDirectory = true;
            } else if (typeStr.Equals("File", StringComparison.OrdinalIgnoreCase)) {
                isDirectory = false;
            }
        }

        try {
            if (isDirectory) {
                ctx.FileSystem.EnsureDirectory(target.DisplayPath);
                return new List<PsObject> {
                    PsObject.Create(
                        "DirectoryInfo",
                        new[] { "Mode", "Name", "FullName" },
                        ("Mode", "d-----"),
                        ("Name", PsProviderRegistry.ExtractLeafName(target.DisplayPath)),
                        ("FullName", PsProviderRegistry.EnsureTrailingSlash(target.DisplayPath))
                    ),
                };
            }

            string initialValue = inv.TryGetNamed("Value", out object? valObj)
                ? PsValueConverter.ToDisplayString(valObj)
                : string.Empty;
            ctx.FileSystem.WriteAllText(target.DisplayPath, initialValue);
            return new List<PsObject> {
                PsObject.Create(
                    "FileInfo",
                    new[] { "Mode", "Length", "Name", "FullName" },
                    ("Mode", "-a----"),
                    ("Length", (long)Encoding.UTF8.GetByteCount(initialValue)),
                    ("Name", PsProviderRegistry.ExtractLeafName(target.DisplayPath)),
                    ("FullName", target.DisplayPath)
                ),
            };
        } catch (IOException ex) {
            ctx.Log.Warning("PowerShell", $"New-Item failed for '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"New-Item: {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            ctx.Log.Warning("PowerShell", $"New-Item denied for '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"New-Item: {ex.Message}");
        }

        return new List<PsObject>();
    }

    private static List<PsObject> HandleRemoveItem(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);

        if (string.IsNullOrWhiteSpace(rawPath)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out string err)) {
            ctx.WriteError("Remove-Item: Valid path is required.");
            return new List<PsObject>();
        }
        if (target.Provider != PsProviderKind.FileSystem) {
            ctx.WriteError("Remove-Item: Use Remove-ItemProperty for HKLM:\\ keys.");
            return new List<PsObject>();
        }
        if (ctx.Volumes.IsDriveReadOnly(target.DisplayPath)) {
            ctx.WriteError($"Remove-Item: Drive is read-only ({target.DisplayPath}).");
            return new List<PsObject>();
        }
        if (ProtectedSystemPaths.IsProtectedSystemFile(target.DisplayPath)) {
            ctx.WriteError($"Remove-Item: {ProtectedSystemPaths.GetProtectionReason(target.DisplayPath)}");
            return new List<PsObject>();
        }

        bool recurse = inv.HasSwitch("Recurse") || inv.HasSwitch("r")
            || inv.InvokedName.Equals("rmdir", StringComparison.OrdinalIgnoreCase)
            || inv.InvokedName.Equals("rd", StringComparison.OrdinalIgnoreCase);

        try {
            if (ctx.FileSystem.DirectoryExists(target.DisplayPath)) {
                if (target.DisplayPath.Length <= 3) {
                    ctx.WriteError("Remove-Item: Cannot remove a drive root.");
                    return new List<PsObject>();
                }
                ctx.FileSystem.DeleteDirectory(target.DisplayPath, recurse);
                return new List<PsObject>();
            }
            if (ctx.FileSystem.FileExists(target.DisplayPath)) {
                ctx.FileSystem.DeleteFile(target.DisplayPath);
                return new List<PsObject>();
            }
            ctx.WriteError($"Remove-Item: Cannot find path '{target.DisplayPath}' because it does not exist.");
        } catch (IOException ex) {
            ctx.Log.Warning("PowerShell", $"Remove-Item failed for '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Remove-Item: {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            ctx.Log.Warning("PowerShell", $"Remove-Item denied for '{target.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Remove-Item: {ex.Message}");
        }

        return new List<PsObject>();
    }

    private static List<PsObject> HandleCopyItem(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!TryResolveSourceAndDest(ctx, inv, "Copy-Item", out PsResolvedPath src, out PsResolvedPath dst)) {
            return new List<PsObject>();
        }
        if (ctx.Volumes.IsDriveReadOnly(dst.DisplayPath)) {
            ctx.WriteError($"Copy-Item: Destination drive is read-only ({dst.DisplayPath}).");
            return new List<PsObject>();
        }

        bool force = inv.HasSwitch("Force");
        try {
            if (!ctx.FileSystem.FileExists(src.DisplayPath)) {
                ctx.WriteError($"Copy-Item: Source file not found '{src.DisplayPath}'.");
                return new List<PsObject>();
            }
            string destPath = ResolveDestinationFilePath(ctx, src.DisplayPath, dst.DisplayPath);
            if (ProtectedSystemPaths.IsProtectedSystemFile(destPath)) {
                ctx.WriteError($"Copy-Item: {ProtectedSystemPaths.GetProtectionReason(destPath)}");
                return new List<PsObject>();
            }
            ctx.FileSystem.CopyFile(src.DisplayPath, destPath, force);
        } catch (IOException ex) {
            ctx.Log.Warning("PowerShell", $"Copy-Item failed '{src.DisplayPath}' -> '{dst.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Copy-Item: {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            ctx.Log.Warning("PowerShell", $"Copy-Item denied '{src.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Copy-Item: {ex.Message}");
        }
        return new List<PsObject>();
    }

    private static List<PsObject> HandleMoveItem(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!TryResolveSourceAndDest(ctx, inv, "Move-Item", out PsResolvedPath src, out PsResolvedPath dst)) {
            return new List<PsObject>();
        }
        if (ctx.Volumes.IsDriveReadOnly(src.DisplayPath) || ctx.Volumes.IsDriveReadOnly(dst.DisplayPath)) {
            ctx.WriteError("Move-Item: Source or destination drive is read-only.");
            return new List<PsObject>();
        }

        bool force = inv.HasSwitch("Force");
        try {
            if (!ctx.FileSystem.FileExists(src.DisplayPath)) {
                ctx.WriteError($"Move-Item: Source file not found '{src.DisplayPath}'.");
                return new List<PsObject>();
            }
            string destPath = ResolveDestinationFilePath(ctx, src.DisplayPath, dst.DisplayPath);
            if (ProtectedSystemPaths.IsProtectedSystemFile(src.DisplayPath)) {
                ctx.WriteError($"Move-Item: {ProtectedSystemPaths.GetProtectionReason(src.DisplayPath)}");
                return new List<PsObject>();
            }
            if (ProtectedSystemPaths.IsProtectedSystemFile(destPath)) {
                ctx.WriteError($"Move-Item: {ProtectedSystemPaths.GetProtectionReason(destPath)}");
                return new List<PsObject>();
            }
            ctx.FileSystem.MoveFile(src.DisplayPath, destPath, force);
        } catch (IOException ex) {
            ctx.Log.Warning("PowerShell", $"Move-Item failed '{src.DisplayPath}' -> '{dst.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Move-Item: {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            ctx.Log.Warning("PowerShell", $"Move-Item denied '{src.DisplayPath}': {ex.Message}");
            ctx.WriteError($"Move-Item: {ex.Message}");
        }
        return new List<PsObject>();
    }

    private static List<PsObject> HandleTestPath(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);
        if (string.IsNullOrWhiteSpace(rawPath)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out _)) {
            return new List<PsObject> { PsObject.FromValue(false) };
        }
        return new List<PsObject> { PsObject.FromValue(ctx.Providers.PathExists(target)) };
    }

    private static List<PsObject> HandleGetItemProperty(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);

        if (!ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out string err)) {
            ctx.WriteError($"Get-ItemProperty: {err}");
            return new List<PsObject>();
        }
        if (target.Provider != PsProviderKind.Registry) {
            return ctx.Providers.GetChildItems(target);
        }

        PsObject? props = ctx.Providers.GetRegistryProperties(target);
        if (props is null) {
            ctx.WriteError($"Get-ItemProperty: No properties at '{target.DisplayPath}'.");
            return new List<PsObject>();
        }
        return new List<PsObject> { props };
    }

    private static List<PsObject> HandleSetItemProperty(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!IsAdminSession(ctx)) {
            ctx.WriteError("Set-ItemProperty: Administrator or SYSTEM privilege is required to modify HKLM:\\.");
            return new List<PsObject>();
        }

        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);
        string? name = inv.TryGetNamed("Name", out object? n)
            ? PsValueConverter.ToDisplayString(n)
            : (inv.PositionalArguments.Count > 1 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[1]) : null);
        object? value = inv.TryGetNamed("Value", out object? v)
            ? v
            : (inv.PositionalArguments.Count > 2 ? inv.PositionalArguments[2] : null);

        if (string.IsNullOrWhiteSpace(name)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out _)
            || target.Provider != PsProviderKind.Registry) {
            ctx.WriteError("Set-ItemProperty: Provide an HKLM:\\ path, -Name, and -Value.");
            return new List<PsObject>();
        }

        string fullKey = target.RegistryKeyPath + "\\" + name.Trim();
        object? unwrapped = PsValueConverter.Unwrap(value);
        string? explicitType = inv.TryGetNamed("Type", out object? t) ? PsValueConverter.ToDisplayString(t) : null;

        if ((string.Equals(explicitType, "Int32", StringComparison.OrdinalIgnoreCase) || unwrapped is long || unwrapped is int)
            && PsValueConverter.TryToInt64(unwrapped, out long intVal)) {
            ctx.Registry.SetInt(fullKey, (int)intVal);
        } else if (string.Equals(explicitType, "Boolean", StringComparison.OrdinalIgnoreCase) || unwrapped is bool) {
            ctx.Registry.SetBool(fullKey, PsValueConverter.IsTrue(unwrapped));
        } else {
            ctx.Registry.SetString(fullKey, PsValueConverter.ToDisplayString(unwrapped));
        }
        ctx.Registry.Save();
        return new List<PsObject>();
    }

    private static List<PsObject> HandleRemoveItemProperty(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (!IsAdminSession(ctx)) {
            ctx.WriteError("Remove-ItemProperty: Administrator or SYSTEM privilege is required to modify HKLM:\\.");
            return new List<PsObject>();
        }

        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);
        string? name = inv.TryGetNamed("Name", out object? n)
            ? PsValueConverter.ToDisplayString(n)
            : (inv.PositionalArguments.Count > 1 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[1]) : null);

        if (string.IsNullOrWhiteSpace(name)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out _)
            || target.Provider != PsProviderKind.Registry) {
            ctx.WriteError("Remove-ItemProperty: Provide an HKLM:\\ path and -Name.");
            return new List<PsObject>();
        }

        string fullKey = target.RegistryKeyPath + "\\" + name.Trim();
        if (!ctx.Registry.DeleteKey(fullKey)) {
            ctx.WriteError($"Remove-ItemProperty: Key '{fullKey}' does not exist.");
            return new List<PsObject>();
        }
        ctx.Registry.Save();
        return new List<PsObject>();
    }

    private static List<PsObject> HandleGetDate(PsCmdletContext ctx, PsCmdletInvocation inv) {
        DateTime local = ctx.Time.GetLocalNow();
        DateTime utc = ctx.Time.GetUtcNow();
        return new List<PsObject> {
            PsObject.Create(
                "DateTime",
                new[] { "LocalTime", "Date", "TimeZone", "Format" },
                ("LocalTime", ctx.Time.FormatTime(local, includeSeconds: true)),
                ("Date", local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ("TimeZone", ctx.Time.CurrentTimeZoneId),
                ("Format", ctx.Time.Use24HourClock ? "24-Hour" : "12-Hour"),
                ("UtcNow", utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
            ),
        };
    }

    private static List<PsObject> HandleGetDisplay(PsCmdletContext ctx, PsCmdletInvocation inv) {
        DisplayInfo d = ctx.DisplayMode.GetDisplayInfo();
        string edidText = d.Edid.HasValue
            ? $"{d.Edid.Value.MonitorName} [{d.Edid.Value.ManufacturerId}] {d.Edid.Value.PreferredWidth}x{d.Edid.Value.PreferredHeight}@{d.Edid.Value.PreferredRefreshHz}Hz"
            : "None";

        return new List<PsObject> {
            PsObject.Create(
                "DisplayInfo",
                new[] { "DriverName", "Resolution", "ColorFormat", "SupportsModeSwitching", "EDID" },
                ("DriverName", d.DriverName),
                ("DeviceName", d.DeviceName),
                ("Resolution", $"{d.Width}x{d.Height}"),
                ("Width", (long)d.Width),
                ("Height", (long)d.Height),
                ("ColorFormat", string.IsNullOrEmpty(d.ColorFormat) ? $"{d.BitsPerPixel}-bit" : d.ColorFormat),
                ("SupportsModeSwitching", d.SupportsModeSwitching),
                ("EDID", edidText)
            ),
        };
    }

    private static List<PsObject> HandleGetLocalUser(PsCmdletContext ctx, PsCmdletInvocation inv) {
        IReadOnlyList<UserAccount> accounts = ctx.Accounts.ListAccounts();
        List<PsObject> result = new(accounts.Count);
        for (int i = 0; i < accounts.Count; i++) {
            UserAccount a = accounts[i];
            result.Add(PsObject.Create(
                "LocalUser",
                new[] { "Name", "PrivilegeLevel", "IsInteractive", "HasPassword" },
                ("Name", a.Username),
                ("PrivilegeLevel", a.PrivilegeLevel.ToString()),
                ("IsInteractive", a.IsInteractive),
                ("HasPassword", a.HasPassword),
                ("AccountId", a.AccountId)
            ));
        }
        return result;
    }

    private static List<PsObject> HandleGetWhoAmI(PsCmdletContext ctx, PsCmdletInvocation inv) {
        UserAccount? active = ctx.SessionManager.ActiveAccount;
        if (active is null) {
            return new List<PsObject> {
                PsObject.Create(
                    "SessionIdentity",
                    new[] { "Username", "PrivilegeLevel", "State" },
                    ("Username", "SignedOut"),
                    ("PrivilegeLevel", "None"),
                    ("State", ctx.SessionManager.State.ToString())
                ),
            };
        }

        return new List<PsObject> {
            PsObject.Create(
                "SessionIdentity",
                new[] { "Username", "PrivilegeLevel", "IsInteractive", "State" },
                ("Username", active.Username),
                ("PrivilegeLevel", active.PrivilegeLevel.ToString()),
                ("IsInteractive", active.IsInteractive),
                ("State", ctx.SessionManager.State.ToString())
            ),
        };
    }

    private static List<PsObject> HandleGetWindow(PsCmdletContext ctx, PsCmdletInvocation inv) {
        List<PsObject> result = new();
        if (ctx.WindowManager is null) {
            return result;
        }
        IReadOnlyList<WindowSnapshot> windows = ctx.WindowManager.GetWindows();
        for (int i = 0; i < windows.Count; i++) {
            WindowSnapshot w = windows[i];
            result.Add(PsObject.Create(
                "WindowInfo",
                new[] { "Id", "Title", "AppId", "State", "IsFocused" },
                ("Id", (long)w.WindowId),
                ("Title", w.Title),
                ("AppId", w.AppId),
                ("State", w.State.ToString()),
                ("IsFocused", w.IsFocused),
                ("Width", (long)w.Bounds.Width),
                ("Height", (long)w.Bounds.Height)
            ));
        }
        return result;
    }

    private static List<PsObject> HandleStopWindow(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (ctx.WindowManager is null) {
            ctx.WriteError("Stop-Window: Window manager is not available in PreOS mode.");
            return new List<PsObject>();
        }

        object? idObj = inv.TryGetNamed("Id", out object? idNamed)
            ? idNamed
            : (inv.PositionalArguments.Count > 0 ? inv.PositionalArguments[0] : null);
        if (!PsValueConverter.TryToInt64(idObj, out long id) || !ctx.WindowManager.CloseWindow((int)id)) {
            ctx.WriteError($"Stop-Window: Window Id '{PsValueConverter.ToDisplayString(idObj)}' was not found.");
        }
        return new List<PsObject>();
    }

    private static List<PsObject> HandleGetKernelLog(PsCmdletContext ctx, PsCmdletInvocation inv) {
        IReadOnlyList<LogEntry> entries = ctx.Log.GetRecentEntries(512);
        int count = entries.Count;
        object? lastObj = inv.TryGetNamed("Last", out object? l)
            ? l
            : (inv.PositionalArguments.Count > 0 ? inv.PositionalArguments[0] : null);
        if (lastObj is not null && PsValueConverter.TryToInt64(lastObj, out long n)) {
            count = Math.Clamp((int)n, 0, entries.Count);
        }

        int start = entries.Count - count;
        List<PsObject> result = new(count);
        for (int i = start; i < entries.Count; i++) {
            LogEntry e = entries[i];
            result.Add(PsObject.Create(
                "KernelLogEntry",
                new[] { "Time", "Level", "Source", "Message" },
                ("Time", e.TimestampUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
                ("Level", e.Level.ToString()),
                ("Source", e.Source),
                ("Message", e.Message)
            ));
        }
        return result;
    }

    private static List<PsObject> HandleGetBootInfo(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (ctx.BootEnvironment is null) {
            return new List<PsObject> {
                PsObject.Create(
                    "BootEnvironmentInfo",
                    new[] { "Mode", "IsLiveBootMedia", "HasInstalledOsOnDisk" },
                    ("Mode", "Unknown"),
                    ("IsLiveBootMedia", false),
                    ("HasInstalledOsOnDisk", false)
                ),
            };
        }

        ctx.BootEnvironment.Refresh();
        BootEnvironmentInfo info = ctx.BootEnvironment.GetInfo();
        return new List<PsObject> {
            PsObject.Create(
                "BootEnvironmentInfo",
                new[] { "Mode", "IsLiveBootMedia", "HasInstalledOsOnDisk", "InstalledDrive", "EmbeddedAssets" },
                ("Mode", info.Mode.ToString()),
                ("IsLiveBootMedia", info.IsLiveBootMedia),
                ("HasInstalledOsOnDisk", info.HasInstalledOsOnDisk),
                ("InstalledDrive", info.InstalledSystemDriveRoot ?? string.Empty),
                ("EmbeddedAssets", (long)info.EmbeddedAssetCount),
                ("Cmdline", info.KernelCmdline)
            ),
        };
    }

    private static List<PsObject> HandleTestExecutable(PsCmdletContext ctx, PsCmdletInvocation inv) {
        string? rawPath = inv.TryGetNamed("Path", out object? p)
            ? PsValueConverter.ToDisplayString(p)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);

        if (string.IsNullOrWhiteSpace(rawPath)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out _)) {
            ctx.WriteError("Test-Executable: Valid file path is required.");
            return new List<PsObject>();
        }
        if (target.Provider != PsProviderKind.FileSystem || !ctx.FileSystem.FileExists(target.DisplayPath)) {
            ctx.WriteError($"Test-Executable: File not found '{target.DisplayPath}'.");
            return new List<PsObject>();
        }

        ExecutionDispatchResult res = ctx.ExecutableDispatcher.Dispatch(target.DisplayPath);
        return new List<PsObject> {
            PsObject.Create(
                "ExecutableProbe",
                new[] { "Format", "Architecture", "Personality", "Status", "Message" },
                ("Format", res.ProbeInfo.Format.ToString()),
                ("Architecture", res.ProbeInfo.TargetArchitecture),
                ("Personality", res.PersonalityName),
                ("Status", res.Status.ToString()),
                ("Message", res.Message),
                ("Path", res.ProbeInfo.Path)
            ),
        };
    }

    private static List<PsObject> HandleStartProcess(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (ctx.ProcessManager is null) {
            ctx.WriteError("Start-Process: Process manager is unavailable.");
            return new List<PsObject>();
        }

        string? rawPath = inv.TryGetNamed("FilePath", out object? fp)
            ? PsValueConverter.ToDisplayString(fp)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);

        if (string.IsNullOrWhiteSpace(rawPath)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawPath, out PsResolvedPath target, out _)
            || target.Provider != PsProviderKind.FileSystem) {
            ctx.WriteError("Start-Process: Valid executable path is required.");
            return new List<PsObject>();
        }

        int argStart = inv.TryGetNamed("FilePath", out _) ? 0 : 1;
        string[] args = new string[Math.Max(0, inv.PositionalArguments.Count - argStart)];
        for (int i = 0; i < args.Length; i++) {
            args[i] = PsValueConverter.ToDisplayString(inv.PositionalArguments[argStart + i]);
        }

        ProcessExecutionResult res = ctx.ProcessManager.Launch(
            new ProcessStartRequest(target.DisplayPath, args, ctx.CurrentLocation, AllowGui: ctx.WindowManager is not null)
        );
        PsEvaluator.EmitProcessResult(ctx, res);
        ctx.Evaluator.SetVariable("LASTEXITCODE", (long)res.Process.ExitCode);
        return new List<PsObject>();
    }

    private static List<PsObject> HandleGetProcess(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (ctx.ProcessManager is null) {
            ctx.WriteError("Get-Process: Process manager is unavailable.");
            return new List<PsObject>();
        }
        IReadOnlyList<ProcessInfo> procs = ctx.ProcessManager.GetProcesses();
        List<PsObject> list = new(procs.Count);
        for (int i = 0; i < procs.Count; i++) {
            ProcessInfo p = procs[i];
            list.Add(PsObject.Create(
                "ProcessInfo",
                new[] { "Pid", "Name", "Kind", "State", "ExitCode", "MemKiB", "Insns" },
                ("Pid", (long)p.Pid),
                ("Name", p.Name),
                ("Kind", p.Kind.ToString()),
                ("State", p.State.ToString()),
                ("ExitCode", (long)p.ExitCode),
                ("MemKiB", (long)(p.LinearMemoryBytes / 1024)),
                ("Insns", p.InstructionsExecuted)
            ));
        }
        return list;
    }

    private static List<PsObject> HandleStopProcess(PsCmdletContext ctx, PsCmdletInvocation inv) {
        if (ctx.ProcessManager is null) {
            ctx.WriteError("Stop-Process: Process manager is unavailable.");
            return new List<PsObject>();
        }
        int pid = GetIntArg(inv, "Id", -1);
        if (pid < 0 && inv.PositionalArguments.Count > 0) {
            int.TryParse(PsValueConverter.ToDisplayString(inv.PositionalArguments[0]), out pid);
        }
        if (pid < 0) {
            ctx.WriteError("Stop-Process: Valid numeric PID is required.");
            return new List<PsObject>();
        }
        if (ctx.ProcessManager.KillProcess(pid, out string msg)) {
            ctx.WriteImmediate(msg, PsStreamKind.Output);
        } else {
            ctx.WriteError($"Stop-Process: {msg}");
        }
        return new List<PsObject>();
    }

    private static List<PsObject> HandleExitSession(PsCmdletContext ctx, PsCmdletInvocation inv) {
        ctx.RequestExit();
        return new List<PsObject>();
    }

    private static bool TryGetScriptBlockArg(PsCmdletInvocation inv, out PsScriptBlockAst? block) {
        if (inv.TryGetNamed("FilterScript", out object? fs) && fs is PsScriptBlockAst fsAst) {
            block = fsAst;
            return true;
        }
        if (inv.TryGetNamed("Process", out object? pr) && pr is PsScriptBlockAst prAst) {
            block = prAst;
            return true;
        }
        for (int i = 0; i < inv.PositionalArguments.Count; i++) {
            if (inv.PositionalArguments[i] is PsScriptBlockAst posAst) {
                block = posAst;
                return true;
            }
        }
        block = null;
        return false;
    }

    private static int GetIntArg(PsCmdletInvocation inv, string name, int fallback) {
        if (inv.TryGetNamed(name, out object? val) && PsValueConverter.TryToInt64(val, out long l)) {
            return (int)l;
        }
        return fallback;
    }

    private static List<string>? GetStringListArg(PsCmdletInvocation inv, string namedKey, int positionalIndex) {
        object? raw = null;
        if (inv.TryGetNamed(namedKey, out object? namedVal)) {
            raw = namedVal;
        } else if (positionalIndex >= 0 && positionalIndex < inv.PositionalArguments.Count) {
            raw = inv.PositionalArguments[positionalIndex];
        }

        if (raw is null) {
            return null;
        }

        List<string> list = new();
        if (raw is IReadOnlyList<object?> arr && raw is not string) {
            for (int i = 0; i < arr.Count; i++) {
                string s = PsValueConverter.ToDisplayString(arr[i]).Trim();
                if (s.Length > 0) {
                    list.Add(s);
                }
            }
            return list;
        }

        string single = PsValueConverter.ToDisplayString(raw).Trim();
        if (single.Length > 0) {
            list.Add(single);
        }
        return list;
    }

    private static string JoinPositional(PsCmdletInvocation inv) {
        StringBuilder sb = new();
        for (int i = 0; i < inv.PositionalArguments.Count; i++) {
            if (i > 0) {
                sb.Append(' ');
            }
            sb.Append(PsValueConverter.ToDisplayString(inv.PositionalArguments[i]));
        }
        return sb.ToString();
    }

    private static bool TryResolveSourceAndDest(
        PsCmdletContext ctx,
        PsCmdletInvocation inv,
        string cmdName,
        out PsResolvedPath src,
        out PsResolvedPath dst
    ) {
        src = default;
        dst = default;
        string? rawSrc = inv.TryGetNamed("Path", out object? sObj)
            ? PsValueConverter.ToDisplayString(sObj)
            : (inv.PositionalArguments.Count > 0 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[0]) : null);
        string? rawDst = inv.TryGetNamed("Destination", out object? dObj)
            ? PsValueConverter.ToDisplayString(dObj)
            : (inv.PositionalArguments.Count > 1 ? PsValueConverter.ToDisplayString(inv.PositionalArguments[1]) : null);

        if (string.IsNullOrWhiteSpace(rawSrc) || string.IsNullOrWhiteSpace(rawDst)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawSrc, out src, out _)
            || !ctx.Providers.TryResolvePath(ctx.CurrentLocation, rawDst, out dst, out _)) {
            ctx.WriteError($"{cmdName}: Provide source and destination file paths.");
            return false;
        }
        if (src.Provider != PsProviderKind.FileSystem || dst.Provider != PsProviderKind.FileSystem) {
            ctx.WriteError($"{cmdName}: Supported on FileSystem paths only.");
            return false;
        }
        return true;
    }

    private static string ResolveDestinationFilePath(PsCmdletContext ctx, string sourceFile, string dstPath) {
        if (ctx.FileSystem.DirectoryExists(dstPath)) {
            string leaf = PsProviderRegistry.ExtractLeafName(sourceFile);
            return PsProviderRegistry.EnsureTrailingSlash(dstPath) + leaf;
        }
        return dstPath;
    }

    private static bool IsAdminSession(PsCmdletContext ctx) {
        UserAccount? active = ctx.SessionManager.ActiveAccount;
        return active is not null && (active.PrivilegeLevel == PrivilegeLevel.System || active.PrivilegeLevel == PrivilegeLevel.Admin);
    }

    private static bool MatchesFilter(string candidate, string pattern) {
        return pattern.Contains('*') || pattern.Contains('?')
            ? PsValueConverter.MatchesWildcard(candidate, pattern)
            : candidate.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
