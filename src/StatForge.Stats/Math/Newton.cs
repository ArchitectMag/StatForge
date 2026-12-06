using MathNet.Numerics.LinearAlgebra;
using M = System.Math;

namespace StatForge.Stats.Math;

/// <summary>Result of a maximum likelihood fit: estimates, their covariance (inverse information) and the log-likelihood.</summary>
public sealed record MleFit(double[] B, Matrix<double> Cov, double LogLik, int Iterations, bool Converged)
{
    public double Se(int j) => M.Sqrt(Cov[j, j]);
    public double Minus2LL => -2 * LogLik;
}

/// <summary>
/// Newton-Raphson maximization with step halving. The objective returns the log-likelihood and its gradient, and
/// optionally the Hessian; without one, the Hessian is taken from central differences of the gradient.
/// </summary>
public static class Newton
{
    public delegate (double LogLik, double[] Gradient, Matrix<double>? Hessian) Objective(double[] b);

    public static MleFit? Maximize(Objective f, double[] start, int maxIter = 100, double tol = 1e-8, Func<double[], bool>? valid = null)
    {
        var b = (double[])start.Clone();
        var (ll, g, h) = f(b);
        if (double.IsNaN(ll)) return null;
        bool converged = false;
        int iter = 0;
        Matrix<double> H = h ?? NumericHessian(f, b);
        for (iter = 1; iter <= maxIter; iter++)
        {
            var negH = -H;
            Vector<double> step;
            try { step = negH.Solve(Vector<double>.Build.DenseOfArray(g)); }
            catch (Exception) { return null; }
            if (step.Any(double.IsNaN)) return null;
            double t = 1;
            double[] nb = b;
            double nll = double.NaN;
            double[] ng = g;
            Matrix<double>? nh = null;
            for (int half = 0; half < 30; half++)
            {
                nb = b.Select((v, j) => v + t * step[j]).ToArray();
                if (valid == null || valid(nb))
                {
                    (nll, ng, nh) = f(nb);
                    if (!double.IsNaN(nll) && nll >= ll - 1e-10) break;
                }
                t /= 2;
                nll = double.NaN;
            }
            if (double.IsNaN(nll)) break;
            double change = M.Abs(nll - ll);
            double maxStep = step.Select(M.Abs).Max() * t;
            b = nb; ll = nll; g = ng;
            H = nh ?? NumericHessian(f, b);
            if (change < tol * (M.Abs(ll) + 1) && maxStep < 1e-6) { converged = true; break; }
        }
        Matrix<double> cov;
        try { cov = (-H).Inverse(); }
        catch (Exception) { return null; }
        return new MleFit(b, cov, ll, M.Min(iter, maxIter), converged);
    }

    public static Matrix<double> NumericHessian(Objective f, double[] b)
    {
        int p = b.Length;
        var H = Matrix<double>.Build.Dense(p, p);
        for (int j = 0; j < p; j++)
        {
            double h = 1e-5 * M.Max(1, M.Abs(b[j]));
            var up = (double[])b.Clone(); up[j] += h;
            var dn = (double[])b.Clone(); dn[j] -= h;
            var gu = f(up).Gradient;
            var gd = f(dn).Gradient;
            for (int k = 0; k < p; k++) H[k, j] = (gu[k] - gd[k]) / (2 * h);
        }
        return (H + H.Transpose()) / 2;
    }
}
