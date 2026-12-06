using MathNet.Numerics;
using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Stats.Commands;
using M = System.Math;

namespace StatForge.Stats.Math;

/// <summary>A two-way frequency table with the chi-square family of tests.</summary>
public sealed class CrossTable
{
    public required List<Category> Rows { get; init; }
    public required List<Category> Cols { get; init; }
    public required double[,] Counts { get; init; }
    public double[] RowTotals { get; private set; } = [];
    public double[] ColTotals { get; private set; } = [];
    public double N { get; private set; }
    public bool RowsNumeric => Rows.All(r => r.Str == null);
    public bool ColsNumeric => Cols.All(c => c.Str == null);

    public static CrossTable Build(Session s, Variable rowVar, Variable colVar, IReadOnlyList<int> rows)
    {
        var rc = ProcUtil.Categories(s, rowVar, rows);
        var cc = ProcUtil.Categories(s, colVar, rows);
        var ri = rc.Select((c, i) => (ProcUtil.KeyOf(c), i)).ToDictionary(x => x.Item1, x => x.i);
        var ci = cc.Select((c, i) => (ProcUtil.KeyOf(c), i)).ToDictionary(x => x.Item1, x => x.i);
        var counts = new double[rc.Count, cc.Count];
        foreach (int r in rows)
        {
            if (s.IsMissing(rowVar, r) || s.IsMissing(colVar, r)) continue;
            counts[ri[ProcUtil.Key(s, rowVar, r)], ci[ProcUtil.Key(s, colVar, r)]] += s.Weight(r);
        }
        return FromCounts(rc, cc, counts);
    }

    public static CrossTable FromCounts(List<Category> rows, List<Category> cols, double[,] counts)
    {
        var t = new CrossTable { Rows = rows, Cols = cols, Counts = counts };
        t.RowTotals = Enumerable.Range(0, rows.Count).Select(i => Enumerable.Range(0, cols.Count).Sum(j => counts[i, j])).ToArray();
        t.ColTotals = Enumerable.Range(0, cols.Count).Select(j => Enumerable.Range(0, rows.Count).Sum(i => counts[i, j])).ToArray();
        t.N = t.RowTotals.Sum();
        return t;
    }

    private double Expected(int i, int j) => RowTotals[i] * ColTotals[j] / N;

    public (double Chi, int Df, double P) PearsonChiSquare()
    {
        double chi = 0;
        for (int i = 0; i < Rows.Count; i++)
            for (int j = 0; j < Cols.Count; j++)
            {
                double e = Expected(i, j);
                if (e > 0) chi += (Counts[i, j] - e) * (Counts[i, j] - e) / e;
            }
        int df = (Rows.Count - 1) * (Cols.Count - 1);
        return (chi, df, df > 0 ? MathNet.Numerics.SpecialFunctions.GammaUpperRegularized(df / 2.0, chi / 2.0) : double.NaN);
    }

    public (double G2, double P) LikelihoodRatio()
    {
        double g = 0;
        for (int i = 0; i < Rows.Count; i++)
            for (int j = 0; j < Cols.Count; j++)
                if (Counts[i, j] > 0) g += 2 * Counts[i, j] * M.Log(Counts[i, j] / Expected(i, j));
        int df = (Rows.Count - 1) * (Cols.Count - 1);
        return (g, df > 0 ? MathNet.Numerics.SpecialFunctions.GammaUpperRegularized(df / 2.0, g / 2.0) : double.NaN);
    }

    /// <summary>Yates continuity-corrected chi-square for 2x2 tables (SPSS "Continuity Correction").</summary>
    public (double Chi, double P) YatesCorrection()
    {
        double a = Counts[0, 0], b = Counts[0, 1], c = Counts[1, 0], d = Counts[1, 1];
        double diff = M.Abs(a * d - b * c);
        double num = N * M.Pow(M.Max(0, diff - N / 2), 2);
        double den = RowTotals[0] * RowTotals[1] * ColTotals[0] * ColTotals[1];
        double chi = den > 0 ? num / den : double.NaN;
        return (chi, MathNet.Numerics.SpecialFunctions.GammaUpperRegularized(1 / 2.0, chi / 2.0));
    }

    /// <summary>Fisher's exact test for 2x2 tables: (two-sided, one-sided) p-values.</summary>
    public (double TwoSided, double OneSided) FisherExact()
    {
        int a = (int)M.Round(Counts[0, 0]), r1 = (int)M.Round(RowTotals[0]), c1 = (int)M.Round(ColTotals[0]), n = (int)M.Round(N);
        int lo = M.Max(0, r1 + c1 - n), hi = M.Min(r1, c1);
        double LogP(int x) =>
            SpecialFunctions.FactorialLn(r1) + SpecialFunctions.FactorialLn(n - r1) + SpecialFunctions.FactorialLn(c1) + SpecialFunctions.FactorialLn(n - c1)
            - SpecialFunctions.FactorialLn(n) - SpecialFunctions.FactorialLn(x) - SpecialFunctions.FactorialLn(r1 - x)
            - SpecialFunctions.FactorialLn(c1 - x) - SpecialFunctions.FactorialLn(n - r1 - c1 + x);
        var probs = Enumerable.Range(lo, hi - lo + 1).ToDictionary(x => x, x => M.Exp(LogP(x)));
        double pObs = probs[a];
        double two = probs.Values.Where(v => v <= pObs * (1 + 1e-7)).Sum();
        double mean = (double)r1 * c1 / n;
        double one = a <= mean ? probs.Where(kv => kv.Key <= a).Sum(kv => kv.Value) : probs.Where(kv => kv.Key >= a).Sum(kv => kv.Value);
        return (M.Min(1, two), M.Min(1, one));
    }

    /// <summary>Mantel-Haenszel linear-by-linear association: (N-1)r², df = 1, using category values as scores.</summary>
    public (double Value, double P) LinearByLinear()
    {
        double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0;
        for (int i = 0; i < Rows.Count; i++)
            for (int j = 0; j < Cols.Count; j++)
            {
                double w = Counts[i, j], x = Rows[i].Num, y = Cols[j].Num;
                sx += w * x; sy += w * y; sxx += w * x * x; syy += w * y * y; sxy += w * x * y;
            }
        double r = (sxy - sx * sy / N) / M.Sqrt((sxx - sx * sx / N) * (syy - sy * sy / N));
        double v = (N - 1) * r * r;
        return (v, MathNet.Numerics.SpecialFunctions.GammaUpperRegularized(1 / 2.0, v / 2.0));
    }

    /// <summary>Phi with sign for 2x2 tables.</summary>
    public double SignedPhi()
    {
        double a = Counts[0, 0], b = Counts[0, 1], c = Counts[1, 0], d = Counts[1, 1];
        return (a * d - b * c) / M.Sqrt(RowTotals[0] * RowTotals[1] * ColTotals[0] * ColTotals[1]);
    }

    public double MinExpected()
    {
        double min = double.MaxValue;
        for (int i = 0; i < Rows.Count; i++) for (int j = 0; j < Cols.Count; j++) min = M.Min(min, Expected(i, j));
        return min;
    }

    public int CellsBelow5()
    {
        int n = 0;
        for (int i = 0; i < Rows.Count; i++) for (int j = 0; j < Cols.Count; j++) if (Expected(i, j) < 5) n++;
        return n;
    }
}
