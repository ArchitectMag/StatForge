using MathNet.Numerics;
using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// Bayesian statistics: BAYES ONESAMPLE (normal mean, binomial proportion), BAYES RELATED, BAYES INDEPENDENT,
/// BAYES CORRELATION, BAYES REGRESSION and BAYES ANOVA. Posteriors use reference (diffuse) priors; Bayes factors use
/// the JZS priors of Rouder et al. (2009) for t tests (Cauchy scale √2/2), a uniform prior on ρ for correlations and the
/// Zellner-Siow prior (Liang et al. 2008) for regression and ANOVA. Bayes factors are reported as BF01 (null versus alternative).
/// </summary>
public static class BayesProcedures
{
    public const double CauchyScale = 0.7071067811865476;

    public static void RegisterAll()
    {
        Session.Register("BAYES ONESAMPLE", "Bayesian One Sample Inference", OneSample);
        Session.Register("BAYES RELATED", "Bayesian Related Sample Inference", Related);
        Session.Register("BAYES INDEPENDENT", "Bayesian Independent Sample Inference", Independent);
        Session.Register("BAYES CORRELATION", "Bayesian Pearson Correlation", Correlation);
        Session.Register("BAYES REGRESSION", "Bayesian Linear Regression", Regression);
        Session.Register("BAYES ANOVA", "Bayesian One-way ANOVA", Anova);
    }

    // ---- Numerical helpers ----------------------------------------------------------------------------

    /// <summary>log ∫ exp(logf(u)) du over [lo, hi] by Simpson's rule, computed stably.</summary>
    internal static double LogIntegral(Func<double, double> logf, double lo, double hi, int steps = 8000)
    {
        if (steps % 2 == 1) steps++;
        double h = (hi - lo) / steps;
        var v = new double[steps + 1];
        double max = double.NegativeInfinity;
        for (int i = 0; i <= steps; i++) { v[i] = logf(lo + i * h); if (v[i] > max) max = v[i]; }
        double sum = 0;
        for (int i = 0; i <= steps; i++)
        {
            double w = i == 0 || i == steps ? 1 : i % 2 == 1 ? 4 : 2;
            if (!double.IsNegativeInfinity(v[i])) sum += w * M.Exp(v[i] - max);
        }
        return max + M.Log(sum * h / 3);
    }

    /// <summary>JZS Bayes factor BF10 for a t statistic (Rouder et al. 2009) with effective sample size <paramref name="nEff"/>.</summary>
    public static double JzsBf10(double t, double nEff, double df, double r = CauchyScale)
    {
        // Integrate over g = e^u: the prior g ~ Inverse-Gamma(1/2, 1/2) on the scaled effect.
        double LogF(double u)
        {
            double g = M.Exp(u);
            double a = 1 + nEff * g * r * r;
            return -0.5 * M.Log(a) - (df + 1) / 2 * M.Log(1 + t * t / (a * df))
                   - 0.5 * M.Log(2 * M.PI) - 1.5 * u - 1 / (2 * g) + u;
        }
        double logNum = LogIntegral(LogF, -30, 30);
        double logDen = -(df + 1) / 2 * M.Log(1 + t * t / df);
        return M.Exp(logNum - logDen);
    }

    /// <summary>Zellner-Siow Bayes factor BF10 of a regression with <paramref name="p"/> predictors against the intercept-only model.</summary>
    public static double ZellnerSiowBf10(double r2, int n, int p)
    {
        double LogF(double u)
        {
            double g = M.Exp(u);
            return (n - p - 1) / 2.0 * M.Log(1 + g) - (n - 1) / 2.0 * M.Log(1 + (1 - r2) * g)
                   + 0.5 * M.Log(n / 2.0) - SpecialFunctions.GammaLn(0.5) - 1.5 * u - n / (2 * g) + u;
        }
        return M.Exp(LogIntegral(LogF, -30, 40));
    }

    /// <summary>Approximate likelihood ratio L(ρ)/L(0) of a sample correlation r (Jeffreys 1961).</summary>
    private static double LogCorrLik(double rho, double r, int n) => (n - 1) / 2.0 * M.Log(1 - rho * rho) - (2 * n - 3) / 2.0 * M.Log(1 - rho * r);

    public sealed record Posterior(double Mode, double Mean, double Variance, double Lower, double Upper);

    /// <summary>BF10 with a uniform prior on ρ, and the posterior of ρ.</summary>
    public static (double Bf10, Posterior Post) CorrelationBayes(double r, int n, double level)
    {
        const int grid = 20000;
        var rho = new double[grid + 1];
        var lw = new double[grid + 1];
        for (int i = 0; i <= grid; i++)
        {
            rho[i] = -1 + 2.0 * i / grid;
            lw[i] = i == 0 || i == grid ? double.NegativeInfinity : LogCorrLik(rho[i], r, n);
        }
        double max = lw.Max();
        var w = lw.Select(v => double.IsNegativeInfinity(v) ? 0 : M.Exp(v - max)).ToArray();
        double h = 2.0 / grid, z = 0;
        for (int i = 0; i <= grid; i++) z += (i == 0 || i == grid ? 0.5 : 1) * w[i] * h;
        double bf10 = 0.5 * z * M.Exp(max);
        double mean = 0, m2 = 0;
        for (int i = 0; i <= grid; i++) { double pw = (i == 0 || i == grid ? 0.5 : 1) * w[i] * h / z; mean += pw * rho[i]; m2 += pw * rho[i] * rho[i]; }
        int mode = Array.IndexOf(w, w.Max());
        double alpha = (1 - level / 100) / 2, cum = 0, lo = double.NaN, hi = double.NaN;
        for (int i = 0; i <= grid; i++)
        {
            double prev = cum;
            cum += (i == 0 || i == grid ? 0.5 : 1) * w[i] * h / z;
            if (double.IsNaN(lo) && cum >= alpha) lo = rho[i] - h * (cum - alpha) / M.Max(cum - prev, 1e-300);
            if (double.IsNaN(hi) && cum >= 1 - alpha) hi = rho[i] - h * (cum - (1 - alpha)) / M.Max(cum - prev, 1e-300);
        }
        return (bf10, new Posterior(rho[mode], mean, m2 - mean * mean, lo, hi));
    }

    /// <summary>Posterior of a location with a reference prior: Student t with <paramref name="df"/> degrees of freedom.</summary>
    public static Posterior TPosterior(double center, double scale, double df, double level)
    {
        double q = StudentT.InvCDF(0, 1, df, 0.5 + level / 200);
        return new Posterior(center, center, df > 2 ? scale * scale * df / (df - 2) : double.NaN, center - q * scale, center + q * scale);
    }

    /// <summary>Posterior of an error variance: Inverse-Gamma(a, b).</summary>
    public static Posterior InvGammaPosterior(double a, double b, double level)
    {
        double alpha = (1 - level / 100) / 2;
        return new Posterior(b / (a + 1), a > 1 ? b / (a - 1) : double.NaN, a > 2 ? b * b / ((a - 1) * (a - 1) * (a - 2)) : double.NaN,
            b / Gamma.InvCDF(a, 1, 1 - alpha), b / Gamma.InvCDF(a, 1, alpha));
    }

    // ---- Parsing ---------------------------------------------------------------------------------------

    /// <summary>The tokens of KEY= up to the next KEY=.</summary>
    private static List<Token> KeyTokens(Subcommand? sub, string key)
    {
        if (sub == null) return [];
        var t = sub.Tokens;
        for (int i = 0; i + 1 < t.Count; i++)
        {
            if (!t[i].Is(key) || !t[i + 1].IsPunct("=")) continue;
            var list = new List<Token>();
            for (int j = i + 2; j < t.Count; j++)
            {
                if (j + 1 < t.Count && t[j].Kind == TokenKind.Identifier && t[j + 1].IsPunct("=")) break;
                list.Add(t[j]);
            }
            return list;
        }
        return [];
    }

    private static string KeyWord(Subcommand? sub, string key, string fallback) =>
        KeyTokens(sub, key).FirstOrDefault(t => t.Kind == TokenKind.Identifier) is { Kind: TokenKind.Identifier } t ? t.Text.ToUpperInvariant() : fallback;

    private static double KeyNumber(Subcommand? sub, string key, double fallback) =>
        AdvancedRegression.Numbers(KeyTokens(sub, key)) is { Count: > 0 } n ? n[0] : fallback;

    private sealed record Common(double Level, bool Posterior, bool BayesFactor);

    private static Common Options(Command c)
    {
        double level = KeyNumber(c.Sub("CRITERIA"), "CILEVEL", 95);
        if (level <= 0 || level >= 100) throw new SyntaxException("BAYES: CILEVEL must be between 0 and 100.");
        string analysis = KeyWord(c.Sub("INFERENCE"), "ANALYSIS", "BOTH");
        return new Common(level, analysis is "POSTERIOR" or "BOTH", analysis is "BAYESFACTOR" or "BOTH");
    }

    private static void PriorNote(Command c, OutputProcedure p, string proc)
    {
        var prior = c.Sub("PRIOR");
        if (prior != null && prior.Tokens.Any(t => t.Is("CONJUGATE") || t.Is("NORMAL") || t.Is("INVCHISQ") || t.Is("INVGAMMA") || t.Is("ZELLNER") || t.Is("HYPER") || t.Is("GONEN")))
            p.Warn($"{proc}: informative priors are not supported; reference (diffuse) priors are used.");
    }

    private static void AddPosteriorCells(PivotTable t, string[] labels, double n, Posterior post, int dec)
    {
        t.AddRow(labels, Cell.Count(n), Cell.Num(post.Mode, dec), Cell.Num(post.Mean, dec), Cell.Num(post.Variance, dec), Cell.Num(post.Lower, dec), Cell.Num(post.Upper, dec));
    }

    private static PivotTable PosteriorTable(OutputProcedure p, string title, double level, int levels = 1)
    {
        var t = p.Add(new PivotTable(title) { RowLabelLevels = levels });
        t.HeaderRow(new HeaderCell(""), new HeaderCell("Posterior", 3), new HeaderCell($"{level:0.##}% Credible Interval", 2));
        t.Headers("N", "Mode", "Mean", "Variance", "Lower Bound", "Upper Bound");
        return t;
    }

    // ---- One sample ------------------------------------------------------------------------------------

    private static void OneSample(Session s, Command c, OutputProcedure p)
    {
        const string proc = "BAYES ONESAMPLE";
        var ds = s.Dataset;
        var o = Options(c);
        var inf = c.Sub("INFERENCE") ?? throw new SyntaxException($"{proc}: /INFERENCE VARIABLES= is required.");
        string dist = KeyWord(inf, "DISTRIBUTION", c.Main.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Identifier).Text?.ToUpperInvariant() ?? "NORMAL");
        var vars = VarList.Resolve(ds, KeyTokens(inf, "VARIABLES"));
        if (vars.Count == 0) throw new SyntaxException($"{proc}: specify VARIABLES= in /INFERENCE.");
        var rowsAll = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        bool listwise = c.Sub("MISSING")?.Has("LISTWISE") == true;
        if (dist == "POISSON") throw new SyntaxException($"{proc}: the Poisson distribution is not supported in this version.");
        if (dist == "BINOMIAL")
        {
            double p0 = KeyNumber(inf, "NULLVALUE", 0.5);
            var prior = AdvancedRegression.Numbers(KeyTokens(c.Sub("PRIOR"), "ALTERPRIORPARAM").Count > 0 ? KeyTokens(c.Sub("PRIOR"), "ALTERPRIORPARAM") : KeyTokens(inf, "ALTERPRIORPARAM"));
            double a = prior.Count == 2 ? prior[0] : 1, b = prior.Count == 2 ? prior[1] : 1;
            var success = KeyTokens(inf, "SUCCESS");
            var bt = o.BayesFactor ? p.Add(new PivotTable("Bayes Factor for Binomial Inference")) : null;
            bt?.Headers("N", "Successes", "Observed Proportion", "Bayes Factor(a)");
            var pt = o.Posterior ? PosteriorTable(p, "Posterior Distribution Characterization for Binomial Inference", o.Level) : null;
            foreach (var v in vars)
            {
                var rows = rowsAll.Where(r => !s.IsMissing(v, r) && (!listwise || vars.All(w => !s.IsMissing(w, r)))).ToList();
                Func<int, bool> isSuccess;
                if (success.Any(t => t.Is("LAST")))
                {
                    var last = Categories(s, v, rows).Last();
                    isSuccess = r => Equals(Key(s, v, r), KeyOf(last));
                }
                else if (success.Any(t => t.Is("LEVEL")) && success.FirstOrDefault(t => t.Kind is TokenKind.Number or TokenKind.String) is { Text: not null } lt)
                    isSuccess = r => v.IsString ? ds.GetString(v)[r].TrimEnd() == lt.Text : Num(s, v, r) == lt.Number;
                else if (success.Any(t => t.Is("CUTPOINT")) && AdvancedRegression.Numbers(success) is { Count: > 0 } cp)
                    isSuccess = r => Num(s, v, r) <= cp[0];
                else
                {
                    var first = Categories(s, v, rows).First();
                    isSuccess = r => Equals(Key(s, v, r), KeyOf(first));
                }
                double n = rows.Sum(s.Weight), x = rows.Where(isSuccess).Sum(s.Weight);
                double logBf01 = x * M.Log(p0) + (n - x) * M.Log(1 - p0) - (SpecialFunctions.BetaLn(a + x, b + n - x) - SpecialFunctions.BetaLn(a, b));
                bt?.AddRow(v.DisplayName, Cell.Count(n), Cell.Count(x), Cell.Num(x / n, 3), Cell.Num(M.Exp(logBf01), 3));
                double pa = a + x, pb = b + n - x, alpha = (1 - o.Level / 100) / 2;
                double mode = pa > 1 && pb > 1 ? (pa - 1) / (pa + pb - 2) : pa <= 1 ? 0 : 1;
                if (pt != null) AddPosteriorCells(pt, [v.DisplayName], n, new Posterior(mode, pa / (pa + pb), pa * pb / ((pa + pb) * (pa + pb) * (pa + pb + 1)), Beta.InvCDF(pa, pb, alpha), Beta.InvCDF(pa, pb, 1 - alpha)), 3);
            }
            bt?.Footnotes.Add($"a. Bayes factor: null (p = {p0:0.###}) versus alternative hypothesis with a Beta({a:0.##}, {b:0.##}) prior.");
            pt?.Footnotes.Add($"Prior for the proportion: Beta({a:0.##}, {b:0.##}).");
            return;
        }
        if (dist != "NORMAL") throw new SyntaxException($"{proc}: unknown distribution {dist}.");
        RequireNumeric(vars, proc);
        PriorNote(c, p, proc);
        double mu0 = KeyNumber(inf, "NULLVALUE", 0);
        var stats = vars.Select(v =>
        {
            var rows = rowsAll.Where(r => !s.IsMissing(v, r) && (!listwise || vars.All(w => !s.IsMissing(w, r)))).ToList();
            var x = rows.Select(r => Num(s, v, r)).ToArray();
            return (V: v, X: x);
        }).ToList();
        TTests(p, o, stats.Select(st => (st.V.DisplayName, st.X, Dec(st.V, 2))).ToList(), mu0, "One-Sample T-Test", "One-Sample Mean");
    }

    private static void TTests(OutputProcedure p, Common o, List<(string Name, double[] X, int Dec)> series, double mu0, string bfTitle, string postTitle)
    {
        if (o.BayesFactor)
        {
            var t = p.Add(new PivotTable($"Bayes Factor for {bfTitle}"));
            t.Headers("N", "Mean", "Std. Deviation", "Std. Error Mean", "Bayes Factor(a)", "t", "df", "Sig. (2-tailed)");
            foreach (var (name, x, dec) in series)
            {
                int n = x.Length;
                if (n < 2) { t.AddRow(name, Cell.Count(n), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty); continue; }
                double mean = x.Average(), sd = M.Sqrt(x.Sum(a => (a - mean) * (a - mean)) / (n - 1)), se = sd / M.Sqrt(n);
                double tv = (mean - mu0) / se, df = n - 1;
                double bf01 = 1 / JzsBf10(tv, n, df);
                t.AddRow(name, Cell.Count(n), Cell.Num(mean, dec), Cell.Num(sd, dec), Cell.Num(se, dec), Cell.Num(bf01, 3), Cell.Num(tv, 3), Cell.Count(df), Cell.Sig(2 * (1 - StudentT.CDF(0, 1, df, M.Abs(tv)))));
            }
            t.Footnotes.Add($"a. Bayes factor: null versus alternative hypothesis (JZS prior, Cauchy scale {CauchyScale:0.###}). Test value = {mu0:0.###}.");
        }
        if (o.Posterior)
        {
            var t = PosteriorTable(p, $"Posterior Distribution Characterization for {postTitle}", o.Level);
            foreach (var (name, x, dec) in series)
            {
                int n = x.Length;
                if (n < 2) continue;
                double mean = x.Average(), sd = M.Sqrt(x.Sum(a => (a - mean) * (a - mean)) / (n - 1));
                AddPosteriorCells(t, [name], n, TPosterior(mean, sd / M.Sqrt(n), n - 1, o.Level), dec);
            }
            t.Footnotes.Add("Prior on variance: Diffuse. Prior on mean: Diffuse.");
        }
    }

    // ---- Related samples -------------------------------------------------------------------------------

    private static void Related(Session s, Command c, OutputProcedure p)
    {
        const string proc = "BAYES RELATED";
        var ds = s.Dataset;
        var o = Options(c);
        PriorNote(c, p, proc);
        var inf = c.Sub("INFERENCE") ?? throw new SyntaxException($"{proc}: /INFERENCE VARIABLES= is required.");
        var tokens = KeyTokens(inf, "VARIABLES");
        var pairs = new List<(Variable A, Variable B)>();
        int with = tokens.FindIndex(t => t.Is("WITH"));
        if (with >= 0)
        {
            bool paired = tokens.Any(t => t.Is("PAIRED"));
            var left = VarList.Resolve(ds, tokens.Take(with).ToList());
            var right = VarList.Resolve(ds, tokens.Skip(with + 1).Where(t => !t.IsPunct("(") && !t.IsPunct(")") && !t.Is("PAIRED")).ToList());
            if (paired)
            {
                if (left.Count != right.Count) throw new SyntaxException($"{proc}: (PAIRED) needs lists of the same length.");
                pairs.AddRange(left.Zip(right));
            }
            else foreach (var a in left) foreach (var b in right) pairs.Add((a, b));
        }
        else
        {
            var vars = VarList.Resolve(ds, tokens);
            if (vars.Count < 2 || vars.Count % 2 == 1) throw new SyntaxException($"{proc}: give pairs of variables (a b c d pairs a with b and c with d), or a WITH b.");
            for (int i = 0; i + 1 < vars.Count; i += 2) pairs.Add((vars[i], vars[i + 1]));
        }
        RequireNumeric(pairs.SelectMany(x => new[] { x.A, x.B }), proc);
        double mu0 = KeyNumber(inf, "NULLVALUE", 0);
        var rowsAll = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        var series = pairs.Select(pr =>
        {
            var x = rowsAll.Where(r => !s.IsMissing(pr.A, r) && !s.IsMissing(pr.B, r)).Select(r => Num(s, pr.A, r) - Num(s, pr.B, r)).ToArray();
            return ($"{pr.A.DisplayName} - {pr.B.DisplayName}", x, M.Max(Dec(pr.A, 2), Dec(pr.B, 2)));
        }).ToList();
        TTests(p, o, series, mu0, "Related-Sample T-Test", "Related-Sample Mean Difference");
    }

    // ---- Independent samples ---------------------------------------------------------------------------

    private static void Independent(Session s, Command c, OutputProcedure p)
    {
        const string proc = "BAYES INDEPENDENT";
        var ds = s.Dataset;
        var o = Options(c);
        PriorNote(c, p, proc);
        var inf = c.Sub("INFERENCE") ?? throw new SyntaxException($"{proc}: /INFERENCE VARIABLES= GROUP= is required.");
        var vars = VarList.Resolve(ds, KeyTokens(inf, "VARIABLES"));
        if (vars.Count == 0) throw new SyntaxException($"{proc}: specify VARIABLES= in /INFERENCE.");
        RequireNumeric(vars, proc);
        var gTok = KeyTokens(inf, "GROUP");
        var group = gTok.Count > 0 ? ds.Find(gTok[0].Text) : null;
        if (group == null) throw new SyntaxException($"{proc}: specify the grouping variable with GROUP= in /INFERENCE.");
        var sel = KeyTokens(inf, "SELECT");
        var rowsAll = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).Where(r => !s.IsMissing(group, r)).ToList();
        Func<int, int> which;
        string g1, g2;
        if (sel.Any(t => t.Is("CUTPOINT") || t.Is("MIDPOINT")))
        {
            RequireNumeric([group], proc);
            double cut = sel.Any(t => t.Is("MIDPOINT"))
                ? (rowsAll.Min(r => Num(s, group, r)) + rowsAll.Max(r => Num(s, group, r))) / 2
                : AdvancedRegression.Numbers(sel).FirstOrDefault(0);
            which = r => Num(s, group, r) < cut ? 0 : 1;
            g1 = $"< {cut:0.###}"; g2 = $">= {cut:0.###}";
        }
        else
        {
            var lv = sel.Where(t => t.Kind is TokenKind.Number or TokenKind.String).ToList();
            if (lv.Count != 2)
            {
                var cats = Categories(s, group, rowsAll);
                if (cats.Count != 2) throw new SyntaxException($"{proc}: give the two groups with SELECT=LEVEL(a b).");
                lv = cats.Select(cc => cc.Str != null ? new Token(TokenKind.String, cc.Str.TrimEnd()) : new Token(TokenKind.Number, cc.Num.ToString(System.Globalization.CultureInfo.InvariantCulture), cc.Num)).ToList();
            }
            bool Match(int r, Token t) => group.IsString ? ds.GetString(group)[r].TrimEnd() == t.Text.TrimEnd() : Num(s, group, r) == t.Number;
            which = r => Match(r, lv[0]) ? 0 : Match(r, lv[1]) ? 1 : -1;
            g1 = group.IsString ? lv[0].Text : Session.FormatValue(group, lv[0].Number);
            g2 = group.IsString ? lv[1].Text : Session.FormatValue(group, lv[1].Number);
        }
        bool equalVar = KeyWord(c.Sub("PRIOR"), "EQUALDATAVAR", "TRUE") != "FALSE";

        var gs = p.Add(new PivotTable("Group Statistics") { RowLabelLevels = 2 });
        gs.Headers("N", "Mean", "Std. Deviation", "Std. Error Mean");
        var bt = o.BayesFactor ? p.Add(new PivotTable("Bayes Factor Independent Sample Test")) : null;
        bt?.Headers("Mean Difference", "Pooled Std. Error Difference", "Bayes Factor(a)", "t", "df", "Sig. (2-tailed)");
        var pt = o.Posterior ? PosteriorTable(p, "Posterior Distribution Characterization for Independent Sample Mean", o.Level) : null;
        foreach (var v in vars)
        {
            var x = new List<double>[] { [], [] };
            foreach (var r in rowsAll)
                if (!s.IsMissing(v, r) && which(r) is int k and >= 0) x[k].Add(Num(s, v, r));
            int dec = Dec(v, 2);
            double[] mean = new double[2], var = new double[2];
            for (int k = 0; k < 2; k++)
            {
                int nk = x[k].Count;
                mean[k] = nk > 0 ? x[k].Average() : double.NaN;
                var[k] = nk > 1 ? x[k].Sum(a => (a - mean[k]) * (a - mean[k])) / (nk - 1) : double.NaN;
                gs.AddRow([k == 0 ? v.DisplayName : "", k == 0 ? g1 : g2], Cell.Count(nk), Cell.Num(mean[k], dec), Cell.Num(M.Sqrt(var[k]), dec), Cell.Num(M.Sqrt(var[k] / nk), dec)).GroupStart = k == 0;
            }
            int n1 = x[0].Count, n2 = x[1].Count;
            if (n1 < 2 || n2 < 2) { p.Warn($"{proc}: {v.Name} needs at least two cases in each group."); continue; }
            double diff = mean[0] - mean[1], df, se;
            if (equalVar)
            {
                df = n1 + n2 - 2;
                double sp2 = ((n1 - 1) * var[0] + (n2 - 1) * var[1]) / df;
                se = M.Sqrt(sp2 * (1.0 / n1 + 1.0 / n2));
            }
            else
            {
                double a = var[0] / n1, b = var[1] / n2;
                se = M.Sqrt(a + b);
                df = (a + b) * (a + b) / (a * a / (n1 - 1) + b * b / (n2 - 1));
            }
            double tv = diff / se;
            bt?.AddRow(v.DisplayName, Cell.Num(diff, dec), Cell.Num(se, dec), Cell.Num(1 / JzsBf10(tv, n1 * n2 / (double)(n1 + n2), df), 3), Cell.Num(tv, 3), Cell.Num(df, equalVar ? 0 : 3), Cell.Sig(2 * (1 - StudentT.CDF(0, 1, df, M.Abs(tv)))));
            if (pt != null) AddPosteriorCells(pt, [v.DisplayName], n1 + n2, TPosterior(diff, se, df, o.Level), dec);
        }
        bt?.Footnotes.Add($"a. Bayes factor: null versus alternative hypothesis (JZS prior of Rouder et al., Cauchy scale {CauchyScale:0.###}).");
        pt?.Footnotes.Add($"The posterior is for the difference {g1} − {g2}{(equalVar ? " assuming equal variances" : " with unequal variances (Welch)")}; diffuse priors.");
    }

    // ---- Correlation -----------------------------------------------------------------------------------

    private static void Correlation(Session s, Command c, OutputProcedure p)
    {
        const string proc = "BAYES CORRELATION";
        var ds = s.Dataset;
        var o = Options(c);
        var inf = c.Sub("INFERENCE") ?? throw new SyntaxException($"{proc}: /INFERENCE VARIABLES= is required.");
        var vars = VarList.Resolve(ds, KeyTokens(inf, "VARIABLES"));
        if (vars.Count < 2) throw new SyntaxException($"{proc}: specify at least two variables.");
        RequireNumeric(vars, proc);
        if (c.Sub("ESTBF")?.Has("FRACTION") == true) p.Warn($"{proc}: the fractional Bayes factor is not supported; a uniform prior on the correlation is used.");
        bool listwise = c.Sub("MISSING")?.Has("LISTWISE") == true;
        var rowsAll = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        if (listwise) rowsAll = rowsAll.Where(r => vars.All(v => !s.IsMissing(v, r))).ToList();

        var bt = o.BayesFactor ? p.Add(new PivotTable("Bayes Factor Inference on Pairwise Correlations") { RowLabelLevels = 2 }) : null;
        bt?.Headers(vars.Select(v => v.DisplayName).ToArray());
        var pt = o.Posterior ? p.Add(new PivotTable("Posterior Distribution Characterization for Pairwise Correlations") { RowLabelLevels = 2 }) : null;
        pt?.Headers(vars.Select(v => v.DisplayName).ToArray());
        var cells = new Dictionary<(int, int), (double R, int N, double Bf01, Posterior Post)>();
        for (int i = 0; i < vars.Count; i++)
            for (int j = i + 1; j < vars.Count; j++)
            {
                var rows = rowsAll.Where(r => !s.IsMissing(vars[i], r) && !s.IsMissing(vars[j], r)).ToList();
                int n = rows.Count;
                if (n < 3) continue;
                var x = rows.Select(r => Num(s, vars[i], r)).ToArray();
                var y = rows.Select(r => Num(s, vars[j], r)).ToArray();
                double r0 = MathNet.Numerics.Statistics.Correlation.Pearson(x, y);
                var (bf10, post) = CorrelationBayes(r0, n, o.Level);
                cells[(i, j)] = cells[(j, i)] = (r0, n, 1 / bf10, post);
            }
        for (int i = 0; i < vars.Count; i++)
        {
            Cell Get(int j, Func<(double R, int N, double Bf01, Posterior Post), Cell> f) => i == j ? Cell.Empty : cells.TryGetValue((i, j), out var v) ? f(v) : Cell.Empty;
            Cell[] Row(Func<(double R, int N, double Bf01, Posterior Post), Cell> f, Func<Cell> diag) => vars.Select((_, j) => i == j ? diag() : Get(j, f)).ToArray();
            if (bt != null)
            {
                bt.AddRow([vars[i].DisplayName, "Pearson Correlation"], Row(v => Cell.Num(v.R, 3), () => Cell.Num(1, 0))).GroupStart = true;
                bt.AddRow(["", "Bayes Factor(a)"], Row(v => Cell.Num(v.Bf01, 3), () => Cell.Empty));
                bt.AddRow(["", "N"], Row(v => Cell.Count(v.N), () => Cell.Empty));
            }
            if (pt != null)
            {
                pt.AddRow([vars[i].DisplayName, "Posterior Mode"], Row(v => Cell.Num(v.Post.Mode, 3), () => Cell.Empty)).GroupStart = true;
                pt.AddRow(["", "Posterior Mean"], Row(v => Cell.Num(v.Post.Mean, 3), () => Cell.Empty));
                pt.AddRow(["", "Posterior Variance"], Row(v => Cell.Num(v.Post.Variance, 3), () => Cell.Empty));
                pt.AddRow(["", $"{o.Level:0.##}% Credible Interval Lower Bound"], Row(v => Cell.Num(v.Post.Lower, 3), () => Cell.Empty));
                pt.AddRow(["", $"{o.Level:0.##}% Credible Interval Upper Bound"], Row(v => Cell.Num(v.Post.Upper, 3), () => Cell.Empty));
                pt.AddRow(["", "N"], Row(v => Cell.Count(v.N), () => Cell.Empty));
            }
        }
        bt?.Footnotes.Add("a. Bayes factor: null versus alternative hypothesis, with a uniform prior on the correlation (Jeffreys' approximate likelihood).");
        pt?.Footnotes.Add("The posterior uses a uniform prior on the correlation.");
    }

    // ---- Regression and ANOVA --------------------------------------------------------------------------

    private static void Regression(Session s, Command c, OutputProcedure p)
    {
        const string proc = "BAYES REGRESSION";
        var ds = s.Dataset;
        var tk = c.Main.Tokens;
        int with = tk.FindIndex(t => t.Is("WITH")), by = tk.FindIndex(t => t.Is("BY"));
        int depEnd = new[] { with, by, tk.Count }.Where(i => i >= 0).Min();
        var dep = VarList.Resolve(ds, tk.Take(depEnd).ToList());
        if (dep.Count != 1) throw new SyntaxException($"{proc}: specify one dependent variable.");
        var covs = with >= 0 ? VarList.Resolve(ds, tk.Skip(with + 1).Take((by > with ? by : tk.Count) - with - 1).ToList()) : [];
        var factors = by >= 0 ? VarList.Resolve(ds, tk.Skip(by + 1).Take((with > by ? with : tk.Count) - by - 1).ToList()) : [];
        var design = c.Sub("DESIGN");
        covs.AddRange(VarList.Resolve(ds, KeyTokens(design, "COVARIATES")).Where(v => !covs.Contains(v)));
        factors.AddRange(VarList.Resolve(ds, KeyTokens(design, "FACTORS")).Where(v => !factors.Contains(v)));
        if (covs.Count + factors.Count == 0) throw new SyntaxException($"{proc}: specify covariates (WITH) or factors (BY).");
        RequireNumeric(dep.Concat(covs), proc);
        Fit(s, c, p, proc, dep[0], covs, factors, oneWayMeans: false);
    }

    private static void Anova(Session s, Command c, OutputProcedure p)
    {
        const string proc = "BAYES ANOVA";
        var ds = s.Dataset;
        var (left, right, _) = VarList.SplitAt(ds, c.Main.Tokens, "BY");
        if (left.Count != 1 || right.Count != 1) throw new SyntaxException($"{proc}: specify the dependent variable BY one factor.");
        RequireNumeric(left, proc);
        Fit(s, c, p, proc, left[0], [], right, oneWayMeans: true);
    }

    private static void Fit(Session s, Command c, OutputProcedure p, string proc, Variable dep, List<Variable> covs, List<Variable> factors, bool oneWayMeans)
    {
        var o = Options(c);
        PriorNote(c, p, proc);
        var rows = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r)
            .Where(r => !s.IsMissing(dep, r) && covs.All(v => !s.IsMissing(v, r)) && factors.All(v => !s.IsMissing(v, r))).ToList();
        int n = rows.Count;
        var names = new List<string> { "(Intercept)" };
        var cols = new List<Func<int, double>> { _ => 1 };
        foreach (var v in covs) { var vv = v; names.Add(v.DisplayName); cols.Add(r => Num(s, vv, r)); }
        var factorCats = factors.Select(f => Categories(s, f, rows)).ToList();
        for (int k = 0; k < factors.Count; k++)
        {
            var f = factors[k];
            // Indicator coding with the last category as reference.
            foreach (var cat in factorCats[k].Take(factorCats[k].Count - 1))
            {
                var key = KeyOf(cat);
                names.Add($"{f.DisplayName} = {cat.Label}");
                cols.Add(r => Equals(Key(s, f, r), key) ? 1 : 0);
            }
            names.Add($"{f.DisplayName} = {factorCats[k][^1].Label}");
            cols.Add(null!);
        }
        var real = cols.Select((f, i) => (f, i)).Where(z => z.f != null).ToList();
        int pAll = real.Count;
        if (n <= pAll + 1) throw new SyntaxException($"{proc}: too few cases for the number of parameters.");
        var X = Matrix<double>.Build.Dense(n, pAll, (i, j) => real[j].f(rows[i]));
        var y = Vector<double>.Build.DenseOfArray(rows.Select(r => Num(s, dep, r)).ToArray());
        var xtx = X.TransposeThisAndMultiply(X);
        var xtxInv = xtx.Inverse();
        var beta = xtxInv * X.TransposeThisAndMultiply(y);
        var resid = y - X * beta;
        double sse = resid * resid, ym = y.Average(), sst = y.Sum(v => (v - ym) * (v - ym));
        double r2 = sst > 0 ? 1 - sse / sst : 0;
        int dfe = n - pAll, dfr = pAll - 1;
        double s2 = sse / dfe;
        int dec = Dec(dep, 2);

        var an = p.Add(new PivotTable("ANOVA"));
        an.Headers("Sum of Squares", "df", "Mean Square", "F", "Sig.");
        double fStat = (sst - sse) / dfr / s2;
        an.AddRow("Regression", Cell.Num(sst - sse, 3), Cell.Count(dfr), Cell.Num((sst - sse) / dfr, 3), Cell.Num(fStat, 3), Cell.Sig(1 - FisherSnedecor.CDF(dfr, dfe, fStat)));
        an.AddRow("Residual", Cell.Num(sse, 3), Cell.Count(dfe), Cell.Num(s2, 3), Cell.Empty, Cell.Empty);
        an.AddRow("Total", Cell.Num(sst, 3), Cell.Count(n - 1), Cell.Empty, Cell.Empty, Cell.Empty);
        an.Footnotes.Add($"Dependent Variable: {dep.DisplayName}");

        if (o.BayesFactor)
        {
            var bf = p.Add(new PivotTable("Bayes Factor Model Summary"));
            bf.Headers("Bayes Factor(a)", "R", "R Square", "Adjusted R Square", "Std. Error of the Estimate");
            double bf10 = ZellnerSiowBf10(r2, n, dfr);
            bf.AddRow("", Cell.Num(1 / bf10, 3), Cell.Num(M.Sqrt(r2), 3), Cell.Num(r2, 3), Cell.Num(1 - (1 - r2) * (n - 1) / dfe, 3), Cell.Num(M.Sqrt(s2), 3));
            bf.Footnotes.Add("a. Bayes factor: null (intercept-only) model versus the model, with the Zellner-Siow (JZS) prior.");
        }
        if (o.Posterior)
        {
            var t = p.Add(new PivotTable(oneWayMeans ? "Bayesian Estimates of Group Means" : "Bayesian Estimates of Coefficients(a,b)"));
            t.HeaderRow(new HeaderCell("Posterior", 3), new HeaderCell($"{o.Level:0.##}% Credible Interval", 2));
            t.Headers("Mode", "Mean", "Variance", "Lower Bound", "Upper Bound");
            if (oneWayMeans)
            {
                var fct = factors[0];
                foreach (var cat in factorCats[0])
                {
                    var g = rows.Where(r => Equals(Key(s, fct, r), KeyOf(cat))).Select(r => Num(s, dep, r)).ToArray();
                    var post = TPosterior(g.Average(), M.Sqrt(s2 / g.Length), dfe, o.Level);
                    t.AddRow($"{fct.DisplayName} = {cat.Label}", Cell.Num(post.Mode, dec), Cell.Num(post.Mean, dec), Cell.Num(post.Variance, dec), Cell.Num(post.Lower, dec), Cell.Num(post.Upper, dec));
                }
            }
            else
            {
                int j = 0;
                for (int i = 0; i < names.Count; i++)
                {
                    if (cols[i] == null) { t.AddRow(names[i], Cell.Num(0, 0), Cell.Num(0, 0), Cell.Num(0, 0), Cell.Empty, Cell.Empty); continue; }
                    var post = TPosterior(beta[j], M.Sqrt(s2 * xtxInv[j, j]), dfe, o.Level);
                    t.AddRow(names[i], Cell.Num(post.Mode, 3), Cell.Num(post.Mean, 3), Cell.Num(post.Variance, 3), Cell.Num(post.Lower, 3), Cell.Num(post.Upper, 3));
                    j++;
                }
            }
            t.Footnotes.Add($"a. Dependent Variable: {dep.DisplayName}");
            t.Footnotes.Add("b. Model: reference prior.");
            var ev = p.Add(new PivotTable("Bayesian Estimates of Error Variance(a)"));
            ev.HeaderRow(new HeaderCell("Posterior", 3), new HeaderCell($"{o.Level:0.##}% Credible Interval", 2));
            ev.Headers("Mode", "Mean", "Variance", "Lower Bound", "Upper Bound");
            var pv = InvGammaPosterior(dfe / 2.0, sse / 2, o.Level);
            ev.AddRow("Error variance", Cell.Num(pv.Mode, 3), Cell.Num(pv.Mean, 3), Cell.Num(pv.Variance, 3), Cell.Num(pv.Lower, 3), Cell.Num(pv.Upper, 3));
            ev.Footnotes.Add("a. Assume standard reference priors.");
        }
    }
}
