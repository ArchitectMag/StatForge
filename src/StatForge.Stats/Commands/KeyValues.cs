using System.Globalization;
using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands;

/// <summary>
/// Reads KEY=value specifications inside a subcommand, as used by the newer procedures (KNN, LINEAR, MULTIPLE IMPUTATION):
/// the value runs from the "=" to the next KEY= at the same parenthesis depth.
/// </summary>
internal static class KeyValues
{
    /// <summary>The tokens of KEY=…; null when the key is absent.</summary>
    public static List<Token>? Get(IReadOnlyList<Token>? t, string key)
    {
        if (t == null) return null;
        int depth = 0;
        for (int i = 0; i + 1 < t.Count; i++)
        {
            if (t[i].IsPunct("(")) depth++;
            else if (t[i].IsPunct(")")) depth--;
            else if (depth == 0 && t[i].Is(key) && t[i + 1].IsPunct("="))
            {
                var r = new List<Token>();
                int d = 0;
                for (int j = i + 2; j < t.Count; j++)
                {
                    if (d == 0 && r.Count > 0 && j + 1 < t.Count && t[j].Kind == TokenKind.Identifier && t[j + 1].IsPunct("=")) break;
                    if (t[j].IsPunct("(")) d++;
                    else if (t[j].IsPunct(")")) { if (d == 0) break; d--; }
                    r.Add(t[j]);
                }
                return r;
            }
        }
        return null;
    }

    public static List<Token>? Get(Subcommand? s, string key) => Get(s?.Tokens, key);

    /// <summary>The first word of KEY=…, upper-cased; "" when absent.</summary>
    public static string Word(Subcommand? s, string key) => Get(s, key) is { Count: > 0 } r ? r[0].Text.ToUpperInvariant() : "";

    public static string Word(IReadOnlyList<Token>? t, string key) => Get(t, key) is { Count: > 0 } r ? r[0].Text.ToUpperInvariant() : "";

    public static double? Number(IReadOnlyList<Token>? t, string key)
    {
        if (Get(t, key) is not { Count: > 0 } r) return null;
        if (r[0].Kind == TokenKind.Number) return r[0].Number;
        if (r.Count > 1 && r[0].IsPunct("-") && r[1].Kind == TokenKind.Number) return -r[1].Number;
        return double.TryParse(r[0].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    public static double? Number(Subcommand? s, string key) => Number(s?.Tokens, key);

    /// <summary>The tokens inside the parentheses that follow the first word of a value, e.g. FIXED(K=3) → K = 3.</summary>
    public static List<Token> Inner(List<Token>? value)
    {
        if (value == null) return [];
        int open = value.FindIndex(t => t.IsPunct("("));
        if (open < 0) return [];
        int close = value.FindLastIndex(t => t.IsPunct(")"));
        return value.Skip(open + 1).Take((close < 0 ? value.Count : close) - open - 1).ToList();
    }

    /// <summary>A name not yet used in the dataset: <paramref name="stem"/>, or stem_1, stem_2, ….</summary>
    public static string FreeName(StatForge.Core.Data.Dataset ds, string stem)
    {
        if (ds.Find(stem) == null) return stem;
        int i = 1;
        while (ds.Find($"{stem}_{i}") != null) i++;
        return $"{stem}_{i}";
    }
}
