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
/// MULTIPLE IMPUTATION: missing-value pattern summaries and multiple imputation by fully conditional specification (FCS,
/// chained equations) or the monotone method. Scale variables use Bayesian linear regression (or predictive mean matching),
/// categorical variables Bayesian multinomial logistic regression; parameters are drawn from their approximate posterior
/// for every imputation. The imputed data are stacked in a new dataset with the variable Imputation_ (0 = original data).
/// </summary>
public static class MultipleImputation
{
    public static void RegisterAll() => Session.Register("MULTIPLE IMPUTATION", "Multiple Imputation", Run);

    private sealed class MiVar(Variable v, bool cat)
    {
        public Variable V { get; } = v;
        public bool Cat { get; } = cat;
        public List<Category> Cats { get; set; } = [];
        public string Role { get; set; } = "BOTH";
        public double? Min { get; set; }
        public double? Max { get; set; }
        public double? Rnd { get; set; }
        public bool[] Miss { get; set; } = [];
        /// <summary>Current values: the value of a scale variable, the category index of a categorical one.</summary>
        public double[] X { get; set; } = [];
        public int MissingCount => Miss.Count(m => m);
        public bool Imputed { get; set; }
        public List<MiVar> Predictors { get; set; } = [];
        public int Clamped { get; set; }
    }

    private static Random Rng => Rand.Shared;

    private static double StdNormal() => Normal.Sample(Rng, 0, 1);

    private static Matrix<double> Root(Matrix<double> cov)
    {
        try { return cov.Cholesky().Factor; }
        catch { return Matrix<double>.Build.DenseDiagonal(cov.RowCount, cov.RowCount, i => M.Sqrt(M.Max(cov[i, i], 0))); }
    }

    /// <summary>Design row: intercept, then each predictor (scale value or dummies with the last category as reference).</summary>
    private static double[] Row(IReadOnlyList<MiVar> preds, int i, bool intercept)
    {
        var r = new List<double>();
        if (intercept) r.Add(1);
        foreach (var p in preds)
        {
            if (!p.Cat) { r.Add(p.X[i]); continue; }
            for (int k = 0; k < p.Cats.Count - 1; k++) r.Add(p.X[i] == k ? 1 : 0);
        }
        return r.ToArray();
    }

    private static double Constrain(MiVar v, double value, Func<double> draw, int maxCaseDraws)
    {
        bool Ok(double z) => (v.Min is not { } lo || z >= lo) && (v.Max is not { } hi || z <= hi);
        for (int t = 0; t < maxCaseDraws && !Ok(value); t++) value = draw();
        if (!Ok(value)) { value = M.Clamp(value, v.Min ?? double.NegativeInfinity, v.Max ?? double.PositiveInfinity); v.Clamped++; }
        if (v.Rnd is { } rnd && rnd > 0) value = M.Round(value / rnd) * rnd;
        return value;
    }

    /// <summary>Imputes the missing values of <paramref name="v"/> from its predictors with parameters drawn from their posterior.</summary>
    private static void ImputeOne(MiVar v, double[] w, bool pmm, int maxCaseDraws, int maxParamDraws)
    {
        int n = v.X.Length;
        var obs = Enumerable.Range(0, n).Where(i => !v.Miss[i]).ToList();
        var mis = Enumerable.Range(0, n).Where(i => v.Miss[i]).ToList();
        if (mis.Count == 0 || obs.Count == 0) return;
        var preds = v.Predictors;
        if (!v.Cat)
        {
            var rows = obs.Select(i => Row(preds, i, true)).ToList();
            var X = Matrix<double>.Build.DenseOfRowArrays(rows);
            var lm = LinearModel.Fit(X, obs.Select(i => v.X[i]).ToArray(), obs.Select(i => w[i]).ToArray());
            if (lm == null)
            {
                preds = [];
                X = Matrix<double>.Build.Dense(obs.Count, 1, 1.0);
                lm = LinearModel.Fit(X, obs.Select(i => v.X[i]).ToArray(), obs.Select(i => w[i]).ToArray())!;
            }
            double df = M.Max(1, obs.Sum(i => w[i]) - X.ColumnCount);
            var root = Root(lm.XtwxInverse);
            double sigma = 0;
            Vector<double> beta = lm.B;
            void DrawParams()
            {
                sigma = M.Sqrt(M.Max(lm.Sse, 1e-300) / ChiSquared.Sample(Rng, df));
                var z = Vector<double>.Build.Dense(lm.B.Count, _ => StdNormal());
                beta = lm.B + sigma * (root * z);
            }
            DrawParams();
            var fittedObs = pmm ? obs.Select(i => Row(preds, i, true).Select((x, j) => x * lm.B[j]).Sum()).ToArray() : [];
            foreach (int i in mis)
            {
                var xi = Row(preds, i, true);
                double Draw()
                {
                    double mu = xi.Select((x, j) => x * beta[j]).Sum();
                    if (!pmm) return mu + sigma * StdNormal();
                    int best = 0;
                    for (int k = 1; k < fittedObs.Length; k++) if (M.Abs(fittedObs[k] - mu) < M.Abs(fittedObs[best] - mu)) best = k;
                    return v.X[obs[best]];
                }
                double value = Draw();
                for (int pd = 0; pd < maxParamDraws && (v.Min is { } lo && value < lo || v.Max is { } hi && value > hi); pd++)
                {
                    for (int t = 0; t < maxCaseDraws && (v.Min is { } lo2 && value < lo2 || v.Max is { } hi2 && value > hi2); t++) value = Draw();
                    if (v.Min is { } lo3 && value < lo3 || v.Max is { } hi3 && value > hi3) DrawParams();
                }
                v.X[i] = Constrain(v, value, Draw, maxCaseDraws);
            }
        }
        else
        {
            int J = v.Cats.Count;
            if (J <= 1) { foreach (int i in mis) v.X[i] = 0; return; }
            var Xl = obs.Select(i => Row(preds, i, false)).ToList();
            var fit = Xl.Count > 0 && Xl[0].Length > 0
                ? AdvancedRegression.FitMultinomial(Xl, obs.Select(i => (int)v.X[i]).ToArray(), obs.Select(i => w[i]).ToArray(), J, J - 1, true, 25)
                : null;
            double[] b;
            bool useModel = fit != null && fit.B.All(double.IsFinite);
            if (useModel)
            {
                var z = Vector<double>.Build.Dense(fit!.B.Length, _ => StdNormal());
                b = (Vector<double>.Build.DenseOfArray(fit.B) + Root(fit.Cov) * z).ToArray();
            }
            else
            {
                // Marginal proportions with a Dirichlet draw.
                var g = Enumerable.Range(0, J).Select(k => Gamma.Sample(Rng, 1 + obs.Where(i => (int)v.X[i] == k).Sum(i => w[i]), 1)).ToArray();
                b = g.Select(x => x / g.Sum()).ToArray();
            }
            foreach (int i in mis)
            {
                var prob = useModel ? AdvancedRegression.MultinomialProb(b, Row(preds, i, false), J, J - 1, true) : b;
                double u = Rng.NextDouble(), acc = 0;
                int k = J - 1;
                for (int j = 0; j < J; j++) { acc += prob[j]; if (u < acc) { k = j; break; } }
                v.X[i] = k;
            }
        }
    }

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        const string proc = "MULTIPLE IMPUTATION";
        var ds = s.Dataset;
        var vars = VarList.Resolve(ds, c.Main.Tokens);
        if (vars.Count < 2) throw new SyntaxException($"{proc}: specify at least two variables.");

        var imp = c.Sub("IMPUTE");
        string method = KeyValues.Word(imp, "METHOD") is { Length: > 0 } mth ? mth : "AUTO";
        if (method is not ("AUTO" or "FCS" or "MONOTONE" or "NONE")) throw new SyntaxException($"{proc}: METHOD must be AUTO, FCS, MONOTONE or NONE.");
        int m = (int)(KeyValues.Number(imp, "NIMPUTATIONS") ?? 5);
        if (m < 1 || m > 100) throw new SyntaxException($"{proc}: NIMPUTATIONS must be between 1 and 100.");
        bool pmm = KeyValues.Word(imp, "SCALEMODEL") == "PMM";
        if (KeyValues.Word(imp, "INTERACTIONS") == "TWOWAY") p.Warn($"{proc}: two-way interactions in the imputation models are not supported; main effects are used.");
        int maxIter = (int)(KeyValues.Number(imp, "MAXITER") ?? 10);
        double maxPct = KeyValues.Number(imp, "MAXPCTMISSING") ?? 100;
        int maxCaseDraws = (int)(KeyValues.Number(imp, "MAXCASEDRAWS") ?? 50), maxParamDraws = (int)(KeyValues.Number(imp, "MAXPARAMDRAWS") ?? 2);

        Variable? wv = c.Sub("ANALYSISWEIGHT") is { } aw && aw.Tokens.Count > 0 ? ds.Find(aw.Tokens[0].Text) ?? throw new SyntaxException($"{proc}: the analysis weight {aw.Tokens[0].Text} does not exist.") : null;
        var rows = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r)
            .Where(r => wv == null || (!s.IsMissing(wv, r) && Num(s, wv, r) > 0)).ToList();
        int n = rows.Count;
        if (n < 2) { p.Warn($"{proc}: there are too few cases."); return; }
        var w = rows.Select(r => wv == null ? 1.0 : Num(s, wv, r)).ToArray();

        bool IsMiss(Variable v, int r) => s.IsMissing(v, r) || (v.IsString && ds.GetString(v)[r].Trim().Length == 0);
        var mv = vars.Select(v => new MiVar(v, v.IsString || v.Measure != MeasureLevel.Scale)).ToList();
        foreach (var v in mv)
        {
            v.Miss = rows.Select(r => IsMiss(v.V, r)).ToArray();
            if (v.Cat)
            {
                v.Cats = Categories(s, v.V, rows.Where(r => !IsMiss(v.V, r)));
                var keys = v.Cats.Select(KeyOf).ToList();
                v.X = rows.Select(r => IsMiss(v.V, r) ? double.NaN : keys.FindIndex(k => Equals(k, Key(s, v.V, r)))).Select(x => (double)x).ToArray();
            }
            else v.X = rows.Select(r => IsMiss(v.V, r) ? double.NaN : Num(s, v.V, r)).ToArray();
        }

        // Constraints: varlist (MIN= MAX= RND= ROLE=) …
        var constrained = new List<MiVar>();
        foreach (var con in c.Subs("CONSTRAINTS"))
        {
            var t = con.Tokens;
            var pending = new List<Variable>();
            for (int i = 0; i < t.Count; i++)
            {
                if (t[i].IsPunct("("))
                {
                    int close = t.FindIndex(i, x => x.IsPunct(")"));
                    var inner = t.Skip(i + 1).Take((close < 0 ? t.Count : close) - i - 1).ToList();
                    foreach (var pv in pending)
                    {
                        var x = mv.FirstOrDefault(z => z.V == pv) ?? throw new SyntaxException($"{proc}: {pv.Name} on CONSTRAINTS is not in the variable list.");
                        if (KeyValues.Word(inner, "ROLE") is { Length: > 0 } role) x.Role = role;
                        if (KeyValues.Number(inner, "MIN") is { } mn) x.Min = mn;
                        if (KeyValues.Number(inner, "MAX") is { } mx) x.Max = mx;
                        if (KeyValues.Number(inner, "RND") is { } rd) x.Rnd = rd;
                        if (!constrained.Contains(x)) constrained.Add(x);
                    }
                    pending.Clear();
                    i = close < 0 ? t.Count : close;
                    continue;
                }
                if (t[i].Kind != TokenKind.Identifier) continue;
                int pos = i;
                pending.AddRange(VarList.Resolve(ds, t, ref pos));
                i = M.Max(i, pos - 1);
            }
        }
        foreach (var v in mv.Where(v => v.Cat && (v.Min != null || v.Max != null || v.Rnd != null)))
        {
            p.Warn($"{proc}: MIN, MAX and RND apply only to scale variables; they are ignored for {v.V.Name}.");
            v.Min = v.Max = v.Rnd = null;
        }

        // Summaries of missing values.
        var msSub = c.Sub("MISSINGSUMMARIES");
        bool overall = msSub == null ? method == "NONE" : msSub.Has("OVERALL");
        bool varSummary = msSub == null ? method == "NONE" : msSub.Has("VARIABLES");
        bool patterns = msSub == null ? method == "NONE" : msSub.Has("PATTERNS");
        var varInner = msSub == null ? [] : KeyValues.Inner(msSub.Tokens.SkipWhile(t => !t.Is("VARIABLES")).ToList() is { Count: > 1 } vtok && vtok[1].IsPunct("(") ? vtok.Take(vtok.FindIndex(t => t.IsPunct(")")) + 1).ToList() : null);
        if (overall)
        {
            int varsComplete = mv.Count(v => v.MissingCount == 0);
            int casesComplete = Enumerable.Range(0, n).Count(i => mv.All(v => !v.Miss[i]));
            int values = n * mv.Count, valuesComplete = mv.Sum(v => n - v.MissingCount);
            var ot = p.Add(new PivotTable("Overall Summary of Missing Values"));
            ot.HeaderRow(new HeaderCell("Complete Data", 2), new HeaderCell("Incomplete Data", 2));
            ot.Headers("N", "Percent", "N", "Percent");
            void Line(string label, int complete, int total) =>
                ot.AddRow(label, Cell.Count(complete), Cell.Pct(100.0 * complete / total), Cell.Count(total - complete), Cell.Pct(100.0 * (total - complete) / total));
            Line("Variables", varsComplete, mv.Count);
            Line("Cases", casesComplete, n);
            Line("Values", valuesComplete, values);
        }
        if (varSummary)
        {
            int maxVars = (int)(KeyValues.Number(varInner, "MAXVARS") ?? 25);
            double minPct = KeyValues.Number(varInner, "MINPCTMISSING") ?? 10;
            var vt = p.Add(new PivotTable("Variable Summary"));
            vt.HeaderRow(new HeaderCell("Missing", 2), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""));
            vt.Headers("N", "Percent", "Valid N", "Mean", "Std. Deviation");
            foreach (var v in mv.Where(v => 100.0 * v.MissingCount / n >= minPct && v.MissingCount > 0).OrderByDescending(v => v.MissingCount).Take(maxVars))
            {
                var ok = Enumerable.Range(0, n).Where(i => !v.Miss[i]).ToList();
                double sw = ok.Sum(i => w[i]);
                double mean = v.Cat ? double.NaN : ok.Sum(i => w[i] * v.X[i]) / sw;
                double sd = v.Cat || sw <= 1 ? double.NaN : M.Sqrt(ok.Sum(i => w[i] * (v.X[i] - mean) * (v.X[i] - mean)) / (sw - 1));
                vt.AddRow(v.V.DisplayName, Cell.Count(v.MissingCount), Cell.Pct(100.0 * v.MissingCount / n), Cell.Count(ok.Count),
                    v.Cat ? Cell.Empty : Cell.Num(mean, Dec(v.V, 2)), v.Cat ? Cell.Empty : Cell.Num(sd, Dec(v.V, 2)));
            }
            vt.Footnotes.Add($"Variables with at least {minPct:0.##}% missing values are shown (at most {maxVars}).");
        }
        var order = mv.OrderBy(v => v.MissingCount).ToList();
        if (patterns)
        {
            var pt = p.Add(new PivotTable("Missing Value Patterns"));
            pt.CornerLabels.Add("Pattern");
            pt.Headers(new[] { "Number of Cases", "Percent" }.Concat(order.Select(v => v.V.DisplayName)).ToArray());
            var groups = Enumerable.Range(0, n).GroupBy(i => string.Concat(order.Select(v => v.Miss[i] ? '1' : '0')))
                .OrderBy(g => g.Key.Count(ch => ch == '1')).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            int k = 1;
            foreach (var g in groups)
                pt.AddRow((k++).ToString(), new[] { Cell.Count(g.Count()), Cell.Pct(100.0 * g.Count() / n) }
                    .Concat(g.Key.Select(ch => ch == '1' ? Cell.Of("Missing") : Cell.Empty)).ToArray());
            pt.Footnotes.Add("Variables are ordered by the number of missing values; a pattern lists the variables missing together.");
        }
        if (method == "NONE") return;

        // Which variables are imputed, and with which predictors.
        bool monotone = true;
        for (int i = 0; i < n && monotone; i++)
        {
            bool seen = false;
            foreach (var v in order) { if (v.Miss[i]) seen = true; else if (seen) monotone = false; }
        }
        string used = method == "AUTO" ? (monotone ? "MONOTONE" : "FCS") : method;
        if (used == "MONOTONE" && !monotone) throw new SyntaxException($"{proc}: the missing-value pattern is not monotone; use METHOD=FCS.");
        var tooMany = mv.Where(v => v.MissingCount > 0 && 100.0 * v.MissingCount / n > maxPct).ToList();
        var noMissing = mv.Where(v => v.MissingCount == 0).ToList();
        foreach (var v in mv) v.Imputed = v.MissingCount > 0 && !tooMany.Contains(v) && v.Role != "IND" && v.MissingCount < n;
        var sequence = (used == "MONOTONE" ? order : mv).Where(v => v.Imputed).ToList();
        var usable = mv.Where(v => !tooMany.Contains(v) && v.Role != "DEP" && (v.Imputed || v.MissingCount == 0)).ToList();
        foreach (var v in sequence)
            v.Predictors = used == "MONOTONE"
                ? order.TakeWhile(x => x != v).Where(usable.Contains).ToList()
                : usable.Where(x => x != v).ToList();
        if (sequence.Count == 0) p.Warn($"{proc}: no variable needs imputation.");

        // Observed values are kept for all imputations; missing values are initialized by random draws of observed values.
        var original = mv.ToDictionary(v => v, v => (double[])v.X.Clone());
        var results = new List<Dictionary<MiVar, double[]>>();
        var history = new List<(int Imp, int Iter, Dictionary<MiVar, (double Mean, double Sd)> Stats)>();
        for (int imputation = 1; imputation <= m && sequence.Count > 0; imputation++)
        {
            foreach (var v in mv)
            {
                v.X = (double[])original[v].Clone();
                if (!v.Imputed) continue;
                var obsVals = Enumerable.Range(0, n).Where(i => !v.Miss[i]).Select(i => v.X[i]).ToArray();
                for (int i = 0; i < n; i++) if (v.Miss[i]) v.X[i] = obsVals[Rng.Next(obsVals.Length)];
            }
            int iters = used == "MONOTONE" ? 1 : maxIter;
            for (int it = 1; it <= iters; it++)
            {
                foreach (var v in sequence) ImputeOne(v, w, pmm, maxCaseDraws, maxParamDraws);
                history.Add((imputation, it, sequence.Where(v => !v.Cat).ToDictionary(v => v, v =>
                {
                    var vals = Enumerable.Range(0, n).Where(i => v.Miss[i]).Select(i => v.X[i]).ToArray();
                    double mean = vals.Average();
                    return (mean, vals.Length > 1 ? M.Sqrt(vals.Sum(x => (x - mean) * (x - mean)) / (vals.Length - 1)) : double.NaN);
                })));
            }
            results.Add(sequence.ToDictionary(v => v, v => (double[])v.X.Clone()));
        }
        foreach (var v in mv) v.X = original[v];

        // Specifications and results.
        var spec = p.Add(new PivotTable("Imputation Specifications"));
        spec.Headers("Value");
        spec.AddRow("Imputation Method", Cell.Of(method switch { "FCS" => "Fully Conditional Specification", "MONOTONE" => "Monotone", _ => "Automatic" }));
        spec.AddRow("Number of Imputations", Cell.Count(m));
        spec.AddRow("Model for Scale Variables", Cell.Of(pmm ? "Predictive Mean Matching" : "Linear Regression"));
        spec.AddRow("Interactions Included in Models", Cell.Of("(none)"));
        spec.AddRow("Maximum Percentage of Missing Values", Cell.Pct(maxPct));
        spec.AddRow("Maximum Number of Parameters in Imputation Model", Cell.Count(KeyValues.Number(imp, "MAXMODELPARAM") ?? 100));
        if (constrained.Count > 0)
        {
            var ct = p.Add(new PivotTable("Imputation Constraints"));
            ct.Headers("Role", "Minimum", "Maximum", "Rounding");
            foreach (var v in constrained)
                ct.AddRow(v.V.DisplayName, Cell.Of(v.Role switch { "DEP" => "Dependent", "IND" => "Predictor", _ => "Dependent and Predictor" }),
                    v.Min is { } mn ? Cell.Num(mn, v.V.Decimals) : Cell.Empty, v.Max is { } mx ? Cell.Num(mx, v.V.Decimals) : Cell.Empty, v.Rnd is { } rd ? Cell.Num(rd, 3) : Cell.Empty);
        }
        var rt = p.Add(new PivotTable("Imputation Results"));
        rt.Headers("Value");
        rt.AddRow("Imputation Method", Cell.Of(used == "FCS" ? "Fully Conditional Specification" : "Monotone"));
        if (used == "FCS") rt.AddRow("Fully Conditional Specification Method Iterations", Cell.Count(maxIter));
        string Names(IEnumerable<MiVar> list) => list.Any() ? string.Join(", ", list.Select(v => v.V.DisplayName)) : "(none)";
        rt.AddRow("Dependent Variables Imputed", Cell.Of(Names(sequence)));
        rt.AddRow("Not Imputed (Too Many Missing Values)", Cell.Of(Names(tooMany)));
        rt.AddRow("Not Imputed (No Missing Values)", Cell.Of(Names(noMissing)));
        rt.AddRow("Imputation Sequence", Cell.Of(Names(sequence)));
        foreach (var v in sequence.Where(v => v.Clamped > 0))
            p.Warn($"{proc}: {v.Clamped} imputed value(s) of {v.V.Name} stayed outside the constraints after the maximum number of draws and were set to the nearest bound.");

        var sumSub = c.Sub("IMPUTATIONSUMMARIES");
        bool models = sumSub == null || sumSub.Has("MODELS");
        if (models && sequence.Count > 0)
        {
            var mt = p.Add(new PivotTable("Imputation Models"));
            mt.HeaderRow(new HeaderCell("Model", 2), new HeaderCell(""), new HeaderCell(""));
            mt.Headers("Type", "Effects", "Missing Values", "Imputed Values");
            foreach (var v in sequence)
                mt.AddRow(v.V.DisplayName, Cell.Of(v.Cat ? "Logistic Regression" : pmm ? "Predictive Mean Matching" : "Linear Regression"),
                    Cell.Of(v.Predictors.Count > 0 ? string.Join(", ", v.Predictors.Select(x => x.V.DisplayName)) : "(intercept only)"),
                    Cell.Count(v.MissingCount), Cell.Count(v.MissingCount * results.Count));
        }
        if (sumSub?.Has("DESCRIPTIVES") == true && results.Count > 0)
        {
            int at = sumSub.Tokens.FindIndex(t => t.Is("DESCRIPTIVES"));
            var list = at + 1 < sumSub.Tokens.Count && sumSub.Tokens[at + 1].IsPunct("(")
                ? VarList.Resolve(ds, sumSub.Tokens.Skip(at + 2).TakeWhile(t => !t.IsPunct(")")).ToList()) : sequence.Select(v => v.V).ToList();
            foreach (var v in sequence.Where(v => list.Contains(v.V))) Descriptives(p, v, original[v], results, w);
        }

        // OUTFILE IMPUTATIONS=dataset FCSITERATIONS=dataset.
        var of = c.Sub("OUTFILE");
        string impName = KeyValues.Get(of, "IMPUTATIONS") is { Count: > 0 } ip ? ip[0].Text : "";
        string iterName = KeyValues.Get(of, "FCSITERATIONS") is { Count: > 0 } fp ? fp[0].Text : "";
        if (impName.Length > 0 && results.Count > 0)
        {
            var outDs = Stack(s, rows, mv, results, impName);
            s.NamedDatasets[impName] = outDs;
            p.Add(new OutputText("Imputed Data", $"The original data and {results.Count} imputation(s) were written to the dataset {impName} ({outDs.CaseCount} cases); activate it with DATASET ACTIVATE {impName} and split the analyses by Imputation_.", OutputTextKind.Note));
        }
        else if (results.Count > 0) p.Add(new OutputText("Imputed Data", "The imputed values were not saved; use /OUTFILE IMPUTATIONS=dataset to save them.", OutputTextKind.Note));
        if (iterName.Length > 0 && used == "FCS" && history.Count > 0)
        {
            var hd = new Dataset { Name = iterName };
            hd.AddVariable("Imputation_");
            hd.AddVariable("Iteration_");
            hd.AddVariable("SummaryStatistic_", VariableType.String).Width = 16;
            var scale = sequence.Where(v => !v.Cat).ToList();
            foreach (var v in scale) hd.AddVariable(v.V.Name);
            foreach (var (ii, it, st) in history)
            {
                hd.AddCase(new object?[] { (double)ii, (double)it, "Mean" }.Concat(scale.Select(v => (object?)st[v].Mean)).ToArray());
                hd.AddCase(new object?[] { (double)ii, (double)it, "Std. Deviation" }.Concat(scale.Select(v => (object?)st[v].Sd)).ToArray());
            }
            s.NamedDatasets[iterName] = hd;
        }
    }

    /// <summary>Original data, imputed values and complete data by imputation.</summary>
    private static void Descriptives(OutputProcedure p, MiVar v, double[] original, List<Dictionary<MiVar, double[]>> results, double[] w)
    {
        int n = original.Length;
        var obs = Enumerable.Range(0, n).Where(i => !v.Miss[i]).ToList();
        var mis = Enumerable.Range(0, n).Where(i => v.Miss[i]).ToList();
        var t = p.Add(new PivotTable(v.V.DisplayName) { RowLabelLevels = 2 });
        t.CornerLabels.Add("Data");
        t.CornerLabels.Add("Imputation");
        if (!v.Cat)
        {
            t.Headers("N", "Mean", "Std. Deviation", "Minimum", "Maximum");
            int d = Dec(v.V, 2);
            Cell[] Stats(IEnumerable<double> vals)
            {
                var a = vals.ToArray();
                if (a.Length == 0) return [Cell.Count(0), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty];
                double mean = a.Average(), sd = a.Length > 1 ? M.Sqrt(a.Sum(x => (x - mean) * (x - mean)) / (a.Length - 1)) : double.NaN;
                return [Cell.Count(a.Length), Cell.Num(mean, d), Cell.Num(sd, d), Cell.Num(a.Min(), d), Cell.Num(a.Max(), d)];
            }
            t.AddRow(["Original Data", ""], Stats(obs.Select(i => original[i])));
            for (int k = 0; k < results.Count; k++) t.AddRow([k == 0 ? "Imputed Values" : "", (k + 1).ToString()], Stats(mis.Select(i => results[k][v][i]))).GroupStart = k == 0;
            for (int k = 0; k < results.Count; k++) t.AddRow([k == 0 ? "Complete Data After Imputation" : "", (k + 1).ToString()], Stats(results[k][v])).GroupStart = k == 0;
        }
        else
        {
            t.RowLabelLevels = 3;
            t.CornerLabels.Add("Category");
            t.Headers("N", "Percent");
            void Block(string data, string imputation, IEnumerable<double> vals, bool first)
            {
                var a = vals.ToArray();
                for (int k = 0; k < v.Cats.Count; k++)
                {
                    int cnt = a.Count(x => (int)x == k);
                    var row = t.AddRow([first && k == 0 ? data : "", k == 0 ? imputation : "", v.Cats[k].Label], Cell.Count(cnt), Cell.Pct(a.Length > 0 ? 100.0 * cnt / a.Length : 0));
                    if (k == 0 && first) row.GroupStart = true;
                }
            }
            Block("Original Data", "", obs.Select(i => original[i]), true);
            for (int k = 0; k < results.Count; k++) Block("Imputed Values", (k + 1).ToString(), mis.Select(i => results[k][v][i]), k == 0);
            for (int k = 0; k < results.Count; k++) Block("Complete Data After Imputation", (k + 1).ToString(), results[k][v], k == 0);
        }
    }

    /// <summary>The original cases (Imputation_ = 0) followed by each completed copy of the data.</summary>
    private static Dataset Stack(Session s, List<int> rows, List<MiVar> mv, List<Dictionary<MiVar, double[]>> results, string name)
    {
        var src = s.Dataset;
        var outDs = FileUtilities.Copy(src, name);
        var impVar = new Variable("Imputation_") { Label = "Imputation Number", Decimals = 0, Measure = MeasureLevel.Nominal };
        impVar.ValueLabels.Set(0, "Original data");
        outDs.InsertVariable(0, impVar, new NumericColumn(Enumerable.Repeat(0.0, src.CaseCount)));
        var rowIndex = rows.Select((r, i) => (r, i)).ToDictionary(t => t.r, t => t.i);
        var byName = mv.ToDictionary(v => v.V.Name, StringComparer.OrdinalIgnoreCase);
        for (int k = 0; k < results.Count; k++)
        {
            impVar.ValueLabels.Set(k + 1, $"Imputation {k + 1}");
            for (int r = 0; r < src.CaseCount; r++)
            {
                var values = new object?[src.VariableCount + 1];
                values[0] = (double)(k + 1);
                for (int j = 0; j < src.VariableCount; j++)
                {
                    var v = src.Variables[j];
                    object? val = v.IsString ? src.GetString(v)[r] : src.GetNumeric(v)[r];
                    if (rowIndex.TryGetValue(r, out int i) && byName.TryGetValue(v.Name, out var x) && results[k].TryGetValue(x, out var imputed) && x.Miss[i])
                        val = x.Cat ? (x.Cats[(int)imputed[i]].Str is { } str ? str : x.Cats[(int)imputed[i]].Num) : imputed[i];
                    values[j + 1] = val;
                }
                outDs.AddCase(values);
            }
        }
        return outDs;
    }
}
