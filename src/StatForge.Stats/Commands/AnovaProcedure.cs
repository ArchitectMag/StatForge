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
/// ANOVA (the classic factorial procedure): factors with integer ranges, covariates, the unique / experimental / hierarchical
/// sums of squares, MAXORDERS, and the MEAN, MCA and REG statistics.
/// </summary>
public static class AnovaProcedure
{
    private const string Proc = "ANOVA";

    public static void RegisterAll() => Session.Register("ANOVA", "ANOVA", Run);

    /// <summary>A model effect: a covariate, or one or more factors (main effect / interaction).</summary>
    internal sealed record Effect(List<int> Factors, int Covariate)
    {
        public int Order => Covariate >= 0 ? 0 : Factors.Count;
    }

    /// <summary>Coded data of one analysis.</summary>
    internal sealed class Data
    {
        public required double[] Y { get; init; }
        public required double[] W { get; init; }
        public required int[][] Level { get; init; } // [factor][case]
        public required int[] LevelCount { get; init; }
        public required double[][] Cov { get; init; } // [covariate][case]
        public int N => Y.Length;

        /// <summary>Design matrix: intercept plus effect-coded (sum-to-zero) columns of the given effects.</summary>
        public Matrix<double> Matrix(IEnumerable<Effect> effects)
        {
            var list = effects.ToList();
            var rows = new double[N][];
            for (int i = 0; i < N; i++)
            {
                var r = new List<double> { 1 };
                foreach (var e in list)
                {
                    if (e.Covariate >= 0) { r.Add(Cov[e.Covariate][i]); continue; }
                    var cols = new List<double> { 1 };
                    foreach (int f in e.Factors)
                    {
                        int k = LevelCount[f], li = Level[f][i];
                        var code = new double[k - 1];
                        if (li == k - 1) Array.Fill(code, -1); else code[li] = 1;
                        cols = cols.SelectMany(a => code.Select(b => a * b)).ToList();
                    }
                    r.AddRange(cols);
                }
                rows[i] = r.ToArray();
            }
            int p = rows.Length == 0 ? 1 : rows[0].Length;
            return Matrix<double>.Build.Dense(N, p, (i, j) => rows[i][j]);
        }

        public int Df(Effect e) => e.Covariate >= 0 ? 1 : e.Factors.Aggregate(1, (a, f) => a * (LevelCount[f] - 1));

        public double Sse(IEnumerable<Effect> effects) => LinearModel.Fit(Matrix(effects), Y, W)?.Sse ?? double.NaN;
    }

    /// <summary>One row of the ANOVA table.</summary>
    internal sealed record SsRow(string Label, double Ss, double Df, bool Block);

    /// <summary>
    /// Sums of squares by method. Blocks are processed in order (covariates / main effects / 2-way ...);
    /// UNIQUE adjusts every effect for all others, EXPERIMENTAL for earlier blocks and the rest of its block,
    /// HIERARCHICAL for earlier blocks and the preceding effects of its block.
    /// </summary>
    internal static List<(string Name, List<Effect> Effects, List<double> Ss, double BlockSs)> SumsOfSquares(
        Data d, List<(string Name, List<Effect> Effects)> blocks, string method)
    {
        var all = blocks.SelectMany(b => b.Effects).ToList();
        double sseFull = d.Sse(all);
        var result = new List<(string, List<Effect>, List<double>, double)>();
        var earlier = new List<Effect>();
        foreach (var (name, effects) in blocks)
        {
            var ss = new List<double>();
            double blockSs;
            if (method == "UNIQUE")
            {
                foreach (var e in effects) ss.Add(d.Sse(all.Where(x => x != e)) - sseFull);
                blockSs = d.Sse(all.Where(x => !effects.Contains(x))) - sseFull;
            }
            else
            {
                double sseWith = d.Sse(earlier.Concat(effects));
                blockSs = d.Sse(earlier) - sseWith;
                bool hierarchical = method == "HIERARCHICAL" && effects.All(e => e.Order <= 1);
                var preceding = new List<Effect>();
                foreach (var e in effects)
                {
                    if (hierarchical)
                    {
                        double before = d.Sse(earlier.Concat(preceding));
                        preceding.Add(e);
                        ss.Add(before - d.Sse(earlier.Concat(preceding)));
                    }
                    else ss.Add(d.Sse(earlier.Concat(effects.Where(x => x != e))) - sseWith);
                }
            }
            result.Add((name, effects, ss, blockSs));
            earlier.AddRange(effects);
        }
        return result;
    }

    private sealed record FactorSpec(Variable Var, double Lo, double Hi);

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        int pos = 0;
        var deps = VarList.Resolve(ds, spec, ref pos);
        if (deps.Count == 0 || pos >= spec.Count || !spec[pos].Is("BY"))
            throw new SyntaxException($"{Proc}: specify dependent variables BY factors(min,max) [WITH covariates].");
        pos++;
        var factors = new List<FactorSpec>();
        var pending = new List<Variable>();
        while (pos < spec.Count && !spec[pos].Is("WITH"))
        {
            if (spec[pos].IsPunct("("))
            {
                var nums = new List<double>();
                pos++;
                while (pos < spec.Count && !spec[pos].IsPunct(")"))
                {
                    if (spec[pos].Kind == TokenKind.Number) nums.Add(spec[pos].Number);
                    pos++;
                }
                pos++;
                if (nums.Count != 2 || nums[0] > nums[1] || pending.Count == 0)
                    throw new SyntaxException($"{Proc}: a factor range must be (min,max), e.g. group(1,3).");
                factors.AddRange(pending.Select(v => new FactorSpec(v, nums[0], nums[1])));
                pending.Clear();
                continue;
            }
            var list = VarList.Resolve(ds, spec, ref pos);
            if (list.Count == 0) throw new SyntaxException($"{Proc}: unexpected \"{spec[pos].Text}\".");
            pending.AddRange(list);
        }
        if (pending.Count > 0) throw new SyntaxException($"{Proc}: factor {pending[0].Name} needs a range, e.g. {pending[0].Name}(1,3).");
        if (factors.Count == 0) throw new SyntaxException($"{Proc}: specify at least one factor after BY.");
        if (factors.Count > 10) throw new SyntaxException($"{Proc}: at most 10 factors are allowed.");
        var covs = new List<Variable>();
        if (pos < spec.Count && spec[pos].Is("WITH"))
        {
            pos++;
            covs = VarList.Resolve(ds, spec, ref pos);
        }
        if (pos < spec.Count) throw new SyntaxException($"{Proc}: unexpected \"{spec[pos].Text}\".");
        RequireNumeric(deps.Concat(covs).Concat(factors.Select(f => f.Var)), Proc);

        string covOrder = c.Sub("COVARIATES") is { } cs ? (cs.Has("WITH") ? "WITH" : cs.Has("AFTER") ? "AFTER" : "FIRST") : "FIRST";
        string method = c.Sub("METHOD") is { } ms ? (ms.Has("EXPERIMENTAL") ? "EXPERIMENTAL" : ms.Has("HIERARCHICAL") ? "HIERARCHICAL" : "UNIQUE") : "UNIQUE";
        int maxOrder = 5;
        if (c.Sub("MAXORDERS") is { } mo)
        {
            if (mo.Has("NONE")) maxOrder = 1;
            else if (mo.Tokens.Any(t => t.Kind == TokenKind.Number)) maxOrder = M.Max(1, (int)mo.Tokens.First(t => t.Kind == TokenKind.Number).Number);
        }
        maxOrder = M.Min(maxOrder, factors.Count);
        var stats = c.Sub("STATISTICS");
        bool all = stats?.Has("ALL") == true;
        bool mean = all || stats?.Has("MEAN") == true, mca = all || stats?.Has("MCA") == true, reg = all || stats?.Has("REG") == true;
        bool include = c.Sub("MISSING")?.Has("INCLUDE") == true;
        if (mca && method == "UNIQUE" && factors.Count > 1 && maxOrder > 1)
            p.Warn($"{Proc}: MCA is computed from the main-effects model; interactions are not part of it.");

        int nf = factors.Count;
        // Effects: covariates, main effects, then interactions up to maxOrder.
        var covEffects = covs.Select((_, i) => new Effect([], i)).ToList();
        var byOrder = new List<List<Effect>>();
        for (int order = 1; order <= maxOrder; order++)
        {
            var list = new List<Effect>();
            Combos(nf, order, 0, [], list);
            byOrder.Add(list);
        }
        static void Combos(int n, int k, int start, List<int> cur, List<Effect> output)
        {
            if (cur.Count == k) { output.Add(new Effect([.. cur], -1)); return; }
            for (int i = start; i < n; i++) { cur.Add(i); Combos(n, k, i + 1, cur, output); cur.RemoveAt(cur.Count - 1); }
        }
        string EffName(Effect e) => e.Covariate >= 0 ? covs[e.Covariate].DisplayName : string.Join(" * ", e.Factors.Select(f => factors[f].Var.DisplayName));
        var blocks = new List<(string Name, List<Effect> Effects)>();
        if (covEffects.Count > 0 && covOrder == "FIRST") blocks.Add(("Covariates", covEffects));
        if (covEffects.Count > 0 && covOrder == "WITH") blocks.Add(("Main Effects", [.. covEffects, .. byOrder[0]]));
        else blocks.Add(("Main Effects", byOrder[0]));
        if (covEffects.Count > 0 && covOrder == "AFTER") blocks.Add(("Covariates", covEffects));
        for (int o = 2; o <= maxOrder; o++) blocks.Add(($"{o}-Way Interactions", byOrder[o - 1]));

        ForEachGroup(s, p, g =>
        {
            foreach (var dep in deps)
            {
                bool Miss(Variable v, int r) => include ? double.IsNaN(Num(s, v, r)) : s.IsMissing(v, r);
                var rows = g.Rows.Where(r => !Miss(dep, r) && covs.All(v => !Miss(v, r)) && factors.All(f =>
                {
                    if (Miss(f.Var, r)) return false;
                    double x = Num(s, f.Var, r);
                    return x >= f.Lo && x <= f.Hi && x == M.Floor(x);
                })).ToList();
                if (rows.Count == 0) { p.Warn($"{Proc}: there are no valid cases for {dep.Name}."); continue; }
                var levels = factors.Select(f => rows.Select(r => Num(s, f.Var, r)).Distinct().OrderBy(x => x).ToList()).ToList();
                var d = new Data
                {
                    Y = rows.Select(r => Num(s, dep, r)).ToArray(),
                    W = rows.Select(s.Weight).ToArray(),
                    Level = levels.Select((lv, fi) => rows.Select(r => lv.IndexOf(Num(s, factors[fi].Var, r))).ToArray()).ToArray(),
                    LevelCount = levels.Select(l => l.Count).ToArray(),
                    Cov = covs.Select(v => rows.Select(r => Num(s, v, r)).ToArray()).ToArray(),
                };
                if (d.LevelCount.Any(k => k < 2))
                {
                    p.Warn($"{Proc}: a factor has fewer than two levels in range for {dep.Name}; the analysis is skipped.");
                    continue;
                }
                double n = d.W.Sum(), ybar = d.Y.Select((y, i) => y * d.W[i]).Sum() / n;
                double sst = d.Y.Select((y, i) => d.W[i] * (y - ybar) * (y - ybar)).Sum();
                var allEffects = blocks.SelectMany(b => b.Effects).ToList();
                var full = LinearModel.Fit(d.Matrix(allEffects), d.Y, d.W);
                if (full == null)
                {
                    p.Warn($"{Proc}: the design for {dep.Name} is singular (empty cells); use MAXORDERS to drop interactions.");
                    continue;
                }
                double dfModel = allEffects.Sum(d.Df), dfe = n - 1 - dfModel, sse = full.Sse, mse = sse / dfe;
                var ss = SumsOfSquares(d, blocks, method);

                string LevelLabel(int f, int li) => Session.FormatValue(factors[f].Var, levels[f][li]);

                if (mean) CellMeans(p, d, dep, factors.Select(f => f.Var).ToList(), byOrder, LevelLabel);

                var t = p.Add(new PivotTable("ANOVA") { RowLabelLevels = 3 });
                t.HeaderRow(new HeaderCell("", 3), new HeaderCell(method switch { "EXPERIMENTAL" => "Experimental Method", "HIERARCHICAL" => "Hierarchical Method", _ => "Unique Method" }, 5));
                t.Headers("Sum of Squares", "df", "Mean Square", "F", "Sig.");
                void Row(string block, string effect, double s2, double df)
                {
                    double msq = s2 / df, f = msq / mse;
                    t.AddRow([dep.DisplayName, block, effect], Cell.Num(s2, 3), Cell.Count(df), Cell.Num(msq, 3), Cell.Num(f, 3), Cell.Sig(1 - FisherSnedecor.CDF(df, dfe, f)));
                }
                foreach (var (name, effects, eSs, blockSs) in ss)
                {
                    Row(name, "(Combined)", blockSs, effects.Sum(d.Df));
                    for (int i = 0; i < effects.Count; i++) Row(name, EffName(effects[i]), eSs[i], d.Df(effects[i]));
                }
                Row("Model", "", sst - sse, dfModel);
                t.AddRow([dep.DisplayName, "Residual", ""], Cell.Num(sse, 3), Cell.Count(dfe), Cell.Num(mse, 3), Cell.Empty, Cell.Empty);
                t.AddRow([dep.DisplayName, "Total", ""], Cell.Num(sst, 3), Cell.Count(n - 1), Cell.Num(sst / (n - 1), 3), Cell.Empty, Cell.Empty);
                t.Footnotes.Add($"{dep.DisplayName} by {string.Join(", ", factors.Select(f => f.Var.DisplayName))}{(covs.Count > 0 ? " with " + string.Join(", ", covs.Select(v => v.DisplayName)) : "")}");
                if (method == "UNIQUE") t.Footnotes.Add("All effects entered simultaneously");
                if (maxOrder < nf) t.Footnotes.Add($"Interactions above order {maxOrder} are pooled into the residual.");

                if (reg && covs.Count > 0)
                {
                    var rt = p.Add(new PivotTable("Covariate Regression Coefficients") { RowLabelLevels = 1 });
                    rt.Headers("Unstandardized Coefficient (B)");
                    // Covariates come first in the design after the intercept only when FIRST; find their columns.
                    int col = 1;
                    foreach (var e in allEffects)
                    {
                        if (e.Covariate >= 0) rt.AddRow(covs[e.Covariate].DisplayName, Cell.Num(full.B[col], 3));
                        col += d.Df(e);
                    }
                    rt.Footnotes.Add($"Dependent Variable: {dep.DisplayName}");
                }
                if (mca) Mca(p, d, dep, factors.Select(f => f.Var).ToList(), covEffects, byOrder[0], LevelLabel, sst);
            }
        });
    }

    private static void CellMeans(OutputProcedure p, Data d, Variable dep, List<Variable> factors, List<List<Effect>> byOrder, Func<int, int, string> label)
    {
        var t = p.Add(new PivotTable("Cell Means") { RowLabelLevels = 2 });
        t.Headers("Mean", "N");
        double n = d.W.Sum();
        t.AddRow(["Grand Mean", ""], Cell.Num(d.Y.Select((y, i) => y * d.W[i]).Sum() / n, 3), Cell.Count(n));
        foreach (var effects in byOrder)
            foreach (var e in effects)
            {
                var groups = Enumerable.Range(0, d.N).GroupBy(i => string.Join(",", e.Factors.Select(f => d.Level[f][i])))
                    .OrderBy(gr => gr.Key, StringComparer.Ordinal).ToList();
                string head = string.Join(" * ", e.Factors.Select(f => factors[f].DisplayName));
                foreach (var gr in groups.OrderBy(gr => string.Join(",", e.Factors.Select(f => d.Level[f][gr.First()].ToString("D4")))))
                {
                    int i0 = gr.First();
                    double w = gr.Sum(i => d.W[i]);
                    t.AddRow([head, string.Join(", ", e.Factors.Select(f => label(f, d.Level[f][i0])))], Cell.Num(gr.Sum(i => d.W[i] * d.Y[i]) / w, 3), Cell.Count(w));
                }
            }
        t.Footnotes.Add($"Dependent Variable: {dep.DisplayName}");
    }

    /// <summary>
    /// Multiple classification analysis: deviations of the level means from the grand mean, unadjusted and adjusted
    /// in the additive main-effects model (with covariates when present), with Eta and Beta.
    /// </summary>
    internal static void Mca(OutputProcedure p, Data d, Variable dep, List<Variable> factors, List<Effect> covEffects, List<Effect> mains,
        Func<int, int, string> label, double sst)
    {
        double n = d.W.Sum(), ybar = d.Y.Select((y, i) => y * d.W[i]).Sum() / n;
        var adjF = Deviations(d, mains);
        var adjFC = covEffects.Count > 0 ? Deviations(d, [.. mains, .. covEffects]) : null;
        var t = p.Add(new PivotTable("Multiple Classification Analysis") { RowLabelLevels = 2 });
        if (adjFC != null) t.Headers("N", "Unadjusted Deviation", "Adjusted for Factors", "Adjusted for Factors and Covariates");
        else t.Headers("N", "Unadjusted Deviation", "Adjusted for Factors");
        var summary = new PivotTable("Factor Summary") { RowLabelLevels = 1 };
        if (adjFC != null) summary.Headers("Eta", "Beta: Adjusted for Factors", "Beta: Adjusted for Factors and Covariates");
        else summary.Headers("Eta", "Beta: Adjusted for Factors");
        for (int f = 0; f < factors.Count; f++)
        {
            double ssb = 0, bF = 0, bFC = 0;
            for (int li = 0; li < d.LevelCount[f]; li++)
            {
                var idx = Enumerable.Range(0, d.N).Where(i => d.Level[f][i] == li).ToList();
                double w = idx.Sum(i => d.W[i]), m = idx.Sum(i => d.W[i] * d.Y[i]) / w, un = m - ybar;
                ssb += w * un * un;
                bF += w * adjF[f][li] * adjF[f][li];
                var cells = new List<Cell> { Cell.Count(w), Cell.Num(un, 3), Cell.Num(adjF[f][li], 3) };
                if (adjFC != null) { cells.Add(Cell.Num(adjFC[f][li], 3)); bFC += w * adjFC[f][li] * adjFC[f][li]; }
                t.AddRow([factors[f].DisplayName, label(f, li)], cells.ToArray());
            }
            var sc = new List<Cell> { Cell.Num(M.Sqrt(ssb / sst), 3), Cell.Num(M.Sqrt(bF / sst), 3) };
            if (adjFC != null) sc.Add(Cell.Num(M.Sqrt(bFC / sst), 3));
            summary.AddRow(factors[f].DisplayName, sc.ToArray());
        }
        t.Footnotes.Add($"Grand Mean = {Cell.FormatNumber(ybar, 3, OutputSettings.Default)}");
        t.Footnotes.Add($"Dependent Variable: {dep.DisplayName}");
        p.Add(summary);

        var fitF = LinearModel.Fit(d.Matrix(mains), d.Y, d.W);
        var gf = p.Add(new PivotTable("Model Goodness of Fit") { RowLabelLevels = 1 });
        gf.Headers("R", "R Squared");
        if (fitF != null) gf.AddRow("Factors", Cell.Num(M.Sqrt(1 - fitF.Sse / sst), 3), Cell.Num(1 - fitF.Sse / sst, 3));
        if (covEffects.Count > 0 && LinearModel.Fit(d.Matrix([.. mains, .. covEffects]), d.Y, d.W) is { } fitFC)
            gf.AddRow("Factors and Covariates", Cell.Num(M.Sqrt(1 - fitFC.Sse / sst), 3), Cell.Num(1 - fitFC.Sse / sst, 3));
    }

    /// <summary>Per factor and level: the additive-model effect, centred so that its case-weighted mean is zero.</summary>
    private static double[][] Deviations(Data d, List<Effect> effects)
    {
        var fit = LinearModel.Fit(d.Matrix(effects), d.Y, d.W);
        var result = new double[d.LevelCount.Length][];
        for (int f = 0; f < result.Length; f++) result[f] = new double[d.LevelCount[f]];
        if (fit == null) return result;
        int col = 1;
        foreach (var e in effects)
        {
            if (e.Covariate >= 0) { col++; continue; }
            int f = e.Factors[0], k = d.LevelCount[f];
            var eff = new double[k];
            for (int j = 0; j < k - 1; j++) { eff[j] = fit.B[col + j]; eff[k - 1] -= fit.B[col + j]; }
            double wsum = 0, wm = 0;
            for (int i = 0; i < d.N; i++) { wsum += d.W[i]; wm += d.W[i] * eff[d.Level[f][i]]; }
            for (int j = 0; j < k; j++) result[f][j] = eff[j] - wm / wsum;
            col += k - 1;
        }
        return result;
    }
}
