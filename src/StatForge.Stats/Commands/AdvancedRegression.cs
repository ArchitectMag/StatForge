using MathNet.Numerics;
using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>NOMREG (multinomial logistic), PLUM (ordinal regression), WLS (weight estimation) and 2SLS (two-stage least squares).</summary>
public static class AdvancedRegression
{
    public static void RegisterAll()
    {
        Session.Register("NOMREG", "Nominal Regression", Nomreg);
        Session.Register("PLUM", "Ordinal Regression", Plum);
        Session.Register("WLS", "Weight Estimation", Wls);
        Session.Register("2SLS", "Two-stage Least Squares", TwoStage);
    }

    // ---- shared model specification ------------------------------------------------------------

    /// <summary>A model effect: a factor (indicator coded, last category redundant) or a covariate.</summary>
    internal sealed record Effect(Variable Var, List<Category>? Cats)
    {
        public int Columns => Cats == null ? 1 : Cats.Count - 1;
        public string Name => Var.DisplayName;
    }

    internal sealed record CatSpec(Variable Dep, List<Token> DepOpts, List<Variable> Factors, List<Variable> Covariates);

    /// <summary>Parses "dep [(options)] [BY factors] [WITH covariates]".</summary>
    internal static CatSpec ParseCatSpec(Session s, Command c, string proc)
    {
        var spec = c.VariablesSpec();
        int pos = 0;
        var dep = VarList.Resolve(s.Dataset, spec, ref pos);
        if (dep.Count != 1) throw new SyntaxException($"{proc}: exactly one dependent variable must be specified.");
        var opts = new List<Token>();
        if (pos < spec.Count && spec[pos].IsPunct("("))
        {
            pos++;
            while (pos < spec.Count && !spec[pos].IsPunct(")")) opts.Add(spec[pos++]);
            pos++;
        }
        var factors = new List<Variable>();
        var covs = new List<Variable>();
        while (pos < spec.Count)
        {
            if (spec[pos].Is("BY")) { pos++; factors.AddRange(VarList.Resolve(s.Dataset, spec, ref pos)); }
            else if (spec[pos].Is("WITH")) { pos++; covs.AddRange(VarList.Resolve(s.Dataset, spec, ref pos)); }
            else throw new SyntaxException($"{proc}: unexpected \"{spec[pos].Text}\" in the variable specification.");
        }
        RequireNumeric(covs, proc);
        foreach (var sub in c.Subs("MODEL").Concat(c.Subs("LOCATION")))
            if (sub.Tokens.Any(t => t.IsPunct("*") || t.Is("BY")))
                throw new SyntaxException($"{proc}: only main-effects models are supported in this version.");
        return new CatSpec(dep[0], opts, factors, covs);
    }

    /// <summary>Tokens after "KEY =" (or "KEY") up to the next keyword-like identifier followed by '='.</summary>
    internal static List<Token> ValueOf(IReadOnlyList<Token> tokens, string key)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!tokens[i].Is(key)) continue;
            int j = i + 1;
            if (j < tokens.Count && tokens[j].IsPunct("=")) j++;
            var list = new List<Token>();
            for (; j < tokens.Count; j++)
            {
                if (j + 1 < tokens.Count && tokens[j].Kind == TokenKind.Identifier && tokens[j + 1].IsPunct("=")) break;
                list.Add(tokens[j]);
            }
            return list;
        }
        return [];
    }

    /// <summary>Reads signed numbers from a token list ("-2 TO 2 BY .5").</summary>
    internal static List<double> Numbers(IReadOnlyList<Token> tokens)
    {
        var list = new List<double>();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].IsPunct("-") && i + 1 < tokens.Count && tokens[i + 1].Kind == TokenKind.Number) { list.Add(-tokens[++i].Number); continue; }
            if (tokens[i].Kind == TokenKind.Number) list.Add(tokens[i].Number);
        }
        return list;
    }

    internal static string ParamName(Effect e, Category cat) =>
        $"[{e.Var.Name}={(cat.Str != null ? cat.Str.TrimEnd() : Session.FormatValue(e.Var, cat.Num))}]";

    internal static double[] DesignRow(Session s, List<Effect> effects, int r)
    {
        var row = new List<double>();
        foreach (var e in effects)
        {
            if (e.Cats == null) { row.Add(Num(s, e.Var, r)); continue; }
            var key = Key(s, e.Var, r);
            for (int k = 0; k < e.Cats.Count - 1; k++) row.Add(key.Equals(KeyOf(e.Cats[k])) ? 1 : 0);
        }
        return row.ToArray();
    }

    /// <summary>Case Processing Summary for categorical-response models.</summary>
    private static void CategoricalCps(Session s, OutputProcedure p, Variable dep, List<Category> depCats, List<Effect> effects,
        List<int> rows, IReadOnlyList<int> all, int subpops)
    {
        double valid = rows.Sum(s.Weight), total = all.Sum(s.Weight);
        var t = p.Add(new PivotTable("Case Processing Summary") { RowLabelLevels = 2 });
        t.Headers("N", "Marginal Percentage");
        void Block(Variable v, List<Category> cats)
        {
            bool first = true;
            foreach (var cat in cats)
            {
                double n = rows.Where(r => Key(s, v, r).Equals(KeyOf(cat))).Sum(s.Weight);
                t.AddRow([first ? v.DisplayName : "", cat.Label], Cell.Count(n), Cell.Pct(100 * n / valid)).GroupStart = first;
                first = false;
            }
        }
        Block(dep, depCats);
        foreach (var e in effects.Where(e => e.Cats != null)) Block(e.Var, e.Cats!);
        t.AddRow(["Valid", ""], Cell.Count(valid), Cell.Pct(100)).GroupStart = true;
        t.AddRow(["Missing", ""], Cell.Count(total - valid), Cell.Empty);
        t.AddRow(["Total", ""], Cell.Count(total), Cell.Empty);
        t.AddRow(["Subpopulation", ""], Cell.Count(subpops), Cell.Empty).GroupStart = true;
    }

    /// <summary>Groups cases into subpopulations (identical predictor patterns) and returns the multinomial constant.</summary>
    private static (int Count, double LogConst, List<List<int>> Groups) Subpopulations(List<double[]> X, int[] y, double[] w, int J)
    {
        var groups = new Dictionary<string, List<int>>();
        for (int i = 0; i < X.Count; i++)
        {
            string key = string.Join("|", X[i].Select(v => v.ToString("R")));
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = [];
            g.Add(i);
        }
        double lc = 0;
        foreach (var g in groups.Values)
        {
            var nj = new double[J];
            foreach (int i in g) nj[y[i]] += w[i];
            lc += SpecialFunctions.GammaLn(nj.Sum() + 1) - nj.Sum(n => SpecialFunctions.GammaLn(n + 1));
        }
        return (groups.Count, lc, groups.Values.ToList());
    }

    private static void GoodnessOfFit(OutputProcedure p, List<List<int>> groups, int[] y, double[] w, Func<int, double[]> prob, int J, int npar, string? linkNote)
    {
        double pearson = 0, deviance = 0;
        foreach (var g in groups)
        {
            var nj = new double[J];
            foreach (int i in g) nj[y[i]] += w[i];
            double ns = nj.Sum();
            var pi = prob(g[0]);
            for (int j = 0; j < J; j++)
            {
                double e = ns * pi[j];
                if (e > 0) pearson += (nj[j] - e) * (nj[j] - e) / e;
                if (nj[j] > 0) deviance += 2 * nj[j] * M.Log(nj[j] / e);
            }
        }
        int df = groups.Count * (J - 1) - npar;
        var t = p.Add(new PivotTable("Goodness-of-Fit"));
        t.Headers("Chi-Square", "df", "Sig.");
        t.AddRow("Pearson", Cell.Num(pearson, 3), Cell.Count(df), Cell.Sig(df > 0 ? 1 - ChiSquared.CDF(df, pearson) : double.NaN));
        t.AddRow("Deviance", Cell.Num(deviance, 3), Cell.Count(df), Cell.Sig(df > 0 ? 1 - ChiSquared.CDF(df, deviance) : double.NaN));
        if (linkNote != null) t.Footnotes.Add(linkNote);
    }

    private static void PseudoR2(OutputProcedure p, double ll0, double ll1, double n, string? linkNote)
    {
        double cs = 1 - M.Exp(2 * (ll0 - ll1) / n);
        double nk = cs / (1 - M.Exp(2 * ll0 / n));
        double mf = 1 - ll1 / ll0;
        var t = p.Add(new PivotTable("Pseudo R-Square"));
        t.AddRow("Cox and Snell", Cell.Num(cs, 3));
        t.AddRow("Nagelkerke", Cell.Num(nk, 3));
        t.AddRow("McFadden", Cell.Num(mf, 3));
        if (linkNote != null) t.Footnotes.Add(linkNote);
    }

    /// <summary>Intercept-only log-likelihood kernel: sum of n_j ln(n_j / n).</summary>
    private static double NullKernel(int[] y, double[] w, int J)
    {
        var nj = new double[J];
        for (int i = 0; i < y.Length; i++) nj[y[i]] += w[i];
        double n = nj.Sum();
        return nj.Where(v => v > 0).Sum(v => v * M.Log(v / n));
    }

    // ---- NOMREG -------------------------------------------------------------------------------

    /// <summary>Multinomial logit fit; parameters are [intercept?, columns...] for each non-reference category in turn.</summary>
    internal static MleFit? FitMultinomial(List<double[]> X, int[] y, double[] w, int J, int refCat, bool intercept, int maxIter)
    {
        int m = X.Count == 0 ? 0 : X[0].Length;
        int q = m + (intercept ? 1 : 0);
        int K = J - 1;
        if (q == 0) return null;
        int[] catOf = Enumerable.Range(0, J).Where(j => j != refCat).ToArray();
        Newton.Objective f = b =>
        {
            double ll = 0;
            var g = new double[K * q];
            var H = Matrix<double>.Build.Dense(K * q, K * q);
            var z = new double[q];
            var eta = new double[K];
            var pi = new double[K];
            for (int i = 0; i < X.Count; i++)
            {
                int o = 0;
                if (intercept) z[o++] = 1;
                for (int c = 0; c < m; c++) z[o++] = X[i][c];
                double mx = 0;
                for (int k = 0; k < K; k++)
                {
                    double e = 0;
                    for (int c = 0; c < q; c++) e += b[k * q + c] * z[c];
                    eta[k] = e;
                    mx = M.Max(mx, e);
                }
                double den = M.Exp(-mx);
                for (int k = 0; k < K; k++) den += M.Exp(eta[k] - mx);
                double lse = mx + M.Log(den);
                for (int k = 0; k < K; k++) pi[k] = M.Exp(eta[k] - lse);
                int yk = Array.IndexOf(catOf, y[i]);
                ll += w[i] * ((yk >= 0 ? eta[yk] : 0) - lse);
                for (int k = 0; k < K; k++)
                {
                    double r = (yk == k ? 1 : 0) - pi[k];
                    for (int c = 0; c < q; c++) g[k * q + c] += w[i] * r * z[c];
                    for (int l = 0; l < K; l++)
                    {
                        double h = -w[i] * pi[k] * ((k == l ? 1 : 0) - pi[l]);
                        for (int c = 0; c < q; c++)
                            for (int d = 0; d < q; d++) H[k * q + c, l * q + d] += h * z[c] * z[d];
                    }
                }
            }
            return (ll, g, H);
        };
        var start = new double[K * q];
        if (intercept)
        {
            var nj = new double[J];
            for (int i = 0; i < y.Length; i++) nj[y[i]] += w[i];
            for (int k = 0; k < K; k++) start[k * q] = nj[catOf[k]] > 0 && nj[refCat] > 0 ? M.Log(nj[catOf[k]] / nj[refCat]) : 0;
        }
        return Newton.Maximize(f, start, maxIter);
    }

    internal static double[] MultinomialProb(double[] b, double[] x, int J, int refCat, bool intercept)
    {
        int q = x.Length + (intercept ? 1 : 0);
        var eta = new double[J];
        int k = 0;
        for (int j = 0; j < J; j++)
        {
            if (j == refCat) continue;
            double e = intercept ? b[k * q] : 0;
            for (int c = 0; c < x.Length; c++) e += b[k * q + (intercept ? 1 : 0) + c] * x[c];
            eta[j] = e;
            k++;
        }
        double mx = eta.Max();
        var ex = eta.Select(e => M.Exp(e - mx)).ToArray();
        double sum = ex.Sum();
        return ex.Select(e => e / sum).ToArray();
    }

    private static void Nomreg(Session s, Command c, OutputProcedure p)
    {
        var spec = ParseCatSpec(s, c, "NOMREG");
        string baseOpt = ValueOf(spec.DepOpts, "BASE").FirstOrDefault().Text?.ToUpperInvariant() ?? "LAST";
        var baseTok = ValueOf(spec.DepOpts, "BASE").FirstOrDefault();
        bool descending = ValueOf(spec.DepOpts, "ORDER").Any(t => t.Is("DESCENDING"));
        var print = c.Sub("PRINT");
        bool Pr(string k, bool def) => print == null ? def : print.Has(k) || print.Has("ALL") && k != "KERNEL";
        bool kernel = print?.Has("KERNEL") == true;
        double cin = c.Sub("CRITERIA")?.NumberArg("CIN") ?? 95;
        int maxIter = (int)(c.Sub("CRITERIA")?.NumberArg("MXITER") ?? 100);
        bool intercept = !(c.Sub("INTERCEPT")?.Has("EXCLUDE") == true);
        var save = c.Sub("SAVE");
        var saved = new Dictionary<string, double[]>();

        ForEachGroup(s, p, g =>
        {
            var vars = spec.Factors.Concat(spec.Covariates).Prepend(spec.Dep).ToList();
            var rows = Listwise(s, g.Rows, vars);
            var depCats = Categories(s, spec.Dep, rows);
            if (descending) depCats.Reverse();
            int J = depCats.Count;
            if (J < 2) throw new SyntaxException($"NOMREG: the dependent variable {spec.Dep.Name} must have at least two values.");
            int refCat = baseTok.Kind == TokenKind.Number
                ? depCats.FindIndex(cat => cat.Str == null && cat.Num == baseTok.Number)
                : baseTok.Kind == TokenKind.String ? depCats.FindIndex(cat => cat.Str?.TrimEnd() == baseTok.Text.TrimEnd())
                : baseOpt == "FIRST" ? 0 : J - 1;
            if (refCat < 0) throw new SyntaxException("NOMREG: the BASE category is not a value of the dependent variable.");
            var effects = spec.Factors.Select(v => new Effect(v, Categories(s, v, rows)))
                .Concat(spec.Covariates.Select(v => new Effect(v, null))).ToList();
            var X = rows.Select(r => DesignRow(s, effects, r)).ToList();
            int[] Y = rows.Select(r => depCats.FindIndex(cat => KeyOf(cat).Equals(Key(s, spec.Dep, r)))).ToArray();
            double[] W = rows.Select(s.Weight).ToArray();
            double n = W.Sum();
            var (subCount, logConst, subGroups) = Subpopulations(X, Y, W, J);
            double addC = kernel ? 0 : logConst;

            if (Pr("CPS", true)) CategoricalCps(s, p, spec.Dep, depCats, effects, rows, g.Rows, subCount);

            var fit = FitMultinomial(X, Y, W, J, refCat, intercept, maxIter)
                ?? throw new SyntaxException("NOMREG: the model could not be estimated (singular Hessian matrix).");
            if (!fit.Converged) p.Warn("NOMREG: the maximum number of iterations was reached before convergence. The results may not be valid.");
            double ll0 = intercept ? NullKernel(Y, W, J) : J > 0 ? n * M.Log(1.0 / J) : 0;
            double ll1 = fit.LogLik;
            int q = X[0].Length + (intercept ? 1 : 0);
            int npar = (J - 1) * q;
            int dfModel = (J - 1) * X[0].Length;

            if (Pr("MFI", true))
            {
                var t = p.Add(new PivotTable("Model Fitting Information") { RowLabelLevels = 1 });
                t.HeaderRow(new HeaderCell("Model Fitting Criteria"), new HeaderCell("Likelihood Ratio Tests", 3));
                t.Headers("-2 Log Likelihood", "Chi-Square", "df", "Sig.");
                t.CornerLabels.Add("Model");
                t.AddRow(intercept ? "Intercept Only" : "Null", Cell.Num(-2 * (ll0 + addC), 3), Cell.Empty, Cell.Empty, Cell.Empty);
                double chi = 2 * (ll1 - ll0);
                t.AddRow("Final", Cell.Num(-2 * (ll1 + addC), 3), Cell.Num(chi, 3), Cell.Count(dfModel), Cell.Sig(dfModel > 0 ? 1 - ChiSquared.CDF(dfModel, chi) : double.NaN));
            }
            Func<int, double[]> prob = i => MultinomialProb(fit.B, X[i], J, refCat, intercept);
            if (Pr("FIT", false)) GoodnessOfFit(p, subGroups, Y, W, prob, J, npar, null);
            if (Pr("SUMMARY", true)) PseudoR2(p, ll0, ll1, n, null);

            if (Pr("LRT", true))
            {
                var t = p.Add(new PivotTable("Likelihood Ratio Tests"));
                t.HeaderRow(new HeaderCell("Model Fitting Criteria"), new HeaderCell("Likelihood Ratio Tests", 3));
                t.Headers("-2 Log Likelihood of Reduced Model", "Chi-Square", "df", "Sig.");
                t.CornerLabels.Add("Effect");
                bool equivalentNote = false;
                if (intercept)
                {
                    if (effects.Any(e => e.Cats != null))
                    {
                        t.AddRow("Intercept", Cell.Num(-2 * (ll1 + addC), 3).WithMarker("a"), Cell.Num(0, 3), Cell.Count(0), Cell.Empty);
                        equivalentNote = true;
                    }
                    else
                    {
                        var red = FitMultinomial(X, Y, W, J, refCat, false, maxIter);
                        AddLrt(t, "Intercept", red?.LogLik, ll1, addC, J - 1);
                    }
                }
                int col = 0;
                foreach (var e in effects)
                {
                    var keep = Enumerable.Range(0, X[0].Length).Where(k => k < col || k >= col + e.Columns).ToArray();
                    var Xr = X.Select(row => keep.Select(k => row[k]).ToArray()).ToList();
                    double? llr = keep.Length == 0 && intercept ? ll0 : FitMultinomial(Xr, Y, W, J, refCat, intercept, maxIter)?.LogLik;
                    AddLrt(t, e.Name, llr, ll1, addC, (J - 1) * e.Columns);
                    col += e.Columns;
                }
                t.Footnotes.Add("The chi-square statistic is the difference in -2 log-likelihoods between the final model and a reduced model. The reduced model is formed by omitting an effect from the final model. The null hypothesis is that all parameters of that effect are 0.");
                if (equivalentNote) t.Footnotes.Add("a. This reduced model is equivalent to the final model because omitting the effect does not increase the degrees of freedom.");
            }

            if (Pr("PARAMETER", true))
            {
                var t = p.Add(new PivotTable("Parameter Estimates") { RowLabelLevels = 2 });
                double zc = Normal.InvCDF(0, 1, 1 - (1 - cin / 100) / 2);
                t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""),
                    new HeaderCell($"{cin:0}% Confidence Interval for Exp(B)", 2));
                t.Headers("B", "Std. Error", "Wald", "df", "Sig.", "Exp(B)", "Lower Bound", "Upper Bound");
                t.CornerLabels.AddRange([spec.Dep.DisplayName + "(a)", ""]);
                bool redundant = false;
                int k = 0;
                for (int j = 0; j < J; j++)
                {
                    if (j == refCat) continue;
                    int b0 = k * q;
                    bool first = true;
                    void Row(string name, int idx, bool exp)
                    {
                        double b = fit.B[idx], se = fit.Se(idx), wald = b * b / (se * se);
                        var cells = new List<Cell> { Cell.Num(b, 3), Cell.Num(se, 3), Cell.Num(wald, 3), Cell.Count(1), Cell.Sig(1 - ChiSquared.CDF(1, wald)) };
                        cells.AddRange(exp ? [Cell.Num(M.Exp(b), 3), Cell.Num(M.Exp(b - zc * se), 3), Cell.Num(M.Exp(b + zc * se), 3)] : [Cell.Empty, Cell.Empty, Cell.Empty]);
                        t.AddRow([first ? depCats[j].Label : "", name], cells.ToArray()).GroupStart = first;
                        first = false;
                    }
                    int o = b0;
                    if (intercept) Row("Intercept", o++, false);
                    foreach (var e in effects)
                    {
                        if (e.Cats == null) { Row(e.Name, o++, true); continue; }
                        for (int ci = 0; ci < e.Cats.Count - 1; ci++) Row(ParamName(e, e.Cats[ci]), o++, true);
                        t.AddRow(["", ParamName(e, e.Cats[^1])], Cell.Num(0, 0).WithMarker("b"), Cell.Empty, Cell.Empty, Cell.Count(0), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty);
                        redundant = true;
                    }
                    k++;
                }
                t.Footnotes.Add($"a. The reference category is: {depCats[refCat].Label}.");
                if (redundant) t.Footnotes.Add("b. This parameter is set to zero because it is redundant.");
            }

            if (Pr("CLASSTABLE", false))
            {
                var m = new double[J, J];
                for (int i = 0; i < X.Count; i++) m[Y[i], ArgMax(prob(i))] += W[i];
                var t = p.Add(new PivotTable("Classification"));
                t.HeaderRow(new HeaderCell("Predicted", J + 1));
                t.Headers(depCats.Select(cat => cat.Label).Append("Percent Correct").ToArray());
                t.CornerLabels.Add("Observed");
                for (int j = 0; j < J; j++)
                {
                    double tot = Enumerable.Range(0, J).Sum(l => m[j, l]);
                    t.AddRow(depCats[j].Label, Enumerable.Range(0, J).Select(l => Cell.Count(m[j, l])).Append(Cell.Pct(tot > 0 ? 100 * m[j, j] / tot : double.NaN)).ToArray());
                }
                t.AddRow("Overall Percentage", Enumerable.Range(0, J).Select(l => Cell.Pct(100 * Enumerable.Range(0, J).Sum(j => m[j, l]) / n))
                    .Append(Cell.Pct(100 * Enumerable.Range(0, J).Sum(j => m[j, j]) / n)).ToArray()).GroupStart = true;
            }

            if (save != null) CollectSaved(s, saved, save, rows, i => prob(i), Y, depCats, J);
        });
        if (save != null) WriteSaved(s, saved, "NOMREG");
    }

    private static void AddLrt(PivotTable t, string name, double? llr, double ll1, double addC, int df)
    {
        if (llr is not double r) { t.AddRow(name, Cell.Of("."), Cell.Of("."), Cell.Count(df), Cell.Of(".")); return; }
        double chi = M.Max(0, 2 * (ll1 - r));
        t.AddRow(name, Cell.Num(-2 * (r + addC), 3), Cell.Num(chi, 3), Cell.Count(df), Cell.Sig(df > 0 ? 1 - ChiSquared.CDF(df, chi) : double.NaN));
    }

    private static int ArgMax(double[] v)
    {
        int best = 0;
        for (int i = 1; i < v.Length; i++) if (v[i] > v[best]) best = i;
        return best;
    }

    /// <summary>SAVE ESTPROB PREDCAT PCPROB ACPROB, collected across split groups.</summary>
    private static void CollectSaved(Session s, Dictionary<string, double[]> saved, Subcommand save, List<int> rows, Func<int, double[]> prob, int[] y, List<Category> cats, int J)
    {
        int n = s.Dataset.CaseCount;
        double[] Col(string key)
        {
            if (!saved.TryGetValue(key, out var a)) saved[key] = a = Enumerable.Repeat(double.NaN, n).ToArray();
            return a;
        }
        for (int i = 0; i < rows.Count; i++)
        {
            var pi = prob(i);
            int best = ArgMax(pi);
            if (save.Has("ESTPROB")) for (int j = 0; j < J; j++) Col($"EST{j + 1}")[rows[i]] = pi[j];
            if (save.Has("PREDCAT")) Col("PRE")[rows[i]] = cats[best].Str == null ? cats[best].Num : best + 1;
            if (save.Has("PCPROB")) Col("PCP")[rows[i]] = pi[best];
            if (save.Has("ACPROB")) Col("ACP")[rows[i]] = pi[y[i]];
        }
    }

    private static void WriteSaved(Session s, Dictionary<string, double[]> saved, string proc)
    {
        var cols = new List<(string, string, double[], int)>();
        foreach (var (key, data) in saved.OrderBy(kv => kv.Key.StartsWith("EST") ? 0 : 1).ThenBy(kv => kv.Key))
        {
            string label = key switch
            {
                "PRE" => "Predicted Response Category",
                "PCP" => "Predicted Category Probability",
                "ACP" => "Actual Category Probability",
                _ => $"Estimated Cell Probability for Response Category {key[3..]}",
            };
            cols.Add((ClassifyProcedures.FreeName(s.Dataset, key), label, data, key == "PRE" ? 0 : 2));
        }
        if (cols.Count > 0) ClassifyProcedures.SaveColumns(s, proc, cols);
    }

    // ---- PLUM ---------------------------------------------------------------------------------

    internal enum Link { Logit, Probit, Cloglog, Nloglog, Cauchit }

    internal static double Cdf(Link l, double x) => l switch
    {
        Link.Logit => 1 / (1 + M.Exp(-x)),
        Link.Probit => Normal.CDF(0, 1, x),
        Link.Cloglog => 1 - M.Exp(-M.Exp(x)),
        Link.Nloglog => M.Exp(-M.Exp(-x)),
        _ => 0.5 + M.Atan(x) / M.PI,
    };

    internal static double Pdf(Link l, double x) => l switch
    {
        Link.Logit => M.Exp(-M.Abs(x)) / M.Pow(1 + M.Exp(-M.Abs(x)), 2),
        Link.Probit => Normal.PDF(0, 1, x),
        Link.Cloglog => M.Exp(x - M.Exp(x)),
        Link.Nloglog => M.Exp(-x - M.Exp(-x)),
        _ => 1 / (M.PI * (1 + x * x)),
    };

    internal static double InvCdf(Link l, double p) => l switch
    {
        Link.Logit => M.Log(p / (1 - p)),
        Link.Probit => Normal.InvCDF(0, 1, p),
        Link.Cloglog => M.Log(-M.Log(1 - p)),
        Link.Nloglog => -M.Log(-M.Log(p)),
        _ => M.Tan(M.PI * (p - 0.5)),
    };

    /// <summary>
    /// Cumulative link model P(Y &lt;= j) = F(theta_j - x'beta). Parameters: [theta_1..theta_{J-1}, beta]. With
    /// <paramref name="general"/> each threshold has its own beta vector (the alternative model of the parallel lines test).
    /// </summary>
    internal static MleFit? FitOrdinal(List<double[]> X, int[] y, double[] w, int J, Link link, int maxIter, bool general = false)
    {
        int m = X.Count == 0 ? 0 : X[0].Length;
        int K = J - 1;
        int np = general ? K * (1 + m) : K + m;
        double Th(double[] b, int j) => general ? b[j * (1 + m)] : b[j];
        double Eta(double[] b, int j, double[] x)
        {
            double e = 0;
            for (int c = 0; c < m; c++) e += (general ? b[j * (1 + m) + 1 + c] : b[K + c]) * x[c];
            return e;
        }
        Newton.Objective f = b =>
        {
            double ll = 0;
            var g = new double[np];
            for (int i = 0; i < X.Count; i++)
            {
                int yi = y[i];
                double Fa = 1, fa = 0, Fb = 0, fb = 0, a = 0, bb = 0;
                if (yi < K) { a = Th(b, yi) - Eta(b, yi, X[i]); Fa = Cdf(link, a); fa = Pdf(link, a); }
                if (yi > 0) { bb = Th(b, yi - 1) - Eta(b, yi - 1, X[i]); Fb = Cdf(link, bb); fb = Pdf(link, bb); }
                double P = Fa - Fb;
                if (!(P > 0)) return (double.NaN, g, null);
                ll += w[i] * M.Log(P);
                void Add(int j, double dens, double sign)
                {
                    double d = w[i] * sign * dens / P;
                    if (general)
                    {
                        int o = j * (1 + m);
                        g[o] += d;
                        for (int c = 0; c < m; c++) g[o + 1 + c] -= d * X[i][c];
                    }
                    else
                    {
                        g[j] += d;
                        for (int c = 0; c < m; c++) g[K + c] -= d * X[i][c];
                    }
                }
                if (yi < K) Add(yi, fa, 1);
                if (yi > 0) Add(yi - 1, fb, -1);
            }
            return (ll, g, null);
        };
        var nj = new double[J];
        for (int i = 0; i < y.Length; i++) nj[y[i]] += w[i];
        double n = nj.Sum(), cum = 0;
        var start = new double[np];
        for (int j = 0; j < K; j++)
        {
            cum += nj[j];
            double pj = M.Min(M.Max(cum / n, 1e-4), 1 - 1e-4);
            if (general) start[j * (1 + m)] = InvCdf(link, pj); else start[j] = InvCdf(link, pj);
        }
        Func<double[], bool> valid = general ? (_ => true) : b => { for (int j = 1; j < K; j++) if (b[j] <= b[j - 1]) return false; return true; };
        return Newton.Maximize(f, start, maxIter, 1e-10, valid);
    }

    internal static double[] OrdinalProb(double[] b, double[] x, int J, Link link)
    {
        int K = J - 1;
        double eta = 0;
        for (int c = 0; c < x.Length; c++) eta += b[K + c] * x[c];
        var pr = new double[J];
        double prev = 0;
        for (int j = 0; j < J; j++)
        {
            double cur = j < K ? Cdf(link, b[j] - eta) : 1;
            pr[j] = cur - prev;
            prev = cur;
        }
        return pr;
    }

    private static void Plum(Session s, Command c, OutputProcedure p)
    {
        var spec = ParseCatSpec(s, c, "PLUM");
        var linkTok = c.Sub("LINK")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Identifier);
        var link = linkTok?.Text.ToUpperInvariant() switch
        {
            null or "LOGIT" => Link.Logit,
            "PROBIT" => Link.Probit,
            "CLOGLOG" => Link.Cloglog,
            "NLOGLOG" => Link.Nloglog,
            "CAUCHIT" => Link.Cauchit,
            var o => throw new SyntaxException($"PLUM: unknown link function {o}."),
        };
        string linkName = link switch { Link.Logit => "Logit", Link.Probit => "Probit", Link.Cloglog => "Complementary Log-log", Link.Nloglog => "Negative Log-log", _ => "Cauchit" };
        string linkNote = $"Link function: {linkName}.";
        var print = c.Sub("PRINT");
        bool Pr(string k, bool def) => print == null ? def : print.Has(k) || print.Has("ALL") && k != "KERNEL";
        bool kernel = print?.Has("KERNEL") == true;
        double cin = c.Sub("CRITERIA")?.NumberArg("CIN") ?? 95;
        int maxIter = (int)(c.Sub("CRITERIA")?.NumberArg("MXITER") ?? 100);
        var save = c.Sub("SAVE");
        var saved = new Dictionary<string, double[]>();

        ForEachGroup(s, p, g =>
        {
            var vars = spec.Factors.Concat(spec.Covariates).Prepend(spec.Dep).ToList();
            var rows = Listwise(s, g.Rows, vars);
            var depCats = Categories(s, spec.Dep, rows);
            int J = depCats.Count;
            if (J < 2) throw new SyntaxException($"PLUM: the dependent variable {spec.Dep.Name} must have at least two values.");
            var effects = spec.Factors.Select(v => new Effect(v, Categories(s, v, rows)))
                .Concat(spec.Covariates.Select(v => new Effect(v, null))).ToList();
            var X = rows.Select(r => DesignRow(s, effects, r)).ToList();
            if (X.Count > 0 && X[0].Length == 0) X = X.Select(_ => Array.Empty<double>()).ToList();
            int[] Y = rows.Select(r => depCats.FindIndex(cat => KeyOf(cat).Equals(Key(s, spec.Dep, r)))).ToArray();
            double[] W = rows.Select(s.Weight).ToArray();
            double n = W.Sum();
            var (subCount, logConst, subGroups) = Subpopulations(X, Y, W, J);
            double addC = kernel ? 0 : logConst;
            int m = X.Count > 0 ? X[0].Length : 0;

            CategoricalCps(s, p, spec.Dep, depCats, effects, rows, g.Rows, subCount);
            var fit = FitOrdinal(X, Y, W, J, link, maxIter)
                ?? throw new SyntaxException("PLUM: the model could not be estimated (singular Hessian matrix).");
            if (!fit.Converged) p.Warn("PLUM: the maximum number of iterations was reached before convergence. The results may not be valid.");
            double ll0 = NullKernel(Y, W, J), ll1 = fit.LogLik;

            if (Pr("SUMMARY", true) || print == null)
            {
                var t = p.Add(new PivotTable("Model Fitting Information"));
                t.CornerLabels.Add("Model");
                t.Headers("-2 Log Likelihood", "Chi-Square", "df", "Sig.");
                t.AddRow("Intercept Only", Cell.Num(-2 * (ll0 + addC), 3), Cell.Empty, Cell.Empty, Cell.Empty);
                double chi = 2 * (ll1 - ll0);
                t.AddRow("Final", Cell.Num(-2 * (ll1 + addC), 3), Cell.Num(chi, 3), Cell.Count(m), Cell.Sig(m > 0 ? 1 - ChiSquared.CDF(m, chi) : double.NaN));
                t.Footnotes.Add(linkNote);
            }
            Func<int, double[]> prob = i => OrdinalProb(fit.B, X[i], J, link);
            if (Pr("FIT", true)) GoodnessOfFit(p, subGroups, Y, W, prob, J, J - 1 + m, linkNote);
            if (Pr("SUMMARY", true)) PseudoR2(p, ll0, ll1, n, linkNote);

            if (Pr("PARAMETER", true))
            {
                var t = p.Add(new PivotTable("Parameter Estimates") { RowLabelLevels = 2 });
                double zc = Normal.InvCDF(0, 1, 1 - (1 - cin / 100) / 2);
                t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"{cin:0}% Confidence Interval", 2));
                t.Headers("Estimate", "Std. Error", "Wald", "df", "Sig.", "Lower Bound", "Upper Bound");
                bool first = true;
                string group = "Threshold";
                void Row(string name, int idx)
                {
                    double b = fit.B[idx], se = fit.Se(idx), wald = b * b / (se * se);
                    t.AddRow([first ? group : "", name], Cell.Num(b, 3), Cell.Num(se, 3), Cell.Num(wald, 3), Cell.Count(1),
                        Cell.Sig(1 - ChiSquared.CDF(1, wald)), Cell.Num(b - zc * se, 3), Cell.Num(b + zc * se, 3)).GroupStart = first;
                    first = false;
                }
                for (int j = 0; j < J - 1; j++) Row($"[{spec.Dep.Name} = {(depCats[j].Str?.TrimEnd() ?? Session.FormatValue(spec.Dep, depCats[j].Num))}]", j);
                first = true;
                group = "Location";
                int o = J - 1;
                bool redundant = false;
                foreach (var e in effects)
                {
                    if (e.Cats == null) { Row(e.Name, o++); continue; }
                    for (int ci = 0; ci < e.Cats.Count - 1; ci++) Row(ParamName(e, e.Cats[ci]), o++);
                    t.AddRow([first ? group : "", ParamName(e, e.Cats[^1])], Cell.Num(0, 0).WithMarker("a"), Cell.Empty, Cell.Empty, Cell.Count(0), Cell.Empty, Cell.Empty, Cell.Empty);
                    first = false;
                    redundant = true;
                }
                t.Footnotes.Add(linkNote);
                if (redundant) t.Footnotes.Add("a. This parameter is set to zero because it is redundant.");
            }

            if (Pr("TPARALLEL", false) && m > 0 && J > 2)
            {
                var gen = FitOrdinal(X, Y, W, J, link, maxIter, general: true);
                var t = p.Add(new PivotTable("Test of Parallel Lines(a)"));
                t.CornerLabels.Add("Model");
                t.Headers("-2 Log Likelihood", "Chi-Square", "df", "Sig.");
                t.AddRow("Null Hypothesis", Cell.Num(-2 * (ll1 + addC), 3), Cell.Empty, Cell.Empty, Cell.Empty);
                int df = (J - 2) * m;
                if (gen != null)
                {
                    double chi = M.Max(0, 2 * (gen.LogLik - ll1));
                    t.AddRow("General", Cell.Num(-2 * (gen.LogLik + addC), 3).WithMarker("b"), Cell.Num(chi, 3), Cell.Count(df), Cell.Sig(1 - ChiSquared.CDF(df, chi)));
                }
                else t.AddRow("General", Cell.Of("."), Cell.Of("."), Cell.Count(df), Cell.Of("."));
                t.Footnotes.Add("The null hypothesis states that the location parameters (slope coefficients) are the same across response categories.");
                t.Footnotes.Add($"a. {linkNote}");
                t.Footnotes.Add("b. The log-likelihood value cannot be further increased after maximum number of step-halving.");
            }

            if (save != null) CollectSaved(s, saved, save, rows, prob, Y, depCats, J);
        });
        if (save != null) WriteSaved(s, saved, "PLUM");
    }

    // ---- WLS ----------------------------------------------------------------------------------

    private sealed record WlsResult(OlsFit Fit, double LogLik, double[] Weights, List<int> Rows, double Scale);

    private static WlsResult? FitWls(Session s, List<int> rows, Variable dep, List<Variable> preds, double[] rawW, bool constant)
    {
        var keep = Enumerable.Range(0, rows.Count).Where(i => rawW[i] > 0 && double.IsFinite(rawW[i])).ToList();
        if (keep.Count <= preds.Count + (constant ? 1 : 0)) return null;
        var r = keep.Select(i => rows[i]).ToList();
        var w = keep.Select(i => rawW[i] * s.Weight(rows[i])).ToArray();
        double n = keep.Sum(i => s.Weight(rows[i]));
        double scale = n / w.Sum();
        var y = r.Select(i => Num(s, dep, i)).ToArray();
        var X = r.Select(i => preds.Select(v => Num(s, v, i)).ToArray()).ToList();
        var fit = OlsFit.Fit(y, X, w.Select(v => v * scale).ToArray(), constant);
        if (fit == null) return null;
        double sse = 0, sumLogW = 0;
        for (int i = 0; i < r.Count; i++)
        {
            double pred = constant ? fit.B[0] : 0;
            for (int k = 0; k < preds.Count; k++) pred += fit.B[k + (constant ? 1 : 0)] * X[i][k];
            sse += w[i] * (y[i] - pred) * (y[i] - pred);
            sumLogW += s.Weight(r[i]) * M.Log(rawW[keep[i]]);
        }
        double ll = -n / 2 * (M.Log(2 * M.PI) + 1 + M.Log(sse / n)) + sumLogW / 2;
        return new WlsResult(fit, ll, w, r, 1 / scale);
    }

    private static void Wls(Session s, Command c, OutputProcedure p)
    {
        var spec = c.VariablesSpec();
        var (deps, preds, _) = VarList.SplitAt(s.Dataset, spec, "WITH");
        if (deps.Count != 1 || preds.Count == 0) throw new SyntaxException("WLS: specify VARIABLES = dependent WITH independent variables.");
        RequireNumeric(deps.Concat(preds), "WLS");
        var dep = deps[0];
        bool constant = c.Sub("NOCONSTANT") == null;
        Variable? source = c.Sub("SOURCE") is { } ss ? VarList.Resolve(s.Dataset, ss.Tokens).FirstOrDefault() : null;
        Variable? weightVar = c.Sub("WEIGHT") is { } ws ? VarList.Resolve(s.Dataset, ws.Tokens).FirstOrDefault() : null;
        if (source == null && weightVar == null) throw new SyntaxException("WLS: /SOURCE or /WEIGHT must be specified.");
        var powSub = c.Sub("POWER") ?? c.Sub("DELTA");
        var nums = powSub != null ? Numbers(powSub.Tokens) : [-2, 2, 0.5];
        var powers = new List<double>();
        if (nums.Count >= 3 && powSub?.Has("TO") != false)
        {
            if (nums[2] <= 0) throw new SyntaxException("WLS: the POWER increment must be positive.");
            for (double v = nums[0]; v <= nums[1] + 1e-9; v += nums[2]) powers.Add(M.Round(v, 10));
        }
        else if (nums.Count >= 2 && powSub!.Has("TO")) { for (double v = nums[0]; v <= nums[1] + 1e-9; v += 0.5) powers.Add(v); }
        else powers.AddRange(nums);
        if (powers.Count > 150) throw new SyntaxException("WLS: at most 150 power values can be evaluated.");
        bool printAll = c.Sub("PRINT")?.Has("ALL") == true;
        bool saveW = c.Sub("SAVE")?.Has("WEIGHT") == true;
        var savedW = Enumerable.Repeat(double.NaN, s.Dataset.CaseCount).ToArray();

        ForEachGroup(s, p, g =>
        {
            var vars = preds.Prepend(dep).Append(source ?? weightVar!).ToList();
            var rows = Listwise(s, g.Rows, vars);
            WlsResult? best = null;
            double bestPower = double.NaN;
            if (weightVar == null)
            {
                var src = rows.Select(r => Num(s, source!, r)).ToArray();
                if (src.Any(v => v <= 0)) p.Warn($"WLS: cases with nonpositive values of the source variable {source!.Name} are excluded.");
                var ll = p.Add(new PivotTable("Log-Likelihood Values"));
                ll.CornerLabels.Add("Power");
                ll.Headers("Log-Likelihood");
                var results = new List<(double Pw, WlsResult? R)>();
                foreach (double pw in powers)
                {
                    var raw = src.Select(v => v > 0 ? 1 / M.Pow(v, pw) : double.NaN).ToArray();
                    var r = FitWls(s, rows, dep, preds, raw, constant);
                    results.Add((pw, r));
                    if (r != null && (best == null || r.LogLik > best.LogLik)) { best = r; bestPower = pw; }
                }
                foreach (var (pw, r) in results)
                    ll.AddRow(Cell.FormatNumber(pw, 1, OutputSettings.Default), r == null ? Cell.Of(".") : pw == bestPower ? Cell.Num(r.LogLik, 3).WithMarker("a") : Cell.Num(r.LogLik, 3));
                ll.Footnotes.Add("a. The corresponding power is selected for further analysis because it maximizes the log-likelihood function.");
            }
            else
            {
                best = FitWls(s, rows, dep, preds, rows.Select(r => Num(s, weightVar, r)).ToArray(), constant);
            }
            if (best == null) { p.Warn("WLS: the model could not be estimated."); return; }

            var desc = p.Add(new PivotTable("Model Description") { RowLabelLevels = 2 });
            desc.AddRow(["Dependent Variable", ""], Cell.Of(dep.DisplayName));
            for (int k = 0; k < preds.Count; k++) desc.AddRow([k == 0 ? "Independent Variables" : "", (k + 1).ToString()], Cell.Of(preds[k].DisplayName)).GroupStart = k == 0;
            if (weightVar == null)
            {
                desc.AddRow(["Weight", "Source"], Cell.Of(source!.DisplayName)).GroupStart = true;
                desc.AddRow(["", "Power Value"], Cell.Num(bestPower, 3));
            }
            else desc.AddRow(["Weight", ""], Cell.Of(weightVar.DisplayName)).GroupStart = true;

            var f = best.Fit;
            double k2 = best.Scale;   // sums of squares in the raw (unnormalized) weights
            string dvNote = $"Dependent Variable: {dep.DisplayName}";
            string wNote = weightVar == null ? $"Weighted Least Squares Regression - Weighted by {source!.DisplayName}" : $"Weighted Least Squares Regression - Weighted by {weightVar.DisplayName}";
            var sum = p.Add(new PivotTable("Model Summary"));
            sum.AddRow("Multiple R", Cell.Num(f.R, 3));
            sum.AddRow("R Square", Cell.Num(f.RSquare, 3));
            sum.AddRow("Adjusted R Square", Cell.Num(f.AdjRSquare, 3));
            sum.AddRow("Std. Error of the Estimate", Cell.Num(f.See * M.Sqrt(k2), 3));
            sum.AddRow("Log-likelihood Function Value", Cell.Num(best.LogLik, 3));

            var an = p.Add(new PivotTable("ANOVA"));
            an.Headers("Sum of Squares", "df", "Mean Square", "F", "Sig.");
            an.AddRow("Regression", Cell.Num(f.SsReg * k2, 3), Cell.Count(f.DfReg), Cell.Num(f.SsReg * k2 / f.DfReg, 3), Cell.Num(f.F, 3), Cell.Sig(f.PF));
            an.AddRow("Residual", Cell.Num(f.SsRes * k2, 3), Cell.Count(f.DfRes), Cell.Num(f.MsRes * k2, 3), Cell.Empty, Cell.Empty);
            an.AddRow("Total", Cell.Num(f.SsTotal * k2, 3), Cell.Count(f.DfReg + f.DfRes), Cell.Empty, Cell.Empty, Cell.Empty);

            var co = p.Add(new PivotTable("Coefficients"));
            co.HeaderRow(new HeaderCell("Unstandardized Coefficients", 2), new HeaderCell("Standardized Coefficients", 2), new HeaderCell(""), new HeaderCell(""));
            co.Headers("B", "Std. Error", "Beta", "Std. Error", "t", "Sig.");
            int o = constant ? 1 : 0;
            if (constant) co.AddRow("(Constant)", Cell.Num(f.B[0], 3), Cell.Num(f.Se[0], 3), Cell.Empty, Cell.Empty, Cell.Num(f.T[0], 3), Cell.Sig(f.P[0]));
            double ratio(int k) => f.B[k + o] == 0 ? 0 : f.Beta[k] / f.B[k + o];
            for (int k = 0; k < preds.Count; k++)
                co.AddRow(preds[k].DisplayName, Cell.Num(f.B[k + o], 3), Cell.Num(f.Se[k + o], 3), Cell.Num(f.Beta[k], 3), Cell.Num(f.Se[k + o] * ratio(k), 3), Cell.Num(f.T[k + o], 3), Cell.Sig(f.P[k + o]));
            foreach (var t in new[] { sum, an, co }) { t.Footnotes.Add(dvNote); t.Footnotes.Add(wNote); }
            if (printAll && f.CovB.RowCount > 0)
            {
                var cv = p.Add(new PivotTable("Coefficient Correlations") { RowLabelLevels = 2 });
                cv.Headers(preds.Select(v => v.DisplayName).ToArray());
                for (int a = 0; a < preds.Count; a++)
                    cv.AddRow([a == 0 ? "Correlations" : "", preds[a].DisplayName], preds.Select((_, b) => Cell.Num(f.CovB[a + o, b + o] / M.Sqrt(f.CovB[a + o, a + o] * f.CovB[b + o, b + o]), 3)).ToArray()).GroupStart = a == 0;
            }
            if (saveW)
            {
                for (int i = 0; i < best.Rows.Count; i++) savedW[best.Rows[i]] = best.Weights[i] / s.Weight(best.Rows[i]);
            }
        });
        if (saveW) ClassifyProcedures.SaveColumns(s, "WLS", [(ClassifyProcedures.FreeName(s.Dataset, "WGT"), "Weight for " + dep.DisplayName + " from WLS", savedW, 5)]);
    }

    // ---- 2SLS ---------------------------------------------------------------------------------

    private static void TwoStage(Session s, Command c, OutputProcedure p)
    {
        var instSub = c.Sub("INSTRUMENTS") ?? throw new SyntaxException("2SLS: /INSTRUMENTS is required.");
        var instruments = VarList.Resolve(s.Dataset, instSub.Tokens);
        if (instruments.Count == 0) throw new SyntaxException("2SLS: no instrumental variables are specified.");
        bool constant = c.Sub("NOCONSTANT") == null;
        bool cov = c.Sub("PRINT")?.Has("COV") == true;
        var save = c.Sub("SAVE");
        var eqSpecs = new List<List<Token>>();
        var main = c.Main.Tokens.ToList();
        if (main.Count > 0 && main[0].Is("EQUATION")) main = main.Skip(main.Count > 1 && main[1].IsPunct("=") ? 2 : 1).ToList();
        if (main.Count > 0) eqSpecs.Add(main);
        eqSpecs.AddRange(c.Subs("EQUATION").Select(e => e.Tokens.ToList()));
        if (eqSpecs.Count == 0) throw new SyntaxException("2SLS: no equation is specified.");
        RequireNumeric(instruments, "2SLS");
        int eqNo = 0;
        foreach (var eq in eqSpecs)
        {
            eqNo++;
            var (deps, preds, _) = VarList.SplitAt(s.Dataset, eq, "WITH");
            if (deps.Count != 1 || preds.Count == 0) throw new SyntaxException("2SLS: specify dependent WITH predictors for each equation.");
            RequireNumeric(deps.Concat(preds), "2SLS");
            var dep = deps[0];
            int p1 = preds.Count + (constant ? 1 : 0);
            int zc = instruments.Count + (constant ? 1 : 0);
            if (zc < p1) throw new SyntaxException($"2SLS: equation {eqNo} is underidentified: there must be at least as many instruments as predictors.");
            var fitted = Enumerable.Repeat(double.NaN, s.Dataset.CaseCount).ToArray();
            var resid = Enumerable.Repeat(double.NaN, s.Dataset.CaseCount).ToArray();
            ForEachGroup(s, p, g =>
            {
                var rows = Listwise(s, g.Rows, preds.Concat(instruments).Prepend(dep).Distinct());
                int n = rows.Count;
                var w = rows.Select(s.Weight).ToArray();
                double nw = w.Sum();
                if (nw <= p1) { p.Warn("2SLS: there are too few cases to estimate the model."); return; }
                var X = Matrix<double>.Build.Dense(n, p1, (i, j) => constant ? (j == 0 ? 1 : Num(s, preds[j - 1], rows[i])) : Num(s, preds[j], rows[i]));
                var Z = Matrix<double>.Build.Dense(n, zc, (i, j) => constant ? (j == 0 ? 1 : Num(s, instruments[j - 1], rows[i])) : Num(s, instruments[j], rows[i]));
                var y = Vector<double>.Build.Dense(n, i => Num(s, dep, rows[i]));
                var Wd = Matrix<double>.Build.Diagonal(w);
                Matrix<double> Xh, XhWXhInv;
                Vector<double> b;
                try
                {
                    Xh = Z * (Z.Transpose() * Wd * Z).Inverse() * (Z.Transpose() * Wd * X);
                    XhWXhInv = (Xh.Transpose() * Wd * Xh).Inverse();
                    b = XhWXhInv * (Xh.Transpose() * Wd * y);
                }
                catch (Exception) { p.Warn("2SLS: the model could not be estimated (singular matrix)."); return; }
                var e = y - X * b;
                double sse = Enumerable.Range(0, n).Sum(i => w[i] * e[i] * e[i]);
                double dfRes = nw - p1;
                double sigma2 = sse / dfRes;
                var covB = XhWXhInv * sigma2;
                double ybar = Enumerable.Range(0, n).Sum(i => w[i] * y[i]) / nw;
                double sst = Enumerable.Range(0, n).Sum(i => w[i] * (y[i] - ybar) * (y[i] - ybar));
                // Second-stage regression of y on the instrumented predictors gives the ANOVA decomposition.
                var y2 = Xh * b;
                double sse2 = Enumerable.Range(0, n).Sum(i => w[i] * (y[i] - y2[i]) * (y[i] - y2[i]));
                double ssreg = constant ? sst - sse2 : Enumerable.Range(0, n).Sum(i => w[i] * y[i] * y[i]) - sse2;
                double dfReg = preds.Count;
                double r2 = constant ? 1 - sse2 / sst : ssreg / (ssreg + sse2);
                double adj = 1 - (1 - r2) * (nw - (constant ? 1 : 0)) / dfRes;

                var md = p.Add(new PivotTable("Model Description") { RowLabelLevels = 2 });
                md.HeaderRow(new HeaderCell("Type of Variable"));
                md.Headers("");
                md.AddRow([$"Equation {eqNo}", dep.DisplayName], Cell.Of("dependent")).GroupStart = true;
                foreach (var v in preds.Concat(instruments).Distinct())
                    md.AddRow(["", v.DisplayName], Cell.Of(preds.Contains(v) && instruments.Contains(v) ? "predictor & instrumental" : preds.Contains(v) ? "predictor" : "instrumental"));
                md.Footnotes.Add($"MOD_{eqNo}");

                var sum = p.Add(new PivotTable("Model Summary"));
                sum.AddRow(["Equation " + eqNo, "Multiple R"], Cell.Num(M.Sqrt(M.Max(0, r2)), 3));
                sum.RowLabelLevels = 2;
                sum.AddRow(["", "R Square"], Cell.Num(r2, 3));
                sum.AddRow(["", "Adjusted R Square"], Cell.Num(adj, 3));
                sum.AddRow(["", "Std. Error of the Estimate"], Cell.Num(M.Sqrt(sigma2), 3));

                var an = p.Add(new PivotTable("ANOVA") { RowLabelLevels = 2 });
                an.Headers("Sum of Squares", "df", "Mean Square", "F", "Sig.");
                double msr = ssreg / dfReg, mse2 = sse2 / dfRes, F = msr / mse2;
                an.AddRow([$"Equation {eqNo}", "Regression"], Cell.Num(ssreg, 3), Cell.Count(dfReg), Cell.Num(msr, 3), Cell.Num(F, 3), Cell.Sig(1 - FisherSnedecor.CDF(dfReg, dfRes, F)));
                an.AddRow(["", "Residual"], Cell.Num(sse2, 3), Cell.Count(dfRes), Cell.Num(mse2, 3), Cell.Empty, Cell.Empty);
                an.AddRow(["", "Total"], Cell.Num(ssreg + sse2, 3), Cell.Count(dfReg + dfRes), Cell.Empty, Cell.Empty, Cell.Empty);

                double sdy = M.Sqrt(sst / (nw - 1));
                var co = p.Add(new PivotTable("Coefficients") { RowLabelLevels = 2 });
                co.HeaderRow(new HeaderCell("Unstandardized Coefficients", 2), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""));
                co.Headers("B", "Std. Error", "Beta", "t", "Sig.");
                bool first = true;
                for (int j = 0; j < p1; j++)
                {
                    bool isConst = constant && j == 0;
                    var v = isConst ? null : preds[constant ? j - 1 : j];
                    double se = M.Sqrt(covB[j, j]), t = b[j] / se;
                    Cell beta = Cell.Empty;
                    if (v != null)
                    {
                        var xs = rows.Select(r => Num(s, v, r)).ToArray();
                        double xm = Enumerable.Range(0, n).Sum(i => w[i] * xs[i]) / nw;
                        double sdx = M.Sqrt(Enumerable.Range(0, n).Sum(i => w[i] * (xs[i] - xm) * (xs[i] - xm)) / (nw - 1));
                        beta = Cell.Num(b[j] * sdx / sdy, 3);
                    }
                    co.AddRow([first ? $"Equation {eqNo}" : "", isConst ? "(Constant)" : v!.DisplayName], Cell.Num(b[j], 3), Cell.Num(se, 3), beta,
                        Cell.Num(t, 3), Cell.Sig(2 * (1 - StudentT.CDF(0, 1, dfRes, M.Abs(t))))).GroupStart = first;
                    first = false;
                }
                if (cov)
                {
                    var cc = p.Add(new PivotTable("Coefficient Correlations") { RowLabelLevels = 2 });
                    int o = constant ? 1 : 0;
                    cc.Headers(preds.Select(v => v.DisplayName).ToArray());
                    for (int a = 0; a < preds.Count; a++)
                        cc.AddRow([a == 0 ? $"Equation {eqNo}" : "", preds[a].DisplayName],
                            preds.Select((_, bb) => Cell.Num(covB[a + o, bb + o] / M.Sqrt(covB[a + o, a + o] * covB[bb + o, bb + o]), 3)).ToArray()).GroupStart = a == 0;
                }
                var yhat = X * b;
                for (int i = 0; i < n; i++) { fitted[rows[i]] = yhat[i]; resid[rows[i]] = e[i]; }
            });
            if (save != null)
            {
                var cols = new List<(string, string, double[], int)>();
                if (save.Has("PRED")) cols.Add((ClassifyProcedures.FreeName(s.Dataset, "FIT"), $"Fit for {dep.DisplayName} from 2SLS, MOD_{eqNo} Equation 1", fitted, 5));
                if (save.Has("RESID")) cols.Add((ClassifyProcedures.FreeName(s.Dataset, "ERR"), $"Error for {dep.DisplayName} from 2SLS, MOD_{eqNo} Equation 1", resid, 5));
                if (cols.Count > 0) ClassifyProcedures.SaveColumns(s, "2SLS", cols);
            }
        }
    }
}
