using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// Curve-based procedures: ROC (nonparametric area with Hanley-McNeil standard error), PPLOT (P-P / Q-Q plots),
/// CURVEFIT (the eleven linearizable SPSS models) and KM (Kaplan-Meier with log rank, Breslow and Tarone-Ware tests).
/// </summary>
public static class CurveProcedures
{
    public static void RegisterAll()
    {
        Session.Register("ROC", "ROC Curve", Roc);
        Session.Register("PPLOT", "P-P Plots", PPlot);
        Session.Register("CURVEFIT", "Curve Fit", CurveFit);
        Session.Register("KM", "Kaplan-Meier", Km);
    }

    private static HashSet<string> Keywords(Command c, string sub) =>
        c.Subs(sub).SelectMany(x => x.Tokens).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToHashSet();

    // ---- ROC ------------------------------------------------------------------------------------

    private static void Roc(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var spec = c.Main.Tokens;
        int by = spec.FindIndex(t => t.Is("BY"));
        if (by < 0) throw new SyntaxException("ROC: expected test variables BY state variable (positive value).");
        var tests = VarList.Resolve(ds, spec.Take(by).ToList());
        RequireNumeric(tests, "ROC");
        var state = ds.Find(spec.ElementAtOrDefault(by + 1).Text ?? "") ?? throw new SyntaxException("ROC: the state variable does not exist.");
        var posTok = spec.Skip(by + 2).Where(t => !t.IsPunct("(") && !t.IsPunct(")")).FirstOrDefault();
        if (posTok.Text == null) throw new SyntaxException($"ROC: the positive value of {state.Name} must be given in parentheses, e.g. {state.Name}(1).");
        bool IsPositive(int r) => state.IsString
            ? s.Dataset.GetString(state)[r].TrimEnd() == posTok.Text.TrimEnd()
            : Num(s, state, r) == posTok.Number;
        var plot = Keywords(c, "PLOT");
        bool curve = c.Sub("PLOT") == null || plot.Contains("CURVE");
        bool reference = c.Sub("PLOT")?.Args("CURVE")?.Any(t => t.Is("REFERENCE")) == true;
        var print = Keywords(c, "PRINT");
        var crit = c.Sub("CRITERIA");
        bool smallPositive = crit?.Args("TESTPOS")?.Any(t => t.Is("SMALL")) == true;
        bool excludeCutoff = crit?.Args("CUTOFF")?.Any(t => t.Is("EXCLUDE")) == true;
        double ci = (crit?.NumberArg("CI") ?? 95) / 100;
        if (crit?.Args("DISTRIBUTION")?.Any(t => t.Is("BINEGEXP")) == true) p.Warn("ROC: DISTRIBUTION(BINEGEXP) is not supported yet; the nonparametric (FREE) standard error is used.");

        var rows = s.Groups().SelectMany(g => g.Rows).Where(r => !s.IsMissing(state, r) && tests.All(v => !s.IsMissing(v, r))).ToList();
        double npos = rows.Where(IsPositive).Sum(s.Weight), nneg = rows.Where(r => !IsPositive(r)).Sum(s.Weight);
        {
            var t = p.Add(new PivotTable("Case Processing Summary"));
            t.CornerLabels.Add(state.DisplayName);
            t.Headers("Valid N (listwise)");
            t.AddRow("Positive(a)", Cell.Count(npos));
            t.AddRow("Negative", Cell.Count(nneg));
            t.Footnotes.Add(smallPositive
                ? "Smaller values of the test result variable(s) indicate stronger evidence for a positive actual state."
                : "Larger values of the test result variable(s) indicate stronger evidence for a positive actual state.");
            t.Footnotes.Add($"a. The positive actual state is {(state.IsString ? Session.Label(state, posTok.Text) : Session.FormatValue(state, posTok.Number))}.");
        }
        if (npos == 0 || nneg == 0) { p.Warn("ROC: both positive and negative cases are needed."); return; }

        var series = new List<XYSeries>();
        var areas = p.Add(new PivotTable("Area Under the Curve"));
        areas.CornerLabels.Add("Test Result Variable(s)");
        areas.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"Asymptotic {ci * 100:0}% Confidence Interval", 2));
        areas.Headers("Area", "Std. Error(a)", "Asymptotic Sig.(b)", "Lower Bound", "Upper Bound");
        var coords = new List<(Variable V, List<(double Cut, double Sens, double FalsePos)> Points)>();
        foreach (var v in tests)
        {
            double sign = smallPositive ? -1 : 1;
            var pos = rows.Where(IsPositive).Select(r => (X: sign * Num(s, v, r), W: s.Weight(r))).ToList();
            var neg = rows.Where(r => !IsPositive(r)).Select(r => (X: sign * Num(s, v, r), W: s.Weight(r))).ToList();
            // Structural components: V10 for each positive case, V01 for each negative case.
            double Psi(double a, double b) => a > b ? 1 : a == b ? 0.5 : 0;
            var v10 = pos.Select(a => neg.Sum(b => b.W * Psi(a.X, b.X)) / nneg).ToList();
            var v01 = neg.Select(b => pos.Sum(a => a.W * Psi(a.X, b.X)) / npos).ToList();
            double area = pos.Select((a, i) => a.W * v10[i]).Sum() / npos;
            double q1 = pos.Select((a, i) => a.W * v10[i] * v10[i]).Sum() / npos;
            double q2 = neg.Select((b, i) => b.W * v01[i] * v01[i]).Sum() / nneg;
            double se = M.Sqrt(M.Max(0, (area * (1 - area) + (npos - 1) * (q1 - area * area) + (nneg - 1) * (q2 - area * area)) / (npos * nneg)));
            double se0 = M.Sqrt((npos + nneg + 1) / (12 * npos * nneg));
            double z = Normal.InvCDF(0, 1, 1 - (1 - ci) / 2);
            double sig = 2 * (1 - Normal.CDF(0, 1, M.Abs(area - 0.5) / se0));
            var tiesNote = pos.Select(a => a.X).Intersect(neg.Select(b => b.X)).Any();
            areas.AddRow(v.DisplayName, Cell.Num(area, 3), Cell.Num(se, 3), Cell.Sig(sig), Cell.Num(M.Max(0, area - z * se), 3), Cell.Num(M.Min(1, area + z * se), 3));
            if (tiesNote) areas.Footnotes.Add($"The test result variable(s): {v.DisplayName} has at least one tie between the positive actual state group and the negative actual state group. Statistics may be biased.");

            // Curve points at cutoffs: below the smallest value, between neighbours, above the largest.
            var values = pos.Concat(neg).Select(x => x.X).Distinct().OrderBy(x => x).ToList();
            var cuts = new List<double> { values[0] - 1 };
            for (int i = 0; i + 1 < values.Count; i++) cuts.Add((values[i] + values[i + 1]) / 2);
            cuts.Add(values[^1] + 1);
            var pts = cuts.Select(cut =>
            {
                bool Pos(double x) => excludeCutoff ? x > cut : x >= cut;
                return (Cut: sign * cut, Sens: pos.Where(a => Pos(a.X)).Sum(a => a.W) / npos, FalsePos: neg.Where(b => Pos(b.X)).Sum(b => b.W) / nneg);
            }).ToList();
            coords.Add((v, pts));
            var ordered = pts.OrderBy(pt => pt.FalsePos).ThenBy(pt => pt.Sens).ToList();
            series.Add(new XYSeries(v.DisplayName, ordered.Select(pt => pt.FalsePos).ToList(), ordered.Select(pt => pt.Sens).ToList()));
        }
        areas.Footnotes.Add("a. Under the nonparametric assumption");
        areas.Footnotes.Add("b. Null hypothesis: true area = 0.5");
        if (curve)
            p.Add(new ChartItem("ROC Curve", new XYChartSpec(series) { Title = "ROC Curve", XLabel = "1 - Specificity", YLabel = "Sensitivity", Diagonal = reference, UnitSquare = true }));
        if (print.Contains("COORDINATES"))
        {
            var t = p.Add(new PivotTable("Coordinates of the Curve") { RowLabelLevels = 2 });
            t.CornerLabels.AddRange(["Test Result Variable(s)", ""]);
            t.Headers(smallPositive ? (excludeCutoff ? "Positive if Less Than(a)" : "Positive if Less Than or Equal To(a)") : (excludeCutoff ? "Positive if Greater Than(a)" : "Positive if Greater Than or Equal To(a)"),
                "Sensitivity", "1 - Specificity");
            foreach (var (v, pts) in coords)
            {
                var ordered = smallPositive ? pts.OrderBy(pt => pt.Cut).ToList() : pts.OrderBy(pt => pt.Cut).ToList();
                for (int i = 0; i < ordered.Count; i++)
                    t.AddRow([i == 0 ? v.DisplayName : "", ""], Cell.Num(ordered[i].Cut, Dec(v, 2)), Cell.Num(ordered[i].Sens, 3), Cell.Num(ordered[i].FalsePos, 3)).GroupStart = i == 0;
            }
            t.Footnotes.Add("a. The smallest cutoff value is the minimum observed test value minus 1, and the largest cutoff value is the maximum observed test value plus 1. All the other cutoff values are the averages of two consecutive ordered observed test values.");
        }
    }

    // ---- PPLOT ----------------------------------------------------------------------------------

    private static void PPlot(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var vars = VarList.Resolve(ds, c.VariablesSpec());
        if (vars.Count == 0) throw new SyntaxException("PPLOT: no variables are specified.");
        RequireNumeric(vars, "PPLOT");
        string type = (c.Sub("TYPE")?.Tokens.FirstOrDefault().Text ?? "P-P").ToUpperInvariant();
        bool qq = type is "Q-Q" or "QQ";
        string dist = (c.Sub("DIST")?.Tokens.FirstOrDefault().Text ?? "NORMAL").ToUpperInvariant();
        string fraction = (c.Sub("FRACTION")?.Tokens.FirstOrDefault().Text ?? "BLOM").ToUpperInvariant();
        string ties = (c.Sub("TIES")?.Tokens.FirstOrDefault().Text ?? "MEAN").ToUpperInvariant();
        var plotKw = Keywords(c, "PLOT");
        bool normalPlot = plotKw.Count == 0 || plotKw.Contains("BOTH") || plotKw.Contains("NORMAL");
        bool detrended = plotKw.Count == 0 || plotKw.Contains("BOTH") || plotKw.Contains("DETRENDED");
        if (dist is not ("NORMAL" or "EXPONENTIAL" or "UNIFORM" or "LOGISTIC" or "LAPLACE"))
            throw new SyntaxException($"PPLOT: distribution {dist} is not supported yet. Use NORMAL, EXPONENTIAL, UNIFORM, LOGISTIC or LAPLACE.");
        foreach (var unsupported in new[] { "LN", "DIFF", "SDIFF", "PERIOD", "STANDARDIZE" }) if (c.HasSub(unsupported)) p.Warn($"PPLOT: /{unsupported} is not supported yet.");
        string distName = dist switch { "NORMAL" => "Normal", "EXPONENTIAL" => "Exponential", "UNIFORM" => "Uniform", "LOGISTIC" => "Logistic", _ => "Laplace" };
        {
            var t = p.Add(new PivotTable("Model Description"));
            t.Headers("");
            t.AddRow("Model Name", "MOD_1");
            t.AddRow("Series or Sequence", string.Join("\n", vars.Select(v => v.Name)));
            t.AddRow("Transformation", "None");
            t.AddRow("Distribution Type", distName);
            t.AddRow("Proportion Estimation Formula", fraction switch { "RANKIT" => "Rankit's", "TUKEY" => "Tukey's", "VW" => "Van der Waerden's", _ => "Blom's" });
            t.AddRow("Rank Assigned to Ties", ties switch { "HIGH" => "Highest rank", "LOW" => "Lowest rank", "BREAK" => "Ties broken arbitrarily", _ => "Mean rank of tied values" });
        }
        var param = p.Add(new PivotTable("Estimated Distribution Parameters") { RowLabelLevels = 2 });
        param.Headers(vars.Select(v => v.DisplayName).ToArray());
        var estimates = new List<(string Name, double[] Values)>();
        var charts = new List<ChartItem>();
        foreach (var v in vars)
        {
            var rows = s.Groups().SelectMany(g => g.Rows).Where(r => !s.IsMissing(v, r)).OrderBy(r => Num(s, v, r)).ToList();
            var x = rows.Select(r => Num(s, v, r)).ToArray();
            int n = x.Length;
            if (n < 2) { p.Warn($"PPLOT: {v.Name} has fewer than two valid values."); continue; }
            var m = new Moments(x);
            double mean = m.Mean, sd = m.StdDev;
            // Parameters by the method of moments / range, as SPSS reports them.
            (double A, double B) prm = dist switch
            {
                "NORMAL" => (mean, sd),
                "EXPONENTIAL" => (1 / mean, double.NaN),
                "UNIFORM" => (x.Min(), x.Max()),
                "LOGISTIC" => (mean, sd * M.Sqrt(3) / M.PI),
                _ => (mean, sd / M.Sqrt(2)),
            };
            string[] names = dist switch
            {
                "NORMAL" => ["Location", "Scale"],
                "EXPONENTIAL" => ["Scale"],
                "UNIFORM" => ["Minimum", "Maximum"],
                _ => ["Location", "Scale"],
            };
            estimates.Add((v.DisplayName, dist == "EXPONENTIAL" ? [prm.A] : [prm.A, prm.B]));
            if (estimates.Count == 1) foreach (var nm in names) param.AddRow([nm == names[0] ? $"{distName} Distribution" : "", nm]);

            // Ranks with ties, then plotting positions.
            var rank = new double[n];
            for (int i = 0; i < n;)
            {
                int j = i;
                while (j + 1 < n && x[j + 1] == x[i]) j++;
                for (int k = i; k <= j; k++)
                    rank[k] = ties switch { "HIGH" => j + 1, "LOW" => i + 1, "BREAK" => k + 1, _ => (i + j + 2) / 2.0 };
                i = j + 1;
            }
            double Prop(double r) => fraction switch
            {
                "RANKIT" => (r - 0.5) / n,
                "TUKEY" => (r - 1.0 / 3) / (n + 1.0 / 3),
                "VW" => r / (n + 1),
                _ => (r - 3.0 / 8) / (n + 0.25),
            };
            double Cdf(double q) => dist switch
            {
                "NORMAL" => Normal.CDF(prm.A, prm.B, q),
                "EXPONENTIAL" => q <= 0 ? 0 : 1 - M.Exp(-prm.A * q),
                "UNIFORM" => M.Clamp((q - prm.A) / (prm.B - prm.A), 0, 1),
                "LOGISTIC" => 1 / (1 + M.Exp(-(q - prm.A) / prm.B)),
                _ => q < prm.A ? 0.5 * M.Exp((q - prm.A) / prm.B) : 1 - 0.5 * M.Exp(-(q - prm.A) / prm.B),
            };
            double Inv(double pr) => dist switch
            {
                "NORMAL" => Normal.InvCDF(prm.A, prm.B, pr),
                "EXPONENTIAL" => -M.Log(1 - pr) / prm.A,
                "UNIFORM" => prm.A + pr * (prm.B - prm.A),
                "LOGISTIC" => prm.A + prm.B * M.Log(pr / (1 - pr)),
                _ => pr < 0.5 ? prm.A + prm.B * M.Log(2 * pr) : prm.A - prm.B * M.Log(2 - 2 * pr),
            };
            var obsP = rank.Select(Prop).ToArray();
            double[] xs, ys;
            string xl, yl;
            if (qq) { xs = x; ys = obsP.Select(Inv).ToArray(); xl = "Observed Value"; yl = $"Expected {distName} Value"; }
            else { xs = obsP; ys = x.Select(Cdf).ToArray(); xl = "Observed Cum Prob"; yl = "Expected Cum Prob"; }
            string kind = qq ? "Q-Q" : "P-P";
            if (normalPlot)
                charts.Add(new ChartItem($"{distName} {kind} Plot of {v.DisplayName}", new XYChartSpec([new XYSeries(v.DisplayName, xs, ys, XYStyle.Points)])
                { Title = $"{distName} {kind} Plot of {v.DisplayName}", XLabel = xl, YLabel = yl, Diagonal = true, UnitSquare = !qq }));
            if (detrended)
                charts.Add(new ChartItem($"Detrended {distName} {kind} Plot of {v.DisplayName}", new XYChartSpec([new XYSeries(v.DisplayName, xs, xs.Zip(ys, (a, b) => qq ? a - b : b - a).ToList(), XYStyle.Points)])
                { Title = $"Detrended {distName} {kind} Plot of {v.DisplayName}", XLabel = xl, YLabel = qq ? "Deviation from " + distName : "Deviation from " + distName }));
        }
        for (int r = 0; r < param.Rows.Count; r++)
            foreach (var (_, values) in estimates) param.Rows[r].Cells.Add(r < values.Length ? Cell.Num(values[r], 3) : Cell.Empty);
        param.Footnotes.Add("The cases are unweighted.");
        foreach (var ch in charts) p.Add(ch);
    }

    // ---- CURVEFIT -------------------------------------------------------------------------------

    private static readonly string[] AllModels = ["LINEAR", "LOGARITHMIC", "INVERSE", "QUADRATIC", "CUBIC", "COMPOUND", "POWER", "S", "GROWTH", "EXPONENTIAL", "LGSTIC"];

    private static string ModelName(string m) => m switch
    {
        "LINEAR" => "Linear", "LOGARITHMIC" => "Logarithmic", "INVERSE" => "Inverse", "QUADRATIC" => "Quadratic", "CUBIC" => "Cubic",
        "COMPOUND" => "Compound", "POWER" => "Power", "S" => "S", "GROWTH" => "Growth", "EXPONENTIAL" => "Exponential", _ => "Logistic",
    };

    private static string CanonModel(string t) => t switch
    {
        "LIN" or "LINEAR" => "LINEAR", "LOG" or "LOGARITHMIC" => "LOGARITHMIC", "INV" or "INVERSE" => "INVERSE",
        "QUA" or "QUADRATIC" => "QUADRATIC", "CUB" or "CUBIC" => "CUBIC", "COM" or "COMPOUND" => "COMPOUND", "POW" or "POWER" => "POWER",
        "S" => "S", "GRO" or "GROWTH" => "GROWTH", "EXP" or "EXPONENTIAL" => "EXPONENTIAL", "LGS" or "LGSTIC" or "LOGISTIC" => "LGSTIC",
        "ALL" => "ALL", _ => throw new SyntaxException($"CURVEFIT: model {t} is not known."),
    };

    private static void CurveFit(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var spec = c.Sub("VARIABLES")?.Tokens ?? c.VariablesSpec();
        var (deps, indep, _) = VarList.SplitAt(ds, spec, "WITH");
        if (deps.Count == 0) throw new SyntaxException("CURVEFIT: no dependent variable is specified.");
        RequireNumeric(deps.Concat(indep), "CURVEFIT");
        if (indep.Count > 1) throw new SyntaxException("CURVEFIT: only one independent variable is allowed after WITH.");
        var models = (c.Sub("MODEL")?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => CanonModel(t.Text.ToUpperInvariant())).ToList() ?? ["LINEAR"]);
        if (models.Contains("ALL")) models = [.. AllModels];
        models = models.Distinct().ToList();
        bool constant = c.Sub("NOCONSTANT") == null && c.Sub("CONSTANT")?.Has("NO") != true;
        double upper = c.Sub("UPPERBOUND")?.Tokens.FirstOrDefault().Number ?? double.NaN;
        if (models.Contains("LGSTIC") && double.IsNaN(upper)) throw new SyntaxException("CURVEFIT: the logistic model needs /UPPERBOUND=value (larger than every y).");
        bool printAnova = Keywords(c, "PRINT").Contains("ANOVA");
        bool plotFit = c.Sub("PLOT") == null || c.Sub("PLOT")!.Has("FIT") || c.Sub("PLOT")!.Has("DEFAULT");
        if (c.HasSub("SAVE")) p.Warn("CURVEFIT: /SAVE is not supported yet.");
        if (c.HasSub("CIN") || c.HasSub("ID")) p.Warn("CURVEFIT: /CIN and /ID are not supported yet.");

        {
            var t = p.Add(new PivotTable("Model Description"));
            t.Headers("");
            t.AddRow("Model Name", "MOD_1");
            t.AddRow("Dependent Variable", string.Join("\n", deps.Select(d => d.DisplayName)));
            t.AddRow("Equation", string.Join("\n", models.Select((m, i) => $"{i + 1}  {ModelName(m)}{(m == "LGSTIC" ? $"(a)" : "")}")));
            t.AddRow("Independent Variable", indep.Count > 0 ? indep[0].DisplayName : "Case sequence");
            t.AddRow("Constant", constant ? "Included" : "Not Included");
            if (models.Contains("LGSTIC")) t.Footnotes.Add($"a. The model requires all non-missing values to be positive. The upper bound is {upper}.");
        }

        foreach (var dep in deps)
        {
            var rows = s.Groups().SelectMany(g => g.Rows).Where(r => !s.IsMissing(dep, r) && (indep.Count == 0 || !s.IsMissing(indep[0], r))).ToList();
            var y = rows.Select(r => Num(s, dep, r)).ToArray();
            var x = indep.Count == 0 ? rows.Select(r => (double)(r + 1)).ToArray() : rows.Select(r => Num(s, indep[0], r)).ToArray();
            var w = rows.Select(s.Weight).ToArray();
            var t = p.Add(new PivotTable("Model Summary and Parameter Estimates"));
            t.CornerLabels.Add("Equation");
            t.HeaderRow(new HeaderCell("Model Summary", 5), new HeaderCell("Parameter Estimates", 4));
            t.Headers("R Square", "F", "df1", "df2", "Sig.", "Constant", "b1", "b2", "b3");
            t.Footnotes.Add($"Dependent Variable: {dep.DisplayName}");
            t.Footnotes.Add($"The independent variable is {(indep.Count > 0 ? indep[0].DisplayName : "Case sequence")}.");
            var series = new List<XYSeries> { new("Observed", x, y, XYStyle.Points) };
            foreach (var m in models)
            {
                var fit = FitModel(m, x, y, w, constant, upper, out string? problem);
                if (fit == null) { t.AddRow(ModelName(m), Cell.Of(problem ?? "."), "", "", "", "", "", "", "", ""); continue; }
                var (b, ols) = fit.Value;
                double pf = ols.F >= 0 && ols.DfRes > 0 ? ols.PF : double.NaN;
                var cells = new List<Cell> { Cell.Num(ols.RSquare, 3), Cell.Num(ols.F, 3), Cell.Count(ols.DfReg), Cell.Count(ols.DfRes), Cell.Sig(pf) };
                cells.Add(constant || m is "COMPOUND" or "POWER" or "EXPONENTIAL" or "LGSTIC" ? Cell.Num(b[0], 3) : Cell.Empty);
                for (int k = 1; k <= 3; k++) cells.Add(k < b.Length ? Cell.Num(b[k], 3) : Cell.Empty);
                t.AddRow(ModelName(m), cells.ToArray());
                if (printAnova)
                {
                    var a = p.Add(new PivotTable($"ANOVA — {ModelName(m)}"));
                    a.Headers("Sum of Squares", "df", "Mean Square", "F", "Sig.");
                    a.AddRow("Regression", Cell.Num(ols.SsReg, 3), Cell.Count(ols.DfReg), Cell.Num(ols.SsReg / ols.DfReg, 3), Cell.Num(ols.F, 3), Cell.Sig(pf));
                    a.AddRow("Residual", Cell.Num(ols.SsRes, 3), Cell.Count(ols.DfRes), Cell.Num(ols.MsRes, 3), Cell.Empty, Cell.Empty);
                    a.AddRow("Total", Cell.Num(ols.SsTotal, 3), Cell.Count(ols.DfReg + ols.DfRes), Cell.Empty, Cell.Empty, Cell.Empty);
                    if (m is not ("LINEAR" or "QUADRATIC" or "CUBIC" or "LOGARITHMIC" or "INVERSE")) a.Footnotes.Add("The model is fitted to the natural logarithm of the dependent variable.");
                }
                double lo = x.Min(), hi = x.Max();
                var gx = Enumerable.Range(0, 101).Select(i => lo + (hi - lo) * i / 100).Where(v => m is not ("LOGARITHMIC" or "POWER") || v > 0).Where(v => m is not ("INVERSE" or "S") || v != 0).ToList();
                series.Add(new XYSeries(ModelName(m), gx, gx.Select(v => Predict(m, b, v, upper)).ToList()));
            }
            if (plotFit) p.Add(new ChartItem(dep.DisplayName, new XYChartSpec(series) { Title = dep.DisplayName, XLabel = indep.Count > 0 ? indep[0].DisplayName : "Sequence", YLabel = dep.DisplayName }));
        }
    }

    /// <summary>Fits one model by least squares on its linearized form. Returns the reported parameters and the fit.</summary>
    private static (double[] B, OlsFit Fit)? FitModel(string m, double[] x, double[] y, double[] w, bool constant, double upper, out string? problem)
    {
        problem = null;
        bool logY = m is "COMPOUND" or "POWER" or "S" or "GROWTH" or "EXPONENTIAL" or "LGSTIC";
        var idx = Enumerable.Range(0, x.Length).Where(i =>
            (!logY || y[i] > 0) && (m != "LGSTIC" || y[i] < upper) &&
            (m is not ("LOGARITHMIC" or "POWER") || x[i] > 0) && (m is not ("INVERSE" or "S") || x[i] != 0)).ToList();
        if (idx.Count < x.Length)
        {
            problem = m switch
            {
                "LOGARITHMIC" or "POWER" => "The independent variable has non-positive values. The model cannot be fitted.",
                "INVERSE" or "S" => "The independent variable has zero values. The model cannot be fitted.",
                "LGSTIC" => "The dependent variable has values outside (0, upper bound). The model cannot be fitted.",
                _ => "The dependent variable has non-positive values. The model cannot be fitted.",
            };
            return null;
        }
        double[] Xrow(double v) => m switch
        {
            "LINEAR" or "COMPOUND" or "GROWTH" or "EXPONENTIAL" or "LGSTIC" => [v],
            "LOGARITHMIC" or "POWER" => [M.Log(v)],
            "INVERSE" or "S" => [1 / v],
            "QUADRATIC" => [v, v * v],
            _ => [v, v * v, v * v * v],
        };
        double Ty(double v) => m switch
        {
            "LGSTIC" => M.Log(1 / v - 1 / upper),
            _ when logY => M.Log(v),
            _ => v,
        };
        // Models with a multiplicative constant always estimate ln(b0).
        bool icpt = constant || m is "COMPOUND" or "POWER" or "EXPONENTIAL" or "LGSTIC" or "GROWTH" or "S";
        var fit = OlsFit.Fit(idx.Select(i => Ty(y[i])).ToList(), idx.Select(i => Xrow(x[i])).ToList(), idx.Select(i => w[i]).ToList(), icpt);
        if (fit == null) { problem = "The model cannot be fitted (singular design)."; return null; }
        var raw = fit.B;
        double[] b = m switch
        {
            "COMPOUND" => [M.Exp(raw[0]), M.Exp(raw[1])],
            "POWER" or "EXPONENTIAL" => [M.Exp(raw[0]), raw[1]],
            "LGSTIC" => [M.Exp(raw[0]), M.Exp(raw[1])],
            _ when icpt => raw,
            _ => [0, .. raw],
        };
        return (b, fit);
    }

    private static double Predict(string m, double[] b, double x, double upper) => m switch
    {
        "LINEAR" => b[0] + b[1] * x,
        "LOGARITHMIC" => b[0] + b[1] * M.Log(x),
        "INVERSE" => b[0] + b[1] / x,
        "QUADRATIC" => b[0] + b[1] * x + b[2] * x * x,
        "CUBIC" => b[0] + b[1] * x + b[2] * x * x + b[3] * x * x * x,
        "COMPOUND" => b[0] * M.Pow(b[1], x),
        "POWER" => b[0] * M.Pow(x, b[1]),
        "S" => M.Exp(b[0] + b[1] / x),
        "GROWTH" => M.Exp(b[0] + b[1] * x),
        "EXPONENTIAL" => b[0] * M.Exp(b[1] * x),
        _ => 1 / (1 / upper + b[0] * M.Pow(b[1], x)),
    };

    // ---- KM -------------------------------------------------------------------------------------

    private sealed record KmRow(double Time, bool Event, double Weight, int Case);

    private sealed record KmCurve(List<(double Time, double S, double Se, double Events, double AtRisk, bool Event)> Steps, double Mean, double MeanSe, double Median, double MedianSe, double N, double Events);

    private static void Km(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var spec = c.Main.Tokens;
        int by = spec.FindIndex(t => t.Is("BY"));
        var timeVar = ds.Find(spec.FirstOrDefault().Text ?? "") ?? throw new SyntaxException("KM: the survival time variable does not exist.");
        var factor = by >= 0 ? ds.Find(spec.ElementAtOrDefault(by + 1).Text ?? "") ?? throw new SyntaxException("KM: the factor variable does not exist.") : null;
        var statusSub = c.Sub("STATUS") ?? throw new SyntaxException("KM: /STATUS=variable(event values) is required.");
        var statusVar = ds.Find(statusSub.Tokens.FirstOrDefault().Text ?? "") ?? throw new SyntaxException("KM: the status variable does not exist.");
        var eventSpec = statusSub.Args(statusVar.Name) ?? throw new SyntaxException($"KM: give the event value(s) in parentheses, e.g. /STATUS={statusVar.Name}(1).");
        Func<double, bool> isEvent = EventTest(eventSpec);
        var strata = c.Sub("STRATA") is { } st ? VarList.Resolve(ds, st.Tokens) : [];
        if (strata.Count > 0) p.Warn("KM: /STRATA is not supported yet; the strata are pooled.");
        var print = Keywords(c, "PRINT");
        bool printTable = c.Sub("PRINT") == null || print.Contains("TABLE") || print.Contains("DEFAULT");
        bool printMean = c.Sub("PRINT") == null || print.Contains("MEAN") || print.Contains("DEFAULT");
        if (print.Contains("NONE")) printTable = printMean = false;
        var plots = Keywords(c, "PLOT");
        var tests = Keywords(c, "TEST");
        var compare = Keywords(c, "COMPARE");
        if (compare.Contains("PAIRWISE")) p.Warn("KM: pairwise comparisons (/COMPARE PAIRWISE) are not supported yet; the overall comparison is shown.");
        if (c.HasSub("SAVE")) p.Warn("KM: /SAVE is not supported yet.");
        var percentiles = c.Sub("PERCENTILES") is { } pc ? (pc.Tokens.Where(t => t.Kind == TokenKind.Number).Select(t => t.Number).DefaultIfEmpty(25).ToList() is var l && pc.Tokens.Count == 0 ? [25, 50, 75] : l) : null;

        var rows = s.Groups().SelectMany(g => g.Rows).Where(r => !s.IsMissing(timeVar, r) && !s.IsMissing(statusVar, r) && (factor == null || !s.IsMissing(factor, r))).ToList();
        var levels = factor == null ? [new Category(double.NaN, null, "Overall")] : Categories(s, factor, rows);
        var groups = levels.Select(lv => rows.Where(r => factor == null || Key(s, factor, r).Equals(KeyOf(lv)))
            .Select(r => new KmRow(Num(s, timeVar, r), isEvent(Num(s, statusVar, r)), s.Weight(r), r + 1)).ToList()).ToList();
        var curves = groups.Select(Estimate).ToList();

        {
            var t = p.Add(new PivotTable("Case Processing Summary"));
            if (factor != null) t.CornerLabels.Add(factor.DisplayName);
            t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell("Censored", 2));
            t.Headers("Total N", "N of Events", "N", "Percent");
            for (int i = 0; i < levels.Count; i++)
                if (factor != null) t.AddRow(levels[i].Label, Cell.Count(curves[i].N), Cell.Count(curves[i].Events), Cell.Count(curves[i].N - curves[i].Events), Pct(curves[i].N - curves[i].Events, curves[i].N));
            double tn = curves.Sum(k => k.N), te = curves.Sum(k => k.Events);
            t.AddRow("Overall", Cell.Count(tn), Cell.Count(te), Cell.Count(tn - te), Pct(tn - te, tn)).GroupStart = factor != null;
        }
        if (printTable)
        {
            var t = p.Add(new PivotTable("Survival Table") { RowLabelLevels = factor != null ? 2 : 1 });
            if (factor != null) t.CornerLabels.AddRange([factor.DisplayName, ""]);
            t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell("Cumulative Proportion Surviving at the Time", 2), new HeaderCell(""), new HeaderCell(""));
            t.Headers("Time", "Status", "Estimate", "Std. Error", "N of Cumulative Events", "N of Remaining Cases");
            for (int gi = 0; gi < groups.Count; gi++)
            {
                var data = groups[gi].OrderBy(r => r.Time).ThenByDescending(r => r.Event).ToList();
                double remaining = data.Sum(r => r.Weight), cumEvents = 0;
                double surv = 1, varSum = 0;
                for (int i = 0; i < data.Count; i++)
                {
                    var r = data[i];
                    bool lastOfTime = i + 1 == data.Count || data[i + 1].Time != r.Time || data[i + 1].Event != r.Event;
                    double atRisk = remaining;
                    remaining -= r.Weight;
                    Cell est = Cell.Empty, se = Cell.Empty;
                    if (r.Event)
                    {
                        cumEvents += r.Weight;
                        if (lastOfTime)
                        {
                            double d = data.Where(x => x.Event && x.Time == r.Time).Sum(x => x.Weight);
                            double nAt = data.Where(x => x.Time >= r.Time).Sum(x => x.Weight);
                            surv *= 1 - d / nAt;
                            if (nAt > d) varSum += d / (nAt * (nAt - d));
                            est = Cell.Num(surv, 3);
                            se = Cell.Num(surv * M.Sqrt(varSum), 3);
                        }
                    }
                    var row = t.AddRow(factor != null ? [i == 0 ? levels[gi].Label : "", (i + 1).ToString()] : [(i + 1).ToString()],
                        Cell.Num(r.Time, Dec(timeVar, 2)), r.Event ? Session.FormatValue(statusVar, StatusValue(s, statusVar, r.Case - 1)) : "Censored", est, se, Cell.Count(cumEvents), Cell.Count(remaining));
                    row.GroupStart = i == 0 && gi > 0;
                }
            }
        }
        if (printMean)
        {
            var t = p.Add(new PivotTable("Means and Medians for Survival Time"));
            if (factor != null) t.CornerLabels.Add(factor.DisplayName);
            t.HeaderRow(new HeaderCell("Mean(a)", 4), new HeaderCell("Median", 4));
            t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell("95% Confidence Interval", 2), new HeaderCell(""), new HeaderCell(""), new HeaderCell("95% Confidence Interval", 2));
            t.Headers("Estimate", "Std. Error", "Lower Bound", "Upper Bound", "Estimate", "Std. Error", "Lower Bound", "Upper Bound");
            var all = groups.Count > 1 ? Estimate(groups.SelectMany(g => g).ToList()) : null;
            void Row(string label, KmCurve k, bool groupStart)
            {
                Cell C(double v, int d = 3) => double.IsNaN(v) ? Cell.Of(".") : Cell.Num(v, d);
                t.AddRow(label, C(k.Mean), C(k.MeanSe), C(k.Mean - 1.96 * k.MeanSe), C(k.Mean + 1.96 * k.MeanSe),
                    C(k.Median), C(k.MedianSe), C(k.Median - 1.96 * k.MedianSe), C(k.Median + 1.96 * k.MedianSe)).GroupStart = groupStart;
            }
            for (int i = 0; i < curves.Count; i++) Row(factor != null ? levels[i].Label : "", curves[i], false);
            if (all != null) Row("Overall", all, true);
            t.Footnotes.Add("a. Estimation is limited to the largest survival time if it is censored.");
        }
        if (percentiles != null)
        {
            var t = p.Add(new PivotTable("Percentiles"));
            if (factor != null) t.CornerLabels.Add(factor.DisplayName);
            t.HeaderRow(percentiles.Select(q => new HeaderCell($"{q:0.##}.0%", 1)).ToArray());
            t.Headers(percentiles.Select(_ => "Estimate").ToArray());
            for (int i = 0; i < curves.Count; i++)
                t.AddRow(factor != null ? levels[i].Label : "", percentiles.Select(q => Quantile(curves[i], 1 - q / 100) is var v && !double.IsNaN(v) ? Cell.Num(v, 3) : Cell.Of(".")).ToArray());
        }
        if (factor != null && (tests.Count > 0 || compare.Count > 0))
        {
            var t = p.Add(new PivotTable("Overall Comparisons"));
            t.Headers("Chi-Square", "df", "Sig.");
            var which = tests.Count == 0 ? ["LOGRANK"] : tests.Intersect(["LOGRANK", "BRESLOW", "TARONE"]).ToList();
            foreach (var test in new[] { "LOGRANK", "BRESLOW", "TARONE" }.Where(which.Contains))
            {
                var (chi, df) = Compare(groups, test);
                t.AddRow(test switch { "LOGRANK" => "Log Rank (Mantel-Cox)", "BRESLOW" => "Breslow (Generalized Wilcoxon)", _ => "Tarone-Ware" },
                    Cell.Num(chi, 3), Cell.Count(df), Cell.Sig(df > 0 ? 1 - ChiSquared.CDF(df, chi) : double.NaN));
            }
            t.Footnotes.Add($"Test of equality of survival distributions for the different levels of {factor.DisplayName}.");
        }
        foreach (var pl in plots)
        {
            if (pl is not ("SURVIVAL" or "HAZARD" or "LOGSURV" or "OMS")) continue;
            string title = pl switch { "SURVIVAL" => "Survival Functions", "HAZARD" => "Hazard Function", "LOGSURV" => "Log Survival Function", _ => "One Minus Survival Functions" };
            var series = new List<XYSeries>();
            for (int i = 0; i < curves.Count; i++)
            {
                var steps = curves[i].Steps;
                var xs = new List<double> { 0 };
                var ys = new List<double> { Transform(pl, 1) };
                double sv = 1;
                var marks = new List<(double, double)>();
                foreach (var stp in steps)
                {
                    if (stp.Event) { sv = stp.S; xs.Add(stp.Time); ys.Add(Transform(pl, sv)); }
                    else marks.Add((stp.Time, Transform(pl, sv)));
                }
                double last = groups[i].Count > 0 ? groups[i].Max(r => r.Time) : 0;
                if (xs[^1] < last) { xs.Add(last); ys.Add(Transform(pl, sv)); }
                series.Add(new XYSeries(levels[i].Label, xs, ys, XYStyle.Step) { Marks = marks });
            }
            p.Add(new ChartItem(title, new XYChartSpec(series) { Title = title, XLabel = timeVar.DisplayName, YLabel = pl switch { "SURVIVAL" => "Cum Survival", "HAZARD" => "Cum Hazard", "LOGSURV" => "Log Survival", _ => "One Minus Cum Survival" } }));
        }
    }

    private static double StatusValue(Session s, Variable status, int row) => s.Dataset.GetNumeric(status)[row];

    private static double Transform(string plot, double sv) => plot switch
    {
        "HAZARD" => sv > 0 ? -M.Log(sv) : double.NaN,
        "LOGSURV" => sv > 0 ? M.Log(sv) : double.NaN,
        "OMS" => 1 - sv,
        _ => sv,
    };

    /// <summary>The event values of /STATUS=var(1) / (1,2) / (1 THRU 3) / (LO THRU 2).</summary>
    internal static Func<double, bool> EventTest(List<Token> spec)
    {
        var tests = new List<Func<double, bool>>();
        for (int i = 0; i < spec.Count; i++)
        {
            if (spec[i].IsPunct(",")) continue;
            if (i + 2 < spec.Count && spec[i + 1].Is("THRU"))
            {
                double lo = spec[i].Is("LO") || spec[i].Is("LOWEST") ? double.NegativeInfinity : spec[i].Number;
                double hi = spec[i + 2].Is("HI") || spec[i + 2].Is("HIGHEST") ? double.PositiveInfinity : spec[i + 2].Number;
                tests.Add(v => v >= lo && v <= hi);
                i += 2;
                continue;
            }
            if (spec[i].Kind != TokenKind.Number) throw new SyntaxException($"KM /STATUS: unexpected '{spec[i].Text}' in the event values.");
            double val = spec[i].Number;
            tests.Add(v => v == val);
        }
        if (tests.Count == 0) throw new SyntaxException("KM /STATUS: no event values are given.");
        return v => tests.Any(f => f(v));
    }

    private static KmCurve Estimate(List<KmRow> data)
    {
        var times = data.Select(r => r.Time).Distinct().OrderBy(t => t).ToList();
        var steps = new List<(double, double, double, double, double, bool)>();
        double sv = 1, varSum = 0, n = data.Sum(r => r.Weight), events = data.Where(r => r.Event).Sum(r => r.Weight);
        var eventSteps = new List<(double Time, double S, double D, double AtRisk)>();
        foreach (double t in times)
        {
            double atRisk = data.Where(r => r.Time >= t).Sum(r => r.Weight);
            double d = data.Where(r => r.Time == t && r.Event).Sum(r => r.Weight);
            double cens = data.Where(r => r.Time == t && !r.Event).Sum(r => r.Weight);
            if (d > 0)
            {
                sv *= 1 - d / atRisk;
                if (atRisk > d) varSum += d / (atRisk * (atRisk - d));
                steps.Add((t, sv, sv * M.Sqrt(varSum), d, atRisk, true));
                eventSteps.Add((t, sv, d, atRisk));
            }
            if (cens > 0) steps.Add((t, sv, double.NaN, 0, atRisk, false));
        }
        // Mean: area under the curve up to the largest time; its variance from the areas beyond each event time.
        double tMax = times.Count > 0 ? times[^1] : 0;
        var knots = new List<(double Time, double S)> { (0, 1) };
        knots.AddRange(eventSteps.Select(e => (e.Time, e.S)));
        double mean = 0;
        for (int i = 0; i < knots.Count; i++)
        {
            double end = i + 1 < knots.Count ? knots[i + 1].Time : tMax;
            mean += knots[i].S * (end - knots[i].Time);
        }
        double meanVar = 0;
        for (int i = 0; i < eventSteps.Count; i++)
        {
            double area = 0;
            for (int j = i + 1; j < knots.Count; j++)
            {
                double end = j + 1 < knots.Count ? knots[j + 1].Time : tMax;
                area += knots[j].S * (end - knots[j].Time);
            }
            var e = eventSteps[i];
            if (e.AtRisk > e.D) meanVar += area * area * e.D / (e.AtRisk * (e.AtRisk - e.D));
        }
        var curve = new KmCurve(steps.Select(x => (x.Item1, x.Item2, x.Item3, x.Item4, x.Item5, x.Item6)).ToList(), mean, M.Sqrt(meanVar), double.NaN, double.NaN, n, events);
        double median = Quantile(curve, 0.5);
        double medianSe = double.NaN;
        if (!double.IsNaN(median))
        {
            // SE(median) = SE(S(median)) / f, f estimated from where the curve crosses 0.55 and 0.45.
            var ev = curve.Steps.Where(x => x.Event).ToList();
            var atMed = ev.First(x => x.Time == median);
            double u = ev.Where(x => x.S >= 0.55).Select(x => x.Time).DefaultIfEmpty(0).Max();
            double lTime = ev.Where(x => x.S <= 0.45).Select(x => x.Time).DefaultIfEmpty(double.NaN).Min();
            if (!double.IsNaN(lTime) && lTime > u)
            {
                double su = u == 0 ? 1 : ev.First(x => x.Time == u).S, sl = ev.First(x => x.Time == lTime).S;
                double f = (su - sl) / (lTime - u);
                if (f > 0) medianSe = atMed.Se / f;
            }
        }
        return curve with { Median = median, MedianSe = medianSe };
    }

    /// <summary>Smallest event time at which the survival estimate falls to <paramref name="level"/> or below.</summary>
    private static double Quantile(KmCurve k, double level) =>
        k.Steps.Where(x => x.Event && x.S <= level + 1e-12).Select(x => x.Time).DefaultIfEmpty(double.NaN).First();

    /// <summary>Weighted log-rank family: U = Σ w(t)(observed − expected), χ² = U'V⁻U with g − 1 df.</summary>
    private static (double Chi, int Df) Compare(List<List<KmRow>> groups, string test)
    {
        int g = groups.Count;
        var times = groups.SelectMany(x => x).Where(r => r.Event).Select(r => r.Time).Distinct().OrderBy(t => t).ToList();
        var U = new double[g];
        var V = new double[g, g];
        foreach (double t in times)
        {
            var nk = groups.Select(gr => gr.Where(r => r.Time >= t).Sum(r => r.Weight)).ToArray();
            var dk = groups.Select(gr => gr.Where(r => r.Time == t && r.Event).Sum(r => r.Weight)).ToArray();
            double n = nk.Sum(), d = dk.Sum();
            if (n <= 0) continue;
            double wt = test switch { "BRESLOW" => n, "TARONE" => M.Sqrt(n), _ => 1 };
            for (int a = 0; a < g; a++)
            {
                U[a] += wt * (dk[a] - d * nk[a] / n);
                if (n <= 1) continue;
                for (int b = 0; b < g; b++)
                {
                    double v = d * (n - d) / (n - 1) * nk[a] / n * ((a == b ? 1 : 0) - nk[b] / n);
                    V[a, b] += wt * wt * v;
                }
            }
        }
        int k = g - 1;
        var Vm = Matrix<double>.Build.Dense(k, k, (a, b) => V[a, b]);
        var Uv = Vector<double>.Build.Dense(k, a => U[a]);
        double chi = Uv * Vm.PseudoInverse() * Uv;
        return (chi, Vm.Rank());
    }
}
