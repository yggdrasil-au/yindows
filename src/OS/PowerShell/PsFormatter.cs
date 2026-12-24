#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.PowerShell;

public static class PsFormatter {
    private const int MaxTableCellWidth = 48;

    public static List<PsOutputLine> RenderDefault(IReadOnlyList<PsObject> items) {
        List<PsOutputLine> lines = new();
        if (items.Count == 0) {
            return lines;
        }

        List<PsObject> structuredBuffer = new();
        for (int i = 0; i < items.Count; i++) {
            PsObject item = items[i];
            if (item.BaseObject is PsFormattedBlock block) {
                FlushStructured(structuredBuffer, lines);
                for (int b = 0; b < block.Lines.Count; b++) {
                    lines.Add(new PsOutputLine(block.Lines[b], block.IsHeadered && b <= 1 ? PsStreamKind.Header : PsStreamKind.Output));
                }
                continue;
            }

            if (item.IsScalar) {
                FlushStructured(structuredBuffer, lines);
                lines.Add(new PsOutputLine(PsValueConverter.ToDisplayString(item.BaseObject), PsStreamKind.Output));
                continue;
            }

            structuredBuffer.Add(item);
        }

        FlushStructured(structuredBuffer, lines);
        return lines;
    }

    public static PsFormattedBlock FormatTable(IReadOnlyList<PsObject> items, IReadOnlyList<string>? requestedProperties = null) {
        List<string> lines = new();
        if (items.Count == 0) {
            return new PsFormattedBlock(lines);
        }

        IReadOnlyList<string> columns = ResolveColumns(items, requestedProperties);
        if (columns.Count == 0) {
            for (int i = 0; i < items.Count; i++) {
                lines.Add(PsValueConverter.ToDisplayString(items[i]));
            }
            return new PsFormattedBlock(lines);
        }

        int[] widths = new int[columns.Count];
        for (int c = 0; c < columns.Count; c++) {
            widths[c] = columns[c].Length;
        }

        string[,] cells = new string[items.Count, columns.Count];
        for (int r = 0; r < items.Count; r++) {
            for (int c = 0; c < columns.Count; c++) {
                string text = items[r].TryGetProperty(columns[c], out object? val)
                    ? PsValueConverter.ToDisplayString(val)
                    : string.Empty;
                if (text.Length > MaxTableCellWidth) {
                    text = text.Substring(0, MaxTableCellWidth - 3) + "...";
                }
                cells[r, c] = text;
                if (text.Length > widths[c]) {
                    widths[c] = text.Length;
                }
            }
        }

        StringBuilder header = new();
        StringBuilder underline = new();
        for (int c = 0; c < columns.Count; c++) {
            if (c > 0) {
                header.Append("  ");
                underline.Append("  ");
            }
            header.Append(columns[c].PadRight(widths[c]));
            underline.Append(new string('-', columns[c].Length).PadRight(widths[c]));
        }
        lines.Add(header.ToString().TrimEnd());
        lines.Add(underline.ToString().TrimEnd());

        for (int r = 0; r < items.Count; r++) {
            StringBuilder row = new();
            for (int c = 0; c < columns.Count; c++) {
                if (c > 0) {
                    row.Append("  ");
                }
                row.Append(cells[r, c].PadRight(widths[c]));
            }
            lines.Add(row.ToString().TrimEnd());
        }

        return new PsFormattedBlock(lines, isHeadered: true);
    }

    public static PsFormattedBlock FormatList(IReadOnlyList<PsObject> items, IReadOnlyList<string>? requestedProperties = null) {
        List<string> lines = new();
        if (items.Count == 0) {
            return new PsFormattedBlock(lines);
        }

        for (int r = 0; r < items.Count; r++) {
            PsObject item = items[r];
            if (r > 0) {
                lines.Add(string.Empty);
            }

            if (item.IsScalar && (requestedProperties is null || requestedProperties.Count == 0)) {
                lines.Add(PsValueConverter.ToDisplayString(item.BaseObject));
                continue;
            }

            IReadOnlyList<string> props = requestedProperties is not null && requestedProperties.Count > 0
                ? requestedProperties
                : CollectAllPropertyNames(item);

            int maxName = 1;
            for (int p = 0; p < props.Count; p++) {
                if (props[p].Length > maxName) {
                    maxName = props[p].Length;
                }
            }

            for (int p = 0; p < props.Count; p++) {
                string key = props[p];
                string val = item.TryGetProperty(key, out object? rawVal)
                    ? PsValueConverter.ToDisplayString(rawVal)
                    : string.Empty;
                lines.Add($"{key.PadRight(maxName)} : {val}");
            }
        }

        return new PsFormattedBlock(lines, isHeadered: false);
    }

    private static void FlushStructured(List<PsObject> buffer, List<PsOutputLine> output) {
        if (buffer.Count == 0) {
            return;
        }

        IReadOnlyList<string> cols = ResolveColumns(buffer, null);
        PsFormattedBlock block = cols.Count > 0 && cols.Count <= 6
            ? FormatTable(buffer, cols)
            : FormatList(buffer, null);

        for (int i = 0; i < block.Lines.Count; i++) {
            output.Add(new PsOutputLine(block.Lines[i], block.IsHeadered && i <= 1 ? PsStreamKind.Header : PsStreamKind.Output));
        }
        buffer.Clear();
    }

    private static IReadOnlyList<string> ResolveColumns(IReadOnlyList<PsObject> items, IReadOnlyList<string>? requested) {
        if (requested is not null && requested.Count > 0) {
            return requested;
        }

        PsObject first = items[0];
        if (first.DefaultDisplayProperties.Count > 0) {
            return first.DefaultDisplayProperties;
        }

        return CollectAllPropertyNames(first);
    }

    private static List<string> CollectAllPropertyNames(PsObject item) {
        List<string> names = new(item.Properties.Count);
        foreach (KeyValuePair<string, object?> kv in item.Properties) {
            names.Add(kv.Key);
        }
        return names;
    }
}
