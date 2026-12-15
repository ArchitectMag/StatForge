using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// Loglinear models of contingency tables. HILOGLINEAR fits hierarchical models by iterative proportional fitting,
/// with K-way tests, partial associations and backward elimination; GENLOG fits Poisson (or multinomial) loglinear
/// models with indicator coding and cell covariates.
/// </summary>
public static class LoglinearProcedures
{
    public static void RegisterAll()
    {
        Session.Register("HILOGLINEAR", "Hierarchical Loglinear Analysis", Hiloglinear);
        Session.Register("GENLOG", "General Loglinear Analysis", Genlog);
    }

    // ================================================================ table

    /// <summary>A full crossing of factors: cell counts in row-major order (last factor fastest).</summary>
    internal sealed class Table
    {
        public required int[] Levels { get; init; }
        public required double[] Counts { get; init; }
        public int Cells => Counts.Length;

        public int[] Index(int cell)
        {
            var idx = new int[Levels.Length];
            for (int f = Levels.Length - 1; f >= 0; f--) { idx[f] = cell % Levels[f]; cell /= Levels[f]; }
            return idx;
        }

        /// <summary>Margin over a set of factors: the cell's position in that margin.</summary>
        public int MarginKey(int cell, IReadOnlyList<int> factors)
        {
            var idx = Index(cell);
            int key = 0;
            foreach (int f in factors) key = key * Levels[f] + idx[f];
            return key;
        }

        public int MarginSize(IReadOnlyList<int> factors) => factors.Aggregate(1, (a, f) => a * Levels[f]);
    }

    /// <summary>Iterative proportional fitting of the hierarchical model with the given generating classes.</summary>
    internal static (double[] Fitted, int Iterations) Ipf(Table t, List<int[]> classes, int maxIter = 200, double converge = 1e-8)
    {
        double total = t.Counts.Sum();
        var fit = Enumerable.Repeat(total / t.Cells, t.Cells).ToArray();
        if (classes.Count == 0) return (fit, 0);
        int it = 0;
        while (it < maxIter)
        {
            it++;
            double change = 0;
            foreach (var cls in classes)
            {
                int size = t.MarginSize(cls);
                var obs = new double[size];
                var fm = new double[size];
                var keys = new int[t.Cells];
                for (int c = 0; c < t.Cells; c++)
                {
                    keys[c] = t.MarginKey(c, cls);
                    obs[keys[c]] += t.Counts[c];
                    fm[keys[c]] += fit[c];
                }
                for (int c = 0; c < t.Cells; c++)
                {
                    double nv = fm[keys[c]] > 0 ? fit[c] * obs[keys[c]] / fm[keys[c]] : 0;
                    change = M.Max(change, M.Abs(nv - fit[c]));
                    fit[c] = nv;
                }
            }
            if (change < converge) break;
        }
        return (fit, it);
    }

    /// <summary>Every non-empty subset of the generating classes (the model's terms), without duplicates.</summary>
    internal static List<int[]> Terms(List<int[]> classes)
    {
        var set = new HashSet<string>();
        var list = new List<int[]>();
        foreach (var cls in classes)
            for (int mask = 1; mask < 1 << cls.Length; mask++)
            {
                var sub = cls.Where((_, i) => (mask & (1 << i)) != 0).OrderBy(x => x).ToArray();
                if (set.Add(string.Join(",", sub))) list.Add(sub);
            }
        return list.OrderBy(x => x.Length).ThenBy(x => string.Join(",", x.Select(v => v.ToString("D3")))).ToList();
    }

    internal static int Df(Table t, List<int[]> classes) =>
        t.Cells - 1 - Terms(classes).Sum(term => term.Aggregate(1, (a, f) => a * (t.Levels[f] - 1)));

    internal static (double Lr, double Pearson) Fit(double[] obs, double[] exp)
    {
        double lr = 0, x2 = 0;
        for (int i = 0; i < obs.Length; i++)
        {
            if (exp[i] <= 0) continue;
            if (obs[i] > 0) lr += 2 * obs[i] * M.Log(obs[i] / exp[i]);
            x2 += (obs[i] - exp[i]) * (obs[i] - exp[i]) / exp[i];
        }
        return (lr, x2);
    }

    /// <summary>Removes contained classes, keeping only the maximal generating classes.</summary>
    internal static List<int[]> Maximal(IEnumerable<int[]> classes)
    {
        var list = classes.Select(c => c.Distinct().OrderBy(x => x).ToArray()).ToList();
        return list.Where((c, i) => !list.Where((o, j) => j != i && o.Length >= c.Length && c.All(o.Contains) && (o.Length > c.Length || j < i)).Any())
            .ToList();
    }

    // ================================================================ Poisson GLM on cells

    internal sealed record PoissonFit(double[] Beta, Matrix<double> Cov, double[] Mu, int Iterations, bool Converged);

    internal static PoissonFit? Poisson(Matrix<double> x, double[] y, int maxIter = 50, double tol = 1e-8)
    {
        int n = x.RowCount, p = x.ColumnCount;
        var eta = y.Select(v => M.Log(v + 0.5)).ToArray();
        var beta = Vector<double>.Build.Dense(p);
        // Start: least squares of log(y + .5).
        var xtx0 = x.TransposeThisAndMultiply(x);
        try { beta = xtx0.Solve(x.TransposeThisAndMultiply(Vector<double>.Build.DenseOfArray(eta))); } catch { }
        int it = 0;
        bool conv = false;
        Matrix<double>? inv = null;
        double[] mu = new double[n];
        while (it < maxIter)
        {
            it++;
            var e = x * beta;
            for (int i = 0; i < n; i++) mu[i] = M.Exp(e[i]);
            var w = x.Clone();
            for (int i = 0; i < n; i++) w.SetRow(i, x.Row(i) * mu[i]);
            var info = x.TransposeThisAndMultiply(w);
            var score = x.TransposeThisAndMultiply(Vector<double>.Build.Dense(n, i => y[i] - mu[i]));
            try { inv = info.Inverse(); } catch { return null; }
            if (inv.Enumerate().Any(double.IsNaN)) return null;
            var step = inv * score;
            beta += step;
            if (step.AbsoluteMaximum() < tol) { conv = true; break; }
        }
        var ef = x * beta;
        for (int i = 0; i < n; i++) mu[i] = M.Exp(ef[i]);
        var wf = x.Clone();
        for (int i = 0; i < n; i++) wf.SetRow(i, x.Row(i) * mu[i]);
        inv = x.TransposeThisAndMultiply(wf).Inverse();
        return new PoissonFit(beta.ToArray(), inv, (double[])mu.Clone(), it, conv);
    }

    // ================================================================ shared parsing

    internal sealed record Factor(Variable Var, double Lo, double Hi);

    /// <summary>"a(1,2) b c(1,3)": factors with integer ranges (a range applies to the names before it).</summary>
    internal static List<Factor> RangedFactors(Dataset ds, List<Token> spec, ref int pos, string proc, bool rangeRequired)
    {
        var factors = new List<Factor>();
        var pending = new List<Variable>();
        while (pos < spec.Count && !spec[pos].Is("WITH"))
        {
            if (spec[pos].IsPunct("("))
            {
                var nums = new List<double>();
                pos++;
                while (pos < spec.Count && !spec[pos].IsPunct(")")) { if (spec[pos].Kind == TokenKind.Number) nums.Add(spec[pos].Number); pos++; }
                pos++;
                if (nums.Count != 2 || nums[0] > nums[1] || pending.Count == 0) throw new SyntaxException($"{proc}: a factor range must be (min,max), e.g. a(1,3).");
                factors.AddRange(pending.Select(v => new Factor(v, nums[0], nums[1])));
                pending.Clear();
                continue;
            }
            if (spec[pos].Is("BY")) { pos++; continue; }
            var list = VarList.Resolve(ds, spec, ref pos);
            if (list.Count == 0) throw new SyntaxException($"{proc}: unexpected \"{spec[pos].Text}\".");
            pending.AddRange(list);
        }
        if (pending.Count > 0)
        {
            if (rangeRequired) throw new SyntaxException($"{proc}: factor {pending[0].Name} needs a range, e.g. {pending[0].Name}(1,3).");
            factors.AddRange(pending.Select(v => new Factor(v, double.NaN, double.NaN)));
        }
        return factors;
    }

    /// <summary>Design terms written "a b a*b" or "a BY b"; each term is a list of names.</summary>
    private static List<List<string>> DesignTerms(List<Token> toks, string proc)
    {
        var terms = new List<List<string>>();
        List<string>? cur = null;
        bool join = false;
        foreach (var t in toks)
        {
            if (t.IsPunct("*") || t.Is("BY")) { join = true; continue; }
            if (t.IsPunct("=") || t.IsPunct(",")) continue;
            if (t.Kind != TokenKind.Identifier) throw new SyntaxException($"{proc}: unexpected \"{t.Text}\" on /DESIGN.");
            if (join && cur != null) cur.Add(t.Text);
            else { cur = [t.Text]; terms.Add(cur); }
            join = false;
        }
        return terms;
    }

    private static string CellLabel(Variable v, double value) => Session.FormatValue(v, value);

    // ================================================================ HILOGLINEAR

    private static void Hiloglinear(Session s, Command c, OutputProcedure p)
    {
        const string proc = "HILOGLINEAR";
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        int pos = 0;
        var factors = RangedFactors(ds, spec, ref pos, proc, rangeRequired: true);
        if (pos < spec.Count) throw new SyntaxException($"{proc}: unexpected \"{spec[pos].Text}\".");
        if (factors.Count < 2) throw new SyntaxException($"{proc}: specify at least two factors.");
        if (factors.Count > 10) throw new SyntaxException($"{proc}: at most 10 factors are allowed.");
        RequireNumeric(factors.Select(f => f.Var), proc);
        int nf = factors.Count;
        var crit = c.Sub("CRITERIA");
        int maxIter = (int)(crit?.NumberArg("ITERATE") ?? 20);
        double pEnter = crit?.NumberArg("P") ?? 0.05;
        double delta = crit?.NumberArg("DELTA") ?? 0.5;
        int maxSteps = (int)(crit?.NumberArg("MAXSTEPS") ?? 10);
        double? converge = crit?.NumberArg("CONVERGE");
        bool backward = c.Sub("METHOD")?.Has("BACKWARD") == true;
        int maxOrder = c.Sub("MAXORDER")?.Tokens.Where(t => t.Kind == TokenKind.Number).Select(t => (int)t.Number).DefaultIfEmpty(nf).First() ?? nf;
        var print = c.Sub("PRINT");
        bool pAll = print?.Has("ALL") == true, pNone = print?.Has("NONE") == true;
        bool Pr(string k, bool def) => pAll || (!pNone && (print == null || print.Has("DEFAULT") ? def : print.Has(k)));
        if (c.HasSub("CWEIGHT")) p.Warn($"{proc}: /CWEIGHT (structural zeros) is not supported yet and was ignored.");
        if (c.Sub("PLOT") is { } pl && !pl.Has("NONE")) p.Warn($"{proc}: /PLOT is not supported yet; no plots are drawn.");
        bool include = c.Sub("MISSING")?.Has("INCLUDE") == true;

        // Designs: each /DESIGN after the variable list; none means the saturated model (limited by MAXORDER).
        var designs = c.Subs("DESIGN").Select(d => DesignTerms(d.Tokens, proc)).ToList();
        if (designs.Count == 0 || designs.All(d => d.Count == 0)) designs = [[]];

        ForEachGroup(s, p, g =>
        {
            bool Miss(Variable v, int r) => include ? double.IsNaN(Num(s, v, r)) : s.IsMissing(v, r);
            var rows = g.Rows.Where(r => factors.All(f => !Miss(f.Var, r) && Num(s, f.Var, r) >= f.Lo && Num(s, f.Var, r) <= f.Hi)).ToList();
            var levels = factors.Select(f => (int)(M.Floor(f.Hi) - M.Ceiling(f.Lo) + 1)).ToArray();
            var t = new Table { Levels = levels, Counts = new double[levels.Aggregate(1, (a, b) => a * b)] };
            foreach (var r in rows)
            {
                int cell = 0;
                for (int f = 0; f < nf; f++) cell = cell * levels[f] + (int)(M.Floor(Num(s, factors[f].Var, r)) - M.Ceiling(factors[f].Lo));
                t.Counts[cell] += s.Weight(r);
            }
            double total = t.Counts.Sum();
            if (total <= 0) { p.Warn($"{proc}: there are no valid cases."); return; }
            double conv = converge ?? M.Min(0.25, 1e-3 * t.Counts.Max());

            var info = p.Add(new PivotTable("Data Information") { RowLabelLevels = 2 });
            info.Headers("N");
            info.AddRow(["Cases", "Valid"], Cell.Count(rows.Count));
            info.AddRow(["Cases", "Out of Range or Missing"], Cell.Count(g.Rows.Count - rows.Count));
            info.AddRow(["Cases", "Weighted Valid"], Cell.Num(total, 0));
            for (int f = 0; f < nf; f++) info.AddRow(["Categories", factors[f].Var.DisplayName], Cell.Count(levels[f]));

            string Name(int[] cls) => string.Join("*", cls.Select(f => factors[f].Var.Name));
            Factor FindFactor(string n) => factors.FirstOrDefault(f => f.Var.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
                ?? throw new SyntaxException($"{proc}: {n} on /DESIGN is not one of the factors.");

            int di = 0;
            foreach (var design in designs)
            {
                di++;
                List<int[]> classes;
                if (design.Count == 0)
                {
                    var all = Enumerable.Range(0, nf).ToArray();
                    classes = maxOrder >= nf ? [all] : CombosOf(nf, maxOrder);
                }
                else classes = Maximal(design.Select(term => term.Select(n => factors.IndexOf(FindFactor(n))).ToArray()));
                bool saturated = classes.Count == 1 && classes[0].Length == nf;

                // K-way tests and partial associations for the saturated starting model.
                if (saturated && design.Count == 0)
                {
                    var kt = p.Add(new PivotTable("K-Way and Higher-Order Effects") { RowLabelLevels = 2 });
                    kt.HeaderRow(new HeaderCell("", 2), new HeaderCell("Likelihood Ratio", 2), new HeaderCell("Pearson", 2), new HeaderCell("", 1));
                    kt.Headers("df", "Chi-Square", "Sig.", "Chi-Square", "Sig.", "Number of Iterations");
                    var fits = new List<(double Lr, double X2, int Df, int It)>();
                    for (int k = 0; k <= nf; k++)
                    {
                        var cl = k == 0 ? new List<int[]>() : CombosOf(nf, k);
                        var (fv, itn) = Ipf(t, cl, M.Max(maxIter, 50), 1e-10);
                        var (lr, x2) = Fit(t.Counts, fv);
                        fits.Add((lr, x2, Df(t, cl), itn));
                    }
                    for (int k = 1; k <= nf; k++)
                    {
                        var a = fits[k - 1];
                        kt.AddRow(["K-way and Higher Order Effects", k.ToString()], Cell.Count(a.Df), Cell.Num(a.Lr, 3), Cell.Sig(Sig(a.Lr, a.Df)), Cell.Num(a.X2, 3), Cell.Sig(Sig(a.X2, a.Df)), Cell.Count(a.It));
                    }
                    for (int k = 1; k <= nf; k++)
                    {
                        var a = fits[k - 1]; var b = fits[k];
                        double lr = a.Lr - b.Lr, x2 = a.X2 - b.X2; int df = a.Df - b.Df;
                        kt.AddRow(["K-way Effects", k.ToString()], Cell.Count(df), Cell.Num(lr, 3), Cell.Sig(Sig(lr, df)), Cell.Num(x2, 3), Cell.Sig(Sig(x2, df)), Cell.Count(0));
                    }
                    kt.Footnotes.Add("Tests that K-way and higher order effects are zero, and that K-way effects are zero.");

                    if (Pr("ASSOCIATION", false) && nf > 2)
                    {
                        var at = p.Add(new PivotTable("Partial Associations") { RowLabelLevels = 1 });
                        at.Headers("df", "Partial Chi-Square", "Sig.", "Number of Iterations");
                        for (int k = 1; k < nf; k++)
                        {
                            var kc = CombosOf(nf, k);
                            var (fk, _) = Ipf(t, kc, M.Max(maxIter, 50), 1e-10);
                            double lrK = Fit(t.Counts, fk).Lr;
                            foreach (var eff in kc)
                            {
                                // All k-way effects except this one (its lower-order relatives stay).
                                var without = kc.Where(x => x != eff).ToList();
                                if (k > 1) without.AddRange(CombosOf(nf, k - 1).Where(x => x.All(eff.Contains)));
                                var cls = Maximal(without);
                                var (fw, itw) = Ipf(t, cls, M.Max(maxIter, 50), 1e-10);
                                double lr = Fit(t.Counts, fw).Lr - lrK;
                                int df = eff.Aggregate(1, (a, f) => a * (levels[f] - 1));
                                at.AddRow(Name(eff), Cell.Count(df), Cell.Num(lr, 3), Cell.Sig(Sig(lr, df)), Cell.Count(itw));
                            }
                        }
                    }
                }

                // Backward elimination.
                if (backward)
                {
                    var st = p.Add(new PivotTable("Step Summary") { RowLabelLevels = 3 });
                    st.Headers("Effects", "Chi-Square", "df", "Sig.", "Number of Iterations");
                    var cur = classes;
                    for (int step = 0; step <= maxSteps; step++)
                    {
                        var (fc, itc) = Ipf(t, cur, M.Max(maxIter, 50), 1e-10);
                        double lrc = Fit(t.Counts, fc).Lr;
                        int dfc = Df(t, cur);
                        st.AddRow([step.ToString(), "Generating Class", ""], Cell.Of(string.Join(", ", cur.Select(Name))), Cell.Num(lrc, 3), Cell.Count(dfc), Cell.Sig(Sig(lrc, dfc)), Cell.Count(itc));
                        if (step == maxSteps) break;
                        var cand = new List<(int[] Cls, List<int[]> Model, double Chi, int Df, double P, int It)>();
                        foreach (var cls in cur.Where(x => x.Length > 1 || cur.Count > 1))
                        {
                            var model = cur.Where(x => x != cls).ToList();
                            if (cls.Length > 1) model.AddRange(CombosOf(cls.Length, cls.Length - 1).Select(sub => sub.Select(i => cls[i]).ToArray()));
                            model = Maximal(model);
                            var (fm, itm) = Ipf(t, model, M.Max(maxIter, 50), 1e-10);
                            double chi = Fit(t.Counts, fm).Lr - lrc;
                            int df = Df(t, model) - dfc;
                            cand.Add((cls, model, chi, df, Sig(chi, df), itm));
                        }
                        foreach (var x in cand)
                            st.AddRow([step.ToString(), "Deleted Effect", Name(x.Cls)], Cell.Empty, Cell.Num(x.Chi, 3), Cell.Count(x.Df), Cell.Sig(x.P), Cell.Count(x.It));
                        var best = cand.Where(x => x.P > pEnter).OrderByDescending(x => x.P).FirstOrDefault();
                        if (best.Cls == null) break;
                        cur = best.Model;
                    }
                    st.Footnotes.Add($"At each step, the effect with the largest significance level for the Likelihood Ratio Change is deleted, provided the significance level is larger than {pEnter:0.###}.");
                    classes = cur;
                    saturated = classes.Count == 1 && classes[0].Length == nf;
                }

                // Final model.
                var counts = saturated ? t.Counts.Select(x => x + delta).ToArray() : t.Counts;
                var tt = new Table { Levels = levels, Counts = counts };
                var (fitted, iters) = Ipf(tt, classes, M.Max(maxIter, 1), conv);
                if (saturated) fitted = counts;
                var (lrF, x2F) = Fit(counts, fitted);
                int dfF = Df(t, classes);
                var dt = p.Add(new PivotTable($"Design {di}: Generating Class") { RowLabelLevels = 1 });
                dt.Headers("Generating Class", "Number of Iterations");
                dt.AddRow("Model", Cell.Of(string.Join(", ", classes.Select(Name))), Cell.Count(iters));
                var gf = p.Add(new PivotTable("Goodness-of-Fit Tests") { RowLabelLevels = 1 });
                gf.Headers("Chi-Square", "df", "Sig.");
                gf.AddRow("Likelihood Ratio", Cell.Num(lrF, 3), Cell.Count(dfF), dfF > 0 ? Cell.Sig(Sig(lrF, dfF)) : Cell.Of("."));
                gf.AddRow("Pearson", Cell.Num(x2F, 3), Cell.Count(dfF), dfF > 0 ? Cell.Sig(Sig(x2F, dfF)) : Cell.Of("."));
                if (saturated && delta > 0) gf.Footnotes.Add($"For saturated models, {delta:0.###} has been added to all observed cells.");

                if (Pr("FREQ", true) || Pr("RESID", true))
                {
                    var ct = p.Add(new PivotTable("Cell Counts and Residuals") { RowLabelLevels = nf });
                    ct.HeaderRow(new HeaderCell("Observed", 2), new HeaderCell("Expected", 2), new HeaderCell("", 2));
                    ct.Headers("Count", "%", "Count", "%", "Residuals", "Std. Residuals");
                    for (int cell = 0; cell < t.Cells; cell++)
                    {
                        var idx = t.Index(cell);
                        var lab = idx.Select((li, f) => CellLabel(factors[f].Var, M.Ceiling(factors[f].Lo) + li)).ToArray();
                        double o = counts[cell], e = fitted[cell];
                        ct.AddRow(lab, Cell.Num(o, 3), Cell.Num(100 * o / counts.Sum(), 1), Cell.Num(e, 3), Cell.Num(100 * e / counts.Sum(), 1),
                            Cell.Num(o - e, 3), e > 0 ? Cell.Num((o - e) / M.Sqrt(e), 3) : Cell.Of("."));
                    }
                }

                if (saturated && Pr("ESTIM", false)) SaturatedEstimates(p, factors.Select(f => f.Var).ToList(), tt, levels, Name);
            }
        });

        static double Sig(double chi, int df) => df > 0 ? 1 - ChiSquared.CDF(df, M.Max(0, chi)) : double.NaN;
    }

    private static List<int[]> CombosOf(int n, int k)
    {
        var list = new List<int[]>();
        void Rec(int start, List<int> cur)
        {
            if (cur.Count == k) { list.Add([.. cur]); return; }
            for (int i = start; i < n; i++) { cur.Add(i); Rec(i + 1, cur); cur.RemoveAt(cur.Count - 1); }
        }
        Rec(0, []);
        return list;
    }

    /// <summary>Parameter estimates of the saturated model: effect-coded lambdas of log(count + delta).</summary>
    private static void SaturatedEstimates(OutputProcedure p, List<Variable> vars, Table t, int[] levels, Func<int[], string> name)
    {
        int nf = levels.Length;
        var terms = Terms([Enumerable.Range(0, nf).ToArray()]);
        var cols = new List<(int[] Term, int[] Code)>();
        foreach (var term in terms)
        {
            var codes = new List<int[]> { Array.Empty<int>() };
            foreach (int f in term) codes = codes.SelectMany(cd => Enumerable.Range(0, levels[f] - 1).Select(j => cd.Append(j).ToArray())).ToList();
            foreach (var cd in codes) cols.Add((term, cd));
        }
        var x = Matrix<double>.Build.Dense(t.Cells, cols.Count + 1, (cell, j) =>
        {
            if (j == 0) return 1;
            var (term, code) = cols[j - 1];
            var idx = t.Index(cell);
            double v = 1;
            for (int k = 0; k < term.Length; k++)
            {
                int f = term[k], li = idx[f];
                v *= li == levels[f] - 1 ? -1 : li == code[k] ? 1 : 0;
            }
            return v;
        });
        var fit = Poisson(x, t.Counts);
        if (fit == null) return;
        var pt = p.Add(new PivotTable("Parameter Estimates") { RowLabelLevels = 2 });
        pt.HeaderRow(new HeaderCell("", 4), new HeaderCell("95% Confidence Interval", 2));
        pt.Headers("Estimate", "Std. Error", "Z", "Sig.", "Lower Bound", "Upper Bound");
        var counter = new Dictionary<string, int>();
        for (int j = 1; j <= cols.Count; j++)
        {
            string tn = name(cols[j - 1].Term);
            counter[tn] = counter.GetValueOrDefault(tn) + 1;
            double b = fit.Beta[j], se = M.Sqrt(fit.Cov[j, j]), z = b / se;
            pt.AddRow([tn, counter[tn].ToString()], Cell.Num(b, 3), Cell.Num(se, 3), Cell.Num(z, 3), Cell.Sig(2 * (1 - Normal.CDF(0, 1, M.Abs(z)))),
                Cell.Num(b - 1.959963984540054 * se, 3), Cell.Num(b + 1.959963984540054 * se, 3));
        }
        pt.Footnotes.Add("Parameters use deviation (effect) coding; the last category of each factor is redundant.");
    }

    // ================================================================ GENLOG

    private static void Genlog(Session s, Command c, OutputProcedure p)
    {
        const string proc = "GENLOG";
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        int pos = 0;
        var factors = RangedFactors(ds, spec, ref pos, proc, rangeRequired: false);
        var covs = new List<Variable>();
        if (pos < spec.Count && spec[pos].Is("WITH")) { pos++; covs = VarList.Resolve(ds, spec, ref pos); }
        if (pos < spec.Count) throw new SyntaxException($"{proc}: unexpected \"{spec[pos].Text}\".");
        if (factors.Count == 0) throw new SyntaxException($"{proc}: specify at least one factor.");
        RequireNumeric(covs, proc);
        if (c.HasSub("CSTRUCTURE")) p.Warn($"{proc}: /CSTRUCTURE (cell structure) is not supported yet and was ignored.");
        if (c.HasSub("GRESID") || c.HasSub("GLOR")) p.Warn($"{proc}: /GRESID and /GLOR are not supported yet and were ignored.");
        if (c.Sub("PLOT") is { } pl && !pl.Has("NONE")) p.Warn($"{proc}: /PLOT is not supported yet; no plots are drawn.");
        if (c.HasSub("SAVE")) p.Warn($"{proc}: /SAVE is not supported yet; nothing was saved.");
        bool multinomial = c.Sub("MODEL")?.Has("MULTINOMIAL") == true;
        var crit = c.Sub("CRITERIA");
        int maxIter = (int)(crit?.NumberArg("ITERATE") ?? 20);
        double converge = crit?.NumberArg("CONVERGE") ?? 0.001;
        double delta = crit?.NumberArg("DELTA") ?? 0.5;
        double cin = (crit?.NumberArg("CIN") ?? 95) / 100;
        var print = c.Sub("PRINT");
        bool pAll = print?.Has("ALL") == true, pNone = print?.Has("NONE") == true;
        bool Pr(string k, bool def) => pAll || (!pNone && (print == null || print.Has("DEFAULT") ? def : print.Has(k)));
        bool include = c.Sub("MISSING")?.Has("INCLUDE") == true;
        var designToks = c.Sub("DESIGN")?.Tokens ?? [];

        ForEachGroup(s, p, g =>
        {
            bool Miss(Variable v, int r) => include ? (v.IsString ? false : double.IsNaN(Num(s, v, r))) : s.IsMissing(v, r);
            var rows = g.Rows.Where(r => factors.All(f => !Miss(f.Var, r) && (double.IsNaN(f.Lo) || !f.Var.IsString && Num(s, f.Var, r) >= f.Lo && Num(s, f.Var, r) <= f.Hi))
                && covs.All(v => !Miss(v, r))).ToList();
            if (rows.Count == 0) { p.Warn($"{proc}: there are no valid cases."); return; }
            int nf = factors.Count;
            var cats = factors.Select(f => double.IsNaN(f.Lo)
                ? Categories(s, f.Var, rows)
                : Enumerable.Range(0, (int)(M.Floor(f.Hi) - M.Ceiling(f.Lo) + 1)).Select(k => { double v = M.Ceiling(f.Lo) + k; return new Category(v, null, Session.FormatValue(f.Var, v)); }).ToList()).ToList();
            var levels = cats.Select(x => x.Count).ToArray();
            var keys = cats.Select(x => x.Select(KeyOf).ToList()).ToList();
            var t = new Table { Levels = levels, Counts = new double[levels.Aggregate(1, (a, b) => a * b)] };
            var covSum = covs.Select(_ => new double[t.Cells]).ToArray();
            var cellW = new double[t.Cells];
            foreach (var r in rows)
            {
                int cell = 0;
                for (int f = 0; f < nf; f++) cell = cell * levels[f] + keys[f].FindIndex(k => k.Equals(Key(s, factors[f].Var, r)));
                double w = s.Weight(r);
                t.Counts[cell] += w;
                cellW[cell] += w;
                for (int k = 0; k < covs.Count; k++) covSum[k][cell] += w * Num(s, covs[k], r);
            }
            // Cell covariates: the mean in each cell (0 in empty cells).
            var covCell = covSum.Select(a => a.Select((v, i) => cellW[i] > 0 ? v / cellW[i] : 0).ToArray()).ToArray();

            // Terms: factors (indices < nf) and covariates (nf + k).
            int Find(string n)
            {
                int fi = factors.FindIndex(f => f.Var.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
                if (fi >= 0) return fi;
                int ci = covs.FindIndex(v => v.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
                if (ci >= 0) return nf + ci;
                throw new SyntaxException($"{proc}: {n} on /DESIGN is not a factor or covariate.");
            }
            var terms = DesignTerms(designToks, proc).Select(tm => tm.Select(Find).ToArray()).ToList();
            bool saturatedDefault = terms.Count == 0;
            if (saturatedDefault)
            {
                terms = Terms([Enumerable.Range(0, nf).ToArray()]);
                terms.AddRange(covs.Select((_, k) => new[] { nf + k }));
            }

            // Columns: constant, then every combination of the term's factor levels (indicator coding).
            var colTerm = new List<int>();
            var colCode = new List<int[]>();
            var aliased = new List<bool>();
            for (int ti = 0; ti < terms.Count; ti++)
            {
                var fs = terms[ti].Where(x => x < nf).ToArray();
                var codes = new List<int[]> { Array.Empty<int>() };
                foreach (int f in fs) codes = codes.SelectMany(cd => Enumerable.Range(0, levels[f]).Select(j => cd.Append(j).ToArray())).ToList();
                foreach (var cd in codes)
                {
                    colTerm.Add(ti);
                    colCode.Add(cd);
                    aliased.Add(cd.Select((li, k) => li == levels[fs[k]] - 1).Any(x => x));
                }
            }
            double Value(int col, int cell)
            {
                var term = terms[colTerm[col]];
                var idx = t.Index(cell);
                double v = 1;
                int k = 0;
                foreach (int x in term)
                {
                    if (x >= nf) v *= covCell[x - nf][cell];
                    else { v *= idx[x] == colCode[col][k] ? 1 : 0; k++; }
                }
                return v;
            }
            var free = Enumerable.Range(0, colTerm.Count).Where(j => !aliased[j]).ToList();
            // Drop further columns that are linearly dependent (for example, non-hierarchical designs).
            var keep = new List<int>();
            Matrix<double> Build(List<int> cols) => Matrix<double>.Build.Dense(t.Cells, cols.Count + 1, (cell, j) => j == 0 ? 1 : Value(cols[j - 1], cell));
            foreach (int j in free)
            {
                var trial = keep.Append(j).ToList();
                var xm = Build(trial);
                if (xm.Rank() == trial.Count + 1) keep.Add(j);
                else aliased[j] = true;
            }
            var x = Build(keep);
            bool saturated = x.ColumnCount == t.Cells;
            var y = saturated ? t.Counts.Select(v => v + delta).ToArray() : t.Counts;
            var fit = Poisson(x, y, M.Max(maxIter, 50), 1e-10);
            if (fit == null) { p.Warn($"{proc}: the model could not be estimated (singular information matrix)."); return; }

            double total = t.Counts.Sum();
            var info = p.Add(new PivotTable("Data Information") { RowLabelLevels = 2 });
            info.Headers("N", "Percent");
            info.AddRow(["Cases", "Valid"], Cell.Count(rows.Count), Pct(rows.Count, g.Rows.Count));
            info.AddRow(["Cases", "Missing"], Cell.Count(g.Rows.Count - rows.Count), Pct(g.Rows.Count - rows.Count, g.Rows.Count));
            info.AddRow(["Cases", "Weighted Valid"], Cell.Num(total, 0), Cell.Empty);
            info.AddRow(["Cells", "Defined Cells"], Cell.Count(t.Cells), Cell.Empty);
            info.AddRow(["Cells", "Sampling Zeros"], Cell.Count(t.Counts.Count(v => v == 0)), Cell.Empty);
            for (int f = 0; f < nf; f++) info.AddRow(["Categories", factors[f].Var.DisplayName], Cell.Count(levels[f]), Cell.Empty);

            var ci = p.Add(new PivotTable("Convergence Information") { RowLabelLevels = 1 });
            ci.Headers("Value");
            ci.AddRow("Maximum Number of Iterations", Cell.Count(M.Max(maxIter, 50)));
            ci.AddRow("Converge Tolerance", Cell.Num(converge, 5));
            ci.AddRow("Number of Iterations", Cell.Count(fit.Iterations));
            ci.Footnotes.Add($"Model: {(multinomial ? "Multinomial" : "Poisson")}");
            string designText = "Constant" + string.Concat(terms.Select(tm => " + " + string.Join(" * ", tm.Select(xx => xx < nf ? factors[xx].Var.Name : covs[xx - nf].Name))));
            ci.Footnotes.Add($"Design: {designText}");
            if (saturated && delta > 0) ci.Footnotes.Add($"For saturated models, {delta:0.###} has been added to all observed cells.");

            var (lr, x2) = Fit(y, fit.Mu);
            int df = t.Cells - x.ColumnCount;
            var gf = p.Add(new PivotTable("Goodness-of-Fit Tests") { RowLabelLevels = 1 });
            gf.Headers("Value", "df", "Sig.");
            gf.AddRow("Likelihood Ratio", Cell.Num(lr, 3), Cell.Count(df), df > 0 ? Cell.Sig(1 - ChiSquared.CDF(df, M.Max(0, lr))) : Cell.Of("."));
            gf.AddRow("Pearson Chi-Square", Cell.Num(x2, 3), Cell.Count(df), df > 0 ? Cell.Sig(1 - ChiSquared.CDF(df, M.Max(0, x2))) : Cell.Of("."));
            gf.Footnotes.Add($"Model: {(multinomial ? "Multinomial" : "Poisson")}");
            gf.Footnotes.Add($"Design: {designText}");

            if (Pr("FREQ", true) || Pr("RESID", true))
            {
                var ct = p.Add(new PivotTable("Cell Counts and Residuals") { RowLabelLevels = nf });
                ct.HeaderRow(new HeaderCell("Observed", 2), new HeaderCell("Expected", 2), new HeaderCell("", 4));
                ct.Headers("Count", "%", "Count", "%", "Residual", "Standardized Residual", "Adjusted Residual", "Deviance");
                double ys = y.Sum();
                for (int cell = 0; cell < t.Cells; cell++)
                {
                    var idx = t.Index(cell);
                    var lab = idx.Select((li, f) => cats[f][li].Label).ToArray();
                    double o = y[cell], e = fit.Mu[cell];
                    var xr = x.Row(cell);
                    double h = e * (xr * (fit.Cov * xr));
                    double dev = M.Sign(o - e) * M.Sqrt(M.Max(0, 2 * ((o > 0 ? o * M.Log(o / e) : 0) - (o - e))));
                    ct.AddRow(lab, Cell.Num(o, 3), Cell.Num(100 * o / ys, 1), Cell.Num(e, 3), Cell.Num(100 * e / ys, 1), Cell.Num(o - e, 3),
                        Cell.Num((o - e) / M.Sqrt(e), 3), h < 1 - 1e-10 ? Cell.Num((o - e) / M.Sqrt(e * (1 - h)), 3) : Cell.Of("."), Cell.Num(dev, 3));
                }
                ct.Footnotes.Add($"Model: {(multinomial ? "Multinomial" : "Poisson")}");
                ct.Footnotes.Add($"Design: {designText}");
            }

            if (Pr("ESTIM", false))
            {
                double z = Normal.InvCDF(0, 1, 1 - (1 - cin) / 2);
                var pt = p.Add(new PivotTable("Parameter Estimates") { RowLabelLevels = 1 });
                pt.HeaderRow(new HeaderCell("", 4), new HeaderCell($"{cin * 100:0.#}% Confidence Interval".Replace(',', '.'), 2));
                pt.Headers("Estimate", "Std. Error", "Z", "Sig.", "Lower Bound", "Upper Bound");
                void Row(string label, int j)
                {
                    double b = fit.Beta[j], se = M.Sqrt(fit.Cov[j, j]), zz = b / se;
                    pt.AddRow(label, Cell.Num(b, 3), Cell.Num(se, 3), Cell.Num(zz, 3), Cell.Sig(2 * (1 - Normal.CDF(0, 1, M.Abs(zz)))), Cell.Num(b - z * se, 3), Cell.Num(b + z * se, 3));
                }
                if (!multinomial) Row("Constant", 0);
                for (int col = 0; col < colTerm.Count; col++)
                {
                    var term = terms[colTerm[col]];
                    int k = 0;
                    string label = string.Join(" * ", term.Select(xx =>
                    {
                        if (xx >= nf) return covs[xx - nf].Name;
                        return $"[{factors[xx].Var.Name} = {cats[xx][colCode[col][k++]].Label}]";
                    }));
                    int pi = keep.IndexOf(col);
                    if (pi >= 0) Row(label, pi + 1);
                    else pt.AddRow(label, Cell.Num(0, 0).WithMarker("a"), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty);
                }
                pt.Footnotes.Add($"Model: {(multinomial ? "Multinomial" : "Poisson")}");
                pt.Footnotes.Add($"Design: {designText}");
                pt.Footnotes.Add("a. This parameter is set to zero because it is redundant.");
            }
        });
    }
}
