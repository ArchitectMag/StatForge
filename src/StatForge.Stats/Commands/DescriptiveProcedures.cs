using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;

namespace StatForge.Stats.Commands;

/// <summary>FREQUENCIES, DESCRIPTIVES, EXAMINE, CROSSTABS.</summary>
public static class DescriptiveProcedures
{
    public static void RegisterAll()
    {
        Session.Register("FREQUENCIES", "Frequencies", Frequencies);
        Session.Register("DESCRIPTIVES", "Descriptives", Descriptives);
        Session.Register("EXAMINE", "Explore", Examine);
        Session.Register("CROSSTABS", "Crosstabs", Crosstabs);
    }

    // ---- FREQUENCIES ----------------------------------------------------------------------------

    private static readonly string[] AllFreqStats =
        ["MEAN", "SEMEAN", "MEDIAN", "MODE", "STDDEV", "VARIANCE", "SKEWNESS", "SESKEW", "KURTOSIS", "SEKURT", "RANGE", "MINIMUM", "MAXIMUM", "SUM"];

    private static void Frequencies(Session s, Command c, OutputProcedure p)
    {
        var vars = VarList.Resolve(s.Dataset, c.VariablesSpec());
        if (vars.Count == 0) throw new SyntaxException("FREQUENCIES: no variables specified.");

        var statSub = c.Sub("STATISTICS");
        var stats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (statSub != null)
        {
            foreach (var t in statSub.Tokens.Where(t => t.Kind == TokenKind.Identifier)) stats.Add(t.Text.ToUpperInvariant());
            if (stats.Count == 0 || stats.Contains("DEFAULT")) stats.UnionWith(["MEAN", "STDDEV", "MINIMUM", "MAXIMUM"]);
            if (stats.Contains("ALL")) stats.UnionWith(AllFreqStats);
            stats.Remove("NONE");
        }
        var percentiles = new List<double>();
        foreach (var sub in c.Subs("PERCENTILES")) percentiles.AddRange(sub.Tokens.Where(t => t.Kind == TokenKind.Number).Select(t => t.Number));
        foreach (var sub in c.Subs("NTILES"))
            if (sub.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Number) is { Number: > 1 } nt)
                for (int k = 1; k < nt.Number; k++) percentiles.Add(100.0 * k / nt.Number);
        percentiles = percentiles.Distinct().OrderBy(x => x).ToList();

        var format = c.Sub("FORMAT");
        bool noTable = format?.Has("NOTABLE") == true;
        string order = format?.Tokens.Select(t => t.Text.ToUpperInvariant()).FirstOrDefault(t => t is "AVALUE" or "DVALUE" or "AFREQ" or "DFREQ") ?? "AVALUE";

        ForEachGroup(s, p, g =>
        {
            // Statistics table: always at least N valid / missing.
            var st = p.Add(new PivotTable("Statistics") { RowLabelLevels = 2 });
            st.Headers(vars.Select(v => v.DisplayName).ToArray());
            var moments = vars.Select(v =>
            {
                var m = new Moments();
                if (v.IsNumeric) foreach (int r in g.Rows) if (!s.IsMissing(v, r)) m.Add(Num(s, v, r), s.Weight(r));
                return m;
            }).ToList();
            var validN = vars.Select(v => g.Rows.Where(r => !s.IsMissing(v, r)).Sum(s.Weight)).ToList();
            var totalN = SumW(s, g.Rows);
            st.AddRow(["N", "Valid"], validN.Select(Cell.Count).ToArray());
            st.AddRow(["", "Missing"], validN.Select(n => Cell.Count(totalN - n)).ToArray());
            bool multipleModes = false;
            void Stat(string key, string label, Func<Moments, Variable, double> f, int extraDec = 1)
            {
                if (!stats.Contains(key)) return;
                st.AddRow([label, ""], moments.Select((m, i) => vars[i].IsString ? Cell.Of("") : Cell.Num(f(m, vars[i]), Dec(vars[i], extraDec))).ToArray());
            }
            Stat("MEAN", "Mean", (m, _) => m.Mean, 2);
            Stat("SEMEAN", "Std. Error of Mean", (m, _) => m.SeMean, 3);
            Stat("MEDIAN", "Median", (m, _) => m.Median, 2);
            if (stats.Contains("MODE"))
            {
                var cells = moments.Select((m, i) =>
                {
                    if (vars[i].IsString) return Cell.Of("");
                    var (mode, multi) = m.Mode;
                    multipleModes |= multi;
                    return Cell.Num(mode, vars[i].Decimals).WithMarker(multi ? "a" : "");
                }).ToArray();
                st.AddRow(["Mode", ""], cells);
            }
            Stat("STDDEV", "Std. Deviation", (m, _) => m.StdDev, 3);
            Stat("VARIANCE", "Variance", (m, _) => m.Variance, 3);
            Stat("SKEWNESS", "Skewness", (m, _) => m.Skewness, 2);
            if (stats.Contains("SKEWNESS") || stats.Contains("SESKEW")) st.AddRow(["Std. Error of Skewness", ""], moments.Select(m => Cell.Num(m.SeSkewness, 3)).ToArray());
            Stat("KURTOSIS", "Kurtosis", (m, _) => m.Kurtosis, 2);
            if (stats.Contains("KURTOSIS") || stats.Contains("SEKURT")) st.AddRow(["Std. Error of Kurtosis", ""], moments.Select(m => Cell.Num(m.SeKurtosis, 3)).ToArray());
            Stat("RANGE", "Range", (m, _) => m.Range, 0);
            Stat("MINIMUM", "Minimum", (m, _) => m.Min, 0);
            Stat("MAXIMUM", "Maximum", (m, _) => m.Max, 0);
            Stat("SUM", "Sum", (m, _) => m.Sum, 0);
            bool firstP = true;
            foreach (var pc in percentiles)
            {
                st.AddRow([firstP ? "Percentiles" : "", Session.Fmt(pc)], moments.Select((m, i) => vars[i].IsString ? Cell.Of("") : Cell.Num(m.Percentile(pc / 100), Dec(vars[i], 2))).ToArray());
                firstP = false;
            }
            if (multipleModes) st.Footnotes.Add("a. Multiple modes exist. The smallest value is shown");

            // Frequency tables.
            if (!noTable)
                foreach (var v in vars) p.Add(FrequencyTable(s, v, g.Rows, order));

            // Charts.
            foreach (var v in vars)
            {
                if (c.Sub("HISTOGRAM") is { } h && v.IsNumeric)
                {
                    var m = moments[vars.IndexOf(v)];
                    p.Add(new ChartItem("Histogram", Histogram(s, v, g.Rows, h.Has("NORMAL"), m)));
                }
                if (c.Sub("BARCHART") is { } b) p.Add(new ChartItem("Bar Chart", CategoryChart(s, v, g.Rows, b.Has("PERCENT"), pie: false)));
                if (c.Sub("PIECHART") is { } pc) p.Add(new ChartItem("Pie Chart", CategoryChart(s, v, g.Rows, pc.Has("PERCENT"), pie: true)));
            }
        });
    }

    private static PivotTable FrequencyTable(Session s, Variable v, IReadOnlyList<int> rows, string order)
    {
        var t = new PivotTable(v.DisplayName) { RowLabelLevels = 2 };
        t.Headers("Frequency", "Percent", "Valid Percent", "Cumulative Percent");
        double total = SumW(s, rows);
        var valid = rows.Where(r => !s.IsMissing(v, r)).GroupBy(r => Key(s, v, r))
            .Select(gr => (Cat: CategoryOf(s, v, gr.First()), N: gr.Sum(s.Weight))).ToList();
        valid = order switch
        {
            "DVALUE" => valid.OrderByDescending(x => x.Cat).ToList(),
            "AFREQ" => valid.OrderBy(x => x.N).ThenBy(x => x.Cat).ToList(),
            "DFREQ" => valid.OrderByDescending(x => x.N).ThenBy(x => x.Cat).ToList(),
            _ => valid.OrderBy(x => x.Cat).ToList(),
        };
        double validTotal = valid.Sum(x => x.N);
        double cum = 0;
        bool first = true;
        foreach (var (cat, n) in valid)
        {
            cum += n;
            t.AddRow([first ? "Valid" : "", cat.Label], Cell.Count(n), Cell.Pct(100 * n / total), Cell.Pct(100 * n / validTotal), Cell.Pct(100 * cum / validTotal));
            first = false;
        }
        if (valid.Count > 0)
            t.AddRow([first ? "Valid" : "", "Total"], Cell.Count(validTotal), Cell.Pct(100 * validTotal / total), Cell.Pct(100), Cell.Empty).GroupStart = false;

        var missing = rows.Where(r => s.IsMissing(v, r)).GroupBy(r => v.IsNumeric && double.IsNaN(Num(s, v, r)) ? (object)"System" : Key(s, v, r))
            .Select(gr => (Label: gr.Key is "System" ? "System" : CategoryOf(s, v, gr.First()).Label, Sys: gr.Key is "System", N: gr.Sum(s.Weight)))
            .OrderBy(x => x.Sys).ToList();
        if (missing.Count > 0)
        {
            bool firstM = true;
            foreach (var (label, _, n) in missing)
            {
                var row = t.AddRow([firstM ? "Missing" : "", label], Cell.Count(n), Cell.Pct(100 * n / total), Cell.Empty, Cell.Empty);
                row.GroupStart = firstM;
                firstM = false;
            }
            if (missing.Count > 1)
                t.AddRow(["", "Total"], Cell.Count(missing.Sum(m => m.N)), Cell.Pct(100 * missing.Sum(m => m.N) / total), Cell.Empty, Cell.Empty);
            t.AddRow(["Total", ""], Cell.Count(total), Cell.Pct(100), Cell.Empty, Cell.Empty).GroupStart = true;
        }
        return t;
    }

    internal static HistogramSpec Histogram(Session s, Variable v, IEnumerable<int> rows, bool normal, Moments? m = null)
    {
        m ??= new Moments(rows.Where(r => !s.IsMissing(v, r)).Select(r => Num(s, v, r)));
        var values = rows.Where(r => !s.IsMissing(v, r)).Select(r => (X: Num(s, v, r), W: s.Weight(r))).ToList();
        double min = m.Min, max = m.Max;
        int bins = values.Count == 0 ? 1 : (int)System.Math.Clamp(System.Math.Ceiling(System.Math.Sqrt(m.W)), 5, 30);
        if (max == min) { min -= 0.5; max += 0.5; bins = 1; }
        double width = NiceWidth((max - min) / bins);
        double start = System.Math.Floor(min / width) * width;
        int n = System.Math.Max(1, (int)System.Math.Ceiling((max - start) / width + 1e-9));
        if (start + n * width <= max) n++;
        var edges = Enumerable.Range(0, n + 1).Select(i => start + i * width).ToList();
        var counts = new double[n];
        foreach (var (x, w) in values)
        {
            int b = System.Math.Min(n - 1, (int)((x - start) / width));
            counts[b] += w;
        }
        return new HistogramSpec(edges, counts)
        {
            Title = "", XLabel = v.DisplayName, YLabel = "Frequency",
            ShowNormalCurve = normal, Mean = m.Mean, StdDev = m.StdDev, N = (int)System.Math.Round(m.W),
        };
    }

    private static double NiceWidth(double raw)
    {
        if (raw <= 0 || double.IsNaN(raw)) return 1;
        double mag = System.Math.Pow(10, System.Math.Floor(System.Math.Log10(raw)));
        double f = raw / mag;
        double nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10;
        return nice * mag;
    }

    internal static ChartSpec CategoryChart(Session s, Variable v, IReadOnlyList<int> rows, bool percent, bool pie)
    {
        var groups = rows.Where(r => !s.IsMissing(v, r)).GroupBy(r => Key(s, v, r))
            .Select(gr => (Cat: CategoryOf(s, v, gr.First()), N: gr.Sum(s.Weight))).OrderBy(x => x.Cat).ToList();
        double total = groups.Sum(x => x.N);
        var labels = groups.Select(x => x.Cat.Label).ToList();
        var values = groups.Select(x => percent && total > 0 ? 100 * x.N / total : x.N).ToList();
        return pie
            ? new PieChartSpec(labels, values) { Title = v.DisplayName }
            : new BarChartSpec(labels, values) { Title = v.DisplayName, XLabel = v.DisplayName, YLabel = percent ? "Percent" : "Frequency" };
    }

    // ---- DESCRIPTIVES ---------------------------------------------------------------------------

    private static void Descriptives(Session s, Command c, OutputProcedure p)
    {
        var vars = VarList.Resolve(s.Dataset, c.VariablesSpec());
        if (vars.Count == 0) throw new SyntaxException("DESCRIPTIVES: no variables specified.");
        RequireNumeric(vars, "DESCRIPTIVES");
        var stats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (c.Sub("STATISTICS") is { } ss) foreach (var t in ss.Tokens.Where(t => t.Kind == TokenKind.Identifier)) stats.Add(t.Text.ToUpperInvariant());
        if (stats.Count == 0 || stats.Contains("DEFAULT")) stats.UnionWith(["MEAN", "STDDEV", "MIN", "MAX"]);
        if (stats.Contains("ALL")) stats.UnionWith(["MEAN", "SEMEAN", "STDDEV", "VARIANCE", "KURTOSIS", "SKEWNESS", "RANGE", "MIN", "MAX", "SUM"]);
        bool listwise = c.Sub("MISSING")?.Has("LISTWISE") == true;
        bool save = c.HasSub("SAVE") || c.Main.Has("SAVE");

        ForEachGroup(s, p, g =>
        {
            var rows = listwise ? Listwise(s, g.Rows, vars) : g.Rows;
            var t = p.Add(new PivotTable("Descriptive Statistics") { RowLabelLevels = 1 });
            var cols = new List<(string Header, HeaderCell[]? Sub)>();
            var headers = new List<HeaderCell>();
            var leaf = new List<string>();
            void H(string name, params string[] subs)
            {
                headers.Add(new HeaderCell(name, System.Math.Max(1, subs.Length)));
                leaf.AddRange(subs.Length == 0 ? ["Statistic"] : subs);
            }
            H("N");
            if (stats.Contains("RANGE")) H("Range");
            if (stats.Contains("MIN")) H("Minimum");
            if (stats.Contains("MAX")) H("Maximum");
            if (stats.Contains("SUM")) H("Sum");
            if (stats.Contains("MEAN")) H("Mean", stats.Contains("SEMEAN") ? ["Statistic", "Std. Error"] : []);
            if (stats.Contains("STDDEV")) H("Std. Deviation");
            if (stats.Contains("VARIANCE")) H("Variance");
            if (stats.Contains("SKEWNESS")) H("Skewness", "Statistic", "Std. Error");
            if (stats.Contains("KURTOSIS")) H("Kurtosis", "Statistic", "Std. Error");
            bool twoLevel = headers.Any(h => h.Span > 1);
            if (twoLevel)
            {
                t.HeaderRow(headers.ToArray());
                t.Headers(leaf.ToArray());
            }
            else t.Headers(headers.Select(h => h.Text).ToArray());

            foreach (var v in vars)
            {
                var m = new Moments();
                foreach (int r in rows) if (!s.IsMissing(v, r)) m.Add(Num(s, v, r), s.Weight(r));
                var cells = new List<Cell> { Cell.Count(m.W) };
                int d = v.Decimals;
                if (stats.Contains("RANGE")) cells.Add(Cell.Num(m.Range, d));
                if (stats.Contains("MIN")) cells.Add(Cell.Num(m.Min, d));
                if (stats.Contains("MAX")) cells.Add(Cell.Num(m.Max, d));
                if (stats.Contains("SUM")) cells.Add(Cell.Num(m.Sum, d));
                if (stats.Contains("MEAN"))
                {
                    cells.Add(Cell.Num(m.Mean, Dec(v, 2)));
                    if (stats.Contains("SEMEAN")) cells.Add(Cell.Num(m.SeMean, Dec(v, 3)));
                }
                if (stats.Contains("STDDEV")) cells.Add(Cell.Num(m.StdDev, Dec(v, 3)));
                if (stats.Contains("VARIANCE")) cells.Add(Cell.Num(m.Variance, Dec(v, 3)));
                if (stats.Contains("SKEWNESS")) { cells.Add(Cell.Num(m.Skewness, 3)); cells.Add(Cell.Num(m.SeSkewness, 3)); }
                if (stats.Contains("KURTOSIS")) { cells.Add(Cell.Num(m.Kurtosis, 3)); cells.Add(Cell.Num(m.SeKurtosis, 3)); }
                t.AddRow(v.DisplayName, cells.ToArray());
            }
            double listN = Listwise(s, rows, vars).Sum(s.Weight);
            var lastRow = new List<Cell> { Cell.Count(listN) };
            lastRow.AddRange(Enumerable.Repeat(Cell.Empty, leaf.Count - 1));
            t.AddRow("Valid N (listwise)", lastRow.ToArray());
        });

        if (save) SaveZScores(s, vars, listwise);
    }

    /// <summary>/SAVE: standardized variables Z&lt;name&gt; for all cases (not split-aware, like SPSS without split).</summary>
    private static void SaveZScores(Session s, List<Variable> vars, bool listwise)
    {
        s.Editor.Transform("Save standardized values", () =>
        {
            var ds = s.Dataset;
            var all = Enumerable.Range(0, ds.CaseCount).Where(r => s.IsSelected(r) && s.Weight(r) > 0).ToList();
            var rows = listwise ? Listwise(s, all, vars) : all;
            foreach (var v0 in vars)
            {
                var v = ds.Find(v0.Name)!;
                var m = new Moments();
                foreach (int r in rows) if (!s.IsMissing(v, r)) m.Add(Num(s, v, r), s.Weight(r));
                string name = "Z" + v.Name;
                for (int k = 1; ds.Find(name) != null; k++) name = $"ZSC{k:000}";
                var z = ds.AddVariable(name);
                z.Label = $"Zscore({v.Name})";
                z.Decimals = 5;
                z.Width = 11;
                z.Measure = MeasureLevel.Scale;
                var col = new NumericColumn(ds.CaseCount);
                var rowSet = rows.ToHashSet();
                for (int r = 0; r < ds.CaseCount; r++)
                    col[r] = rowSet.Contains(r) && !s.IsMissing(v, r) ? (Num(s, v, r) - m.Mean) / m.StdDev : double.NaN;
                ds.ReplaceColumn(z, col);
            }
        });
    }

    // ---- EXAMINE --------------------------------------------------------------------------------

    private static void Examine(Session s, Command c, OutputProcedure p)
    {
        var (deps, factors, _) = VarList.SplitAt(s.Dataset, c.VariablesSpec(), "BY");
        if (deps.Count == 0) throw new SyntaxException("EXAMINE: no dependent variables specified.");
        RequireNumeric(deps, "EXAMINE");
        double ci = c.Sub("CINTERVAL")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Number).Number ?? 95;
        if (ci <= 0) ci = 95;
        var plot = c.Sub("PLOT");
        bool box = plot == null || plot.Has("BOXPLOT");
        bool npplot = plot?.Has("NPPLOT") == true;
        bool hist = plot?.Has("HISTOGRAM") == true;
        bool noPlots = plot?.Has("NONE") == true;
        var statSub = c.Sub("STATISTICS");
        bool desc = statSub == null || statSub.Has("DESCRIPTIVES") || statSub.Has("ALL");
        bool extreme = statSub?.Has("EXTREME") == true || statSub?.Has("ALL") == true;
        bool pairwise = c.Sub("MISSING")?.Has("PAIRWISE") == true;
        var factor = factors.FirstOrDefault();

        ForEachGroup(s, p, g =>
        {
            var rows = pairwise ? g.Rows : Listwise(s, g.Rows, deps.Concat(factors));
            // Cells: one per factor level (or the whole sample).
            var cells = new List<(string Label, List<int> Rows)>();
            if (factor == null) cells.Add(("", rows.ToList()));
            else
                foreach (var cat in Categories(s, factor, rows))
                    cells.Add((cat.Label, rows.Where(r => !s.IsMissing(factor, r) && Key(s, factor, r).Equals(KeyOf(cat))).ToList()));

            // Case Processing Summary.
            var summaryRows = new List<(string, double, double)>();
            foreach (var d in deps)
                foreach (var (label, _) in cells)
                {
                    var cr = factor == null ? g.Rows.ToList() : g.Rows.Where(r => !s.IsMissing(factor, r) && CategoryOf(s, factor, r).Label == label).ToList();
                    double valid = (pairwise ? cr.Where(r => !s.IsMissing(d, r)) : Listwise(s, cr, deps.Concat(factors))).Sum(s.Weight);
                    summaryRows.Add((factor == null ? d.DisplayName : $"{d.DisplayName}  {label}", valid, cr.Sum(s.Weight) - valid));
                }
            p.Add(CaseSummary("Case Processing Summary", summaryRows));

            if (desc)
            {
                var t = p.Add(new PivotTable("Descriptives") { RowLabelLevels = factor == null ? 2 : 3 });
                t.Headers("Statistic", "Std. Error");
                foreach (var d in deps)
                    foreach (var (label, cr) in cells)
                    {
                        var m = new Moments();
                        foreach (int r in cr) if (!s.IsMissing(d, r)) m.Add(Num(s, d, r), s.Weight(r));
                        int dec = Dec(d, 2);
                        double tcrit = m.W > 1 ? StudentT.InvCDF(0, 1, m.W - 1, 1 - (1 - ci / 100) / 2) : double.NaN;
                        var stats = new List<(string Label, Cell Stat, Cell Se)>
                        {
                            ("Mean", Cell.Num(m.Mean, dec), Cell.Num(m.SeMean, Dec(d, 3))),
                            ($"{ci:0.#}% Confidence Interval for Mean  Lower Bound", Cell.Num(m.Mean - tcrit * m.SeMean, dec), Cell.Empty),
                            ("                                       Upper Bound", Cell.Num(m.Mean + tcrit * m.SeMean, dec), Cell.Empty),
                            ("5% Trimmed Mean", Cell.Num(TrimmedMean(m, 0.05), dec), Cell.Empty),
                            ("Median", Cell.Num(m.Median, dec), Cell.Empty),
                            ("Variance", Cell.Num(m.Variance, Dec(d, 3)), Cell.Empty),
                            ("Std. Deviation", Cell.Num(m.StdDev, Dec(d, 3)), Cell.Empty),
                            ("Minimum", Cell.Num(m.Min, d.Decimals), Cell.Empty),
                            ("Maximum", Cell.Num(m.Max, d.Decimals), Cell.Empty),
                            ("Range", Cell.Num(m.Range, d.Decimals), Cell.Empty),
                            ("Interquartile Range", Cell.Num(m.Percentile(0.75) - m.Percentile(0.25), dec), Cell.Empty),
                            ("Skewness", Cell.Num(m.Skewness, 3), Cell.Num(m.SeSkewness, 3)),
                            ("Kurtosis", Cell.Num(m.Kurtosis, 3), Cell.Num(m.SeKurtosis, 3)),
                        };
                        bool first = true;
                        foreach (var (lbl, st, se) in stats)
                        {
                            var labels = factor == null ? new[] { first ? d.DisplayName : "", lbl } : [first ? d.DisplayName : "", first ? label : "", lbl];
                            var row = t.AddRow(labels, st, se);
                            row.GroupStart = first;
                            first = false;
                        }
                    }
            }

            if (extreme)
            {
                var t = p.Add(new PivotTable("Extreme Values") { RowLabelLevels = 3 });
                t.Headers("Case Number", "Value");
                foreach (var d in deps)
                    foreach (var (label, cr) in cells)
                    {
                        var valid = cr.Where(r => !s.IsMissing(d, r)).OrderByDescending(r => Num(s, d, r)).ToList();
                        var hi = valid.Take(5).ToList();
                        var lo = valid.AsEnumerable().Reverse().Take(5).ToList();
                        string head = factor == null ? d.DisplayName : $"{d.DisplayName}  {label}";
                        for (int i = 0; i < hi.Count; i++)
                            t.AddRow([i == 0 ? head : "", i == 0 ? "Highest" : "", (i + 1).ToString()], Cell.Count(hi[i] + 1), Cell.Num(Num(s, d, hi[i]), d.Decimals)).GroupStart = i == 0;
                        for (int i = 0; i < lo.Count; i++)
                            t.AddRow(["", i == 0 ? "Lowest" : "", (i + 1).ToString()], Cell.Count(lo[i] + 1), Cell.Num(Num(s, d, lo[i]), d.Decimals));
                    }
            }

            if (npplot)
            {
                var t = p.Add(new PivotTable("Tests of Normality") { RowLabelLevels = factor == null ? 1 : 2 });
                t.HeaderRow(new HeaderCell("Kolmogorov-Smirnov(a)", 3), new HeaderCell("Shapiro-Wilk", 3));
                t.Headers("Statistic", "df", "Sig.", "Statistic", "df", "Sig.");
                bool capped = false;
                foreach (var d in deps)
                {
                    bool first = true;
                    foreach (var (label, cr) in cells)
                    {
                        var x = cr.Where(r => !s.IsMissing(d, r)).SelectMany(r => Enumerable.Repeat(Num(s, d, r), (int)System.Math.Round(s.Weight(r)))).ToArray();
                        var (dstat, dp) = NormalityTests.Lilliefors(x);
                        var (w, wp) = NormalityTests.ShapiroWilk(x);
                        Cell ksSig = dp >= 0.2 ? Cell.Sig(0.2).WithMarker("*") : Cell.Sig(dp);
                        capped |= dp >= 0.2;
                        var labels = factor == null ? new[] { d.DisplayName } : [first ? d.DisplayName : "", label];
                        t.AddRow(labels, Cell.Num(dstat, 3), Cell.Count(x.Length), ksSig, Cell.Num(w, 3), Cell.Count(x.Length), Cell.Sig(wp)).GroupStart = first;
                        first = false;
                    }
                }
                if (capped) t.Footnotes.Add("*. This is a lower bound of the true significance.");
                t.Footnotes.Add("a. Lilliefors Significance Correction");
            }

            if (noPlots) return;
            foreach (var d in deps)
            {
                if (hist)
                    foreach (var (label, cr) in cells)
                        p.Add(new ChartItem("Histogram", Histogram(s, d, cr, normal: false) with { Title = factor == null ? "" : $"for {factor.DisplayName}= {label}" }));
                if (npplot)
                    foreach (var (label, cr) in cells)
                    {
                        var x = cr.Where(r => !s.IsMissing(d, r)).Select(r => Num(s, d, r)).OrderBy(v => v).ToArray();
                        var m = new Moments(x);
                        int n = x.Length;
                        var expected = x.Select((_, i) => Normal.InvCDF(0, 1, (i + 1 - 0.375) / (n + 0.25)) * m.StdDev + m.Mean).ToArray();
                        string suffix = factor == null ? "" : $" for {factor.DisplayName}= {label}";
                        p.Add(new ChartItem("Normal Q-Q Plot", new ScatterSpec(x, expected)
                        {
                            Title = $"Normal Q-Q Plot of {d.DisplayName}{suffix}", XLabel = "Observed Value", YLabel = "Expected Normal",
                            FitLine = (0, 1),
                        }));
                    }
                if (box)
                {
                    var boxes = cells.Select(cell => BoxStatsFor(s, d, cell.Rows, factor == null ? d.DisplayName : cell.Label)).ToList();
                    p.Add(new ChartItem("Boxplot", new BoxPlotSpec(boxes) { Title = "", XLabel = factor?.DisplayName ?? "", YLabel = d.DisplayName }));
                }
            }
        });
    }

    internal static BoxStats BoxStatsFor(Session s, Variable d, IEnumerable<int> rows, string label)
    {
        var items = rows.Where(r => !s.IsMissing(d, r)).Select(r => (X: Num(s, d, r), Case: r + 1)).ToList();
        var (q1, med, q3) = Percentiles.TukeyHinges(items.Select(i => i.X).ToList());
        double iqr = q3 - q1;
        var inner = items.Where(i => i.X >= q1 - 1.5 * iqr && i.X <= q3 + 1.5 * iqr).ToList();
        var outliers = items.Where(i => (i.X < q1 - 1.5 * iqr && i.X >= q1 - 3 * iqr) || (i.X > q3 + 1.5 * iqr && i.X <= q3 + 3 * iqr)).Select(i => (i.X, i.Case)).ToList();
        var extremes = items.Where(i => i.X < q1 - 3 * iqr || i.X > q3 + 3 * iqr).Select(i => (i.X, i.Case)).ToList();
        return new BoxStats(label,
            inner.Count > 0 ? inner.Min(i => i.X) : double.NaN, q1, med, q3,
            inner.Count > 0 ? inner.Max(i => i.X) : double.NaN, outliers, extremes);
    }

    /// <summary>Trimmed mean removing <paramref name="trim"/> of the total weight from each end (SPSS EXAMINE).</summary>
    public static double TrimmedMean(Moments m, double trim)
    {
        var data = m.Data.OrderBy(d => d.X).ToList();
        double w = data.Sum(d => d.W);
        if (w <= 0) return double.NaN;
        double lo = trim * w, hi = w - trim * w;
        double cum = 0, sum = 0;
        foreach (var (x, wt) in data)
        {
            double a = cum, b = cum + wt;
            double overlap = System.Math.Max(0, System.Math.Min(b, hi) - System.Math.Max(a, lo));
            sum += overlap * x;
            cum = b;
        }
        return sum / (hi - lo);
    }

    // ---- CROSSTABS ------------------------------------------------------------------------------

    private static void Crosstabs(Session s, Command c, OutputProcedure p)
    {
        var tablesSpec = c.Sub("TABLES")?.Tokens ?? c.Main.Tokens;
        if (tablesSpec.Count >= 2 && tablesSpec[0].Is("TABLES") && tablesSpec[1].IsPunct("=")) tablesSpec = tablesSpec.Skip(2).ToList();
        var layers = new List<List<Variable>>();
        int pos = 0;
        while (pos < tablesSpec.Count)
        {
            var list = VarList.Resolve(s.Dataset, tablesSpec, ref pos);
            if (list.Count == 0) throw new SyntaxException($"CROSSTABS: unexpected '{tablesSpec[pos]}'.");
            layers.Add(list);
            if (pos < tablesSpec.Count && tablesSpec[pos].Is("BY")) pos++;
        }
        if (layers.Count < 2) throw new SyntaxException("CROSSTABS: /TABLES requires row BY column variables.");

        var cellsSub = c.Sub("CELLS");
        var cellOpts = cellsSub == null ? new List<string> { "COUNT" } : cellsSub.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToList();
        if (cellOpts.Contains("NONE")) cellOpts.Clear();
        var stats = c.Sub("STATISTICS")?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToHashSet() ?? [];

        ForEachGroup(s, p, g =>
        {
            foreach (var rowVar in layers[0])
                foreach (var colVar in layers[1])
                {
                    var layerVars = layers.Skip(2).Select(l => l[0]).ToList();
                    var all = new[] { rowVar, colVar }.Concat(layerVars).ToList();
                    var valid = Listwise(s, g.Rows, all);
                    double total = SumW(s, g.Rows), validN = valid.Sum(s.Weight);
                    p.Add(CaseSummary("Case Processing Summary", [($"{rowVar.DisplayName} * {colVar.DisplayName}" + string.Concat(layerVars.Select(l => " * " + l.DisplayName)), validN, total - validN)]));

                    var layerCats = layerVars.Count == 0 ? [null] : Categories(s, layerVars[0], valid).Cast<Category?>().ToList();
                    var xt = p.Add(new PivotTable($"{rowVar.DisplayName} * {colVar.DisplayName}" + string.Concat(layerVars.Select(l => " * " + l.DisplayName)) + " Crosstabulation"));
                    PivotTable? chi = null, sym = null;
                    foreach (var lc in layerCats)
                    {
                        var rows = lc == null ? valid : valid.Where(r => Key(s, layerVars[0], r).Equals(KeyOf(lc))).ToList();
                        string layerLabel = lc?.Label ?? "";
                        var table = CrossTable.Build(s, rowVar, colVar, rows);
                        FillCrosstab(xt, table, rowVar, colVar, cellOpts, layerVars.FirstOrDefault(), layerLabel, lc == layerCats[0]);
                        if (stats.Contains("CHISQ"))
                        {
                            chi ??= NewChiTable(layerVars.Count > 0);
                            AddChiSquare(chi, table, layerVars.Count > 0 ? (layerVars[0].DisplayName, layerLabel) : null);
                        }
                        if (stats.Contains("PHI") || stats.Contains("CC"))
                        {
                            sym ??= NewSymTable(layerVars.Count > 0);
                            AddSymmetric(sym, table, stats.Contains("PHI"), stats.Contains("CC"), layerVars.Count > 0 ? (layerVars[0].DisplayName, layerLabel) : null);
                        }
                    }
                    if (chi != null) p.Add(chi);
                    if (sym != null) p.Add(sym);
                }
        });
    }

    private static void FillCrosstab(PivotTable t, CrossTable x, Variable rowVar, Variable colVar, List<string> cellOpts, Variable? layer, string layerLabel, bool first)
    {
        int levels = (layer != null ? 1 : 0) + 3;
        t.RowLabelLevels = levels;
        if (t.ColumnHeaders.Count == 0)
        {
            t.HeaderRow(new HeaderCell(colVar.DisplayName, x.Cols.Count), new HeaderCell(""));
            t.Headers(x.Cols.Select(cc => cc.Label).Append("Total").ToArray());
        }
        var labels = new (string Key, string Label)[]
        {
            ("COUNT", "Count"), ("EXPECTED", "Expected Count"), ("ROW", $"% within {rowVar.DisplayName}"),
            ("COLUMN", $"% within {colVar.DisplayName}"), ("TOTAL", "% of Total"), ("RESID", "Residual"),
            ("SRESID", "Standardized Residual"), ("ASRESID", "Adjusted Residual"),
        };
        var shown = labels.Where(l => cellOpts.Contains(l.Key)).ToList();
        if (shown.Count == 0) shown.Add(labels[0]);

        bool firstRow = true;
        for (int i = 0; i <= x.Rows.Count; i++)
        {
            bool totalRow = i == x.Rows.Count;
            string catLabel = totalRow ? "Total" : x.Rows[i].Label;
            bool firstStat = true;
            foreach (var (key, statLabel) in shown)
            {
                var cells = new List<Cell>();
                for (int j = 0; j <= x.Cols.Count; j++)
                {
                    bool totalCol = j == x.Cols.Count;
                    double n = totalRow && totalCol ? x.N : totalRow ? x.ColTotals[j] : totalCol ? x.RowTotals[i] : x.Counts[i, j];
                    double rowT = totalRow ? x.N : x.RowTotals[i];
                    double colT = totalCol ? x.N : x.ColTotals[j];
                    double expected = rowT * colT / x.N;
                    cells.Add(key switch
                    {
                        "COUNT" => Cell.Count(n),
                        "EXPECTED" => Cell.Num(expected, 1),
                        "ROW" => Cell.Pct(100 * n / rowT).WithMarker("%"),
                        "COLUMN" => Cell.Pct(100 * n / colT).WithMarker("%"),
                        "TOTAL" => Cell.Pct(100 * n / x.N).WithMarker("%"),
                        "RESID" => totalRow || totalCol ? Cell.Empty : Cell.Num(n - expected, 1),
                        "SRESID" => totalRow || totalCol ? Cell.Empty : Cell.Num((n - expected) / System.Math.Sqrt(expected), 1),
                        "ASRESID" => totalRow || totalCol ? Cell.Empty : Cell.Num((n - expected) / System.Math.Sqrt(expected * (1 - rowT / x.N) * (1 - colT / x.N)), 1),
                        _ => Cell.Empty,
                    });
                }
                var labelList = new List<string>();
                if (layer != null) labelList.Add(first && firstRow && firstStat ? layer.DisplayName : (firstRow && firstStat ? "" : ""));
                if (layer != null) labelList[0] = firstRow && firstStat ? layerLabel : "";
                labelList.Add(totalRow ? (firstStat ? "Total" : "") : (i == 0 && firstStat ? rowVar.DisplayName : ""));
                labelList.Add(totalRow ? "" : (firstStat ? catLabel : ""));
                labelList.Add(statLabel);
                var row = t.AddRow(labelList, cells.ToArray());
                row.GroupStart = firstStat;
                firstStat = false;
                firstRow = false;
            }
        }
    }

    private static PivotTable NewChiTable(bool layered)
    {
        var t = new PivotTable("Chi-Square Tests") { RowLabelLevels = layered ? 2 : 1 };
        t.Headers("Value", "df", "Asymptotic Significance (2-sided)", "Exact Sig. (2-sided)", "Exact Sig. (1-sided)");
        return t;
    }

    private static void AddChiSquare(PivotTable t, CrossTable x, (string Var, string Label)? layer)
    {
        string[] L(string s, bool first) => layer == null ? [s] : [first ? layer.Value.Label : "", s];
        var (chi, df, pChi) = x.PearsonChiSquare();
        var (lr, pLr) = x.LikelihoodRatio();
        int fn = t.Footnotes.Count;
        char a = (char)('a' + fn);
        var minE = x.MinExpected();
        int lowCells = x.CellsBelow5();
        int cellCount = x.Rows.Count * x.Cols.Count;
        t.AddRow(L("Pearson Chi-Square", true), Cell.Num(chi, 3).WithMarker(a.ToString()), Cell.Count(df), Cell.Sig(pChi), Cell.Empty, Cell.Empty).GroupStart = true;
        if (x.Rows.Count == 2 && x.Cols.Count == 2)
        {
            var (cc, pCc) = x.YatesCorrection();
            char b = (char)(a + 1);
            t.AddRow(L("Continuity Correction" + b, false), Cell.Num(cc, 3), Cell.Count(1), Cell.Sig(pCc), Cell.Empty, Cell.Empty);
            t.AddRow(L("Likelihood Ratio", false), Cell.Num(lr, 3), Cell.Count(df), Cell.Sig(pLr), Cell.Empty, Cell.Empty);
            var (two, one) = x.FisherExact();
            t.AddRow(L("Fisher's Exact Test", false), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Sig(two), Cell.Sig(one));
        }
        else t.AddRow(L("Likelihood Ratio", false), Cell.Num(lr, 3), Cell.Count(df), Cell.Sig(pLr), Cell.Empty, Cell.Empty);
        if (x.RowsNumeric && x.ColsNumeric)
        {
            var (ll, pLl) = x.LinearByLinear();
            t.AddRow(L("Linear-by-Linear Association", false), Cell.Num(ll, 3), Cell.Count(1), Cell.Sig(pLl), Cell.Empty, Cell.Empty);
        }
        t.AddRow(L("N of Valid Cases", false), Cell.Count(x.N), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty);
        t.Footnotes.Add($"{a}. {lowCells} cells ({100.0 * lowCells / cellCount:0.0}%) have expected count less than 5. The minimum expected count is {minE:0.00}.");
        if (x.Rows.Count == 2 && x.Cols.Count == 2) t.Footnotes.Add($"{(char)(a + 1)}. Computed only for a 2x2 table");
    }

    private static PivotTable NewSymTable(bool layered)
    {
        var t = new PivotTable("Symmetric Measures") { RowLabelLevels = layered ? 3 : 2 };
        t.Headers("Value", "Approximate Significance");
        return t;
    }

    private static void AddSymmetric(PivotTable t, CrossTable x, bool phi, bool cc, (string Var, string Label)? layer)
    {
        var (chi, _, pChi) = x.PearsonChiSquare();
        int k = System.Math.Min(x.Rows.Count, x.Cols.Count);
        bool first = true;
        string[] L(string a, string b) { var r = layer == null ? new[] { a, b } : [first ? layer.Value.Label : "", a, b]; first = false; return r; }
        if (phi)
        {
            double ph = System.Math.Sqrt(chi / x.N);
            if (x.Rows.Count == 2 && x.Cols.Count == 2) ph = x.SignedPhi();
            t.AddRow(L("Nominal by Nominal", "Phi"), Cell.Num(ph, 3), Cell.Sig(pChi)).GroupStart = true;
            t.AddRow(L("", "Cramer's V"), Cell.Num(System.Math.Sqrt(chi / (x.N * (k - 1))), 3), Cell.Sig(pChi));
        }
        if (cc) t.AddRow(L(phi ? "" : "Nominal by Nominal", "Contingency Coefficient"), Cell.Num(System.Math.Sqrt(chi / (chi + x.N)), 3), Cell.Sig(pChi));
        t.AddRow(L("N of Valid Cases", ""), Cell.Count(x.N), Cell.Empty);
    }
}
