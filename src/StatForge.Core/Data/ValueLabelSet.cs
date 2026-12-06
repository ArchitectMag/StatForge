using System.Globalization;

namespace StatForge.Core.Data;

/// <summary>Value labels for a variable. Keys are numbers for numeric variables, strings for string variables.</summary>
public sealed class ValueLabelSet
{
    private readonly SortedDictionary<double, string> _numeric = new();
    private readonly SortedDictionary<string, string> _string = new(StringComparer.Ordinal);

    public int Count => _numeric.Count + _string.Count;
    public IEnumerable<KeyValuePair<double, string>> Numeric => _numeric;
    public IEnumerable<KeyValuePair<string, string>> Strings => _string;

    public void Set(double value, string label) => _numeric[value] = label;
    public void Set(string value, string label) => _string[value.TrimEnd()] = label;
    public bool Remove(double value) => _numeric.Remove(value);
    public bool Remove(string value) => _string.Remove(value.TrimEnd());
    public void Clear() { _numeric.Clear(); _string.Clear(); }

    public string? Get(double value) => _numeric.TryGetValue(value, out var l) ? l : null;
    public string? Get(string value) => _string.TryGetValue(value.TrimEnd(), out var l) ? l : null;

    public ValueLabelSet Clone()
    {
        var c = new ValueLabelSet();
        foreach (var kv in _numeric) c._numeric[kv.Key] = kv.Value;
        foreach (var kv in _string) c._string[kv.Key] = kv.Value;
        return c;
    }

    /// <summary>Text shown in the Variable View "Values" cell, e.g. <c>{1, Male}...</c>.</summary>
    public override string ToString()
    {
        if (Count == 0) return "None";
        string first = _numeric.Count > 0
            ? $"{{{_numeric.First().Key.ToString("0.##", CultureInfo.InvariantCulture)}, {_numeric.First().Value}}}"
            : $"{{{_string.First().Key}, {_string.First().Value}}}";
        return Count > 1 ? first + "..." : first;
    }
}
