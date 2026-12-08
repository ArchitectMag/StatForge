using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// EXSMOOTH: exponential smoothing with no, linear (Holt), exponential or damped trend and no, additive or multiplicative
/// seasonality (Gardner's recursions). Parameters can be fixed or chosen by a grid search on the sum of squared one-step errors.
/// </summary>
public static class ExsmoothProcedure
{
    public static void RegisterAll() => Session.Register("EXSMOOTH", "Exponential Smoothing", Exsmooth);

    public sealed record EsState(double Level, double Trend, double[] Seasonal);

    public sealed record EsResult(double[] Fit, double Sse, EsState Final);

    /// <summary>
    /// One-step forecasts for the series. <paramref name="seasonal"/> holds the initial factor for each position of the cycle,
    /// indexed by case number modulo the period. For an exponential trend, <c>Trend</c> is the growth ratio.
    /// </summary>
    public static EsResult Smooth(double[] x, char trend, char season, int period, double alpha, double gamma, double delta, double phi, EsState initial)
    {
        double s = initial.Level, b = initial.Trend;
        var idx = initial.Seasonal.ToArray();
        var fit = new double[x.Length];
        double sse = 0;
        for (int t = 0; t < x.Length; t++)
        {
            double sea = season == 'N' ? 0 : idx[t % period];
            double baseF = trend switch { 'L' => s + b, 'E' => s * b, 'D' => s + phi * b, _ => s };
            fit[t] = season switch { 'M' => baseF * sea, 'A' => baseF + sea, _ => baseF };
            double e = x[t] - fit[t];
            sse += e * e;
            double xs = season switch { 'M' => x[t] / sea, 'A' => x[t] - sea, _ => x[t] };
            double sNew = alpha * xs + (1 - alpha) * baseF;
            b = trend switch
            {
                'L' => gamma * (sNew - s) + (1 - gamma) * b,
                'E' => gamma * (sNew / s) + (1 - gamma) * b,
                'D' => gamma * (sNew - s) + (1 - gamma) * phi * b,
                _ => b,
            };
            if (season == 'A') idx[t % period] = delta * (x[t] - sNew) + (1 - delta) * sea;
            else if (season == 'M') idx[t % period] = delta * (x[t] / sNew) + (1 - delta) * sea;
            s = sNew;
        }
        return new EsResult(fit, sse, new EsState(s, b, idx));
    }

    /// <summary>The h-step forecast (h ≥ 1) from the state after the last of <paramref name="n"/> cases.</summary>
    public static double Forecast(EsState st, char trend, char season, int period, double phi, int n, int h)
    {
        double damp = 0;
        for (int i = 1; i <= h; i++) damp += M.Pow(phi, i);
        double baseF = trend switch { 'L' => st.Level + h * st.Trend, 'E' => st.Level * M.Pow(st.Trend, h), 'D' => st.Level + damp * st.Trend, _ => st.Level };
        if (season == 'N') return baseF;
        double sea = st.Seasonal[(n + h - 1) % period];
        return season == 'M' ? baseF * sea : baseF + sea;
    }

    /// <summary>Initial state computed from the data: seasonal factors from a ratio (difference) to moving average decomposition,
    /// then level and trend from a straight line (log line for an exponential trend) fitted to the seasonally adjusted series.</summary>
    public static EsState InitialState(double[] x, char trend, char season, int period, double[]? factors)
    {
        int n = x.Length;
        var idx = new double[M.Max(period, 1)];
        var adj = x.ToArray();
        if (season != 'N')
        {
            var f = factors ?? SeasonProcedure.Decompose(x, period, season == 'M', false).Factors;
            for (int j = 0; j < period; j++) idx[j] = f[j];
            adj = x.Select((v, t) => season == 'M' ? v / idx[t % period] : v - idx[t % period]).ToArray();
        }
        if (trend == 'N') return new EsState(adj.Average(), 0, idx);
        var y = trend == 'E' ? adj.Select(v => M.Log(v)).ToArray() : adj;
        double tm = (n + 1) / 2.0, ym = y.Average(), sxy = 0, sxx = 0;
        for (int t = 0; t < n; t++) { sxy += (t + 1 - tm) * (y[t] - ym); sxx += (t + 1 - tm) * (t + 1 - tm); }
        double slope = sxx > 0 ? sxy / sxx : 0, intercept = ym - slope * tm;
        return trend == 'E' ? new EsState(M.Exp(intercept), M.Exp(slope), idx) : new EsState(intercept, slope, idx);
    }

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase) { ["SINGLE"] = "NN", ["HOLT"] = "LN", ["WINTERS"] = "LM" };

    private static string ModelName(char trend, char season) =>
        (trend switch { 'L' => "Linear trend", 'E' => "Exponential trend", 'D' => "Damped trend", _ => "No trend" }) + ", " +
        (season switch { 'A' => "additive seasonality", 'M' => "multiplicative seasonality", _ => "no seasonality" });

    /// <summary>The values of a parameter: GRID(start, end, step), GRID with its default grid, a list of values or the default 0.1.</summary>
    private static List<double> Values(Command c, string name, (double, double, double) defaultGrid)
    {
        var sub = c.Sub(name);
        if (sub == null) return [0.1];
        var nums = AdvancedRegression.Numbers(sub.Tokens);
        List<double> list;
        if (sub.Has("GRID"))
        {
            var (a, b, step) = nums.Count switch
            {
                0 => defaultGrid,
                3 => (nums[0], nums[1], nums[2]),
                _ => throw new SyntaxException($"EXSMOOTH: /{name}=GRID takes (start, end, increment)."),
            };
            if (step <= 0 || b < a) throw new SyntaxException($"EXSMOOTH: the /{name} grid needs an end at least as large as its start and a positive increment.");
            list = [];
            for (int k = 0; a + k * step <= b + 1e-9; k++) list.Add(M.Round(a + k * step, 10));
        }
        else list = nums;
        if (list.Count == 0) throw new SyntaxException($"EXSMOOTH: give a value for /{name}.");
        if (list.Any(v => v < 0 || v > 1)) throw new SyntaxException($"EXSMOOTH: /{name} values must be between 0 and 1.");
        return list;
    }

    private static void Exsmooth(Session s, Command c, OutputProcedure p)
    {
        const string proc = "EXSMOOTH";
        var ds = s.Dataset;
        var spec = c.Sub("VARIABLES") is { } vs && c.Main.Tokens.Count == 0 ? vs.Tokens.Where(t => !t.IsPunct("=")).ToList() : c.VariablesSpec();
        var vars = VarList.Resolve(ds, spec);
        if (vars.Count == 0) throw new SyntaxException($"{proc}: specify at least one series.");
        RequireNumeric(vars, proc);
        if (c.HasSub("APPLY")) throw new SyntaxException($"{proc}: /APPLY is not supported in this version.");

        string model = "NN";
        if (c.Sub("MODEL") is { } ms && ms.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Identifier) is { Kind: TokenKind.Identifier } mt)
            model = Aliases.TryGetValue(mt.Text, out var alias) ? alias : mt.Text.ToUpperInvariant();
        if (model.Length != 2 || "NLED".IndexOf(model[0]) < 0 || "NAM".IndexOf(model[1]) < 0)
            throw new SyntaxException($"{proc}: unknown /MODEL {model}; use NN, NA, NM, LN, LA, LM, EN, EA, EM, DN, DA, DM, SINGLE, HOLT or WINTERS.");
        char trend = model[0], season = model[1];
        int period = (int)(c.Sub("PERIOD") is { } pe ? AdvancedRegression.Numbers(pe.Tokens).FirstOrDefault(0) : TimeSeriesUtilities.DefaultPeriod(s));
        if (season != 'N' && period < 2) throw new SyntaxException($"{proc}: a seasonal model needs /PERIOD (at least 2), or dates defined with DATE or TSET PERIOD.");
        if (season == 'N') period = 1;

        var alphas = Values(c, "ALPHA", (0, 1, 0.1));
        List<double> gammas = trend == 'N' ? [0.0] : Values(c, "GAMMA", (0, 1, 0.2));
        List<double> deltas = season == 'N' ? [0.0] : Values(c, "DELTA", (0, 1, 0.2));
        List<double> phis = trend == 'D' ? Values(c, "PHI", (0.1, 0.9, 0.2)) : [1.0];
        if (trend == 'D' && phis.Any(v => v == 0 || v == 1)) throw new SyntaxException($"{proc}: /PHI must be strictly between 0 and 1.");

        double[]? factors = null;
        if (season != 'N' && c.Sub("SEASFACT") is { } sf)
        {
            var nums = AdvancedRegression.Numbers(sf.Tokens);
            if (nums.Count == 0)
            {
                var fv = VarList.Resolve(ds, sf.Tokens.Where(t => !t.IsPunct("=")).ToList());
                if (fv.Count != 1) throw new SyntaxException($"{proc}: /SEASFACT takes a variable or a list of {period} factors.");
                RequireNumeric(fv, proc);
                nums = ForecastSupport.SeriesRows(s).Take(period).Select(r => Num(s, fv[0], r)).ToList();
            }
            if (nums.Count != period || nums.Any(double.IsNaN)) throw new SyntaxException($"{proc}: /SEASFACT needs {period} seasonal factors.");
            factors = nums.ToArray();
        }
        List<double>? initial = null;
        if (c.Sub("INITIAL") is { } ini && !ini.Has("CALCULATE"))
        {
            initial = AdvancedRegression.Numbers(ini.Tokens);
            if (initial.Count != 2) throw new SyntaxException($"{proc}: /INITIAL takes CALCULATE or (level, trend).");
        }

        var rows = ForecastSupport.SeriesRows(s);
        int n = rows.Count;
        if (n < 2 || (season != 'N' && n < 2 * period)) throw new SyntaxException($"{proc}: too few cases{(season != 'N' ? $"; at least two complete cycles ({2 * period} cases) are needed" : "")}.");
        int endRow = ForecastSupport.ForecastEnd(s, rows[^1]);
        int idx = ForecastSupport.NextIndex(ds, "FIT", "ERR");
        var cols = new List<(string, string, double[], int)>();

        foreach (var v in vars)
        {
            if (rows.Any(r => s.IsMissing(v, r))) throw new SyntaxException($"{proc}: {v.Name} has missing values; replace them first (Transform > Replace Missing Values).");
            var x = rows.Select(r => Num(s, v, r)).ToArray();
            if ((season == 'M' || trend == 'E') && x.Any(a => a <= 0)) throw new SyntaxException($"{proc}: {v.Name} has nonpositive values, which a multiplicative season or an exponential trend cannot model.");
            var init = InitialState(x, trend, season, period, factors);
            if (initial != null) init = init with { Level = initial[0], Trend = trend == 'N' ? 0 : initial[1] };

            var results = new List<(double A, double G, double D, double P, EsResult R)>();
            foreach (var a in alphas)
                foreach (var g in gammas)
                    foreach (var d in deltas)
                        foreach (var ph in phis)
                            results.Add((a, g, d, ph, Smooth(x, trend, season, period, a, g, d, ph, init)));
            var best = results.MinBy(r => r.R.Sse);

            var md = p.Add(new PivotTable($"Model Description: {v.DisplayName}"));
            md.Headers("Value");
            md.AddRow("Series", Cell.Of(v.DisplayName));
            md.AddRow("Model", Cell.Of(ModelName(trend, season)));
            if (season != 'N') md.AddRow("Seasonal Period", Cell.Count(period));
            md.AddRow("Number of Cases", Cell.Count(n));
            md.AddRow("Initial Values", Cell.Of(initial != null ? "User specified" : "Calculated from the data"));

            int dec = Dec(v, 3);
            var st = p.Add(new PivotTable($"Initial Smoothing State: {v.DisplayName}"));
            st.Headers("Value");
            st.AddRow("Level", Cell.Num(init.Level, dec));
            if (trend != 'N') st.AddRow(trend == 'E' ? "Trend (ratio)" : "Trend", Cell.Num(init.Trend, dec));
            if (season != 'N')
                for (int j = 0; j < period; j++) st.AddRow($"Seasonal Factor {j + 1}", Cell.Num(init.Seasonal[j], dec));

            var names = new List<string> { "Alpha (Level)" };
            if (trend != 'N') names.Add("Gamma (Trend)");
            if (season != 'N') names.Add("Delta (Season)");
            if (trend == 'D') names.Add("Phi (Trend Modification)");
            double[] Params((double A, double G, double D, double P, EsResult R) r)
            {
                var list = new List<double> { r.A };
                if (trend != 'N') list.Add(r.G);
                if (season != 'N') list.Add(r.D);
                if (trend == 'D') list.Add(r.P);
                return list.ToArray();
            }
            if (results.Count > 1)
            {
                var top = p.Add(new PivotTable($"Smallest Sums of Squared Errors: {v.DisplayName}"));
                top.Headers([.. names, "Sums of Squared Errors"]);
                foreach (var (r, rank) in results.OrderBy(r => r.R.Sse).Take(10).Select((r, k) => (r, k + 1)))
                    top.AddRow(rank.ToString(), [.. Params(r).Select(a => Cell.Num(a, 3)), Cell.Num(r.R.Sse, 3)]);
            }
            var sp = p.Add(new PivotTable($"Smoothing Parameters: {v.DisplayName}"));
            sp.Headers("Value");
            var bp = Params(best);
            for (int j = 0; j < names.Count; j++) sp.AddRow(names[j], Cell.Num(bp[j], 3));
            sp.AddRow("Sums of Squared Errors", Cell.Num(best.R.Sse, 3));
            sp.AddRow("df error", Cell.Count(n - names.Count));
            if (results.Count > 1) sp.Footnotes.Add("Parameters with the smallest sum of squared errors among the grid values.");

            // FIT_ and ERR_ over the estimation period and forecasts after it.
            var fit = Enumerable.Repeat(double.NaN, endRow + 1).ToArray();
            var err = Enumerable.Repeat(double.NaN, endRow + 1).ToArray();
            for (int i = 0; i < n; i++) { fit[rows[i]] = best.R.Fit[i]; err[rows[i]] = x[i] - best.R.Fit[i]; }
            for (int r = rows[^1] + 1, h = 1; r <= endRow; r++, h++) fit[r] = Forecast(best.R.Final, trend, season, period, best.P, n, h);
            string tag = $"{model} A {best.A:0.###}" + (trend != 'N' ? $" G {best.G:0.###}" : "") + (season != 'N' ? $" D {best.D:0.###}" : "") + (trend == 'D' ? $" P {best.P:0.###}" : "");
            cols.Add(($"FIT_{idx}", $"Fit for {v.Name} from EXSMOOTH, MOD_{idx} {tag}", fit, dec));
            cols.Add(($"ERR_{idx}", $"Error for {v.Name} from EXSMOOTH, MOD_{idx} {tag}", err, dec));
            idx++;
        }
        ForecastSupport.Save(s, "Exponential Smoothing", endRow + 1, cols);
        if (ForecastSupport.SaveEnabled(s))
        {
            var nv = p.Add(new PivotTable("Created Series"));
            nv.Headers("Label");
            foreach (var (name, label, _, _) in cols) nv.AddRow(name, Cell.Of(label));
        }
    }
}
