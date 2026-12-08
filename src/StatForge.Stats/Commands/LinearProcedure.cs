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
/// LINEAR: automatic linear modeling. Main effects of continuous and categorical inputs, optional automatic data
/// preparation (trimming continuous inputs at three standard deviations), and model selection by forward stepwise
/// (AICc, F, adjusted R²) or best subsets.
/// </summary>
public static class LinearProcedure
{
    public static void RegisterAll() => Session.Register("LINEAR", "Automatic Linear Modeling", Run);

    /// <summary>An input and its design columns (dummy columns for a categorical input, last category redundant).</summary>
    private sealed record Effect(Variable V, bool Categorical, List<Category> Cats, double[][] Cols);

    private sealed record Fit(int[] Effects, LinearModel Model, double Sse, int P);

    /// <summary>Corrected Akaike information criterion as in SPSS LINEAR: n ln(SSE/n) + 2pn/(n − p − 1).</summary>
    public static double Aicc(double sse, double n, int p) => n * M.Log(sse / n) + (n - p - 1 > 0 ? 2.0 * p * n / (n - p - 1) : double.PositiveInfinity);

    public static double AdjR2(double sse, double sst, double n, int p) => 1 - sse / (n - p) / (sst / (n - 1));

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        const string proc = "LINEAR";
        var ds = s.Dataset;
        var fields = c.Sub("FIELDS") ?? throw new SyntaxException($"{proc}: the FIELDS subcommand with TARGET and INPUTS is required.");
        var tTok = KeyValues.Get(fields, "TARGET");
        if (tTok is not { Count: > 0 }) throw new SyntaxException($"{proc}: specify TARGET=variable on FIELDS.");
        var target = ds.Find(tTok[0].Text) ?? throw new SyntaxException($"{proc}: the target {tTok[0].Text} does not exist.");
        if (target.IsString) throw new SyntaxException($"{proc}: the target must be a continuous (numeric) field.");
        var inputs = KeyValues.Get(fields, "INPUTS") is { Count: > 0 } it ? VarList.Resolve(ds, it) : throw new SyntaxException($"{proc}: specify INPUTS=variables on FIELDS.");
        inputs.Remove(target);
        if (inputs.Count == 0) throw new SyntaxException($"{proc}: specify at least one input other than the target.");
        Variable? wv = KeyValues.Get(fields, "ANALYSIS_WEIGHT") is { Count: > 0 } wt ? ds.Find(wt[0].Text) ?? throw new SyntaxException($"{proc}: the weight {wt[0].Text} does not exist.") : null;

        var bo = c.Sub("BUILD_OPTIONS");
        string objective = KeyValues.Word(bo, "OBJECTIVE");
        if (objective is "BOOSTING" or "BAGGING" or "LARGE") p.Warn($"{proc}: OBJECTIVE={objective} (ensembles) is not supported; a standard model is built.");
        bool adp = KeyValues.Word(bo, "USE_AUTO_DATA_PREPARATION") != "FALSE";
        double level = KeyValues.Number(bo, "CONFIDENCE_LEVEL") ?? 95;
        string selection = KeyValues.Word(bo, "MODEL_SELECTION") is { Length: > 0 } sel ? sel : "FORWARDSTEPWISE";
        string fwCrit = KeyValues.Word(bo, "CRITERIA_FORWARD_STEPWISE") is { Length: > 0 } fc ? fc : "AICC";
        string bsCrit = KeyValues.Word(bo, "CRITERIA_BEST_SUBSETS") is { Length: > 0 } bc ? bc : "AICC";
        double pin = KeyValues.Number(bo, "PROBABILITY_ENTRY") ?? 0.05, pout = KeyValues.Number(bo, "PROBABILITY_REMOVAL") ?? 0.1;
        int maxEffects = (int)(KeyValues.Number(bo, "MAX_EFFECTS") ?? inputs.Count);
        int maxSteps = (int)(KeyValues.Number(bo, "MAX_STEPS") ?? 3 * inputs.Count);
        if (fwCrit == "ASE" || bsCrit == "ASE") { p.Warn($"{proc}: the ASE criterion needs an overfit prevention set, which is not supported; AICC is used."); fwCrit = fwCrit == "ASE" ? "AICC" : fwCrit; bsCrit = bsCrit == "ASE" ? "AICC" : bsCrit; }
        if (selection is not ("FORWARDSTEPWISE" or "BESTSUBSETS" or "NONE")) throw new SyntaxException($"{proc}: MODEL_SELECTION must be FORWARDSTEPWISE, BESTSUBSETS or NONE.");
        if (selection == "BESTSUBSETS" && inputs.Count > 20) { p.Warn($"{proc}: best subsets is limited to 20 inputs; forward stepwise is used."); selection = "FORWARDSTEPWISE"; fwCrit = bsCrit; }

        var all = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        var rows = all.Where(r => !s.IsMissing(target, r) && inputs.All(v => !s.IsMissing(v, r) && !(v.IsString && ds.GetString(v)[r].Trim().Length == 0))
            && (wv == null || (!s.IsMissing(wv, r) && Num(s, wv, r) > 0))).ToList();
        int n0 = rows.Count;
        var w = rows.Select(r => wv == null ? 1.0 : Num(s, wv, r)).ToArray();
        double N = w.Sum();
        var y = rows.Select(r => Num(s, target, r)).ToArray();
        if (n0 < 3) { p.Warn($"{proc}: there are too few valid cases."); return; }

        // Effects with automatic data preparation of continuous inputs.
        var effects = new List<Effect>();
        var trimmed = new List<string>();
        foreach (var v in inputs)
        {
            bool cat = v.IsString || v.Measure != MeasureLevel.Scale;
            if (cat)
            {
                var cats = Categories(s, v, rows);
                var cols = cats.Take(cats.Count - 1).Select(k => rows.Select(r => Equals(Key(s, v, r), KeyOf(k)) ? 1.0 : 0.0).ToArray()).ToArray();
                effects.Add(new Effect(v, true, cats, cols));
            }
            else
            {
                var x = rows.Select(r => Num(s, v, r)).ToArray();
                if (adp)
                {
                    double mean = x.Select((z, i) => w[i] * z).Sum() / N;
                    double sd = M.Sqrt(x.Select((z, i) => w[i] * (z - mean) * (z - mean)).Sum() / (N - 1));
                    int cnt = 0;
                    for (int i = 0; i < x.Length; i++)
                    {
                        double lo = mean - 3 * sd, hi = mean + 3 * sd;
                        if (x[i] < lo) { x[i] = lo; cnt++; } else if (x[i] > hi) { x[i] = hi; cnt++; }
                    }
                    if (cnt > 0) trimmed.Add($"{v.DisplayName} ({cnt})");
                }
                effects.Add(new Effect(v, false, [], [x]));
            }
        }

        double ybar = y.Select((z, i) => w[i] * z).Sum() / N;
        double sst = y.Select((z, i) => w[i] * (z - ybar) * (z - ybar)).Sum();
        var cache = new Dictionary<string, Fit?>();
        Fit? FitOf(IEnumerable<int> set)
        {
            var e = set.OrderBy(i => i).ToArray();
            string key = string.Join(",", e);
            if (cache.TryGetValue(key, out var f)) return f;
            var cols = new List<double[]> { Enumerable.Repeat(1.0, n0).ToArray() };
            foreach (int i in e) cols.AddRange(effects[i].Cols);
            var X = Matrix<double>.Build.Dense(n0, cols.Count, (i, j) => cols[j][i]);
            var lm = LinearModel.Fit(X, y, w);
            return cache[key] = lm == null ? null : new Fit(e, lm, lm.Sse, cols.Count);
        }
        double Crit(Fit? f, string crit) => f == null ? double.PositiveInfinity
            : crit == "ADJUSTEDRSQUARED" ? -AdjR2(f.Sse, sst, N, f.P) : Aicc(f.Sse, N, f.P);
        double FChangeP(Fit small, Fit big)
        {
            int df1 = big.P - small.P, df2 = (int)M.Round(N) - big.P;
            if (df1 <= 0 || df2 <= 0 || big.Sse <= 0) return df1 > 0 && df2 > 0 ? 0 : 1;
            double fv = (small.Sse - big.Sse) / df1 / (big.Sse / df2);
            return 1 - FisherSnedecor.CDF(df1, df2, M.Max(fv, 0));
        }

        var steps = new List<(string Action, string Effect, double Value)>();
        var current = new List<int>();
        string critName = selection == "BESTSUBSETS" ? bsCrit : fwCrit;
        if (selection == "NONE") current = Enumerable.Range(0, effects.Count).ToList();
        else if (selection == "BESTSUBSETS")
        {
            double best = Crit(FitOf(current), critName);
            for (long mask = 1; mask < 1L << effects.Count; mask++)
            {
                var set = Enumerable.Range(0, effects.Count).Where(i => (mask >> i & 1) == 1).ToList();
                if (set.Count > maxEffects) continue;
                double v = Crit(FitOf(set), critName);
                if (v < best - 1e-12) { best = v; current = set; }
            }
        }
        else
        {
            for (int step = 0; step < maxSteps; step++)
            {
                var cur = FitOf(current)!;
                bool changed = false;
                var candidates = Enumerable.Range(0, effects.Count).Except(current).ToList();
                if (current.Count < maxEffects && candidates.Count > 0)
                {
                    if (fwCrit == "F")
                    {
                        var best = candidates.Select(e => (e, f: FitOf(current.Append(e)))).Where(t => t.f != null)
                            .Select(t => (t.e, pv: FChangeP(cur, t.f!))).OrderBy(t => t.pv).DefaultIfEmpty((e: -1, pv: 1.0)).First();
                        if (best.e >= 0 && best.pv < pin) { current.Add(best.e); steps.Add(("Entered", effects[best.e].V.DisplayName, best.pv)); changed = true; }
                    }
                    else
                    {
                        var best = candidates.Select(e => (e, v: Crit(FitOf(current.Append(e)), fwCrit))).OrderBy(t => t.v).First();
                        if (best.v < Crit(cur, fwCrit) - 1e-12) { current.Add(best.e); steps.Add(("Entered", effects[best.e].V.DisplayName, Show(best.v))); changed = true; }
                    }
                }
                if (!changed) break;
                // Removal step.
                while (current.Count > 1)
                {
                    var now = FitOf(current)!;
                    if (fwCrit == "F")
                    {
                        var worst = current.Select(e => (e, f: FitOf(current.Where(x => x != e)))).Where(t => t.f != null)
                            .Select(t => (t.e, pv: FChangeP(t.f!, now))).OrderByDescending(t => t.pv).First();
                        if (worst.pv <= pout) break;
                        current.Remove(worst.e);
                        steps.Add(("Removed", effects[worst.e].V.DisplayName, worst.pv));
                    }
                    else
                    {
                        var worst = current.Select(e => (e, v: Crit(FitOf(current.Where(x => x != e)), fwCrit))).OrderBy(t => t.v).First();
                        if (worst.v >= Crit(now, fwCrit) - 1e-12) break;
                        current.Remove(worst.e);
                        steps.Add(("Removed", effects[worst.e].V.DisplayName, Show(worst.v)));
                    }
                }
            }
        }
        double Show(double v) => critName == "ADJUSTEDRSQUARED" ? -v : v;

        var fit = FitOf(current);
        if (fit == null) { p.Warn($"{proc}: the selected model is singular and cannot be estimated."); return; }
        current = fit.Effects.ToList();
        int pp = fit.P;
        double dfe = N - pp, mse = fit.Sse / dfe;
        double r2 = 1 - fit.Sse / sst, adj = AdjR2(fit.Sse, sst, N, pp);

        var ms = p.Add(new PivotTable("Model Summary"));
        ms.Headers("Value");
        ms.AddRow("Target", Cell.Of(target.DisplayName));
        ms.AddRow("Automatic Data Preparation", Cell.Of(adp ? "On" : "Off"));
        ms.AddRow("Model Selection Method", Cell.Of(selection switch { "NONE" => "Use All Predictors", "BESTSUBSETS" => "Best Subsets", _ => "Forward Stepwise" }));
        if (selection != "NONE") ms.AddRow("Entry/Removal Criterion", Cell.Of(critName switch { "F" => $"F Statistics (entry {pin:0.###}, removal {pout:0.###})", "ADJUSTEDRSQUARED" => "Adjusted R Square", _ => "Information Criterion (AICc)" }));
        ms.AddRow("Information Criterion (AICc)", Cell.Num(Aicc(fit.Sse, N, pp), 3));
        ms.AddRow("R Square", Cell.Num(r2, 3));
        ms.AddRow("Adjusted R Square (Accuracy)", Cell.Num(adj, 3));
        ms.AddRow("Records Used", Cell.Count(n0));
        ms.AddRow("Records Excluded (missing)", Cell.Count(all.Count - n0));
        if (trimmed.Count > 0) ms.Footnotes.Add("Automatic data preparation trimmed outliers (beyond 3 standard deviations) of: " + string.Join(", ", trimmed) + ".");

        if (steps.Count > 0)
        {
            var bt = p.Add(new PivotTable("Model Building Summary"));
            bt.CornerLabels.Add("Step");
            bt.Headers("Action", "Effect", critName == "F" ? "Sig." : critName == "ADJUSTEDRSQUARED" ? "Adjusted R Square" : "AICc");
            for (int i = 0; i < steps.Count; i++)
                bt.AddRow((i + 1).ToString(), Cell.Of(steps[i].Action), Cell.Of(steps[i].Effect), critName == "F" ? Cell.Sig(steps[i].Value) : Cell.Num(steps[i].Value, 3));
        }

        // Effects (type III sums of squares by dropping each effect).
        var et = p.Add(new PivotTable("Effects"));
        et.CornerLabels.Add("Source");
        et.Headers("Sum of Squares", "df", "Mean Square", "F", "Sig.", "Importance");
        double ssModel = sst - fit.Sse;
        int dfModel = pp - 1;
        et.AddRow("Corrected Model", Cell.Num(ssModel, 3), Cell.Count(dfModel), Cell.Num(dfModel > 0 ? ssModel / dfModel : double.NaN, 3),
            dfModel > 0 ? Cell.Num(ssModel / dfModel / mse, 3) : Cell.Empty, dfModel > 0 ? Cell.Sig(1 - FisherSnedecor.CDF(dfModel, dfe, ssModel / dfModel / mse)) : Cell.Empty, Cell.Empty);
        var ss3 = current.ToDictionary(e => e, e => FitOf(current.Where(x => x != e)) is { } red ? red.Sse - fit.Sse : double.NaN);
        double ssTot = ss3.Values.Where(v => !double.IsNaN(v)).Sum();
        foreach (int e in current.OrderByDescending(e => ss3[e]))
        {
            int df = effects[e].Cols.Length;
            double ms3 = ss3[e] / df, fv = ms3 / mse;
            et.AddRow(effects[e].V.DisplayName, Cell.Num(ss3[e], 3), Cell.Count(df), Cell.Num(ms3, 3), Cell.Num(fv, 3),
                Cell.Sig(1 - FisherSnedecor.CDF(df, dfe, fv)), Cell.Num(ssTot > 0 ? ss3[e] / ssTot : double.NaN, 3));
        }
        et.AddRow("Residual", Cell.Num(fit.Sse, 3), Cell.Count(dfe), Cell.Num(mse, 3), Cell.Empty, Cell.Empty, Cell.Empty);
        et.AddRow("Corrected Total", Cell.Num(sst, 3), Cell.Count(N - 1), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty);
        et.Footnotes.Add("Importance is each effect's share of the summed type III sums of squares of the effects in the model.");

        // Coefficients.
        var ct = p.Add(new PivotTable("Coefficients"));
        ct.CornerLabels.Add("Model Term");
        ct.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"{level:0.##}% Confidence Interval", 2));
        ct.Headers("Coefficient", "Std. Error", "t", "Sig.", "Lower", "Upper");
        double tc = StudentT.InvCDF(0, 1, dfe, 0.5 + level / 200);
        int col = 0;
        void Coef(string label, int j)
        {
            double b = fit.Model.B[j], se = M.Sqrt(mse * fit.Model.XtwxInverse[j, j]), t = b / se;
            ct.AddRow(label, Cell.Num(b, 3), Cell.Num(se, 3), Cell.Num(t, 3), Cell.Sig(2 * (1 - StudentT.CDF(0, 1, dfe, M.Abs(t)))), Cell.Num(b - tc * se, 3), Cell.Num(b + tc * se, 3));
        }
        Coef("Intercept", col++);
        bool redundant = false;
        foreach (int e in current)
        {
            var ef = effects[e];
            if (!ef.Categorical) { Coef(ef.V.DisplayName, col++); continue; }
            for (int k = 0; k < ef.Cats.Count - 1; k++) Coef($"{ef.V.DisplayName}={ef.Cats[k].Label}", col++);
            ct.AddRow($"{ef.V.DisplayName}={ef.Cats[^1].Label}", Cell.Num(0, 0).WithMarker("a"), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty);
            redundant = true;
        }
        if (redundant) ct.Footnotes.Add("a. This coefficient is set to zero because it is redundant.");

        // SAVE PREDICTED_VALUES(name).
        if (c.Sub("SAVE") is { } save && save.Has("PREDICTED_VALUES"))
        {
            int at = save.Tokens.FindIndex(t => t.Is("PREDICTED_VALUES"));
            string name = at + 2 < save.Tokens.Count && save.Tokens[at + 1].IsPunct("(") ? save.Tokens[at + 2].Text : KeyValues.FreeName(ds, "PredictedValue");
            if (ds.Find(name) != null) throw new SyntaxException($"{proc}: the variable {name} already exists.");
            var colv = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
            for (int i = 0; i < n0; i++) colv[rows[i]] = fit.Model.Fitted[i];
            s.Editor.Transform(proc, () => ds.InsertVariable(ds.VariableCount, new Variable(name) { Label = $"Predicted Value of {target.DisplayName}", Decimals = target.Decimals + 2 }, new NumericColumn(colv)));
        }
        if (c.HasSub("OUTFILE")) p.Warn($"{proc}: OUTFILE (model XML) is not supported and was ignored.");
    }
}
