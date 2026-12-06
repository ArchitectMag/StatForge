using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using M = System.Math;

namespace StatForge.Stats.Math;

/// <summary>Weighted least squares fit with the statistics SPSS REGRESSION reports.</summary>
public sealed class OlsFit
{
    public required int K { get; init; }                // predictors (without constant)
    public required bool Intercept { get; init; }
    public required double[] B { get; init; }           // [constant?, b1..bk]
    public required double[] Se { get; init; }
    public required double[] T { get; init; }
    public required double[] P { get; init; }
    public required double[] Beta { get; init; }        // standardized, for predictors only
    public required double[] Tolerance { get; init; }
    public required double W { get; init; }            // sum of weights (N)
    public required double SsReg { get; init; }
    public required double SsRes { get; init; }
    public required double DfReg { get; init; }
    public required double DfRes { get; init; }
    public required double[] Fitted { get; init; }
    public required double[] Residuals { get; init; }
    public required Matrix<double> CovB { get; init; }
    public required double[] Leverage { get; init; }

    public double SsTotal => SsReg + SsRes;
    public double RSquare => SsTotal > 0 ? SsReg / SsTotal : double.NaN;
    public double R => M.Sqrt(RSquare);
    public double AdjRSquare => 1 - (1 - RSquare) * (W - (Intercept ? 1 : 0)) / DfRes;
    public double MsRes => SsRes / DfRes;
    public double See => M.Sqrt(MsRes);
    public double F => SsReg / DfReg / MsRes;
    public double PF => DfReg > 0 ? 1 - FisherSnedecor.CDF(DfReg, DfRes, F) : double.NaN;

    public static OlsFit? Fit(IReadOnlyList<double> y, IReadOnlyList<double[]> x, IReadOnlyList<double> w, bool intercept = true)
    {
        int n = y.Count;
        int k = x.Count == 0 ? 0 : x[0].Length;
        int p = k + (intercept ? 1 : 0);
        if (n == 0 || p == 0) return null;
        var X = Matrix<double>.Build.Dense(n, p, (i, j) => intercept ? (j == 0 ? 1 : x[i][j - 1]) : x[i][j]);
        var Wv = Vector<double>.Build.DenseOfEnumerable(w);
        var Y = Vector<double>.Build.DenseOfEnumerable(y);
        var Xw = X.Clone();
        for (int i = 0; i < n; i++) Xw.SetRow(i, X.Row(i) * Wv[i]);
        var xtx = X.TransposeThisAndMultiply(Xw);
        if (xtx.Determinant() is var det && (double.IsNaN(det) || M.Abs(det) < 1e-300)) return null;
        var inv = xtx.Inverse();
        var b = inv * (Xw.TransposeThisAndMultiply(Y));
        var fitted = X * b;
        var res = Y - fitted;
        double W = Wv.Sum();
        double ybar = intercept ? Y.DotProduct(Wv) / W : 0;
        double ssRes = 0, ssTot = 0;
        for (int i = 0; i < n; i++)
        {
            ssRes += Wv[i] * res[i] * res[i];
            ssTot += Wv[i] * (Y[i] - ybar) * (Y[i] - ybar);
        }
        double dfRes = W - p;
        double mse = ssRes / dfRes;
        var cov = inv * mse;
        var se = Enumerable.Range(0, p).Select(j => M.Sqrt(cov[j, j])).ToArray();
        var t = b.Select((v, j) => v / se[j]).ToArray();
        var pv = t.Select(tv => 2 * StudentT.CDF(0, 1, dfRes, -M.Abs(tv))).ToArray();

        // Standardized coefficients and tolerances.
        double sdY = M.Sqrt(ssTot / (W - 1));
        var beta = new double[k];
        var tol = new double[k];
        for (int j = 0; j < k; j++)
        {
            var col = x.Select(r => r[j]).ToList();
            double mx = col.Select((v, i) => v * w[i]).Sum() / W;
            double sdx = M.Sqrt(col.Select((v, i) => w[i] * (v - mx) * (v - mx)).Sum() / (W - 1));
            beta[j] = b[j + (intercept ? 1 : 0)] * sdx / sdY;
            if (k == 1) { tol[j] = 1; continue; }
            var others = x.Select(r => r.Where((_, c) => c != j).ToArray()).ToList();
            var sub = Fit(col, others, w, intercept);
            tol[j] = sub == null ? 0 : 1 - sub.RSquare;
        }
        var lev = new double[n];
        for (int i = 0; i < n; i++)
        {
            var xi = X.Row(i);
            lev[i] = Wv[i] * xi.DotProduct(inv * xi);
        }
        return new OlsFit
        {
            K = k, Intercept = intercept, B = b.ToArray(), Se = se, T = t, P = pv, Beta = beta, Tolerance = tol, W = W,
            SsReg = ssTot - ssRes, SsRes = ssRes, DfReg = k, DfRes = dfRes, Fitted = fitted.ToArray(), Residuals = res.ToArray(),
            CovB = cov, Leverage = lev,
        };
    }
}

/// <summary>Binary logistic regression by Newton-Raphson (IRLS), with SPSS LOGISTIC REGRESSION statistics.</summary>
public sealed class LogitFit
{
    public required double[] B { get; init; }      // [constant, b1..bk]
    public required double[] Se { get; init; }
    public required double[] Prob { get; init; }   // fitted P(y=1)
    public required double LogLik { get; init; }
    public required int Iterations { get; init; }
    public required Matrix<double> Cov { get; init; }

    public double Minus2LL => -2 * LogLik;
    public double Wald(int j) => B[j] * B[j] / (Se[j] * Se[j]);

    public static LogitFit? Fit(IReadOnlyList<double> y, IReadOnlyList<double[]> x, IReadOnlyList<double> w, int maxIter = 20, double tol = 0.001)
    {
        int n = y.Count;
        int p = (x.Count == 0 ? 0 : x[0].Length) + 1;
        var X = Matrix<double>.Build.Dense(n, p, (i, j) => j == 0 ? 1 : x[i][j - 1]);
        var b = Vector<double>.Build.Dense(p);
        double ybar = y.Select((v, i) => v * w[i]).Sum() / w.Sum();
        b[0] = M.Log(ybar / (1 - ybar));
        var prob = new double[n];
        Matrix<double>? cov = null;
        double ll = double.NaN;
        int iter;
        for (iter = 1; iter <= maxIter; iter++)
        {
            var eta = X * b;
            for (int i = 0; i < n; i++) prob[i] = 1 / (1 + M.Exp(-eta[i]));
            var grad = Vector<double>.Build.Dense(p);
            var info = Matrix<double>.Build.Dense(p, p);
            for (int i = 0; i < n; i++)
            {
                var xi = X.Row(i);
                grad += xi * (w[i] * (y[i] - prob[i]));
                info += xi.OuterProduct(xi) * (w[i] * prob[i] * (1 - prob[i]));
            }
            if (M.Abs(info.Determinant()) < 1e-300) return null;
            cov = info.Inverse();
            var step = cov * grad;
            b += step;
            // SPSS BCON: stop when every parameter estimate changes by less than .001.
            bool converged = Enumerable.Range(0, p).All(j => M.Abs(step[j]) < tol);
            if (converged) break;
        }
        var etaF = X * b;
        ll = 0;
        for (int i = 0; i < n; i++)
        {
            prob[i] = 1 / (1 + M.Exp(-etaF[i]));
            double pi = M.Clamp(prob[i], 1e-15, 1 - 1e-15);
            ll += w[i] * (y[i] * M.Log(pi) + (1 - y[i]) * M.Log(1 - pi));
        }
        var infoF = Matrix<double>.Build.Dense(p, p);
        for (int i = 0; i < n; i++) { var xi = X.Row(i); infoF += xi.OuterProduct(xi) * (w[i] * prob[i] * (1 - prob[i])); }
        cov = infoF.Inverse();
        return new LogitFit
        {
            B = b.ToArray(), Se = Enumerable.Range(0, p).Select(j => M.Sqrt(cov[j, j])).ToArray(), Prob = prob.ToArray(),
            LogLik = ll, Iterations = M.Min(iter, maxIter), Cov = cov,
        };
    }

    /// <summary>Efficient score statistic for adding <paramref name="z"/> to a model with fitted probabilities.</summary>
    public static double ScoreTest(IReadOnlyList<double> y, IReadOnlyList<double[]> x, IReadOnlyList<double> w, IReadOnlyList<double> prob, IReadOnlyList<double[]> z)
    {
        int n = y.Count, p = (x.Count == 0 ? 0 : x[0].Length) + 1, q = z[0].Length;
        var X = Matrix<double>.Build.Dense(n, p, (i, j) => j == 0 ? 1 : x[i][j - 1]);
        var Z = Matrix<double>.Build.Dense(n, q, (i, j) => z[i][j]);
        var V = Vector<double>.Build.Dense(n, i => w[i] * prob[i] * (1 - prob[i]));
        var U = Vector<double>.Build.Dense(q);
        for (int i = 0; i < n; i++) U += Z.Row(i) * (w[i] * (y[i] - prob[i]));
        Matrix<double> Wt(Matrix<double> A, Matrix<double> B2)
        {
            var r = Matrix<double>.Build.Dense(A.ColumnCount, B2.ColumnCount);
            for (int i = 0; i < n; i++) r += A.Row(i).OuterProduct(B2.Row(i)) * V[i];
            return r;
        }
        var zz = Wt(Z, Z); var zx = Wt(Z, X); var xx = Wt(X, X);
        var schur = zz - zx * xx.Inverse() * zx.Transpose();
        return U * (schur.Inverse() * U);
    }
}
