using System.Globalization;

namespace StatForge.Core.Output;

/// <summary>How a numeric cell is displayed. Mirrors the formats SPSS uses in its output tables.</summary>
public enum CellFormat
{
    /// <summary>Uses <see cref="Cell.Decimals"/>.</summary>
    Fixed,
    /// <summary>Whole number count (N, Frequency, df when integer).</summary>
    Count,
    /// <summary>Significance: 3 decimals, ".000" style.</summary>
    Sig,
    /// <summary>Percent: 1 decimal.</summary>
    Percent,
    /// <summary>Correlation coefficient: 3 decimals.</summary>
    Correlation,
}

public readonly record struct Cell
{
    public double? Value { get; init; }
    public string? Text { get; init; }
    public CellFormat Format { get; init; }
    public int Decimals { get; init; }
    /// <summary>Suffix such as "*" / "**" (significance flags) or footnote letters "a".</summary>
    public string Marker { get; init; }

    public static Cell Empty => new() { Text = "", Marker = "" };
    public static Cell Of(string text) => new() { Text = text, Marker = "" };
    public static Cell Num(double value, int decimals = 3) => new() { Value = value, Format = CellFormat.Fixed, Decimals = decimals, Marker = "" };
    public static Cell Count(double value) => new() { Value = value, Format = CellFormat.Count, Marker = "" };
    public static Cell Sig(double value) => new() { Value = value, Format = CellFormat.Sig, Decimals = 3, Marker = "" };
    public static Cell Pct(double value) => new() { Value = value, Format = CellFormat.Percent, Decimals = 1, Marker = "" };
    public static Cell Corr(double value, string marker = "") => new() { Value = value, Format = CellFormat.Correlation, Decimals = 3, Marker = marker };

    public static implicit operator Cell(string text) => Of(text);

    public Cell WithMarker(string marker) => this with { Marker = marker };

    public string Display(OutputSettings? settings = null)
    {
        settings ??= OutputSettings.Default;
        string core;
        if (Text != null) core = Text;
        else if (Value is not { } v || double.IsNaN(v)) core = ".";
        else if (double.IsInfinity(v)) core = ".";
        else
        {
            int dec = Format switch
            {
                CellFormat.Count => IsWhole(v) ? 0 : 3,
                CellFormat.Sig or CellFormat.Correlation => 3,
                CellFormat.Percent => 1,
                _ => Decimals,
            };
            core = FormatNumber(v, dec, settings);
            if (Format == CellFormat.Sig && settings.ShowSigAsLessThan && v < 0.001) core = "<" + FormatNumber(0.001, 3, settings);
        }
        return core + (Marker ?? "");
    }

    private static bool IsWhole(double v) => Math.Abs(v - Math.Round(v)) < 1e-9;

    /// <summary>
    /// SPSS output style: thousands separator for large numbers and, by default,
    /// no leading zero for values strictly between -1 and 1 (".500", "-.123").
    /// </summary>
    public static string FormatNumber(double v, int decimals, OutputSettings settings)
    {
        var ci = settings.Culture;
        string s = Math.Abs(v) >= 1000 && settings.ThousandsSeparator
            ? v.ToString("N" + decimals, ci)
            : v.ToString("F" + decimals, ci);
        if (!settings.LeadingZero && decimals > 0)
        {
            string dec = ci.NumberFormat.NumberDecimalSeparator;
            if (s.StartsWith("0" + dec)) s = s[1..];
            else if (s.StartsWith("-0" + dec)) s = "-" + s[2..];
        }
        // Avoid "-.000" for values that round to zero.
        if (s.StartsWith('-') && s.Trim('-', '0', '.', ',') == "") s = s[1..];
        return s;
    }
}

public sealed record OutputSettings
{
    public static readonly OutputSettings Default = new();
    public bool LeadingZero { get; init; }
    public bool ThousandsSeparator { get; init; } = true;
    public bool ShowSigAsLessThan { get; init; }
    public CultureInfo Culture { get; init; } = CultureInfo.InvariantCulture;
}

/// <summary>A header cell spanning one or more columns.</summary>
public sealed record HeaderCell(string Text, int Span = 1);

public sealed class PivotRow
{
    /// <summary>One label per row-dimension level. An empty string merges with the label above (SPSS nested rows).</summary>
    public List<string> Labels { get; } = [];
    public List<Cell> Cells { get; } = [];
    /// <summary>Draws a separator line above this row (start of a new group).</summary>
    public bool GroupStart { get; set; }

    public PivotRow(IEnumerable<string> labels, IEnumerable<Cell> cells)
    {
        Labels.AddRange(labels);
        Cells.AddRange(cells);
    }
}

/// <summary>
/// A presentation table like an SPSS pivot table: title, multi-level column headers,
/// multi-level row labels, numeric cells and footnotes.
/// </summary>
public sealed class PivotTable : OutputItem
{
    public PivotTable(string title) : base(title) { }

    public override string OutlineLabel => Title;

    /// <summary>Number of row-label columns on the left.</summary>
    public int RowLabelLevels { get; set; } = 1;

    /// <summary>Header rows, top to bottom. Each spans the data columns only; <see cref="CornerLabels"/> fill the row-label area.</summary>
    public List<List<HeaderCell>> ColumnHeaders { get; } = [];
    public List<string> CornerLabels { get; } = [];
    public List<PivotRow> Rows { get; } = [];
    public List<string> Footnotes { get; } = [];

    public int DataColumnCount => ColumnHeaders.Count == 0
        ? Rows.Select(r => r.Cells.Count).DefaultIfEmpty(0).Max()
        : ColumnHeaders[^1].Sum(h => h.Span);

    public PivotTable Headers(params string[] leafHeaders)
    {
        ColumnHeaders.Add(leafHeaders.Select(h => new HeaderCell(h)).ToList());
        return this;
    }

    public PivotTable HeaderRow(params HeaderCell[] cells)
    {
        ColumnHeaders.Add(cells.ToList());
        return this;
    }

    public PivotRow AddRow(string label, params Cell[] cells) => AddRow([label], cells);

    public PivotRow AddRow(IEnumerable<string> labels, params Cell[] cells)
    {
        var row = new PivotRow(labels, cells);
        Rows.Add(row);
        return row;
    }

    /// <summary>Plain-text rendering (for logs, clipboard and tests).</summary>
    public string ToText(OutputSettings? settings = null)
    {
        var lines = new List<string[]>();
        int labelCols = RowLabelLevels;
        foreach (var hr in ColumnHeaders)
        {
            var line = new List<string>();
            for (int i = 0; i < labelCols; i++) line.Add(hr == ColumnHeaders[^1] && i < CornerLabels.Count ? CornerLabels[i] : "");
            foreach (var h in hr) { line.Add(h.Text); for (int k = 1; k < h.Span; k++) line.Add(""); }
            lines.Add(line.ToArray());
        }
        foreach (var r in Rows)
        {
            var line = new List<string>();
            for (int i = 0; i < labelCols; i++) line.Add(i < r.Labels.Count ? r.Labels[i] : "");
            line.AddRange(r.Cells.Select(c => c.Display(settings)));
            lines.Add(line.ToArray());
        }
        int cols = lines.Count == 0 ? 0 : lines.Max(l => l.Length);
        var widths = new int[cols];
        foreach (var l in lines) for (int i = 0; i < l.Length; i++) widths[i] = Math.Max(widths[i], l[i].Length);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Title);
        foreach (var l in lines)
            sb.AppendLine(string.Join("  ", l.Select((s, i) => i < labelCols ? s.PadRight(widths[i]) : s.PadLeft(widths[i]))).TrimEnd());
        foreach (var f in Footnotes) sb.AppendLine(f);
        return sb.ToString();
    }
}
