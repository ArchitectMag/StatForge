using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// CREATE: new time series from existing ones — CSUM, DIFF, SDIFF, LAG, LEAD, MA, PMA and RMED. A missing value makes
/// every result that depends on it missing.
/// </summary>
public static class CreateCommand
{
    public static void RegisterAll() => Session.Register("CREATE", "Create Time Series", Create);

    /// <summary>Applies a CREATE function to a series (NaN = missing).</summary>
    public static double[] Apply(string func, double[] x, int a, int period)
    {
        int n = x.Length;
        var r = Enumerable.Repeat(double.NaN, n).ToArray();
        switch (func)
        {
            case "CSUM":
                double sum = 0;
                for (int t = 0; t < n; t++) { sum += x[t]; r[t] = sum; }
                break;
            case "DIFF":
            case "SDIFF":
                {
                    int lag = func == "DIFF" ? 1 : period;
                    var y = x.ToArray();
                    for (int k = 0; k < a; k++)
                    {
                        var z = Enumerable.Repeat(double.NaN, n).ToArray();
                        for (int t = lag; t < n; t++) z[t] = y[t] - y[t - lag];
                        y = z;
                    }
                    r = y;
                    break;
                }
            case "LAG":
                for (int t = a; t < n; t++) r[t] = x[t - a];
                break;
            case "LEAD":
                for (int t = 0; t + a < n; t++) r[t] = x[t + a];
                break;
            case "PMA":
                for (int t = a; t < n; t++) r[t] = Mean(x, t - a, t - 1);
                break;
            case "MA":
            case "RMED":
                {
                    Func<double[], int, int, double> f = func == "MA" ? Mean : Median;
                    int h = a / 2;
                    for (int t = 0; t < n; t++)
                    {
                        if (a % 2 == 1)
                        {
                            if (t - h >= 0 && t + h < n) r[t] = f(x, t - h, t + h);
                        }
                        else if (t - h >= 0 && t + h < n)
                            r[t] = (f(x, t - h, t + h - 1) + f(x, t - h + 1, t + h)) / 2;
                    }
                    break;
                }
            default:
                throw new SyntaxException($"CREATE: the function {func} is not supported.");
        }
        return r;
    }

    private static double Mean(double[] x, int from, int to)
    {
        double s = 0;
        for (int i = from; i <= to; i++) s += x[i];
        return s / (to - from + 1);
    }

    private static double Median(double[] x, int from, int to)
    {
        var w = x.Skip(from).Take(to - from + 1).OrderBy(v => v).ToArray();
        int k = w.Length;
        return k % 2 == 1 ? w[k / 2] : (w[k / 2 - 1] + w[k / 2]) / 2;
    }

    private static readonly string[] Functions = ["CSUM", "DIFF", "SDIFF", "LAG", "LEAD", "MA", "PMA", "RMED", "T4253H", "FFT", "IFFT"];

    private static void Create(Session s, Command c, OutputProcedure p)
    {
        const string proc = "CREATE";
        var ds = s.Dataset;
        var specs = new List<List<Token>> { c.Main.Tokens };
        specs.AddRange(c.Subcommands.Select(sc => new List<Token> { new(TokenKind.Identifier, sc.Name), new(TokenKind.Punct, "=") }.Concat(sc.Tokens.SkipWhile(t => t.IsPunct("="))).ToList()));
        var rows = ForecastSupport.SeriesRows(s);
        var created = new List<(string Name, string Label, double[] Values, int Dec, string Func)>();
        foreach (var spec in specs.Where(sp => sp.Count > 0))
        {
            int eq = spec.FindIndex(t => t.IsPunct("="));
            if (eq < 1 || eq + 1 >= spec.Count) throw new SyntaxException($"{proc}: use new = FUNCTION(series [, arguments]).");
            var targets = spec.Take(eq).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text).ToList();
            string func = spec[eq + 1].Text.ToUpperInvariant();
            if (!Functions.Contains(func)) throw new SyntaxException($"{proc}: unknown function {spec[eq + 1].Text}.");
            if (func is "T4253H" or "FFT" or "IFFT") throw new SyntaxException($"{proc}: {func} is not supported in this version.");
            var args = spec.Skip(eq + 2).Where(t => !t.IsPunct("(") && !t.IsPunct(")") && !t.IsPunct(",")).ToList();
            var varTokens = args.TakeWhile(t => t.Kind != TokenKind.Number).ToList();
            var nums = args.Skip(varTokens.Count).Where(t => t.Kind == TokenKind.Number).Select(t => (int)t.Number).ToList();
            var sources = VarList.Resolve(ds, varTokens);
            if (sources.Count == 0) throw new SyntaxException($"{proc}: {func} needs a series.");
            RequireNumeric(sources, proc);
            if (targets.Count != sources.Count) throw new SyntaxException($"{proc}: give one new name for each series ({sources.Count}).");
            int a = func switch
            {
                "CSUM" => 0,
                "DIFF" or "SDIFF" or "LAG" or "LEAD" => nums.Count > 0 ? nums[0] : 1,
                _ => nums.Count > 0 ? nums[0] : throw new SyntaxException($"{proc}: {func} needs a span."),
            };
            if (func != "CSUM" && a < 1) throw new SyntaxException($"{proc}: the order or span of {func} must be at least 1.");
            int period = func == "SDIFF" ? (nums.Count > 1 ? nums[1] : TimeSeriesUtilities.DefaultPeriod(s)) : 0;
            if (func == "SDIFF" && period < 2) throw new SyntaxException($"{proc}: SDIFF needs a periodicity: CREATE x = SDIFF(series, order, period), or DATE / TSET PERIOD.");
            for (int k = 0; k < sources.Count; k++)
            {
                var v = sources[k];
                var x = rows.Select(r => s.IsMissing(v, r) ? double.NaN : Num(s, v, r)).ToArray();
                var res = Apply(func, x, a, period);
                var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                for (int i = 0; i < rows.Count; i++) col[rows[i]] = res[i];
                string args2 = func == "CSUM" ? v.Name : func == "SDIFF" ? $"{v.Name} {a} {period}" : $"{v.Name} {a}";
                string fn = $"{func}({args2.Replace(' ', ',')})";
                created.Add((targets[k], fn, col, func is "LAG" or "LEAD" ? v.Decimals : Dec(v, 2), fn));
            }
        }
        s.Editor.Transform(proc, () =>
        {
            foreach (var (name, label, data, dec, _) in created)
            {
                if (ds.Find(name) is { } old) ds.RemoveVariable(ds.IndexOf(old.Name));
                ds.InsertVariable(ds.VariableCount, new Variable(name) { Label = label, Decimals = dec, Measure = MeasureLevel.Scale }, new NumericColumn(data));
            }
        });
        var t = p.Add(new PivotTable("Created Series"));
        t.HeaderRow(new HeaderCell("Case Number of Non-Missing Values", 2), new HeaderCell(""), new HeaderCell(""));
        t.Headers("First", "Last", "N of Valid Cases", "Creating Function");
        t.CornerLabels.Add("Series Name");
        foreach (var (name, _, data, _, fn) in created)
        {
            var valid = Enumerable.Range(0, data.Length).Where(i => !double.IsNaN(data[i])).ToList();
            t.AddRow(name, valid.Count > 0 ? Cell.Count(valid[0] + 1) : Cell.Empty, valid.Count > 0 ? Cell.Count(valid[^1] + 1) : Cell.Empty, Cell.Count(valid.Count), Cell.Of(fn));
        }
    }
}
