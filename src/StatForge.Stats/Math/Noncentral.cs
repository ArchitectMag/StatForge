using MathNet.Numerics;
using MathNet.Numerics.Distributions;
using M = System.Math;

namespace StatForge.Stats.Math;

/// <summary>Noncentral t and F probabilities for power analysis.</summary>
public static class Noncentral
{
    /// <summary>
    /// Upper tail P(T &gt; c) of the noncentral t distribution with <paramref name="df"/> degrees of freedom and noncentrality
    /// <paramref name="delta"/>: E[1 - Phi(c * sqrt(V/df) - delta)] over V ~ chi-square(df), integrated numerically.
    /// </summary>
    public static double TUpper(double c, double df, double delta)
    {
        if (double.IsPositiveInfinity(df)) return 1 - Normal.CDF(0, 1, c - delta);
        // Integrate over s = sqrt(V/df), whose density is that of a scaled chi distribution.
        double logNorm = M.Log(2) + (df / 2) * M.Log(df / 2) - SpecialFunctions.GammaLn(df / 2);
        double Dens(double s) => s <= 0 ? 0 : M.Exp(logNorm + (df - 1) * M.Log(s) - df * s * s / 2);
        double sd = M.Sqrt(1 / (2 * df));
        double lo = M.Max(0, 1 - 12 * sd - 0.5 / M.Sqrt(df)), hi = 1 + 14 * sd + 2 / M.Sqrt(df);
        if (df < 4) { lo = 0; hi = 12; }
        double f(double s) => Dens(s) * (1 - Normal.CDF(0, 1, c * s - delta));
        return M.Min(1, M.Max(0, Integrate.OnClosedInterval(f, lo, hi, 1e-12)));
    }

    /// <summary>Power of a t test: two-sided uses both tails at alpha/2; one-sided the upper tail in the direction of |delta|.</summary>
    public static double TPower(double delta, double df, double alpha, bool twoSided)
    {
        delta = M.Abs(delta);
        if (twoSided)
        {
            double c = StudentT.InvCDF(0, 1, df, 1 - alpha / 2);
            return TUpper(c, df, delta) + TUpper(c, df, -delta);
        }
        return TUpper(StudentT.InvCDF(0, 1, df, 1 - alpha), df, delta);
    }

    /// <summary>CDF of the noncentral F distribution as a Poisson mixture of incomplete beta functions.</summary>
    public static double FCdf(double f, double df1, double df2, double lambda)
    {
        if (f <= 0) return 0;
        double x = df1 * f / (df1 * f + df2);
        double half = lambda / 2;
        if (half <= 0) return SpecialFunctions.BetaRegularized(df1 / 2, df2 / 2, x);
        double sum = 0;
        for (int j = 0; j < 1_000_000; j++)
        {
            double w = M.Exp(-half + j * M.Log(half) - SpecialFunctions.GammaLn(j + 1));
            sum += w * SpecialFunctions.BetaRegularized(df1 / 2 + j, df2 / 2, x);
            if (j > half && w < 1e-17) break;
        }
        return M.Min(1, M.Max(0, sum));
    }

    public static double FPower(double lambda, double df1, double df2, double alpha) =>
        1 - FCdf(FisherSnedecor.InvCDF(df1, df2, 1 - alpha), df1, df2, lambda);
}
