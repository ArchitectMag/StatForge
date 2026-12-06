using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;

namespace StatForge.Stats.Commands;

/// <summary>GRAPH (legacy chart syntax): BAR, LINE, PIE, SCATTERPLOT, HISTOGRAM.</summary>
public static class GraphProcedures
{
    public static void RegisterAll() => Session.Register("GRAPH", "Graph", Graph);

    private static void Graph(Session s, Command c, OutputProcedure p)
    {
        foreach (var sub in c.Subcommands)
        {
            var t = sub.Tokens.ToList();
            // Skip the chart variant in parentheses: BAR(SIMPLE)=..., HISTOGRAM(NORMAL)=...
            bool normal = false;
            if (t.Count > 0 && t[0].IsPunct("("))
            {
                int close = t.FindIndex(x => x.IsPunct(")"));
                normal = t.Take(close).Any(x => x.Is("NORMAL"));
                t = t.Skip(close + 1).ToList();
            }
            if (t.Count > 0 && t[0].IsPunct("=")) t = t.Skip(1).ToList();
            switch (sub.Name)
            {
                case "HISTOGRAM":
                {
                    var v = VarList.Resolve(s.Dataset, t).FirstOrDefault() ?? throw new SyntaxException("GRAPH /HISTOGRAM: no variable.");
                    RequireNumeric([v], "GRAPH");
                    ForEachGroup(s, p, g => p.Add(new ChartItem("Histogram", DescriptiveProceduresAccess.Histogram(s, v, g.Rows, normal))));
                    break;
                }
                case "SCATTERPLOT":
                {
                    var (x, y, _) = VarList.SplitAt(s.Dataset, t, "WITH");
                    if (x.Count == 0 || y.Count == 0) throw new SyntaxException("GRAPH /SCATTERPLOT: expected x WITH y.");
                    RequireNumeric(x.Concat(y), "GRAPH");
                    ForEachGroup(s, p, g =>
                    {
                        var rows = Listwise(s, g.Rows, [x[0], y[0]]);
                        p.Add(new ChartItem("Scatterplot", new ScatterSpec(rows.Select(r => Num(s, x[0], r)).ToList(), rows.Select(r => Num(s, y[0], r)).ToList())
                        { XLabel = x[0].DisplayName, YLabel = y[0].DisplayName }));
                    });
                    break;
                }
                case "BAR" or "LINE" or "PIE":
                {
                    // COUNT BY x | PCT BY x | MEAN(y) BY x
                    string func = t.Count > 0 ? t[0].Text.ToUpperInvariant() : "COUNT";
                    Variable? measure = null;
                    int byIdx = t.FindIndex(x => x.Is("BY"));
                    if (byIdx < 0) throw new SyntaxException($"GRAPH /{sub.Name}: expected ... BY category variable.");
                    if (t.Count > 2 && t[1].IsPunct("(")) measure = s.Dataset.Find(t[2].Text) ?? throw new SyntaxException($"Variable {t[2].Text} does not exist.");
                    var cat = s.Dataset.Find(t[byIdx + 1].Text) ?? throw new SyntaxException($"Variable {t[byIdx + 1].Text} does not exist.");
                    ForEachGroup(s, p, g =>
                    {
                        var rows = g.Rows.Where(r => !s.IsMissing(cat, r) && (measure == null || !s.IsMissing(measure, r))).ToList();
                        var cats = Categories(s, cat, rows);
                        double total = rows.Sum(s.Weight);
                        var values = cats.Select(cc =>
                        {
                            var cr = rows.Where(r => Key(s, cat, r).Equals(KeyOf(cc))).ToList();
                            if (measure == null) return func is "PCT" or "PERCENT" ? 100 * cr.Sum(s.Weight) / total : cr.Sum(s.Weight);
                            var m = new Moments();
                            foreach (int r in cr) m.Add(Num(s, measure, r), s.Weight(r));
                            return func switch { "SUM" => m.Sum, "MEDIAN" => m.Median, "MIN" => m.Min, "MAX" => m.Max, _ => m.Mean };
                        }).ToList();
                        var labels = cats.Select(cc => cc.Label).ToList();
                        string yLabel = measure == null ? (func is "PCT" or "PERCENT" ? "Percent" : "Count") : $"{(func == "MEAN" ? "Mean" : func)} {measure.DisplayName}";
                        ChartSpec spec = sub.Name switch
                        {
                            "PIE" => new PieChartSpec(labels, values) { Title = cat.DisplayName },
                            "LINE" => new LineChartSpec(labels, values) { XLabel = cat.DisplayName, YLabel = yLabel },
                            _ => new BarChartSpec(labels, values) { XLabel = cat.DisplayName, YLabel = yLabel },
                        };
                        p.Add(new ChartItem(sub.Name switch { "PIE" => "Pie Chart", "LINE" => "Line Chart", _ => "Bar Chart" }, spec));
                    });
                    break;
                }
                case "MISSING" or "TITLE" or "SUBTITLE" or "FOOTNOTE": break;
                default:
                    p.Warn($"GRAPH /{sub.Name} is not supported yet.");
                    break;
            }
        }
    }
}

/// <summary>Gives GRAPH access to the histogram builder shared with FREQUENCIES.</summary>
internal static class DescriptiveProceduresAccess
{
    public static HistogramSpec Histogram(Session s, Variable v, IReadOnlyList<int> rows, bool normal) =>
        DescriptiveProcedures.Histogram(s, v, rows, normal);
}
