using MathNet.Numerics;
using MathNet.Numerics.Distributions;
using M = System.Math;

namespace StatForge.Stats.Math;

/// <summary>
/// Studentized range distribution (Copenhaver &amp; Holland 1988, as implemented in R's ptukey),
/// used by Tukey HSD and Games-Howell.
/// </summary>
public static class Tukey
{
    private static readonly double[] XLeg =
    [
        0.981560634246719250690549090149, 0.904117256370474856678465866119, 0.769902674194304687036893833213,
        0.587317954286617447296702418941, 0.367831498998180193752691536644, 0.125233408511468915472441369464,
    ];

    private static readonly double[] ALeg =
    [
        0.047175336386511827194615961485, 0.106939325995318430960254718194, 0.160078328543346226334652529543,
        0.203167426723065921749064455810, 0.233492536538354808760849898925, 0.249147045813402785000562436043,
    ];

    private static readonly double[] XLegQ =
    [
        0.989400934991649932596154173450, 0.944575023073232576077988415535, 0.865631202387831743880467897712,
        0.755404408355003033895101194847, 0.617876244402643748446671764049, 0.458016777657227386342419442984,
        0.281603550779258913230460501460, 0.950125098376374401853193354250e-1,
    ];

    private static readonly double[] ALegQ =
    [
        0.271524594117540948517805724560e-1, 0.622535239386478928628438369944e-1, 0.951585116824927848099251076022e-1,
        0.124628971255533872052476282192, 0.149595988816576732081501730547, 0.169156519395002538189312079030,
        0.182603415044923588866763667969, 0.189450610455068496285396723208,
    ];

    private static double Pnorm(double x, double mu = 0) => Normal.CDF(mu, 1, x);

    private static double WProb(double w, double rr, double cc)
    {
        const int nleg = 12, ihalf = 6;
        const double c1 = -30, c3 = 60, bb = 8, wlar = 3, wincr1 = 2, wincr2 = 3;
        double qsqz = w * 0.5;
        if (qsqz >= bb) return 1.0;
        double prW = 2 * Pnorm(qsqz) - 1;
        prW = prW >= 1 ? 1 : M.Pow(prW, cc);
        double wincr = w > wlar ? wincr1 : wincr2;
        double blb = qsqz;
        double binc = (bb - qsqz) / wincr;
        double bub = blb + binc;
        double einsum = 0;
        double cc1 = cc - 1;
        for (int wi = 1; wi <= wincr; wi++)
        {
            double elsum = 0;
            double a = 0.5 * (bub + blb);
            double b = 0.5 * (bub - blb);
            for (int jj = 1; jj <= nleg; jj++)
            {
                int j;
                double xx;
                if (ihalf < jj) { j = nleg - jj + 1; xx = XLeg[j - 1]; }
                else { j = jj; xx = -XLeg[j - 1]; }
                double c = b * xx;
                double ac = a + c;
                double qexpo = ac * ac;
                if (qexpo > c3) break;
                double pplus = 2 * Pnorm(ac);
                double pminus = 2 * Pnorm(ac, w);
                double rinsum = pplus * 0.5 - pminus * 0.5;
                if (rinsum >= M.Exp(c1 / cc1))
                {
                    rinsum = ALeg[j - 1] * M.Exp(-(0.5 * qexpo)) * M.Pow(rinsum, cc1);
                    elsum += rinsum;
                }
            }
            elsum *= 2 * b * cc / M.Sqrt(2 * M.PI);
            einsum += elsum;
            blb = bub;
            bub += binc;
        }
        prW += einsum;
        if (prW <= M.Exp(c1 / rr)) return 0;
        prW = M.Pow(prW, rr);
        return prW >= 1 ? 1 : prW;
    }

    /// <summary>P(Q ≤ q) for the studentized range with <paramref name="k"/> means and <paramref name="df"/> error df.</summary>
    public static double Cdf(double q, double k, double df, double ranges = 1)
    {
        if (q <= 0) return 0;
        if (df < 2 || k < 2) return double.NaN;
        const int nlegq = 16, ihalfq = 8;
        const double eps1 = -30, eps2 = 1e-14, dhaf = 100, dquar = 800, deigh = 5000, dlarg = 25000;
        if (df > dlarg) return WProb(q, ranges, k);
        double f2 = df * 0.5;
        double f2lf = f2 * M.Log(df) - df * M.Log(2) - SpecialFunctions.GammaLn(f2);
        double f21 = f2 - 1;
        double ff4 = df * 0.25;
        double ulen = df <= dhaf ? 1 : df <= dquar ? 0.5 : df <= deigh ? 0.25 : 0.125;
        f2lf += M.Log(ulen);
        double ans = 0;
        for (int i = 1; i <= 50; i++)
        {
            double otsum = 0;
            double twa1 = (2 * i - 1) * ulen;
            for (int jj = 1; jj <= nlegq; jj++)
            {
                int j;
                double t1;
                if (ihalfq < jj)
                {
                    j = jj - ihalfq - 1;
                    t1 = f2lf + f21 * M.Log(twa1 + XLegQ[j] * ulen) - (XLegQ[j] * ulen + twa1) * ff4;
                }
                else
                {
                    j = jj - 1;
                    t1 = f2lf + f21 * M.Log(twa1 - XLegQ[j] * ulen) + (XLegQ[j] * ulen - twa1) * ff4;
                }
                if (t1 >= eps1)
                {
                    double qsqz = ihalfq < jj
                        ? q * M.Sqrt((XLegQ[j] * ulen + twa1) * 0.5)
                        : q * M.Sqrt((-(XLegQ[j] * ulen) + twa1) * 0.5);
                    double wprb = WProb(qsqz, ranges, k);
                    otsum += wprb * ALegQ[j] * M.Exp(t1);
                }
            }
            if (i * ulen >= 1.0 && otsum <= eps2) break;
            ans += otsum;
        }
        return M.Min(1, ans);
    }

    /// <summary>Quantile of the studentized range (bisection on <see cref="Cdf"/>).</summary>
    public static double InvCdf(double p, double k, double df)
    {
        double lo = 0, hi = 1;
        while (Cdf(hi, k, df) < p && hi < 1000) hi *= 2;
        for (int i = 0; i < 100; i++)
        {
            double mid = (lo + hi) / 2;
            if (Cdf(mid, k, df) < p) lo = mid; else hi = mid;
            if (hi - lo < 1e-10) break;
        }
        return (lo + hi) / 2;
    }
}
