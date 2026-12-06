using System.Globalization;
using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// PROPORTIONS: one-sample, paired-samples and independent-samples tests and confidence intervals for binomial proportions.
/// Formulas follow Newcombe (1998), Agresti &amp; Coull (1998), Agresti &amp; Caffo (2000), Agresti &amp; Min (2005), Bonett &amp; Price (2012),
/// Brown &amp; Li (2005) and Hauck &amp; Anderson (1986).
/// </summary>
public static class ProportionsProcedure
{
    private const string Proc = "PROPORTIONS";

    public static void RegisterAll() => Session.Register("PROPORTIONS", "Proportions", Run);

    // ---------------------------------------------------------------- one sample

    internal static readonly string[] OneTests = ["EXACT", "MIDP", "SCORE", "SCORECC", "WALD", "WALDCC"];
    internal static readonly string[] OneCis = ["AGRESTI_COULL", "ANSCOMBE", "CLOPPER_PEARSON", "JEFFREYS", "LOGIT", "WALD", "WALDCC", "WILSON_SCORE", "WILSON_SCORECC"];
    internal static readonly string[] PairTests = ["EXACT", "MIDP", "MCNEMAR", "MCNEMARCC", "WALD", "WALDCC"];
    internal static readonly string[] PairCis = ["AGRESTI_MIN", "BONETT_PRICE", "NEWCOMBE", "WALD", "WALDCC"];
    internal static readonly string[] IndTests = ["HAUCK_ANDERSON", "WALD", "WALDCC", "WALDH0", "WALDH0CC"];
    internal static readonly string[] IndCis = ["AGRESTI_CAFFO", "BROWN_LI_JEFFREYS", "HAUCK_ANDERSON", "NEWCOMBE", "NEWCOMBECC", "WALD", "WALDCC"];

    private static double Z(double level) => Normal.InvCDF(0, 1, 1 - (1 - level) / 2);

    /// <summary>Two-sided and one-sided p values of a one-sample test; Z is NaN for the exact tests.</summary>
    internal static (double Z, double OneSided, double TwoSided) OneSampleTest(string type, double x, double n, double p0)
    {
        double p = x / n;
        switch (type)
        {
            case "EXACT":
            case "MIDP":
            {
                int k = (int)M.Round(x), nn = (int)M.Round(n);
                double pk = Binomial.PMF(p0, nn, k);
                double half = type == "MIDP" ? 0.5 * pk : 0;
                double lower = Binomial.CDF(p0, nn, k) - half;
                double upper = 1 - Binomial.CDF(p0, nn, k - 1) - half;
                double one = M.Min(lower, upper);
                return (double.NaN, M.Min(1, one), M.Min(1, 2 * one));
            }
            default:
            {
                double se = type is "SCORE" or "SCORECC" ? M.Sqrt(p0 * (1 - p0) / n) : M.Sqrt(p * (1 - p) / n);
                double cc = type is "SCORECC" or "WALDCC" ? 0.5 / n : 0;
                double d = p - p0;
                double z = M.Sign(d) * M.Max(0, M.Abs(d) - cc) / se;
                return Tails(z);
            }
        }
    }

    private static (double Z, double OneSided, double TwoSided) Tails(double z)
    {
        if (double.IsNaN(z) || double.IsInfinity(z)) return (double.NaN, double.NaN, double.NaN);
        double one = 1 - Normal.CDF(0, 1, M.Abs(z));
        return (z, one, M.Min(1, 2 * one));
    }

    internal static (double Lo, double Hi) Wilson(double x, double n, double level, bool cc)
    {
        double z = Z(level), z2 = z * z, p = x / n;
        if (!cc)
        {
            double centre = (p + z2 / (2 * n)) / (1 + z2 / n);
            double half = z / (1 + z2 / n) * M.Sqrt(p * (1 - p) / n + z2 / (4 * n * n));
            return (M.Max(0, centre - half), M.Min(1, centre + half));
        }
        double lo = x <= 0 ? 0 : (2 * n * p + z2 - 1 - z * M.Sqrt(z2 - 2 - 1 / n + 4 * p * (n * (1 - p) + 1))) / (2 * (n + z2));
        double hi = x >= n ? 1 : (2 * n * p + z2 + 1 + z * M.Sqrt(z2 + 2 - 1 / n + 4 * p * (n * (1 - p) - 1))) / (2 * (n + z2));
        return (M.Max(0, lo), M.Min(1, hi));
    }

    internal static (double Lo, double Hi) OneSampleCi(string type, double x, double n, double level)
    {
        double z = Z(level), a = 1 - level, p = x / n;
        static (double, double) Clip(double lo, double hi) => (M.Max(0, lo), M.Min(1, hi));
        switch (type)
        {
            case "AGRESTI_COULL":
            {
                double nt = n + z * z, pt = (x + z * z / 2) / nt, h = z * M.Sqrt(pt * (1 - pt) / nt);
                return Clip(pt - h, pt + h);
            }
            case "ANSCOMBE":
            {
                double pa = (x + 3.0 / 8) / (n + 3.0 / 4), t = M.Asin(M.Sqrt(pa)), h = z / (2 * M.Sqrt(n));
                double lo = M.Max(0, t - h), hi = M.Min(M.PI / 2, t + h);
                return Clip(M.Pow(M.Sin(lo), 2), M.Pow(M.Sin(hi), 2));
            }
            case "CLOPPER_PEARSON":
                return (x <= 0 ? 0 : Beta.InvCDF(x, n - x + 1, a / 2), x >= n ? 1 : Beta.InvCDF(x + 1, n - x, 1 - a / 2));
            case "JEFFREYS":
                return (x <= 0 ? 0 : Beta.InvCDF(x + 0.5, n - x + 0.5, a / 2), x >= n ? 1 : Beta.InvCDF(x + 0.5, n - x + 0.5, 1 - a / 2));
            case "LOGIT":
            {
                if (x <= 0 || x >= n) return (double.NaN, double.NaN);
                double l = M.Log(x / (n - x)), h = z * M.Sqrt(n / (x * (n - x)));
                return (1 / (1 + M.Exp(-(l - h))), 1 / (1 + M.Exp(-(l + h))));
            }
            case "WALD":
            case "WALDCC":
            {
                double h = z * M.Sqrt(p * (1 - p) / n) + (type == "WALDCC" ? 0.5 / n : 0);
                return Clip(p - h, p + h);
            }
            case "WILSON_SCORE": return Wilson(x, n, level, false);
            case "WILSON_SCORECC": return Wilson(x, n, level, true);
        }
        throw new ArgumentException(type);
    }

    // ---------------------------------------------------------------- paired samples

    /// <summary>2×2 table of a pair: a = both successes, b = first only, c = second only, d = neither.</summary>
    internal readonly record struct Pair(double A, double B, double C, double D)
    {
        public double N => A + B + C + D;
        public double Diff => (B - C) / N;
        public double Se => M.Sqrt(M.Max(0, B + C - (B - C) * (B - C) / N)) / N;
    }

    internal static (double Z, double OneSided, double TwoSided) PairedTest(string type, Pair t)
    {
        double disc = t.B + t.C;
        switch (type)
        {
            case "EXACT":
            case "MIDP":
            {
                if (disc <= 0) return (double.NaN, 0.5, 1);
                int k = (int)M.Round(t.B), nn = (int)M.Round(disc);
                double half = type == "MIDP" ? 0.5 * Binomial.PMF(0.5, nn, k) : 0;
                double one = M.Min(Binomial.CDF(0.5, nn, k), 1 - Binomial.CDF(0.5, nn, k - 1)) - half;
                return (double.NaN, M.Min(1, one), M.Min(1, 2 * one));
            }
            case "MCNEMAR":
            case "MCNEMARCC":
            {
                if (disc <= 0) return (double.NaN, double.NaN, double.NaN);
                double num = t.B - t.C, cc = type == "MCNEMARCC" ? 1 : 0;
                return Tails(M.Sign(num) * M.Max(0, M.Abs(num) - cc) / M.Sqrt(disc));
            }
            default:
            {
                double cc = type == "WALDCC" ? 1 / t.N : 0, d = t.Diff;
                return Tails(M.Sign(d) * M.Max(0, M.Abs(d) - cc) / t.Se);
            }
        }
    }

    internal static (double Diff, double Se, double Lo, double Hi) PairedCi(string type, Pair t, double level)
    {
        double z = Z(level), d = t.Diff;
        static (double, double) Clip(double lo, double hi) => (M.Max(-1, lo), M.Min(1, hi));
        switch (type)
        {
            case "WALD":
            case "WALDCC":
            {
                double h = z * t.Se + (type == "WALDCC" ? 1 / t.N : 0);
                var (lo, hi) = Clip(d - h, d + h);
                return (d, t.Se, lo, hi);
            }
            case "AGRESTI_MIN":
            {
                var u = new Pair(t.A + 0.5, t.B + 0.5, t.C + 0.5, t.D + 0.5);
                var (lo, hi) = Clip(u.Diff - z * u.Se, u.Diff + z * u.Se);
                return (u.Diff, u.Se, lo, hi);
            }
            case "BONETT_PRICE":
            {
                double n = t.N, p12 = (t.B + 1) / (n + 2), p21 = (t.C + 1) / (n + 2), dd = p12 - p21;
                double se = M.Sqrt((p12 + p21 - dd * dd) / (n + 2));
                var (lo, hi) = Clip(dd - z * se, dd + z * se);
                return (dd, se, lo, hi);
            }
            case "NEWCOMBE":
            {
                double n = t.N, p1 = (t.A + t.B) / n, p2 = (t.A + t.C) / n;
                var (l1, u1) = Wilson(t.A + t.B, n, level, false);
                var (l2, u2) = Wilson(t.A + t.C, n, level, false);
                double den = (t.A + t.B) * (t.C + t.D) * (t.A + t.C) * (t.B + t.D);
                double phi = den > 0 ? (t.A * t.D - t.B * t.C) / M.Sqrt(den) : 0;
                double dl = M.Sqrt(M.Max(0, (p1 - l1) * (p1 - l1) - 2 * phi * (p1 - l1) * (u2 - p2) + (u2 - p2) * (u2 - p2)));
                double du = M.Sqrt(M.Max(0, (u1 - p1) * (u1 - p1) - 2 * phi * (u1 - p1) * (p2 - l2) + (p2 - l2) * (p2 - l2)));
                var (lo, hi) = Clip(d - dl, d + du);
                return (d, t.Se, lo, hi);
            }
        }
        throw new ArgumentException(type);
    }

    // ---------------------------------------------------------------- independent samples

    internal static (double Z, double OneSided, double TwoSided) IndependentTest(string type, double x1, double n1, double x2, double n2)
    {
        double p1 = x1 / n1, p2 = x2 / n2, d = p1 - p2, se, cc = 0;
        switch (type)
        {
            case "HAUCK_ANDERSON":
                se = M.Sqrt(p1 * (1 - p1) / (n1 - 1) + p2 * (1 - p2) / (n2 - 1));
                cc = 1 / (2 * M.Min(n1, n2));
                break;
            case "WALDH0":
            case "WALDH0CC":
            {
                double p = (x1 + x2) / (n1 + n2);
                se = M.Sqrt(p * (1 - p) * (1 / n1 + 1 / n2));
                if (type == "WALDH0CC") cc = 0.5 * (1 / n1 + 1 / n2);
                break;
            }
            default:
                se = M.Sqrt(p1 * (1 - p1) / n1 + p2 * (1 - p2) / n2);
                if (type == "WALDCC") cc = 0.5 * (1 / n1 + 1 / n2);
                break;
        }
        return Tails(M.Sign(d) * M.Max(0, M.Abs(d) - cc) / se);
    }

    internal static (double Diff, double Se, double Lo, double Hi) IndependentCi(string type, double x1, double n1, double x2, double n2, double level)
    {
        double z = Z(level), p1 = x1 / n1, p2 = x2 / n2, d = p1 - p2;
        double seW = M.Sqrt(p1 * (1 - p1) / n1 + p2 * (1 - p2) / n2);
        (double, double, double, double) R(double dd, double se, double lo, double hi) => (dd, se, M.Max(-1, lo), M.Min(1, hi));
        switch (type)
        {
            case "WALD": return R(d, seW, d - z * seW, d + z * seW);
            case "WALDCC":
            {
                double h = z * seW + 0.5 * (1 / n1 + 1 / n2);
                return R(d, seW, d - h, d + h);
            }
            case "HAUCK_ANDERSON":
            {
                double se = M.Sqrt(p1 * (1 - p1) / (n1 - 1) + p2 * (1 - p2) / (n2 - 1)), h = 1 / (2 * M.Min(n1, n2)) + z * se;
                return R(d, se, d - h, d + h);
            }
            case "AGRESTI_CAFFO":
            {
                double a1 = (x1 + 1) / (n1 + 2), a2 = (x2 + 1) / (n2 + 2), dd = a1 - a2;
                double se = M.Sqrt(a1 * (1 - a1) / (n1 + 2) + a2 * (1 - a2) / (n2 + 2));
                return R(dd, se, dd - z * se, dd + z * se);
            }
            case "BROWN_LI_JEFFREYS":
            {
                double a1 = (x1 + 0.5) / (n1 + 1), a2 = (x2 + 0.5) / (n2 + 1), dd = a1 - a2;
                double se = M.Sqrt(a1 * (1 - a1) / n1 + a2 * (1 - a2) / n2);
                return R(dd, se, dd - z * se, dd + z * se);
            }
            case "NEWCOMBE":
            case "NEWCOMBECC":
            {
                bool cc = type == "NEWCOMBECC";
                var (l1, u1) = Wilson(x1, n1, level, cc);
                var (l2, u2) = Wilson(x2, n2, level, cc);
                double lo = d - M.Sqrt((p1 - l1) * (p1 - l1) + (u2 - p2) * (u2 - p2));
                double hi = d + M.Sqrt((u1 - p1) * (u1 - p1) + (p2 - l2) * (p2 - l2));
                return R(d, seW, lo, hi);
            }
        }
        throw new ArgumentException(type);
    }

    // ---------------------------------------------------------------- labels

    internal static string TestLabel(string t) => t switch
    {
        "EXACT" => "Exact Binomial",
        "MIDP" => "Mid-p Adjusted Binomial",
        "SCORE" => "Score",
        "SCORECC" => "Score (Continuity Corrected)",
        "WALD" => "Wald",
        "WALDCC" => "Wald (Continuity Corrected)",
        "MCNEMAR" => "McNemar",
        "MCNEMARCC" => "McNemar (Continuity Corrected)",
        "HAUCK_ANDERSON" => "Hauck-Anderson",
        "WALDH0" => "Wald H0",
        "WALDH0CC" => "Wald H0 (Continuity Corrected)",
        _ => t,
    };

    internal static string CiLabel(string t) => t switch
    {
        "AGRESTI_COULL" => "Agresti-Coull",
        "ANSCOMBE" => "Anscombe",
        "CLOPPER_PEARSON" => "Clopper-Pearson (\"Exact\")",
        "JEFFREYS" => "Jeffreys",
        "LOGIT" => "Logit",
        "WALD" => "Wald",
        "WALDCC" => "Wald (Continuity Corrected)",
        "WILSON_SCORE" => "Wilson Score",
        "WILSON_SCORECC" => "Wilson Score (Continuity Corrected)",
        "AGRESTI_MIN" => "Agresti-Min",
        "BONETT_PRICE" => "Bonett-Price",
        "NEWCOMBE" => "Newcombe",
        "NEWCOMBECC" => "Newcombe (Continuity Corrected)",
        "AGRESTI_CAFFO" => "Agresti-Caffo",
        "BROWN_LI_JEFFREYS" => "Brown-Li's Jeffreys",
        "HAUCK_ANDERSON" => "Hauck-Anderson",
        _ => t,
    };

    // ---------------------------------------------------------------- syntax

    /// <summary>Splits "KEY=values KEY2=values" into keyword → value tokens, starting at <paramref name="start"/>.</summary>
    private static Dictionary<string, List<Token>> KeyArgs(List<Token> toks, int start)
    {
        var d = new Dictionary<string, List<Token>>(StringComparer.OrdinalIgnoreCase);
        List<Token>? cur = null;
        for (int i = start; i < toks.Count; i++)
        {
            if (toks[i].Kind == TokenKind.Identifier && i + 1 < toks.Count && toks[i + 1].IsPunct("="))
            {
                d[toks[i].Text.ToUpperInvariant()] = cur = [];
                i++;
                continue;
            }
            if (cur == null) throw new SyntaxException($"{Proc}: unexpected \"{toks[i].Text}\".");
            cur.Add(toks[i]);
        }
        return d;
    }

    private static List<string> Types(Dictionary<string, List<Token>> kv, string key, string[] allowed, string[] defaults, string sub)
    {
        if (!kv.TryGetValue(key, out var toks)) return [.. defaults];
        var list = new List<string>();
        foreach (var t in toks)
        {
            string w = t.Text.ToUpperInvariant();
            if (w == "ALL") return [.. allowed];
            if (w == "NONE") return [];
            if (!allowed.Contains(w)) throw new SyntaxException($"{Proc}: {w} is not a valid {key} keyword on /{sub}.");
            if (!list.Contains(w)) list.Add(w);
        }
        return list;
    }

    /// <summary>The variable list at the start of a subcommand (an optional "TEST=" prefix is accepted).</summary>
    private static List<Variable> LeadVars(Dataset ds, List<Token> toks, ref int pos)
    {
        if (pos + 1 < toks.Count && toks[pos].Is("TEST") && toks[pos + 1].IsPunct("=") && ds.Find("TEST") == null) pos += 2;
        return VarList.Resolve(ds, toks, ref pos);
    }

    private static List<Token> ParenArgs(List<Token> toks, int i, out int next)
    {
        var list = new List<Token>();
        next = i;
        if (i >= toks.Count || !toks[i].IsPunct("(")) return list;
        int j = i + 1;
        for (; j < toks.Count && !toks[j].IsPunct(")"); j++) if (!toks[j].IsPunct(",")) list.Add(toks[j]);
        next = j + 1;
        return list;
    }

    private static object TokKey(Token t, Variable v) =>
        v.IsString ? (t.Kind == TokenKind.String ? t.Text.TrimEnd() : t.Text) : t.Kind == TokenKind.Number ? t.Number : double.Parse(t.Text, CultureInfo.InvariantCulture);

    private sealed record SuccessRule(string Kind, List<Token> Levels, double Cut);

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        double level = (c.Sub("CRITERIA") is { } cr && KeyArgs(cr.Tokens, 0).TryGetValue("CILEVEL", out var cl) && cl.Count > 0 ? cl[0].Number : 95) / 100;
        if (level <= 0 || level >= 1) throw new SyntaxException($"{Proc}: CILEVEL must be between 0 and 100.");
        var miss = c.Sub("MISSING") is { } ms ? KeyArgs(ms.Tokens, 0) : [];
        bool listwise = miss.TryGetValue("SCOPE", out var sc) && sc.Count > 0 && sc[0].Is("LISTWISE");
        bool include = miss.TryGetValue("USERMISSING", out var um) && um.Count > 0 && um[0].Is("INCLUDE");

        var rule = new SuccessRule("LAST", [], double.NaN);
        if (c.Sub("SUCCESS") is { } su)
        {
            var kv = KeyArgs(su.Tokens, 0);
            if (kv.TryGetValue("VALUE", out var vt) && vt.Count > 0)
            {
                string k = vt[0].Text.ToUpperInvariant();
                var args = ParenArgs(vt, 1, out _);
                rule = k switch
                {
                    "LAST" or "FIRST" or "MIDPOINT" => new SuccessRule(k, [], double.NaN),
                    "LEVEL" when args.Count > 0 => new SuccessRule(k, args, double.NaN),
                    "CUTPOINT" when args.Count == 1 && args[0].Kind == TokenKind.Number => new SuccessRule(k, [], args[0].Number),
                    _ => throw new SyntaxException($"{Proc}: /SUCCESS VALUE must be LAST, FIRST, LEVEL(values), MIDPOINT or CUTPOINT(value)."),
                };
            }
        }

        // Parse all analyses first, so that LISTWISE can use every variable.
        var one = new List<(List<Variable> Vars, double P0, List<string> Tests, List<string> Cis)>();
        var paired = new List<(List<(Variable X, Variable Y)> Pairs, List<string> Tests, List<string> Cis)>();
        var ind = new List<(List<Variable> Vars, Variable By, string Sel, List<Token> SelArgs, List<string> Tests, List<string> Cis)>();
        foreach (var sub in c.Subcommands)
        {
            var toks = sub.Tokens;
            int pos = 0;
            switch (sub.Name.ToUpperInvariant())
            {
                case "ONESAMPLE":
                {
                    var vars = LeadVars(ds, toks, ref pos);
                    if (vars.Count == 0) throw new SyntaxException($"{Proc}: /ONESAMPLE needs a variable list.");
                    var kv = KeyArgs(toks, pos);
                    double p0 = kv.TryGetValue("TESTVAL", out var tv) && tv.Count > 0 && tv[0].Kind == TokenKind.Number ? tv[0].Number : 0.5;
                    if (p0 <= 0 || p0 >= 1) throw new SyntaxException($"{Proc}: TESTVAL must be strictly between 0 and 1.");
                    one.Add((vars, p0, Types(kv, "TESTTYPES", OneTests, ["EXACT", "SCORE"], "ONESAMPLE"),
                        Types(kv, "CITYPES", OneCis, ["CLOPPER_PEARSON", "WILSON_SCORE"], "ONESAMPLE")));
                    break;
                }
                case "PAIREDSAMPLES":
                {
                    var left = LeadVars(ds, toks, ref pos);
                    if (pos >= toks.Count || !toks[pos].Is("WITH")) throw new SyntaxException($"{Proc}: /PAIREDSAMPLES needs varlist WITH varlist [(PAIRED)].");
                    pos++;
                    var right = VarList.Resolve(ds, toks, ref pos);
                    bool pairedKw = false;
                    if (pos + 2 < toks.Count && toks[pos].IsPunct("(") && toks[pos + 1].Is("PAIRED") && toks[pos + 2].IsPunct(")")) { pairedKw = true; pos += 3; }
                    if (left.Count == 0 || right.Count == 0) throw new SyntaxException($"{Proc}: /PAIREDSAMPLES needs variables on both sides of WITH.");
                    List<(Variable, Variable)> pairs;
                    if (pairedKw)
                    {
                        if (left.Count != right.Count) throw new SyntaxException($"{Proc}: with (PAIRED) both lists must have the same number of variables.");
                        pairs = left.Zip(right).ToList();
                    }
                    else pairs = [.. from a in left from b in right where a != b select (a, b)];
                    var kv = KeyArgs(toks, pos);
                    paired.Add((pairs, Types(kv, "TESTTYPES", PairTests, ["EXACT", "MCNEMAR"], "PAIREDSAMPLES"),
                        Types(kv, "CITYPES", PairCis, ["NEWCOMBE", "WALD"], "PAIREDSAMPLES")));
                    break;
                }
                case "INDEPENDENTSAMPLES":
                {
                    var vars = LeadVars(ds, toks, ref pos);
                    if (vars.Count == 0 || pos >= toks.Count || !toks[pos].Is("BY")) throw new SyntaxException($"{Proc}: /INDEPENDENTSAMPLES needs varlist BY groupvariable.");
                    pos++;
                    var by = VarList.Resolve(ds, toks, ref pos);
                    if (by.Count != 1) throw new SyntaxException($"{Proc}: specify one grouping variable after BY.");
                    var kv = KeyArgs(toks, pos);
                    string sel = "LEVEL";
                    var selArgs = new List<Token>();
                    if (kv.TryGetValue("SELECT", out var st) && st.Count > 0)
                    {
                        sel = st[0].Text.ToUpperInvariant();
                        selArgs = ParenArgs(st, 1, out _);
                        if (sel is not ("LEVEL" or "MIDPOINT" or "CUTPOINT")) throw new SyntaxException($"{Proc}: SELECT must be LEVEL(a b), MIDPOINT or CUTPOINT(value).");
                        if (sel == "LEVEL" && selArgs.Count != 2) throw new SyntaxException($"{Proc}: SELECT=LEVEL needs two values, e.g. SELECT=LEVEL(1 2).");
                        if (sel == "CUTPOINT" && (selArgs.Count != 1 || selArgs[0].Kind != TokenKind.Number)) throw new SyntaxException($"{Proc}: SELECT=CUTPOINT needs one value.");
                    }
                    if (sel != "LEVEL" && by[0].IsString) throw new SyntaxException($"{Proc}: MIDPOINT and CUTPOINT need a numeric grouping variable.");
                    ind.Add((vars, by[0], sel, selArgs, Types(kv, "TESTTYPES", IndTests, ["WALD", "WALDH0"], "INDEPENDENTSAMPLES"),
                        Types(kv, "CITYPES", IndCis, ["NEWCOMBE", "WALD"], "INDEPENDENTSAMPLES")));
                    break;
                }
                case "MISSING": case "CRITERIA": case "SUCCESS": break;
                default: throw new SyntaxException($"{Proc}: unknown subcommand /{sub.Name}.");
            }
        }
        if (one.Count + paired.Count + ind.Count == 0) throw new SyntaxException($"{Proc}: specify /ONESAMPLE, /PAIREDSAMPLES or /INDEPENDENTSAMPLES.");
        if (rule.Kind is "MIDPOINT" or "CUTPOINT")
            RequireNumeric(one.SelectMany(o => o.Vars).Concat(paired.SelectMany(x => x.Pairs.SelectMany(pp => new[] { pp.X, pp.Y }))).Concat(ind.SelectMany(i => i.Vars)), Proc);

        var allVars = one.SelectMany(o => o.Vars).Concat(paired.SelectMany(x => x.Pairs.SelectMany(pp => new[] { pp.X, pp.Y })))
            .Concat(ind.SelectMany(i => i.Vars.Append(i.By))).Distinct().ToList();
        string ciHead = $"{(level * 100).ToString("0.#", CultureInfo.InvariantCulture)}% Confidence Interval";

        ForEachGroup(s, p, g =>
        {
            bool Miss(Variable v, int r) => include ? (v.IsString ? false : double.IsNaN(Num(s, v, r))) : s.IsMissing(v, r);
            var baseRows = listwise ? g.Rows.Where(r => allVars.All(v => !Miss(v, r))).ToList() : g.Rows.ToList();

            // Success indicator for a variable over the rows that are valid for it.
            Func<int, bool> Success(Variable v, List<int> rows)
            {
                switch (rule.Kind)
                {
                    case "LEVEL":
                    {
                        var keys = rule.Levels.Select(t => TokKey(t, v)).ToHashSet();
                        return r => keys.Contains(Key(s, v, r));
                    }
                    case "CUTPOINT": return r => Num(s, v, r) >= rule.Cut;
                    case "MIDPOINT":
                    {
                        var vals = rows.Select(r => Num(s, v, r)).ToList();
                        double mid = vals.Count == 0 ? 0 : (vals.Min() + vals.Max()) / 2;
                        return r => Num(s, v, r) >= mid;
                    }
                    default:
                    {
                        var cats = Categories(s, v, rows);
                        if (cats.Count == 0) return _ => false;
                        var key = KeyOf(rule.Kind == "FIRST" ? cats[0] : cats[^1]);
                        return r => Key(s, v, r).Equals(key);
                    }
                }
            }
            double W(int r) => s.Weight(r);

            // ---------------- one sample
            if (one.Count > 0)
            {
                bool anyTest = one.Any(o => o.Tests.Count > 0), anyCi = one.Any(o => o.Cis.Count > 0);
                PivotTable? tt = null, ct = null;
                if (anyTest)
                {
                    tt = new PivotTable("One-Sample Proportions Tests") { RowLabelLevels = 2 };
                    tt.HeaderRow(new HeaderCell("", 6), new HeaderCell("Significance", 2));
                    tt.Headers("Successes", "Trials", "Observed Proportion", "Asymptotic Standard Error", "Observed - Test Value", "Z", "One-Sided p", "Two-Sided p");
                }
                if (anyCi)
                {
                    ct = new PivotTable("One-Sample Proportions Confidence Intervals") { RowLabelLevels = 2 };
                    ct.HeaderRow(new HeaderCell("", 3), new HeaderCell(ciHead, 2));
                    ct.Headers("Successes", "Trials", "Observed Proportion", "Lower", "Upper");
                }
                var notes = new List<string>();
                foreach (var (vars, p0, tests, cis) in one)
                    foreach (var v in vars)
                    {
                        var rows = baseRows.Where(r => !Miss(v, r)).ToList();
                        if (rows.Count == 0) { p.Warn($"{Proc}: {v.Name} has no valid cases."); continue; }
                        var ok = Success(v, rows);
                        double x = rows.Where(ok).Sum(W), n = rows.Sum(W), ph = x / n;
                        double ase = M.Sqrt(ph * (1 - ph) / n);
                        foreach (var t in tests)
                        {
                            var (z, p1, p2) = OneSampleTest(t, x, n, p0);
                            tt!.AddRow([v.DisplayName, TestLabel(t)], Cell.Count(x), Cell.Count(n), Cell.Num(ph, 3), Cell.Num(ase, 3), Cell.Num(ph - p0, 3),
                                double.IsNaN(z) ? Cell.Empty : Cell.Num(z, 3), Cell.Sig(p1), Cell.Sig(p2));
                        }
                        foreach (var t in cis)
                        {
                            var (lo, hi) = OneSampleCi(t, x, n, level);
                            ct!.AddRow([v.DisplayName, CiLabel(t)], Cell.Count(x), Cell.Count(n), Cell.Num(ph, 3),
                                double.IsNaN(lo) ? Cell.Of(".") : Cell.Num(lo, 3), double.IsNaN(hi) ? Cell.Of(".") : Cell.Num(hi, 3));
                        }
                        notes.Add($"{v.DisplayName}: test value = {p0.ToString("0.###", CultureInfo.InvariantCulture)}");
                    }
                if (tt != null) { tt.Footnotes.AddRange(notes); p.Add(tt); }
                if (ct != null) p.Add(ct);
            }

            // ---------------- paired samples
            if (paired.Count > 0)
            {
                var st = new PivotTable("Paired-Samples Proportions Statistics") { RowLabelLevels = 2 };
                st.Headers("Successes", "Trials", "Proportion");
                PivotTable? tt = null, ct = null;
                if (paired.Any(x => x.Tests.Count > 0))
                {
                    tt = new PivotTable("Paired-Samples Proportions Tests") { RowLabelLevels = 2 };
                    tt.HeaderRow(new HeaderCell("", 3), new HeaderCell("Significance", 2));
                    tt.Headers("Difference in Proportions", "Asymptotic Standard Error", "Z", "One-Sided p", "Two-Sided p");
                }
                if (paired.Any(x => x.Cis.Count > 0))
                {
                    ct = new PivotTable("Paired-Samples Proportions Confidence Intervals") { RowLabelLevels = 2 };
                    ct.HeaderRow(new HeaderCell("", 2), new HeaderCell(ciHead, 2));
                    ct.Headers("Difference in Proportions", "Asymptotic Standard Error", "Lower", "Upper");
                }
                foreach (var (pairs, tests, cis) in paired)
                    foreach (var (xv, yv) in pairs)
                    {
                        var rows = baseRows.Where(r => !Miss(xv, r) && !Miss(yv, r)).ToList();
                        string label = $"{xv.DisplayName} - {yv.DisplayName}";
                        if (rows.Count == 0) { p.Warn($"{Proc}: the pair {label} has no valid cases."); continue; }
                        var okx = Success(xv, rows);
                        var oky = Success(yv, rows);
                        double a = 0, b = 0, cc = 0, d = 0;
                        foreach (var r in rows)
                        {
                            bool sx = okx(r), sy = oky(r);
                            if (sx && sy) a += W(r); else if (sx) b += W(r); else if (sy) cc += W(r); else d += W(r);
                        }
                        var t2 = new Pair(a, b, cc, d);
                        st.AddRow([label, xv.DisplayName], Cell.Count(a + b), Cell.Count(t2.N), Cell.Num((a + b) / t2.N, 3));
                        st.AddRow([label, yv.DisplayName], Cell.Count(a + cc), Cell.Count(t2.N), Cell.Num((a + cc) / t2.N, 3));
                        foreach (var t in tests)
                        {
                            var (z, p1, p2) = PairedTest(t, t2);
                            tt!.AddRow([label, TestLabel(t)], Cell.Num(t2.Diff, 3), Cell.Num(t2.Se, 3), double.IsNaN(z) ? Cell.Empty : Cell.Num(z, 3), Cell.Sig(p1), Cell.Sig(p2));
                        }
                        foreach (var t in cis)
                        {
                            var (dd, se, lo, hi) = PairedCi(t, t2, level);
                            ct!.AddRow([label, CiLabel(t)], Cell.Num(dd, 3), Cell.Num(se, 3), Cell.Num(lo, 3), Cell.Num(hi, 3));
                        }
                    }
                p.Add(st);
                if (tt != null) p.Add(tt);
                if (ct != null) p.Add(ct);
            }

            // ---------------- independent samples
            if (ind.Count > 0)
            {
                var st = new PivotTable("Independent-Samples Proportions Group Statistics") { RowLabelLevels = 2 };
                st.Headers("Successes", "Trials", "Proportion", "Asymptotic Standard Error");
                PivotTable? tt = null, ct = null;
                if (ind.Any(x => x.Tests.Count > 0))
                {
                    tt = new PivotTable("Independent-Samples Proportions Tests") { RowLabelLevels = 2 };
                    tt.HeaderRow(new HeaderCell("", 3), new HeaderCell("Significance", 2));
                    tt.Headers("Difference in Proportions", "Asymptotic Standard Error", "Z", "One-Sided p", "Two-Sided p");
                }
                if (ind.Any(x => x.Cis.Count > 0))
                {
                    ct = new PivotTable("Independent-Samples Proportions Confidence Intervals") { RowLabelLevels = 2 };
                    ct.HeaderRow(new HeaderCell("", 2), new HeaderCell(ciHead, 2));
                    ct.Headers("Difference in Proportions", "Asymptotic Standard Error", "Lower", "Upper");
                }
                foreach (var (vars, by, sel, selArgs, tests, cis) in ind)
                {
                    var byRows = baseRows.Where(r => !Miss(by, r)).ToList();
                    Func<int, int> grp;
                    string g1, g2;
                    switch (sel)
                    {
                        case "LEVEL" when selArgs.Count == 2:
                        {
                            object k1 = TokKey(selArgs[0], by), k2 = TokKey(selArgs[1], by);
                            grp = r => { var k = Key(s, by, r); return k.Equals(k1) ? 1 : k.Equals(k2) ? 2 : 0; };
                            g1 = Lbl(by, k1); g2 = Lbl(by, k2);
                            break;
                        }
                        case "LEVEL":
                        {
                            var cats = Categories(s, by, byRows);
                            if (cats.Count != 2) throw new SyntaxException($"{Proc}: {by.Name} has {cats.Count} values; use SELECT=LEVEL(a b), MIDPOINT or CUTPOINT(value).");
                            object k1 = KeyOf(cats[0]), k2 = KeyOf(cats[1]);
                            grp = r => { var k = Key(s, by, r); return k.Equals(k1) ? 1 : k.Equals(k2) ? 2 : 0; };
                            g1 = cats[0].Label; g2 = cats[1].Label;
                            break;
                        }
                        default:
                        {
                            double cut = sel == "CUTPOINT" ? selArgs[0].Number : byRows.Count == 0 ? 0 : (byRows.Min(r => Num(s, by, r)) + byRows.Max(r => Num(s, by, r))) / 2;
                            grp = r => Num(s, by, r) < cut ? 1 : 2;
                            string cs = cut.ToString("0.###", CultureInfo.InvariantCulture);
                            g1 = $"< {cs}"; g2 = $">= {cs}";
                            break;
                        }
                    }
                    foreach (var v in vars)
                    {
                        var rows = byRows.Where(r => !Miss(v, r) && grp(r) != 0).ToList();
                        if (rows.Count == 0) { p.Warn($"{Proc}: {v.Name} has no valid cases."); continue; }
                        var ok = Success(v, rows);
                        double x1 = rows.Where(r => grp(r) == 1 && ok(r)).Sum(W), n1 = rows.Where(r => grp(r) == 1).Sum(W);
                        double x2 = rows.Where(r => grp(r) == 2 && ok(r)).Sum(W), n2 = rows.Where(r => grp(r) == 2).Sum(W);
                        if (n1 == 0 || n2 == 0) { p.Warn($"{Proc}: one of the groups of {by.Name} is empty for {v.Name}."); continue; }
                        double p1 = x1 / n1, p2 = x2 / n2;
                        st.AddRow([v.DisplayName, $"{by.DisplayName} = {g1}"], Cell.Count(x1), Cell.Count(n1), Cell.Num(p1, 3), Cell.Num(M.Sqrt(p1 * (1 - p1) / n1), 3));
                        st.AddRow([v.DisplayName, $"{by.DisplayName} = {g2}"], Cell.Count(x2), Cell.Count(n2), Cell.Num(p2, 3), Cell.Num(M.Sqrt(p2 * (1 - p2) / n2), 3));
                        double seW = M.Sqrt(p1 * (1 - p1) / n1 + p2 * (1 - p2) / n2);
                        foreach (var t in tests)
                        {
                            var (z, o1, o2) = IndependentTest(t, x1, n1, x2, n2);
                            double se = t switch
                            {
                                "HAUCK_ANDERSON" => M.Sqrt(p1 * (1 - p1) / (n1 - 1) + p2 * (1 - p2) / (n2 - 1)),
                                "WALDH0" or "WALDH0CC" => M.Sqrt((x1 + x2) / (n1 + n2) * (1 - (x1 + x2) / (n1 + n2)) * (1 / n1 + 1 / n2)),
                                _ => seW,
                            };
                            tt!.AddRow([v.DisplayName, TestLabel(t)], Cell.Num(p1 - p2, 3), Cell.Num(se, 3), double.IsNaN(z) ? Cell.Of(".") : Cell.Num(z, 3), Cell.Sig(o1), Cell.Sig(o2));
                        }
                        foreach (var t in cis)
                        {
                            var (dd, se, lo, hi) = IndependentCi(t, x1, n1, x2, n2, level);
                            ct!.AddRow([v.DisplayName, CiLabel(t)], Cell.Num(dd, 3), Cell.Num(se, 3), Cell.Num(lo, 3), Cell.Num(hi, 3));
                        }
                    }
                }
                p.Add(st);
                if (tt != null) p.Add(tt);
                if (ct != null) p.Add(ct);
            }
        });

        string Lbl(Variable v, object key) => key is string str ? Session.Label(v, str) : Session.FormatValue(v, (double)key);
    }
}
