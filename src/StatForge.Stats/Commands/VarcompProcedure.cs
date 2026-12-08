using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// VARCOMP: variance components of random effects in a mixed model y = Xβ + Σ Zᵢuᵢ + e, by MINQUE(0/1), ANOVA (Type I or III
/// sums of squares and their expected mean squares), maximum likelihood or restricted maximum likelihood (Fisher scoring).
/// </summary>
public static class VarcompProcedure
{
    private const string Proc = "VARCOMP";

    public static void RegisterAll() => Session.Register("VARCOMP", "Variance Components", Run);

    /// <summary>A model term: factors (indices) and covariates (indices); random when it contains a random factor.</summary>
    private sealed record Term(int[] Factors, int[] Covs, bool Random, string Name);

    /// <summary>Variance component estimates (random terms, then error) and, for ML / REML, the asymptotic covariance and history.</summary>
    public sealed record Result(double[] Estimates, Matrix<double>? Cov, List<(int Iter, double LogLik, double[] Est)> History, bool Converged);

    // ================================================================ estimation

    private static Matrix<double> Inv(Matrix<double> a) => a.PseudoInverse();

    /// <summary>Q = V⁻¹ − V⁻¹X(X'V⁻¹X)⁻X'V⁻¹ (projection that removes the fixed effects).</summary>
    private static Matrix<double> QMatrix(Matrix<double> x, Matrix<double> vinv)
    {
        var vx = vinv * x;
        return vinv - vx * Inv(x.TransposeThisAndMultiply(vx)) * vx.Transpose();
    }

    /// <summary>MINQUE with prior weights (1 for every component, or only the error for MINQUE(0)).</summary>
    public static double[] Minque(Matrix<double> x, IReadOnlyList<Matrix<double>> vs, Vector<double> y, double[] prior)
    {
        int n = x.RowCount, k = vs.Count;
        var v0 = Matrix<double>.Build.Dense(n, n);
        for (int i = 0; i < k; i++) v0 += vs[i] * prior[i];
        var q = QMatrix(x, Inv(v0));
        var qv = vs.Select(vi => q * vi).ToArray();
        var s = Matrix<double>.Build.Dense(k, k, (i, j) => (qv[i] * qv[j]).Trace());
        var qy = q * y;
        var rhs = Vector<double>.Build.Dense(k, i => qy * (vs[i] * qy));
        return (Inv(s) * rhs).ToArray();
    }

    /// <summary>ML or REML by Fisher scoring, components kept non-negative. vs includes the identity (error) last.</summary>
    public static Result Likelihood(Matrix<double> x, IReadOnlyList<Matrix<double>> vs, Vector<double> y, bool reml, int maxIter = 50, double converge = 1e-8)
    {
        int n = x.RowCount, k = vs.Count;
        var theta = Minque(x, vs, y, Enumerable.Repeat(1.0, k).ToArray()).Select(t => M.Max(t, 1e-6)).ToArray();
        double yy = y * y / n;
        for (int i = 0; i < k; i++) if (!(theta[i] > 0)) theta[i] = 1e-4 * M.Max(yy, 1);
        var history = new List<(int, double, double[])>();
        bool conv = false;
        Matrix<double>? info = null;
        double prevLl = double.NegativeInfinity;
        for (int it = 0; it <= maxIter; it++)
        {
            var v = Matrix<double>.Build.Dense(n, n);
            for (int i = 0; i < k; i++) v += vs[i] * theta[i];
            var vinv = Inv(v);
            var p = reml ? QMatrix(x, vinv) : vinv;
            var xvx = x.TransposeThisAndMultiply(vinv * x);
            var beta = Inv(xvx) * (x.Transpose() * (vinv * y));
            var resid = y - x * beta;
            var py = reml ? p * y : vinv * resid;
            double logdet = v.Determinant() is var det && det > 0 ? M.Log(det) : v.Evd().EigenValues.Sum(e => M.Log(M.Max(e.Real, 1e-300)));
            double ll = reml
                ? -0.5 * (logdet + M.Log(M.Max(xvx.Determinant(), 1e-300)) + y * py + (n - x.Rank()) * M.Log(2 * M.PI))
                : -0.5 * (logdet + resid * py + n * M.Log(2 * M.PI));
            history.Add((it, ll, (double[])theta.Clone()));
            var pv = vs.Select(vi => p * vi).ToArray();
            var score = Vector<double>.Build.Dense(k, i => -0.5 * pv[i].Trace() + 0.5 * (py * (vs[i] * py)));
            info = Matrix<double>.Build.Dense(k, k, (i, j) => 0.5 * (pv[i] * pv[j]).Trace());
            if (it > 0 && M.Abs(ll - prevLl) < converge * M.Max(1, M.Abs(ll))) { conv = true; break; }
            prevLl = ll;
            var step = Inv(info) * score;
            for (int i = 0; i < k; i++) theta[i] = M.Max(theta[i] + step[i], 0);
        }
        return new Result(theta, info == null ? null : Inv(info), history, conv);
    }

    // ================================================================ command

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var (deps, factors, after) = VarList.SplitAt(ds, c.Main.Tokens, "BY");
        var covs = new List<Variable>();
        if (after.Count > 0 && after[0].Is("WITH")) { int pos = 1; covs = VarList.Resolve(ds, after, ref pos); after = after.Skip(pos).ToList(); }
        if (deps.Count != 1) throw new SyntaxException($"{Proc}: specify one dependent variable BY factors [WITH covariates].");
        if (after.Count > 0) throw new SyntaxException($"{Proc}: unexpected \"{after[0].Text}\".");
        var dep = deps[0];
        RequireNumeric(covs.Append(dep), Proc);
        var random = c.Sub("RANDOM") is { } rs ? VarList.Resolve(ds, rs.Tokens.Where(t => !t.IsPunct("=")).ToList()) : [];
        if (random.Count == 0) throw new SyntaxException($"{Proc}: /RANDOM must name at least one of the factors.");
        foreach (var r in random) if (!factors.Contains(r)) throw new SyntaxException($"{Proc}: random factor {r.Name} is not one of the factors.");
        if (c.HasSub("REGWGT")) throw new SyntaxException($"{Proc}: /REGWGT is not supported yet.");
        if (c.HasSub("OUTFILE")) p.Warn($"{Proc}: /OUTFILE is not supported yet; nothing was saved.");
        if (s.WeightVariable != null) p.Warn($"{Proc}: case weights are ignored.");

        var ms = c.Sub("METHOD");
        string method = ms == null ? "MINQUE1" : ms.Has("ML") ? "ML" : ms.Has("REML") ? "REML" : ms.Has("SSTYPE") ? "ANOVA" : ms.Has("MINQUE") ? "MINQUE" : "MINQUE1";
        if (method == "MINQUE") method = ms!.NumberArg("MINQUE") == 0 ? "MINQUE0" : "MINQUE1";
        int ssType = method == "ANOVA" ? (int)(ms!.NumberArg("SSTYPE") ?? 3) : 3;
        if (method == "ANOVA" && ssType is not (1 or 3)) throw new SyntaxException($"{Proc}: SSTYPE must be 1 or 3.");
        bool intercept = c.Sub("INTERCEPT")?.Has("EXCLUDE") != true;
        var crit = c.Sub("CRITERIA");
        int maxIter = (int)(crit?.NumberArg("ITERATE") ?? 50);
        double converge = crit?.NumberArg("CONVERGE") ?? 1e-8;
        var print = c.Sub("PRINT");
        bool include = c.Sub("MISSING")?.Has("INCLUDE") == true;

        // Design terms: /DESIGN, or every main effect and every interaction of the factors, then covariates.
        int nf = factors.Count;
        Term Make(int[] fs, int[] cs)
        {
            string name = string.Join(" * ", fs.Select(f => factors[f].Name).Concat(cs.Select(k => covs[k].Name)));
            return new Term(fs, cs, fs.Any(f => random.Contains(factors[f])), name);
        }
        var terms = new List<Term>();
        var designToks = c.Sub("DESIGN")?.Tokens.Where(t => !t.IsPunct("=")).ToList() ?? [];
        if (designToks.Any(t => t.Is("INTERCEPT"))) { intercept = true; designToks = designToks.Where(t => !t.Is("INTERCEPT")).ToList(); }
        if (designToks.Count > 0)
        {
            var cur = new List<string>();
            bool join = false;
            void Flush()
            {
                if (cur.Count == 0) return;
                var fs = new List<int>(); var cs = new List<int>();
                foreach (var nme in cur)
                {
                    int fi = factors.FindIndex(v => v.Name.Equals(nme, StringComparison.OrdinalIgnoreCase));
                    int ci = covs.FindIndex(v => v.Name.Equals(nme, StringComparison.OrdinalIgnoreCase));
                    if (fi >= 0) fs.Add(fi); else if (ci >= 0) cs.Add(ci); else throw new SyntaxException($"{Proc}: {nme} on /DESIGN is not a factor or covariate.");
                }
                terms.Add(Make([.. fs], [.. cs]));
                cur = [];
            }
            foreach (var t in designToks)
            {
                if (t.IsPunct("*") || t.Is("BY")) { join = true; continue; }
                if (t.IsPunct("(") || t.IsPunct(")")) throw new SyntaxException($"{Proc}: nested terms on /DESIGN are not supported yet.");
                if (!join) Flush();
                cur.Add(t.Text);
                join = false;
            }
            Flush();
        }
        else
        {
            for (int size = 1; size <= nf; size++)
                for (int mask = 1; mask < 1 << nf; mask++)
                    if (System.Numerics.BitOperations.PopCount((uint)mask) == size)
                        terms.Add(Make(Enumerable.Range(0, nf).Where(i => (mask & (1 << i)) != 0).ToArray(), []));
            for (int k = 0; k < covs.Count; k++) terms.Add(Make([], [k]));
        }
        var fixedTerms = terms.Where(t => !t.Random).ToList();
        var randomTerms = terms.Where(t => t.Random).ToList();
        if (randomTerms.Count == 0) throw new SyntaxException($"{Proc}: the design has no random effects.");

        ForEachGroup(s, p, g =>
        {
            bool Miss(Variable v, int r) => include ? (!v.IsString && double.IsNaN(Num(s, v, r))) : s.IsMissing(v, r);
            var rows = g.Rows.Where(r => !Miss(dep, r) && factors.All(f => !Miss(f, r)) && covs.All(v => !Miss(v, r))).ToList();
            int n = rows.Count;
            if (n < 2) { p.Warn($"{Proc}: there are too few valid cases."); return; }
            if (n > 3000) { p.Warn($"{Proc}: more than 3000 cases are not supported yet (dense n × n matrices)."); return; }
            var cats = factors.Select(f => Categories(s, f, rows)).ToList();
            var idx = factors.Select((f, fi) => { var keys = cats[fi].Select(KeyOf).ToList(); return rows.Select(r => keys.FindIndex(k => k.Equals(Key(s, f, r)))).ToArray(); }).ToArray();
            var cv = covs.Select(v => rows.Select(r => Num(s, v, r)).ToArray()).ToArray();
            var y = Vector<double>.Build.DenseOfEnumerable(rows.Select(r => Num(s, dep, r)));

            // Fixed part: effect coding; random part: one indicator column per level combination.
            List<double[]> FixedCols(Term t)
            {
                var cols = new List<double[]> { Enumerable.Repeat(1.0, n).ToArray() };
                foreach (int f in t.Factors)
                {
                    int k = cats[f].Count;
                    var next = new List<double[]>();
                    foreach (var col in cols)
                        for (int j = 0; j < k - 1; j++)
                            next.Add(Enumerable.Range(0, n).Select(i => col[i] * (idx[f][i] == j ? 1 : idx[f][i] == k - 1 ? -1 : 0)).ToArray());
                    cols = next;
                }
                foreach (int ci in t.Covs) cols = cols.Select(col => col.Select((v, i) => v * cv[ci][i]).ToArray()).ToList();
                return cols;
            }
            Matrix<double> Fixed(IEnumerable<Term> ts, bool withIntercept)
            {
                var cols = new List<double[]>();
                if (withIntercept) cols.Add(Enumerable.Repeat(1.0, n).ToArray());
                foreach (var t in ts) cols.AddRange(FixedCols(t));
                return cols.Count == 0 ? Matrix<double>.Build.Dense(n, 0) : Matrix<double>.Build.DenseOfColumnArrays(cols);
            }
            Matrix<double> ZOf(Term t)
            {
                var keys = Enumerable.Range(0, n).Select(i => string.Join(",", t.Factors.Select(f => idx[f][i]))).ToArray();
                var levels = keys.Distinct().ToList();
                var z = Matrix<double>.Build.Dense(n, levels.Count, (i, j) => keys[i] == levels[j] ? 1 : 0);
                foreach (int ci in t.Covs) for (int i = 0; i < n; i++) z.SetRow(i, z.Row(i) * cv[ci][i]);
                return z;
            }
            var x = Fixed(fixedTerms, intercept);
            var zs = randomTerms.Select(ZOf).ToList();
            var vs = zs.Select(z => z * z.Transpose()).Append(Matrix<double>.Build.DenseIdentity(n)).ToList();
            var names = randomTerms.Select(t => $"Var({t.Name})").Append("Var(Error)").ToList();

            var fl = p.Add(new PivotTable("Factor Level Information") { RowLabelLevels = 2 });
            fl.Headers("N");
            for (int f = 0; f < nf; f++)
                for (int j = 0; j < cats[f].Count; j++)
                    fl.AddRow([factors[f].DisplayName, cats[f][j].Label], Cell.Count(idx[f].Count(v => v == j)));
            fl.Footnotes.Add($"Dependent Variable: {dep.DisplayName}");

            double[] est;
            Result? lik = null;
            string methodText;
            switch (method)
            {
                case "ML":
                case "REML":
                    lik = Likelihood(x, vs, y, method == "REML", maxIter, converge);
                    est = lik.Estimates;
                    methodText = method == "ML" ? "Maximum Likelihood Estimation" : "Restricted Maximum Likelihood Estimation";
                    if (!lik.Converged) p.Warn($"{Proc}: the iterations did not converge in {maxIter} steps.");
                    break;
                case "ANOVA":
                    est = AnovaMethod(p, x, fixedTerms, randomTerms, Fixed, zs, y, ssType, intercept, print, names);
                    methodText = $"ANOVA (Type {(ssType == 1 ? "I" : "III")} Sum of Squares)";
                    break;
                default:
                    est = Minque(x, vs, y, method == "MINQUE0" ? [.. Enumerable.Repeat(0.0, zs.Count), 1.0] : [.. Enumerable.Repeat(1.0, vs.Count)]);
                    methodText = $"Minimum Norm Quadratic Unbiased Estimation (Weight = {(method == "MINQUE0" ? "0" : "1")} for Random Effects and Residual)";
                    break;
            }

            var vt = p.Add(new PivotTable("Variance Estimates") { RowLabelLevels = 1 });
            vt.Headers("Estimate");
            vt.CornerLabels.Add("Component");
            for (int i = 0; i < est.Length; i++) vt.AddRow(names[i], Cell.Num(est[i], 3).WithMarker(est[i] < 0 ? "a" : ""));
            vt.Footnotes.Add($"Dependent Variable: {dep.DisplayName}");
            vt.Footnotes.Add($"Method: {methodText}");
            if (est.Any(e => e < 0)) vt.Footnotes.Add("a. A negative estimate; the component may be zero or the model inappropriate.");

            if (lik != null)
            {
                if (print?.Has("HISTORY") == true)
                {
                    var ht = p.Add(new PivotTable("Iteration History") { RowLabelLevels = 1 });
                    ht.Headers([.. new[] { "Log-likelihood" }, .. names]);
                    ht.CornerLabels.Add("Iteration");
                    foreach (var (it, ll, e) in lik.History) ht.AddRow(it.ToString(), [Cell.Num(ll, 3), .. e.Select(v => Cell.Num(v, 3))]);
                }
                if (lik.Cov != null)
                {
                    var ct = p.Add(new PivotTable("Asymptotic Covariance Matrix") { RowLabelLevels = 1 });
                    ct.Headers(names.ToArray());
                    for (int i = 0; i < names.Count; i++) ct.AddRow(names[i], Enumerable.Range(0, names.Count).Select(j => Cell.Num(lik.Cov[i, j], 3)).ToArray());
                    ct.Footnotes.Add($"Dependent Variable: {dep.DisplayName}");
                    ct.Footnotes.Add($"Method: {methodText}");
                }
            }
        });
    }

    /// <summary>
    /// ANOVA estimates: sums of squares of the random terms (Type I sequential or Type III reduced-model) and their expected mean squares
    /// E[MS] = σ²ₑ + Σⱼ cⱼσ²ⱼ, cⱼ = tr(Zⱼ'(P_full − P_reduced)Zⱼ)/df; the system of random-term and error equations is solved.
    /// </summary>
    private static double[] AnovaMethod(OutputProcedure p, Matrix<double> xFixed, List<Term> fixedTerms, List<Term> randomTerms,
        Func<IEnumerable<Term>, bool, Matrix<double>> build, List<Matrix<double>> zs, Vector<double> y, int ssType, bool intercept, Subcommand? print, List<string> names)
    {
        int n = y.Count, k = randomTerms.Count;
        Matrix<double> Proj(Matrix<double> x) => x.ColumnCount == 0 ? Matrix<double>.Build.Dense(n, n) : x * x.PseudoInverse();
        double Rank(Matrix<double> x) => x.ColumnCount == 0 ? 0 : x.Rank();
        var allTerms = fixedTerms.Concat(randomTerms).ToList();
        var xFull = build(allTerms, intercept);
        var pFull = Proj(xFull);
        double dfe = n - Rank(xFull);
        double sse = y * ((Matrix<double>.Build.DenseIdentity(n) - pFull) * y);
        var rows = new List<(string Name, double Ss, double Df, double[] Coef)>();
        for (int ti = 0; ti < allTerms.Count; ti++)
        {
            var term = allTerms[ti];
            Matrix<double> xWith, xWithout;
            if (ssType == 1)
            {
                xWith = build(allTerms.Take(ti + 1), intercept);
                xWithout = build(allTerms.Take(ti), intercept);
            }
            else
            {
                xWith = xFull;
                xWithout = build(allTerms.Where(t => t != term), intercept);
            }
            var mdiff = Proj(xWith) - Proj(xWithout);
            double df = Rank(xWith) - Rank(xWithout);
            double ss = y * (mdiff * y);
            var coef = zs.Select(z => df > 0 ? (z.Transpose() * mdiff * z).Trace() / df : 0).ToArray();
            rows.Add((term.Name, ss, df, coef));
        }
        // Solve: for each random term, MS = Σ c σ² + σ²ₑ; and MSE = σ²ₑ.
        double mse = sse / dfe;
        var a = Matrix<double>.Build.Dense(k, k);
        var b = Vector<double>.Build.Dense(k);
        for (int i = 0; i < k; i++)
        {
            var r = rows[fixedTerms.Count + i];
            for (int j = 0; j < k; j++) a[i, j] = r.Coef[j];
            b[i] = r.Ss / r.Df - mse;
        }
        var sol = a.PseudoInverse() * b;

        if (print?.Has("SS") == true)
        {
            var t = p.Add(new PivotTable("ANOVA") { RowLabelLevels = 1 });
            t.Headers("Sum of Squares", "df", "Mean Square");
            t.CornerLabels.Add("Source");
            foreach (var r in rows) t.AddRow(r.Name, Cell.Num(r.Ss, 3), Cell.Count(r.Df), Cell.Num(r.Ss / r.Df, 3));
            t.AddRow("Error", Cell.Num(sse, 3), Cell.Count(dfe), Cell.Num(mse, 3));
            t.AddRow("Total", Cell.Num(y * y, 3), Cell.Count(n), Cell.Empty);
            t.Footnotes.Add($"Type {(ssType == 1 ? "I" : "III")} sums of squares.");
        }
        if (print?.Has("EMS") == true)
        {
            var t = p.Add(new PivotTable("Expected Mean Squares") { RowLabelLevels = 1 });
            t.HeaderRow(new HeaderCell("Variance Component", names.Count));
            t.Headers(names.ToArray());
            t.CornerLabels.Add("Source");
            foreach (var r in rows) t.AddRow(r.Name, [.. r.Coef.Select(v => Cell.Num(v, 3)), Cell.Num(1, 3)]);
            t.AddRow("Error", [.. Enumerable.Range(0, k).Select(_ => Cell.Num(0, 3)), Cell.Num(1, 3)]);
            t.Footnotes.Add("Expected mean squares are based on the Type " + (ssType == 1 ? "I" : "III") + " sums of squares; fixed-effect quadratic terms are omitted.");
        }
        return [.. sol, mse];
    }
}
