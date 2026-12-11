using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// Optimal scaling by alternating least squares: CATREG (categorical regression) and CATPCA (categorical principal
/// components). Variables are coded into categories; quantifications are nominal (free), ordinal (monotone, by weighted
/// isotonic regression) or numerical (linear in the category values), always centered with variance one.
/// </summary>
public static class OptimalScaling
{
    public static void RegisterAll()
    {
        Session.Register("CATREG", "Categorical Regression", Catreg);
        Session.Register("CATPCA", "Categorical Principal Components", Catpca);
    }

    public enum Level { Nominal, Ordinal, Numerical }

    /// <summary>A variable coded into categories 0..k−1 with the category values (for numerical scaling) and counts.</summary>
    public sealed class Coded(Variable v, Level level, int[] codes, double[] values, string[] labels)
    {
        public Variable V { get; } = v;
        public Level Level { get; } = level;
        public int[] Codes { get; } = codes;
        public double[] Values { get; } = values;
        public string[] Labels { get; } = labels;
        public int K => Values.Length;
        public double[] Counts { get; } = Enumerable.Range(0, values.Length).Select(c => (double)codes.Count(x => x == c)).ToArray();
        public double[] Q { get; set; } = [];
        public double[] Scores => Codes.Select(c => Q[c]).ToArray();
    }

    /// <summary>Weighted isotonic (nondecreasing) regression by pool-adjacent-violators.</summary>
    public static double[] Pava(double[] y, double[] w)
    {
        int n = y.Length;
        var val = new List<double>();
        var wt = new List<double>();
        var len = new List<int>();
        for (int i = 0; i < n; i++)
        {
            val.Add(y[i]); wt.Add(w[i]); len.Add(1);
            while (val.Count > 1 && val[^2] > val[^1])
            {
                double ww = wt[^2] + wt[^1];
                double vv = ww > 0 ? (val[^2] * wt[^2] + val[^1] * wt[^1]) / ww : (val[^2] + val[^1]) / 2;
                int ll = len[^2] + len[^1];
                val.RemoveAt(val.Count - 1); wt.RemoveAt(wt.Count - 1); len.RemoveAt(len.Count - 1);
                val[^1] = vv; wt[^1] = ww; len[^1] = ll;
            }
        }
        var r = new double[n];
        int k = 0;
        for (int b = 0; b < val.Count; b++) for (int j = 0; j < len[b]; j++) r[k++] = val[b];
        return r;
    }

    /// <summary>Centers and scales category quantifications so that the case scores have mean 0 and variance 1.</summary>
    public static double[] Normalize(double[] q, double[] counts)
    {
        double n = counts.Sum();
        double mean = q.Select((x, i) => x * counts[i]).Sum() / n;
        var c = q.Select(x => x - mean).ToArray();
        double ss = c.Select((x, i) => x * x * counts[i]).Sum();
        if (ss <= 1e-300) return c.Select(_ => 0.0).ToArray();
        double f = M.Sqrt(n / ss);
        return c.Select(x => x * f).ToArray();
    }

    /// <summary>The restricted, normalized quantification closest to the unrestricted category values <paramref name="tilde"/>.</summary>
    public static double[] Restrict(Coded v, double[] tilde)
    {
        switch (v.Level)
        {
            case Level.Nominal:
                return Normalize(tilde, v.Counts);
            case Level.Numerical:
            {
                var q = Normalize(v.Values, v.Counts);
                double dot = q.Select((x, i) => x * tilde[i] * v.Counts[i]).Sum();
                return dot < 0 ? q.Select(x => -x).ToArray() : q;
            }
            default:
            {
                // Monotone increasing or decreasing in the category order, whichever fits better (the sign goes to the weight).
                var inc = Pava(tilde, v.Counts);
                var dec = Pava(tilde.Select(x => -x).ToArray(), v.Counts).Select(x => -x).ToArray();
                double Sse(double[] f) => f.Select((x, i) => (x - tilde[i]) * (x - tilde[i]) * v.Counts[i]).Sum();
                return Normalize(Sse(inc) <= Sse(dec) ? inc : dec, v.Counts);
            }
        }
    }

    /// <summary>Category means of case values.</summary>
    public static double[] CategoryMeans(Coded v, double[] z)
    {
        var sum = new double[v.K];
        for (int i = 0; i < z.Length; i++) sum[v.Codes[i]] += z[i];
        return sum.Select((x, c) => v.Counts[c] > 0 ? x / v.Counts[c] : 0).ToArray();
    }

    /// <summary>Degrees of freedom of a quantification: free parameters minus centering and scaling.</summary>
    public static int Df(Coded v) => v.Level switch
    {
        Level.Numerical => 1,
        Level.Nominal => M.Max(1, v.K - 1),
        _ => M.Max(1, v.Q.Distinct().Count() - 1),
    };

    // ---- parsing --------------------------------------------------------------------------------

    private sealed record Spec(Variable V, Level Level, bool AfterWith);

    private static (List<Variable> Vars, List<Spec> Analysis) Parse(Session s, Command c, string proc, Level defaultLevel, OutputProcedure p)
    {
        var ds = s.Dataset;
        var varTokens = c.Main.Tokens.Count > 0 ? c.Main.Tokens : c.Sub("VARIABLES")?.Tokens ?? [];
        if (varTokens.Count > 1 && varTokens[0].Is("VARIABLES") && varTokens[1].IsPunct("=")) varTokens = varTokens.Skip(2).ToList();
        else if (varTokens.Count > 0 && varTokens[0].Is("VARIABLES")) varTokens = varTokens.Skip(1).ToList();
        var vars = VarList.Resolve(ds, varTokens);
        var an = c.Sub("ANALYSIS") ?? throw new SyntaxException($"{proc}: the ANALYSIS subcommand is required.");
        var t = an.Tokens;
        var specs = new List<Spec>();
        var pending = new List<Variable>();
        bool afterWith = false;
        bool warnedSpline = false;
        void Flush(Level lv) { foreach (var v in pending) specs.Add(new Spec(v, lv, afterWith)); pending.Clear(); }
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i].Is("WITH")) { Flush(defaultLevel); afterWith = true; continue; }
            if (t[i].IsPunct("("))
            {
                int close = t.FindIndex(i, x => x.IsPunct(")"));
                var inner = t.Skip(i + 1).Take((close < 0 ? t.Count : close) - i - 1).ToList();
                string lv = KeyValues.Word(inner, "LEVEL");
                if (lv is "SPORD" or "SPNOM" && !warnedSpline) { p.Warn($"{proc}: spline levels are fitted as their ordinal / nominal counterparts."); warnedSpline = true; }
                if (lv == "MNOM") p.Warn($"{proc}: multiple nominal scaling is fitted as single nominal.");
                Flush(lv switch { "NOMI" or "SPNOM" or "MNOM" => Level.Nominal, "NUME" => Level.Numerical, "ORDI" or "SPORD" => Level.Ordinal, _ => defaultLevel });
                i = close < 0 ? t.Count : close;
                continue;
            }
            if (t[i].Kind != TokenKind.Identifier) continue;
            int pos = i;
            var list = VarList.Resolve(ds, t, ref pos);
            if (list.Count == 0) throw new SyntaxException($"{proc}: variable {t[i].Text} on ANALYSIS does not exist.");
            pending.AddRange(list);
            i = pos - 1;
        }
        Flush(defaultLevel);
        if (vars.Count == 0) vars = specs.Select(x => x.V).ToList();
        foreach (var sp in specs)
            if (!vars.Contains(sp.V)) throw new SyntaxException($"{proc}: {sp.V.Name} on ANALYSIS is not on the VARIABLES list.");
        return (vars, specs);
    }

    /// <summary>Codes a variable into categories; DISCRETIZATION=var(RANKING | GROUPING NCAT=n | MULTIPLYING) is honored.</summary>
    private static Coded Code(Session s, Command c, Variable v, Level level, List<int> rows)
    {
        string mode = "";
        int ncat = 7;
        if (c.Sub("DISCRETIZATION") is { } disc)
        {
            var t = disc.Tokens;
            for (int i = 0; i < t.Count; i++)
                if (t[i].Kind == TokenKind.Identifier && s.Dataset.Find(t[i].Text) is { } dv && i + 1 < t.Count && t[i + 1].IsPunct("("))
                {
                    int close = t.FindIndex(i, x => x.IsPunct(")"));
                    var inner = t.Skip(i + 2).Take(close - i - 2).ToList();
                    if (dv == v)
                    {
                        mode = inner.FirstOrDefault().Text?.ToUpperInvariant() ?? "";
                        ncat = (int)(KeyValues.Number(inner, "NCAT") ?? 7);
                    }
                    i = close;
                }
        }
        if (v.IsString)
        {
            var cats = Categories(s, v, rows);
            var keys = cats.Select(KeyOf).ToList();
            return new Coded(v, level, rows.Select(r => keys.FindIndex(k => Equals(k, Key(s, v, r)))).ToArray(),
                Enumerable.Range(1, cats.Count).Select(x => (double)x).ToArray(), cats.Select(k => k.Label).ToArray());
        }
        var x = rows.Select(r => Num(s, v, r)).ToArray();
        if (mode == "GROUPING")
        {
            double lo = x.Min(), hi = x.Max(), w = (hi - lo) / ncat;
            var g = x.Select(z => w <= 0 ? 1.0 : M.Clamp(M.Floor((z - lo) / w), 0, ncat - 1) + 1).ToArray();
            var used = g.Distinct().OrderBy(z => z).ToList();
            return new Coded(v, level, g.Select(z => used.IndexOf(z)).ToArray(), used.ToArray(), used.Select(z => $"{lo + (z - 1) * w:0.###} – {lo + z * w:0.###}").ToArray());
        }
        if (mode == "MULTIPLYING") x = x.Select(z => M.Round(z * 10)).ToArray();
        var distinct = x.Distinct().OrderBy(z => z).ToList();
        var codes = x.Select(z => distinct.BinarySearch(z)).ToArray();
        var values = mode == "RANKING" ? Enumerable.Range(1, distinct.Count).Select(z => (double)z).ToArray() : distinct.ToArray();
        return new Coded(v, level, codes, values, distinct.Select(z => Session.FormatValue(v, mode == "MULTIPLYING" ? z / 10 : z)).ToArray());
    }

    private static string LevelName(Level l) => l switch { Level.Nominal => "Nominal", Level.Ordinal => "Ordinal", _ => "Numeric" };

    private static void QuantTable(OutputProcedure p, Coded v)
    {
        var t = p.Add(new PivotTable($"Quantifications: {v.V.DisplayName}"));
        t.CornerLabels.Add("Category");
        t.Headers("Frequency", "Quantification");
        for (int k = 0; k < v.K; k++) t.AddRow(v.Labels[k], Cell.Count(v.Counts[k]), Cell.Num(v.Q[k], 3));
        t.Footnotes.Add($"Optimal Scaling Level: {LevelName(v.Level)}.");
    }

    private static Matrix<double> Corr(IReadOnlyList<double[]> cols)
    {
        int m = cols.Count, n = cols[0].Length;
        var z = cols.Select(col =>
        {
            double mean = col.Average(), sd = M.Sqrt(col.Sum(x => (x - mean) * (x - mean)) / n);
            return col.Select(x => sd > 0 ? (x - mean) / sd : 0).ToArray();
        }).ToArray();
        return Matrix<double>.Build.Dense(m, m, (a, b) => z[a].Select((x, i) => x * z[b][i]).Sum() / n);
    }

    private static void CorrTable(OutputProcedure p, string title, IReadOnlyList<Coded> vars, Matrix<double> r, bool eigen)
    {
        var t = p.Add(new PivotTable(title));
        t.Headers(vars.Select(v => v.V.DisplayName).ToArray());
        for (int a = 0; a < vars.Count; a++) t.AddRow(vars[a].V.DisplayName, Enumerable.Range(0, vars.Count).Select(b => Cell.Num(r[a, b], 3)).ToArray());
        if (eigen)
        {
            var ev = r.Evd(Symmetricity.Symmetric).EigenValues.Select(e => e.Real).OrderByDescending(e => e).ToArray();
            var row = t.AddRow("Eigenvalue", ev.Select(e => Cell.Num(e, 3)).ToArray());
            row.GroupStart = true;
        }
    }

    private static int Iterations(Command c, out double crit)
    {
        crit = c.Sub("CRITITER")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Number).Number is { } cr and > 0 ? cr : 0.00001;
        return c.Sub("MAXITER")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Number).Number is { } mi and > 0 ? (int)mi : 100;
    }

    // ---- CATREG ---------------------------------------------------------------------------------

    private static void Catreg(Session s, Command c, OutputProcedure p)
    {
        const string proc = "CATREG";
        var ds = s.Dataset;
        var (vars, specs) = Parse(s, c, proc, Level.Ordinal, p);
        var depSpecs = specs.Where(x => !x.AfterWith).ToList();
        var indSpecs = specs.Where(x => x.AfterWith).ToList();
        if (depSpecs.Count != 1 || indSpecs.Count == 0) throw new SyntaxException($"{proc}: ANALYSIS must name one dependent variable, then WITH and the independent variables.");
        if (c.Sub("REGULARIZATION") is { } reg && !reg.Has("NONE")) p.Warn($"{proc}: regularization (ridge, lasso, elastic net) is not supported; an unregularized model is fitted.");
        if (c.Sub("RESAMPLE") is { } rs && !rs.Has("NONE")) p.Warn($"{proc}: resampling (cross-validation, bootstrap) is not supported.");
        if (c.Sub("INITIAL") is { } ini && ini.Has("MULTISTART")) p.Warn($"{proc}: multiple systematic starts are not supported; a numerical start is used.");

        var all = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        var used = specs.Select(x => x.V).ToList();
        var rows = all.Where(r => used.All(v => !s.IsMissing(v, r) && !(v.IsString && ds.GetString(v)[r].Trim().Length == 0))).ToList();
        int n = rows.Count;
        if (n < indSpecs.Count + 3) { p.Warn($"{proc}: there are too few valid cases."); return; }
        var y = Code(s, c, depSpecs[0].V, depSpecs[0].Level, rows);
        var xs = indSpecs.Select(sp => Code(s, c, sp.V, sp.Level, rows)).ToList();
        int m = xs.Count;
        foreach (var v in xs.Prepend(y)) v.Q = Normalize(v.Values, v.Counts);
        int maxIter = Iterations(c, out double crit);

        double[] B = new double[m];
        double r2 = 0, prev = double.NegativeInfinity;
        int iter = 0;
        double[] Ols(double[] target)
        {
            var X = Matrix<double>.Build.Dense(n, m, (i, j) => xs[j].Q[xs[j].Codes[i]]);
            var xtx = X.TransposeThisAndMultiply(X);
            var b = xtx.Solve(X.TransposeThisAndMultiply(Vector<double>.Build.DenseOfArray(target)));
            return b.Select(z => double.IsFinite(z) ? z : 0).ToArray();
        }
        double Fit()
        {
            var ys = y.Scores;
            double sse = 0;
            for (int i = 0; i < n; i++)
            {
                double z = 0;
                for (int j = 0; j < m; j++) z += B[j] * xs[j].Q[xs[j].Codes[i]];
                sse += (ys[i] - z) * (ys[i] - z);
            }
            return 1 - sse / n;
        }
        B = Ols(y.Scores);
        bool anyOptimal = xs.Prepend(y).Any(v => v.Level != Level.Numerical);
        for (iter = 1; iter <= maxIter && anyOptimal; iter++)
        {
            var ys = y.Scores;
            var pred = new double[n];
            for (int i = 0; i < n; i++) for (int j = 0; j < m; j++) pred[i] += B[j] * xs[j].Q[xs[j].Codes[i]];
            for (int j = 0; j < m; j++)
            {
                var u = new double[n];
                for (int i = 0; i < n; i++) u[i] = ys[i] - pred[i] + B[j] * xs[j].Q[xs[j].Codes[i]];
                if (xs[j].Level != Level.Numerical)
                {
                    var tilde = CategoryMeans(xs[j], u);
                    var q = Restrict(xs[j], tilde);
                    for (int i = 0; i < n; i++) pred[i] -= B[j] * xs[j].Q[xs[j].Codes[i]];
                    xs[j].Q = q;
                    B[j] = Enumerable.Range(0, n).Sum(i => q[xs[j].Codes[i]] * u[i]) / n;
                    for (int i = 0; i < n; i++) pred[i] += B[j] * xs[j].Q[xs[j].Codes[i]];
                }
                else
                {
                    double bj = Enumerable.Range(0, n).Sum(i => xs[j].Q[xs[j].Codes[i]] * u[i]) / n;
                    for (int i = 0; i < n; i++) pred[i] += (bj - B[j]) * xs[j].Q[xs[j].Codes[i]];
                    B[j] = bj;
                }
            }
            if (y.Level != Level.Numerical) y.Q = Restrict(y, CategoryMeans(y, pred));
            B = Ols(y.Scores);
            r2 = Fit();
            if (r2 - prev < crit && iter > 1) break;
            prev = r2;
        }
        if (!anyOptimal) iter = 0;
        r2 = Fit();
        var Xm = Matrix<double>.Build.Dense(n, m, (i, j) => xs[j].Q[xs[j].Codes[i]]);
        var R = Xm.TransposeThisAndMultiply(Xm) / n;
        var Rinv = R.Inverse();
        var ry = Enumerable.Range(0, m).Select(j => Enumerable.Range(0, n).Sum(i => Xm[i, j] * y.Scores[i]) / n).ToArray();
        int dfReg = xs.Sum(Df), dfRes = n - 1 - dfReg;

        var print = c.Sub("PRINT");
        bool Pr(string k, bool def) => print == null ? def : print.Has(k);
        var ms = p.Add(new PivotTable("Model Summary"));
        ms.Headers("Multiple R", "R Square", "Adjusted R Square", "Apparent Prediction Error");
        ms.AddRow("Standardized Data", Cell.Num(M.Sqrt(M.Max(r2, 0)), 3), Cell.Num(r2, 3), Cell.Num(1 - (1 - r2) * (n - 1) / M.Max(1, dfRes), 3), Cell.Num(1 - r2, 3));
        ms.Footnotes.Add($"Dependent Variable: {y.V.DisplayName}. Predictors: {string.Join(" ", xs.Select(v => v.V.DisplayName))}.");
        ms.Footnotes.Add(iter > 0 ? $"Converged after {M.Min(iter, maxIter)} iteration(s) (criterion {crit:G3}). Cases with missing values were excluded listwise." : "All variables are numerical: no iterations were needed. Cases with missing values were excluded listwise.");

        if (Pr("ANOVA", true))
        {
            var at = p.Add(new PivotTable("ANOVA"));
            at.Headers("Sum of Squares", "df", "Mean Square", "F", "Sig.");
            double ssr = n * r2, sse = n * (1 - r2), f = ssr / dfReg / (sse / dfRes);
            at.AddRow("Regression", Cell.Num(ssr, 3), Cell.Count(dfReg), Cell.Num(ssr / dfReg, 3), Cell.Num(f, 3), Cell.Sig(dfRes > 0 ? 1 - FisherSnedecor.CDF(dfReg, dfRes, f) : double.NaN));
            at.AddRow("Residual", Cell.Num(sse, 3), Cell.Count(dfRes), Cell.Num(sse / dfRes, 3), Cell.Empty, Cell.Empty);
            at.AddRow("Total", Cell.Num(n, 3), Cell.Count(n - 1), Cell.Empty, Cell.Empty, Cell.Empty);
        }
        if (Pr("COEFF", true))
        {
            var ct = p.Add(new PivotTable("Coefficients"));
            ct.HeaderRow(new HeaderCell("Standardized Coefficients", 2), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""));
            ct.Headers("Beta", "Std. Error", "df", "F", "Sig.");
            for (int j = 0; j < m; j++)
            {
                double se = M.Sqrt((1 - r2) / M.Max(1, dfRes) * Rinv[j, j]);
                double f = (B[j] / se) * (B[j] / se);
                int dfj = Df(xs[j]);
                ct.AddRow(xs[j].V.DisplayName, Cell.Num(B[j], 3), Cell.Num(se, 3), Cell.Count(dfj), Cell.Num(f, 3), Cell.Sig(dfRes > 0 ? 1 - FisherSnedecor.CDF(dfj, dfRes, f) : double.NaN));
            }
            ct.Footnotes.Add("Standard errors are those of least squares on the transformed variables.");

            var R0 = Corr(xs.Select(v => v.Codes.Select(k => v.Values[k]).ToArray()).ToList());
            Matrix<double>? R0inv = null;
            try { R0inv = R0.Inverse(); } catch (Exception) { }
            var tt = p.Add(new PivotTable("Correlations and Tolerance"));
            tt.HeaderRow(new HeaderCell("Correlations", 3), new HeaderCell(""), new HeaderCell("Tolerance", 2));
            tt.Headers("Zero-Order", "Partial", "Part", "Importance", "After Transformation", "Before Transformation");
            for (int j = 0; j < m; j++)
            {
                double tol = 1 / Rinv[j, j], part = B[j] * M.Sqrt(tol), partial = part / M.Sqrt(M.Max(1e-300, 1 - r2 + part * part));
                tt.AddRow(xs[j].V.DisplayName, Cell.Num(ry[j], 3), Cell.Num(partial, 3), Cell.Num(part, 3), Cell.Num(r2 > 0 ? B[j] * ry[j] / r2 : double.NaN, 3),
                    Cell.Num(tol, 3), R0inv != null ? Cell.Num(1 / R0inv[j, j], 3) : Cell.Empty);
            }
            tt.Footnotes.Add("Importance is Pratt's measure: beta times the zero-order correlation, divided by R square.");
        }
        if (Pr("OCORR", false)) CorrTable(p, "Correlations Original Variables", xs, Corr(xs.Select(v => v.Codes.Select(k => v.Values[k]).ToArray()).ToList()), true);
        if (Pr("CORR", false)) CorrTable(p, "Correlations Transformed Variables", xs, R, true);
        if (print?.Has("QUANT") == true)
        {
            int at = print.Tokens.FindIndex(t => t.Is("QUANT"));
            var list = at + 1 < print.Tokens.Count && print.Tokens[at + 1].IsPunct("(") ? VarList.Resolve(ds, print.Tokens.Skip(at + 2).TakeWhile(t => !t.IsPunct(")")).ToList()) : used;
            foreach (var v in xs.Prepend(y).Where(v => list.Contains(v.V))) QuantTable(p, v);
        }

        // SAVE PRED RES TRDATA.
        if (c.Sub("SAVE") is { } save)
        {
            var adds = new List<(Variable, Column)>();
            double[] Col(Func<int, double> f) { var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray(); for (int i = 0; i < n; i++) col[rows[i]] = f(i); return col; }
            double Pred(int i) => Enumerable.Range(0, m).Sum(j => B[j] * xs[j].Q[xs[j].Codes[i]]);
            if (save.Has("PRED")) adds.Add((new Variable(KeyValues.FreeName(ds, "PRE1")) { Label = $"Predicted values of {y.V.DisplayName}", Decimals = 5 }, new NumericColumn(Col(Pred))));
            if (save.Has("RES")) adds.Add((new Variable(KeyValues.FreeName(ds, "RES1")) { Label = $"Residuals of {y.V.DisplayName}", Decimals = 5 }, new NumericColumn(Col(i => y.Q[y.Codes[i]] - Pred(i)))));
            if (save.Has("TRDATA"))
                foreach (var (v, j) in xs.Prepend(y).Select((v, j) => (v, j)))
                    adds.Add((new Variable(KeyValues.FreeName(ds, $"TRA{j + 1}_1")) { Label = $"Transformed {v.V.DisplayName}", Decimals = 5 }, new NumericColumn(Col(i => v.Q[v.Codes[i]]))));
            if (adds.Count > 0) s.Editor.Transform(proc, () => { foreach (var (v, col) in adds) ds.InsertVariable(ds.VariableCount, v, col); });
        }
    }

    // ---- CATPCA ---------------------------------------------------------------------------------

    private static void Catpca(Session s, Command c, OutputProcedure p)
    {
        const string proc = "CATPCA";
        var ds = s.Dataset;
        var (vars, specs) = Parse(s, c, proc, Level.Ordinal, p);
        if (specs.Count < 2) throw new SyntaxException($"{proc}: at least two analysis variables are required.");
        int dim = (int)(c.Sub("DIMENSION")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Number).Number ?? 2);
        if (dim < 1 || dim > specs.Count) throw new SyntaxException($"{proc}: DIMENSION must be between 1 and the number of variables.");
        if (c.Sub("ROTATION") is { } rot && !rot.Has("NOROTATE")) p.Warn($"{proc}: rotation is not supported; unrotated loadings are shown.");
        if (c.Sub("RESAMPLE") is { } rs && !rs.Has("NONE")) p.Warn($"{proc}: bootstrap resampling is not supported.");
        string norm = c.Sub("NORMALIZATION")?.Tokens.FirstOrDefault().Text?.ToUpperInvariant() ?? "VPRINCIPAL";

        var all = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        var used = specs.Select(x => x.V).ToList();
        var rows = all.Where(r => used.All(v => !s.IsMissing(v, r) && !(v.IsString && ds.GetString(v)[r].Trim().Length == 0))).ToList();
        int n = rows.Count;
        if (n <= used.Count) { p.Warn($"{proc}: there are too few valid cases."); return; }
        var vs = specs.Select(sp => Code(s, c, sp.V, sp.Level, rows)).ToList();
        int mv = vs.Count;
        foreach (var v in vs) v.Q = Normalize(v.Values, v.Counts);
        int maxIter = Iterations(c, out double crit);

        (double[] Eig, Matrix<double> Vec) Pca()
        {
            var Rm = Corr(vs.Select(v => v.Scores).ToList());
            var evd = Rm.Evd(Symmetricity.Symmetric);
            var order = Enumerable.Range(0, mv).OrderByDescending(i => evd.EigenValues[i].Real).ToArray();
            var vec = Matrix<double>.Build.Dense(mv, mv, (a, b) => evd.EigenVectors[a, order[b]]);
            return (order.Select(i => evd.EigenValues[i].Real).ToArray(), vec);
        }
        double Vaf(double[] e) => e.Take(dim).Sum();
        var (eig, vecs) = Pca();
        double prev = Vaf(eig);
        int iter = 0;
        bool anyOptimal = vs.Any(v => v.Level != Level.Numerical);
        for (iter = 1; iter <= maxIter && anyOptimal; iter++)
        {
            // Object scores X (standardized), loadings a_j = corr(q_j, X).
            var Z = vs.Select(v => v.Scores).ToList();
            var X = new double[n, dim];
            for (int d = 0; d < dim; d++)
                for (int i = 0; i < n; i++)
                {
                    double sc = 0;
                    for (int j = 0; j < mv; j++) sc += Z[j][i] * vecs[j, d];
                    X[i, d] = sc / M.Sqrt(M.Max(eig[d], 1e-300));
                }
            foreach (var v in vs.Where(v => v.Level != Level.Numerical))
            {
                var sc = v.Scores;
                var a = Enumerable.Range(0, dim).Select(d => Enumerable.Range(0, n).Sum(i => sc[i] * X[i, d]) / n).ToArray();
                double aa = a.Sum(x => x * x);
                if (aa <= 1e-300) continue;
                var proj = Enumerable.Range(0, n).Select(i => Enumerable.Range(0, dim).Sum(d => X[i, d] * a[d]) / aa).ToArray();
                v.Q = Restrict(v, CategoryMeans(v, proj));
            }
            (eig, vecs) = Pca();
            double now = Vaf(eig);
            if (M.Abs(now - prev) < crit) { prev = now; break; }
            prev = now;
        }
        if (!anyOptimal) iter = 0;

        // Loadings and object scores; each dimension is oriented so that its loadings sum to a positive value.
        var load = Matrix<double>.Build.Dense(mv, dim, (j, d) => vecs[j, d] * M.Sqrt(M.Max(eig[d], 0)));
        for (int d = 0; d < dim; d++)
            if (load.Column(d).Sum() < 0) { load.SetColumn(d, -load.Column(d)); vecs.SetColumn(d, -vecs.Column(d)); }
        var scores = vs.Select(v => v.Scores).ToList();
        var obj = new double[n, dim];
        for (int d = 0; d < dim; d++)
            for (int i = 0; i < n; i++)
            {
                double sc = 0;
                for (int j = 0; j < mv; j++) sc += scores[j][i] * vecs[j, d];
                obj[i, d] = sc / M.Sqrt(M.Max(eig[d], 1e-300)) * (norm switch { "OPRINCIPAL" => M.Sqrt(eig[d]), "SYMMETRICAL" => M.Pow(eig[d], 0.25), _ => 1 });
            }

        var print = c.Sub("PRINT");
        bool Pr(string k, bool def) => print == null ? def : print.Has(k);
        var ms = p.Add(new PivotTable("Model Summary"));
        ms.CornerLabels.Add("Dimension");
        ms.HeaderRow(new HeaderCell(""), new HeaderCell("Variance Accounted For", 2));
        ms.Headers("Cronbach's Alpha", "Total (Eigenvalue)", "% of Variance");
        double Alpha(double l) => mv > 1 && l > 0 ? mv * (l - 1) / ((mv - 1) * l) : double.NaN;
        for (int d = 0; d < dim; d++) ms.AddRow((d + 1).ToString(), Cell.Num(Alpha(eig[d]), 3), Cell.Num(eig[d], 3), Cell.Num(100 * eig[d] / mv, 3));
        double tot = eig.Take(dim).Sum();
        ms.AddRow("Total", Cell.Num(Alpha(tot), 3).WithMarker("a"), Cell.Num(tot, 3), Cell.Num(100 * tot / mv, 3)).GroupStart = true;
        ms.Footnotes.Add("a. Total Cronbach's Alpha is based on the total eigenvalue.");
        ms.Footnotes.Add((iter > 0 ? $"Converged after {M.Min(iter, maxIter)} iteration(s). " : "All variables are numerical: the solution equals principal components of the correlation matrix. ") + "Cases with missing values were excluded listwise.");

        if (Pr("LOADING", true))
        {
            var lt = p.Add(new PivotTable("Component Loadings"));
            lt.HeaderRow(new HeaderCell("Dimension", dim));
            lt.Headers(Enumerable.Range(1, dim).Select(d => d.ToString()).ToArray());
            for (int j = 0; j < mv; j++) lt.AddRow(vs[j].V.DisplayName, Enumerable.Range(0, dim).Select(d => Cell.Num(load[j, d], 3)).ToArray());
            lt.Footnotes.Add($"Variable Principal Normalization{(norm == "VPRINCIPAL" ? "" : " is used for the loadings; object scores use " + norm)}.");
        }
        if (Pr("VAF", false))
        {
            var vt = p.Add(new PivotTable("Variance Accounted For"));
            vt.HeaderRow(new HeaderCell("Dimension", dim), new HeaderCell(""));
            vt.Headers(Enumerable.Range(1, dim).Select(d => d.ToString()).Append("Total").ToArray());
            for (int j = 0; j < mv; j++)
                vt.AddRow(vs[j].V.DisplayName, Enumerable.Range(0, dim).Select(d => Cell.Num(load[j, d] * load[j, d], 3)).Append(Cell.Num(Enumerable.Range(0, dim).Sum(d => load[j, d] * load[j, d]), 3)).ToArray());
        }
        if (Pr("CORR", true)) CorrTable(p, "Correlations Transformed Variables", vs, Corr(scores), true);
        if (Pr("OCORR", false)) CorrTable(p, "Correlations Original Variables", vs, Corr(vs.Select(v => v.Codes.Select(k => v.Values[k]).ToArray()).ToList()), true);
        if (print?.Has("QUANT") == true)
        {
            int at = print.Tokens.FindIndex(t => t.Is("QUANT"));
            var list = at + 1 < print.Tokens.Count && print.Tokens[at + 1].IsPunct("(") ? VarList.Resolve(ds, print.Tokens.Skip(at + 2).TakeWhile(t => !t.IsPunct(")")).ToList()) : used;
            foreach (var v in vs.Where(v => list.Contains(v.V))) QuantTable(p, v);
        }
        if (print?.Has("OBJECT") == true)
        {
            var ot = p.Add(new PivotTable("Object Scores"));
            ot.CornerLabels.Add("Case Number");
            ot.HeaderRow(new HeaderCell("Dimension", dim));
            ot.Headers(Enumerable.Range(1, dim).Select(d => d.ToString()).ToArray());
            for (int i = 0; i < n; i++) ot.AddRow((rows[i] + 1).ToString(), Enumerable.Range(0, dim).Select(d => Cell.Num(obj[i, d], 3)).ToArray());
        }

        if (c.Sub("SAVE") is { } save)
        {
            var adds = new List<(Variable, Column)>();
            double[] Col(Func<int, double> f) { var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray(); for (int i = 0; i < n; i++) col[rows[i]] = f(i); return col; }
            if (save.Has("OBJECT"))
                for (int d = 0; d < dim; d++) { int dd = d; adds.Add((new Variable(KeyValues.FreeName(ds, $"OBSCO{d + 1}_1")) { Label = $"Object scores dimension {d + 1}", Decimals = 5 }, new NumericColumn(Col(i => obj[i, dd])))); }
            if (save.Has("TRDATA"))
                for (int j = 0; j < mv; j++) { var v = vs[j]; adds.Add((new Variable(KeyValues.FreeName(ds, $"TRA{j + 1}_1")) { Label = $"Transformed {v.V.DisplayName}", Decimals = 5 }, new NumericColumn(Col(i => v.Q[v.Codes[i]])))); }
            if (adds.Count > 0) s.Editor.Transform(proc, () => { foreach (var (v, col) in adds) ds.InsertVariable(ds.VariableCount, v, col); });
        }
    }
}
