using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// MVA (Missing Value Analysis): univariate statistics with missing counts and extremes, separate-variance t tests,
/// tabulated missing patterns, the mismatch matrix, listwise and pairwise estimates, and EM estimates of the means and
/// covariances under multivariate normality with Little's MCAR test.
/// </summary>
public static class MvaProcedure
{
    private const string Proc = "MVA";

    public static void RegisterAll() => Session.Register("MVA", "Missing Value Analysis", Run);

    /// <summary>Result of the EM algorithm: maximum-likelihood means and covariance matrix, and Little's MCAR test.</summary>
    public sealed record EmResult(double[] Mean, double[,] Cov, int Iterations, bool Converged, double Chi2, double Df, double Sig);

    /// <summary>
    /// EM for the multivariate normal with values missing at random (NaN = missing). Cases with every value missing are dropped.
    /// Little's (1988) MCAR statistic: Σ over missing patterns of n_j (ȳ_j − μ_j)' Σ_j⁻¹ (ȳ_j − μ_j), df = Σ p_j − p.
    /// </summary>
    public static EmResult Em(double[][] data, int maxIter = 25, double convergence = 1e-4)
    {
        var rows = data.Where(r => r.Any(x => !double.IsNaN(x))).ToArray();
        int n = rows.Length, p = rows.Length == 0 ? 0 : rows[0].Length;
        var mu = new double[p];
        var sigma = Matrix<double>.Build.Dense(p, p);
        for (int j = 0; j < p; j++)
        {
            var obs = rows.Select(r => r[j]).Where(x => !double.IsNaN(x)).ToArray();
            mu[j] = obs.Length > 0 ? obs.Average() : 0;
            sigma[j, j] = obs.Length > 1 ? obs.Sum(x => (x - mu[j]) * (x - mu[j])) / obs.Length : 1;
            if (!(sigma[j, j] > 0)) sigma[j, j] = 1;
        }
        int iter = 0;
        bool converged = false;
        while (iter < maxIter)
        {
            iter++;
            var t1 = new double[p];
            var t2 = Matrix<double>.Build.Dense(p, p);
            foreach (var r in rows)
            {
                var o = Enumerable.Range(0, p).Where(j => !double.IsNaN(r[j])).ToArray();
                var m = Enumerable.Range(0, p).Where(j => double.IsNaN(r[j])).ToArray();
                var x = (double[])r.Clone();
                var soo = Sub(sigma, o, o);
                var sooInv = soo.Inverse();
                var dev = Vector<double>.Build.Dense(o.Length, k => r[o[k]] - mu[o[k]]);
                var cmm = Matrix<double>.Build.Dense(p, p);
                if (m.Length > 0)
                {
                    var smo = Sub(sigma, m, o);
                    var beta = smo * sooInv;
                    var xm = beta * dev;
                    for (int k = 0; k < m.Length; k++) x[m[k]] = mu[m[k]] + xm[k];
                    var c = Sub(sigma, m, m) - beta * smo.Transpose();
                    for (int a = 0; a < m.Length; a++) for (int b = 0; b < m.Length; b++) cmm[m[a], m[b]] = c[a, b];
                }
                for (int a = 0; a < p; a++)
                {
                    t1[a] += x[a];
                    for (int b = 0; b < p; b++) t2[a, b] += x[a] * x[b] + cmm[a, b];
                }
            }
            var newMu = t1.Select(v => v / n).ToArray();
            var newSigma = Matrix<double>.Build.Dense(p, p, (a, b) => t2[a, b] / n - newMu[a] * newMu[b]);
            double change = 0;
            for (int a = 0; a < p; a++)
            {
                change = M.Max(change, M.Abs(newMu[a] - mu[a]) / M.Sqrt(newSigma[a, a] > 0 ? newSigma[a, a] : 1));
                for (int b = 0; b < p; b++) change = M.Max(change, M.Abs(newSigma[a, b] - sigma[a, b]) / M.Sqrt(M.Max(newSigma[a, a] * newSigma[b, b], 1e-300)));
            }
            mu = newMu;
            sigma = newSigma;
            if (change < convergence) { converged = true; break; }
        }

        // Little's MCAR test.
        double chi2 = 0, df = -p;
        foreach (var grp in rows.GroupBy(r => string.Concat(r.Select(x => double.IsNaN(x) ? '0' : '1'))))
        {
            var o = Enumerable.Range(0, p).Where(j => grp.Key[j] == '1').ToArray();
            if (o.Length == 0) continue;
            int nj = grp.Count();
            var dev = Vector<double>.Build.Dense(o.Length, k => grp.Average(r => r[o[k]]) - mu[o[k]]);
            chi2 += nj * (dev * (Sub(sigma, o, o).Inverse() * dev));
            df += o.Length;
        }
        double sig = df > 0 ? 1 - ChiSquared.CDF(df, chi2) : double.NaN;
        return new EmResult(mu, sigma.ToArray(), iter, converged, chi2, df, sig);
    }

    private static Matrix<double> Sub(Matrix<double> s, int[] r, int[] c) => Matrix<double>.Build.Dense(r.Length, c.Length, (i, j) => s[r[i], c[j]]);

    private static double Quantile(double[] sorted, double q)
    {
        // Tukey hinges, as in the box plot of EXAMINE.
        double pos = q * (sorted.Length - 1);
        int lo = (int)M.Floor(pos);
        return lo + 1 < sorted.Length ? sorted[lo] + (pos - lo) * (sorted[lo + 1] - sorted[lo]) : sorted[lo];
    }

    /// <summary>Key=value pairs inside the parentheses of /EM ( ... ).</summary>
    private static Dictionary<string, double> ParenOptions(List<Token> toks, out int start, out bool outfile)
    {
        var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        outfile = false;
        start = toks.FindIndex(t => t.IsPunct("("));
        if (start < 0) { start = toks.Count; return d; }
        for (int i = start + 1; i < toks.Count && !toks[i].IsPunct(")"); i++)
        {
            if (toks[i].Kind != TokenKind.Identifier) continue;
            string k = toks[i].Text.ToUpperInvariant();
            if (k == "OUTFILE") outfile = true;
            int j = i + 1;
            if (j < toks.Count && toks[j].IsPunct("=")) j++;
            if (j < toks.Count && toks[j].Kind == TokenKind.Number) d[k] = toks[j].Number;
        }
        return d;
    }

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var vars = VarList.Resolve(ds, c.VariablesSpec());
        if (vars.Count == 0) throw new SyntaxException($"{Proc}: specify VARIABLES=.");
        var cats = c.Sub("CATEGORICAL") is { } cs ? VarList.Resolve(ds, cs.Tokens) : [];
        foreach (var v in cats) if (!vars.Contains(v)) vars.Add(v);
        var quant = vars.Where(v => !cats.Contains(v)).ToList();
        foreach (var v in quant) if (v.IsString) throw new SyntaxException($"{Proc}: string variable {v.Name} must be listed on /CATEGORICAL.");
        if (s.WeightVariable != null) p.Warn($"{Proc}: case weights are ignored.");
        foreach (var name in new[] { "CROSSTAB", "DPATTERN", "MPATTERN", "REGRESSION" })
            if (c.HasSub(name)) p.Warn($"{Proc}: /{name} is not supported yet and was ignored.");

        ForEachGroup(s, p, g =>
        {
            var rows = g.Rows.ToList();
            int n = rows.Count;
            if (n == 0) return;
            bool Miss(Variable v, int r) => s.IsMissing(v, r);
            double[][] Matrix(List<Variable> vs) => rows.Select(r => vs.Select(v => Miss(v, r) ? double.NaN : Num(s, v, r)).ToArray()).ToArray();

            // ---- univariate statistics
            if (!c.HasSub("NOUNIVARIATE"))
            {
                var t = p.Add(new PivotTable("Univariate Statistics") { RowLabelLevels = 1 });
                t.HeaderRow(new HeaderCell("", 3), new HeaderCell("Missing", 2), new HeaderCell("No. of Extremes", 2));
                t.Headers("N", "Mean", "Std. Deviation", "Count", "Percent", "Low", "High");
                foreach (var v in vars)
                {
                    var valid = rows.Where(r => !Miss(v, r)).ToList();
                    int miss = n - valid.Count;
                    if (cats.Contains(v))
                    {
                        t.AddRow(v.DisplayName, Cell.Count(valid.Count), Cell.Empty, Cell.Empty, Cell.Count(miss), Cell.Num(100.0 * miss / n, 1), Cell.Empty, Cell.Empty);
                        continue;
                    }
                    var x = valid.Select(r => Num(s, v, r)).OrderBy(z => z).ToArray();
                    if (x.Length == 0) { t.AddRow(v.DisplayName, Cell.Count(0), Cell.Empty, Cell.Empty, Cell.Count(miss), Cell.Num(100.0 * miss / n, 1), Cell.Empty, Cell.Empty); continue; }
                    double mean = x.Average(), sd = x.Length > 1 ? M.Sqrt(x.Sum(z => (z - mean) * (z - mean)) / (x.Length - 1)) : double.NaN;
                    double q1 = Quantile(x, 0.25), q3 = Quantile(x, 0.75), iqr = q3 - q1;
                    int low = x.Count(z => z < q1 - 1.5 * iqr), high = x.Count(z => z > q3 + 1.5 * iqr);
                    t.AddRow(v.DisplayName, Cell.Count(x.Length), Cell.Num(mean, Dec(v, 2)), Cell.Num(sd, Dec(v, 3)), Cell.Count(miss), Cell.Num(100.0 * miss / n, 1),
                        Cell.Count(low), Cell.Count(high));
                }
                t.Footnotes.Add("Number of cases outside the range (Q1 - 1.5*IQR, Q3 + 1.5*IQR).");
            }

            // ---- separate-variance t tests
            if (c.Sub("TTEST") is { } tt && quant.Count > 1)
            {
                double pct = tt.Tokens.FindIndex(x => x.Is("PERCENT")) is int pi and >= 0 && pi + 2 < tt.Tokens.Count && tt.Tokens[pi + 2].Kind == TokenKind.Number ? tt.Tokens[pi + 2].Number : 5;
                var indicators = quant.Where(v => 100.0 * rows.Count(r => Miss(v, r)) / n >= pct && rows.Any(r => !Miss(v, r))).ToList();
                if (indicators.Count > 0)
                {
                    var t = p.Add(new PivotTable("Separate Variance t Tests") { RowLabelLevels = 2 });
                    t.Headers(quant.Select(v => v.DisplayName).ToArray());
                    foreach (var iv in indicators)
                    {
                        var res = quant.Select(w =>
                        {
                            var pres = rows.Where(r => !Miss(iv, r) && !Miss(w, r)).Select(r => Num(s, w, r)).ToArray();
                            var miss = rows.Where(r => Miss(iv, r) && !Miss(w, r)).Select(r => Num(s, w, r)).ToArray();
                            double m1 = pres.Length > 0 ? pres.Average() : double.NaN, m2 = miss.Length > 0 ? miss.Average() : double.NaN;
                            double v1 = pres.Length > 1 ? pres.Sum(z => (z - m1) * (z - m1)) / (pres.Length - 1) : double.NaN;
                            double v2 = miss.Length > 1 ? miss.Sum(z => (z - m2) * (z - m2)) / (miss.Length - 1) : double.NaN;
                            double se2 = v1 / pres.Length + v2 / miss.Length, tv = (m1 - m2) / M.Sqrt(se2);
                            double df = se2 * se2 / (M.Pow(v1 / pres.Length, 2) / (pres.Length - 1) + M.Pow(v2 / miss.Length, 2) / (miss.Length - 1));
                            double pv = double.IsNaN(tv) || double.IsNaN(df) || w == iv ? double.NaN : 2 * (1 - StudentT.CDF(0, 1, df, M.Abs(tv)));
                            return (T: w == iv ? double.NaN : tv, Df: w == iv ? double.NaN : df, P: pv, NP: pres.Length, NM: miss.Length, M1: m1, M2: m2);
                        }).ToList();
                        Cell N(double x, int d) => double.IsNaN(x) || double.IsInfinity(x) ? Cell.Of(".") : Cell.Num(x, d);
                        t.AddRow([iv.DisplayName, "t"], res.Select(r => N(r.T, 1)).ToArray());
                        t.AddRow([iv.DisplayName, "df"], res.Select(r => N(r.Df, 1)).ToArray());
                        t.AddRow([iv.DisplayName, "P(2-tail)"], res.Select(r => N(r.P, 3)).ToArray());
                        t.AddRow([iv.DisplayName, "# Present"], res.Select(r => Cell.Count(r.NP)).ToArray());
                        t.AddRow([iv.DisplayName, "# Missing"], res.Select(r => Cell.Count(r.NM)).ToArray());
                        t.AddRow([iv.DisplayName, "Mean(Present)"], res.Select(r => N(r.M1, 2)).ToArray());
                        t.AddRow([iv.DisplayName, "Mean(Missing)"], res.Select(r => N(r.M2, 2)).ToArray());
                    }
                    t.Footnotes.Add($"For each quantitative variable, pairs of groups are formed by indicator variables (present, missing). Indicator variables with less than {pct:0.##}% missing are not displayed.");
                }
            }

            // ---- tabulated patterns
            if (c.Sub("TPATTERN") is { } tp)
            {
                double pct = tp.Tokens.FindIndex(x => x.Is("PERCENT")) is int pi and >= 0 && pi + 2 < tp.Tokens.Count && tp.Tokens[pi + 2].Kind == TokenKind.Number ? tp.Tokens[pi + 2].Number : 1;
                var pats = rows.GroupBy(r => string.Concat(vars.Select(v => Miss(v, r) ? 'X' : '.'))).Select(gr => (Key: gr.Key, Count: gr.Count())).ToList();
                if (!tp.Has("NOSORT")) pats = pats.OrderBy(x => x.Key.Count(ch => ch == 'X')).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
                var t = p.Add(new PivotTable("Tabulated Patterns") { RowLabelLevels = 1 });
                t.HeaderRow(new HeaderCell("", 1), new HeaderCell("Missing Patterns", vars.Count), new HeaderCell("", 1));
                t.Headers(["Number of Cases", .. vars.Select(v => v.DisplayName), "Complete if ..."]);
                int k = 0;
                foreach (var (key, count) in pats.Where(x => 100.0 * x.Count / n >= pct))
                {
                    // Complete if the variables missing in this pattern were dropped.
                    var drop = vars.Where((_, i) => key[i] == 'X').ToList();
                    int complete = rows.Count(r => vars.Where(v => !drop.Contains(v)).All(v => !Miss(v, r)));
                    var cells = new List<Cell> { Cell.Count(count) };
                    cells.AddRange(key.Select(ch => ch == 'X' ? Cell.Of("X") : Cell.Empty));
                    cells.Add(Cell.Count(complete));
                    t.AddRow((++k).ToString(), cells.ToArray());
                }
                t.Footnotes.Add($"Patterns with less than {pct:0.##}% cases ({M.Ceiling(pct * n / 100)} or fewer) are not displayed.");
                t.Footnotes.Add("X marks a variable missing in that pattern. \"Complete if ...\" is the number of complete cases if the variables missing in that pattern are not used.");
            }

            // ---- mismatch
            if (c.Sub("MISMATCH") is { } mm)
            {
                var t = p.Add(new PivotTable("Percent Mismatch of Indicator Variables") { RowLabelLevels = 1 });
                t.Headers(vars.Select(v => v.DisplayName).ToArray());
                var order = mm.Has("NOSORT") ? vars : vars.OrderBy(v => rows.Count(r => Miss(v, r))).ToList();
                foreach (var a in order)
                    t.AddRow(a.DisplayName, vars.Select(b => Cell.Num(100.0 * rows.Count(r => a == b ? Miss(a, r) : Miss(a, r) != Miss(b, r)) / n, 2)).ToArray());
                t.Footnotes.Add("The diagonal elements are the percentages missing, and the off-diagonal elements are the mismatch percentages of indicator variables.");
            }

            var data = Matrix(quant);
            void CovTables(string method, double[] mean, double[,] cov, double[]? sd, string? note)
            {
                var mt = p.Add(new PivotTable($"{method} Means") { RowLabelLevels = 1 });
                mt.Headers(quant.Select(v => v.DisplayName).ToArray());
                mt.AddRow(method == "Listwise" ? "All Values" : method, quant.Select((v, i) => Cell.Num(mean[i], Dec(v, 2))).ToArray());
                if (sd != null) mt.AddRow("Std. Deviation", quant.Select((v, i) => Cell.Num(sd[i], Dec(v, 3))).ToArray());
                if (note != null) mt.Footnotes.Add(note);
                var ct = p.Add(new PivotTable($"{method} Covariances") { RowLabelLevels = 1 });
                ct.Headers(quant.Select(v => v.DisplayName).ToArray());
                for (int a = 0; a < quant.Count; a++) ct.AddRow(quant[a].DisplayName, Enumerable.Range(0, quant.Count).Select(b => b > a ? Cell.Empty : Cell.Num(cov[a, b], 3)).ToArray());
                if (note != null) ct.Footnotes.Add(note);
                var rt = p.Add(new PivotTable($"{method} Correlations") { RowLabelLevels = 1 });
                rt.Headers(quant.Select(v => v.DisplayName).ToArray());
                for (int a = 0; a < quant.Count; a++) rt.AddRow(quant[a].DisplayName, Enumerable.Range(0, quant.Count).Select(b => b > a ? Cell.Empty : Cell.Num(cov[a, b] / M.Sqrt(cov[a, a] * cov[b, b]), 3)).ToArray());
                if (note != null) rt.Footnotes.Add(note);
            }

            // ---- listwise
            if (c.HasSub("LISTWISE") && quant.Count > 0)
            {
                var comp = data.Where(r => r.All(x => !double.IsNaN(x))).ToArray();
                if (comp.Length < 2) p.Warn($"{Proc}: fewer than two complete cases; listwise statistics are not computed.");
                else
                {
                    int q = quant.Count;
                    var mean = Enumerable.Range(0, q).Select(j => comp.Average(r => r[j])).ToArray();
                    var cov = new double[q, q];
                    for (int a = 0; a < q; a++) for (int b = 0; b < q; b++) cov[a, b] = comp.Sum(r => (r[a] - mean[a]) * (r[b] - mean[b])) / (comp.Length - 1);
                    CovTables("Listwise", mean, cov, Enumerable.Range(0, q).Select(j => M.Sqrt(cov[j, j])).ToArray(), $"Number of complete cases = {comp.Length}");
                }
            }

            // ---- pairwise
            if (c.HasSub("PAIRWISE") && quant.Count > 0)
            {
                int q = quant.Count;
                var ft = p.Add(new PivotTable("Pairwise Frequencies") { RowLabelLevels = 1 });
                ft.Headers(quant.Select(v => v.DisplayName).ToArray());
                var mt = p.Add(new PivotTable("Pairwise Means") { RowLabelLevels = 1 });
                mt.Headers(quant.Select(v => v.DisplayName).ToArray());
                var ct = p.Add(new PivotTable("Pairwise Covariances") { RowLabelLevels = 1 });
                ct.Headers(quant.Select(v => v.DisplayName).ToArray());
                var rt = p.Add(new PivotTable("Pairwise Correlations") { RowLabelLevels = 1 });
                rt.Headers(quant.Select(v => v.DisplayName).ToArray());
                for (int a = 0; a < q; a++)
                {
                    var fc = new List<Cell>(); var mc = new List<Cell>(); var cc = new List<Cell>(); var rc = new List<Cell>();
                    for (int b = 0; b < q; b++)
                    {
                        var both = data.Where(r => !double.IsNaN(r[a]) && !double.IsNaN(r[b])).ToArray();
                        fc.Add(Cell.Count(both.Length));
                        // Pairwise means: mean of the row variable over cases where the column variable is present.
                        mc.Add(both.Length > 0 ? Cell.Num(both.Average(r => r[a]), Dec(quant[a], 2)) : Cell.Of("."));
                        if (b > a) { cc.Add(Cell.Empty); rc.Add(Cell.Empty); continue; }
                        if (both.Length < 2) { cc.Add(Cell.Of(".")); rc.Add(Cell.Of(".")); continue; }
                        double ma = both.Average(r => r[a]), mb = both.Average(r => r[b]);
                        double sab = both.Sum(r => (r[a] - ma) * (r[b] - mb)), saa = both.Sum(r => (r[a] - ma) * (r[a] - ma)), sbb = both.Sum(r => (r[b] - mb) * (r[b] - mb));
                        cc.Add(Cell.Num(sab / (both.Length - 1), 3));
                        rc.Add(Cell.Num(sab / M.Sqrt(saa * sbb), 3));
                    }
                    ft.AddRow(quant[a].DisplayName, fc.ToArray());
                    mt.AddRow(quant[a].DisplayName, mc.ToArray());
                    ct.AddRow(quant[a].DisplayName, cc.ToArray());
                    rt.AddRow(quant[a].DisplayName, rc.ToArray());
                }
                mt.Footnotes.Add("The mean of the row variable over the cases where the column variable is present.");
            }

            // ---- EM
            if (c.Sub("EM") is { } em)
            {
                var opts = ParenOptions(em.Tokens, out int start, out bool outfile);
                if (outfile) p.Warn($"{Proc}: EM OUTFILE is not supported; the EM-imputed data are not saved.");
                if (opts.ContainsKey("TDF") || opts.ContainsKey("LAMBDA") || opts.ContainsKey("PROPORTION"))
                    p.Warn($"{Proc}: TDF, LAMBDA and PROPORTION are not supported; the normal distribution is used.");
                var emVars = quant;
                var head = em.Tokens.Take(start).ToList();
                if (head.Count > 0)
                {
                    var (left, right, _) = VarList.SplitAt(ds, head, "WITH");
                    emVars = left.Concat(right).Where(quant.Contains).Distinct().ToList();
                    if (emVars.Count == 0) emVars = quant;
                }
                if (emVars.Count == 0) return;
                var res = Em(Matrix(emVars), (int)(opts.TryGetValue("ITERATIONS", out var it) ? it : 25), opts.TryGetValue("CONVERGENCE", out var cv) ? cv : 1e-4);
                string note = $"Little's MCAR test: Chi-Square = {Cell.FormatNumber(res.Chi2, 3, OutputSettings.Default)}, DF = {res.Df:0}, Sig. = {Cell.FormatNumber(res.Sig, 3, OutputSettings.Default)}";
                var save = quant;
                quant = emVars;
                CovTables("EM", res.Mean, res.Cov, null, note);
                quant = save;
                if (!res.Converged) p.Warn($"{Proc}: the EM algorithm failed to converge in {res.Iterations} iterations.");
            }
        });
    }
}
