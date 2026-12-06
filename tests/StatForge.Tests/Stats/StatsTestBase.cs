using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.IO;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>Runs syntax on TestData/sample.csv and reads numbers out of the produced pivot tables.</summary>
public abstract class StatsTestBase
{
    protected static Dataset Sample() => CsvImporter.Import(Path.Combine(AppContext.BaseDirectory, "TestData", "sample.csv"));

    protected static OutputDocument Run(string syntax, Dataset? ds = null)
    {
        var doc = new OutputDocument();
        var session = new Session(new DataEditor(ds ?? Sample()), doc);
        session.Run(syntax);
        var errors = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind == OutputTextKind.Error).Select(t => t.Text).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return doc;
    }

    protected static PivotTable Table(OutputDocument doc, string title, bool last = false)
    {
        var tables = doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().Where(t => t.Title.StartsWith(title, StringComparison.Ordinal)).ToList();
        Assert.True(tables.Count > 0, $"No table '{title}'. Tables: {string.Join(", ", doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().Select(t => t.Title))}");
        return last ? tables[^1] : tables[0];
    }

    /// <summary>
    /// The value in the row whose labels (with merged labels carried down) contain all <paramref name="rowLabels"/>,
    /// in the data column whose header path contains all <paramref name="headers"/>.
    /// </summary>
    protected static double Value(PivotTable t, string[] rowLabels, params string[] headers)
    {
        int col = Column(t, headers);
        var carried = new string[t.RowLabelLevels];
        foreach (var r in t.Rows)
        {
            for (int i = 0; i < carried.Length; i++)
            {
                string l = i < r.Labels.Count ? r.Labels[i] : "";
                if (l != "") { carried[i] = l; for (int j = i + 1; j < carried.Length; j++) carried[j] = ""; }
            }
            if (rowLabels.All(x => carried.Any(c => (c ?? "").Equals(x, StringComparison.Ordinal))))
            {
                var cell = r.Cells[col];
                Assert.True(cell.Value.HasValue, $"Cell [{string.Join("/", rowLabels)}; {string.Join("/", headers)}] is not numeric: '{cell.Display()}'");
                return cell.Value!.Value;
            }
        }
        Assert.Fail($"Row {string.Join("/", rowLabels)} not found in '{t.Title}':\n{t.ToText()}");
        return double.NaN;
    }

    protected static double Value(PivotTable t, string rowLabel, params string[] headers) => Value(t, [rowLabel], headers);

    private static int Column(PivotTable t, string[] headers)
    {
        int n = t.DataColumnCount;
        if (headers.Length == 0) return 0;
        for (int c = 0; c < n; c++)
        {
            var path = new List<string>();
            foreach (var hr in t.ColumnHeaders)
            {
                int pos = 0;
                foreach (var h in hr)
                {
                    if (c >= pos && c < pos + h.Span) { path.Add(h.Text); break; }
                    pos += h.Span;
                }
            }
            if (headers.All(h => path.Contains(h))) return c;
        }
        Assert.Fail($"Column {string.Join("/", headers)} not found in '{t.Title}':\n{t.ToText()}");
        return -1;
    }

    protected static void Near(double expected, double actual, double tol = 1e-6) =>
        Assert.True(Math.Abs(expected - actual) <= tol * Math.Max(1, Math.Abs(expected)), $"Expected {expected:R}, got {actual:R}");
}
