using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>CORRELATIONS, NONPAR CORR, PARTIAL CORR.</summary>
public static class CorrelationProcedures
{
    public static void RegisterAll()
    {
        Session.Register("CORRELATIONS", "Correlations", Correlations);
        Session.Register("NONPAR CORR", "Nonparametric Correlations", NonparCorr);
        Session.Register("PARTIAL CORR", "Partial Correlations", PartialCorr);
    }

    /// <summary>Weighted Pearson r and two-tailed p.</summary>
    public static (double R, double P) Pearson(IReadOnlyList<(double X, double Y, double W)> d)
    {
        double w = d.Sum(x => x.W);
        if (w < 3) return (double.NaN, double.NaN);
        double mx = d.Sum(x => x.X * x.W) / w, my = d.Sum(x => x.Y * x.W) / w;
        double sxy = d.Sum(x => x.W * (x.X - mx) * (x.Y - my));
        double sxx = d.Sum(x => x.W * (x.X - mx) * (x.X - mx));
        double syy = d.Sum(x => x.W * (x.Y - my) * (x.Y - my));
        double r = sxy / M.Sqrt(sxx * syy);
        return (r, PFromR(r, w));
    }

    public static double PFromR(double r, double n)
    {
        if (double.IsNaN(r)) return double.NaN;
        if (M.Abs(r) >= 1) return 0;
        double t = r * M.Sqrt((n - 2) / (1 - r * r));
        return 2 * StudentT.CDF(0, 1, n - 2, -M.Abs(t));
    }

    /// <summary>Average ranks (ties share the mean rank).</summary>
    public static double[] Ranks(IReadOnlyList<double> x)
    {
        var idx = Enumerable.Range(0, x.Count).OrderBy(i => x[i]).ToArray();
        var ranks = new double[x.Count];
        int k = 0;
        while (k < idx.Length)
        {
            int j = k;
            while (j + 1 < idx.Length && x[idx[j + 1]] == x[idx[k]]) j++;
            double avg = (k + j) / 2.0 + 1;
            for (int t = k; t <= j; t++) ranks[idx[t]] = avg;
            k = j + 1;
        }
        return ranks;
    }

    public static (double Tau, double P) KendallTauB(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        int n = x.Count;
        double s = 0, tiesX = 0, tiesY = 0;
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                double dx = M.Sign(x[i] - x[j]), dy = M.Sign(y[i] - y[j]);
                s += dx * dy;
                if (dx == 0) tiesX++;
                if (dy == 0) tiesY++;
            }
        double n0 = n * (n - 1) / 2.0;
        double tau = s / M.Sqrt((n0 - tiesX) * (n0 - tiesY));
        var tx = x.GroupBy(v => v).Select(g => (double)g.Count()).Where(c => c > 1).ToList();
        var ty = y.GroupBy(v => v).Select(g => (double)g.Count()).Where(c => c > 1).ToList();
        double var = (n * (n - 1.0) * (2 * n + 5) - tx.Sum(t => t * (t - 1) * (2 * t + 5)) - ty.Sum(u => u * (u - 1) * (2 * u + 5))) / 18
            + tx.Sum(t => t * (t - 1) * (t - 2)) * ty.Sum(u => u * (u - 1) * (u - 2)) / (9.0 * n * (n - 1) * (n - 2))
            + tx.Sum(t => t * (t - 1)) * ty.Sum(u => u * (u - 1)) / (2.0 * n * (n - 1));
        double z = s / M.Sqrt(var);
        return (tau, 2 * (1 - Normal.CDF(0, 1, M.Abs(z))));
    }

    private sealed record Spec(List<Variable> Rows, List<Variable> Cols, bool Square);

    private static Spec ParseVars(Session s, List<Token> tokens)
    {
        var (left, right, _) = VarList.SplitAt(s.Dataset, tokens, "WITH");
        if (left.Count == 0) throw new SyntaxException("No variables specified.");
        RequireNumeric(left.Concat(right), "CORRELATIONS");
        return right.Count == 0 ? new Spec(left, left, true) : new Spec(left, right, false);
    }

    private static void Correlations(Session s, Command c, OutputProcedure p)
    {
        var spec = ParseVars(s, c.VariablesSpec());
        bool oneTail = c.Sub("PRINT")?.Has("ONETAIL") == true;
        bool flag = c.Sub("PRINT")?.Has("NOSIG") != false;
        bool listwise = c.Sub("MISSING")?.Has("LISTWISE") == true;
        bool descriptives = c.Sub("STATISTICS")?.Has("DESCRIPTIVES") == true || c.Sub("STATISTICS")?.Has("ALL") == true;
        string tail = oneTail ? "1-tailed" : "2-tailed";

        ForEachGroup(s, p, g =>
        {
            var all = spec.Rows.Concat(spec.Cols).Distinct().ToList();
            var rows = listwise ? Listwise(s, g.Rows, all) : g.Rows;
            if (descriptives)
            {
                var d = p.Add(new PivotTable("Descriptive Statistics"));
                d.Headers("Mean", "Std. Deviation", "N");
                foreach (var v in all)
                {
                    var m = new Moments();
                    foreach (int r in rows) if (!s.IsMissing(v, r)) m.Add(Num(s, v, r), s.Weight(r));
                    d.AddRow(v.DisplayName, Cell.Num(m.Mean, Dec(v, 2)), Cell.Num(m.StdDev, Dec(v, 3)), Cell.Count(m.W));
                }
            }
            var t = p.Add(new PivotTable("Correlations") { RowLabelLevels = 2 });
            t.Headers(spec.Cols.Select(v => v.DisplayName).ToArray());
            bool any1 = false, any5 = false;
            foreach (var a in spec.Rows)
            {
                var rCells = new List<Cell>(); var pCells = new List<Cell>(); var nCells = new List<Cell>();
                foreach (var b in spec.Cols)
                {
                    var pr = Listwise(s, rows, [a, b]).Select(r => (Num(s, a, r), Num(s, b, r), s.Weight(r))).ToList();
                    double n = pr.Sum(x => x.Item3);
                    if (a == b)
                    {
                        rCells.Add(Cell.Count(1)); pCells.Add(Cell.Empty); nCells.Add(Cell.Count(n));
                        continue;
                    }
                    var (r, pv) = Pearson(pr);
                    if (oneTail) pv /= 2;
                    string mk = flag ? Flag(pv) : "";
                    any1 |= mk == "**"; any5 |= mk == "*";
                    rCells.Add(Cell.Corr(r, mk)); pCells.Add(Cell.Sig(pv)); nCells.Add(Cell.Count(n));
                }
                t.AddRow([a.DisplayName, "Pearson Correlation"], rCells.ToArray()).GroupStart = true;
                t.AddRow(["", $"Sig. ({tail})"], pCells.ToArray());
                t.AddRow(["", "N"], nCells.ToArray());
            }
            if (any1) t.Footnotes.Add($"**. Correlation is significant at the 0.01 level ({tail}).");
            if (any5) t.Footnotes.Add($"*. Correlation is significant at the 0.05 level ({tail}).");
            if (listwise) t.Footnotes.Add($"Listwise N={rows.Sum(s.Weight):0}");
        });
    }

    private static void NonparCorr(Session s, Command c, OutputProcedure p)
    {
        var spec = ParseVars(s, c.VariablesSpec());
        var print = c.Sub("PRINT");
        bool spearman = print == null || print.Has("SPEARMAN") || print.Has("BOTH") || !print.Has("KENDALL");
        bool kendall = print?.Has("KENDALL") == true || print?.Has("BOTH") == true;
        bool oneTail = print?.Has("ONETAIL") == true;
        bool flag = print?.Has("NOSIG") != false;
        bool listwise = c.Sub("MISSING")?.Has("LISTWISE") == true;
        string tail = oneTail ? "1-tailed" : "2-tailed";

        ForEachGroup(s, p, g =>
        {
            var all = spec.Rows.Concat(spec.Cols).Distinct().ToList();
            var rows = listwise ? Listwise(s, g.Rows, all) : g.Rows;
            var t = p.Add(new PivotTable("Correlations") { RowLabelLevels = 3 });
            t.Headers(spec.Cols.Select(v => v.DisplayName).ToArray());
            bool any1 = false, any5 = false;
            var methods = new List<string>();
            if (kendall) methods.Add("Kendall's tau_b");
            if (spearman) methods.Add("Spearman's rho");
            foreach (var method in methods)
            {
                bool firstMethod = true;
                foreach (var a in spec.Rows)
                {
                    var rCells = new List<Cell>(); var pCells = new List<Cell>(); var nCells = new List<Cell>();
                    foreach (var b in spec.Cols)
                    {
                        // Ranks need integer replication for weights; weights are rounded as SPSS does for these tests.
                        var pr = Listwise(s, rows, [a, b]).SelectMany(r => Enumerable.Repeat((X: Num(s, a, r), Y: Num(s, b, r)), (int)M.Round(s.Weight(r)))).ToList();
                        if (a == b)
                        {
                            rCells.Add(Cell.Num(1, 3)); pCells.Add(Cell.Empty); nCells.Add(Cell.Count(pr.Count));
                            continue;
                        }
                        double r, pv;
                        if (method.StartsWith("Kendall")) (r, pv) = KendallTauB(pr.Select(x => x.X).ToList(), pr.Select(x => x.Y).ToList());
                        else
                        {
                            var rx = Ranks(pr.Select(x => x.X).ToList());
                            var ry = Ranks(pr.Select(x => x.Y).ToList());
                            (r, pv) = Pearson(rx.Zip(ry, (x, y) => (x, y, 1.0)).ToList());
                        }
                        if (oneTail) pv /= 2;
                        string mk = flag ? Flag(pv) : "";
                        any1 |= mk == "**"; any5 |= mk == "*";
                        rCells.Add(Cell.Corr(r, mk)); pCells.Add(Cell.Sig(pv)); nCells.Add(Cell.Count(pr.Count));
                    }
                    t.AddRow([firstMethod ? method : "", a.DisplayName, "Correlation Coefficient"], rCells.ToArray()).GroupStart = true;
                    t.AddRow(["", "", $"Sig. ({tail})"], pCells.ToArray());
                    t.AddRow(["", "", "N"], nCells.ToArray());
                    firstMethod = false;
                }
            }
            if (any1) t.Footnotes.Add($"**. Correlation is significant at the 0.01 level ({tail}).");
            if (any5) t.Footnotes.Add($"*. Correlation is significant at the 0.05 level ({tail}).");
        });
    }

    private static void PartialCorr(Session s, Command c, OutputProcedure p)
    {
        var (vars, controls, _) = VarList.SplitAt(s.Dataset, c.VariablesSpec(), "BY");
        if (vars.Count < 2 || controls.Count == 0) throw new SyntaxException("PARTIAL CORR: expected at least two variables BY control variables.");
        RequireNumeric(vars.Concat(controls), "PARTIAL CORR");
        bool oneTail = c.Sub("SIGNIFICANCE")?.Has("ONETAIL") == true;
        string tail = oneTail ? "1-tailed" : "2-tailed";

        ForEachGroup(s, p, g =>
        {
            var all = vars.Concat(controls).ToList();
            var rows = Listwise(s, g.Rows, all);
            double n = rows.Sum(s.Weight);
            int k = all.Count;
            var cor = Matrix<double>.Build.Dense(k, k);
            for (int i = 0; i < k; i++)
                for (int j = 0; j < k; j++)
                    cor[i, j] = i == j ? 1 : Pearson(rows.Select(r => (Num(s, all[i], r), Num(s, all[j], r), s.Weight(r))).ToList()).R;
            // Partial correlations of the analysis variables given the controls: invert the full correlation matrix.
            var inv = cor.Inverse();
            double df = n - 2 - controls.Count;
            var t = p.Add(new PivotTable("Correlations") { RowLabelLevels = 3 });
            t.CornerLabels.AddRange(["Control Variables", "", ""]);
            t.Headers(vars.Select(v => v.DisplayName).ToArray());
            bool first = true;
            foreach (var (a, i) in vars.Select((v, i) => (v, i)))
            {
                var rc = new List<Cell>(); var pc = new List<Cell>(); var dc = new List<Cell>();
                for (int j = 0; j < vars.Count; j++)
                {
                    if (i == j) { rc.Add(Cell.Num(1, 3)); pc.Add(Cell.Empty); dc.Add(Cell.Count(0)); continue; }
                    double r = -inv[i, j] / M.Sqrt(inv[i, i] * inv[j, j]);
                    double tt = r * M.Sqrt(df / (1 - r * r));
                    double pv = 2 * StudentT.CDF(0, 1, df, -M.Abs(tt));
                    if (oneTail) pv /= 2;
                    rc.Add(Cell.Corr(r)); pc.Add(Cell.Sig(pv)); dc.Add(Cell.Count(df));
                }
                string ctl = first ? string.Join(" & ", controls.Select(v => v.DisplayName)) : "";
                t.AddRow([ctl, a.DisplayName, "Correlation"], rc.ToArray()).GroupStart = true;
                t.AddRow(["", "", $"Significance ({tail})"], pc.ToArray());
                t.AddRow(["", "", "df"], dc.ToArray());
                first = false;
            }
        });
    }
}
