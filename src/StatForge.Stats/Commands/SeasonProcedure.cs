using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// SEASON: classical seasonal decomposition (Census method I, ratio-to-moving-average). Saves the error (ERR), seasonally
/// adjusted series (SAS), seasonal factors (SAF) and smoothed trend-cycle (STC).
/// </summary>
public static class SeasonProcedure
{
    public static void RegisterAll() => Session.Register("SEASON", "Seasonal Decomposition", Season);

    internal sealed record Decomposition(double[] MovingAverage, double[] Factors, double[] Saf, double[] Sas, double[] Stc, double[] Err);

    /// <summary>Moving average of span <paramref name="period"/>: centered 2 x p for even periods unless <paramref name="equal"/>.</summary>
    internal static double[] MovingAverage(double[] x, int period, bool equal)
    {
        int n = x.Length;
        var ma = Enumerable.Repeat(double.NaN, n).ToArray();
        if (period % 2 == 1)
        {
            int k = period / 2;
            for (int t = k; t < n - k; t++) ma[t] = x.Skip(t - k).Take(period).Average();
        }
        else if (equal)
        {
            int k = period / 2;
            for (int t = k; t + k - 1 < n; t++) ma[t] = x.Skip(t - k).Take(period).Average();
        }
        else
        {
            int k = period / 2;
            for (int t = k; t < n - k; t++)
            {
                double sum = 0.5 * x[t - k] + 0.5 * x[t + k];
                for (int j = t - k + 1; j < t + k; j++) sum += x[j];
                ma[t] = sum / period;
            }
        }
        return ma;
    }

    /// <summary>Trend-cycle: 3 x 3 moving average (weights 1 2 3 2 1) with shorter symmetric averages at the ends.</summary>
    internal static double[] Smooth(double[] x)
    {
        int n = x.Length;
        var y = new double[n];
        for (int t = 0; t < n; t++)
        {
            int k = M.Min(2, M.Min(t, n - 1 - t));
            y[t] = k switch
            {
                2 => (x[t - 2] + 2 * x[t - 1] + 3 * x[t] + 2 * x[t + 1] + x[t + 2]) / 9,
                1 => (x[t - 1] + x[t] + x[t + 1]) / 3,
                _ => x[t],
            };
        }
        return y;
    }

    internal static Decomposition Decompose(double[] x, int period, bool multiplicative, bool equal)
    {
        int n = x.Length;
        var ma = MovingAverage(x, period, equal);
        var sums = new double[period];
        var counts = new int[period];
        for (int t = 0; t < n; t++)
        {
            if (double.IsNaN(ma[t])) continue;
            sums[t % period] += multiplicative ? x[t] / ma[t] : x[t] - ma[t];
            counts[t % period]++;
        }
        var f = sums.Select((v, j) => v / counts[j]).ToArray();
        double avg = f.Average();
        f = f.Select(v => multiplicative ? v / avg : v - avg).ToArray();
        var saf = Enumerable.Range(0, n).Select(t => f[t % period]).ToArray();
        var sas = x.Select((v, t) => multiplicative ? v / saf[t] : v - saf[t]).ToArray();
        var stc = Smooth(sas);
        var err = sas.Select((v, t) => multiplicative ? v / stc[t] : v - stc[t]).ToArray();
        return new Decomposition(ma, f, saf, sas, stc, err);
    }

    private static void Season(Session s, Command c, OutputProcedure p)
    {
        const string proc = "SEASON";
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        if (spec.Count > 0 && spec[0].Is("VARIABLES")) spec = spec.SkipWhile(t => t.Is("VARIABLES") || t.IsPunct("=")).ToList();
        var vars = VarList.Resolve(ds, spec);
        if (vars.Count == 0) throw new SyntaxException($"{proc}: specify at least one variable.");
        RequireNumeric(vars, proc);
        if (c.HasSub("APPLY")) throw new SyntaxException($"{proc}: /APPLY is not supported in this version.");
        int period = (int)(c.Sub("PERIOD") is { } pe ? AdvancedRegression.Numbers(pe.Tokens).FirstOrDefault(0) : TimeSeriesUtilities.DefaultPeriod(s));
        if (period < 2) throw new SyntaxException($"{proc}: specify /PERIOD (the length of the seasonal cycle, at least 2), or define dates with DATE or TSET PERIOD.");
        bool multiplicative = c.Sub("MODEL")?.Has("ADDITIVE") != true;
        bool equal = c.Sub("MA")?.Has("EQUAL") == true;
        var rows = s.Groups().SelectMany(g => g.Rows).OrderBy(r => r).ToList();
        if (rows.Count < 2 * period) throw new SyntaxException($"{proc}: at least two complete cycles ({2 * period} cases) are needed.");

        var desc = p.Add(new PivotTable("Model Description"));
        desc.Headers("Value");
        desc.AddRow("Model Type", Cell.Of(multiplicative ? "Multiplicative" : "Additive"));
        desc.AddRow("Length of Seasonal Period", Cell.Count(period));
        desc.AddRow("Computing Method of Moving Averages", Cell.Of(period % 2 == 1 || equal ? $"Span equal to the periodicity" : "Span equal to the periodicity plus 1 and endpoints weighted by 0.5"));

        var cols = new List<(string, string, double[], int)>();
        int idx = 1;
        while (new[] { "ERR", "SAS", "SAF", "STC" }.Any(stem => ds.Find($"{stem}_{idx}") != null)) idx++;
        foreach (var v in vars)
        {
            if (rows.Any(r => s.IsMissing(v, r))) throw new SyntaxException($"{proc}: {v.Name} has missing values; replace them first (Transform > Replace Missing Values).");
            var x = rows.Select(r => Num(s, v, r)).ToArray();
            if (multiplicative && x.Any(a => a <= 0)) throw new SyntaxException($"{proc}: {v.Name} has nonpositive values; use /MODEL=ADDITIVE.");
            var d = Decompose(x, period, multiplicative, equal);
            var t = p.Add(new PivotTable($"Seasonal Factors: {v.DisplayName}"));
            t.Headers(multiplicative ? "Seasonal Factor (%)" : "Seasonal Factor");
            for (int j = 0; j < period; j++) t.AddRow((j + 1).ToString(), Cell.Num(multiplicative ? 100 * d.Factors[j] : d.Factors[j], 3));
            t.Footnotes.Add($"Period 1 is the first case. Model: {(multiplicative ? "Multiplicative" : "Additive")}.");

            double[] Col(double[] a)
            {
                var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                for (int i = 0; i < rows.Count; i++) col[rows[i]] = a[i];
                return col;
            }
            int dec = Dec(v, 3);
            string m = multiplicative ? "MUL" : "ADD";
            string cen = period % 2 == 1 || equal ? "EQU" : "CEN";
            cols.Add(($"ERR_{idx}", $"Error for {v.Name} from SEASON, MOD_{idx}, {m} {cen} {period}", Col(d.Err), dec));
            cols.Add(($"SAS_{idx}", $"Seas adj ser for {v.Name} from SEASON, MOD_{idx}, {m} {cen} {period}", Col(d.Sas), dec));
            cols.Add(($"SAF_{idx}", $"Seas factors for {v.Name} from SEASON, MOD_{idx}, {m} {cen} {period}", Col(d.Saf), dec));
            cols.Add(($"STC_{idx}", $"Trend-cycle for {v.Name} from SEASON, MOD_{idx}, {m} {cen} {period}", Col(d.Stc), dec));
            idx++;
        }
        ClassifyProcedures.SaveColumns(s, proc, cols);
        var nv = p.Add(new PivotTable("Created Series"));
        nv.Headers("Label");
        foreach (var (name, label, _, _) in cols) nv.AddRow(name, Cell.Of(label));
    }
}
