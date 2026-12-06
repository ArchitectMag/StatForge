using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>RATIO STATISTICS: descriptive statistics of the ratio of two scale variables (assessment ratio studies).</summary>
public static class RatioStatistics
{
    public static void RegisterAll() => Session.Register("RATIO STATISTICS", "Ratio Statistics", Run);

    internal sealed record Stats(int N, double Mean, double Median, double WgtMean, double StdDev, double Min, double Max,
        double Aad, double Cod, double Prd, double MeanCov, double MedianCov);

    internal static Stats Compute(double[] num, double[] den)
    {
        int n = num.Length;
        var r = num.Zip(den, (a, b) => a / b).ToArray();
        var sorted = r.OrderBy(v => v).ToArray();
        double median = n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
        double mean = r.Average(), wmean = num.Sum() / den.Sum();
        double sd = n > 1 ? M.Sqrt(r.Sum(v => (v - mean) * (v - mean)) / (n - 1)) : double.NaN;
        double aad = r.Average(v => M.Abs(v - median));
        double mdcov = 100 * M.Sqrt(r.Sum(v => (v - median) * (v - median)) / n) / median;
        return new Stats(n, mean, median, wmean, sd, sorted[0], sorted[^1], aad, 100 * aad / median, mean / wmean, 100 * sd / mean, mdcov);
    }

    /// <summary>Distribution-free confidence interval for the median from order statistics, with its actual coverage.</summary>
    internal static (double Lower, double Upper, double Coverage) MedianCi(double[] sortedRatios, double level)
    {
        int n = sortedRatios.Length;
        double alpha = 1 - level;
        int l = 0;
        for (int k = 1; k <= n / 2; k++)
            if (Binomial.CDF(0.5, n, k - 1) <= alpha / 2) l = k;
        if (l == 0) return (double.NaN, double.NaN, double.NaN);
        double coverage = 1 - 2 * Binomial.CDF(0.5, n, l - 1);
        return (sortedRatios[l - 1], sortedRatios[n - l], coverage);
    }

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        const string proc = "RATIO STATISTICS";
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        int pos = 0;
        var num = VarList.Resolve(ds, spec, ref pos);
        if (num.Count != 1 || pos >= spec.Count || !spec[pos].Is("WITH")) throw new SyntaxException($"{proc}: specify numerator WITH denominator [BY group].");
        pos++;
        var den = VarList.Resolve(ds, spec, ref pos);
        if (den.Count != 1) throw new SyntaxException($"{proc}: specify one denominator variable after WITH.");
        Variable? group = null;
        string order = "ASCENDING";
        if (pos < spec.Count && spec[pos].Is("BY"))
        {
            pos++;
            var gv = VarList.Resolve(ds, spec, ref pos);
            if (gv.Count != 1) throw new SyntaxException($"{proc}: specify one group variable after BY.");
            group = gv[0];
            if (pos < spec.Count && spec[pos].IsPunct("("))
            {
                pos++;
                if (pos < spec.Count && spec[pos].Kind == TokenKind.Identifier) order = spec[pos].Text.ToUpperInvariant();
                while (pos < spec.Count && !spec[pos].IsPunct(")")) pos++;
                pos++;
            }
        }
        RequireNumeric([num[0], den[0]], proc);
        bool include = c.Sub("MISSING")?.Has("INCLUDE") == true;
        if (c.HasSub("OUTFILE")) p.Warn($"{proc}: /OUTFILE is not supported; the results are shown in the Viewer only.");
        if (s.WeightVariable != null) p.Warn($"{proc}: case weights are ignored.");

        var print = c.Sub("PRINT");
        var toks = print?.Tokens ?? [];
        bool Pr(string k) => print == null ? k is "MEAN" or "MEDIAN" or "WGTMEAN" or "PRD" or "COD" : print.Has(k);
        double level = (print?.NumberArg("CIN") ?? 95) / 100;
        bool ci = print?.Has("CIN") == true;
        var bcoc = new List<(double Lo, double Hi)>();
        if (print?.Args("BCOC") is { } bt)
        {
            var nums = AdvancedRegression.Numbers(bt);
            for (int i = 0; i + 1 < nums.Count; i += 2) bcoc.Add((nums[i], nums[i + 1]));
            if (nums.Count == 0 || nums.Count % 2 != 0) throw new SyntaxException($"{proc}: BCOC needs pairs of low and high values, e.g. BCOC((0.8,1.2)).");
        }
        var wcoc = print?.Args("WCOC") is { } wt ? AdvancedRegression.Numbers(wt) : [];

        ForEachGroup(s, p, g =>
        {
            bool Miss(Variable v, int r) => include ? double.IsNaN(Num(s, v, r)) : s.IsMissing(v, r);
            var need = new List<Variable> { num[0], den[0] };
            if (group != null) need.Add(group);
            var valid = g.Rows.Where(r => need.All(v => !Miss(v, r))).ToList();
            var bad = valid.Where(r => Num(s, den[0], r) == 0).ToList();
            valid = valid.Except(bad).ToList();
            if (valid.Count == 0) { p.Warn($"{proc}: there are no valid cases."); return; }

            var groups = new List<(string Label, List<int> Rows)>();
            if (group != null)
            {
                var cats = Categories(s, group, valid);
                if (order == "DESCENDING") cats.Reverse();
                foreach (var cat in cats)
                {
                    var key = KeyOf(cat);
                    string label = cat.Str?.TrimEnd() ?? (group.ValueLabels.Get(cat.Num) ?? Session.FormatValue(group, cat.Num));
                    groups.Add((label, valid.Where(r => Key(s, group, r).Equals(key)).ToList()));
                }
            }
            groups.Add((group != null ? "Overall" : "Value", valid));

            var cps = p.Add(new PivotTable("Case Processing Summary") { RowLabelLevels = 1 });
            cps.Headers("Count", "Percent");
            if (group != null)
                foreach (var (label, rows) in groups.Take(groups.Count - 1)) cps.AddRow($"{group.DisplayName} = {label}", Cell.Count(rows.Count), Pct(rows.Count, valid.Count));
            cps.AddRow("Overall", Cell.Count(valid.Count), Pct(valid.Count, valid.Count));
            cps.AddRow("Excluded", Cell.Count(g.Rows.Count - valid.Count), Cell.Empty);
            cps.AddRow("Total", Cell.Count(g.Rows.Count), Cell.Empty);

            var t = p.Add(new PivotTable($"Ratio Statistics for {num[0].DisplayName} / {den[0].DisplayName}") { RowLabelLevels = 1 });
            t.Headers(groups.Select(x => x.Label).ToArray());
            var results = groups.Select(x =>
            {
                var a = x.Rows.Select(r => Num(s, num[0], r)).ToArray();
                var b = x.Rows.Select(r => Num(s, den[0], r)).ToArray();
                return (St: Compute(a, b), A: a, B: b);
            }).ToList();
            void Row(string label, Func<(Stats St, double[] A, double[] B), double> f, int dec = 3) =>
                t.AddRow(label, results.Select(x => Cell.Num(f(x), dec)).ToArray());
            int z = 3;
            if (Pr("MEAN")) Row("Mean", x => x.St.Mean, z);
            if (Pr("MEAN") && ci)
            {
                Row($"{level * 100:0.#}% Confidence Interval for Mean: Lower Bound", x => x.St.Mean - StudentT.InvCDF(0, 1, x.St.N - 1, 1 - (1 - level) / 2) * x.St.StdDev / M.Sqrt(x.St.N));
                Row($"{level * 100:0.#}% Confidence Interval for Mean: Upper Bound", x => x.St.Mean + StudentT.InvCDF(0, 1, x.St.N - 1, 1 - (1 - level) / 2) * x.St.StdDev / M.Sqrt(x.St.N));
            }
            if (Pr("MEDIAN")) Row("Median", x => x.St.Median, z);
            if (Pr("MEDIAN") && ci)
            {
                var mc = results.Select(x => MedianCi(x.A.Zip(x.B, (a, b) => a / b).OrderBy(v => v).ToArray(), level)).ToList();
                t.AddRow($"{level * 100:0.#}% Confidence Interval for Median: Lower Bound", mc.Select(m => Cell.Num(m.Lower, 3)).ToArray());
                t.AddRow($"{level * 100:0.#}% Confidence Interval for Median: Upper Bound", mc.Select(m => Cell.Num(m.Upper, 3)).ToArray());
                t.AddRow("Actual Coverage of Median Interval", mc.Select(m => double.IsNaN(m.Coverage) ? Cell.Empty : Cell.Pct(100 * m.Coverage)).ToArray());
            }
            if (Pr("WGTMEAN")) Row("Weighted Mean", x => x.St.WgtMean, z);
            if (Pr("WGTMEAN") && ci)
            {
                // Ratio estimator variance: sum (a - R b)^2 / (n (n - 1) mean(b)^2).
                double Se((Stats St, double[] A, double[] B) x)
                {
                    double bm = x.B.Average(), R = x.St.WgtMean;
                    return M.Sqrt(x.A.Zip(x.B, (a, b) => (a - R * b) * (a - R * b)).Sum() / (x.St.N * (x.St.N - 1.0) * bm * bm));
                }
                Row($"{level * 100:0.#}% Confidence Interval for Weighted Mean: Lower Bound", x => x.St.WgtMean - StudentT.InvCDF(0, 1, x.St.N - 1, 1 - (1 - level) / 2) * Se(x));
                Row($"{level * 100:0.#}% Confidence Interval for Weighted Mean: Upper Bound", x => x.St.WgtMean + StudentT.InvCDF(0, 1, x.St.N - 1, 1 - (1 - level) / 2) * Se(x));
            }
            if (Pr("MIN")) Row("Minimum", x => x.St.Min);
            if (Pr("MAX")) Row("Maximum", x => x.St.Max);
            if (Pr("RANGE")) Row("Range", x => x.St.Max - x.St.Min);
            if (Pr("STDDEV")) Row("Std. Deviation", x => x.St.StdDev);
            if (Pr("AAD")) Row("Average Absolute Deviation", x => x.St.Aad);
            if (Pr("PRD")) Row("Price Related Differential", x => x.St.Prd);
            if (Pr("COD")) Row("Coefficient of Dispersion", x => x.St.Cod);
            foreach (var (lo, hi) in bcoc)
                t.AddRow(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Coefficient of Concentration: Between {lo:0.###} and {hi:0.###} Inclusive"),
                    results.Select(x => Cell.Pct(100.0 * x.A.Zip(x.B, (a, b) => a / b).Count(v => v >= lo && v <= hi) / x.St.N)).ToArray());
            foreach (double w in wcoc)
                t.AddRow(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Coefficient of Concentration: Within {w:0.###}% of Median Inclusive"),
                    results.Select(x => Cell.Pct(100.0 * x.A.Zip(x.B, (a, b) => a / b).Count(v => v >= x.St.Median * (1 - w / 100) - 1e-12 && v <= x.St.Median * (1 + w / 100) + 1e-12) / x.St.N)).ToArray());
            if (Pr("MNCOV")) Row("Coefficient of Variation: Mean Centered", x => x.St.MeanCov, 1);
            if (Pr("MDCOV")) Row("Coefficient of Variation: Median Centered", x => x.St.MedianCov, 1);
            if (bad.Count > 0) t.Footnotes.Add($"{bad.Count} case(s) with a zero denominator were excluded.");
            if (Pr("MDCOV")) t.Footnotes.Add("The median-centered COV is the root mean square deviation from the median as a percentage of the median.");
        });
    }
}
