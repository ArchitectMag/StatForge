using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>DATE, TSET, TSHOW, TSPLOT and CASEPLOT: date variables, time series settings and sequence charts.</summary>
public static class TimeSeriesUtilities
{
    private const string PeriodKey = "TSET.PERIOD", DatePeriodKey = "DATE.PERIOD";

    public static void RegisterAll()
    {
        Session.Register("DATE", "Define Dates", Date, silent: true);
        Session.Register("TSET", "Time Series Settings", Tset, silent: true);
        Session.Register("TSHOW", "Time Series Settings", Tshow);
        Session.Register("TSPLOT", "Sequence Charts", Tsplot);
        Session.Register("CASEPLOT", "Case Plots", Caseplot);
    }

    /// <summary>The periodicity from TSET PERIOD, or else from DATE; 0 when neither is defined.</summary>
    public static int DefaultPeriod(Session s)
    {
        if (s.Settings.TryGetValue(PeriodKey, out var p) && int.TryParse(p, out int v) && v > 1) return v;
        if (s.Settings.TryGetValue(DatePeriodKey, out var d) && int.TryParse(d, out int dv) && dv > 1) return dv;
        return 0;
    }

    // ---- DATE ---------------------------------------------------------------------------------------

    internal sealed record DateUnit(string Key, string Var, int Period, double Start, bool ZeroBased);

    private static readonly string[] Order = ["YEAR", "QUARTER", "MONTH", "WEEK", "DAY", "HOUR", "MINUTE", "SECOND", "CYCLE", "OBS"];
    private static readonly string[] Months = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];

    private static string Canonical(string word)
    {
        string w = word.ToUpperInvariant();
        return w switch
        {
            "Y" => "YEAR", "Q" => "QUARTER", "M" => "MONTH", "W" => "WEEK", "D" => "DAY", "H" => "HOUR", "MI" => "MINUTE", "S" => "SECOND", "C" => "CYCLE", "O" => "OBS",
            _ => Order.FirstOrDefault(o => o == w) ?? throw new SyntaxException($"DATE: unknown keyword {word}."),
        };
    }

    /// <summary>Parses the DATE keywords with their starting values and periodicities.</summary>
    internal static List<DateUnit> ParseDate(IReadOnlyList<Token> tokens)
    {
        var raw = new List<(string Key, List<double> Nums)>();
        foreach (var t in tokens)
        {
            if (t.Kind == TokenKind.Identifier) raw.Add((Canonical(t.Text), []));
            else if (t.Kind == TokenKind.Number && raw.Count > 0) raw[^1].Nums.Add(t.Number);
        }
        if (raw.Count == 0) throw new SyntaxException("DATE: specify at least one date keyword, e.g. DATE YEAR 1990 MONTH 1.");
        for (int i = 1; i < raw.Count; i++)
            if (Array.IndexOf(Order, raw[i].Key) <= Array.IndexOf(Order, raw[i - 1].Key)) throw new SyntaxException("DATE: keywords must go from the highest to the lowest order (YEAR, QUARTER, MONTH, WEEK, DAY, HOUR, MINUTE, SECOND or CYCLE, OBS).");
        var units = new List<DateUnit>();
        for (int i = 0; i < raw.Count; i++)
        {
            var (key, nums) = raw[i];
            string prev = i > 0 ? raw[i - 1].Key : "";
            int period = key switch
            {
                "YEAR" or "CYCLE" => 0,
                "QUARTER" => 4,
                "MONTH" => prev == "QUARTER" ? 3 : 12,
                "WEEK" => 52,
                "DAY" => prev == "WEEK" ? 7 : 0,
                "HOUR" => 24,
                "MINUTE" or "SECOND" => 60,
                _ => 0,
            };
            if (nums.Count > 1) period = (int)nums[1];
            if (i > 0 && period <= 0) throw new SyntaxException($"DATE: give the periodicity of {key}, e.g. {key} 1 {(key == "DAY" ? 5 : 10)}.");
            if (key is "YEAR" or "CYCLE" && i > 0) throw new SyntaxException($"DATE: {key} must be the first keyword.");
            bool zero = key is "HOUR" or "MINUTE" or "SECOND";
            double start = nums.Count > 0 ? nums[0] : zero ? 0 : 1;
            if (i > 0 && (start < (zero ? 0 : 1) || start > (zero ? period - 1 : period))) throw new SyntaxException($"DATE: the starting value of {key} is outside its range.");
            units.Add(new DateUnit(key, key + "_", period, start, zero));
        }
        return units;
    }

    /// <summary>Values of the date variables for <paramref name="n"/> cases: the lowest unit counts up and carries into the higher ones.</summary>
    internal static double[][] DateValues(List<DateUnit> units, int n)
    {
        var cur = units.Select(u => u.Start).ToArray();
        var cols = units.Select(_ => new double[n]).ToArray();
        for (int i = 0; i < n; i++)
        {
            for (int k = 0; k < units.Count; k++) cols[k][i] = cur[k];
            for (int k = units.Count - 1; k >= 0; k--)
            {
                cur[k]++;
                var u = units[k];
                if (u.Period <= 0 || k == 0) break;
                double max = u.ZeroBased ? u.Period - 1 : u.Period;
                if (cur[k] <= max) break;
                cur[k] = u.ZeroBased ? 0 : 1;
            }
        }
        return cols;
    }

    internal static string DateLabel(List<DateUnit> units, double[] values)
    {
        string F(double v) => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        int yi = units.FindIndex(u => u.Key == "YEAR"), qi = units.FindIndex(u => u.Key == "QUARTER"), mi = units.FindIndex(u => u.Key == "MONTH");
        if (yi == 0 && units.Count == 2 && qi == 1) return $"Q{F(values[1])} {F(values[0])}";
        if (yi == 0 && units.Count == 2 && mi == 1 && units[1].Period == 12) return $"{Months[(int)values[1] - 1]} {F(values[0])}";
        return string.Join(" ", units.Select((u, k) => u.ZeroBased ? values[k].ToString("00", System.Globalization.CultureInfo.InvariantCulture) : F(values[k])));
    }

    private static void Date(Session s, Command c, OutputProcedure p)
    {
        var tokens = c.Main.Tokens.Concat(c.Subcommands.SelectMany(sc => sc.Tokens)).ToList();
        var units = ParseDate(tokens);
        var ds = s.Dataset;
        int n = ds.CaseCount;
        var values = DateValues(units, n);
        var labels = Enumerable.Range(0, n).Select(i => DateLabel(units, units.Select((_, k) => values[k][i]).ToArray())).ToList();
        s.Editor.Transform("Define Dates", () =>
        {
            foreach (var name in Order.Select(o => o + "_").Append("DATE_"))
                if (ds.Find(name) is { } old) ds.RemoveVariable(ds.IndexOf(old.Name));
            for (int k = 0; k < units.Count; k++)
            {
                var u = units[k];
                string label = u.Period > 0 ? $"{u.Key}, period {u.Period}" : $"{u.Key}, not periodic";
                ds.InsertVariable(ds.VariableCount, new Variable(u.Var) { Label = label, Decimals = 0, Measure = MeasureLevel.Ordinal }, new NumericColumn(values[k]));
            }
            var dv = new Variable("DATE_", VariableType.String) { Label = "Date.  Format:  " + string.Join(" ", units.Select(u => u.Key)), Width = M.Max(8, labels.DefaultIfEmpty("").Max(l => l.Length)) };
            ds.InsertVariable(ds.VariableCount, dv, new StringColumn(labels));
        });
        int period = units.Count > 1 ? units[^1].Period : 0;
        s.Settings[DatePeriodKey] = period.ToString();
        s.Settings["DATE.SPEC"] = string.Join(" ", units.Select(u => u.Key));
        s.Settings["DATE.RAW"] = string.Join(" ", tokens.Select(t => t.Text));
    }

    // ---- TSET / TSHOW -------------------------------------------------------------------------------

    private static readonly string[] TsetKeys = ["PERIOD", "MXAUTO", "MXCROSS", "MXNEWVARS", "MXPREDICT", "CIN", "TOLER", "CNVERGE", "ACFSE", "MISSING", "NEWVAR", "PRINT", "ID", "CONSTANT"];

    private static void Tset(Session s, Command c, OutputProcedure p)
    {
        void Set(string key, IReadOnlyList<Token> args)
        {
            key = key.ToUpperInvariant();
            if (key == "DEFAULT") { foreach (var k in TsetKeys) s.Settings.Remove("TSET." + k); return; }
            if (key == "NOCONSTANT") { s.Settings["TSET.CONSTANT"] = "NO"; return; }
            if (key == "CONSTANT") { s.Settings["TSET.CONSTANT"] = "YES"; return; }
            if (key is "BRIEF" or "DETAILED") { s.Settings["TSET.PRINT"] = key; return; }
            if (!TsetKeys.Contains(key)) throw new SyntaxException($"TSET: unknown setting {key}.");
            var value = args.Where(t => !t.IsPunct("=")).Select(t => t.Text).FirstOrDefault();
            if (value == null) throw new SyntaxException($"TSET: give a value for {key}.");
            if (key == "PERIOD" && (!int.TryParse(value, out int pv) || pv < 1)) throw new SyntaxException("TSET: PERIOD must be a positive integer.");
            s.Settings["TSET." + key] = value.ToUpperInvariant();
        }
        // Both "TSET PERIOD=12 MXAUTO=20" and "TSET /PERIOD=12 /MXAUTO=20".
        var main = c.Main.Tokens;
        for (int i = 0; i < main.Count; i++)
        {
            if (main[i].Kind != TokenKind.Identifier) continue;
            var args = new List<Token>();
            int j = i + 1;
            for (; j < main.Count && !(main[j].Kind == TokenKind.Identifier && !main[j - 1].IsPunct("=") && (j + 1 >= main.Count || main[j + 1].IsPunct("=") || TsetKeys.Contains(main[j].Text.ToUpperInvariant()) || main[j].Is("DEFAULT"))); j++) args.Add(main[j]);
            Set(main[i].Text, args);
            i = j - 1;
        }
        foreach (var sub in c.Subcommands) Set(sub.Name, sub.Tokens);
    }

    private static void Tshow(Session s, Command c, OutputProcedure p)
    {
        var t = p.Add(new PivotTable("Time Series Settings"));
        t.Headers("Value");
        string Get(string k, string def) => s.Settings.TryGetValue("TSET." + k, out var v) ? v : def;
        int period = DefaultPeriod(s);
        t.AddRow("Periodicity", Cell.Of(period > 1 ? period.ToString() : "None"));
        t.AddRow("Dates", Cell.Of(s.Settings.TryGetValue("DATE.SPEC", out var spec) ? spec : "None"));
        t.AddRow("Maximum Lags for Autocorrelations (MXAUTO)", Cell.Of(Get("MXAUTO", "16")));
        t.AddRow("Maximum Lags for Cross-Correlations (MXCROSS)", Cell.Of(Get("MXCROSS", "7")));
        t.AddRow("Standard Error Method for ACF (ACFSE)", Cell.Of(Get("ACFSE", "IND")));
        t.AddRow("Confidence Interval Level (CIN)", Cell.Of(Get("CIN", "95")));
        t.AddRow("Missing Values", Cell.Of(Get("MISSING", "EXCLUDE")));
        t.AddRow("New Variables (NEWVAR)", Cell.Of(Get("NEWVAR", "CURRENT")));
        t.AddRow("Constant in Models", Cell.Of(Get("CONSTANT", "YES")));
        t.AddRow("Output (PRINT)", Cell.Of(Get("PRINT", "DEFAULT")));
    }

    // ---- TSPLOT / CASEPLOT ----------------------------------------------------------------------------

    private static (List<Variable> Vars, TimeSeriesProcedures.SeriesOptions Opts, List<int> Rows, double[] X, string XLabel) Prepare(Session s, Command c, string proc)
    {
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        if (spec.Count > 0 && spec[0].Is("VARIABLES")) spec = spec.SkipWhile(t => t.Is("VARIABLES") || t.IsPunct("=")).ToList();
        var vars = VarList.Resolve(ds, spec);
        if (vars.Count == 0) throw new SyntaxException($"{proc}: specify at least one variable.");
        RequireNumeric(vars, proc);
        if (c.HasSub("APPLY")) throw new SyntaxException($"{proc}: /APPLY is not supported in this version.");
        var o = TimeSeriesProcedures.Options(c, proc, DefaultPeriod(s));
        var rows = s.Groups().SelectMany(g => g.Rows).OrderBy(r => r).ToList();
        int drop = o.Diff + o.SDiff * o.Period;
        Variable? id = c.Sub("ID")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Identifier) is { Text: { } idn } ? ds.Find(idn) ?? throw new SyntaxException($"{proc}: variable {idn} does not exist.") : null;
        double[] x;
        string xLabel;
        var idValues = id != null && id.IsNumeric ? rows.Skip(drop).Select(r => Num(s, id, r)).ToArray() : null;
        // The ID variable is the time axis only when it increases with the case order; otherwise cases are plotted in sequence.
        if (idValues != null && idValues.Zip(idValues.Skip(1), (a, b) => b > a).All(ok => ok) && !idValues.Any(double.IsNaN)) { x = idValues; xLabel = id!.DisplayName; }
        else { x = Enumerable.Range(drop + 1, M.Max(0, rows.Count - drop)).Select(v => (double)v).ToArray(); xLabel = "Sequence number"; }
        return (vars, o, rows, x, xLabel);
    }

    private static void Tsplot(Session s, Command c, OutputProcedure p)
    {
        var (vars, o, rows, x, xLabel) = Prepare(s, c, "TSPLOT");
        bool join = c.Sub("FORMAT")?.Has("NOJOIN") != true;
        var series = vars.Select(v => (v, y: TimeSeriesProcedures.Series(s, v, rows, o, "TSPLOT"))).ToList();
        string yLabel = TimeSeriesProcedures.TransformNote(o) is { Length: > 0 } note ? note : "";
        if (join)
            p.Add(new ChartItem("Sequence Chart", new XYChartSpec(series.Select(t => new XYSeries(t.v.DisplayName, x, t.y)).ToList())
            { Title = string.Join(", ", vars.Select(v => v.DisplayName)), XLabel = xLabel, YLabel = yLabel, HideLegend = vars.Count == 1 }));
        else
            foreach (var (v, y) in series)
                p.Add(new ChartItem($"Sequence Chart {v.DisplayName}", new XYChartSpec([new XYSeries(v.DisplayName, x, y)]) { Title = v.DisplayName, XLabel = xLabel, YLabel = yLabel, HideLegend = true }));
    }

    private static void Caseplot(Session s, Command c, OutputProcedure p)
    {
        var (vars, o, rows, x, xLabel) = Prepare(s, c, "CASEPLOT");
        // Cases run down the vertical axis and values across.
        var series = vars.Select(v => new XYSeries(v.DisplayName, TimeSeriesProcedures.Series(s, v, rows, o, "CASEPLOT"), x, XYStyle.LinePoints)).ToList();
        p.Add(new ChartItem("Case Plot", new XYChartSpec(series) { Title = string.Join(", ", vars.Select(v => v.DisplayName)), XLabel = "Value", YLabel = xLabel, HideLegend = vars.Count == 1 }));
    }
}
