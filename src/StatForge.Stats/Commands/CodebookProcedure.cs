using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>CODEBOOK: dictionary information and summary statistics for each variable.</summary>
public static class CodebookProcedure
{
    public static void RegisterAll() => Session.Register("CODEBOOK", "Codebook", Codebook);

    private static void Codebook(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        var vars = spec.Count == 0 ? ds.Variables.ToList() : VarList.Resolve(ds, spec);
        var varinfo = c.Sub("VARINFO");
        bool Info(string k) => varinfo == null ? k is "POSITION" or "LABEL" or "TYPE" or "FORMAT" or "MEASURE" or "ROLE" or "VALUELABELS" or "MISSING" or "ATTRIBUTES" : varinfo.Has(k);
        var stats = c.Sub("STATISTICS");
        bool none = stats?.Has("NONE") == true;
        bool St(string k) => !none && (stats == null || stats.Has(k));
        var opts = c.Sub("OPTIONS");
        int maxCats = (int)(opts is null ? 200 : AdvancedRegression.Numbers(AdvancedRegression.ValueOf(opts.Tokens, "MAXCATS")).FirstOrDefault(200));
        string order = opts is null ? "VARLIST" : AdvancedRegression.ValueOf(opts.Tokens, "VARORDER").FirstOrDefault().Text?.ToUpperInvariant() ?? "VARLIST";
        bool descending = opts != null && AdvancedRegression.ValueOf(opts.Tokens, "SORT").Any(t => t.Is("DESCENDING"));
        vars = order switch
        {
            "ALPHA" => vars.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            "FILE" => vars.OrderBy(v => ds.IndexOf(v.Name)).ToList(),
            "MEASURE" => vars.OrderBy(v => v.Measure).ToList(),
            _ => vars,
        };
        if (descending) vars.Reverse();

        if (c.Sub("FILEINFO") is { } fi)
        {
            var t = p.Add(new PivotTable("File Information") { RowLabelLevels = 1 });
            bool All(string k) => fi.Tokens.Count == 0 || fi.Has(k);
            if (All("LABEL") && ds.FileLabel is { Length: > 0 } fl) t.AddRow("Label", Cell.Of(fl));
            if (All("CASECOUNT")) t.AddRow("N of Cases", Cell.Count(ds.CaseCount));
            if (All("WEIGHT")) t.AddRow("Weighted by", Cell.Of(s.WeightVariable?.DisplayName ?? "Not weighted"));
            if (All("DOCUMENTS")) foreach (var d in ds.Documents) t.AddRow("Document", Cell.Of(d));
        }

        var all = s.Groups().SelectMany(g => g.Rows).ToList();
        foreach (var v in vars)
        {
            var t = p.Add(new PivotTable(v.Name) { RowLabelLevels = 2 });
            t.Headers("Value", "Count", "Percent");
            bool first = true;
            void Group(string g, string label, Cell value, Cell? count = null, Cell? pct = null)
            {
                t.AddRow([first ? g : "", label], value, count ?? Cell.Empty, pct ?? Cell.Empty).GroupStart = first;
                first = false;
            }
            if (Info("POSITION")) Group("Standard Attributes", "Position", Cell.Count(ds.IndexOf(v.Name) + 1));
            if (Info("LABEL")) Group("Standard Attributes", "Label", Cell.Of(v.Label.Length > 0 ? v.Label : "<none>"));
            if (Info("TYPE")) Group("Standard Attributes", "Type", Cell.Of(v.IsString ? "String" : "Numeric"));
            if (Info("FORMAT")) Group("Standard Attributes", "Format", Cell.Of(Transforms.PrintFormat(v)));
            if (Info("MEASURE")) Group("Standard Attributes", "Measurement", Cell.Of(v.Measure.ToString()));
            if (Info("ROLE")) Group("Standard Attributes", "Role", Cell.Of(v.Role.ToString()));
            if (Info("MISSING")) Group("Standard Attributes", "Missing Values", Cell.Of(v.Missing.IsEmpty ? "<none>" : v.Missing.ToString()));
            if (Info("ATTRIBUTES")) foreach (var (k, val) in v.Attributes) Group("Standard Attributes", k, Cell.Of(val));

            double n = all.Sum(s.Weight);
            double valid = all.Where(r => !s.IsMissing(v, r)).Sum(s.Weight);
            if (St("COUNT") || St("PERCENT"))
            {
                first = true;
                Group("N", "Valid", Cell.Empty, Cell.Count(valid), St("PERCENT") ? Pct(valid, n) : (Cell?)null);
                Group("N", "Missing", Cell.Empty, Cell.Count(n - valid), St("PERCENT") ? Pct(n - valid, n) : (Cell?)null);
            }

            bool scale = v.Measure == MeasureLevel.Scale || (v.Measure == MeasureLevel.Unknown && v.IsNumeric && v.ValueLabels.Count == 0);
            if (scale && v.IsNumeric)
            {
                var rows = all.Where(r => !s.IsMissing(v, r)).ToList();
                if (rows.Count > 0 && (St("MEAN") || St("STDDEV") || St("QUARTILES")))
                {
                    first = true;
                    var x = rows.Select(r => Num(s, v, r)).ToArray();
                    var w = rows.Select(s.Weight).ToArray();
                    double sw = w.Sum(), mean = x.Zip(w, (a, b) => a * b).Sum() / sw;
                    double sd = sw > 1 ? M.Sqrt(x.Zip(w, (a, b) => b * (a - mean) * (a - mean)).Sum() / (sw - 1)) : double.NaN;
                    int dec = Dec(v, 2);
                    if (St("MEAN")) Group("Central Tendency and Dispersion", "Mean", Cell.Num(mean, dec));
                    if (St("STDDEV")) Group("Central Tendency and Dispersion", "Standard Deviation", Cell.Num(sd, dec));
                    if (St("QUARTILES"))
                        foreach (double q in new[] { 25.0, 50.0, 75.0 })
                            Group("Central Tendency and Dispersion", $"Percentile {q:0}", Cell.Num(Percentile(x, w, q), dec));
                }
            }
            else if (Info("VALUELABELS") || St("COUNT"))
            {
                var cats = Categories(s, v, all);
                if (cats.Count > maxCats) { t.Footnotes.Add($"The number of categories ({cats.Count}) exceeds MAXCATS={maxCats}; categories are not listed."); continue; }
                first = true;
                // Labeled values first, then the other observed values.
                var labeled = v.IsString ? v.ValueLabels.Strings.Select(kv => (Key: (object)kv.Key.TrimEnd(), Label: kv.Value)).ToList()
                    : v.ValueLabels.Numeric.Select(kv => (Key: (object)kv.Key, Label: kv.Value)).ToList();
                foreach (var cat in cats)
                {
                    double cnt = all.Where(r => Key(s, v, r).Equals(KeyOf(cat))).Sum(s.Weight);
                    string value = cat.Str?.TrimEnd() ?? Session.FormatValue(v, cat.Num);
                    var lab = labeled.FirstOrDefault(l => l.Key.Equals(KeyOf(cat))).Label;
                    Group(v.ValueLabels.Count > 0 ? "Labeled Values" : "Values", lab ?? value, Cell.Of(value), St("COUNT") ? Cell.Count(cnt) : (Cell?)null, St("PERCENT") ? Pct(cnt, n) : (Cell?)null);
                }
                foreach (var l in labeled.Where(l => !cats.Any(cat => KeyOf(cat).Equals(l.Key))))
                    Group("Labeled Values", l.Label, Cell.Of(l.Key is double dv ? Session.FormatValue(v, dv) : (string)l.Key), St("COUNT") ? Cell.Count(0) : (Cell?)null, St("PERCENT") ? Pct(0, n) : (Cell?)null);
            }
        }
    }

    /// <summary>Weighted percentile with the HAVERAGE definition used by FREQUENCIES (unweighted when all weights are 1).</summary>
    private static double Percentile(double[] x, double[] w, double q)
    {
        var order = Enumerable.Range(0, x.Length).OrderBy(i => x[i]).ToArray();
        double W = w.Sum(), pos = (W + 1) * q / 100, cum = 0;
        for (int k = 0; k < order.Length; k++)
        {
            double next = cum + w[order[k]];
            if (pos <= next)
            {
                if (pos < cum + 1 && k > 0) return x[order[k - 1]] + (x[order[k]] - x[order[k - 1]]) * (pos - cum);
                return x[order[k]];
            }
            cum = next;
        }
        return x[order[^1]];
    }
}
