using System.Globalization;
using StatForge.Core.Data;

namespace StatForge.IO;

/// <summary>
/// Builds a <see cref="Dataset"/> from rows of raw cell values (strings, numbers, dates),
/// inferring variable type, decimals, width and measurement level the way SPSS does on import.
/// </summary>
public static class TableBuilder
{
    /// <summary>Numeric variables with fewer unique integer values than this become Nominal (SPSS default 24).</summary>
    public const int NominalThreshold = 24;

    public static Dataset Build(IReadOnlyList<string?> headers, IReadOnlyList<object?[]> rows, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.InvariantCulture;
        var ds = new Dataset();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int cols = Math.Max(headers.Count, rows.Count == 0 ? 0 : rows.Max(r => r.Length));

        for (int c = 0; c < cols; c++)
        {
            string header = c < headers.Count ? headers[c] ?? "" : "";
            string name = Variable.MakeValidName(string.IsNullOrWhiteSpace(header) ? $"VAR{c + 1:00000}" : header, taken);
            var cells = rows.Select(r => c < r.Length ? r[c] : null).ToList();
            var kind = Infer(cells, culture);

            Variable v;
            Column col;
            switch (kind)
            {
                case Kind.Date:
                    v = new Variable(name, VariableType.Date) { Width = 11, Decimals = 0, Measure = MeasureLevel.Scale };
                    col = new NumericColumn(cells.Select(x => x switch
                    {
                        DateTime dt => SpssDate.ToSeconds(dt),
                        string s when DateTime.TryParse(s, culture, DateTimeStyles.None, out var dt) => SpssDate.ToSeconds(dt),
                        _ => double.NaN,
                    }));
                    break;
                case Kind.Numeric:
                    var nums = cells.Select(x => ToNumber(x, culture)).ToList();
                    int decimals = nums.Where(d => !double.IsNaN(d)).Select(DecimalPlaces).DefaultIfEmpty(0).Max();
                    v = new Variable(name, VariableType.Numeric)
                    {
                        Decimals = Math.Min(decimals, 16),
                        Width = Math.Clamp(nums.Where(d => !double.IsNaN(d)).Select(d => d.ToString("F" + Math.Min(decimals, 16), CultureInfo.InvariantCulture).Length).DefaultIfEmpty(8).Max(), 8, 40),
                    };
                    var distinct = nums.Where(d => !double.IsNaN(d)).Distinct().ToList();
                    v.Measure = decimals == 0 && distinct.Count < NominalThreshold ? MeasureLevel.Nominal : MeasureLevel.Scale;
                    col = new NumericColumn(nums);
                    break;
                default:
                    var strs = cells.Select(x => x switch
                    {
                        null => "",
                        DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                        _ => x.ToString() ?? "",
                    }).ToList();
                    int width = Math.Clamp(strs.Select(s => System.Text.Encoding.UTF8.GetByteCount(s)).DefaultIfEmpty(1).Max(), 1, 32767);
                    v = new Variable(name, VariableType.String) { Width = width, Measure = MeasureLevel.Nominal };
                    v.Columns = Math.Clamp(width, 8, 40);
                    col = new StringColumn(strs);
                    break;
            }
            if (!string.IsNullOrWhiteSpace(header) && header.Trim() != name) v.Label = header.Trim();
            if (ds.VariableCount == 0 && ds.CaseCount == 0 && rows.Count > 0) ds.InsertCases(0, rows.Count);
            ds.InsertVariable(ds.VariableCount, v, col);
        }
        ds.IsDirty = false;
        return ds;
    }

    private enum Kind { Numeric, Date, String }

    private static Kind Infer(List<object?> cells, CultureInfo culture)
    {
        bool any = false, allNum = true, allDate = true;
        foreach (var x in cells)
        {
            if (x is null || x is string { Length: 0 } || (x is string s0 && string.IsNullOrWhiteSpace(s0))) continue;
            any = true;
            switch (x)
            {
                case double or float or int or long or decimal or short or byte:
                    allDate = false;
                    break;
                case bool:
                    allDate = false;
                    break;
                case DateTime:
                    allNum = false;
                    break;
                case string s:
                    if (double.IsNaN(ParseNumber(s, culture))) allNum = false;
                    if (!LooksLikeDate(s, culture)) allDate = false;
                    break;
                default:
                    allNum = allDate = false;
                    break;
            }
            if (!allNum && !allDate) return Kind.String;
        }
        if (!any) return Kind.Numeric;
        if (allNum) return Kind.Numeric;
        return allDate ? Kind.Date : Kind.String;
    }

    private static bool LooksLikeDate(string s, CultureInfo culture) =>
        (s.Contains('-') || s.Contains('/') || s.Contains('.')) && s.Any(char.IsDigit) &&
        DateTime.TryParse(s, culture, DateTimeStyles.None, out _) && double.IsNaN(ParseNumber(s, culture));

    private static double ToNumber(object? x, CultureInfo culture) => x switch
    {
        null => double.NaN,
        bool b => b ? 1 : 0,
        string s => ParseNumber(s, culture),
        IConvertible c => c.ToDouble(CultureInfo.InvariantCulture),
        _ => double.NaN,
    };

    public static double ParseNumber(string s, CultureInfo culture)
    {
        s = s.Trim();
        if (s.Length == 0 || s == ".") return double.NaN;
        if (double.TryParse(s, NumberStyles.Float, culture, out var d)) return d;
        if (!Equals(culture, CultureInfo.InvariantCulture) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        return double.NaN;
    }

    private static int DecimalPlaces(double d)
    {
        for (int i = 0; i <= 16; i++)
            if (Math.Abs(d * Math.Pow(10, i) - Math.Round(d * Math.Pow(10, i))) < 1e-9 * Math.Max(1, Math.Abs(d * Math.Pow(10, i)))) return i;
        return 16;
    }
}
