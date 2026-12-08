using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// ROC ANALYSIS: areas under the ROC curve with nonparametric (or bi-negative-exponential) standard errors, paired-sample
/// comparisons of areas by DeLong's method, independent-group comparisons, precision-recall curves and classifier
/// evaluation metrics (Gini index, maximum Kolmogorov-Smirnov statistic).
/// </summary>
public static class RocAnalysis
{
    public static void RegisterAll() => Session.Register("ROC ANALYSIS", "ROC Analysis", Run);

    public sealed record Case(double X, double W);

    public sealed record Auc(double Area, double Se, double Sig, double[] V10, double[] V01);

    /// <summary>The area and its standard error; <paramref name="negExpo"/> uses Hanley and McNeil's bi-negative-exponential formulas.</summary>
    public static Auc Area(List<Case> pos, List<Case> neg, bool negExpo)
    {
        double npos = pos.Sum(a => a.W), nneg = neg.Sum(b => b.W);
        static double Psi(double a, double b) => a > b ? 1 : a == b ? 0.5 : 0;
        var v10 = pos.Select(a => neg.Sum(b => b.W * Psi(a.X, b.X)) / nneg).ToArray();
        var v01 = neg.Select(b => pos.Sum(a => a.W * Psi(a.X, b.X)) / npos).ToArray();
        double area = pos.Select((a, i) => a.W * v10[i]).Sum() / npos;
        double q1, q2;
        if (negExpo) { q1 = area / (2 - area); q2 = 2 * area * area / (1 + area); }
        else
        {
            q1 = pos.Select((a, i) => a.W * v10[i] * v10[i]).Sum() / npos;
            q2 = neg.Select((b, i) => b.W * v01[i] * v01[i]).Sum() / nneg;
        }
        double se = M.Sqrt(M.Max(0, (area * (1 - area) + (npos - 1) * (q1 - area * area) + (nneg - 1) * (q2 - area * area)) / (npos * nneg)));
        double se0 = M.Sqrt((npos + nneg + 1) / (12 * npos * nneg));
        double sig = 2 * (1 - Normal.CDF(0, 1, M.Abs(area - 0.5) / se0));
        return new Auc(area, se, sig, v10, v01);
    }

    /// <summary>DeLong's standard error of the difference of two areas computed on the same cases.</summary>
    public static double DeLongSe(Auc a, Auc b, List<Case> pos, List<Case> neg)
    {
        double npos = pos.Sum(c => c.W), nneg = neg.Sum(c => c.W);
        double Cov(double[] x, double[] y, double mx, double my, List<Case> w, double n) =>
            x.Select((v, i) => w[i].W * (v - mx) * (y[i] - my)).Sum() / (n - 1);
        double s10 = Cov(a.V10, a.V10, a.Area, a.Area, pos, npos) + Cov(b.V10, b.V10, b.Area, b.Area, pos, npos) - 2 * Cov(a.V10, b.V10, a.Area, b.Area, pos, npos);
        double s01 = Cov(a.V01, a.V01, a.Area, a.Area, neg, nneg) + Cov(b.V01, b.V01, b.Area, b.Area, neg, nneg) - 2 * Cov(a.V01, b.V01, a.Area, b.Area, neg, nneg);
        return M.Sqrt(M.Max(0, s10 / npos + s01 / nneg));
    }

    public sealed record Point(double Cut, double Tp, double Fp, double Sens, double FalsePos, double Precision);

    /// <summary>Curve points at the cutoffs: minimum − 1, midpoints of consecutive values, maximum + 1 (in the signed metric).</summary>
    public static List<Point> Points(List<Case> pos, List<Case> neg, bool excludeCutoff)
    {
        double npos = pos.Sum(a => a.W), nneg = neg.Sum(b => b.W);
        var values = pos.Concat(neg).Select(x => x.X).Distinct().OrderBy(x => x).ToList();
        var cuts = new List<double> { values[0] - 1 };
        for (int i = 0; i + 1 < values.Count; i++) cuts.Add((values[i] + values[i + 1]) / 2);
        cuts.Add(values[^1] + 1);
        return cuts.Select(cut =>
        {
            bool Pos(double x) => excludeCutoff ? x > cut : x >= cut;
            double tp = pos.Where(a => Pos(a.X)).Sum(a => a.W), fp = neg.Where(b => Pos(b.X)).Sum(b => b.W);
            return new Point(cut, tp, fp, tp / npos, fp / nneg, tp + fp > 0 ? tp / (tp + fp) : double.NaN);
        }).ToList();
    }

    private static string Value(Subcommand? sub, string key)
    {
        if (sub == null) return "";
        var t = sub.Tokens;
        for (int i = 0; i + 2 < t.Count; i++)
            if (t[i].Is(key) && t[i + 1].IsPunct("=")) return t[i + 2].Text.ToUpperInvariant();
        return "";
    }

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        const string proc = "ROC ANALYSIS";
        var ds = s.Dataset;
        var spec = c.Main.Tokens;
        int by = spec.FindIndex(t => t.Is("BY"));
        if (by < 0) throw new SyntaxException($"{proc}: expected test variables BY state variable (positive value).");
        var tests = VarList.Resolve(ds, spec.Take(by).ToList());
        if (tests.Count == 0) throw new SyntaxException($"{proc}: specify at least one test variable.");
        RequireNumeric(tests, proc);
        var state = ds.Find(spec.ElementAtOrDefault(by + 1).Text ?? "") ?? throw new SyntaxException($"{proc}: the state variable does not exist.");
        var posTok = spec.Skip(by + 2).Where(t => !t.IsPunct("(") && !t.IsPunct(")")).FirstOrDefault();
        if (posTok.Text == null) throw new SyntaxException($"{proc}: the positive value of {state.Name} must be given in parentheses, e.g. {state.Name}(1).");
        bool IsPositive(int r) => state.IsString ? ds.GetString(state)[r].TrimEnd() == posTok.Text.TrimEnd() : Num(s, state, r) == posTok.Number;

        var crit = c.Sub("CRITERIA");
        bool small = Value(crit, "TESTPOS") == "SMALL" || crit?.Has("SMALL") == true;
        bool exclude = Value(crit, "CUTOFF") == "EXCLUDE";
        bool negExpo = Value(crit, "DISTRIBUTION") == "NEGEXPO" || crit?.Has("NEGEXPO") == true;
        double level = double.TryParse(Value(crit, "CI"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lv) ? lv : crit?.NumberArg("CI") ?? 95;
        double z = Normal.InvCDF(0, 1, 0.5 + level / 200);
        var design = c.Sub("DESIGN");
        bool pair = Value(design, "PAIR") == "TRUE";
        Variable? group = Value(design, "GROUP") is { Length: > 0 } gname ? ds.Find(gname) ?? throw new SyntaxException($"{proc}: the grouping variable {gname} does not exist.") : null;
        var plot = c.Sub("PLOT");
        bool plotNone = plot?.Has("NONE") == true;
        bool plotRoc = !plotNone && (plot == null || plot.Has("ROC") || plot.Has("REFERENCE") || !plot.Has("PR"));
        bool plotPr = !plotNone && plot?.Has("PR") == true;
        bool reference = plot == null || plot.Has("REFERENCE");
        var print = c.Sub("PRINT");
        bool coordRoc = print?.Tokens.SkipWhile(t => !t.Is("COORDINATES")).Skip(1).TakeWhile(t => !t.Is("SE") && !t.Is("CLASSIFIER")).Any(t => t.Is("ROC")) == true;
        bool coordPr = print?.Tokens.SkipWhile(t => !t.Is("COORDINATES")).Skip(1).TakeWhile(t => !t.Is("SE") && !t.Is("CLASSIFIER")).Any(t => t.Is("PR")) == true;
        bool classifier = Value(print, "CLASSIFIER") == "TRUE";
        if (pair && tests.Count < 2) p.Warn($"{proc}: PAIR=TRUE needs at least two test variables.");

        var rows = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r)
            .Where(r => !s.IsMissing(state, r) && tests.All(v => !s.IsMissing(v, r)) && (group == null || !s.IsMissing(group, r))).ToList();
        double sign = small ? -1 : 1;
        List<Case> Cases(IEnumerable<int> rr, Variable v) => rr.Select(r => new Case(sign * Num(s, v, r), s.Weight(r))).ToList();

        // Case processing summary.
        double npos = rows.Where(IsPositive).Sum(s.Weight), nneg = rows.Where(r => !IsPositive(r)).Sum(s.Weight);
        var cps = p.Add(new PivotTable("Case Processing Summary"));
        cps.CornerLabels.Add(state.DisplayName);
        cps.Headers("Valid N (listwise)");
        cps.AddRow("Positive(a)", Cell.Count(npos));
        cps.AddRow("Negative", Cell.Count(nneg));
        cps.Footnotes.Add((small ? "Smaller" : "Larger") + " values of the test result variable(s) indicate stronger evidence for a positive actual state.");
        cps.Footnotes.Add($"a. The positive actual state is {(state.IsString ? Session.Label(state, posTok.Text) : Session.FormatValue(state, posTok.Number))}.");
        if (npos == 0 || nneg == 0) { p.Warn($"{proc}: both positive and negative cases are needed."); return; }

        var groups = group == null ? [(Label: "", Rows: rows)]
            : Categories(s, group, rows).Select(cat => (Label: cat.Label, Rows: rows.Where(r => Equals(Key(s, group, r), KeyOf(cat))).ToList())).ToList();

        var areaTable = p.Add(new PivotTable("Area Under the ROC Curve") { RowLabelLevels = group == null ? 1 : 2 });
        areaTable.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"Asymptotic {level:0.##}% Confidence Interval", 2));
        areaTable.Headers("Area", "Std. Error(a)", "Asymptotic Sig.(b)", "Lower Bound", "Upper Bound");
        areaTable.CornerLabels.Add("Test Result Variable(s)");
        if (group != null) areaTable.CornerLabels.Add(group.DisplayName);
        var results = new Dictionary<(int G, int V), (Auc A, List<Case> Pos, List<Case> Neg)>();
        for (int g = 0; g < groups.Count; g++)
        {
            var gp = groups[g].Rows.Where(IsPositive).ToList();
            var gn = groups[g].Rows.Where(r => !IsPositive(r)).ToList();
            for (int k = 0; k < tests.Count; k++)
            {
                var v = tests[k];
                string[] label = group == null ? [v.DisplayName] : [k == 0 ? groups[g].Label : "", v.DisplayName];
                if (gp.Count == 0 || gn.Count == 0)
                {
                    areaTable.AddRow(label, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty);
                    continue;
                }
                var pc = Cases(gp, v);
                var nc = Cases(gn, v);
                var a = Area(pc, nc, negExpo);
                results[(g, k)] = (a, pc, nc);
                var row = areaTable.AddRow(label, Cell.Num(a.Area, 3), Cell.Num(a.Se, 3), Cell.Sig(a.Sig), Cell.Num(M.Max(0, a.Area - z * a.Se), 3), Cell.Num(M.Min(1, a.Area + z * a.Se), 3));
                if (k == 0 && g > 0) row.GroupStart = true;
            }
        }
        areaTable.Footnotes.Add(negExpo ? "a. Under the bi-negative exponential distribution assumption" : "a. Under the nonparametric assumption");
        areaTable.Footnotes.Add("b. Null hypothesis: true area = 0.5");

        if (pair && tests.Count >= 2)
        {
            var pt = p.Add(new PivotTable("Paired-Sample Area Difference Under the ROC Curves") { RowLabelLevels = group == null ? 1 : 2 });
            pt.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"Asymptotic {level:0.##}% Confidence Interval", 2));
            pt.Headers("Asymptotic z", "Asymptotic Sig. (2-tail)(a)", "AUC Difference", "Std. Error Difference(b)", "Lower Bound", "Upper Bound");
            pt.CornerLabels.Add("Test Result Pair(s)");
            for (int g = 0; g < groups.Count; g++)
                for (int a = 0; a < tests.Count; a++)
                    for (int b = a + 1; b < tests.Count; b++)
                    {
                        if (!results.TryGetValue((g, a), out var ra) || !results.TryGetValue((g, b), out var rb)) continue;
                        double diff = ra.A.Area - rb.A.Area, se = DeLongSe(ra.A, rb.A, ra.Pos, ra.Neg);
                        double zz = diff / se;
                        string name = $"{tests[a].DisplayName} - {tests[b].DisplayName}";
                        pt.AddRow(group == null ? [name] : [groups[g].Label, name], Cell.Num(zz, 3), Cell.Sig(2 * (1 - Normal.CDF(0, 1, M.Abs(zz)))), Cell.Num(diff, 3), Cell.Num(se, 3), Cell.Num(diff - z * se, 3), Cell.Num(diff + z * se, 3));
                    }
            pt.Footnotes.Add("a. Null hypothesis: true area difference = 0");
            pt.Footnotes.Add("b. Under the nonparametric assumption (DeLong, DeLong and Clarke-Pearson, 1988)");
        }
        if (group != null && groups.Count >= 2)
        {
            var it = p.Add(new PivotTable("Independent-Group Area Difference Under the ROC Curves") { RowLabelLevels = 2 });
            it.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"Asymptotic {level:0.##}% Confidence Interval", 2));
            it.Headers("Asymptotic z", "Asymptotic Sig. (2-tail)(a)", "AUC Difference", "Std. Error Difference", "Lower Bound", "Upper Bound");
            it.CornerLabels.AddRange(["Test Result Variable(s)", group.DisplayName]);
            for (int k = 0; k < tests.Count; k++)
            {
                bool first = true;
                for (int a = 0; a < groups.Count; a++)
                    for (int b = a + 1; b < groups.Count; b++)
                    {
                        if (!results.TryGetValue((a, k), out var ra) || !results.TryGetValue((b, k), out var rb)) continue;
                        double diff = ra.A.Area - rb.A.Area, se = M.Sqrt(ra.A.Se * ra.A.Se + rb.A.Se * rb.A.Se), zz = diff / se;
                        var row = it.AddRow([first ? tests[k].DisplayName : "", $"{groups[a].Label} - {groups[b].Label}"], Cell.Num(zz, 3), Cell.Sig(2 * (1 - Normal.CDF(0, 1, M.Abs(zz)))), Cell.Num(diff, 3), Cell.Num(se, 3), Cell.Num(diff - z * se, 3), Cell.Num(diff + z * se, 3));
                        if (first && k > 0) row.GroupStart = true;
                        first = false;
                    }
            }
            it.Footnotes.Add("a. Null hypothesis: true area difference = 0");
        }

        // Curves, coordinates and classifier metrics (for the whole sample, or each group).
        var rocSeries = new List<XYSeries>();
        var prSeries = new List<XYSeries>();
        PivotTable? coordR = null, coordP = null, metrics = null;
        if (coordRoc)
        {
            coordR = p.Add(new PivotTable("Coordinates of the ROC Curve") { RowLabelLevels = 2 });
            coordR.Headers(small ? (exclude ? "Positive if Less Than(a)" : "Positive if Less Than or Equal To(a)") : (exclude ? "Positive if Greater Than(a)" : "Positive if Greater Than or Equal To(a)"), "Sensitivity", "1 - Specificity");
        }
        if (coordPr)
        {
            coordP = p.Add(new PivotTable("Coordinates of the Precision-Recall Curve") { RowLabelLevels = 2 });
            coordP.Headers(small ? (exclude ? "Positive if Less Than(a)" : "Positive if Less Than or Equal To(a)") : (exclude ? "Positive if Greater Than(a)" : "Positive if Greater Than or Equal To(a)"), "Recall", "Precision");
        }
        if (classifier)
        {
            metrics = p.Add(new PivotTable("Classifier Evaluation Metrics") { RowLabelLevels = group == null ? 1 : 2 });
            metrics.Headers("Area Under Curve", "Gini Index", "Max K-S(a)", "Cutoff(b)");
        }
        foreach (var ((g, k), (a, pc, nc)) in results.OrderBy(kv => kv.Key.G).ThenBy(kv => kv.Key.V))
        {
            var v = tests[k];
            string name = group == null ? v.DisplayName : $"{v.DisplayName} ({groups[g].Label})";
            var pts = Points(pc, nc, exclude);
            var ordered = pts.OrderBy(pt => pt.FalsePos).ThenBy(pt => pt.Sens).ToList();
            rocSeries.Add(new XYSeries(name, ordered.Select(pt => pt.FalsePos).ToList(), ordered.Select(pt => pt.Sens).ToList()));
            var pr = pts.Where(pt => !double.IsNaN(pt.Precision)).OrderBy(pt => pt.Sens).ThenByDescending(pt => pt.Precision).ToList();
            prSeries.Add(new XYSeries(name, pr.Select(pt => pt.Sens).ToList(), pr.Select(pt => pt.Precision).ToList()));
            var byCut = pts.OrderBy(pt => sign * pt.Cut).ToList();
            if (coordR != null)
                for (int i = 0; i < byCut.Count; i++)
                    coordR.AddRow([i == 0 ? name : "", ""], Cell.Num(sign * byCut[i].Cut, Dec(v, 2)), Cell.Num(byCut[i].Sens, 3), Cell.Num(byCut[i].FalsePos, 3)).GroupStart = i == 0;
            if (coordP != null)
            {
                var withP = byCut.Where(pt => !double.IsNaN(pt.Precision)).ToList();
                for (int i = 0; i < withP.Count; i++)
                    coordP.AddRow([i == 0 ? name : "", ""], Cell.Num(sign * withP[i].Cut, Dec(v, 2)), Cell.Num(withP[i].Sens, 3), Cell.Num(withP[i].Precision, 3)).GroupStart = i == 0;
            }
            if (metrics != null)
            {
                var best = pts.MaxBy(pt => pt.Sens - pt.FalsePos)!;
                metrics.AddRow(group == null ? [v.DisplayName] : [groups[g].Label, v.DisplayName], Cell.Num(a.Area, 3), Cell.Num(2 * a.Area - 1, 3), Cell.Num(best.Sens - best.FalsePos, 3), Cell.Num(sign * best.Cut, Dec(v, 2)));
            }
        }
        string cutNote = "a. The smallest cutoff value is the minimum observed test value minus 1, and the largest cutoff value is the maximum observed test value plus 1. All the other cutoff values are the averages of two consecutive ordered observed test values.";
        coordR?.Footnotes.Add(cutNote);
        coordP?.Footnotes.Add(cutNote);
        if (metrics != null)
        {
            metrics.Footnotes.Add("a. The largest difference between sensitivity and 1 - specificity (Kolmogorov-Smirnov statistic).");
            metrics.Footnotes.Add("b. The cutoff at which the maximum K-S statistic is reached.");
        }
        if (plotRoc) p.Add(new ChartItem("ROC Curve", new XYChartSpec(rocSeries) { Title = "ROC Curve", XLabel = "1 - Specificity", YLabel = "Sensitivity", Diagonal = reference, UnitSquare = true }));
        if (plotPr) p.Add(new ChartItem("Precision-Recall Curve", new XYChartSpec(prSeries) { Title = "Precision-Recall Curve", XLabel = "Recall", YLabel = "Precision", UnitSquare = true }));
    }
}
