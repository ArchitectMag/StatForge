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
/// Multivariate GLM (GLM with several dependent variables) and the classic MANOVA command: hypothesis and error SSCP matrices
/// per effect (Type I or III), Pillai's trace, Wilks' lambda, Hotelling's trace and Roy's largest root with their F approximations,
/// univariate tests per dependent variable, residual SSCP and Box's M.
/// </summary>
public static partial class GlmProcedures
{
    /// <summary>One multivariate test: value, F, hypothesis and error df, significance and partial eta squared.</summary>
    public sealed record MultivariateTest(string Name, double Value, double F, double Df1, double Df2, double Sig, double EtaSq);

    /// <summary>The four multivariate statistics from the hypothesis (H) and error (E) SSCP matrices with q hypothesis and ve error df.</summary>
    public static MultivariateTest[] MultivariateTests(Matrix<double> h, Matrix<double> e, double q, double ve)
    {
        int p = h.RowCount;
        // Eigenvalues of E⁻¹H through the symmetric form L⁻¹HL⁻ᵀ (E = LLᵀ).
        var l = e.Cholesky().Factor;
        var li = l.Inverse();
        var sym = li * h * li.Transpose();
        sym = (sym + sym.Transpose()) / 2;
        var lambda = sym.Evd(Symmetricity.Symmetric).EigenValues.Select(x => M.Max(x.Real, 0)).OrderByDescending(x => x).ToArray();
        double s = M.Min(p, q), m = (M.Abs(p - q) - 1) / 2, n = (ve - p - 1) / 2;
        static double Sig(double f, double d1, double d2) => double.IsFinite(f) && d1 > 0 && d2 > 0 ? 1 - FisherSnedecor.CDF(d1, d2, M.Max(f, 0)) : double.NaN;

        double v = lambda.Sum(x => x / (1 + x));
        double pd1 = s * (2 * m + s + 1), pd2 = s * (2 * n + s + 1);
        double pf = pd2 / pd1 * v / (s - v);

        double wl = lambda.Aggregate(1.0, (a, x) => a / (1 + x));
        double t = p * p + q * q - 5 > 0 ? M.Sqrt((p * p * q * q - 4) / (p * p + q * q - 5)) : 1;
        double r = ve - (p - q + 1) / 2, u = (p * q - 2) / 4;
        double wd1 = p * q, wd2 = r * t - 2 * u;
        double wt = M.Pow(wl, 1 / t);
        double wf = (1 - wt) / wt * wd2 / wd1;

        double ht = lambda.Sum();
        double hd1 = s * (2 * m + s + 1), hd2 = 2 * (s * n + 1);
        double hf = hd2 * ht / (s * hd1);

        double roy = lambda.Length == 0 ? 0 : lambda[0];
        double rr = M.Max(p, q);
        double rd1 = rr, rd2 = ve - rr + q;
        double rf = roy * rd2 / rd1;

        return
        [
            new("Pillai's Trace", v, pf, pd1, pd2, Sig(pf, pd1, pd2), v / s),
            new("Wilks' Lambda", wl, wf, wd1, wd2, Sig(wf, wd1, wd2), 1 - wt),
            new("Hotelling's Trace", ht, hf, hd1, hd2, Sig(hf, hd1, hd2), ht / s / (ht / s + 1)),
            new("Roy's Largest Root", roy, rf, rd1, rd2, Sig(rf, rd1, rd2), roy / (1 + roy)),
        ];
    }

    /// <summary>Box's M test of equal covariance matrices across cells: M, the F approximation, df1, df2 and significance.</summary>
    public static (double BoxM, double F, double Df1, double Df2, double Sig) BoxM(IReadOnlyList<Matrix<double>> covs, IReadOnlyList<double> ns)
    {
        int g = covs.Count, p = covs[0].RowCount;
        double nTot = ns.Sum();
        var pooled = Matrix<double>.Build.Dense(p, p);
        for (int i = 0; i < g; i++) pooled += covs[i] * (ns[i] - 1);
        pooled /= nTot - g;
        double mstat = (nTot - g) * M.Log(pooled.Determinant()) - Enumerable.Range(0, g).Sum(i => (ns[i] - 1) * M.Log(covs[i].Determinant()));
        double sumInv = ns.Sum(x => 1 / (x - 1)), sumInv2 = ns.Sum(x => 1 / ((x - 1) * (x - 1)));
        double c1 = (sumInv - 1 / (nTot - g)) * (2.0 * p * p + 3 * p - 1) / (6.0 * (p + 1) * (g - 1));
        double c2 = (sumInv2 - 1 / ((nTot - g) * (nTot - g))) * (p - 1.0) * (p + 2) / (6.0 * (g - 1));
        double df1 = (g - 1) * p * (p + 1) / 2.0;
        double df2 = (df1 + 2) / M.Abs(c2 - c1 * c1);
        double f;
        if (c2 > c1 * c1) { double b = df1 / (1 - c1 - df1 / df2); f = mstat / b; }
        else { double b = df2 / (1 - c1 + 2 / df2); f = df2 * mstat / (df1 * (b - mstat)); }
        return (mstat, f, df1, df2, 1 - FisherSnedecor.CDF(df1, df2, M.Max(f, 0)));
    }

    /// <summary>Shared engine of GLM (several dependents) and MANOVA.</summary>
    private static void Multivariate(Session s, OutputProcedure p, string proc, List<Variable> deps, List<Variable> factors, List<Variable> covs,
        List<Term> terms, int ssType, HashSet<string> print, double alpha, Func<int, bool>? keep)
    {
        RequireNumeric(deps.Concat(covs), proc);
        bool etasq = print.Contains("ETASQ");
        ForEachGroup(s, p, g =>
        {
            var rows = Listwise(s, keep == null ? g.Rows : g.Rows.Where(keep).ToList(), deps.Concat(factors).Concat(covs));
            if (rows.Count == 0) { p.Warn($"{proc}: there are no valid cases for this analysis."); return; }
            var designs = deps.Select(d => Prepare(s, rows, d, factors, covs, terms)).ToList();
            var d0 = designs[0];
            int k = deps.Count;
            double n = d0.N;

            // Residual matrix of each dependent for a set of terms (with or without the intercept).
            Matrix<double>? Sscp(IEnumerable<Term> ts, bool intercept)
            {
                var x = d0.Matrix(ts, intercept);
                var res = new double[k][];
                for (int j = 0; j < k; j++)
                {
                    if (x.ColumnCount == 0) { res[j] = designs[j].Y; continue; }
                    var fit = LinearModel.Fit(x, designs[j].Y, d0.W);
                    if (fit == null) return null;
                    res[j] = fit.Residuals;
                }
                return Matrix<double>.Build.Dense(k, k, (a, b) => Enumerable.Range(0, rows.Count).Sum(i => d0.W[i] * res[a][i] * res[b][i]));
            }
            var xFull = d0.Matrix(d0.Terms, true);
            var e = Sscp(d0.Terms, true);
            if (e == null) { p.Warn($"{proc}: the design matrix is singular (for example, a combination of factor levels has no cases). Empty cells are not supported yet."); return; }
            double dfe = n - xFull.Rank();
            if (dfe < k) { p.Warn($"{proc}: there are too few error degrees of freedom for the multivariate tests."); return; }

            if (factors.Count > 0) p.Add(BetweenSubjectsFactors(s, d0));
            if (print.Contains("DESCRIPTIVE")) foreach (var d in designs) p.Add(Descriptives(s, d));

            if (print.Contains("HOMOGENEITY") && factors.Count > 0)
            {
                var cells = rows.Select((r, i) => (i, key: string.Join(",", factors.Select(f => d0.Coding[f].Index[i])))).GroupBy(x => x.key)
                    .Select(gr => gr.Select(x => x.i).ToList()).Where(c => c.Count > k).ToList();
                if (cells.Count >= 2)
                {
                    var covsByCell = cells.Select(c =>
                    {
                        var mean = Enumerable.Range(0, k).Select(a => c.Average(i => designs[a].Y[i])).ToArray();
                        return Matrix<double>.Build.Dense(k, k, (a, b) => c.Sum(i => (designs[a].Y[i] - mean[a]) * (designs[b].Y[i] - mean[b])) / (c.Count - 1));
                    }).ToList();
                    var bm = BoxM(covsByCell, cells.Select(c => (double)c.Count).ToList());
                    var bt = p.Add(new PivotTable("Box's Test of Equality of Covariance Matrices(a)") { RowLabelLevels = 1 });
                    bt.Headers("Value");
                    bt.AddRow("Box's M", Cell.Num(bm.BoxM, 3));
                    bt.AddRow("F", Cell.Num(bm.F, 3));
                    bt.AddRow("df1", Cell.Count(bm.Df1));
                    bt.AddRow("df2", Cell.Num(bm.Df2, 3));
                    bt.AddRow("Sig.", Cell.Sig(bm.Sig));
                    bt.Footnotes.Add("Tests the null hypothesis that the observed covariance matrices of the dependent variables are equal across groups.");
                    bt.Footnotes.Add($"a. Design: {DesignText(d0)}");
                }
                else p.Warn($"{proc}: Box's M needs at least two cells with more cases than dependent variables.");
            }

            // Hypothesis SSCP of each effect.
            var effects = new List<(string Name, Matrix<double> H, double Df)>();
            if (ssType == 3)
            {
                var noInt = Sscp(d0.Terms, false);
                if (noInt != null) effects.Add(("Intercept", noInt - e, 1));
                foreach (var term in d0.Terms)
                {
                    var reduced = d0.Terms.Where(x => x != term).ToList();
                    var r = Sscp(reduced, true);
                    if (r != null) effects.Add((term.Name, r - e, xFull.Rank() - d0.Matrix(reduced, true).Rank()));
                }
            }
            else
            {
                var prev = Sscp([], false)!;
                var included = new List<Term>();
                var cur = Sscp([], true)!;
                effects.Add(("Intercept", prev - cur, 1));
                int prevRank = 1;
                foreach (var term in d0.Terms)
                {
                    included.Add(term);
                    var next = Sscp(included, true);
                    if (next == null) continue;
                    int rank = d0.Matrix(included, true).Rank();
                    effects.Add((term.Name, cur - next, rank - prevRank));
                    cur = next; prevRank = rank;
                }
            }

            var mt = p.Add(new PivotTable("Multivariate Tests(a)") { RowLabelLevels = 2 });
            mt.CornerLabels.Add("Effect");
            if (etasq) mt.Headers("Value", "F", "Hypothesis df", "Error df", "Sig.", "Partial Eta Squared");
            else mt.Headers("Value", "F", "Hypothesis df", "Error df", "Sig.");
            foreach (var (name, h, df) in effects)
            {
                if (df <= 0) continue;
                bool first = true;
                foreach (var test in MultivariateTests(h, e, df, dfe))
                {
                    var cells = new List<Cell> { Cell.Num(test.Value, 3), Cell.Num(test.F, 3), Cell.Num(test.Df1, 3), Cell.Num(test.Df2, 3), Cell.Sig(test.Sig) };
                    if (etasq) cells.Add(Cell.Num(test.EtaSq, 3));
                    mt.AddRow([first ? name : "", test.Name], cells.ToArray()).GroupStart = first;
                    first = false;
                }
            }
            mt.Footnotes.Add($"a. Design: {DesignText(d0)}");

            if (print.Contains("HOMOGENEITY") && factors.Count > 0)
                foreach (var d in designs) if (LinearModel.Fit(d.Matrix(d.Terms, true), d.Y, d.W) is { } f) p.Add(Levene(d, f));
            foreach (var d in designs)
                if (LinearModel.Fit(d.Matrix(d.Terms, true), d.Y, d.W) is { } full) p.Add(EffectsTable(d, full, ssType, etasq));

            if (print.Contains("RSSCP"))
            {
                var rt = p.Add(new PivotTable("Residual SSCP Matrix") { RowLabelLevels = 2 });
                rt.Headers(deps.Select(v => v.Name).ToArray());
                var cov = e / dfe;
                var sd = Enumerable.Range(0, k).Select(i => M.Sqrt(cov[i, i])).ToArray();
                foreach (var (label, mat) in new[] { ("Sum-of-Squares and Cross-Products", e), ("Covariance", cov),
                             ("Correlation", Matrix<double>.Build.Dense(k, k, (a, b) => cov[a, b] / (sd[a] * sd[b]))) })
                    for (int a = 0; a < k; a++)
                        rt.AddRow([a == 0 ? label : "", deps[a].Name], Enumerable.Range(0, k).Select(b => Cell.Num(mat[a, b], 3)).ToArray()).GroupStart = a == 0;
                rt.Footnotes.Add("Based on Type " + (ssType == 1 ? "I" : "III") + " Sum of Squares");
            }
        });
    }

    /// <summary>GLM dep1 dep2 ... BY factors WITH covariates (multivariate).</summary>
    private static void GlmMultivariate(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var tokens = c.Main.Tokens;
        int pos = 0;
        var deps = VarList.Resolve(ds, tokens, ref pos);
        var factors = new List<Variable>();
        var covs = new List<Variable>();
        if (pos < tokens.Count && tokens[pos].Is("BY")) { pos++; factors = VarList.Resolve(ds, tokens, ref pos); }
        if (pos < tokens.Count && tokens[pos].Is("WITH")) { pos++; covs = VarList.Resolve(ds, tokens, ref pos); }
        if (pos < tokens.Count) throw new SyntaxException($"GLM: unexpected \"{tokens[pos].Text}\".");
        if (factors.Count == 0 && covs.Count == 0) throw new SyntaxException("GLM: specify at least one factor (BY) or covariate (WITH).");
        if (c.HasSub("WSFACTOR")) throw new SyntaxException("GLM: repeated measures (/WSFACTOR) are not supported yet.");
        int ssType = (int)(c.Sub("METHOD")?.NumberArg("SSTYPE") ?? 3);
        if (ssType is not (1 or 3)) { p.Warn($"GLM: Type {ssType} sums of squares are not supported yet; Type III is used."); ssType = 3; }
        if (c.Sub("INTERCEPT")?.Has("EXCLUDE") == true) p.Warn("GLM: INTERCEPT=EXCLUDE is not supported yet; the intercept is included.");
        var print = c.Subs("PRINT").SelectMany(x => x.Tokens).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToHashSet();
        foreach (var unsupported in print.Intersect(["OPOWER", "TEST", "LOF", "GEF", "SSCP", "PARAMETER"]))
            p.Warn($"GLM: /PRINT {unsupported} is not supported yet for several dependent variables.");
        foreach (var sub in new[] { "EMMEANS", "POSTHOC", "PLOT", "SAVE", "LMATRIX", "MMATRIX", "CONTRAST" })
            if (c.HasSub(sub)) p.Warn($"GLM: /{sub} is not supported yet for several dependent variables.");
        double alpha = c.Sub("CRITERIA")?.NumberArg("ALPHA") ?? 0.05;
        Multivariate(s, p, "GLM", deps, factors, covs, ParseDesign(c.Sub("DESIGN"), factors, covs), ssType, print, alpha, null);
    }

    // ================================================================ MANOVA (classic syntax)

    private static void Manova(Session s, Command c, OutputProcedure p)
    {
        const string Proc = "MANOVA";
        var ds = s.Dataset;
        var toks = c.Main.Tokens;
        int pos = 0;
        var deps = VarList.Resolve(ds, toks, ref pos);
        var factors = new List<Variable>();
        var ranges = new Dictionary<Variable, (double Lo, double Hi)>();
        var covs = new List<Variable>();
        if (pos < toks.Count && toks[pos].Is("BY"))
        {
            pos++;
            while (pos < toks.Count && !toks[pos].Is("WITH"))
            {
                var group = VarList.Resolve(ds, toks, ref pos);
                if (group.Count == 0) throw new SyntaxException($"{Proc}: unexpected \"{toks[pos].Text}\".");
                factors.AddRange(group);
                if (pos < toks.Count && toks[pos].IsPunct("("))
                {
                    var nums = new List<double>();
                    pos++;
                    while (pos < toks.Count && !toks[pos].IsPunct(")")) { if (toks[pos].Kind == TokenKind.Number) nums.Add(toks[pos].Number); pos++; }
                    pos++;
                    if (nums.Count != 2) throw new SyntaxException($"{Proc}: a factor range needs a minimum and a maximum, as in a(1,3).");
                    foreach (var f in group) ranges[f] = (nums[0], nums[1]);
                }
            }
        }
        if (pos < toks.Count && toks[pos].Is("WITH")) { pos++; covs = VarList.Resolve(ds, toks, ref pos); }
        if (pos < toks.Count) throw new SyntaxException($"{Proc}: unexpected \"{toks[pos].Text}\".");
        if (deps.Count == 0) throw new SyntaxException($"{Proc}: specify the dependent variables.");
        if (factors.Count == 0 && covs.Count == 0) throw new SyntaxException($"{Proc}: specify factors (BY) or covariates (WITH).");
        foreach (var f in factors.Where(f => !ranges.ContainsKey(f))) throw new SyntaxException($"{Proc}: factor {f.Name} needs a range, as in {f.Name}(1,3).");

        foreach (var sub in c.Subcommands)
        {
            string nm = sub.Name.ToUpperInvariant();
            if (nm is "WSFACTORS" or "WSDESIGN" or "MEASURE" or "TRANSFORM" or "CONTRAST" or "PARTITION" or "PCOMPS" or "DISCRIM" or "SAVE" or "WRITE" or "OUTFILE" or "MATRIX" or "ANALYSIS")
                p.Warn($"{Proc}: /{sub.Name} is not supported yet and was ignored.");
        }
        var method = c.Sub("METHOD");
        int ssType = method?.Has("SEQUENTIAL") == true ? 1 : 3;
        var print = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in c.Subs("PRINT").SelectMany(x => x.Tokens))
        {
            if (t.Is("CELLINFO")) print.Add("DESCRIPTIVE");
            if (t.Is("HOMOGENEITY")) print.Add("HOMOGENEITY");
            if (t.Is("ERROR") || t.Is("SSCP")) print.Add("RSSCP");
            if (t.Is("EFSIZE")) print.Add("ETASQ");
        }
        var terms = ParseDesign(c.Subs("DESIGN").LastOrDefault(), factors, covs);
        bool Keep(int r) => factors.All(f => { double v = Num(s, f, r); var (lo, hi) = ranges[f]; return double.IsNaN(v) || v >= lo && v <= hi && v == M.Floor(v); });

        if (deps.Count == 1)
        {
            ForEachGroup(s, p, g =>
            {
                var design = Prepare(s, g.Rows.Where(Keep).ToList(), deps[0], factors, covs, terms);
                if (design.Rows.Count == 0) { p.Warn($"{Proc}: there are no valid cases for this analysis."); return; }
                if (factors.Count > 0) p.Add(BetweenSubjectsFactors(s, design));
                if (print.Contains("DESCRIPTIVE")) p.Add(Descriptives(s, design));
                if (LinearModel.Fit(design.Matrix(design.Terms, true), design.Y, design.W) is { } full) p.Add(EffectsTable(design, full, ssType, print.Contains("ETASQ")));
                else p.Warn($"{Proc}: the design matrix is singular.");
            });
            return;
        }
        Multivariate(s, p, Proc, deps, factors, covs, terms, ssType, print, 0.05, Keep);
    }
}
