using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>QUANTILE REGRESSION: linear models for conditional quantiles (main effects of factors and covariates).</summary>
public static class QuantileRegression
{
    public static void RegisterAll() => Session.Register("QUANTILE REGRESSION", "Quantile Regression", Run);

    internal static List<double> Quantiles(IReadOnlyList<Token> tokens)
    {
        var list = new List<double>();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != TokenKind.Number) continue;
            double v = tokens[i].Number;
            if (i + 2 < tokens.Count && tokens[i + 1].Is("TO") && tokens[i + 2].Kind == TokenKind.Number)
            {
                double to = tokens[i + 2].Number, by = 0.1;
                i += 2;
                if (i + 2 < tokens.Count && tokens[i + 1].Is("BY") && tokens[i + 2].Kind == TokenKind.Number) { by = tokens[i + 2].Number; i += 2; }
                if (!(by > 0)) throw new SyntaxException("QUANTILE REGRESSION: the BY step of QUANTILE must be positive.");
                for (double q = v; q <= to + 1e-9; q += by) list.Add(M.Round(q, 10));
            }
            else list.Add(v);
        }
        return list;
    }

    /// <summary>Bandwidth (in probability units) of Bofinger (1975) or Hall and Sheather (1988).</summary>
    internal static double Bandwidth(int n, double tau, bool hallSheather, double alpha = 0.05)
    {
        double x = Normal.InvCDF(0, 1, tau), f = Normal.PDF(0, 1, x);
        if (hallSheather)
            return M.Pow(n, -1.0 / 3) * M.Pow(Normal.InvCDF(0, 1, 1 - alpha / 2), 2.0 / 3) * M.Pow(1.5 * f * f / (2 * x * x + 1), 1.0 / 3);
        return M.Pow(n, -0.2) * M.Pow(4.5 * M.Pow(f, 4) / M.Pow(2 * x * x + 1, 2), 0.2);
    }

    /// <summary>Quantile with linear interpolation between order statistics (definition 7 of Hyndman and Fan).</summary>
    internal static double Quantile7(double[] sorted, double prob)
    {
        double h = (sorted.Length - 1) * prob;
        int lo = (int)M.Floor(h);
        if (lo >= sorted.Length - 1) return sorted[^1];
        return sorted[lo] + (h - lo) * (sorted[lo + 1] - sorted[lo]);
    }

    /// <summary>
    /// Covariance of the estimates. IID: tau (1 - tau) s^2 (X'X)^-1 with the sparsity s estimated by the difference quotient
    /// of residual quantiles at tau +- h. Otherwise the Powell kernel sandwich tau (1 - tau) (X'FX)^-1 X'X (X'FX)^-1.
    /// </summary>
    internal static Matrix<double> Covariance(double[][] X, double[] resid, double tau, bool iid, bool hallSheather)
    {
        int n = resid.Length;
        var Xm = Matrix<double>.Build.DenseOfRowArrays(X);
        var xtx = Xm.TransposeThisAndMultiply(Xm);
        double h = Bandwidth(n, tau, hallSheather);
        if (tau - h <= 0 || tau + h >= 1) throw new SyntaxException($"QUANTILE REGRESSION: the bandwidth is too large for quantile {tau}; use more cases or a less extreme quantile.");
        var sorted = resid.OrderBy(v => v).ToArray();
        if (iid)
        {
            double sparsity = (Quantile7(sorted, tau + h) - Quantile7(sorted, tau - h)) / (2 * h);
            return xtx.Inverse() * (tau * (1 - tau) * sparsity * sparsity);
        }
        double mean = resid.Average();
        double sd = M.Sqrt(resid.Sum(v => (v - mean) * (v - mean)) / (n - 1));
        double iqr = Quantile7(sorted, 0.75) - Quantile7(sorted, 0.25);
        double hk = (Normal.InvCDF(0, 1, tau + h) - Normal.InvCDF(0, 1, tau - h)) * M.Min(sd, iqr / 1.34);
        var F = Xm.Clone();
        for (int i = 0; i < n; i++) F.SetRow(i, Xm.Row(i) * (Normal.PDF(0, 1, resid[i] / hk) / hk));
        var inv = Xm.TransposeThisAndMultiply(F).Inverse();
        return inv * xtx * inv * (tau * (1 - tau));
    }

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        const string proc = "QUANTILE REGRESSION";
        var spec = AdvancedRegression.ParseCatSpec(s, c, proc);
        RequireNumeric([spec.Dep], proc);
        var crit = c.Sub("CRITERIA")?.Tokens ?? [];
        var taus = Quantiles(AdvancedRegression.ValueOf(crit, "QUANTILE"));
        if (taus.Count == 0) taus = [0.5];
        if (taus.Any(t => t <= 0 || t >= 1)) throw new SyntaxException($"{proc}: QUANTILE values must be between 0 and 1.");
        bool iid = !AdvancedRegression.ValueOf(crit, "IID").Any(t => t.Is("FALSE"));
        bool hs = AdvancedRegression.ValueOf(crit, "BANDWIDTH").Any(t => t.Is("HALL_SHEATHER"));
        double level = AdvancedRegression.Numbers(AdvancedRegression.ValueOf(crit, "CILEVEL")).FirstOrDefault(95);
        var model = c.Sub("MODEL")?.Tokens ?? [];
        bool intercept = !AdvancedRegression.ValueOf(model, "INTERCEPT").Any(t => t.Is("FALSE"));
        if (AdvancedRegression.ValueOf(model, "REGWGT").Count > 0) throw new SyntaxException($"{proc}: REGWGT (regression weights) is not supported in this version.");
        var print = c.Sub("PRINT");
        bool printCov = print?.Has("COVB") == true, printCorr = print?.Has("CORB") == true, printParams = print?.Has("NONE") != true;
        var save = c.Sub("SAVE");
        if (s.WeightVariable != null) p.Warn($"{proc}: case weights are ignored.");

        // Effects: model terms if given (main effects only), otherwise all factors then covariates.
        var termVars = model.Where(t => t.Kind == TokenKind.Identifier && s.Dataset.Find(t.Text) is not null).Select(t => s.Dataset.Find(t.Text)!).ToList();
        var allVars = spec.Factors.Concat(spec.Covariates).ToList();
        var used = termVars.Count > 0 ? termVars : allVars;
        foreach (var v in used)
            if (!allVars.Contains(v)) throw new SyntaxException($"{proc}: model term {v.Name} is not a factor or covariate.");

        ForEachGroup(s, p, g =>
        {
            var rows = Listwise(s, g.Rows, allVars.Append(spec.Dep));
            var effects = used.Select(v => new AdvancedRegression.Effect(v, spec.Factors.Contains(v) ? Categories(s, v, rows) : null)).ToList();
            var names = new List<string>();
            if (intercept) names.Add("(Intercept)");
            foreach (var e in effects)
            {
                if (e.Cats == null) names.Add(e.Name);
                else for (int k = 0; k < e.Cats.Count - 1; k++) names.Add(AdvancedRegression.ParamName(e, e.Cats[k]));
            }
            var X = rows.Select(r => (intercept ? new[] { 1.0 } : []).Concat(AdvancedRegression.DesignRow(s, effects, r)).ToArray()).ToArray();
            var y = rows.Select(r => Num(s, spec.Dep, r)).ToArray();
            int n = y.Length, k0 = names.Count;
            if (k0 == 0) throw new SyntaxException($"{proc}: the model has no parameters.");
            if (n <= k0) throw new SyntaxException($"{proc}: there are not enough valid cases ({n}) for {k0} parameters.");

            var info = p.Add(new PivotTable("Model Information"));
            info.Headers("Value");
            info.AddRow("Dependent Variable", Cell.Of(spec.Dep.DisplayName));
            info.AddRow("Valid Cases", Cell.Count(n));
            info.AddRow("Excluded Cases", Cell.Count(g.Rows.Count - n));
            info.AddRow("Covariance Estimation", Cell.Of(iid ? "Assumes IID errors" : "Robust (Powell kernel)"));
            info.AddRow("Bandwidth Method", Cell.Of(hs ? "Hall-Sheather" : "Bofinger"));

            var saved = new List<(string, string, double[], int)>();
            foreach (double tau in taus)
            {
                double[] b;
                try { b = QuantileFit.Fit(X, y, tau); }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                { throw new SyntaxException($"{proc}: the design matrix is singular; remove redundant predictors."); }
                var resid = y.Select((v, i) => v - X[i].Select((x, j) => x * b[j]).Sum()).ToArray();
                var cov = Covariance(X, resid, tau, iid, hs);
                string tq = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Quantile = {tau:0.###}");

                // Koenker-Machado pseudo R squared against the intercept-only (unconditional quantile) model.
                var ys = y.OrderBy(v => v).ToArray();
                double q0 = ys[M.Clamp((int)M.Ceiling(n * tau) - 1, 0, n - 1)];
                double v1 = resid.Sum(u => QuantileFit.Check(u, tau)), v0 = y.Sum(u => QuantileFit.Check(u - q0, tau));
                var mq = p.Add(new PivotTable($"Model Quality ({tq})"));
                mq.Headers("Value");
                mq.AddRow("Pseudo R Squared", Cell.Num(intercept ? 1 - v1 / v0 : double.NaN, 3));
                mq.AddRow("Mean Absolute Error (MAE)", Cell.Num(resid.Average(M.Abs), 4));

                int df = n - k0;
                double tcrit = StudentT.InvCDF(0, 1, df, 1 - (1 - level / 100) / 2);
                if (printParams)
                {
                    var pe = p.Add(new PivotTable($"Parameter Estimates ({tq})"));
                    pe.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"{level:0.#}% Confidence Interval", 2));
                    pe.Headers("Coefficient", "Std. Error", "t", "df", "Sig.", "Lower Bound", "Upper Bound");
                    for (int j = 0; j < k0; j++)
                    {
                        double se = M.Sqrt(cov[j, j]), t = b[j] / se;
                        pe.AddRow(names[j], Cell.Num(b[j], 3), Cell.Num(se, 3), Cell.Num(t, 3), Cell.Count(df),
                            Cell.Sig(2 * (1 - StudentT.CDF(0, 1, df, M.Abs(t)))), Cell.Num(b[j] - tcrit * se, 3), Cell.Num(b[j] + tcrit * se, 3));
                    }
                    pe.Footnotes.Add($"Dependent variable: {spec.Dep.DisplayName}.");
                    pe.Footnotes.Add($"Model: {string.Join(" + ", names)}.");
                }
                if (printCov || printCorr)
                {
                    foreach (bool corr in new[] { printCov ? false : (bool?)null, printCorr ? true : (bool?)null }.OfType<bool>())
                    {
                        var m = p.Add(new PivotTable($"{(corr ? "Correlations" : "Covariances")} of Parameter Estimates ({tq})"));
                        m.Headers(names.ToArray());
                        for (int i = 0; i < k0; i++)
                            m.AddRow(names[i], Enumerable.Range(0, k0).Select(j => Cell.Num(corr ? cov[i, j] / M.Sqrt(cov[i, i] * cov[j, j]) : cov[i, j], 3)).ToArray());
                    }
                }
                if (save != null)
                {
                    string suffix = taus.Count > 1 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $" at quantile {tau:0.###}") : "";
                    var all = s.Dataset.CaseCount;
                    double[] Column(Func<int, double> f)
                    {
                        var col = Enumerable.Repeat(double.NaN, all).ToArray();
                        for (int i = 0; i < n; i++) col[rows[i]] = f(i);
                        return col;
                    }
                    if (save.Has("PRED")) saved.Add(("PRED", $"Predicted value{suffix}", Column(i => y[i] - resid[i]), Dec(spec.Dep, 2)));
                    if (save.Has("RESID")) saved.Add(("RESID", $"Residual{suffix}", Column(i => resid[i]), Dec(spec.Dep, 2)));
                    if (save.Has("CIPREDL") || save.Has("CIPREDU"))
                    {
                        double[] Se(int i) => [M.Sqrt(Enumerable.Range(0, k0).Sum(a => Enumerable.Range(0, k0).Sum(bb => X[i][a] * cov[a, bb] * X[i][bb])))];
                        if (save.Has("CIPREDL")) saved.Add(("CIPREDL", $"Lower bound of predicted value{suffix}", Column(i => y[i] - resid[i] - tcrit * Se(i)[0]), Dec(spec.Dep, 2)));
                        if (save.Has("CIPREDU")) saved.Add(("CIPREDU", $"Upper bound of predicted value{suffix}", Column(i => y[i] - resid[i] + tcrit * Se(i)[0]), Dec(spec.Dep, 2)));
                    }
                }
            }
            if (saved.Count > 0)
            {
                var named = new List<(string, string, double[], int)>();
                foreach (var (stem, label, data, dec) in saved)
                {
                    string name = ClassifyProcedures.FreeName(s.Dataset, stem);
                    while (named.Any(x => x.Item1 == name)) name = ClassifyProcedures.FreeName(s.Dataset, stem, int.Parse(name[(name.LastIndexOf('_') + 1)..]) + 1);
                    named.Add((name, label, data, dec));
                }
                ClassifyProcedures.SaveColumns(s, proc, named);
            }
        });
    }
}
