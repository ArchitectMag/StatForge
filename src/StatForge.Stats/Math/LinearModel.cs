using MathNet.Numerics.LinearAlgebra;
using M = System.Math;

namespace StatForge.Stats.Math;

/// <summary>
/// Weighted least squares on an explicit design matrix (the constant, if any, is one of its columns).
/// Used by GLM, where many nested models are fitted and the design comes from coded factors.
/// </summary>
public sealed class LinearModel
{
    public required Vector<double> B { get; init; }
    /// <summary>(X'WX)^-1; multiply by the error mean square for the covariance of <see cref="B"/>.</summary>
    public required Matrix<double> XtwxInverse { get; init; }
    public required double Sse { get; init; }
    public required double[] Residuals { get; init; }
    public required double[] Fitted { get; init; }

    /// <summary>Fits y on X with case weights w. Null when X'WX is singular (for example, an empty cell).</summary>
    public static LinearModel? Fit(Matrix<double> x, IReadOnlyList<double> y, IReadOnlyList<double> w)
    {
        int n = x.RowCount, p = x.ColumnCount;
        var Y = Vector<double>.Build.DenseOfEnumerable(y);
        if (p == 0)
        {
            double sse0 = 0;
            for (int i = 0; i < n; i++) sse0 += w[i] * Y[i] * Y[i];
            return new LinearModel
            {
                B = Vector<double>.Build.Dense(0), XtwxInverse = Matrix<double>.Build.Dense(0, 0), Sse = sse0,
                Residuals = Y.ToArray(), Fitted = new double[n],
            };
        }
        var xw = x.Clone();
        for (int i = 0; i < n; i++) xw.SetRow(i, x.Row(i) * w[i]);
        var xtx = x.TransposeThisAndMultiply(xw);
        // Reject (near-)singular designs relative to the scale of X'WX.
        var evd = xtx.Evd(Symmetricity.Symmetric);
        double maxEig = evd.EigenValues.Max(e => e.Real), minEig = evd.EigenValues.Min(e => e.Real);
        if (!(maxEig > 0) || minEig <= maxEig * 1e-12) return null;
        var inv = xtx.Inverse();
        var b = inv * xw.TransposeThisAndMultiply(Y);
        var fitted = x * b;
        var res = Y - fitted;
        double sse = 0;
        for (int i = 0; i < n; i++) sse += w[i] * res[i] * res[i];
        return new LinearModel { B = b, XtwxInverse = inv, Sse = M.Max(sse, 0), Residuals = res.ToArray(), Fitted = fitted.ToArray() };
    }
}
