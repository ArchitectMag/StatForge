using MathNet.Numerics.LinearAlgebra;
using M = System.Math;

namespace StatForge.Stats.Math;

/// <summary>
/// Linear quantile regression: minimizes sum rho_tau(y - X b) with the Frisch-Newton primal-dual interior point method
/// (Portnoy and Koenker, 1997) on the dual problem, then moves the solution to the nearby basic (vertex) solution.
/// </summary>
public static class QuantileFit
{
    public static double Check(double u, double tau) => u >= 0 ? tau * u : (tau - 1) * u;

    public static double Objective(double[][] X, double[] y, double[] b, double tau)
    {
        double sum = 0;
        for (int i = 0; i < y.Length; i++) sum += Check(y[i] - Dot(X[i], b), tau);
        return sum;
    }

    private static double Dot(double[] a, double[] b)
    {
        double s = 0;
        for (int k = 0; k < a.Length; k++) s += a[k] * b[k];
        return s;
    }

    /// <summary>Returns the coefficients, or throws when the design is singular.</summary>
    public static double[] Fit(double[][] X, double[] y, double tau, int maxIter = 100, double tol = 1e-12)
    {
        int n = y.Length, p = X[0].Length;
        var Xm = Matrix<double>.Build.DenseOfRowArrays(X);
        var Y = Vector<double>.Build.DenseOfArray(y);
        double scale = y.Select(M.Abs).DefaultIfEmpty(0).Max() + 1;

        // Dual: max y'a subject to X'a = (1 - tau) X'1, 0 <= a <= 1; written as min c'x with c = -y.
        var x = Vector<double>.Build.Dense(n, 1 - tau);
        var s = Vector<double>.Build.Dense(n, tau);
        var xtx = Xm.TransposeThisAndMultiply(Xm);
        var dual = xtx.Solve(Xm.TransposeThisAndMultiply(-Y));
        if (dual.Any(double.IsNaN)) throw new InvalidOperationException("singular design");
        var r = -Y - Xm * dual;
        double delta = 1e-3 * (r.Select(M.Abs).Average() + 1e-8 * scale);
        var z = r.Map(v => M.Max(v, 0) + delta);
        var w = r.Map(v => M.Max(-v, 0) + delta);

        const double beta = 0.99995;
        for (int it = 0; it < maxIter; it++)
        {
            double gap = x.DotProduct(z) + s.DotProduct(w);
            if (gap < tol * scale * n) break;
            var q = Vector<double>.Build.Dense(n, i => 1 / (z[i] / x[i] + w[i] / s[i]));
            var Q = Xm.Clone();
            for (int i = 0; i < n; i++) Q.SetRow(i, Xm.Row(i) * q[i]);
            var Mmat = Xm.TransposeThisAndMultiply(Q);
            var chol = Mmat.Cholesky();

            // Affine (predictor) direction.
            var rr = z - w;
            var dy = chol.Solve(Xm.TransposeThisAndMultiply(q.PointwiseMultiply(rr)));
            var dx = q.PointwiseMultiply(Xm * dy - rr);
            var ds = -dx;
            var dz = -z - z.PointwiseMultiply(dx).PointwiseDivide(x);
            var dw = -w - w.PointwiseMultiply(ds).PointwiseDivide(s);
            var (fp, fd) = Steps(x, s, z, w, dx, ds, dz, dw, beta);

            if (M.Min(fp, fd) < 1)
            {
                // Mehrotra corrector with centering.
                double mu = x.DotProduct(z) + s.DotProduct(w);
                double g = (z + fd * dz).DotProduct(x + fp * dx) + (w + fd * dw).DotProduct(s + fp * ds);
                mu = mu * M.Pow(g / mu, 3) / (2 * n);
                var rz = Vector<double>.Build.Dense(n, i => (mu - x[i] * z[i] - dx[i] * dz[i]) / x[i]);
                var rw = Vector<double>.Build.Dense(n, i => (mu - s[i] * w[i] - ds[i] * dw[i]) / s[i]);
                var diff = rz - rw;
                dy = chol.Solve(-Xm.TransposeThisAndMultiply(q.PointwiseMultiply(diff)));
                dx = q.PointwiseMultiply(Xm * dy + diff);
                ds = -dx;
                dz = rz - z.PointwiseDivide(x).PointwiseMultiply(dx);
                dw = rw + w.PointwiseDivide(s).PointwiseMultiply(dx);
                (fp, fd) = Steps(x, s, z, w, dx, ds, dz, dw, beta);
            }
            x += fp * dx; s += fp * ds;
            dual += fd * dy; z += fd * dz; w += fd * dw;
        }
        var b = (-dual).ToArray();
        return Polish(X, y, b, tau);
    }

    private static (double Fp, double Fd) Steps(Vector<double> x, Vector<double> s, Vector<double> z, Vector<double> w,
        Vector<double> dx, Vector<double> ds, Vector<double> dz, Vector<double> dw, double beta)
    {
        double fp = double.PositiveInfinity, fd = double.PositiveInfinity;
        for (int i = 0; i < x.Count; i++)
        {
            if (dx[i] < 0) fp = M.Min(fp, -x[i] / dx[i]);
            if (ds[i] < 0) fp = M.Min(fp, -s[i] / ds[i]);
            if (dz[i] < 0) fd = M.Min(fd, -z[i] / dz[i]);
            if (dw[i] < 0) fd = M.Min(fd, -w[i] / dw[i]);
        }
        return (M.Min(1, beta * fp), M.Min(1, beta * fd));
    }

    /// <summary>
    /// The interior point solution lies within tolerance of an optimal vertex, where p residuals are zero: interpolate the
    /// p observations with the smallest residuals (linearly independent) and keep that fit when it is at least as good.
    /// </summary>
    private static double[] Polish(double[][] X, double[] y, double[] b, double tau)
    {
        int n = y.Length, p = b.Length;
        var order = Enumerable.Range(0, n).OrderBy(i => M.Abs(y[i] - Dot(X[i], b))).ToList();
        var basis = new List<int>();
        var ortho = new List<double[]>();
        foreach (int i in order)
        {
            var v = (double[])X[i].Clone();
            foreach (var u in ortho)
            {
                double d = Dot(v, u);
                for (int k = 0; k < p; k++) v[k] -= d * u[k];
            }
            double norm = M.Sqrt(Dot(v, v)), size = M.Sqrt(Dot(X[i], X[i]));
            if (norm <= 1e-9 * M.Max(size, 1)) continue;
            ortho.Add(v.Select(a => a / norm).ToArray());
            basis.Add(i);
            if (basis.Count == p) break;
        }
        if (basis.Count < p) return b;
        var A = Matrix<double>.Build.DenseOfRowArrays(basis.Select(i => X[i]));
        var exact = A.Solve(Vector<double>.Build.DenseOfEnumerable(basis.Select(i => y[i]))).ToArray();
        if (exact.Any(v => double.IsNaN(v) || double.IsInfinity(v))) return b;
        double f0 = Objective(X, y, b, tau), f1 = Objective(X, y, exact, tau);
        return f1 <= f0 + 1e-10 * (M.Abs(f0) + 1) ? exact : b;
    }
}
