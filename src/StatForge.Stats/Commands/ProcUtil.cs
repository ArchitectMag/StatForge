using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands;

/// <summary>A category of a variable: its key (numeric value or string) and display label.</summary>
public sealed record Category(double Num, string? Str, string Label) : IComparable<Category>
{
    public int CompareTo(Category? o) => o == null ? 1 : Str != null ? string.CompareOrdinal(Str, o.Str) : Num.CompareTo(o.Num);
}

internal static class ProcUtil
{
    /// <summary>Runs <paramref name="body"/> once per split-file group, labelling the output when split.</summary>
    public static void ForEachGroup(Session s, OutputProcedure p, Action<CaseGroup> body)
    {
        var groups = s.Groups();
        foreach (var g in groups)
        {
            if (g.Label.Length > 0) p.Add(new OutputText("Split", g.Label, OutputTextKind.Note));
            body(g);
        }
        if (s.Dataset.CaseCount == 0) p.Warn("There are no valid cases for this analysis.");
    }

    public static Category CategoryOf(Session s, Variable v, int row)
    {
        if (v.IsString)
        {
            string sv = s.Dataset.GetString(v)[row];
            return new Category(double.NaN, sv, Session.Label(v, sv));
        }
        double d = s.Dataset.GetNumeric(v)[row];
        return new Category(d, null, Session.FormatValue(v, d));
    }

    /// <summary>Key used to group cases by category (value or string).</summary>
    public static object Key(Session s, Variable v, int row) =>
        v.IsString ? s.Dataset.GetString(v)[row].TrimEnd() : s.Dataset.GetNumeric(v)[row];

    public static double Num(Session s, Variable v, int row) => s.Dataset.GetNumeric(v)[row];

    public static void RequireNumeric(IEnumerable<Variable> vars, string proc)
    {
        foreach (var v in vars)
            if (v.IsString) throw new SyntaxException($"{proc}: {v.Name} is a string variable. Only numeric variables can be analyzed.");
    }

    /// <summary>Rows with no missing values in any of <paramref name="vars"/> (listwise deletion).</summary>
    public static List<int> Listwise(Session s, IReadOnlyList<int> rows, IEnumerable<Variable> vars)
    {
        var list = vars.ToList();
        return rows.Where(r => list.All(v => !s.IsMissing(v, r))).ToList();
    }

    public static double SumW(Session s, IEnumerable<int> rows) => rows.Sum(s.Weight);

    /// <summary>"Case Processing Summary" table (Valid / Missing / Total, N and Percent).</summary>
    public static PivotTable CaseSummary(string title, IEnumerable<(string Label, double Valid, double Missing)> rows, bool rowLabelsAreVariables = true)
    {
        var t = new PivotTable(title);
        t.HeaderRow(new HeaderCell("Cases", 6));
        t.HeaderRow(new HeaderCell("Valid", 2), new HeaderCell("Missing", 2), new HeaderCell("Total", 2));
        t.Headers("N", "Percent", "N", "Percent", "N", "Percent");
        foreach (var (label, valid, missing) in rows)
        {
            double total = valid + missing;
            t.AddRow(label, Cell.Count(valid), Pct(valid, total), Cell.Count(missing), Pct(missing, total), Cell.Count(total), Pct(total, total));
        }
        return t;
    }

    public static Cell Pct(double part, double total) =>
        total > 0 ? new Cell { Value = 100 * part / total, Format = CellFormat.Percent, Text = null, Marker = "%" } : Cell.Of(".");

    /// <summary>Sorted distinct non-missing categories of a variable over the given rows.</summary>
    public static List<Category> Categories(Session s, Variable v, IEnumerable<int> rows) =>
        rows.Where(r => !s.IsMissing(v, r)).Select(r => CategoryOf(s, v, r))
            .GroupBy(c => c.Str ?? c.Num.ToString("R"))
            .Select(g => g.First())
            .OrderBy(c => c)
            .ToList();

    public static object KeyOf(Category c) => c.Str != null ? c.Str.TrimEnd() : c.Num;

    public static string Sig(double p) => p.ToString("0.000");

    /// <summary>Significance flag for correlations: ** p&lt;.01, * p&lt;.05.</summary>
    public static string Flag(double p) => p < 0.01 ? "**" : p < 0.05 ? "*" : "";

    /// <summary>Formats statistic decimals like SPSS: one more decimal than the variable's print format.</summary>
    public static int Dec(Variable v, int extra = 1) => System.Math.Min(v.Decimals + extra, 16);
}
