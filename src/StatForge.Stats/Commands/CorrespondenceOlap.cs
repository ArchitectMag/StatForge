using System.Globalization;
using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>CORRESPONDENCE (simple correspondence analysis of a two-way table) and OLAP CUBES (summary statistics over all factor combinations).</summary>
public static class CorrespondenceOlap
{
    public static void RegisterAll()
    {
        Session.Register("CORRESPONDENCE", "Correspondence Analysis", Correspondence);
        Session.Register("OLAP CUBES", "OLAP Cubes", Olap);
    }

    // ================================================================ correspondence analysis

    /// <summary>Result of a correspondence analysis: singular values, masses and row / column scores per dimension.</summary>
    public sealed record CaResult(double[] Singular, double[] RowMass, double[] ColMass, double[,] RowScore, double[,] ColScore,
        double[,] RowStd, double[,] ColStd, double TotalInertia, double ChiSquare);

    /// <summary>
    /// Chi-square correspondence analysis. S = Dr^-1/2 (P - rc') Dc^-1/2 = U Σ V'; standard coordinates are Dr^-1/2 U and Dc^-1/2 V.
    /// Scores: rows Dr^-1/2 U Σ^((1+q)/2), columns Dc^-1/2 V Σ^((1-q)/2), q = 0 symmetrical, 1 row principal, -1 column principal
    /// (PRINCIPAL scales both by Σ). Signs are fixed so that the largest absolute column score of each dimension is positive.
    /// </summary>
    public static CaResult Analyze(double[,] table, int dims, string normalization = "SYMMETRICAL")
    {
        int nr = table.GetLength(0), nc = table.GetLength(1);
        double n = 0;
        for (int i = 0; i < nr; i++) for (int j = 0; j < nc; j++) n += table[i, j];
        var r = new double[nr]; var c = new double[nc];
        for (int i = 0; i < nr; i++) for (int j = 0; j < nc; j++) { r[i] += table[i, j] / n; c[j] += table[i, j] / n; }
        var s = Matrix<double>.Build.Dense(nr, nc, (i, j) => (table[i, j] / n - r[i] * c[j]) / M.Sqrt(r[i] * c[j]));
        var svd = s.Svd(true);
        int kmax = M.Min(nr, nc) - 1;
        dims = M.Max(1, M.Min(dims, kmax));
        var sv = svd.S.Take(kmax).ToArray();
        double inertia = sv.Sum(x => x * x);
        var rs = new double[nr, dims]; var cs = new double[nc, dims];
        var rstd = new double[nr, dims]; var cstd = new double[nc, dims];
        double qr = normalization switch { "PRINCIPAL" => 1, "RPRINCIPAL" => 1, "CPRINCIPAL" => 0, _ => 0.5 };
        double qc = normalization switch { "PRINCIPAL" => 1, "RPRINCIPAL" => 0, "CPRINCIPAL" => 1, _ => 0.5 };
        for (int k = 0; k < dims; k++)
        {
            int sign = 1;
            double best = 0;
            for (int j = 0; j < nc; j++) if (M.Abs(svd.VT[k, j]) > M.Abs(best)) best = svd.VT[k, j];
            if (best < 0) sign = -1;
            for (int i = 0; i < nr; i++) { rstd[i, k] = sign * svd.U[i, k] / M.Sqrt(r[i]); rs[i, k] = rstd[i, k] * M.Pow(sv[k], qr); }
            for (int j = 0; j < nc; j++) { cstd[j, k] = sign * svd.VT[k, j] / M.Sqrt(c[j]); cs[j, k] = cstd[j, k] * M.Pow(sv[k], qc); }
        }
        return new CaResult(sv, r, c, rs, cs, rstd, cstd, inertia, n * inertia);
    }

    private static void Correspondence(Session s, Command c, OutputProcedure p)
    {
        const string proc = "CORRESPONDENCE";
        var ds = s.Dataset;
        var spec = c.Sub("TABLE")?.Tokens ?? c.Main.Tokens;
        if (spec.Count > 0 && spec[0].Is("TABLE")) spec = spec.Skip(1).ToList();
        if (spec.Count > 0 && spec[0].IsPunct("=")) spec = spec.Skip(1).ToList();
        if (spec.Count > 0 && spec[0].Is("ALL")) throw new SyntaxException($"{proc}: TABLE=ALL (table data) is not supported yet; use TABLE=row(min,max) BY column(min,max) on case data.");
        int pos = 0;
        (Variable V, double Lo, double Hi) Factor()
        {
            var vs = VarList.Resolve(ds, spec, ref pos);
            if (vs.Count != 1) throw new SyntaxException($"{proc}: specify TABLE=rowvar(min,max) BY colvar(min,max).");
            double lo = double.NaN, hi = double.NaN;
            if (pos < spec.Count && spec[pos].IsPunct("("))
            {
                var nums = new List<double>();
                pos++;
                while (pos < spec.Count && !spec[pos].IsPunct(")")) { if (spec[pos].Kind == TokenKind.Number) nums.Add(spec[pos].Number); pos++; }
                pos++;
                if (nums.Count != 2 || nums[0] > nums[1]) throw new SyntaxException($"{proc}: a range must be (min,max).");
                (lo, hi) = (nums[0], nums[1]);
            }
            return (vs[0], lo, hi);
        }
        var rowF = Factor();
        if (pos >= spec.Count || !spec[pos].Is("BY")) throw new SyntaxException($"{proc}: specify TABLE=rowvar(min,max) BY colvar(min,max).");
        pos++;
        var colF = Factor();
        foreach (var name in new[] { "SUPPLEMENTARY", "EQUAL", "OUTFILE" })
            if (c.HasSub(name)) p.Warn($"{proc}: /{name} is not supported yet and was ignored.");
        if (c.Sub("MEASURE")?.Has("EUCLID") == true) throw new SyntaxException($"{proc}: MEASURE=EUCLID is not supported yet; use MEASURE=CHISQ.");
        int dims = c.Sub("DIMENSIONS")?.Tokens.Where(t => t.Kind == TokenKind.Number).Select(t => (int)t.Number).DefaultIfEmpty(2).First() ?? 2;
        var normSub = c.Sub("NORMALIZATION");
        string norm = normSub == null ? "SYMMETRICAL" : normSub.Has("PRINCIPAL") ? "PRINCIPAL" : normSub.Has("RPRINCIPAL") ? "RPRINCIPAL" : normSub.Has("CPRINCIPAL") ? "CPRINCIPAL" : "SYMMETRICAL";
        if (normSub?.Tokens.Any(t => t.Kind == TokenKind.Number) == true) p.Warn($"{proc}: a numeric NORMALIZATION value is not supported; SYMMETRICAL is used.");
        var print = c.Sub("PRINT");
        bool Pr(string k, bool def) => print == null || print.Has("DEFAULT") ? def : !print.Has("NONE") && print.Has(k);
        var plot = c.Sub("PLOT");
        bool biplot = plot == null || plot.Has("BIPLOT") || plot.Has("DEFAULT") || plot.Has("RPOINTS") || plot.Has("CPOINTS");
        if (plot?.Has("NONE") == true) biplot = false;

        ForEachGroup(s, p, g =>
        {
            bool In((Variable V, double Lo, double Hi) f, int r) => !s.IsMissing(f.V, r) && (double.IsNaN(f.Lo) || !f.V.IsString && Num(s, f.V, r) >= f.Lo && Num(s, f.V, r) <= f.Hi);
            var rows = g.Rows.Where(r => In(rowF, r) && In(colF, r)).ToList();
            var rc = Categories(s, rowF.V, rows);
            var cc = Categories(s, colF.V, rows);
            if (rc.Count < 2 || cc.Count < 2) { p.Warn($"{proc}: the table needs at least two rows and two columns with data."); return; }
            var rk = rc.Select(KeyOf).ToList();
            var ck = cc.Select(KeyOf).ToList();
            var tab = new double[rc.Count, cc.Count];
            foreach (var r in rows) tab[rk.FindIndex(k => k.Equals(Key(s, rowF.V, r))), ck.FindIndex(k => k.Equals(Key(s, colF.V, r)))] += s.Weight(r);
            var res = Analyze(tab, dims, norm);
            int d = res.RowScore.GetLength(1);
            double n = res.ChiSquare / res.TotalInertia;
            double total = 0;
            foreach (var x in tab) total += x;

            if (Pr("TABLE", true))
            {
                var t = p.Add(new PivotTable("Correspondence Table") { RowLabelLevels = 1 });
                t.HeaderRow(new HeaderCell(colF.V.DisplayName, cc.Count + 1));
                t.Headers([.. cc.Select(x => x.Label), "Active Margin"]);
                t.CornerLabels.Add(rowF.V.DisplayName);
                for (int i = 0; i < rc.Count; i++)
                    t.AddRow(rc[i].Label, [.. Enumerable.Range(0, cc.Count).Select(j => Cell.Num(tab[i, j], 0)), Cell.Num(Enumerable.Range(0, cc.Count).Sum(j => tab[i, j]), 0)]);
                t.AddRow("Active Margin", [.. Enumerable.Range(0, cc.Count).Select(j => Cell.Num(Enumerable.Range(0, rc.Count).Sum(i => tab[i, j]), 0)), Cell.Num(total, 0)]);
            }
            if (Pr("RPROF", false)) Profiles("Row Profiles", rowF.V, colF.V, rc, cc, tab, byRow: true);
            if (Pr("CPROF", false)) Profiles("Column Profiles", rowF.V, colF.V, rc, cc, tab, byRow: false);

            var sum = p.Add(new PivotTable("Summary") { RowLabelLevels = 1 });
            sum.HeaderRow(new HeaderCell("", 4), new HeaderCell("Proportion of Inertia", 2));
            sum.Headers("Singular Value", "Inertia", "Chi Square", "Sig.", "Accounted for", "Cumulative");
            sum.CornerLabels.Add("Dimension");
            double cum = 0;
            int dfChi = (rc.Count - 1) * (cc.Count - 1);
            for (int k = 0; k < res.Singular.Length; k++)
            {
                double inr = res.Singular[k] * res.Singular[k];
                cum += inr / res.TotalInertia;
                sum.AddRow((k + 1).ToString(), Cell.Num(res.Singular[k], 3), Cell.Num(inr, 3), Cell.Empty, Cell.Empty, Cell.Num(inr / res.TotalInertia, 3), Cell.Num(cum, 3));
            }
            sum.AddRow("Total", Cell.Empty, Cell.Num(res.TotalInertia, 3), Cell.Num(res.ChiSquare, 3), Cell.Sig(1 - ChiSquared.CDF(dfChi, res.ChiSquare)), Cell.Num(1, 3), Cell.Num(1, 3));
            sum.Footnotes.Add($"{dfChi} degrees of freedom");

            void Overview(string title, string what, List<Category> cats, double[] mass, double[,] score, double[,] std)
            {
                var t = p.Add(new PivotTable(title) { RowLabelLevels = 1 });
                t.HeaderRow(new HeaderCell("", 1), new HeaderCell("Score in Dimension", d), new HeaderCell("", 1), new HeaderCell("Contribution", 2 * d + 1));
                t.Headers([.. new[] { "Mass" }, .. Enumerable.Range(1, d).Select(k => k.ToString()), "Inertia",
                    .. Enumerable.Range(1, d).Select(k => $"Of Point to Inertia of Dimension {k}"), .. Enumerable.Range(1, d).Select(k => $"Of Dimension to Inertia of Point {k}"), "Of Dimension to Inertia of Point: Total"]);
                t.CornerLabels.Add(what);
                for (int i = 0; i < cats.Count; i++)
                {
                    // Point inertia from the full decomposition: mass times the squared chi-square distance to the centroid.
                    double ptIn = 0;
                    for (int j = 0; j < (what == "row" ? cc.Count : rc.Count); j++)
                    {
                        double o = what == "row" ? tab[i, j] : tab[j, i];
                        double other = what == "row" ? res.ColMass[j] : res.RowMass[j];
                        double e = mass[i] * other * total;
                        ptIn += (o - e) * (o - e) / e / total;
                    }
                    var cells = new List<Cell> { Cell.Num(mass[i], 3) };
                    for (int k = 0; k < d; k++) cells.Add(Cell.Num(score[i, k], 3));
                    cells.Add(Cell.Num(ptIn, 3));
                    for (int k = 0; k < d; k++) cells.Add(Cell.Num(mass[i] * std[i, k] * std[i, k], 3));
                    double tot = 0;
                    for (int k = 0; k < d; k++)
                    {
                        double prin = std[i, k] * res.Singular[k];
                        double share = ptIn > 0 ? mass[i] * prin * prin / ptIn : double.NaN;
                        tot += share;
                        cells.Add(Cell.Num(share, 3));
                    }
                    cells.Add(Cell.Num(tot, 3));
                    t.AddRow(cats[i].Label, cells.ToArray());
                }
                t.AddRow("Active Total", [Cell.Num(1, 3), .. Enumerable.Range(0, d).Select(_ => Cell.Empty), Cell.Num(res.TotalInertia, 3),
                    .. Enumerable.Range(0, d).Select(_ => Cell.Num(1, 3)), .. Enumerable.Range(0, d + 1).Select(_ => Cell.Empty)]);
                t.Footnotes.Add($"{(norm == "SYMMETRICAL" ? "Symmetrical" : norm == "PRINCIPAL" ? "Principal" : norm == "RPRINCIPAL" ? "Row principal" : "Column principal")} normalization");
            }
            if (Pr("RPOINTS", true)) Overview($"Overview Row Points", "row", rc, res.RowMass, res.RowScore, res.RowStd);
            if (Pr("CPOINTS", true)) Overview($"Overview Column Points", "column", cc, res.ColMass, res.ColScore, res.ColStd);

            if (biplot && d >= 2)
            {
                var series = new List<XYSeries>();
                for (int i = 0; i < rc.Count; i++) series.Add(new XYSeries($"{rowF.V.DisplayName}: {rc[i].Label}", [res.RowScore[i, 0]], [res.RowScore[i, 1]], XYStyle.Points));
                for (int j = 0; j < cc.Count; j++) series.Add(new XYSeries($"{colF.V.DisplayName}: {cc[j].Label}", [res.ColScore[j, 0]], [res.ColScore[j, 1]], XYStyle.Points));
                p.Add(new ChartItem("Row and Column Points", new XYChartSpec(series) { Title = "Row and Column Points", XLabel = "Dimension 1", YLabel = "Dimension 2" }));
            }
        });

        void Profiles(string title, Variable rv, Variable cv, List<Category> rc, List<Category> cc, double[,] tab, bool byRow)
        {
            var t = p.Add(new PivotTable(title) { RowLabelLevels = 1 });
            t.HeaderRow(new HeaderCell(cv.DisplayName, cc.Count + 1));
            t.Headers([.. cc.Select(x => x.Label), byRow ? "Active Margin" : "Mass"]);
            t.CornerLabels.Add(rv.DisplayName);
            double total = 0;
            foreach (var x in tab) total += x;
            var colSum = Enumerable.Range(0, cc.Count).Select(j => Enumerable.Range(0, rc.Count).Sum(i => tab[i, j])).ToArray();
            for (int i = 0; i < rc.Count; i++)
            {
                double rs = Enumerable.Range(0, cc.Count).Sum(j => tab[i, j]);
                t.AddRow(rc[i].Label, [.. Enumerable.Range(0, cc.Count).Select(j => Cell.Num(byRow ? tab[i, j] / rs : tab[i, j] / colSum[j], 3)), Cell.Num(byRow ? 1 : rs / total, 3)]);
            }
            t.AddRow(byRow ? "Mass" : "Active Margin", [.. Enumerable.Range(0, cc.Count).Select(j => Cell.Num(byRow ? colSum[j] / total : 1, 3)), Cell.Empty]);
        }
    }

    // ================================================================ OLAP cubes

    private static readonly Dictionary<string, string> OlapNames = new()
    {
        ["SUM"] = "Sum", ["COUNT"] = "N", ["MEAN"] = "Mean", ["STDDEV"] = "Std. Deviation", ["NPCT"] = "% of Total N", ["SPCT"] = "% of Total Sum",
        ["MEDIAN"] = "Median", ["GMEDIAN"] = "Grouped Median", ["SEMEAN"] = "Std. Error of Mean", ["MIN"] = "Minimum", ["MAX"] = "Maximum",
        ["RANGE"] = "Range", ["VARIANCE"] = "Variance", ["KURT"] = "Kurtosis", ["SEKURT"] = "Std. Error of Kurtosis", ["SKEW"] = "Skewness",
        ["SESKEW"] = "Std. Error of Skewness", ["FIRST"] = "First", ["LAST"] = "Last", ["HARMONIC"] = "Harmonic Mean", ["GEOMETRIC"] = "Geometric Mean",
    };

    /// <summary>Grouped median for values grouped at unit-width midpoints (as for ordinal codes): L + (N/2 - CF) / f.</summary>
    internal static double GroupedMedian(IReadOnlyList<(double X, double W)> data)
    {
        var groups = data.GroupBy(d => d.X).Select(g => (X: g.Key, W: g.Sum(d => d.W))).OrderBy(g => g.X).ToList();
        if (groups.Count == 0) return double.NaN;
        if (groups.Count == 1) return groups[0].X;
        double n = groups.Sum(g => g.W), half = n / 2, cf = 0;
        // Interval widths from the distance between successive values (the smallest gap).
        double width = groups.Zip(groups.Skip(1), (a, b) => b.X - a.X).Min();
        foreach (var g in groups)
        {
            if (cf + g.W >= half) return g.X - width / 2 + (half - cf) / g.W * width;
            cf += g.W;
        }
        return groups[^1].X;
    }

    private static void Olap(Session s, Command c, OutputProcedure p)
    {
        const string proc = "OLAP CUBES";
        var ds = s.Dataset;
        var (vars, factors, rest) = VarList.SplitAt(ds, c.Main.Tokens, "BY");
        if (vars.Count == 0 || factors.Count == 0 || rest.Count > 0) throw new SyntaxException($"{proc}: specify summary variables BY grouping variables.");
        RequireNumeric(vars, proc);
        var cells = c.Sub("CELLS")?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToList() ?? ["DEFAULT"];
        if (cells.Contains("ALL")) cells = [.. OlapNames.Keys];
        if (cells.Contains("NONE")) cells = [];
        cells = cells.SelectMany(k => k == "DEFAULT" ? new[] { "SUM", "COUNT", "MEAN", "STDDEV", "NPCT", "SPCT" } : [k]).Distinct().ToList();
        foreach (var k in cells) if (!OlapNames.ContainsKey(k)) throw new SyntaxException($"{proc}: {k} is not a valid /CELLS keyword.");
        if (c.HasSub("CREATE")) p.Warn($"{proc}: /CREATE (differences between groups or variables) is not supported yet and was ignored.");
        string title = "OLAP Cubes";
        string? footnote = null;
        if (c.Sub("TITLE") is { } tt)
        {
            var strs = tt.Tokens.Where(x => x.Kind == TokenKind.String).Select(x => x.Text).ToList();
            if (strs.Count > 0) title = strs[0];
            int fi = tt.Tokens.FindIndex(x => x.Is("FOOTNOTE"));
            if (fi >= 0 && tt.Tokens.Skip(fi).Where(x => x.Kind == TokenKind.String).Select(x => x.Text).FirstOrDefault() is { } ft) footnote = ft;
        }
        double? hideBelow = c.Sub("HIDESMALLCOUNTS") is { } hs ? hs.Tokens.Where(x => x.Kind == TokenKind.Number).Select(x => x.Number).DefaultIfEmpty(5).First() : null;

        ForEachGroup(s, p, g =>
        {
            var rows = Listwise(s, g.Rows, factors);
            var cps = CaseSummary("Case Processing Summary", vars.Select(v =>
            {
                double inc = rows.Where(r => !s.IsMissing(v, r)).Sum(s.Weight);
                return ($"{v.DisplayName}  * {string.Join("  * ", factors.Select(f => f.DisplayName))}", inc, SumW(s, g.Rows) - inc);
            }));
            cps.ColumnHeaders[1] = [new("Included", 2), new("Excluded", 2), new("Total", 2)];
            p.Add(cps);

            var cats = factors.Select(f => Categories(s, f, rows)).ToList();
            var t = p.Add(new PivotTable(title) { RowLabelLevels = factors.Count });
            t.HeaderRow(vars.Select(v => new HeaderCell(v.DisplayName, cells.Count)).ToArray());
            t.Headers(vars.SelectMany(_ => cells.Select(k => OlapNames[k])).ToArray());
            foreach (var f in factors) t.CornerLabels.Add(f.DisplayName);
            var totals = vars.ToDictionary(v => v, v =>
            {
                var vr = rows.Where(r => !s.IsMissing(v, r)).ToList();
                return (N: vr.Sum(s.Weight), Sum: vr.Sum(r => s.Weight(r) * Num(s, v, r)));
            });

            // Every combination of categories, with "Total" for each factor (the cube's layers).
            var combos = new List<int[]> { Array.Empty<int>() };
            foreach (var cl in cats) combos = combos.SelectMany(cb => Enumerable.Range(-1, cl.Count + 1).Select(i => cb.Append(i).ToArray())).ToList();
            foreach (var cb in combos.OrderBy(x => string.Join(",", x.Select(i => (i < 0 ? 9999 : i).ToString("D4")))))
            {
                var sel = rows.Where(r => cb.Select((li, f) => li < 0 || Key(s, factors[f], r).Equals(KeyOf(cats[f][li]))).All(b => b)).ToList();
                var labels = cb.Select((li, f) => li < 0 ? "Total" : cats[f][li].Label).ToArray();
                var outCells = new List<Cell>();
                foreach (var v in vars)
                {
                    var m = new Moments();
                    var vr = sel.Where(r => !s.IsMissing(v, r)).ToList();
                    foreach (int r in vr) m.Add(Num(s, v, r), s.Weight(r));
                    bool hide = hideBelow is { } hb && m.W < hb;
                    foreach (var k in cells)
                    {
                        if (hide) { outCells.Add(Cell.Of($"<{hideBelow}")); continue; }
                        int dec = Dec(v, 2);
                        outCells.Add(k switch
                        {
                            "SUM" => Cell.Num(m.Sum, v.Decimals),
                            "COUNT" => Cell.Count(m.W),
                            "MEAN" => Cell.Num(m.Mean, dec),
                            "STDDEV" => Cell.Num(m.StdDev, Dec(v, 3)),
                            "NPCT" => Pct(m.W, totals[v].N),
                            "SPCT" => Pct(m.Sum, totals[v].Sum),
                            "MEDIAN" => Cell.Num(m.Median, dec),
                            "GMEDIAN" => Cell.Num(GroupedMedian(m.Data), dec),
                            "SEMEAN" => Cell.Num(m.SeMean, Dec(v, 3)),
                            "MIN" => Cell.Num(m.Min, v.Decimals),
                            "MAX" => Cell.Num(m.Max, v.Decimals),
                            "RANGE" => Cell.Num(m.Range, v.Decimals),
                            "VARIANCE" => Cell.Num(m.Variance, Dec(v, 3)),
                            "KURT" => Cell.Num(m.Kurtosis, 3),
                            "SEKURT" => Cell.Num(m.SeKurtosis, 3),
                            "SKEW" => Cell.Num(m.Skewness, 3),
                            "SESKEW" => Cell.Num(m.SeSkewness, 3),
                            "FIRST" => vr.Count > 0 ? Cell.Num(Num(s, v, vr[0]), v.Decimals) : Cell.Of("."),
                            "LAST" => vr.Count > 0 ? Cell.Num(Num(s, v, vr[^1]), v.Decimals) : Cell.Of("."),
                            "HARMONIC" => m.Data.Any(d => d.X <= 0) || m.W == 0 ? Cell.Of(".") : Cell.Num(m.W / m.Data.Sum(d => d.W / d.X), dec),
                            "GEOMETRIC" => m.Data.Any(d => d.X <= 0) || m.W == 0 ? Cell.Of(".") : Cell.Num(M.Exp(m.Data.Sum(d => d.W * M.Log(d.X)) / m.W), dec),
                            _ => Cell.Empty,
                        });
                    }
                }
                t.AddRow(labels, outCells.ToArray());
            }
            if (footnote != null) t.Footnotes.Add(footnote);
        });
    }
}
