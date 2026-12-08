using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// PREDICT (the forecast period of the time series procedures) and FIT (goodness of fit of an error series), plus the
/// helpers the forecasting procedures share: the series cases, the forecast horizon and saving FIT_/ERR_/LCL_/UCL_/SEP_.
/// </summary>
public static class ForecastSupport
{
    private const string StartKey = "PREDICT.START", EndKey = "PREDICT.END", LastErrKey = "TS.LASTERR";

    public static void RegisterAll()
    {
        Session.Register("PREDICT", "Predict", Predict, silent: true);
        Session.Register("FIT", "Fit", Fit);
    }

    /// <summary>The selected cases in file order: the estimation period.</summary>
    internal static List<int> SeriesRows(Session s) => s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();

    /// <summary>The last case (0-based) to predict: PREDICT THRU, else the end of the file.</summary>
    internal static int ForecastEnd(Session s, int lastRow)
    {
        int end = s.Dataset.CaseCount - 1;
        if (s.Settings.TryGetValue(EndKey, out var e) && int.TryParse(e, out int v)) end = v;
        return M.Max(end, lastRow);
    }

    internal static bool SaveEnabled(Session s) => !(s.Settings.TryGetValue("TSET.NEWVAR", out var nv) && nv == "NONE");

    internal static double ConfidenceLevel(Session s, Subcommand? cin)
    {
        double level = cin?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Number) is { Kind: TokenKind.Number } tk ? tk.Number : 0;
        if (level == 0 && s.Settings.TryGetValue("TSET.CIN", out var c) && double.TryParse(c, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cv)) level = cv;
        if (level == 0) level = 95;
        if (level <= 0 || level >= 100) throw new SyntaxException("The confidence level must be between 0 and 100.");
        return level;
    }

    /// <summary>The first free model number n for which none of FIT_n, ERR_n, ... exists.</summary>
    internal static int NextIndex(Dataset ds, params string[] stems)
    {
        int idx = 1;
        while (stems.Any(stem => ds.Find($"{stem}_{idx}") != null)) idx++;
        return idx;
    }

    /// <summary>Adds the new series; cases are appended (with the DATE variables extended) when they run past the end of the file.</summary>
    internal static void Save(Session s, string title, int caseCount, List<(string Name, string Label, double[] Values, int Decimals)> cols)
    {
        if (cols.Count == 0 || !SaveEnabled(s)) return;
        var ds = s.Dataset;
        s.Editor.Transform(title, () =>
        {
            int old = ds.CaseCount;
            if (caseCount > old)
            {
                ds.InsertCases(old, caseCount - old);
                ExtendDates(s, old);
            }
            foreach (var (name, label, data, dec) in cols)
            {
                var col = new double[ds.CaseCount];
                for (int i = 0; i < col.Length; i++) col[i] = i < data.Length ? data[i] : double.NaN;
                var v = new Variable(name) { Label = label, Decimals = dec, Measure = MeasureLevel.Scale };
                ds.InsertVariable(ds.VariableCount, v, new NumericColumn(col));
            }
        });
        var errs = cols.Where(c => c.Name.StartsWith("ERR_", StringComparison.OrdinalIgnoreCase)).Select(c => c.Name).ToList();
        if (errs.Count > 0) s.Settings[LastErrKey] = string.Join(" ", errs);
    }

    /// <summary>The DATE definition, if any.</summary>
    internal static List<TimeSeriesUtilities.DateUnit>? DateUnits(Session s)
    {
        if (!s.Settings.TryGetValue("DATE.RAW", out var raw) || string.IsNullOrWhiteSpace(raw)) return null;
        var c = Command.Parse("DATE " + raw);
        return TimeSeriesUtilities.ParseDate(c.Main.Tokens.Concat(c.Subcommands.SelectMany(sc => sc.Tokens)).ToList());
    }

    private static void ExtendDates(Session s, int from)
    {
        var units = DateUnits(s);
        var ds = s.Dataset;
        if (units == null) return;
        var values = TimeSeriesUtilities.DateValues(units, ds.CaseCount);
        for (int k = 0; k < units.Count; k++)
            if (ds.Find(units[k].Var) is { } v && v.Type == VariableType.Numeric)
                for (int i = from; i < ds.CaseCount; i++) ds.SetValue(i, ds.IndexOf(v.Name), values[k][i]);
        if (ds.Find("DATE_") is { Type: VariableType.String } dv)
            for (int i = from; i < ds.CaseCount; i++) ds.SetValue(i, ds.IndexOf(dv.Name), TimeSeriesUtilities.DateLabel(units, units.Select((_, k) => values[k][i]).ToArray()));
    }

    // ---- PREDICT ------------------------------------------------------------------------------------

    private static void Predict(Session s, Command c, OutputProcedure p)
    {
        var tokens = c.Main.Tokens.Concat(c.Subcommands.SelectMany(sc => sc.Tokens)).ToList();
        int thru = tokens.FindIndex(t => t.Is("THRU"));
        var startSpec = thru < 0 ? tokens : tokens.Take(thru).ToList();
        var endSpec = thru < 0 ? [] : tokens.Skip(thru + 1).ToList();
        int? start = CaseOf(s, startSpec), end = CaseOf(s, endSpec);
        if (start is { } st && end is { } en && en < st) throw new SyntaxException("PREDICT: the end of the period comes before its start.");
        if (start is { } a) s.Settings[StartKey] = a.ToString(); else s.Settings.Remove(StartKey);
        if (end is { } b) s.Settings[EndKey] = b.ToString(); else s.Settings.Remove(EndKey);
    }

    /// <summary>A case (0-based) from a PREDICT specification: a case number, END or date keywords.</summary>
    private static int? CaseOf(Session s, List<Token> spec)
    {
        if (spec.Count == 0) return null;
        if (spec.Count == 1 && spec[0].Is("END")) return s.Dataset.CaseCount - 1;
        if (spec.Count == 1 && spec[0].Kind == TokenKind.Number)
        {
            if (spec[0].Number < 1) throw new SyntaxException("PREDICT: case numbers start at 1.");
            return (int)spec[0].Number - 1;
        }
        var units = DateUnits(s) ?? throw new SyntaxException("PREDICT: dates can be given only after DATE has defined the date variables; otherwise give case numbers.");
        var want = new Dictionary<int, double>();
        for (int i = 0; i < spec.Count; i++)
        {
            if (spec[i].Kind != TokenKind.Identifier) throw new SyntaxException($"PREDICT: unexpected '{spec[i].Text}'.");
            string key = spec[i].Text.ToUpperInvariant() switch { "Y" => "YEAR", "Q" => "QUARTER", "M" => "MONTH", "W" => "WEEK", "D" => "DAY", "H" => "HOUR", "MI" => "MINUTE", "S" => "SECOND", "C" => "CYCLE", "O" => "OBS", var kw => kw };
            int k = units.FindIndex(u => u.Key == key);
            if (k < 0) throw new SyntaxException($"PREDICT: {key} is not one of the DATE keywords ({string.Join(" ", units.Select(u => u.Key))}).");
            if (i + 1 >= spec.Count || spec[i + 1].Kind != TokenKind.Number) throw new SyntaxException($"PREDICT: give a value for {key}.");
            want[k] = spec[++i].Number;
        }
        int limit = s.Dataset.CaseCount + 100000;
        var values = TimeSeriesUtilities.DateValues(units, limit);
        for (int r = 0; r < limit; r++)
            if (want.All(w => values[w.Key][r] == w.Value)) return r;
        throw new SyntaxException("PREDICT: the date is not within the next 100000 cases.");
    }

    // ---- FIT ----------------------------------------------------------------------------------------

    private static void Fit(Session s, Command c, OutputProcedure p)
    {
        const string proc = "FIT";
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        if (spec.Count > 0 && spec[0].Is("ERRORS")) spec = spec.SkipWhile(t => t.Is("ERRORS") || t.IsPunct("=")).ToList();
        var errs = VarList.Resolve(ds, spec);
        if (errs.Count == 0)
        {
            if (!s.Settings.TryGetValue(LastErrKey, out var last)) throw new SyntaxException("FIT: specify the error series (e.g. ERR_1); no time series procedure has created one yet.");
            errs = last.Split(' ').Select(n => ds.Find(n)).OfType<Variable>().ToList();
            if (errs.Count == 0) throw new SyntaxException("FIT: the error series of the last time series procedure no longer exists.");
        }
        RequireNumeric(errs, proc);
        var obsVars = c.Sub("OBS") is { } os ? VarList.Resolve(ds, os.Tokens.Where(t => !t.IsPunct("=")).ToList()) : [];
        if (obsVars.Count > 0 && obsVars.Count != errs.Count) throw new SyntaxException("FIT: /OBS needs one observed series for each error series.");
        RequireNumeric(obsVars, proc);
        double? dfe = c.Sub("DFE") is { } de ? AdvancedRegression.Numbers(de.Tokens).Cast<double?>().FirstOrDefault() : null;
        double? dfh = c.Sub("DFH") is { } dh ? AdvancedRegression.Numbers(dh.Tokens).Cast<double?>().FirstOrDefault() : null;
        var rows = SeriesRows(s);

        var t = p.Add(new PivotTable("Error Statistics"));
        t.Headers(errs.Select(e => e.Name).ToArray());
        var stats = new List<double[]>();
        foreach (var (e, k) in errs.Select((e, k) => (e, k)))
        {
            var r = rows.Where(i => !s.IsMissing(e, i)).ToList();
            var x = r.Select(i => Num(s, e, i)).ToArray();
            int n = x.Length;
            if (n == 0) throw new SyntaxException($"FIT: {e.Name} has no valid values.");
            double sse = x.Sum(a => a * a);
            double dw = 0;
            for (int i = 1; i < n; i++) dw += (x[i] - x[i - 1]) * (x[i] - x[i - 1]);
            double mpe = double.NaN, mape = double.NaN;
            if (obsVars.Count > 0)
            {
                var ov = obsVars[k];
                var pct = r.Where(i => !s.IsMissing(ov, i) && Num(s, ov, i) != 0).Select(i => 100 * Num(s, e, i) / Num(s, ov, i)).ToArray();
                if (pct.Length > 0) { mpe = pct.Average(); mape = pct.Average(M.Abs); }
            }
            double df = dfe ?? n;
            stats.Add([x.Average(), x.Average(M.Abs), mpe, mape, sse, sse / df, M.Sqrt(sse / df), sse > 0 ? dw / sse : double.NaN, n, df]);
        }
        string[] names = ["Mean Error", "Mean Absolute Error", "Mean Percent Error", "Mean Absolute Percent Error", "Sum of Squared Errors", "Mean Squared Error", "Root Mean Squared Error", "Durbin-Watson", "Number of Cases", "Degrees of Freedom (DFE)"];
        for (int i = 0; i < names.Length; i++)
        {
            if (i is 2 or 3 && obsVars.Count == 0) continue;
            t.AddRow(names[i], stats.Select(a => i >= 8 ? Cell.Count(a[i]) : double.IsNaN(a[i]) ? Cell.Empty : Cell.Num(a[i], 4)).ToArray());
        }
        if (dfh is { } h) t.Footnotes.Add($"DFH = {h:0}: the hypothesis degrees of freedom are shown for reference only.");
        if (obsVars.Count == 0) t.Footnotes.Add("Percent errors need the observed series (/OBS).");
    }
}
