namespace StatForge.Stats.Math;

using M = System.Math;

/// <summary>
/// Weighted descriptive statistics using the formulas in the SPSS algorithms documentation
/// (W = sum of case weights).
/// </summary>
public sealed class Moments
{
    private readonly List<(double X, double W)> _data = [];

    public void Add(double x, double w = 1)
    {
        if (double.IsNaN(x) || w <= 0) return;
        _data.Add((x, w));
    }

    public Moments() { }
    public Moments(IEnumerable<double> values) { foreach (var v in values) Add(v); }

    public int Count => _data.Count;
    public double W => _data.Sum(d => d.W);
    public double Sum => _data.Sum(d => d.X * d.W);
    public double Mean => W > 0 ? Sum / W : double.NaN;
    public double Min => _data.Count > 0 ? _data.Min(d => d.X) : double.NaN;
    public double Max => _data.Count > 0 ? _data.Max(d => d.X) : double.NaN;
    public double Range => Max - Min;

    private double Central(int k)
    {
        double m = Mean;
        return _data.Sum(d => d.W * M.Pow(d.X - m, k));
    }

    public double Variance => W > 1 ? Central(2) / (W - 1) : double.NaN;
    public double StdDev => M.Sqrt(Variance);
    public double SeMean => StdDev / M.Sqrt(W);

    public double Skewness
    {
        get
        {
            double w = W;
            if (w < 3) return double.NaN;
            double s = StdDev;
            if (s == 0) return double.NaN;
            return w * Central(3) / ((w - 1) * (w - 2) * s * s * s);
        }
    }

    public double SeSkewness
    {
        get
        {
            double w = W;
            if (w < 3) return double.NaN;
            return M.Sqrt(6 * w * (w - 1) / ((w - 2) * (w + 1) * (w + 3)));
        }
    }

    public double Kurtosis
    {
        get
        {
            double w = W;
            if (w < 4) return double.NaN;
            double m2 = Central(2), m4 = Central(4);
            double s2 = m2 / (w - 1);
            if (s2 == 0) return double.NaN;
            return (w * (w + 1) * m4 - 3 * m2 * m2 * (w - 1)) / ((w - 1) * (w - 2) * (w - 3) * s2 * s2);
        }
    }

    public double SeKurtosis
    {
        get
        {
            double w = W;
            if (w < 4) return double.NaN;
            double se = SeSkewness;
            return M.Sqrt(4 * (w * w - 1) * se * se / ((w - 3) * (w + 5)));
        }
    }

    /// <summary>Mode; when several values tie, the smallest (SPSS footnote "Multiple modes exist").</summary>
    public (double Mode, bool Multiple) Mode
    {
        get
        {
            if (_data.Count == 0) return (double.NaN, false);
            var g = _data.GroupBy(d => d.X).Select(x => (Value: x.Key, W: x.Sum(y => y.W))).ToList();
            double max = g.Max(x => x.W);
            var modes = g.Where(x => M.Abs(x.W - max) < 1e-9).Select(x => x.Value).OrderBy(x => x).ToList();
            return (modes[0], modes.Count > 1);
        }
    }

    /// <summary>
    /// Percentile by the weighted average method at X(W+1)p (SPSS HAVERAGE, the default
    /// in FREQUENCIES and EXAMINE). p is in [0,1].
    /// </summary>
    public double Percentile(double p) => Percentiles.Haverage(_data, p);

    public double Median => Percentile(0.5);

    public IReadOnlyList<(double X, double W)> Data => _data;
}

public static class Percentiles
{
    /// <summary>SPSS HAVERAGE: weighted average at position (W+1)p.</summary>
    public static double Haverage(IEnumerable<(double X, double W)> data, double p)
    {
        var sorted = data.Where(d => !double.IsNaN(d.X) && d.W > 0).OrderBy(d => d.X).ToList();
        if (sorted.Count == 0) return double.NaN;
        double total = sorted.Sum(d => d.W);
        double pos = (total + 1) * p;
        if (pos <= 1) return sorted[0].X;
        if (pos >= total) return sorted[^1].X;
        double k = M.Floor(pos);
        double frac = pos - k;
        double xk = ValueAt(sorted, k), xk1 = ValueAt(sorted, k + 1);
        return xk + frac * (xk1 - xk);
    }

    /// <summary>Value of the k-th (1-based) ordered case when cases are replicated by their weights.</summary>
    private static double ValueAt(List<(double X, double W)> sorted, double k)
    {
        double cum = 0;
        foreach (var (x, w) in sorted)
        {
            cum += w;
            if (k <= cum + 1e-9) return x;
        }
        return sorted[^1].X;
    }

    /// <summary>Tukey's hinges (used by EXAMINE for the box plot and "Tukey's Hinges" row).</summary>
    public static (double Lower, double Median, double Upper) TukeyHinges(IReadOnlyList<double> values)
    {
        var x = values.Where(v => !double.IsNaN(v)).OrderBy(v => v).ToArray();
        int n = x.Length;
        if (n == 0) return (double.NaN, double.NaN, double.NaN);
        double Med(int lo, int hi)
        {
            int len = hi - lo + 1;
            return len % 2 == 1 ? x[lo + len / 2] : (x[lo + len / 2 - 1] + x[lo + len / 2]) / 2;
        }
        double median = Med(0, n - 1);
        int half = (n + 1) / 2;
        return (Med(0, half - 1), median, Med(n - half, n - 1));
    }
}
