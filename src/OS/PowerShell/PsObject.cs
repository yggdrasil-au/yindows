#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace yggdrasilKernel.OS.PowerShell;

public sealed class PsFormattedBlock {
    public PsFormattedBlock(IReadOnlyList<string> lines, bool isHeadered = false) {
        Lines = lines;
        IsHeadered = isHeadered;
    }

    public IReadOnlyList<string> Lines { get; }
    public bool IsHeadered { get; }
}

public sealed class PsObject {
    public PsObject(
        string typeName,
        object? baseObject,
        IReadOnlyList<string> defaultDisplayProperties,
        Dictionary<string, object?> properties
    ) {
        TypeName = typeName;
        BaseObject = baseObject;
        DefaultDisplayProperties = defaultDisplayProperties;
        Properties = properties;
    }

    public string TypeName { get; }
    public object? BaseObject { get; }
    public IReadOnlyList<string> DefaultDisplayProperties { get; }
    public Dictionary<string, object?> Properties { get; }

    public bool IsScalar => Properties.Count == 0;

    public static PsObject FromValue(object? value) {
        if (value is PsObject existing) {
            return existing;
        }
        return new PsObject(
            value?.GetType().Name ?? "Null",
            value,
            Array.Empty<string>(),
            new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        );
    }

    public static PsObject Create(
        string typeName,
        IReadOnlyList<string> defaultDisplayProperties,
        params (string Name, object? Value)[] properties
    ) {
        Dictionary<string, object?> map = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < properties.Length; i++) {
            map[properties[i].Name] = properties[i].Value;
        }
        return new PsObject(typeName, null, defaultDisplayProperties, map);
    }

    public bool TryGetProperty(string name, out object? value) {
        if (Properties.TryGetValue(name, out value)) {
            return true;
        }

        if (BaseObject is string str) {
            if (string.Equals(name, "Length", StringComparison.OrdinalIgnoreCase)) {
                value = (long)str.Length;
                return true;
            }
        } else if (BaseObject is IReadOnlyList<object?> list) {
            if (string.Equals(name, "Count", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "Length", StringComparison.OrdinalIgnoreCase)) {
                value = (long)list.Count;
                return true;
            }
        }

        value = null;
        return false;
    }

    public override string ToString() {
        return PsValueConverter.ToDisplayString(this);
    }
}

public static class PsValueConverter {
    public static object? Unwrap(object? value) {
        if (value is PsObject ps && ps.BaseObject is not null && ps.Properties.Count == 0) {
            return ps.BaseObject;
        }
        return value;
    }

    public static bool IsTrue(object? value) {
        object? unwrapped = Unwrap(value);
        if (unwrapped is null) {
            return false;
        }
        if (unwrapped is bool b) {
            return b;
        }
        if (unwrapped is long l) {
            return l != 0;
        }
        if (unwrapped is int i) {
            return i != 0;
        }
        if (unwrapped is ulong ul) {
            return ul != 0;
        }
        if (unwrapped is double d) {
            return d != 0.0;
        }
        if (unwrapped is string s) {
            return s.Length > 0;
        }
        if (unwrapped is IReadOnlyList<object?> list) {
            return list.Count > 0;
        }
        if (unwrapped is PsObject ps) {
            if (ps.BaseObject is not null) {
                return IsTrue(ps.BaseObject);
            }
            return ps.Properties.Count > 0;
        }
        return true;
    }

    public static bool TryToInt64(object? value, out long result) {
        object? unwrapped = Unwrap(value);
        if (unwrapped is long l) {
            result = l;
            return true;
        }
        if (unwrapped is int i) {
            result = i;
            return true;
        }
        if (unwrapped is ulong ul && ul <= long.MaxValue) {
            result = (long)ul;
            return true;
        }
        if (unwrapped is double d) {
            result = (long)d;
            return true;
        }
        if (unwrapped is string s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)) {
            result = parsed;
            return true;
        }
        if (unwrapped is bool b) {
            result = b ? 1 : 0;
            return true;
        }
        result = 0;
        return false;
    }

    public static bool TryToDouble(object? value, out double result) {
        object? unwrapped = Unwrap(value);
        if (unwrapped is double d) {
            result = d;
            return true;
        }
        if (unwrapped is long l) {
            result = l;
            return true;
        }
        if (unwrapped is int i) {
            result = i;
            return true;
        }
        if (unwrapped is ulong ul) {
            result = ul;
            return true;
        }
        if (unwrapped is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)) {
            result = parsed;
            return true;
        }
        if (unwrapped is bool b) {
            result = b ? 1.0 : 0.0;
            return true;
        }
        result = 0;
        return false;
    }

    public static int CompareValues(object? left, object? right) {
        object? l = Unwrap(left);
        object? r = Unwrap(right);

        if (l is null && r is null) {
            return 0;
        }
        if (l is null) {
            return -1;
        }
        if (r is null) {
            return 1;
        }

        if (l is bool lb && r is bool rb) {
            return lb.CompareTo(rb);
        }

        if (l is long ll && r is long rl) {
            return ll.CompareTo(rl);
        }

        if ((l is long or int or ulong or double) && (r is long or int or ulong or double)
            && TryToDouble(l, out double ld) && TryToDouble(r, out double rd)) {
            return ld.CompareTo(rd);
        }

        if (l is string or bool || r is string or bool) {
            if (l is long or int or ulong or double && TryToDouble(l, out double lNum) && TryToDouble(r, out double rNum)) {
                return lNum.CompareTo(rNum);
            }
            return string.Compare(ToDisplayString(l), ToDisplayString(r), StringComparison.OrdinalIgnoreCase);
        }

        return string.Compare(ToDisplayString(l), ToDisplayString(r), StringComparison.OrdinalIgnoreCase);
    }

    public static bool AreEqual(object? left, object? right) {
        object? l = Unwrap(left);
        object? r = Unwrap(right);

        if (l is null && r is null) {
            return true;
        }
        if (l is null || r is null) {
            return false;
        }

        if (l is bool lb) {
            return lb == IsTrue(r);
        }
        if (r is bool rb) {
            return IsTrue(l) == rb;
        }

        return CompareValues(l, r) == 0;
    }

    public static bool MatchesWildcard(string text, string pattern) {
        if (string.IsNullOrEmpty(pattern)) {
            return string.IsNullOrEmpty(text);
        }

        int ti = 0;
        int pi = 0;
        int starIdx = -1;
        int matchIdx = 0;

        while (ti < text.Length) {
            if (pi < pattern.Length && (pattern[pi] == '?' || char.ToUpperInvariant(pattern[pi]) == char.ToUpperInvariant(text[ti]))) {
                ti++;
                pi++;
            } else if (pi < pattern.Length && pattern[pi] == '*') {
                starIdx = pi++;
                matchIdx = ti;
            } else if (starIdx != -1) {
                pi = starIdx + 1;
                ti = ++matchIdx;
            } else {
                return false;
            }
        }

        while (pi < pattern.Length && pattern[pi] == '*') {
            pi++;
        }
        return pi == pattern.Length;
    }

    public static string ToDisplayString(object? value) {
        if (value is null) {
            return string.Empty;
        }
        if (value is PsObject ps) {
            if (ps.BaseObject is not null && ps.Properties.Count == 0) {
                return ToDisplayString(ps.BaseObject);
            }
            if (ps.BaseObject is string s) {
                return s;
            }
            if (ps.Properties.TryGetValue("Name", out object? nameVal) && nameVal is not null) {
                return ToDisplayString(nameVal);
            }
            if (ps.Properties.Count > 0) {
                StringBuilder sb = new();
                sb.Append("@{");
                bool first = true;
                foreach (KeyValuePair<string, object?> kv in ps.Properties) {
                    if (!first) {
                        sb.Append("; ");
                    }
                    first = false;
                    sb.Append(kv.Key).Append('=').Append(ToDisplayString(kv.Value));
                }
                sb.Append('}');
                return sb.ToString();
            }
            return string.Empty;
        }
        if (value is bool b) {
            return b ? "True" : "False";
        }
        if (value is IReadOnlyList<object?> list) {
            StringBuilder sb = new();
            for (int i = 0; i < list.Count; i++) {
                if (i > 0) {
                    sb.Append(", ");
                }
                sb.Append(ToDisplayString(list[i]));
            }
            return sb.ToString();
        }
        if (value is DateTime dt) {
            return dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        if (value is double d) {
            return d.ToString("0.###", CultureInfo.InvariantCulture);
        }
        if (value is IFormattable fmt) {
            return fmt.ToString(null, CultureInfo.InvariantCulture);
        }
        return value.ToString() ?? string.Empty;
    }
}
