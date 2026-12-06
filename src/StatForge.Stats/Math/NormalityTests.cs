using MathNet.Numerics.Distributions;
using M = System.Math;

namespace StatForge.Stats.Math;

public static class NormalityTests
{
    /// <summary>
    /// Shapiro-Wilk W and p-value using Royston's (1992/1995) approximation, valid for 3 ≤ n ≤ 5000.
    /// </summary>
    public static (double W, double P) ShapiroWilk(double[] data)
    {
        var x = data.Where(v => !double.IsNaN(v)).OrderBy(v => v).ToArray();
        int n = x.Length;
        if (n < 3 || n > 5000) return (double.NaN, double.NaN);
        double range = x[^1] - x[0];
        if (range == 0) return (double.NaN, double.NaN);

        var a = new double[n];
        if (n == 3)
        {
            a[0] = -M.Sqrt(0.5);
            a[2] = M.Sqrt(0.5);
        }
        else
        {
            var m = new double[n];
            for (int i = 0; i < n; i++) m[i] = Normal.InvCDF(0, 1, (i + 1 - 0.375) / (n + 0.25));
            double mm = m.Sum(v => v * v);
            double u = 1 / M.Sqrt(n);
            double an = m[n - 1] / M.Sqrt(mm) + Poly(u, 0.221157, -0.147981, -2.071190, 4.434685, -2.706056);
            double an1 = m[n - 2] / M.Sqrt(mm) + Poly(u, 0.042981, -0.293762, -1.752461, 5.682633, -3.582633);
            double phi;
            int start;
            if (n > 5)
            {
                phi = (mm - 2 * m[n - 1] * m[n - 1] - 2 * m[n - 2] * m[n - 2]) / (1 - 2 * an * an - 2 * an1 * an1);
                start = 2;
                a[n - 2] = an1;
                a[1] = -an1;
            }
            else
            {
                phi = (mm - 2 * m[n - 1] * m[n - 1]) / (1 - 2 * an * an);
                start = 1;
            }
            a[n - 1] = an;
            a[0] = -an;
            for (int i = start; i < n - start; i++) a[i] = m[i] / M.Sqrt(phi);
        }

        double mean = x.Average();
        double ss = x.Sum(v => (v - mean) * (v - mean));
        double num = 0;
        for (int i = 0; i < n; i++) num += a[i] * x[i];
        double w = M.Min(1, num * num / ss);

        double p;
        if (n == 3)
        {
            p = 6 / M.PI * (M.Asin(M.Sqrt(w)) - M.Asin(M.Sqrt(0.75)));
            p = M.Max(0, M.Min(1, p));
        }
        else if (n <= 11)
        {
            double gamma = -2.273 + 0.459 * n;
            double mu = 0.5440 - 0.39978 * n + 0.025054 * n * n - 0.0006714 * n * n * n;
            double sigma = M.Exp(1.3822 - 0.77857 * n + 0.062767 * n * n - 0.0020322 * n * n * n);
            double y = M.Log(1 - w);
            if (gamma - y <= 0) return (w, 0);
            double z = (-M.Log(gamma - y) - mu) / sigma;
            p = 1 - Normal.CDF(0, 1, z);
        }
        else
        {
            double ln = M.Log(n);
            double mu = -1.5861 - 0.31082 * ln - 0.083751 * ln * ln + 0.0038915 * ln * ln * ln;
            double sigma = M.Exp(-0.4803 - 0.082676 * ln + 0.0030302 * ln * ln);
            double z = (M.Log(1 - w) - mu) / sigma;
            p = 1 - Normal.CDF(0, 1, z);
        }
        return (w, p);
    }

    private static double Poly(double u, params double[] c)
    {
        double r = 0, pw = u;
        foreach (var k in c) { r += k * pw; pw *= u; }
        return r;
    }

    /// <summary>
    /// Kolmogorov-Smirnov statistic against a normal with estimated mean/SD, with the Lilliefors
    /// significance from the Dallal-Wilkinson approximation (as SPSS EXAMINE reports it).
    /// </summary>
    public static (double D, double P) Lilliefors(double[] data)
    {
        var x = data.Where(v => !double.IsNaN(v)).OrderBy(v => v).ToArray();
        int n = x.Length;
        if (n < 5) return (n < 3 ? double.NaN : KsD(x), double.NaN);
        double d = KsD(x);
        if (double.IsNaN(d)) return (d, double.NaN);

        double kd = d, nd = n;
        if (n > 100) { kd = d * M.Pow(n / 100.0, 0.49); nd = 100; }
        double p = M.Exp(-7.01256 * kd * kd * (nd + 2.78019) + 2.99587 * kd * M.Sqrt(nd + 2.78019) - 0.122119 + 0.974598 / M.Sqrt(nd) + 1.67997 / nd);
        if (p > 0.1)
        {
            double kk = (M.Sqrt(n) - 0.01 + 0.85 / M.Sqrt(n)) * d;
            p = kk <= 0.302 ? 1
                : kk <= 0.5 ? 2.76773 - 19.828315 * kk + 80.709644 * kk * kk - 138.55152 * kk * kk * kk + 81.218052 * M.Pow(kk, 4)
                : kk <= 0.9 ? -4.901232 + 40.662806 * kk - 97.490286 * kk * kk + 94.029866 * kk * kk * kk - 32.355711 * M.Pow(kk, 4)
                : kk <= 1.31 ? 6.198765 - 19.558097 * kk + 23.186922 * kk * kk - 12.234627 * kk * kk * kk + 2.423045 * M.Pow(kk, 4)
                : 0;
        }
        return (d, M.Max(0, M.Min(1, p)));
    }

    private static double KsD(double[] sorted)
    {
        int n = sorted.Length;
        double mean = sorted.Average();
        double sd = M.Sqrt(sorted.Sum(v => (v - mean) * (v - mean)) / (n - 1));
        if (sd == 0) return double.NaN;
        double d = 0;
        for (int i = 0; i < n; i++)
        {
            double f = Normal.CDF(mean, sd, sorted[i]);
            d = M.Max(d, M.Max((i + 1.0) / n - f, f - (double)i / n));
        }
        return d;
    }
}
