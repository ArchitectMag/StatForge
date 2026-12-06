using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>ACF, PACF and CCF: autocorrelation, partial autocorrelation and cross-correlation functions with charts.</summary>
public static class TimeSeriesProcedures
{
    public static void RegisterAll()
    {
        Session.Register("ACF", "Autocorrelations", Acf);
        Session.Register("PACF", "Partial Autocorrelations", Pacf);
        Session.Register("CCF", "Cross Correlations", Ccf);
    }

    internal sealed record SeriesOptions(bool Ln, int Diff, int SDiff, int Period);

    internal static SeriesOptions Options(Command c, string proc, int fallbackPeriod = 0)
    {
        bool ln = c.HasSub("LN");
        int diff = (int)(c.Sub("DIFF") is { } d ? (AdvancedRegression.Numbers(d.Tokens).FirstOrDefault(1)) : 0);
        int sdiff = (int)(c.Sub("SDIFF") is { } sd ? (AdvancedRegression.Numbers(sd.Tokens).FirstOrDefault(1)) : 0);
        int period = (int)(c.Sub("PERIOD") is { } pe ? AdvancedRegression.Numbers(pe.Tokens).FirstOrDefault(0) : fallbackPeriod);
        if (sdiff > 0 && period <= 1) throw new SyntaxException($"{proc}: seasonal differencing (SDIFF) needs /PERIOD greater than 1.");
        if (c.HasSub("SEASONAL")) throw new SyntaxException($"{proc}: /SEASONAL is not supported in this version.");
        return new SeriesOptions(ln, diff, sdiff, period);
    }

    /// <summary>The variable's values in case order with optional log transform and (seasonal) differencing.</summary>
    internal static double[] Series(Session s, Variable v, IReadOnlyList<int> rows, SeriesOptions o, string proc)
    {
        if (rows.Any(r => s.IsMissing(v, r))) throw new SyntaxException($"{proc}: {v.Name} has missing values; replace them first (Transform > Replace Missing Values).");
        var x = rows.Select(r => Num(s, v, r)).ToArray();
        if (o.Ln)
        {
            if (x.Any(a => a <= 0)) throw new SyntaxException($"{proc}: {v.Name} has nonpositive values, so the log transformation cannot be applied.");
            x = x.Select(a => M.Log(a)).ToArray();
        }
        for (int k = 0; k < o.Diff; k++) x = x.Skip(1).Select((a, i) => a - x[i]).ToArray();
        for (int k = 0; k < o.SDiff; k++) x = x.Skip(o.Period).Select((a, i) => a - x[i]).ToArray();
        return x;
    }

    internal static double[] Autocorrelations(double[] x, int maxLag)
    {
        int n = x.Length;
        double mean = x.Average(), c0 = x.Sum(a => (a - mean) * (a - mean));
        var r = new double[maxLag];
        for (int k = 1; k <= maxLag; k++)
        {
            double ck = 0;
            for (int t = 0; t + k < n; t++) ck += (x[t] - mean) * (x[t + k] - mean);
            r[k - 1] = ck / c0;
        }
        return r;
    }

    /// <summary>Partial autocorrelations from the autocorrelations by the Durbin-Levinson recursion.</summary>
    internal static double[] PartialAutocorrelations(double[] r)
    {
        int m = r.Length;
        var pacf = new double[m];
        var phi = new double[m + 1];
        var prev = new double[m + 1];
        for (int k = 1; k <= m; k++)
        {
            double num = r[k - 1], den = 1;
            for (int j = 1; j < k; j++) { num -= prev[j] * r[k - j - 1]; den -= prev[j] * r[j - 1]; }
            phi[k] = num / den;
            for (int j = 1; j < k; j++) phi[j] = prev[j] - phi[k] * prev[k - j];
            pacf[k - 1] = phi[k];
            Array.Copy(phi, prev, m + 1);
        }
        return pacf;
    }

    internal static string TransformNote(SeriesOptions o)
    {
        var parts = new List<string>();
        if (o.Ln) parts.Add("Natural log");
        if (o.Diff > 0) parts.Add($"Difference ({o.Diff})");
        if (o.SDiff > 0) parts.Add($"Seasonal Difference ({o.SDiff}, period {o.Period})");
        return parts.Count == 0 ? "" : "Transformations: " + string.Join(", ", parts);
    }

    private static ChartItem Correlogram(string title, string varName, IReadOnlyList<double> lags, IReadOnlyList<double> values, IReadOnlyList<double> upper, string yLabel)
    {
        var series = new List<XYSeries>
        {
            new("Coefficient", lags, values, XYStyle.Bars),
            new("Upper Confidence Limit", lags, upper, XYStyle.Dashed),
            new("Lower Confidence Limit", lags, upper.Select(u => -u).ToList(), XYStyle.Dashed),
        };
        return new ChartItem($"{title} {varName}", new XYChartSpec(series) { Title = varName, XLabel = "Lag Number", YLabel = yLabel, HideLegend = true });
    }

    private static void Acf(Session s, Command c, OutputProcedure p)
    {
        var vars = VarList.Resolve(s.Dataset, c.VariablesSpec());
        if (vars.Count == 0) throw new SyntaxException("ACF: no variables are specified.");
        RequireNumeric(vars, "ACF");
        var o = Options(c, "ACF", TimeSeriesUtilities.DefaultPeriod(s));
        int maxLag = (int)(c.Sub("MXAUTO") is { } mx ? AdvancedRegression.Numbers(mx.Tokens).FirstOrDefault(16) : 16);
        bool independent = c.Sub("SERROR")?.Has("IND") == true;
        bool alsoPacf = c.HasSub("PACF");
        ForEachGroup(s, p, g =>
        {
            foreach (var v in vars)
            {
                var x = Series(s, v, g.Rows, o, "ACF");
                int n = x.Length;
                int L = M.Min(maxLag, n - 1);
                if (L < 1) { p.Warn($"ACF: {v.Name} has too few cases."); continue; }
                var r = Autocorrelations(x, L);
                var t = p.Add(new PivotTable("Autocorrelations"));
                t.CornerLabels.Add("Lag");
                t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell("Box-Ljung Statistic", 3));
                t.Headers("Autocorrelation", "Std. Error(a)", "Value", "df", "Sig.(b)");
                double q = 0, cum = 0;
                var se = new double[L];
                for (int k = 1; k <= L; k++)
                {
                    se[k - 1] = independent ? M.Sqrt(1.0 / n) : M.Sqrt((1 + 2 * cum) / n);
                    cum += r[k - 1] * r[k - 1];
                    q += r[k - 1] * r[k - 1] / (n - k);
                    double Q = n * (n + 2) * q;
                    t.AddRow(k.ToString(), Cell.Num(r[k - 1], 3), Cell.Num(se[k - 1], 3), Cell.Num(Q, 3), Cell.Count(k), Cell.Sig(1 - ChiSquared.CDF(k, Q)));
                }
                t.Footnotes.Insert(0, $"Series: {v.DisplayName}");
                t.Footnotes.Add(independent ? "a. The underlying process assumed is independence (white noise)." : "a. The underlying process assumed is MA with the order equal to the lag number minus one. The Bartlett approximation is used.");
                t.Footnotes.Add("b. Based on the asymptotic chi-square approximation.");
                if (TransformNote(o) is { Length: > 0 } tn) t.Footnotes.Add(tn);
                var lags = Enumerable.Range(1, L).Select(k => (double)k).ToList();
                double z = Normal.InvCDF(0, 1, 0.975);
                p.Add(Correlogram("ACF", v.DisplayName, lags, r, se.Select(e => z * e).ToList(), "ACF"));
                if (alsoPacf) AddPacf(p, v, r, n, o);
            }
        });
    }

    private static void AddPacf(OutputProcedure p, Variable v, double[] r, int n, SeriesOptions o)
    {
        var pacf = PartialAutocorrelations(r);
        var t = p.Add(new PivotTable("Partial Autocorrelations"));
        t.CornerLabels.Add("Lag");
        t.Headers("Partial Autocorrelation", "Std. Error");
        double se = M.Sqrt(1.0 / n);
        for (int k = 0; k < pacf.Length; k++) t.AddRow((k + 1).ToString(), Cell.Num(pacf[k], 3), Cell.Num(se, 3));
        t.Footnotes.Add($"Series: {v.DisplayName}");
        if (TransformNote(o) is { Length: > 0 } tn) t.Footnotes.Add(tn);
        var lags = Enumerable.Range(1, pacf.Length).Select(k => (double)k).ToList();
        double z = Normal.InvCDF(0, 1, 0.975);
        p.Add(Correlogram("PACF", v.DisplayName, lags, pacf, lags.Select(_ => z * se).ToList(), "Partial ACF"));
    }

    private static void Pacf(Session s, Command c, OutputProcedure p)
    {
        var vars = VarList.Resolve(s.Dataset, c.VariablesSpec());
        if (vars.Count == 0) throw new SyntaxException("PACF: no variables are specified.");
        RequireNumeric(vars, "PACF");
        var o = Options(c, "PACF", TimeSeriesUtilities.DefaultPeriod(s));
        int maxLag = (int)(c.Sub("MXAUTO") is { } mx ? AdvancedRegression.Numbers(mx.Tokens).FirstOrDefault(16) : 16);
        ForEachGroup(s, p, g =>
        {
            foreach (var v in vars)
            {
                var x = Series(s, v, g.Rows, o, "PACF");
                int L = M.Min(maxLag, x.Length - 1);
                if (L < 1) { p.Warn($"PACF: {v.Name} has too few cases."); continue; }
                AddPacf(p, v, Autocorrelations(x, L), x.Length, o);
            }
        });
    }

    /// <summary>Cross-correlation of x at time t with y at time t + lag (negative lags: y leads).</summary>
    internal static double CrossCorrelation(double[] x, double[] y, int lag)
    {
        int n = x.Length;
        double mx = x.Average(), my = y.Average();
        double sx = M.Sqrt(x.Sum(a => (a - mx) * (a - mx)) / n), sy = M.Sqrt(y.Sum(a => (a - my) * (a - my)) / n);
        double c = 0;
        for (int t = 0; t < n; t++)
        {
            int u = t + lag;
            if (u < 0 || u >= n) continue;
            c += (x[t] - mx) * (y[u] - my);
        }
        return c / n / (sx * sy);
    }

    private static void Ccf(Session s, Command c, OutputProcedure p)
    {
        var spec = c.VariablesSpec();
        var (left, right, _) = spec.Any(t => t.Is("WITH")) ? VarList.SplitAt(s.Dataset, spec, "WITH") : (VarList.Resolve(s.Dataset, spec), new List<Variable>(), new List<Token>());
        var pairs = new List<(Variable, Variable)>();
        if (right.Count > 0) foreach (var a in left) foreach (var b in right) pairs.Add((a, b));
        else for (int i = 0; i < left.Count; i++) for (int j = i + 1; j < left.Count; j++) pairs.Add((left[i], left[j]));
        if (pairs.Count == 0) throw new SyntaxException("CCF: specify at least two series.");
        RequireNumeric(left.Concat(right), "CCF");
        var o = Options(c, "CCF", TimeSeriesUtilities.DefaultPeriod(s));
        int maxLag = (int)(c.Sub("MXCROSS") is { } mx ? AdvancedRegression.Numbers(mx.Tokens).FirstOrDefault(7) : 7);
        ForEachGroup(s, p, g =>
        {
            foreach (var (a, b) in pairs)
            {
                var x = Series(s, a, g.Rows, o, "CCF");
                var y = Series(s, b, g.Rows, o, "CCF");
                int n = x.Length;
                int L = M.Min(maxLag, n - 2);
                var t = p.Add(new PivotTable("Cross Correlations"));
                t.CornerLabels.Add("Lag");
                t.Headers("Cross Correlation", "Std. Error(a)");
                var lags = new List<double>();
                var vals = new List<double>();
                var lim = new List<double>();
                double z = Normal.InvCDF(0, 1, 0.975);
                for (int k = -L; k <= L; k++)
                {
                    double r = CrossCorrelation(x, y, k), se = M.Sqrt(1.0 / (n - M.Abs(k)));
                    t.AddRow(k.ToString(), Cell.Num(r, 3), Cell.Num(se, 3));
                    lags.Add(k); vals.Add(r); lim.Add(z * se);
                }
                t.Footnotes.Insert(0, $"Series Pair: {a.DisplayName} with {b.DisplayName}");
                t.Footnotes.Add("a. Based on the assumption that the series are not cross correlated and that one of the series is white noise.");
                if (TransformNote(o) is { Length: > 0 } tn) t.Footnotes.Add(tn);
                p.Add(Correlogram("CCF", $"{a.DisplayName} with {b.DisplayName}", lags, vals, lim, "CCF"));
            }
        });
    }
}
