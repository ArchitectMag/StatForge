using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>PROBIT: probit / logit dose-response models for grouped binomial data, with fiducial confidence limits.</summary>
public static class ProbitProcedure
{
    public static void RegisterAll() => Session.Register("PROBIT", "Probit Analysis", Probit);

    internal sealed record Cell2(double R, double N, double[] X, int Group, int Case);

    /// <summary>Binomial ML by Fisher scoring. Parameters: one intercept per group, then one slope per covariate.</summary>
    internal static MleFit? Fit(List<Cell2> cells, int groups, int k, AdvancedRegression.Link link, int maxIter)
    {
        int np = groups + k;
        Newton.Objective f = b =>
        {
            double ll = 0;
            var g = new double[np];
            var H = Matrix<double>.Build.Dense(np, np);
            var z = new double[np];
            foreach (var c in cells)
            {
                Array.Clear(z);
                z[c.Group] = 1;
                for (int j = 0; j < k; j++) z[groups + j] = c.X[j];
                double eta = 0;
                for (int j = 0; j < np; j++) eta += b[j] * z[j];
                double pr = AdvancedRegression.Cdf(link, eta), dens = AdvancedRegression.Pdf(link, eta);
                pr = M.Min(M.Max(pr, 1e-15), 1 - 1e-15);
                ll += c.R * M.Log(pr) + (c.N - c.R) * M.Log(1 - pr);
                double score = (c.R - c.N * pr) * dens / (pr * (1 - pr));
                double info = c.N * dens * dens / (pr * (1 - pr));
                for (int a = 0; a < np; a++)
                {
                    g[a] += score * z[a];
                    for (int bb = 0; bb < np; bb++) H[a, bb] -= info * z[a] * z[bb];
                }
            }
            return (ll, g, H);
        };
        return Newton.Maximize(f, new double[np], maxIter, 1e-12);
    }

    private static readonly double[] Levels =
        [.01, .02, .03, .04, .05, .06, .07, .08, .09, .10, .15, .20, .25, .30, .35, .40, .45, .50, .55, .60, .65, .70, .75, .80, .85, .90, .91, .92, .93, .94, .95, .96, .97, .98, .99];

    /// <summary>Finney's fiducial limits for the covariate value giving response probit <paramref name="y"/>.</summary>
    internal static (double Est, double Lo, double Hi) Fiducial(double a, double b, double vaa, double vab, double vbb, double y, double t)
    {
        double x0 = (y - a) / b;
        double g = t * t * vbb / (b * b);
        double inner = vaa + 2 * x0 * vab + x0 * x0 * vbb - g * (vaa - vab * vab / vbb);
        if (g >= 1 || inner < 0) return (x0, double.NaN, double.NaN);
        double center = x0 + g / (1 - g) * (x0 + vab / vbb);
        double half = t / (M.Abs(b) * (1 - g)) * M.Sqrt(inner);
        return (x0, center - half, center + half);
    }

    private static void Probit(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var spec = c.Main.Tokens;
        int pos = 0;
        var resp = VarList.Resolve(ds, spec, ref pos);
        if (resp.Count != 1 || pos >= spec.Count || !spec[pos].Is("OF")) throw new SyntaxException("PROBIT: specify response OF total [BY factor(min max)] WITH covariates.");
        pos++;
        var tot = VarList.Resolve(ds, spec, ref pos);
        if (tot.Count != 1) throw new SyntaxException("PROBIT: specify one total (number of subjects) variable after OF.");
        Variable? factor = null;
        double fmin = double.NegativeInfinity, fmax = double.PositiveInfinity;
        if (pos < spec.Count && spec[pos].Is("BY"))
        {
            pos++;
            factor = ds.Find(spec[pos].Text) ?? throw new SyntaxException($"PROBIT: variable {spec[pos].Text} does not exist.");
            pos++;
            var range = new List<Token>();
            if (pos < spec.Count && spec[pos].IsPunct("(")) { pos++; while (pos < spec.Count && !spec[pos].IsPunct(")")) range.Add(spec[pos++]); pos++; }
            var nums = AdvancedRegression.Numbers(range);
            if (nums.Count < 2) throw new SyntaxException($"PROBIT: give the range of the factor, e.g. BY {factor.Name}(1 3).");
            fmin = nums[0]; fmax = nums[1];
        }
        if (pos >= spec.Count || !spec[pos].Is("WITH")) throw new SyntaxException("PROBIT: WITH covariates is required.");
        pos++;
        var covs = VarList.Resolve(ds, spec, ref pos);
        if (covs.Count == 0) throw new SyntaxException("PROBIT: no covariates are specified.");
        RequireNumeric(covs.Append(resp[0]).Append(tot[0]), "PROBIT");

        var model = c.Sub("MODEL")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Identifier).Text?.ToUpperInvariant() ?? "PROBIT";
        var links = model switch
        {
            "PROBIT" => new[] { AdvancedRegression.Link.Probit },
            "LOGIT" => [AdvancedRegression.Link.Logit],
            "BOTH" => [AdvancedRegression.Link.Probit, AdvancedRegression.Link.Logit],
            _ => throw new SyntaxException($"PROBIT: unknown model {model}."),
        };
        double logBase = double.NaN;
        if (c.Sub("LOG") is { } logSub)
        {
            if (logSub.Has("NONE")) logBase = double.NaN;
            else logBase = AdvancedRegression.Numbers(logSub.Tokens).FirstOrDefault(10);
        }
        if (c.HasSub("NATRES")) p.Warn("PROBIT: /NATRES (natural response rate) is not supported yet; the model is fitted without it.");
        var print = c.Sub("PRINT");
        bool printFreq = print == null || print.Has("FREQ") || print.Has("ALL") || print.Has("DEFAULT");
        bool printCi = print == null || print.Has("CI") || print.Has("ALL") || print.Has("DEFAULT");
        bool printRmp = print?.Has("RMP") == true || print?.Has("ALL") == true;
        var crit = c.Sub("CRITERIA");
        int maxIter = (int)(crit?.NumberArg("ITERATE") ?? 20);
        double pHet = crit?.NumberArg("P") ?? 0.15;

        ForEachGroup(s, p, g =>
        {
            var need = covs.Append(resp[0]).Append(tot[0]).Concat(factor != null ? [factor] : []).ToList();
            var rows = Listwise(s, g.Rows, need);
            int missing = g.Rows.Count - rows.Count;
            var bad = rows.Where(r => Num(s, resp[0], r) > Num(s, tot[0], r) || Num(s, tot[0], r) <= 0).ToList();
            var badLog = double.IsNaN(logBase) ? [] : rows.Where(r => covs.Any(v => Num(s, v, r) <= 0)).ToList();
            var outOfRange = factor == null ? [] : rows.Where(r => Num(s, factor, r) < fmin || Num(s, factor, r) > fmax || Num(s, factor, r) != M.Floor(Num(s, factor, r))).ToList();
            var used = rows.Except(bad).Except(badLog).Except(outOfRange).ToList();
            var levels = factor == null ? [double.NaN] : used.Select(r => Num(s, factor, r)).Distinct().OrderBy(x => x).ToList();
            double Tx(double x) => double.IsNaN(logBase) ? x : M.Log(x) / M.Log(logBase);
            var cells = used.Select(r => new Cell2(Num(s, resp[0], r) * s.Weight(r), Num(s, tot[0], r) * s.Weight(r),
                covs.Select(v => Tx(Num(s, v, r))).ToArray(), factor == null ? 0 : levels.IndexOf(Num(s, factor, r)), r)).ToList();

            var di = p.Add(new PivotTable("Data Information") { RowLabelLevels = 2 });
            di.Headers("N of Cases");
            di.AddRow(["Valid", ""], Cell.Count(used.Count)).GroupStart = true;
            di.AddRow(["Rejected", "Missing"], Cell.Count(missing)).GroupStart = true;
            if (!double.IsNaN(logBase)) di.AddRow(["", "LOG Transform Cannot be Done"], Cell.Count(badLog.Count));
            di.AddRow(["", "Number of Responses > Number of Subjects"], Cell.Count(bad.Count));
            if (factor != null)
            {
                di.AddRow(["", "Out of Range Group Code"], Cell.Count(outOfRange.Count));
                for (int k = 0; k < levels.Count; k++)
                    di.AddRow([k == 0 ? factor.DisplayName : "", Session.FormatValue(factor, levels[k])], Cell.Count(cells.Count(x => x.Group == k))).GroupStart = k == 0;
            }
            if (cells.Count < levels.Count + covs.Count) { p.Warn("PROBIT: there are too few valid cases to fit the model."); return; }

            foreach (var link in links)
            {
                string ln = link == AdvancedRegression.Link.Probit ? "PROBIT" : "LOGIT";
                var fit = Fit(cells, levels.Count, covs.Count, link, maxIter);
                if (fit == null) { p.Warn($"PROBIT: the {ln} model could not be estimated."); continue; }
                var ci = p.Add(new PivotTable("Convergence Information"));
                ci.Headers("Number of Iterations", "Optimal Solution Found");
                ci.AddRow(ln, Cell.Count(fit.Iterations), Cell.Of(fit.Converged ? "Yes" : "No"));

                int np = levels.Count + covs.Count;
                var pe = p.Add(new PivotTable("Parameter Estimates") { RowLabelLevels = 2 });
                pe.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell("95% Confidence Interval", 2));
                pe.Headers("Estimate", "Std. Error", "Z", "Sig.", "Lower Bound", "Upper Bound");
                Cell[] Est(int j) => [Cell.Num(fit.B[j], 3), Cell.Num(fit.Se(j), 3), Cell.Num(fit.B[j] / fit.Se(j), 3), Cell.Sig(2 * (1 - Normal.CDF(0, 1, M.Abs(fit.B[j] / fit.Se(j))))),
                    Cell.Num(fit.B[j] - 1.959963984540054 * fit.Se(j), 3), Cell.Num(fit.B[j] + 1.959963984540054 * fit.Se(j), 3)];
                for (int j = 0; j < covs.Count; j++) pe.AddRow([j == 0 ? ln + "(a)" : "", covs[j].DisplayName], Est(levels.Count + j)).GroupStart = j == 0;
                for (int k = 0; k < levels.Count; k++)
                {
                    string lbl = factor == null ? "Intercept" : Session.FormatValue(factor, levels[k]);
                    var row = pe.AddRow([k == 0 ? (factor == null ? "" : "Intercept(b)") : "", lbl], Est(k));
                    if (factor != null) row.GroupStart = k == 0;
                }
                string tr = double.IsNaN(logBase) ? "" : $" (Covariates X are transformed using the base {Cell.FormatNumber(logBase, 3, OutputSettings.Default)} logarithm.)";
                pe.Footnotes.Add($"a. {ln} model: {ln}(p) = Intercept + BX{tr}");
                if (factor != null) pe.Footnotes.Add($"b. Corresponds to the grouping variable {factor.DisplayName}.");

                // Pearson goodness-of-fit over the cells.
                double chi = 0;
                var expected = new double[cells.Count];
                for (int i = 0; i < cells.Count; i++)
                {
                    var cc = cells[i];
                    double eta = fit.B[cc.Group] + cc.X.Select((x, j) => x * fit.B[levels.Count + j]).Sum();
                    double pr = AdvancedRegression.Cdf(link, eta);
                    expected[i] = cc.N * pr;
                    chi += (cc.R - expected[i]) * (cc.R - expected[i]) / (cc.N * pr * (1 - pr));
                }
                int df = cells.Count - np;
                double pchi = df > 0 ? 1 - ChiSquared.CDF(df, chi) : double.NaN;
                bool het = df > 0 && pchi < pHet;
                var cs = p.Add(new PivotTable("Chi-Square Tests"));
                cs.Headers("Chi-Square", "df(a)", "Sig.");
                cs.AddRow([ln, "Pearson Goodness-of-Fit Test"], Cell.Num(chi, 3), Cell.Count(df), het ? Cell.Sig(pchi).WithMarker("b") : Cell.Sig(pchi));
                cs.RowLabelLevels = 2;
                cs.Footnotes.Add("a. Statistics based on individual cases differ from statistics based on aggregated cases.");
                if (het) cs.Footnotes.Add($"b. Since the significance level is less than {Cell.FormatNumber(pHet, 3, OutputSettings.Default)}, a heterogeneity factor is used in the calculation of confidence limits.");

                if (printFreq)
                {
                    var cr = p.Add(new PivotTable("Cell Counts and Residuals") { RowLabelLevels = 2 });
                    var heads = new List<string>();
                    if (factor != null) heads.Add(factor.DisplayName);
                    heads.AddRange(covs.Select(v => v.DisplayName));
                    heads.AddRange(["Number of Subjects", "Observed Responses", "Expected Responses", "Residual", "Probability"]);
                    cr.Headers(heads.ToArray());
                    for (int i = 0; i < cells.Count; i++)
                    {
                        var cc = cells[i];
                        var vals = new List<Cell>();
                        if (factor != null) vals.Add(Cell.Num(levels[cc.Group], 0));
                        vals.AddRange(cc.X.Select(x => Cell.Num(x, 3)));
                        vals.AddRange([Cell.Count(cc.N), Cell.Count(cc.R), Cell.Num(expected[i], 3), Cell.Num(cc.R - expected[i], 3), Cell.Num(expected[i] / cc.N, 3)]);
                        cr.AddRow([i == 0 ? ln : "", (i + 1).ToString()], vals.ToArray()).GroupStart = i == 0;
                    }
                }

                if (printRmp && factor != null && levels.Count > 1 && covs.Count == 1)
                {
                    var rmp = p.Add(new PivotTable("Relative Median Potency Estimates") { RowLabelLevels = 2 });
                    rmp.HeaderRow(new HeaderCell(""), new HeaderCell("95% Confidence Limits", 2));
                    rmp.Headers("Estimate", "Lower Bound", "Upper Bound");
                    double b = fit.B[levels.Count];
                    for (int i = 0; i < levels.Count; i++)
                        for (int j = 0; j < levels.Count; j++)
                        {
                            if (i == j) continue;
                            // log RMP = (a_i - a_j) / b; delta-method interval on the transformed scale.
                            double d = (fit.B[i] - fit.B[j]) / b;
                            var gv = new double[np]; gv[i] = 1 / b; gv[j] = -1 / b; gv[levels.Count] = -d / b;
                            double var = 0;
                            for (int a = 0; a < np; a++) for (int bb = 0; bb < np; bb++) var += gv[a] * gv[bb] * fit.Cov[a, bb];
                            double se = M.Sqrt(var);
                            Func<double, double> back = double.IsNaN(logBase) ? (x => x) : (x => M.Pow(logBase, x));
                            rmp.AddRow([i == 0 && j == (i == 0 ? 1 : 0) ? ln : "", $"{Session.FormatValue(factor, levels[i])} vs. {Session.FormatValue(factor, levels[j])}"],
                                Cell.Num(back(d), 3), Cell.Num(back(d - 1.96 * se), 3), Cell.Num(back(d + 1.96 * se), 3));
                        }
                    rmp.Footnotes.Add("Intervals use the delta method.");
                }

                if (printCi && covs.Count == 1)
                {
                    double scale = het ? chi / df : 1;
                    double t = het ? StudentT.InvCDF(0, 1, df, 0.975) : Normal.InvCDF(0, 1, 0.975);
                    int bi = levels.Count;
                    var lim = p.Add(new PivotTable("Confidence Limits") { RowLabelLevels = factor != null ? 3 : 2 });
                    bool logged = !double.IsNaN(logBase);
                    var top = new List<HeaderCell> { new($"95% Confidence Limits for {covs[0].DisplayName}", 3) };
                    var leaf = new List<string> { "Estimate", "Lower Bound", "Upper Bound" };
                    if (logged) { top.Add(new($"95% Confidence Limits for log({covs[0].DisplayName})(b)", 3)); leaf.AddRange(["Estimate", "Lower Bound", "Upper Bound"]); }
                    lim.HeaderRow(top.ToArray());
                    lim.Headers(leaf.ToArray());
                    lim.CornerLabels.AddRange(factor != null ? ["", "", "Probability"] : ["", "Probability"]);
                    for (int k = 0; k < levels.Count; k++)
                    {
                        double vaa = fit.Cov[k, k] * scale, vab = fit.Cov[k, bi] * scale, vbb = fit.Cov[bi, bi] * scale;
                        for (int li = 0; li < Levels.Length; li++)
                        {
                            double y = AdvancedRegression.InvCdf(link, Levels[li]);
                            var (e, lo, hi) = Fiducial(fit.B[k], fit.B[bi], vaa, vab, vbb, y, t);
                            var vals = new List<Cell>();
                            Func<double, Cell> back = x => double.IsNaN(x) ? Cell.Of(".") : Cell.Num(logged ? M.Pow(logBase, x) : x, 3);
                            vals.AddRange([back(e), back(lo), back(hi)]);
                            if (logged) vals.AddRange([Cell.Num(e, 3), double.IsNaN(lo) ? Cell.Of(".") : Cell.Num(lo, 3), double.IsNaN(hi) ? Cell.Of(".") : Cell.Num(hi, 3)]);
                            string prob = Cell.FormatNumber(Levels[li], 3, OutputSettings.Default);
                            string[] labels = factor != null ? [k == 0 && li == 0 ? ln : "", li == 0 ? Session.FormatValue(factor, levels[k]) : "", prob] : [li == 0 ? ln + "(a)" : "", prob];
                            lim.AddRow(labels, vals.ToArray()).GroupStart = li == 0;
                        }
                    }
                    if (het) lim.Footnotes.Add("a. A heterogeneity factor is used.");
                    if (logged) lim.Footnotes.Add($"b. Logarithm base = {Cell.FormatNumber(logBase, 3, OutputSettings.Default)}.");
                }
            }
        });
    }
}
