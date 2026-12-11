using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using M = System.Math;

namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>An estimate with its design-based standard error, design effect, unweighted count and estimated population size.</summary>
internal readonly record struct CsEst(double Estimate, double Se, double Deff, double Count, double PopSize);

/// <summary>Taylor-linearized totals, means and ratios over a domain of a <see cref="CsDesign"/>.</summary>
internal sealed class CsEstimator(CsDesign d)
{
    public CsDesign D { get; } = d;
    private int N => D.Rows.Length;

    public CsEst Total(double[] y, bool[] use)
    {
        double est = 0, n = 0, pop = 0;
        var z = new double[N];
        for (int i = 0; i < N; i++)
        {
            if (!use[i]) continue;
            z[i] = D.W[i] * y[i];
            est += z[i]; n++; pop += D.W[i];
        }
        double v = D.Variance(z);
        double s2 = WVar(y, use, n, pop);
        double vsrs = s2 * pop * pop / n * (D.SrsWor ? 1 - n / pop : 1);
        return new CsEst(est, M.Sqrt(v), Deff(v, vsrs), n, pop);
    }

    public CsEst Mean(double[] y, bool[] use)
    {
        var (mean, z, n, pop) = MeanZ(y, use);
        double v = D.Variance(z);
        double s2 = WVar(y, use, n, pop);
        double vsrs = s2 / n * (D.SrsWor ? 1 - n / pop : 1);
        return new CsEst(mean, M.Sqrt(v), Deff(v, vsrs), n, pop);
    }

    /// <summary>The domain mean and its weighted linearized values.</summary>
    public (double Mean, double[] Z, double Count, double PopSize) MeanZ(double[] y, bool[] use)
    {
        double sw = 0, swy = 0, n = 0;
        for (int i = 0; i < N; i++) if (use[i]) { sw += D.W[i]; swy += D.W[i] * y[i]; n++; }
        double mean = sw > 0 ? swy / sw : double.NaN;
        var z = new double[N];
        if (sw > 0) for (int i = 0; i < N; i++) if (use[i]) z[i] = D.W[i] * (y[i] - mean) / sw;
        return (mean, z, n, sw);
    }

    public CsEst Ratio(double[] y, double[] x, bool[] use)
    {
        double sy = 0, sx = 0, n = 0, pop = 0;
        for (int i = 0; i < N; i++) if (use[i]) { sy += D.W[i] * y[i]; sx += D.W[i] * x[i]; n++; pop += D.W[i]; }
        double r = sy / sx;
        var z = new double[N];
        var e = new double[N];
        for (int i = 0; i < N; i++) if (use[i]) { e[i] = y[i] - r * x[i]; z[i] = D.W[i] * e[i] / sx; }
        double v = D.Variance(z);
        double xbar = sx / pop;
        double vsrs = WVar(e, use, n, pop) / (n * xbar * xbar) * (D.SrsWor ? 1 - n / pop : 1);
        return new CsEst(r, M.Sqrt(v), Deff(v, vsrs), n, pop);
    }

    /// <summary>Weighted variance with the n/(n−1) correction (the SRS variance estimate of the population variance).</summary>
    private double WVar(double[] y, bool[] use, double n, double sw)
    {
        if (n < 2 || sw <= 0) return double.NaN;
        double m = 0;
        for (int i = 0; i < N; i++) if (use[i]) m += D.W[i] * y[i];
        m /= sw;
        double ss = 0;
        for (int i = 0; i < N; i++) if (use[i]) ss += D.W[i] * (y[i] - m) * (y[i] - m);
        return ss / sw * n / (n - 1);
    }

    private static double Deff(double v, double vsrs) => vsrs > 0 && !double.IsNaN(vsrs) ? v / vsrs : double.NaN;
}

/// <summary>Options shared by CSDESCRIPTIVES and CSTABULATE: statistics, subpopulations and missing-value handling.</summary>
internal sealed class CsOptions
{
    public bool Se = true, Cv, DeffOn, DeffSqrt, Ci, Count, PopSize;
    public double Level = 95;
    public List<Variable> SubpopVars = [];
    public bool Separate;
    public bool Listwise;
    public bool IncludeUser;

    public static CsOptions Parse(Session s, Command c, string proc, string listwiseWord)
    {
        var o = new CsOptions();
        if (c.Sub("STATISTICS") is { } st)
        {
            o.Se = st.Has("SE"); o.Cv = st.Has("CV"); o.DeffOn = st.Has("DEFF"); o.DeffSqrt = st.Has("DEFFSQRT");
            o.Count = st.Has("COUNT"); o.PopSize = st.Has("POPSIZE"); o.Ci = st.Has("CIN");
            if (o.Ci)
            {
                var t = st.Tokens;
                int i = t.FindIndex(x => x.Is("CIN"));
                if (i + 2 < t.Count && t[i + 1].IsPunct("(") && t[i + 2].Kind == TokenKind.Number)
                {
                    o.Level = t[i + 2].Number;
                    if (o.Level < 0 || o.Level >= 100) throw new SyntaxException($"{proc}: the CIN level must be at least 0 and less than 100.");
                }
            }
        }
        if (c.Sub("SUBPOP") is { } sp)
        {
            var toks = KeyValues.Get(sp, "TABLE") ?? throw new SyntaxException($"{proc}: SUBPOP needs TABLE=varname [BY varname ...].");
            foreach (var t in toks.Where(t => t.Kind == TokenKind.Identifier && !t.Is("BY")))
            {
                var v = s.Dataset.Find(t.Text) ?? throw new SyntaxException($"{proc}: the subpopulation variable {t.Text} does not exist.");
                if (o.SubpopVars.Contains(v)) throw new SyntaxException($"{proc}: subpopulation variables must be unique.");
                o.SubpopVars.Add(v);
            }
            o.Separate = KeyValues.Word(sp, "DISPLAY") == "SEPARATE";
        }
        if (c.Sub("MISSING") is { } ms)
        {
            o.Listwise = KeyValues.Word(ms, "SCOPE") == "LISTWISE";
            o.IncludeUser = KeyValues.Word(ms, "CLASSMISSING") == "INCLUDE";
            string scope = KeyValues.Word(ms, "SCOPE");
            if (scope is not ("" or "LISTWISE") && scope != listwiseWord) throw new SyntaxException($"{proc}: MISSING SCOPE={scope} is not recognized.");
        }
        return o;
    }

    /// <summary>Column headers for the requested statistics of an estimate.</summary>
    public List<string> Headers(bool includeEstimate = true)
    {
        var h = new List<string>();
        if (includeEstimate) h.Add("Estimate");
        if (Se) h.Add("Standard Error");
        if (Ci) { h.Add($"{Level:0.##}% CI Lower"); h.Add($"{Level:0.##}% CI Upper"); }
        if (Cv) h.Add("Coefficient of Variation");
        if (DeffOn) h.Add("Design Effect");
        if (DeffSqrt) h.Add("Sqrt Design Effect");
        if (Count) h.Add("Unweighted Count");
        if (PopSize) h.Add("Population Size");
        return h;
    }

    /// <summary>The requested statistics of an estimate; <paramref name="ci"/> overrides the symmetric t interval.</summary>
    public List<Cell> Cells(CsDesign d, CsEst e, int dec, bool includeEstimate = true, (double Lo, double Hi)? ci = null, bool showPop = true)
    {
        var c = new List<Cell>();
        Cell Num(double v, int k) => double.IsNaN(v) || double.IsInfinity(v) ? Cell.Empty : Cell.Num(v, k);
        if (includeEstimate) c.Add(Num(e.Estimate, dec));
        if (Se) c.Add(Num(e.Se, dec));
        if (Ci)
        {
            var (lo, hi) = ci ?? (e.Estimate - d.TQuantile(Level) * e.Se, e.Estimate + d.TQuantile(Level) * e.Se);
            c.Add(Num(lo, dec)); c.Add(Num(hi, dec));
        }
        if (Cv) c.Add(Num(e.Estimate != 0 ? e.Se / M.Abs(e.Estimate) : double.NaN, 3));
        if (DeffOn) c.Add(Num(e.Deff, 3));
        if (DeffSqrt) c.Add(Num(M.Sqrt(e.Deff), 3));
        if (Count) c.Add(Cell.Count(e.Count));
        if (PopSize) c.Add(showPop ? Num(e.PopSize, 3) : Cell.Empty);
        return c;
    }
}

/// <summary>Subpopulations: the overall population followed by each combination of the SUBPOP variables.</summary>
internal static class CsDomains
{
    public static List<(string Label, bool[] In)> Build(Session s, CsDesign d, CsOptions o)
    {
        int n = d.Rows.Length;
        var list = new List<(string, bool[])> { ("Total", Enumerable.Repeat(true, n).ToArray()) };
        if (o.SubpopVars.Count == 0) return list;
        var keys = new string?[n];
        var labels = new Dictionary<string, (List<Category> Cats, string Label)>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            int r = d.Rows[i];
            var cats = new List<Category>();
            bool ok = true;
            foreach (var v in o.SubpopVars)
            {
                if (!CsTab.Valid(s, v, r, o.IncludeUser)) { ok = false; break; }
                cats.Add(ProcUtil.CategoryOf(s, v, r));
            }
            if (!ok) continue;
            string key = string.Join("\u0001", cats.Select(c => c.Str?.TrimEnd() ?? c.Num.ToString("R")));
            keys[i] = key;
            if (!labels.ContainsKey(key)) labels[key] = (cats, string.Join(", ", o.SubpopVars.Select((v, j) => $"{v.DisplayName} = {cats[j].Label}")));
        }
        foreach (var kv in labels.OrderBy(kv => kv.Value.Cats, Comparer<List<Category>>.Create((a, b) =>
                 { for (int j = 0; j < a.Count; j++) { int cmp = a[j].CompareTo(b[j]); if (cmp != 0) return cmp; } return 0; })))
            list.Add((kv.Value.Label, keys.Select(k => k == kv.Key).ToArray()));
        return list;
    }
}
