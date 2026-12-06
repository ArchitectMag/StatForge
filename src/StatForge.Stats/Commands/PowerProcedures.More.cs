using MathNet.Numerics;
using MathNet.Numerics.Distributions;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// POWER PROPORTIONS ONESAMPLE / INDEPENDENT / RELATED, POWER SPEARMAN ONESAMPLE, POWER PARTIALCORR and
/// POWER UNIVARIATE LINEAR.
/// </summary>
public static partial class PowerProcedures
{
    private static void RegisterMore()
    {
        Session.Register("POWER PROPORTIONS ONESAMPLE", "Power Analysis - One-sample Proportion", ProportionsOneSample);
        Session.Register("POWER PROPORTIONS INDEPENDENT", "Power Analysis - Independent-samples Proportions", ProportionsIndependent);
        Session.Register("POWER PROPORTIONS RELATED", "Power Analysis - Paired-samples Proportions", ProportionsRelated);
        Session.Register("POWER SPEARMAN ONESAMPLE", "Power Analysis - Spearman Correlation", SpearmanOneSample);
        Session.Register("POWER PARTIALCORR", "Power Analysis - Partial Correlation", PartialCorr);
        Session.Register("POWER UNIVARIATE LINEAR", "Power Analysis - Univariate Linear Regression", UnivariateLinear);
    }

    private static string Word(Command c, string key) =>
        AdvancedRegression.ValueOf(c.Sub("PARAMETERS")!.Tokens, key).FirstOrDefault().Text?.ToUpperInvariant() ?? "";

    private static bool Exact(Command c) => Word(c, "ESTIMATE") == "BINOMIAL";

    /// <summary>Smallest n &gt;= <paramref name="min"/> with power(n) &gt;= target by a linear scan (exact power is not monotone in n).</summary>
    private static int ScanSize(Func<int, double> power, double target, int min, int max = 100_000)
    {
        for (int n = min; n <= max; n++)
            if (power(n) >= target) return n;
        throw new SyntaxException("POWER: the required sample size is too large (the effect is too small).");
    }

    private static double Pmf(int k, int n, double p) => Binomial.PMF(p, n, k);

    // ---- one-sample proportion ------------------------------------------------------------------

    internal static double OneProportionPower(double p0, double p1, int n, double alpha, bool twoSided, bool exact, bool continuity)
    {
        if (exact)
        {
            // Exact binomial test; two-sided tests reject in each tail at alpha / 2.
            double a = twoSided ? alpha / 2 : alpha, power = 0;
            bool upper = twoSided || p1 > p0, lower = twoSided || p1 < p0;
            double lowCum = 0;
            var lowTail = new double[n + 1];
            for (int k = 0; k <= n; k++) { lowCum += Pmf(k, n, p0); lowTail[k] = lowCum; }
            for (int k = 0; k <= n; k++)
            {
                double up = 1 - (k > 0 ? lowTail[k - 1] : 0);
                if ((upper && up <= a + 1e-12) || (lower && lowTail[k] <= a + 1e-12)) power += Pmf(k, n, p1);
            }
            return M.Min(1, power);
        }
        double se0 = M.Sqrt(p0 * (1 - p0) / n), se1 = M.Sqrt(p1 * (1 - p1) / n), cc = continuity ? 0.5 / n : 0;
        double z = Normal.InvCDF(0, 1, 1 - (twoSided ? alpha / 2 : alpha));
        double hi = 1 - Normal.CDF(0, 1, (p0 + z * se0 + cc - p1) / se1);
        double lo = Normal.CDF(0, 1, (p0 - z * se0 - cc - p1) / se1);
        return twoSided ? hi + lo : p1 >= p0 ? hi : lo;
    }

    private static void ProportionsOneSample(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER PROPORTIONS ONESAMPLE");
        double p0 = pr.One("NULL", 0.5), p1 = pr.One("ALTERNATIVE", double.NaN);
        if (!(p1 > 0 && p1 < 1) || !(p0 > 0 && p0 < 1)) throw new SyntaxException("POWER PROPORTIONS ONESAMPLE: NULL and ALTERNATIVE must be between 0 and 1.");
        if (p0 == p1) throw new SyntaxException("POWER PROPORTIONS ONESAMPLE: ALTERNATIVE must differ from NULL.");
        bool exact = Exact(c), cc = Word(c, "CONTINUITY") == "TRUE";
        var (targets, solveN) = pr.Targets("N");
        double Power(int n) => OneProportionPower(p0, p1, n, pr.Alpha, pr.TwoSided, exact, cc);
        var t = Table(p, solveN, ["N"], ["Null", "Alternative", "Sig."]);
        foreach (double v in targets)
        {
            int n = solveN ? (exact ? ScanSize(Power, v, 2) : SolveSize(Power, v, 2)) : (int)v;
            if (n < 2) throw new SyntaxException("POWER PROPORTIONS ONESAMPLE: N must be at least 2.");
            var cells = new List<Cell> { Cell.Count(n), Cell.Num(Power(n), 3) };
            if (solveN) cells.Add(Cell.Num(v, 3));
            cells.AddRange([Cell.Num(p0, 3), Cell.Num(p1, 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("Test for One-sample Proportion(a)", cells.ToArray());
        }
        Notes(t, pr, exact ? "exact binomial distribution" : cc ? "normal approximation with continuity correction" : "normal approximation");
    }

    // ---- two independent proportions ------------------------------------------------------------

    internal enum TwoPropMethod { ChiSquare, T, Lrt, Fisher }

    internal static double TwoProportionPower(double p1, double p2, int n1, int n2, double alpha, bool twoSided, TwoPropMethod method, bool exact, bool pooled, bool continuity)
    {
        double diff = p2 - p1;
        if (!exact)
        {
            double pbar = (n1 * p1 + n2 * p2) / (n1 + n2);
            double se1 = M.Sqrt(p1 * (1 - p1) / n1 + p2 * (1 - p2) / n2);
            double se0 = pooled ? M.Sqrt(pbar * (1 - pbar) * (1.0 / n1 + 1.0 / n2)) : se1;
            double cc = continuity ? (1.0 / n1 + 1.0 / n2) / 2 : 0;
            double z = Normal.InvCDF(0, 1, 1 - (twoSided ? alpha / 2 : alpha));
            double hi = 1 - Normal.CDF(0, 1, (z * se0 + cc - diff) / se1);
            double lo = Normal.CDF(0, 1, (-z * se0 - cc - diff) / se1);
            return twoSided ? hi + lo : diff >= 0 ? hi : lo;
        }
        if ((double)(n1 + 1) * (n2 + 1) > 4e6) throw new SyntaxException("POWER PROPORTIONS INDEPENDENT: the groups are too large for exact (BINOMIAL) estimation; use ESTIMATE=NORMAL.");
        var f1 = Enumerable.Range(0, n1 + 1).Select(k => Pmf(k, n1, p1)).ToArray();
        var f2 = Enumerable.Range(0, n2 + 1).Select(k => Pmf(k, n2, p2)).ToArray();
        int N = n1 + n2, sign = diff >= 0 ? 1 : -1;
        double zc = Normal.InvCDF(0, 1, 1 - (twoSided ? alpha / 2 : alpha));
        double tc = StudentT.InvCDF(0, 1, N - 2, 1 - (twoSided ? alpha / 2 : alpha));
        double chi = ChiSquared.InvCDF(1, 1 - alpha);
        double power = 0;
        if (method == TwoPropMethod.Fisher)
        {
            var lf = new double[N + 1];
            for (int i = 1; i <= N; i++) lf[i] = lf[i - 1] + M.Log(i);
            for (int m = 0; m <= N; m++)
            {
                int lo = M.Max(0, m - n2), hi = M.Min(n1, m);
                // Hypergeometric probabilities of x1 given the margin m.
                var h = new double[hi - lo + 1];
                for (int x = lo; x <= hi; x++)
                    h[x - lo] = M.Exp(lf[n1] - lf[x] - lf[n1 - x] + lf[n2] - lf[m - x] - lf[n2 - m + x] - lf[N] + lf[m] + lf[N - m]);
                for (int x = lo; x <= hi; x++)
                {
                    double pv;
                    if (twoSided) { double hx = h[x - lo] * (1 + 1e-7); pv = h.Where(v => v <= hx).Sum(); }
                    // x1 small means group 2 has the larger proportion.
                    else pv = sign > 0 ? h.Take(x - lo + 1).Sum() : h.Skip(x - lo).Sum();
                    if (pv <= alpha + 1e-12) power += f1[x] * f2[m - x];
                }
            }
            return M.Min(1, power);
        }
        for (int x1 = 0; x1 <= n1; x1++)
            for (int x2 = 0; x2 <= n2; x2++)
            {
                double a = (double)x1 / n1, b = (double)x2 / n2, d = b - a;
                bool reject = false;
                switch (method)
                {
                    case TwoPropMethod.ChiSquare:
                    {
                        double pb = (double)(x1 + x2) / N;
                        double se = pooled ? M.Sqrt(pb * (1 - pb) * (1.0 / n1 + 1.0 / n2)) : M.Sqrt(a * (1 - a) / n1 + b * (1 - b) / n2);
                        if (se <= 0) break;
                        double cc = continuity ? (1.0 / n1 + 1.0 / n2) / 2 : 0;
                        double z = (M.Abs(d) - cc) / se;
                        reject = twoSided ? z > zc : M.Sign(d) == sign && z > zc;
                        break;
                    }
                    case TwoPropMethod.T:
                    {
                        double sp2 = (x1 - (double)x1 * x1 / n1 + x2 - (double)x2 * x2 / n2) / (N - 2);
                        if (sp2 <= 0) break;
                        double tt = M.Abs(d) / M.Sqrt(sp2 * (1.0 / n1 + 1.0 / n2));
                        reject = twoSided ? tt > tc : M.Sign(d) == sign && tt > tc;
                        break;
                    }
                    case TwoPropMethod.Lrt:
                    {
                        double m = x1 + x2;
                        if (m == 0 || m == N) break;
                        double g = 0;
                        void Add(double o, double e) { if (o > 0) g += o * M.Log(o / e); }
                        Add(x1, n1 * m / N); Add(n1 - x1, n1 * (N - m) / N); Add(x2, n2 * m / N); Add(n2 - x2, n2 * (N - m) / N);
                        g *= 2;
                        reject = twoSided ? g > chi : M.Sign(d) == sign && M.Sqrt(M.Max(0, g)) > zc;
                        break;
                    }
                }
                if (reject) power += f1[x1] * f2[x2];
            }
        return M.Min(1, power);
    }

    private static void ProportionsIndependent(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER PROPORTIONS INDEPENDENT");
        var props = pr.Nums("PROPORTIONS");
        if (props.Count != 2 || props.Any(v => !(v > 0 && v < 1))) throw new SyntaxException("POWER PROPORTIONS INDEPENDENT: PROPORTIONS needs two values between 0 and 1.");
        if (props[0] == props[1]) throw new SyntaxException("POWER PROPORTIONS INDEPENDENT: the two proportions must differ.");
        var method = Word(c, "METHOD") switch
        {
            "" or "CHISQ" => TwoPropMethod.ChiSquare,
            "T" => TwoPropMethod.T,
            "LRT" => TwoPropMethod.Lrt,
            "FISHER" => TwoPropMethod.Fisher,
            var m => throw new SyntaxException($"POWER PROPORTIONS INDEPENDENT: unknown METHOD {m}."),
        };
        // Only the chi-square test has a normal approximation; the other tests are evaluated exactly.
        bool exact = Exact(c) || method != TwoPropMethod.ChiSquare;
        bool pooled = Word(c, "POOLED") != "FALSE", cc = Word(c, "CONTINUITY") == "TRUE";
        double ratio = pr.One("NRATIO", 1);
        if (!(ratio > 0)) throw new SyntaxException("POWER PROPORTIONS INDEPENDENT: NRATIO must be positive.");
        double Power(int n1, int n2) => TwoProportionPower(props[0], props[1], n1, n2, pr.Alpha, pr.TwoSided, method, exact, pooled, cc);
        int N2(int n1) => M.Max(2, (int)M.Ceiling(ratio * n1 - 1e-9));
        var nList = pr.Nums("N");
        var pw = pr.Nums("POWER");
        bool solveN = pw.Count > 0;
        if (solveN == nList.Count > 0) throw new SyntaxException("POWER PROPORTIONS INDEPENDENT: specify either N (group sizes) or POWER.");
        var t = Table(p, solveN, ["N1", "N2"], ["Proportion 1", "Proportion 2", "Sig."]);
        void Row(int n1, int n2, double? target)
        {
            var cells = new List<Cell> { Cell.Count(n1), Cell.Count(n2), Cell.Num(Power(n1, n2), 3) };
            if (target is double tg) cells.Add(Cell.Num(tg, 3));
            cells.AddRange([Cell.Num(props[0], 3), Cell.Num(props[1], 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("Test for Proportion Difference(a)", cells.ToArray());
        }
        if (solveN)
            foreach (double target in pw)
            {
                int n1;
                if (!exact) n1 = SolveSize(n => Power(n, N2(n)), target, 2);
                else
                {
                    // Start the exact scan below the normal-approximation size.
                    int approx = SolveSize(n => TwoProportionPower(props[0], props[1], n, N2(n), pr.Alpha, pr.TwoSided, TwoPropMethod.ChiSquare, false, pooled, cc), target, 2);
                    n1 = ScanSize(n => Power(n, N2(n)), target, M.Max(2, approx / 2));
                }
                Row(n1, N2(n1), target);
            }
        else
        {
            int n1 = (int)nList[0], n2 = nList.Count > 1 ? (int)nList[1] : N2(n1);
            if (n1 < 2 || n2 < 2) throw new SyntaxException("POWER PROPORTIONS INDEPENDENT: each group needs at least 2 cases.");
            Row(n1, n2, null);
        }
        string test = method switch
        {
            TwoPropMethod.ChiSquare => "Pearson chi-square test",
            TwoPropMethod.T => "t test",
            TwoPropMethod.Lrt => "likelihood ratio test",
            _ => "Fisher's exact test",
        };
        Notes(t, pr, exact ? $"exact binomial enumeration of the {test}" : $"normal approximation of the {test}{(pooled ? " with pooled variance" : "")}{(cc ? " and continuity correction" : "")}");
    }

    // ---- paired proportions (McNemar) ----------------------------------------------------------

    internal static double McNemarPower(double p12, double p21, int n, double alpha, bool twoSided, bool exact)
    {
        double psi = p12 + p21, delta = p21 - p12;
        if (!exact)
        {
            double z = Normal.InvCDF(0, 1, 1 - (twoSided ? alpha / 2 : alpha));
            double sd = M.Sqrt(psi - delta * delta);
            double hi = Normal.CDF(0, 1, (M.Abs(delta) * M.Sqrt(n) - z * M.Sqrt(psi)) / sd);
            double lo = Normal.CDF(0, 1, (-M.Abs(delta) * M.Sqrt(n) - z * M.Sqrt(psi)) / sd);
            return twoSided ? hi + lo : hi;
        }
        // Condition on the number of discordant pairs m; within them the exact binomial test of p = 0.5.
        double q = p21 / psi, power = 0;
        for (int m = 1; m <= n; m++)
        {
            double pm = Pmf(m, n, psi);
            if (pm < 1e-300) continue;
            double low = 0, inner = 0;
            var cum = new double[m + 1];
            for (int k = 0; k <= m; k++) { low += Pmf(k, m, 0.5); cum[k] = low; }
            for (int k = 0; k <= m; k++)
            {
                double lt = cum[k], ut = 1 - (k > 0 ? cum[k - 1] : 0);
                bool reject = twoSided ? M.Min(1, 2 * M.Min(lt, ut)) <= alpha + 1e-12 : (delta >= 0 ? ut : lt) <= alpha + 1e-12;
                if (reject) inner += Pmf(k, m, q);
            }
            power += pm * inner;
        }
        return M.Min(1, power);
    }

    private static void ProportionsRelated(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER PROPORTIONS RELATED");
        var tokens = c.Sub("PARAMETERS")!.Tokens;
        var spec = AdvancedRegression.ValueOf(tokens, "VALUES");
        bool counts = spec.Any(t => t.Is("COUNTS"));
        var vals = AdvancedRegression.Numbers(spec);
        bool marginal = Word(c, "MARGINAL") == "TRUE";
        double p12, p21;
        if (marginal)
        {
            // Two marginal proportions P(first = 1), P(second = 1) and their correlation.
            if (vals.Count != 2 || vals.Any(v => !(v > 0 && v < 1))) throw new SyntaxException("POWER PROPORTIONS RELATED: with MARGINAL=TRUE, VALUES needs two marginal proportions.");
            double r = pr.One("CORRELATION", 0), a = vals[0], b = vals[1];
            double p11 = a * b + r * M.Sqrt(a * (1 - a) * b * (1 - b));
            p12 = a - p11; p21 = b - p11;
            if (p11 < 0 || p12 < 0 || p21 < 0 || p11 + p12 + p21 > 1) throw new SyntaxException("POWER PROPORTIONS RELATED: CORRELATION is not possible for these marginal proportions.");
        }
        else
        {
            if (vals.Count != 4 || vals.Any(v => v < 0)) throw new SyntaxException("POWER PROPORTIONS RELATED: VALUES needs the four cells of the 2x2 table (PROPORTIONS or COUNTS), row by row.");
            double total = counts ? vals.Sum() : 1;
            if (!counts && M.Abs(vals.Sum() - 1) > 1e-6) throw new SyntaxException("POWER PROPORTIONS RELATED: the cell proportions must sum to 1.");
            p12 = vals[1] / total; p21 = vals[2] / total;
        }
        if (p12 == p21) throw new SyntaxException("POWER PROPORTIONS RELATED: the discordant proportions must differ.");
        bool exact = Exact(c);
        var (targets, solveN) = pr.Targets("NPAIRS");
        double Power(int n) => McNemarPower(p12, p21, n, pr.Alpha, pr.TwoSided, exact);
        var t = Table(p, solveN, ["N"], ["Discordant (1,2)", "Discordant (2,1)", "Sig."]);
        foreach (double v in targets)
        {
            int n;
            if (!solveN) n = (int)v;
            else if (!exact) n = SolveSize(Power, v, 2);
            else n = ScanSize(Power, v, M.Max(2, SolveSize(m => McNemarPower(p12, p21, m, pr.Alpha, pr.TwoSided, false), v, 2) / 2));
            if (n < 2) throw new SyntaxException("POWER PROPORTIONS RELATED: NPAIRS must be at least 2.");
            var cells = new List<Cell> { Cell.Count(n), Cell.Num(Power(n), 3) };
            if (solveN) cells.Add(Cell.Num(v, 3));
            cells.AddRange([Cell.Num(p12, 3), Cell.Num(p21, 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("McNemar Test(a)", cells.ToArray());
        }
        Notes(t, pr, exact ? "exact binomial distribution of the discordant pairs" : "normal approximation (Connor)");
    }

    // ---- Spearman and partial correlation ------------------------------------------------------

    internal static double SpearmanVariance(string method, int n, double r) => method switch
    {
        "FHP" => 1.06 / (n - 3),
        "CC" => 1.0 / (n - 2) + M.Abs(M.Atanh(r)) / (6.0 * n + 4 * M.Sqrt(n)),
        _ => (1 + r * r / 2) / (n - 3),
    };

    internal static double SpearmanPower(double r0, double r1, int n, double alpha, bool twoSided, string method)
    {
        double dz = M.Atanh(r1) - M.Atanh(r0);
        double s0 = M.Sqrt(SpearmanVariance(method, n, r0)), s1 = M.Sqrt(SpearmanVariance(method, n, r1));
        double z = Normal.InvCDF(0, 1, 1 - (twoSided ? alpha / 2 : alpha));
        if (!twoSided) return 1 - Normal.CDF(0, 1, (z * s0 - M.Abs(dz)) / s1);
        return 1 - Normal.CDF(0, 1, (z * s0 - dz) / s1) + Normal.CDF(0, 1, (-z * s0 - dz) / s1);
    }

    private static void SpearmanOneSample(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER SPEARMAN ONESAMPLE");
        double r0 = pr.One("NULL", 0), r1 = pr.One("ALTERNATIVE", double.NaN);
        if (double.IsNaN(r1) || M.Abs(r1) >= 1 || M.Abs(r0) >= 1) throw new SyntaxException("POWER SPEARMAN ONESAMPLE: ALTERNATIVE (and NULL) must be between -1 and 1.");
        string method = Word(c, "VARIANCE") is { Length: > 0 } w ? w : "BW";
        if (method is not ("BW" or "FHP" or "CC")) throw new SyntaxException($"POWER SPEARMAN ONESAMPLE: unknown VARIANCE {method}.");
        var (targets, solveN) = pr.Targets("N");
        double Power(int n) => SpearmanPower(r0, r1, n, pr.Alpha, pr.TwoSided, method);
        var t = Table(p, solveN, ["N"], ["Null", "Alternative", "Sig."]);
        foreach (double v in targets)
        {
            int n = solveN ? SolveSize(Power, v, 4) : (int)v;
            if (n < 4) throw new SyntaxException("POWER SPEARMAN ONESAMPLE: N must be at least 4.");
            var cells = new List<Cell> { Cell.Count(n), Cell.Num(Power(n), 3) };
            if (solveN) cells.Add(Cell.Num(v, 3));
            cells.AddRange([Cell.Num(r0, 3), Cell.Num(r1, 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("Spearman Correlation(a)", cells.ToArray());
        }
        string name = method switch { "FHP" => "Fieller-Hartley-Pearson", "CC" => "Caruso-Cliff", _ => "Bonett-Wright" };
        Notes(t, pr, $"Fisher z-transformation with the {name} variance");
    }

    private static void PartialCorr(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER PARTIALCORR");
        double r0 = pr.One("NULL", 0), r1 = pr.One("ALTERNATIVE", double.NaN);
        int k = (int)pr.One("PARTIALOUT", double.NaN);
        if (k < 1) throw new SyntaxException("POWER PARTIALCORR: PARTIALOUT (the number of controlled variables) must be at least 1.");
        if (double.IsNaN(r1) || M.Abs(r1) >= 1 || M.Abs(r0) >= 1) throw new SyntaxException("POWER PARTIALCORR: ALTERNATIVE (and NULL) must be between -1 and 1.");
        var (targets, solveN) = pr.Targets("N");
        double Power(int n) => PearsonPower(r0, r1, n - k, pr.Alpha, pr.TwoSided, false);
        var t = Table(p, solveN, ["N"], ["Variables Partialed Out", "Null", "Alternative", "Sig."]);
        foreach (double v in targets)
        {
            int n = solveN ? SolveSize(Power, v, k + 4) : (int)v;
            if (n < k + 4) throw new SyntaxException($"POWER PARTIALCORR: N must be at least {k + 4}.");
            var cells = new List<Cell> { Cell.Count(n), Cell.Num(Power(n), 3) };
            if (solveN) cells.Add(Cell.Num(v, 3));
            cells.AddRange([Cell.Count(k), Cell.Num(r0, 3), Cell.Num(r1, 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("Partial Correlation(a)", cells.ToArray());
        }
        Notes(t, pr, "Fisher z-transformation and normal approximation");
    }

    // ---- linear regression -------------------------------------------------------------------

    private static void UnivariateLinear(Session s, Command c, OutputProcedure p)
    {
        var pr = new Params(c, "POWER UNIVARIATE LINEAR");
        if (Word(c, "MODEL") == "RANDOM") throw new SyntaxException("POWER UNIVARIATE LINEAR: MODEL=RANDOM is not supported; use MODEL=FIXED.");
        int total = (int)pr.One("TOTAL_PREDICTORS", double.NaN);
        int test = (int)pr.One("TEST_PREDICTORS", total);
        if (total < 1 || test < 1 || test > total) throw new SyntaxException("POWER UNIVARIATE LINEAR: TOTAL_PREDICTORS must be at least 1 and TEST_PREDICTORS between 1 and TOTAL_PREDICTORS.");
        bool intercept = Word(c, "INTERCEPT") != "FALSE";
        double f2, shown;
        string label;
        if (pr.Nums("PARTIAL_CORR") is { Count: > 0 } pc)
        {
            if (!(M.Abs(pc[0]) > 0 && M.Abs(pc[0]) < 1)) throw new SyntaxException("POWER UNIVARIATE LINEAR: PARTIAL_CORR must be between 0 and 1.");
            f2 = pc[0] * pc[0] / (1 - pc[0] * pc[0]); shown = pc[0]; label = "Partial Correlation";
        }
        else
        {
            double full = pr.One("FULL_MODEL", double.NaN), nested = pr.One("NESTED_MODEL", 0);
            if (!(full > nested && full < 1 && nested >= 0)) throw new SyntaxException("POWER UNIVARIATE LINEAR: specify PARTIAL_CORR, or FULL_MODEL (R squared) larger than NESTED_MODEL.");
            f2 = (full - nested) / (1 - full); shown = M.Sqrt((full - nested) / (1 - nested)); label = "Partial Correlation";
        }
        int extra = total + (intercept ? 1 : 0);
        double Power(int n) => Noncentral.FPower(f2 * n, test, n - extra, pr.Alpha);
        var (targets, solveN) = pr.Targets("N");
        var t = Table(p, solveN, ["N"], ["Total Predictors", "Test Predictors", label, "Sig."]);
        foreach (double v in targets)
        {
            int n = solveN ? SolveSize(Power, v, extra + 1) : (int)v;
            if (n <= extra) throw new SyntaxException($"POWER UNIVARIATE LINEAR: N must be larger than {extra}.");
            var cells = new List<Cell> { Cell.Count(n), Cell.Num(Power(n), 3) };
            if (solveN) cells.Add(Cell.Num(v, 3));
            cells.AddRange([Cell.Count(total), Cell.Count(test), Cell.Num(shown, 3), Cell.Num(pr.Alpha, 3)]);
            t.AddRow("Test of Predictors(a)", cells.ToArray());
        }
        t.Footnotes.Add($"a. F test of {test} of {total} predictors{(intercept ? " (model with intercept)" : "")}.");
        t.Footnotes.Add("b. Based on noncentral F-distribution with noncentrality N * f².");
    }
}
