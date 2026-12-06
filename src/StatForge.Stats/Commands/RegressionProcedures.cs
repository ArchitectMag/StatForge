using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>REGRESSION (linear) and LOGISTIC REGRESSION (binary).</summary>
public static class RegressionProcedures
{
    public static void RegisterAll()
    {
        Session.Register("REGRESSION", "Regression", Regression);
        Session.Register("LOGISTIC REGRESSION", "Logistic Regression", Logistic);
    }

    // ---- REGRESSION -----------------------------------------------------------------------------

    private sealed record Block(string Method, List<Variable> Vars);
    private sealed record Model(List<Variable> Predictors, List<Variable> Entered, List<Variable> Removed, string Method, int BlockIndex);

    private static void Regression(Session s, Command c, OutputProcedure p)
    {
        var depSub = c.Sub("DEPENDENT") ?? throw new SyntaxException("REGRESSION: /DEPENDENT is required.");
        var deps = VarList.Resolve(s.Dataset, depSub.Tokens);
        if (deps.Count == 0) throw new SyntaxException("REGRESSION: no dependent variable.");
        var blocks = new List<Block>();
        foreach (var m in c.Subs("METHOD"))
        {
            if (m.Tokens.Count == 0) throw new SyntaxException("REGRESSION: /METHOD requires a method.");
            string method = m.Tokens[0].Text.ToUpperInvariant();
            if (method is not ("ENTER" or "STEPWISE" or "FORWARD" or "BACKWARD" or "REMOVE"))
                throw new SyntaxException($"REGRESSION: unknown method {method}.");
            blocks.Add(new Block(method, VarList.Resolve(s.Dataset, m.Tokens.Skip(1).ToList())));
        }
        if (blocks.Count == 0) throw new SyntaxException("REGRESSION: /METHOD is required.");
        var statSub = c.Sub("STATISTICS");
        var stats = statSub?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToHashSet()
                    ?? ["COEFF", "OUTS", "R", "ANOVA"];
        if (stats.Contains("DEFAULTS")) stats.UnionWith(["COEFF", "OUTS", "R", "ANOVA"]);
        double ci = statSub?.NumberArg("CI") ?? 95;
        bool showCi = stats.Contains("CI");
        bool collin = stats.Contains("COLLIN") || stats.Contains("TOL");
        bool change = stats.Contains("CHANGE");
        var crit = c.Sub("CRITERIA");
        double pin = crit?.NumberArg("PIN") ?? 0.05, pout = crit?.NumberArg("POUT") ?? 0.10;
        bool origin = c.HasSub("ORIGIN");
        bool durbin = c.Sub("RESIDUALS")?.Has("DURBIN") == true;
        bool residHist = c.Sub("RESIDUALS")?.Has("HISTOGRAM") == true;
        bool residNorm = c.Sub("RESIDUALS")?.Has("NORMPROB") == true;
        var scatter = c.Sub("SCATTERPLOT");
        var save = c.Sub("SAVE");
        bool descriptives = c.HasSub("DESCRIPTIVES");

        foreach (var dep in deps)
        {
            var all = blocks.SelectMany(b => b.Vars).Prepend(dep).Distinct().ToList();
            RequireNumeric(all, "REGRESSION");
            ForEachGroup(s, p, g =>
            {
                var rows = Listwise(s, g.Rows, all);
                double[] Y = rows.Select(r => Num(s, dep, r)).ToArray();
                double[] Wt = rows.Select(s.Weight).ToArray();
                OlsFit? FitWith(List<Variable> preds) =>
                    OlsFit.Fit(Y, rows.Select(r => preds.Select(v => Num(s, v, r)).ToArray()).ToList(), Wt, !origin);

                if (descriptives)
                {
                    var d = p.Add(new PivotTable("Descriptive Statistics"));
                    d.Headers("Mean", "Std. Deviation", "N");
                    foreach (var v in all)
                    {
                        var m = new Moments();
                        foreach (int r in rows) m.Add(Num(s, v, r), s.Weight(r));
                        d.AddRow(v.DisplayName, Cell.Num(m.Mean, Dec(v, 2)), Cell.Num(m.StdDev, Dec(v, 3)), Cell.Count(m.W));
                    }
                }

                // Build the sequence of models.
                var models = new List<Model>();
                var current = new List<Variable>();
                for (int bi = 0; bi < blocks.Count; bi++)
                {
                    var b = blocks[bi];
                    switch (b.Method)
                    {
                        case "ENTER":
                        {
                            var add = b.Vars.Where(v => !current.Contains(v)).ToList();
                            current = current.Concat(add).ToList();
                            models.Add(new Model(current.ToList(), add, [], "Enter", bi));
                            break;
                        }
                        case "REMOVE":
                        {
                            var rem = b.Vars.Where(current.Contains).ToList();
                            current = current.Except(rem).ToList();
                            models.Add(new Model(current.ToList(), [], rem, "Remove", bi));
                            break;
                        }
                        case "BACKWARD":
                        {
                            current = current.Concat(b.Vars.Where(v => !current.Contains(v))).ToList();
                            models.Add(new Model(current.ToList(), b.Vars.ToList(), [], "Enter", bi));
                            while (true)
                            {
                                var fit = FitWith(current);
                                if (fit == null) break;
                                int off = fit.Intercept ? 1 : 0;
                                var cand = current.Select((v, i) => (v, P: fit.P[i + off])).Where(x => b.Vars.Contains(x.v)).OrderByDescending(x => x.P).FirstOrDefault();
                                if (cand.v == null || cand.P < pout) break;
                                current = current.Where(v => v != cand.v).ToList();
                                models.Add(new Model(current.ToList(), [], [cand.v], $"Backward (criterion: Probability of F-to-remove >= {pout:.000}).", bi));
                            }
                            break;
                        }
                        default: // STEPWISE / FORWARD
                        {
                            bool stepwise = b.Method == "STEPWISE";
                            var pool = b.Vars.Count == 0 ? all.Skip(1).ToList() : b.Vars;
                            for (int guard = 0; guard < 100; guard++)
                            {
                                var outside = pool.Where(v => !current.Contains(v)).ToList();
                                var best = outside.Select(v =>
                                {
                                    var f = FitWith(current.Append(v).ToList());
                                    return (v, P: f == null ? 1.0 : f.P[^1], Tol: f?.Tolerance[^1] ?? 0);
                                }).Where(x => x.Tol > 0.0001).OrderBy(x => x.P).FirstOrDefault();
                                if (best.v == null || best.P > pin) break;
                                current = current.Append(best.v).ToList();
                                string label = stepwise
                                    ? $"Stepwise (Criteria: Probability-of-F-to-enter <= {pin:.050}, Probability-of-F-to-remove >= {pout:.100})."
                                    : $"Forward (Criterion: Probability-of-F-to-enter <= {pin:.050})";
                                models.Add(new Model(current.ToList(), [best.v], [], label, bi));
                                if (!stepwise) continue;
                                var fit = FitWith(current);
                                if (fit == null) break;
                                int off = fit.Intercept ? 1 : 0;
                                var worst = current.Select((v, i) => (v, P: fit.P[i + off])).Where(x => pool.Contains(x.v)).OrderByDescending(x => x.P).First();
                                if (worst.P >= pout)
                                {
                                    current = current.Where(v => v != worst.v).ToList();
                                    models.Add(new Model(current.ToList(), [], [worst.v], label, bi));
                                }
                            }
                            break;
                        }
                    }
                }
                if (models.Count == 0) { p.Warn("No variables were entered into the equation."); return; }

                var fits = models.Select(m => m.Predictors.Count == 0 ? null : FitWith(m.Predictors)).ToList();
                string predictorsNote(Model m) => "Predictors: " + (origin ? "" : "(Constant), ") + string.Join(", ", m.Predictors.AsEnumerable().Reverse().Select(v => v.DisplayName));

                // Variables Entered/Removed
                var ver = p.Add(new PivotTable("Variables Entered/Removed"));
                ver.CornerLabels.Add("Model");
                ver.Headers("Variables Entered", "Variables Removed", "Method");
                for (int i = 0; i < models.Count; i++)
                {
                    var m = models[i];
                    ver.AddRow((i + 1).ToString(), Cell.Of(m.Entered.Count > 0 ? string.Join(", ", m.Entered.AsEnumerable().Reverse().Select(v => v.DisplayName)) : "."),
                        Cell.Of(m.Removed.Count > 0 ? string.Join(", ", m.Removed.Select(v => v.DisplayName)) : "."), Cell.Of(m.Method));
                }
                ver.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}");
                if (blocks.All(b => b.Method == "ENTER")) ver.Footnotes.Add("b. All requested variables entered.");

                // Model Summary
                if (stats.Contains("R"))
                {
                    var ms = p.Add(new PivotTable("Model Summary"));
                    ms.CornerLabels.Add("Model");
                    var leaf = new List<string> { "R", "R Square", "Adjusted R Square", "Std. Error of the Estimate" };
                    if (change)
                    {
                        ms.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell("Change Statistics", 5));
                        leaf.AddRange(["R Square Change", "F Change", "df1", "df2", "Sig. F Change"]);
                    }
                    if (durbin) { if (change) ms.ColumnHeaders[0].Add(new HeaderCell("")); leaf.Add("Durbin-Watson"); }
                    ms.Headers(leaf.ToArray());
                    double prevR2 = 0;
                    int prevK = 0;
                    for (int i = 0; i < models.Count; i++)
                    {
                        var f = fits[i];
                        if (f == null) continue;
                        var cells = new List<Cell> { Cell.Num(f.R, 3).WithMarker(((char)('a' + i)).ToString()), Cell.Num(f.RSquare, 3), Cell.Num(f.AdjRSquare, 3), Cell.Num(f.See, Dec(dep, 4)) };
                        if (change)
                        {
                            double dR2 = f.RSquare - prevR2;
                            int df1 = M.Abs(f.K - prevK);
                            double fch = dR2 / df1 / ((1 - f.RSquare) / f.DfRes);
                            if (df1 == 0) fch = double.NaN;
                            cells.AddRange([Cell.Num(dR2, 3), Cell.Num(M.Abs(fch), 3), Cell.Count(df1), Cell.Count(f.DfRes), Cell.Sig(df1 > 0 ? 1 - FisherSnedecor.CDF(df1, f.DfRes, M.Abs(fch)) : double.NaN)]);
                        }
                        if (durbin) cells.Add(i == models.Count - 1 ? Cell.Num(DurbinWatson(f.Residuals), 3) : Cell.Empty);
                        ms.AddRow((i + 1).ToString(), cells.ToArray());
                        prevR2 = f.RSquare;
                        prevK = f.K;
                    }
                    for (int i = 0; i < models.Count; i++) ms.Footnotes.Add($"{(char)('a' + i)}. {predictorsNote(models[i])}");
                    if (durbin) ms.Footnotes.Add($"{(char)('a' + models.Count)}. Dependent Variable: {dep.DisplayName}");
                }

                // ANOVA
                if (stats.Contains("ANOVA"))
                {
                    var an = p.Add(new PivotTable("ANOVA") { RowLabelLevels = 2 });
                    an.CornerLabels.AddRange(["Model", ""]);
                    an.Headers("Sum of Squares", "df", "Mean Square", "F", "Sig.");
                    for (int i = 0; i < models.Count; i++)
                    {
                        var f = fits[i];
                        if (f == null) continue;
                        an.AddRow([(i + 1).ToString(), "Regression"], Cell.Num(f.SsReg, 3), Cell.Count(f.DfReg), Cell.Num(f.SsReg / f.DfReg, 3), Cell.Num(f.F, 3), Cell.Sig(f.PF).WithMarker(((char)('b' + i)).ToString())).GroupStart = true;
                        an.AddRow(["", "Residual"], Cell.Num(f.SsRes, 3), Cell.Count(f.DfRes), Cell.Num(f.MsRes, 3), Cell.Empty, Cell.Empty);
                        an.AddRow(["", "Total"], Cell.Num(f.SsTotal, 3), Cell.Count(f.DfReg + f.DfRes), Cell.Empty, Cell.Empty, Cell.Empty);
                    }
                    an.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}");
                    for (int i = 0; i < models.Count; i++) an.Footnotes.Add($"{(char)('b' + i)}. {predictorsNote(models[i])}");
                }

                // Coefficients
                if (stats.Contains("COEFF"))
                {
                    var co = p.Add(new PivotTable("Coefficients") { RowLabelLevels = 2 });
                    co.CornerLabels.AddRange(["Model", ""]);
                    var top = new List<HeaderCell> { new("Unstandardized Coefficients", 2), new("Standardized Coefficients"), new(""), new("") };
                    var leaf = new List<string> { "B", "Std. Error", "Beta", "t", "Sig." };
                    if (showCi) { top.Add(new($"{ci:0.0}% Confidence Interval for B", 2)); leaf.AddRange(["Lower Bound", "Upper Bound"]); }
                    if (collin) { top.Add(new("Collinearity Statistics", 2)); leaf.AddRange(["Tolerance", "VIF"]); }
                    co.HeaderRow(top.ToArray());
                    co.Headers(leaf.ToArray());
                    for (int i = 0; i < models.Count; i++)
                    {
                        var f = fits[i];
                        if (f == null) continue;
                        var m = models[i];
                        double tc = StudentT.InvCDF(0, 1, f.DfRes, 1 - (1 - ci / 100) / 2);
                        var names = (origin ? new List<string>() : ["(Constant)"]).Concat(m.Predictors.Select(v => v.DisplayName)).ToList();
                        for (int j = 0; j < names.Count; j++)
                        {
                            bool isConst = !origin && j == 0;
                            int pj = origin ? j : j - 1;
                            var cells = new List<Cell>
                            {
                                Cell.Num(f.B[j], 3), Cell.Num(f.Se[j], 3), isConst ? Cell.Empty : Cell.Num(f.Beta[pj], 3), Cell.Num(f.T[j], 3), Cell.Sig(f.P[j]),
                            };
                            if (showCi) cells.AddRange([Cell.Num(f.B[j] - tc * f.Se[j], 3), Cell.Num(f.B[j] + tc * f.Se[j], 3)]);
                            if (collin) cells.AddRange(isConst ? [Cell.Empty, Cell.Empty] : [Cell.Num(f.Tolerance[pj], 3), Cell.Num(1 / f.Tolerance[pj], 3)]);
                            co.AddRow([j == 0 ? (i + 1).ToString() : "", names[j]], cells.ToArray()).GroupStart = j == 0;
                        }
                    }
                    co.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}");
                }

                // Excluded Variables (when some candidates are not in the final model).
                if (stats.Contains("OUTS"))
                {
                    var candidates = blocks.SelectMany(b => b.Vars).Distinct().ToList();
                    var ex = new PivotTable("Excluded Variables") { RowLabelLevels = 2 };
                    ex.CornerLabels.AddRange(["Model", ""]);
                    ex.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell("Collinearity Statistics"));
                    ex.Headers("Beta In", "t", "Sig.", "Partial Correlation", "Tolerance");
                    for (int i = 0; i < models.Count; i++)
                    {
                        var outside = candidates.Where(v => !models[i].Predictors.Contains(v)).ToList();
                        bool first = true;
                        foreach (var v in outside)
                        {
                            var f = FitWith(models[i].Predictors.Append(v).ToList());
                            if (f == null) continue;
                            double t = f.T[^1];
                            ex.AddRow([first ? (i + 1).ToString() : "", v.DisplayName], Cell.Num(f.Beta[^1], 3), Cell.Num(t, 3), Cell.Sig(f.P[^1]),
                                Cell.Num(t / M.Sqrt(t * t + f.DfRes), 3), Cell.Num(f.Tolerance[^1], 3)).GroupStart = first;
                            first = false;
                        }
                    }
                    if (ex.Rows.Count > 0)
                    {
                        ex.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}");
                        p.Add(ex);
                    }
                }

                // Residual statistics and plots for the final model.
                var final = fits[^1];
                if (final == null) return;
                double[] zres = final.Residuals.Select(e => e / final.See).ToArray();
                var pm = new Moments(); for (int i = 0; i < final.Fitted.Length; i++) pm.Add(final.Fitted[i], Wt[i]);
                double[] zpred = final.Fitted.Select(v => (v - pm.Mean) / pm.StdDev).ToArray();
                if (residHist || residNorm || scatter != null || c.HasSub("RESIDUALS"))
                {
                    var rs = p.Add(new PivotTable("Residuals Statistics"));
                    rs.Headers("Minimum", "Maximum", "Mean", "Std. Deviation", "N");
                    void Row(string label, double[] v)
                    {
                        var m = new Moments(); for (int i = 0; i < v.Length; i++) m.Add(v[i], Wt[i]);
                        rs.AddRow(label, Cell.Num(m.Min, 4), Cell.Num(m.Max, 4), Cell.Num(m.Mean, 4), Cell.Num(m.StdDev, 4), Cell.Count(m.W));
                    }
                    Row("Predicted Value", final.Fitted);
                    Row("Residual", final.Residuals);
                    Row("Std. Predicted Value", zpred);
                    Row("Std. Residual", zres);
                    rs.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}");
                }
                if (residHist)
                {
                    var tmp = new Moments(zres);
                    var edges = Enumerable.Range(0, 13).Select(i => -3.0 + i * 0.5).ToList();
                    var counts = new double[12];
                    for (int i = 0; i < zres.Length; i++) counts[M.Clamp((int)M.Floor((zres[i] + 3) / 0.5), 0, 11)] += Wt[i];
                    p.Add(new ChartItem("Histogram", new HistogramSpec(edges, counts)
                    { Title = $"Dependent Variable: {dep.DisplayName}", XLabel = "Regression Standardized Residual", YLabel = "Frequency", ShowNormalCurve = true, Mean = tmp.Mean, StdDev = tmp.StdDev, N = (int)tmp.W }));
                }
                if (residNorm)
                {
                    var order = Enumerable.Range(0, zres.Length).OrderBy(i => zres[i]).ToArray();
                    double W = Wt.Sum(), cum = 0;
                    var obs = new List<double>(); var exp = new List<double>();
                    foreach (int i in order)
                    {
                        cum += Wt[i];
                        obs.Add(cum / W);
                        exp.Add(Normal.CDF(0, 1, zres[i]));
                    }
                    p.Add(new ChartItem("Normal P-P Plot", new ScatterSpec(obs, exp)
                    { Title = $"Normal P-P Plot of Regression Standardized Residual", XLabel = "Observed Cum Prob", YLabel = "Expected Cum Prob", FitLine = (0, 1) }));
                }
                if (scatter != null)
                    p.Add(new ChartItem("Scatterplot", new ScatterSpec(zpred, zres)
                    { Title = $"Dependent Variable: {dep.DisplayName}", XLabel = "Regression Standardized Predicted Value", YLabel = "Regression Standardized Residual" }));

                if (save != null) SaveRegression(s, rows, final, zpred, zres, save);
            });
        }
    }

    private static double DurbinWatson(double[] e)
    {
        double num = 0, den = e[0] * e[0];
        for (int i = 1; i < e.Length; i++) { num += (e[i] - e[i - 1]) * (e[i] - e[i - 1]); den += e[i] * e[i]; }
        return num / den;
    }

    private static void SaveRegression(Session s, List<int> rows, OlsFit f, double[] zpred, double[] zres, Subcommand save)
    {
        s.Editor.Transform("Save regression values", () =>
        {
            var ds = s.Dataset;
            void Add(string prefix, string label, Func<int, double> value)
            {
                int k = 1;
                while (ds.Find($"{prefix}_{k}") != null) k++;
                var v = ds.AddVariable($"{prefix}_{k}");
                v.Label = label;
                v.Decimals = 5;
                v.Width = 11;
                v.Measure = MeasureLevel.Scale;
                var col = new NumericColumn(ds.CaseCount);
                for (int i = 0; i < rows.Count; i++) col[rows[i]] = value(i);
                ds.ReplaceColumn(v, col);
            }
            if (save.Has("PRED")) Add("PRE", "Unstandardized Predicted Value", i => f.Fitted[i]);
            if (save.Has("ZPRED")) Add("ZPR", "Standardized Predicted Value", i => zpred[i]);
            if (save.Has("RESID")) Add("RES", "Unstandardized Residual", i => f.Residuals[i]);
            if (save.Has("ZRESID")) Add("ZRE", "Standardized Residual", i => zres[i]);
            if (save.Has("COOK"))
            {
                int p = f.K + (f.Intercept ? 1 : 0);
                Add("COO", "Cook's Distance", i => f.Residuals[i] * f.Residuals[i] / (p * f.MsRes) * f.Leverage[i] / M.Pow(1 - f.Leverage[i], 2));
            }
        });
    }

    // ---- LOGISTIC REGRESSION --------------------------------------------------------------------

    private sealed record Term(string Name, Variable Var, List<Category>? Codes, int RefIndex)
    {
        public int Columns => Codes == null ? 1 : Codes.Count - 1;
    }

    private static void Logistic(Session s, Command c, OutputProcedure p)
    {
        var spec = c.VariablesSpec();
        int pos = 0;
        var depList = VarList.Resolve(s.Dataset, spec, ref pos);
        if (depList.Count == 0) throw new SyntaxException("LOGISTIC REGRESSION: no dependent variable.");
        var dep = depList[0];
        var predictors = new List<Variable>();
        if (pos < spec.Count && spec[pos].Is("WITH")) { pos++; predictors.AddRange(VarList.Resolve(s.Dataset, spec, ref pos)); }
        foreach (var m in c.Subs("METHOD"))
        {
            if (m.Tokens.Count > 0 && !m.Tokens[0].Is("ENTER")) throw new SyntaxException("LOGISTIC REGRESSION: only /METHOD=ENTER is supported in this version.");
            predictors.AddRange(VarList.Resolve(s.Dataset, m.Tokens.Skip(1).ToList()).Where(v => !predictors.Contains(v)));
        }
        if (predictors.Count == 0) throw new SyntaxException("LOGISTIC REGRESSION: no covariates specified.");
        var categorical = c.Sub("CATEGORICAL") is { } cs ? VarList.Resolve(s.Dataset, cs.Tokens) : [];
        var refFirst = c.Subs("CONTRAST").Any(x => x.Tokens.Any(t => t.Is("Indicator")) && x.Tokens.Any(t => t.Kind == TokenKind.Number && t.Number == 1));
        double ciLevel = c.Sub("PRINT")?.NumberArg("CI") ?? double.NaN;
        bool goodfit = c.Sub("PRINT")?.Has("GOODFIT") == true;
        var crit = c.Sub("CRITERIA");
        int maxIter = (int)(crit?.NumberArg("ITERATE") ?? 20);
        double cut = crit?.NumberArg("CUT") ?? 0.5;
        RequireNumeric(predictors.Where(v => !categorical.Contains(v)), "LOGISTIC REGRESSION");

        ForEachGroup(s, p, g =>
        {
            var all = predictors.Prepend(dep).ToList();
            var rows = Listwise(s, g.Rows, all);
            var depCats = Categories(s, dep, rows);
            double total = SumW(s, g.Rows), included = rows.Sum(s.Weight);
            var cps = p.Add(new PivotTable("Case Processing Summary") { RowLabelLevels = 2 });
            cps.CornerLabels.AddRange(["Unweighted Cases(a)", ""]);
            cps.Headers("N", "Percent");
            cps.AddRow(["Selected Cases", "Included in Analysis"], Cell.Count(included), Cell.Pct(100 * included / total));
            cps.AddRow(["", "Missing Cases"], Cell.Count(total - included), Cell.Pct(100 * (total - included) / total));
            cps.AddRow(["", "Total"], Cell.Count(total), Cell.Pct(100));
            cps.AddRow(["Unselected Cases", ""], Cell.Count(0), Cell.Pct(0)).GroupStart = true;
            cps.AddRow(["Total", ""], Cell.Count(total), Cell.Pct(100)).GroupStart = true;
            cps.Footnotes.Add("a. If weight is in effect, see classification table for the total number of cases.");
            if (depCats.Count != 2) throw new SyntaxException($"LOGISTIC REGRESSION: the dependent variable {dep.Name} must have exactly two values (it has {depCats.Count}).");

            var enc = p.Add(new PivotTable("Dependent Variable Encoding"));
            enc.CornerLabels.Add("Original Value");
            enc.Headers("Internal Value");
            enc.AddRow(depCats[0].Label, Cell.Count(0));
            enc.AddRow(depCats[1].Label, Cell.Count(1));

            // Design: indicator coding, last category as reference (SPSS default) unless (Indicator(1)).
            var terms = predictors.Select(v =>
            {
                if (!categorical.Contains(v)) return new Term(v.DisplayName, v, null, -1);
                var cats = Categories(s, v, rows);
                return new Term(v.DisplayName, v, cats, refFirst ? 0 : cats.Count - 1);
            }).ToList();
            if (terms.Any(t => t.Codes != null))
            {
                var cc = p.Add(new PivotTable("Categorical Variables Codings") { RowLabelLevels = 2 });
                int maxCols = terms.Where(t => t.Codes != null).Max(t => t.Columns);
                cc.HeaderRow(new HeaderCell(""), new HeaderCell("Parameter coding", maxCols));
                cc.Headers(new[] { "Frequency" }.Concat(Enumerable.Range(1, maxCols).Select(i => $"({i})")).ToArray());
                foreach (var t in terms.Where(t => t.Codes != null))
                {
                    bool first = true;
                    for (int ci = 0; ci < t.Codes!.Count; ci++)
                    {
                        var cat = t.Codes[ci];
                        double freq = rows.Where(r => Key(s, t.Var, r).Equals(KeyOf(cat))).Sum(s.Weight);
                        var cells = new List<Cell> { Cell.Count(freq) };
                        int col = 0;
                        for (int k = 0; k < t.Codes.Count; k++)
                        {
                            if (k == t.RefIndex) continue;
                            cells.Add(Cell.Num(k == ci ? 1 : 0, 3));
                            col++;
                        }
                        while (cells.Count < maxCols + 1) cells.Add(Cell.Empty);
                        cc.AddRow([first ? t.Name : "", cat.Label], cells.ToArray()).GroupStart = first;
                        first = false;
                    }
                }
            }

            double[] Y = rows.Select(r => Key(s, dep, r).Equals(KeyOf(depCats[1])) ? 1.0 : 0.0).ToArray();
            double[] W = rows.Select(s.Weight).ToArray();
            double[] Design(int r, Term t)
            {
                if (t.Codes == null) return [Num(s, t.Var, r)];
                var key = Key(s, t.Var, r);
                return t.Codes.Select((cat, k) => (cat, k)).Where(x => x.k != t.RefIndex).Select(x => key.Equals(KeyOf(x.cat)) ? 1.0 : 0.0).ToArray();
            }
            var X = rows.Select(r => terms.SelectMany(t => Design(r, t)).ToArray()).ToList();
            var colNames = terms.SelectMany(t => t.Codes == null ? [t.Name] : Enumerable.Range(1, t.Columns).Select(i => $"{t.Name}({i})")).ToList();

            // Block 0: constant only.
            p.Add(new OutputTitle("Block 0: Beginning Block"));
            var f0 = LogitFit.Fit(Y, X.Select(_ => Array.Empty<double>()).ToList(), W, maxIter) ?? throw new SyntaxException("LOGISTIC REGRESSION: the constant-only model could not be estimated.");
            p.Add(ClassificationTable(Y, W, f0.Prob, cut, depCats, dep, "Step 0", constantOnly: true));
            var v0 = p.Add(new PivotTable("Variables in the Equation") { RowLabelLevels = 2 });
            v0.Headers("B", "S.E.", "Wald", "df", "Sig.", "Exp(B)");
            v0.AddRow(["Step 0", "Constant"], Cell.Num(f0.B[0], 3), Cell.Num(f0.Se[0], 3), Cell.Num(f0.Wald(0), 3), Cell.Count(1),
                Cell.Sig(1 - ChiSquared.CDF(1, f0.Wald(0))), Cell.Num(M.Exp(f0.B[0]), 3));
            var notIn = p.Add(new PivotTable("Variables not in the Equation") { RowLabelLevels = 3 });
            notIn.Headers("Score", "df", "Sig.");
            var empty = X.Select(_ => Array.Empty<double>()).ToList();
            int colStart = 0;
            bool firstNi = true;
            foreach (var t in terms)
            {
                int nc = t.Columns;
                var zc = X.Select(row => row.Skip(colStart).Take(nc).ToArray()).ToList();
                double score = LogitFit.ScoreTest(Y, empty, W, f0.Prob, zc);
                notIn.AddRow([firstNi ? "Step 0" : "", firstNi ? "Variables" : "", t.Name], Cell.Num(score, 3), Cell.Count(nc), Cell.Sig(1 - ChiSquared.CDF(nc, score)));
                firstNi = false;
                if (t.Codes != null)
                    for (int k = 0; k < nc; k++)
                    {
                        var zk = X.Select(row => new[] { row[colStart + k] }).ToList();
                        double sk = LogitFit.ScoreTest(Y, empty, W, f0.Prob, zk);
                        notIn.AddRow(["", "", $"{t.Name}({k + 1})"], Cell.Num(sk, 3), Cell.Count(1), Cell.Sig(1 - ChiSquared.CDF(1, sk)));
                    }
                colStart += nc;
            }
            double overall = LogitFit.ScoreTest(Y, empty, W, f0.Prob, X);
            notIn.AddRow(["", "Overall Statistics", ""], Cell.Num(overall, 3), Cell.Count(X[0].Length), Cell.Sig(1 - ChiSquared.CDF(X[0].Length, overall)));

            // Block 1.
            p.Add(new OutputTitle("Block 1: Method = Enter"));
            var f1 = LogitFit.Fit(Y, X, W, maxIter) ?? throw new SyntaxException("LOGISTIC REGRESSION: the model could not be estimated (singular information matrix).");
            double chi = f0.Minus2LL - f1.Minus2LL;
            int df = X[0].Length;
            double pchi = 1 - ChiSquared.CDF(df, chi);
            var om = p.Add(new PivotTable("Omnibus Tests of Model Coefficients") { RowLabelLevels = 2 });
            om.Headers("Chi-square", "df", "Sig.");
            om.AddRow(["Step 1", "Step"], Cell.Num(chi, 3), Cell.Count(df), Cell.Sig(pchi));
            om.AddRow(["", "Block"], Cell.Num(chi, 3), Cell.Count(df), Cell.Sig(pchi));
            om.AddRow(["", "Model"], Cell.Num(chi, 3), Cell.Count(df), Cell.Sig(pchi));

            double n = W.Sum();
            double coxSnell = 1 - M.Exp(-chi / n);
            double nagel = coxSnell / (1 - M.Exp(-f0.Minus2LL / n));
            var msum = p.Add(new PivotTable("Model Summary"));
            msum.CornerLabels.Add("Step");
            msum.Headers("-2 Log likelihood", "Cox & Snell R Square", "Nagelkerke R Square");
            msum.AddRow("1", Cell.Num(f1.Minus2LL, 3).WithMarker("a"), Cell.Num(coxSnell, 3), Cell.Num(nagel, 3));
            msum.Footnotes.Add(f1.Iterations < maxIter
                ? $"a. Estimation terminated at iteration number {f1.Iterations} because parameter estimates changed by less than .001."
                : $"a. Estimation terminated at iteration number {maxIter} because maximum iterations has been reached. Final solution cannot be found.");

            if (goodfit) HosmerLemeshow(p, Y, W, f1.Prob);
            p.Add(ClassificationTable(Y, W, f1.Prob, cut, depCats, dep, "Step 1", constantOnly: false));

            var vin = p.Add(new PivotTable("Variables in the Equation") { RowLabelLevels = 2 });
            var top = new List<HeaderCell> { new(""), new(""), new(""), new(""), new(""), new("") };
            var leaf = new List<string> { "B", "S.E.", "Wald", "df", "Sig.", "Exp(B)" };
            if (!double.IsNaN(ciLevel)) { top.Add(new($"{ciLevel:0.0}% C.I.for EXP(B)", 2)); leaf.AddRange(["Lower", "Upper"]); vin.HeaderRow(top.ToArray()); }
            vin.Headers(leaf.ToArray());
            double z = double.IsNaN(ciLevel) ? 0 : Normal.InvCDF(0, 1, 1 - (1 - ciLevel / 100) / 2);
            int ccol = 1;
            bool firstRow = true;
            Cell[] CoefCells(int j)
            {
                var cells = new List<Cell> { Cell.Num(f1.B[j], 3), Cell.Num(f1.Se[j], 3), Cell.Num(f1.Wald(j), 3), Cell.Count(1), Cell.Sig(1 - ChiSquared.CDF(1, f1.Wald(j))), Cell.Num(M.Exp(f1.B[j]), 3) };
                if (!double.IsNaN(ciLevel)) cells.AddRange([Cell.Num(M.Exp(f1.B[j] - z * f1.Se[j]), 3), Cell.Num(M.Exp(f1.B[j] + z * f1.Se[j]), 3)]);
                return cells.ToArray();
            }
            foreach (var t in terms)
            {
                if (t.Codes != null)
                {
                    // Overall Wald for the categorical term: b' V^-1 b.
                    var idx = Enumerable.Range(ccol, t.Columns).ToArray();
                    var bv = MathNet.Numerics.LinearAlgebra.Vector<double>.Build.DenseOfEnumerable(idx.Select(i => f1.B[i]));
                    var V = MathNet.Numerics.LinearAlgebra.Matrix<double>.Build.Dense(idx.Length, idx.Length, (a, b) => f1.Cov[idx[a], idx[b]]);
                    double wald = bv * (V.Inverse() * bv);
                    var cells = new List<Cell> { Cell.Empty, Cell.Empty, Cell.Num(wald, 3), Cell.Count(t.Columns), Cell.Sig(1 - ChiSquared.CDF(t.Columns, wald)), Cell.Empty };
                    if (!double.IsNaN(ciLevel)) cells.AddRange([Cell.Empty, Cell.Empty]);
                    vin.AddRow([firstRow ? "Step 1(a)" : "", t.Name], cells.ToArray());
                    firstRow = false;
                    for (int k = 0; k < t.Columns; k++) vin.AddRow(["", $"{t.Name}({k + 1})"], CoefCells(ccol + k));
                }
                else
                {
                    vin.AddRow([firstRow ? "Step 1(a)" : "", t.Name], CoefCells(ccol));
                    firstRow = false;
                }
                ccol += t.Columns;
            }
            vin.AddRow(["", "Constant"], CoefCells(0));
            vin.Footnotes.Add($"a. Variable(s) entered on step 1: {string.Join(", ", terms.Select(t => t.Name))}.");
        });
    }

    private static PivotTable ClassificationTable(double[] y, double[] w, double[] prob, double cut, List<Category> cats, Variable dep, string step, bool constantOnly)
    {
        var t = new PivotTable("Classification Table") { RowLabelLevels = 3 };
        t.CornerLabels.AddRange(["Observed", "", ""]);
        t.HeaderRow(new HeaderCell("Predicted", 3));
        t.HeaderRow(new HeaderCell(dep.DisplayName, 2), new HeaderCell(""));
        t.Headers(cats[0].Label, cats[1].Label, "Percentage Correct");
        var m = new double[2, 2];
        for (int i = 0; i < y.Length; i++) m[(int)y[i], prob[i] >= cut ? 1 : 0] += w[i];
        double c0 = 100 * m[0, 0] / (m[0, 0] + m[0, 1]), c1 = 100 * m[1, 1] / (m[1, 0] + m[1, 1]);
        double overall = 100 * (m[0, 0] + m[1, 1]) / w.Sum();
        t.AddRow([step, dep.DisplayName, cats[0].Label], Cell.Count(m[0, 0]), Cell.Count(m[0, 1]), Cell.Num(c0, 1));
        t.AddRow(["", "", cats[1].Label], Cell.Count(m[1, 0]), Cell.Count(m[1, 1]), Cell.Num(c1, 1));
        t.AddRow(["", "Overall Percentage", ""], Cell.Empty, Cell.Empty, Cell.Num(overall, 1));
        if (constantOnly) t.Footnotes.Add("a. Constant is included in the model.");
        t.Footnotes.Add($"{(constantOnly ? "b" : "a")}. The cut value is {Cell.FormatNumber(cut, 3, OutputSettings.Default)}");
        return t;
    }

    private static void HosmerLemeshow(OutputProcedure p, double[] y, double[] w, double[] prob)
    {
        // SPSS groups cases into (approximately) deciles of risk, keeping tied probabilities together.
        var order = Enumerable.Range(0, y.Length).OrderBy(i => prob[i]).ToArray();
        double n = w.Sum();
        var groups = new List<List<int>>();
        var cur = new List<int>();
        double cum = 0;
        int g = 1;
        for (int k = 0; k < order.Length; k++)
        {
            int i = order[k];
            cur.Add(i);
            cum += w[i];
            bool tieNext = k + 1 < order.Length && prob[order[k + 1]] == prob[i];
            if (!tieNext && cum >= n * g / 10.0 - 1e-9)
            {
                groups.Add(cur); cur = [];
                while (cum >= n * g / 10.0 - 1e-9 && g < 10) g++;
            }
        }
        if (cur.Count > 0) groups.Add(cur);
        double chi = 0;
        var table = new PivotTable("Contingency Table for Hosmer and Lemeshow Test") { RowLabelLevels = 2 };
        table.HeaderRow(new HeaderCell("y = 0", 2), new HeaderCell("y = 1", 2), new HeaderCell(""));
        table.Headers("Observed", "Expected", "Observed", "Expected", "Total");
        int gi = 1;
        foreach (var grp in groups)
        {
            double tot = grp.Sum(i => w[i]);
            double o1 = grp.Sum(i => w[i] * y[i]), e1 = grp.Sum(i => w[i] * prob[i]);
            double o0 = tot - o1, e0 = tot - e1;
            if (e1 > 0) chi += (o1 - e1) * (o1 - e1) / e1;
            if (e0 > 0) chi += (o0 - e0) * (o0 - e0) / e0;
            table.AddRow([gi == 1 ? "Step 1" : "", gi.ToString()], Cell.Count(o0), Cell.Num(e0, 3), Cell.Count(o1), Cell.Num(e1, 3), Cell.Count(tot));
            gi++;
        }
        int df = groups.Count - 2;
        var hl = p.Add(new PivotTable("Hosmer and Lemeshow Test"));
        hl.CornerLabels.Add("Step");
        hl.Headers("Chi-square", "df", "Sig.");
        hl.AddRow("1", Cell.Num(chi, 3), Cell.Count(df), Cell.Sig(df > 0 ? 1 - ChiSquared.CDF(df, chi) : double.NaN));
        p.Add(table);
    }
}
