using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// ARIMA: (seasonal) ARIMA models with optional regressors by exact maximum likelihood: the Kalman filter gives the exact
/// likelihood of the ARMA errors of the differenced series, which Levenberg-Marquardt maximizes. AREG: regression with
/// first-order autoregressive errors by Prais-Winsten, Cochrane-Orcutt or exact maximum likelihood.
/// AR and MA coefficients use the Box-Jenkins signs: (1 - φB)(w - μ) = (1 - θB)a.
/// </summary>
public static class ArimaProcedure
{
    public static void RegisterAll()
    {
        Session.Register("ARIMA", "ARIMA", Arima);
        Session.Register("AREG", "Autoregression", Areg);
    }

    public sealed record ArimaSpec(int[] Ar, int D, int[] Ma, int[] Sar, int SD, int[] Sma, int Period, bool Constant)
    {
        public int ArmaCount => Ar.Length + Ma.Length + Sar.Length + Sma.Length;
    }

    public sealed class ArimaFit
    {
        public required ArimaSpec Spec { get; init; }
        /// <summary>AR, MA, seasonal AR, seasonal MA, regression coefficients, constant (the mean of the differenced series).</summary>
        public required double[] Params { get; init; }
        public required double[,]? Cov { get; init; }
        public required double Sigma2 { get; init; }
        public required double LogLik { get; init; }
        public required double[] Innovations { get; init; }
        public required double[] Variances { get; init; }
        public required double[] NextState { get; init; }
        public required int Iterations { get; init; }
        public required bool Converged { get; init; }
        public int N => Innovations.Length;
        public int K => Params.Length;
    }

    // ---- Polynomials ------------------------------------------------------------------------------

    internal static double[] Mul(double[] a, double[] b)
    {
        var r = new double[a.Length + b.Length - 1];
        for (int i = 0; i < a.Length; i++)
            for (int j = 0; j < b.Length; j++) r[i + j] += a[i] * b[j];
        return r;
    }

    /// <summary>1 - Σ coef_i B^(lag_i · scale).</summary>
    private static double[] Operator(int[] lags, ReadOnlySpan<double> coef, int scale)
    {
        var r = new double[(lags.Length == 0 ? 0 : lags.Max() * scale) + 1];
        r[0] = 1;
        for (int i = 0; i < lags.Length; i++) r[lags[i] * scale] -= coef[i];
        return r;
    }

    /// <summary>The expanded AR coefficients c (w_t = Σ c_j w_(t-j) + ...) and MA coefficients m (... + a_t + Σ m_j a_(t-j)).</summary>
    internal static (double[] Ar, double[] Ma) Expand(ArimaSpec s, ReadOnlySpan<double> prm)
    {
        int o = 0;
        var ar = Operator(s.Ar, prm.Slice(o, s.Ar.Length), 1); o += s.Ar.Length;
        var ma = Operator(s.Ma, prm.Slice(o, s.Ma.Length), 1); o += s.Ma.Length;
        ar = Mul(ar, Operator(s.Sar, prm.Slice(o, s.Sar.Length), s.Period)); o += s.Sar.Length;
        ma = Mul(ma, Operator(s.Sma, prm.Slice(o, s.Sma.Length), s.Period));
        return (ar.Skip(1).Select(v => -v).ToArray(), ma.Skip(1).ToArray());
    }

    /// <summary>(1 - B)^d (1 - B^s)^D.</summary>
    internal static double[] DiffPoly(ArimaSpec s)
    {
        double[] r = [1];
        for (int i = 0; i < s.D; i++) r = Mul(r, [1, -1]);
        for (int i = 0; i < s.SD; i++) { var sp = new double[s.Period + 1]; sp[0] = 1; sp[s.Period] = -1; r = Mul(r, sp); }
        return r;
    }

    internal static double[] Difference(double[] x, double[] delta)
    {
        int l = delta.Length - 1;
        var r = new double[M.Max(0, x.Length - l)];
        for (int t = 0; t < r.Length; t++)
        {
            double v = 0;
            for (int k = 0; k <= l; k++) v += delta[k] * x[t + l - k];
            r[t] = v;
        }
        return r;
    }

    // ---- Kalman filter for a zero-mean ARMA process ---------------------------------------------------

    internal sealed record KalmanResult(double[] V, double[] F, double SumLogF, double SumV2F, double[] Next);

    /// <summary>Σ T^k Q T'^k by doubling; null when T is not stable (the AR part is not stationary).</summary>
    private static double[,]? Lyapunov(double[,] t, double[,] q)
    {
        int r = t.GetLength(0);
        var p = (double[,])q.Clone();
        var a = (double[,])t.Clone();
        for (int it = 0; it < 64; it++)
        {
            var ap = MatMul(a, p);
            var apa = MatMulT(ap, a);
            double change = 0;
            for (int i = 0; i < r; i++)
                for (int j = 0; j < r; j++) { p[i, j] += apa[i, j]; change = M.Max(change, M.Abs(apa[i, j])); }
            a = MatMul(a, a);
            double norm = 0;
            foreach (var v in a) norm = M.Max(norm, M.Abs(v));
            if (double.IsNaN(norm) || norm > 1e12) return null;
            if (norm < 1e-15 && change < 1e-13) return p;
        }
        return null;
    }

    private static double[,] MatMul(double[,] a, double[,] b)
    {
        int n = a.GetLength(0), m = b.GetLength(1), k = a.GetLength(1);
        var r = new double[n, m];
        for (int i = 0; i < n; i++)
            for (int l = 0; l < k; l++)
            {
                double v = a[i, l];
                if (v == 0) continue;
                for (int j = 0; j < m; j++) r[i, j] += v * b[l, j];
            }
        return r;
    }

    private static double[,] MatMulT(double[,] a, double[,] b)
    {
        int n = a.GetLength(0), m = b.GetLength(0), k = a.GetLength(1);
        var r = new double[n, m];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < m; j++)
            {
                double v = 0;
                for (int l = 0; l < k; l++) v += a[i, l] * b[j, l];
                r[i, j] = v;
            }
        return r;
    }

    /// <summary>True when all roots of 1 - Σ c_j z^j lie outside the unit circle (powers of the companion matrix vanish).</summary>
    private static bool Stable(double[] c)
    {
        int r = c.Length;
        if (r == 0 || c.All(v => v == 0)) return true;
        var a = new double[r, r];
        for (int i = 0; i < r; i++) a[0, i] = c[i];
        for (int i = 1; i < r; i++) a[i, i - 1] = 1;
        for (int it = 0; it < 40; it++)
        {
            a = MatMul(a, a);
            double norm = 0;
            foreach (var v in a) norm = M.Max(norm, M.Abs(v));
            if (double.IsNaN(norm) || norm > 1e12) return false;
            if (norm < 1e-12) return true;
        }
        return false;
    }

    /// <summary>Innovations and their variances (in units of σ²) of a stationary ARMA process, with the exact initial state.</summary>
    internal static KalmanResult? Kalman(double[] w, double[] c, double[] m)
    {
        int p = c.Length, q = m.Length, r = M.Max(p, q + 1);
        var T = new double[r, r];
        for (int i = 0; i < p; i++) T[i, 0] = c[i];
        for (int i = 0; i + 1 < r; i++) T[i, i + 1] = 1;
        var R = new double[r];
        R[0] = 1;
        for (int j = 1; j < r; j++) R[j] = j <= q ? m[j - 1] : 0;
        var Q = new double[r, r];
        for (int i = 0; i < r; i++)
            for (int j = 0; j < r; j++) Q[i, j] = R[i] * R[j];
        var P = Lyapunov(T, Q);
        if (P == null) return null;
        var a = new double[r];
        int n = w.Length;
        var V = new double[n];
        var F = new double[n];
        double sl = 0, sv = 0;
        var TP = new double[r, r];
        var K = new double[r];
        var na = new double[r];
        for (int t = 0; t < n; t++)
        {
            double f = P[0, 0];
            if (!(f > 0)) return null;
            double v = w[t] - a[0];
            V[t] = v; F[t] = f; sl += M.Log(f); sv += v * v / f;
            for (int i = 0; i < r; i++)
                for (int j = 0; j < r; j++) TP[i, j] = T[i, 0] * P[0, j] + (i + 1 < r ? P[i + 1, j] : 0);
            for (int i = 0; i < r; i++) K[i] = TP[i, 0] / f;
            for (int i = 0; i < r; i++) na[i] = T[i, 0] * a[0] + (i + 1 < r ? a[i + 1] : 0) + K[i] * v;
            Array.Copy(na, a, r);
            for (int i = 0; i < r; i++)
                for (int j = 0; j < r; j++) P[i, j] = TP[i, 0] * T[j, 0] + (j + 1 < r ? TP[i, j + 1] : 0) + Q[i, j] - K[i] * K[j] * f;
        }
        return new KalmanResult(V, F, sl, sv, a);
    }

    // ---- Estimation -------------------------------------------------------------------------------------

    /// <summary>The ARMA errors of the differenced series for the parameters.</summary>
    private static double[] Errors(ArimaSpec s, double[] prm, double[] yd, double[][] xd)
    {
        int o = s.ArmaCount;
        double mu = s.Constant ? prm[^1] : 0;
        var w = new double[yd.Length];
        for (int t = 0; t < yd.Length; t++)
        {
            double v = yd[t] - mu;
            for (int j = 0; j < xd.Length; j++) v -= prm[o + j] * xd[j][t];
            w[t] = v;
        }
        return w;
    }

    private static KalmanResult? Evaluate(ArimaSpec s, double[] prm, double[] yd, double[][] xd)
    {
        var (c, m) = Expand(s, prm);
        if (!Stable(m.Select(v => -v).ToArray())) return null;
        return Kalman(Errors(s, prm, yd, xd), c, m);
    }

    private static double NegProfileLogLik(KalmanResult k, int n) => 0.5 * n * (M.Log(2 * M.PI) + M.Log(k.SumV2F / n) + 1) + 0.5 * k.SumLogF;

    /// <summary>Exact ML fit of the model to the differenced series <paramref name="yd"/> with differenced regressors <paramref name="xd"/>.</summary>
    public static ArimaFit Fit(ArimaSpec s, double[] yd, double[][] xd, double[]? start, int maxIter = 100)
    {
        int n = yd.Length, k = s.ArmaCount + xd.Length + (s.Constant ? 1 : 0);
        if (n <= k) throw new SyntaxException("ARIMA: too few cases for the number of parameters.");
        var prm = new double[k];
        if (start != null) Array.Copy(start, prm, k);
        else
        {
            for (int i = 0; i < s.ArmaCount; i++) prm[i] = 0.1;
            // Regression coefficients and constant from ordinary least squares.
            int r = xd.Length + (s.Constant ? 1 : 0);
            if (r > 0)
            {
                var X = Matrix<double>.Build.Dense(n, r, (i, j) => j < xd.Length ? xd[j][i] : 1);
                var b = X.QR().Solve(Vector<double>.Build.DenseOfArray(yd));
                for (int j = 0; j < r; j++) prm[s.ArmaCount + j] = b[j];
            }
        }
        double[]? Residuals(double[] th)
        {
            var kr = Evaluate(s, th, yd, xd);
            if (kr == null) return null;
            double g = M.Exp(kr.SumLogF / (2.0 * n));
            return kr.V.Select((v, t) => v / M.Sqrt(kr.F[t]) * g).ToArray();
        }
        if (Residuals(prm) == null)
        {
            if (start != null) throw new SyntaxException("ARIMA: the initial values give a nonstationary or noninvertible model.");
            for (int i = 0; i < s.ArmaCount; i++) prm[i] = 0;
        }
        var (est, iters, conv) = Levenberg(Residuals, prm, maxIter);
        var kres = Evaluate(s, est, yd, xd)!;
        double nll = NegProfileLogLik(kres, n);
        var cov = Covariance(th => Evaluate(s, th, yd, xd) is { } kk ? NegProfileLogLik(kk, n) : double.NaN, est);
        return new ArimaFit
        {
            Spec = s, Params = est, Cov = cov, Sigma2 = kres.SumV2F / n, LogLik = -nll, Innovations = kres.V, Variances = kres.F,
            NextState = kres.Next, Iterations = iters, Converged = conv,
        };
    }

    internal static (double[] Theta, int Iterations, bool Converged) Levenberg(Func<double[], double[]?> residuals, double[] theta0, int maxIter)
    {
        var th = theta0.ToArray();
        var r = residuals(th) ?? throw new SyntaxException("ARIMA: the model cannot be evaluated at the initial values.");
        double ssq = r.Sum(v => v * v), lambda = 1e-3;
        int k = th.Length, n = r.Length;
        if (k == 0) return (th, 0, true);
        for (int iter = 1; iter <= maxIter; iter++)
        {
            var J = Matrix<double>.Build.Dense(n, k);
            for (int j = 0; j < k; j++)
            {
                double h = 1e-6 * M.Max(1, M.Abs(th[j]));
                var tp = th.ToArray(); tp[j] += h;
                var rp = residuals(tp);
                if (rp == null) { tp[j] = th[j] - h; rp = residuals(tp); h = -h; }
                if (rp == null) continue;
                for (int i = 0; i < n; i++) J[i, j] = (rp[i] - r[i]) / h;
            }
            var A = J.TransposeThisAndMultiply(J);
            var g = J.TransposeThisAndMultiply(Vector<double>.Build.DenseOfArray(r));
            bool improved = false;
            double[]? step = null;
            while (lambda < 1e12)
            {
                var B = A.Clone();
                for (int j = 0; j < k; j++) B[j, j] += lambda * M.Max(A[j, j], 1e-12);
                var d = B.Solve(-g);
                var cand = th.Select((v, j) => v + d[j]).ToArray();
                var rc = cand.All(double.IsFinite) ? residuals(cand) : null;
                double sc = rc?.Sum(v => v * v) ?? double.PositiveInfinity;
                if (sc < ssq)
                {
                    step = d.ToArray();
                    double rel = (ssq - sc) / M.Max(ssq, 1e-300);
                    th = cand; r = rc!; ssq = sc; lambda = M.Max(lambda / 10, 1e-12);
                    improved = true;
                    if (rel < 1e-12 || step.Select((v, j) => M.Abs(v) / M.Max(1, M.Abs(th[j]))).Max() < 1e-9) return (th, iter, true);
                    break;
                }
                lambda *= 10;
            }
            if (!improved) return (th, iter, true);
        }
        return (th, maxIter, false);
    }

    /// <summary>Inverse of the numerical Hessian of <paramref name="f"/>; null when it is not positive definite.</summary>
    internal static double[,]? Covariance(Func<double[], double> f, double[] th)
    {
        int k = th.Length;
        if (k == 0) return new double[0, 0];
        var H = Matrix<double>.Build.Dense(k, k);
        var h = th.Select(v => 1e-4 * M.Max(1, M.Abs(v))).ToArray();
        double F(params (int J, double D)[] moves)
        {
            var t = th.ToArray();
            foreach (var (j, d) in moves) t[j] += d;
            return f(t);
        }
        double f0 = f(th);
        for (int i = 0; i < k; i++)
        {
            H[i, i] = (F((i, h[i])) - 2 * f0 + F((i, -h[i]))) / (h[i] * h[i]);
            for (int j = 0; j < i; j++)
            {
                double v = (F((i, h[i]), (j, h[j])) - F((i, h[i]), (j, -h[j])) - F((i, -h[i]), (j, h[j])) + F((i, -h[i]), (j, -h[j]))) / (4 * h[i] * h[j]);
                H[i, j] = H[j, i] = v;
            }
        }
        if (H.Enumerate().Any(v => !double.IsFinite(v))) return null;
        var chol = H.Cholesky();
        if (chol.Factor.Diagonal().Any(v => !(v > 0) || double.IsNaN(v))) return null;
        return chol.Solve(Matrix<double>.Build.DenseIdentity(k)).ToArray();
    }

    /// <summary>Forecasts (transformed metric) for the cases after the series and their standard errors.</summary>
    public static (double[] Mean, double[] Se) Forecast(ArimaFit fit, double[] z, double[][] xFull, int h)
    {
        var s = fit.Spec;
        var (c, m) = Expand(s, fit.Params);
        int r = M.Max(c.Length, m.Length + 1);
        var a = fit.NextState.ToArray();
        var delta = DiffPoly(s);
        int l = delta.Length - 1, n = z.Length;
        var zz = z.Concat(new double[h]).ToList();
        var mean = new double[h];
        int o = s.ArmaCount;
        for (int k = 0; k < h; k++)
        {
            double w = a[0];
            double yd = w + (s.Constant ? fit.Params[^1] : 0);
            for (int j = 0; j < xFull.Length; j++)
            {
                double xdv = 0;
                for (int q = 0; q <= l; q++) xdv += delta[q] * xFull[j][n + k - q];
                yd += fit.Params[o + j] * xdv;
            }
            double zt = yd;
            for (int q = 1; q <= l; q++) zt -= delta[q] * zz[n + k - q];
            zz[n + k] = zt;
            mean[k] = zt;
            var na = new double[r];
            for (int i = 0; i < r; i++) na[i] = (i < c.Length ? c[i] * a[0] : 0) + (i + 1 < r ? a[i + 1] : 0);
            a = na;
        }
        // ψ weights of the integrated model.
        var phiStar = Mul([1, .. c.Select(v => -v)], delta);
        var psi = new double[h];
        var se = new double[h];
        double acc = 0;
        for (int j = 0; j < h; j++)
        {
            double v = j == 0 ? 1 : (j - 1 < m.Length ? m[j - 1] : 0);
            for (int i = 1; i <= M.Min(j, phiStar.Length - 1); i++) v -= phiStar[i] * psi[j - i];
            psi[j] = v;
            acc += v * v;
            se[j] = M.Sqrt(fit.Sigma2 * acc);
        }
        return (mean, se);
    }

    // ---- ARIMA command ----------------------------------------------------------------------------------

    private static int[] Lags(Subcommand sub, string proc)
    {
        var nums = AdvancedRegression.Numbers(sub.Tokens);
        if (sub.Tokens.Any(t => t.IsPunct("("))) return nums.Select(v => (int)v).Where(v => v > 0).Distinct().Order().ToArray();
        if (nums.Count != 1 || nums[0] < 0) throw new SyntaxException($"{proc}: /{sub.Name} takes an order or a list of lags in parentheses.");
        return Enumerable.Range(1, (int)nums[0]).ToArray();
    }

    private static void Arima(Session s, Command c, OutputProcedure p)
    {
        const string proc = "ARIMA";
        var ds = s.Dataset;
        var (left, right, after) = VarList.SplitAt(ds, c.VariablesSpec(), "WITH");
        if (left.Count != 1) throw new SyntaxException($"{proc}: specify one dependent series.");
        if (after.Count > 0) throw new SyntaxException($"{proc}: unexpected '{after[0].Text}'.");
        var y = left[0];
        RequireNumeric(left.Concat(right), proc);
        if (c.HasSub("APPLY")) throw new SyntaxException($"{proc}: /APPLY is not supported in this version.");

        int[] ar = [], ma = [], sar = [], sma = [];
        int d = 0, sd = 0, period = 0;
        bool constant = !(s.Settings.TryGetValue("TSET.CONSTANT", out var tc) && tc == "NO"), log = false;
        if (c.Sub("MODEL") is { } model)
        {
            var groups = new List<List<double>>();
            List<double>? cur = null;
            var tk = model.Tokens;
            for (int i = 0; i < tk.Count; i++)
            {
                if (tk[i].IsPunct("(")) cur = [];
                else if (tk[i].IsPunct(")")) { if (cur != null) groups.Add(cur); cur = null; }
                else if (tk[i].Kind == TokenKind.Number) { if (cur != null) cur.Add(tk[i].Number); else period = (int)tk[i].Number; }
                else if (tk[i].Is("CONSTANT")) constant = true;
                else if (tk[i].Is("NOCONSTANT")) constant = false;
                else if (tk[i].Is("LN") || tk[i].Is("LOG")) log = true;
                else if (tk[i].Is("NOLOG")) log = false;
                else if (!tk[i].IsPunct("=") && !tk[i].IsPunct(",")) throw new SyntaxException($"{proc}: unexpected '{tk[i].Text}' in /MODEL.");
            }
            if (groups.Any(g => g.Count != 3 || g.Any(v => v < 0 || v != M.Floor(v)))) throw new SyntaxException($"{proc}: /MODEL orders are given as (p,d,q) and (sp,sd,sq).");
            if (groups.Count > 2) throw new SyntaxException($"{proc}: /MODEL takes at most a nonseasonal and a seasonal (p,d,q).");
            if (groups.Count > 0) { ar = Enumerable.Range(1, (int)groups[0][0]).ToArray(); d = (int)groups[0][1]; ma = Enumerable.Range(1, (int)groups[0][2]).ToArray(); }
            if (groups.Count > 1) { sar = Enumerable.Range(1, (int)groups[1][0]).ToArray(); sd = (int)groups[1][1]; sma = Enumerable.Range(1, (int)groups[1][2]).ToArray(); }
        }
        if (c.Sub("P") is { } sp1) ar = Lags(sp1, proc);
        if (c.Sub("Q") is { } sq1) ma = Lags(sq1, proc);
        if (c.Sub("SP") is { } sp2) sar = Lags(sp2, proc);
        if (c.Sub("SQ") is { } sq2) sma = Lags(sq2, proc);
        if (c.Sub("D") is { } dd) d = (int)AdvancedRegression.Numbers(dd.Tokens).FirstOrDefault(0);
        if (c.Sub("SD") is { } sdd) sd = (int)AdvancedRegression.Numbers(sdd.Tokens).FirstOrDefault(0);
        if (period == 0) period = TimeSeriesUtilities.DefaultPeriod(s);
        if ((sar.Length > 0 || sma.Length > 0 || sd > 0) && period < 2) throw new SyntaxException($"{proc}: the seasonal part needs a period: give it after the seasonal orders in /MODEL, or use DATE or TSET PERIOD.");
        if (sar.Length == 0 && sma.Length == 0 && sd == 0) period = M.Max(period, 1);
        var spec = new ArimaSpec(ar, d, ma, sar, sd, sma, period, constant);

        if (c.Sub("FORECAST") is { } fc && !fc.Has("EXACT")) p.Warn($"{proc}: forecasts always use the exact (Kalman filter) method.");
        int maxIter = c.Sub("MXITER") is { } mx ? (int)AdvancedRegression.Numbers(mx.Tokens).FirstOrDefault(100) : 100;
        double level = ForecastSupport.ConfidenceLevel(s, c.Sub("CINPCT"));

        var rows = ForecastSupport.SeriesRows(s);
        var model2 = FitFromData(s, proc, y, right, spec, log, rows, InitialValues(c, spec, right.Count), maxIter);
        Report(s, p, proc, model2, y, right, log, level, rows);
    }

    private static double[]? InitialValues(Command c, ArimaSpec spec, int nx)
    {
        string[] keys = ["AR", "MA", "SAR", "SMA", "REG", "CON"];
        if (!keys.Any(c.HasSub)) return null;
        var list = new List<double>();
        void Take(string key, int count)
        {
            var nums = c.Sub(key) is { } sub ? AdvancedRegression.Numbers(sub.Tokens) : [];
            if (nums.Count > 0 && nums.Count != count) throw new SyntaxException($"ARIMA: /{key} needs {count} initial value(s).");
            list.AddRange(nums.Count > 0 ? nums : Enumerable.Repeat(key is "REG" or "CON" ? double.NaN : 0.1, count));
        }
        Take("AR", spec.Ar.Length); Take("MA", spec.Ma.Length); Take("SAR", spec.Sar.Length); Take("SMA", spec.Sma.Length);
        Take("REG", nx);
        if (spec.Constant) Take("CON", 1);
        return list.ToArray();
    }

    internal sealed record Fitted(ArimaFit Fit, double[] Z, double[][] X, int Lead, int EndRow);

    internal static Fitted FitFromData(Session s, string proc, Variable y, List<Variable> xs, ArimaSpec spec, bool log, List<int> rows, double[]? start, int maxIter)
    {
        if (rows.Any(r => s.IsMissing(y, r) || xs.Any(x => s.IsMissing(x, r)))) throw new SyntaxException($"{proc}: the series have missing values in the estimation period; replace them first (Transform > Replace Missing Values).");
        var z = rows.Select(r => Num(s, y, r)).ToArray();
        if (log)
        {
            if (z.Any(v => v <= 0)) throw new SyntaxException($"{proc}: {y.Name} has nonpositive values, so it cannot be log transformed.");
            z = z.Select(v => M.Log(v)).ToArray();
        }
        int endRow = ForecastSupport.ForecastEnd(s, rows[^1]);
        int lead = endRow - rows[^1];
        var X = xs.Select(x => rows.Select(r => Num(s, x, r)).Concat(Enumerable.Range(rows[^1] + 1, lead).Select(r => r < s.Dataset.CaseCount && !s.IsMissing(x, r) ? Num(s, x, r) : double.NaN)).ToArray()).ToArray();
        var delta = DiffPoly(spec);
        var yd = Difference(z, delta);
        var xd = X.Select(x => Difference(x.Take(z.Length).ToArray(), delta)).ToArray();
        if (start != null)
        {
            // Missing regression / constant starting values come from least squares.
            var auto = Fit(spec, yd, xd, null, 0).Params;
            start = start.Select((v, i) => double.IsNaN(v) ? auto[i] : v).ToArray();
        }
        return new Fitted(Fit(spec, yd, xd, start, maxIter), z, X, lead, endRow);
    }

    private static string ModelText(ArimaSpec s)
    {
        static string L(int[] lags) => lags.Length == 0 ? "0" : lags.SequenceEqual(Enumerable.Range(1, lags.Length)) ? lags.Length.ToString() : "[" + string.Join(",", lags) + "]";
        string text = $"({L(s.Ar)},{s.D},{L(s.Ma)})";
        if (s.Sar.Length + s.Sma.Length + s.SD > 0) text += $"({L(s.Sar)},{s.SD},{L(s.Sma)}) {s.Period}";
        return text;
    }

    internal static List<(string Group, string Name)> ParamNames(ArimaSpec s, List<Variable> xs)
    {
        var list = new List<(string, string)>();
        list.AddRange(s.Ar.Select(l => ("Non-Seasonal Lags", $"AR{l}")));
        list.AddRange(s.Ma.Select(l => ("Non-Seasonal Lags", $"MA{l}")));
        list.AddRange(s.Sar.Select(l => ("Seasonal Lags", $"Seasonal AR{l}")));
        list.AddRange(s.Sma.Select(l => ("Seasonal Lags", $"Seasonal MA{l}")));
        list.AddRange(xs.Select(x => ("Regression Coefficients", x.Name)));
        if (s.Constant) list.Add(("Constant", "Constant"));
        return list;
    }

    private static void Report(Session s, OutputProcedure p, string proc, Fitted f, Variable y, List<Variable> xs, bool log, double level, List<int> rows)
    {
        var fit = f.Fit;
        var spec = fit.Spec;
        var md = p.Add(new PivotTable("Model Description"));
        md.Headers("Value");
        md.AddRow("Dependent Series", Cell.Of(y.DisplayName));
        if (xs.Count > 0) md.AddRow("Regressors", Cell.Of(string.Join(", ", xs.Select(x => x.Name))));
        md.AddRow("Model", Cell.Of("ARIMA" + ModelText(spec)));
        md.AddRow("Constant", Cell.Of(spec.Constant ? "Included" : "Not included"));
        md.AddRow("Transformation", Cell.Of(log ? "Natural log" : "None"));
        md.AddRow("Estimation Method", Cell.Of("Exact maximum likelihood (Kalman filter)"));
        if (!fit.Converged) p.Warn($"{proc}: the estimation did not converge in {fit.Iterations} iterations; the last estimates are shown.");

        int n = fit.N, k = fit.K;
        double rss = fit.Innovations.Sum(v => v * v), adj = fit.Sigma2 * n;
        var rd = p.Add(new PivotTable("Residual Diagnostics"));
        rd.Headers("Value");
        rd.AddRow("Number of Residuals", Cell.Count(n));
        rd.AddRow("Number of Parameters", Cell.Count(k));
        rd.AddRow("Residual df", Cell.Count(n - k));
        rd.AddRow("Adjusted Residual Sum of Squares", Cell.Num(adj, 3));
        rd.AddRow("Residual Sum of Squares", Cell.Num(rss, 3));
        rd.AddRow("Residual Variance", Cell.Num(fit.Sigma2, 3));
        rd.AddRow("Model Std. Error", Cell.Num(M.Sqrt(fit.Sigma2), 3));
        rd.AddRow("Log-Likelihood", Cell.Num(fit.LogLik, 3));
        rd.AddRow("Akaike's Information Criterion (AIC)", Cell.Num(-2 * fit.LogLik + 2 * k, 3));
        rd.AddRow("Schwarz's Bayesian Criterion (BIC)", Cell.Num(-2 * fit.LogLik + k * M.Log(n), 3));
        rd.Footnotes.Add($"Estimation converged after {fit.Iterations} iteration(s).");

        var names = ParamNames(spec, xs);
        var pe = p.Add(new PivotTable("Parameter Estimates") { RowLabelLevels = 2 });
        pe.Headers("Estimates", "Std Error", "t", "Approx Sig");
        int df = M.Max(1, n - k);
        string prev = "";
        for (int i = 0; i < k; i++)
        {
            double est = fit.Params[i], se = fit.Cov is { } cv ? M.Sqrt(cv[i, i]) : double.NaN;
            double tv = est / se;
            var row = pe.AddRow([names[i].Group, names[i].Name], Cell.Num(est, 3), Cell.Num(se, 3), Cell.Num(tv, 3),
                double.IsFinite(tv) ? Cell.Sig(2 * (1 - StudentT.CDF(0, 1, df, M.Abs(tv)))) : Cell.Empty);
            if (names[i].Group != prev) { row.GroupStart = true; prev = names[i].Group; }
        }
        pe.Footnotes.Add("AR and MA coefficients use the Box-Jenkins form (1 - φB)(w - μ) = (1 - θB)a; the constant is the mean of the differenced series.");
        if (fit.Cov == null) pe.Footnotes.Add("The covariance matrix of the estimates could not be computed (the Hessian is not positive definite).");
        if (fit.Cov is { } cov && k > 1)
        {
            var cr = p.Add(new PivotTable("Correlation Matrix"));
            cr.Headers(names.Select(nm => nm.Name).ToArray());
            for (int i = 0; i < k; i++) cr.AddRow(names[i].Name, Enumerable.Range(0, k).Select(j => Cell.Num(cov[i, j] / M.Sqrt(cov[i, i] * cov[j, j]), 3)).ToArray());
            var cvt = p.Add(new PivotTable("Covariance Matrix"));
            cvt.Headers(names.Select(nm => nm.Name).ToArray());
            for (int i = 0; i < k; i++) cvt.AddRow(names[i].Name, Enumerable.Range(0, k).Select(j => Cell.Num(cov[i, j], 4)).ToArray());
        }

        // Saved series: one-step fits over the estimation period, forecasts after it.
        var (fm, fse) = Forecast(fit, f.Z, f.X, f.Lead);
        int lag = DiffPoly(spec).Length - 1;
        double q = Normal.InvCDF(0, 1, 0.5 + level / 200);
        int total = f.EndRow + 1;
        var FIT = Enumerable.Repeat(double.NaN, total).ToArray();
        var ERR = (double[])FIT.Clone(); var LCL = (double[])FIT.Clone(); var UCL = (double[])FIT.Clone(); var SEP = (double[])FIT.Clone();
        double Back(double v) => log ? M.Exp(v) : v;
        for (int t = lag; t < rows.Count; t++)
        {
            double zf = f.Z[t] - fit.Innovations[t - lag], se = M.Sqrt(fit.Sigma2 * fit.Variances[t - lag]);
            int r = rows[t];
            FIT[r] = Back(zf); ERR[r] = f.Z[t] - zf; SEP[r] = se; LCL[r] = Back(zf - q * se); UCL[r] = Back(zf + q * se);
        }
        for (int h = 0; h < f.Lead; h++)
        {
            int r = rows[^1] + 1 + h;
            FIT[r] = Back(fm[h]); SEP[r] = fse[h]; LCL[r] = Back(fm[h] - q * fse[h]); UCL[r] = Back(fm[h] + q * fse[h]);
        }
        int idx = ForecastSupport.NextIndex(s.Dataset, "FIT", "ERR", "LCL", "UCL", "SEP");
        int dec = Dec(y, 3);
        string tag = $"MOD_{idx} {(log ? "LN " : "")}{(spec.Constant ? "CON" : "NOCON")}";
        var cols = new List<(string, string, double[], int)>
        {
            ($"FIT_{idx}", $"Fit for {y.Name} from {proc}, {tag}", FIT, dec),
            ($"ERR_{idx}", $"Error for {y.Name} from {proc}, {tag}{(log ? " (log metric)" : "")}", ERR, dec),
            ($"LCL_{idx}", $"{level:0.##}% LCL for {y.Name} from {proc}, {tag}", LCL, dec),
            ($"UCL_{idx}", $"{level:0.##}% UCL for {y.Name} from {proc}, {tag}", UCL, dec),
            ($"SEP_{idx}", $"SE of fit for {y.Name} from {proc}, {tag}{(log ? " (log metric)" : "")}", SEP, dec),
        };
        ForecastSupport.Save(s, proc, total, cols);
        if (f.Lead > 0 && xs.Count > 0 && fm.Any(double.IsNaN)) p.Warn($"{proc}: forecasts need values of the regressors in the forecast period; cases without them get no forecast.");
        if (ForecastSupport.SaveEnabled(s))
        {
            var nv = p.Add(new PivotTable("Created Series"));
            nv.Headers("Label");
            foreach (var (name, label, _, _) in cols) nv.AddRow(name, Cell.Of(label));
        }
    }

    // ---- AREG -------------------------------------------------------------------------------------------

    private static void Areg(Session s, Command c, OutputProcedure p)
    {
        const string proc = "AREG";
        var ds = s.Dataset;
        var (left, right, after) = VarList.SplitAt(ds, c.VariablesSpec(), "WITH");
        if (left.Count != 1) throw new SyntaxException($"{proc}: specify one dependent series.");
        if (after.Count > 0) throw new SyntaxException($"{proc}: unexpected '{after[0].Text}'.");
        RequireNumeric(left.Concat(right), proc);
        if (c.HasSub("APPLY")) throw new SyntaxException($"{proc}: /APPLY is not supported in this version.");
        var y = left[0];
        string method = c.Sub("METHOD") is { } mt ? (mt.Has("CO") ? "CO" : mt.Has("ML") ? "ML" : "PW") : "PW";
        bool constant = c.HasSub("NOCONSTANT") ? false : c.HasSub("CONSTANT") || !(s.Settings.TryGetValue("TSET.CONSTANT", out var tc) && tc == "NO");
        double rho0 = c.Sub("RHO") is { } rh ? AdvancedRegression.Numbers(rh.Tokens).FirstOrDefault(0) : 0;
        int maxIter = (int)(c.Sub("MXITER") is { } mx ? AdvancedRegression.Numbers(mx.Tokens).FirstOrDefault(10) : 10);
        double level = ForecastSupport.ConfidenceLevel(s, c.Sub("CIN"));
        var rows = ForecastSupport.SeriesRows(s);

        if (method == "ML")
        {
            var spec = new ArimaSpec([1], 0, [], [], 0, [], 1, constant);
            double[]? start = rho0 != 0 ? [rho0, .. Enumerable.Repeat(double.NaN, right.Count + (constant ? 1 : 0))] : null;
            var f = FitFromData(s, proc, y, right, spec, false, rows, start, M.Max(maxIter, 100));
            Report(s, p, proc, f, y, right, false, level, rows);
            return;
        }

        if (rows.Any(r => s.IsMissing(y, r) || right.Any(x => s.IsMissing(x, r)))) throw new SyntaxException($"{proc}: the series have missing values; replace them first (Transform > Replace Missing Values).");
        int n = rows.Count, kx = right.Count + (constant ? 1 : 0);
        if (n <= kx + 2) throw new SyntaxException($"{proc}: too few cases.");
        var Y = rows.Select(r => Num(s, y, r)).ToArray();
        var X = rows.Select(r => right.Select(x => Num(s, x, r)).Concat(constant ? [1.0] : []).ToArray()).ToArray();
        var res = AregFit(Y, X, method == "PW", rho0, maxIter);

        var hist = p.Add(new PivotTable("Iteration History"));
        hist.Headers("Rho (AR1)", "Durbin-Watson", "Mean Squared Error");
        foreach (var (it, k) in res.History.Select((h, k) => (h, k))) hist.AddRow(k == 0 ? "0" : k.ToString(), Cell.Num(it.Rho, 3), Cell.Num(it.Dw, 3), Cell.Num(it.Mse, 3));
        hist.Footnotes.Add($"{(method == "PW" ? "Prais-Winsten" : "Cochrane-Orcutt")} estimation {(res.Converged ? "converged" : "stopped after the maximum number of iterations")}.");

        int dfe = res.Nt - kx - 1;
        var fs = p.Add(new PivotTable("Model Fit Summary"));
        fs.Headers("R", "R Square", "Adjusted R Square", "Std. Error of the Estimate", "Durbin-Watson");
        fs.AddRow("", Cell.Num(M.Sqrt(M.Max(0, res.R2)), 3), Cell.Num(res.R2, 3), Cell.Num(1 - (1 - res.R2) * (res.Nt - 1) / dfe, 3), Cell.Num(M.Sqrt(res.Sse / dfe), 3), Cell.Num(res.History[^1].Dw, 3));
        var an = p.Add(new PivotTable("ANOVA"));
        an.Headers("Sum of Squares", "df", "Mean Square");
        an.AddRow("Regression", Cell.Num(res.Ssr, 3), Cell.Count(kx - (constant ? 1 : 0)), Cell.Num(res.Ssr / M.Max(1, kx - (constant ? 1 : 0)), 3));
        an.AddRow("Residual", Cell.Num(res.Sse, 3), Cell.Count(dfe), Cell.Num(res.Sse / dfe, 3));

        var co = p.Add(new PivotTable("Regression Coefficients"));
        co.Headers("B", "Std. Error", "t", "Approx Sig.");
        void Row(string name, double b, double se)
        {
            double tv = b / se;
            co.AddRow(name, Cell.Num(b, 3), Cell.Num(se, 3), Cell.Num(tv, 3), Cell.Sig(2 * (1 - StudentT.CDF(0, 1, dfe, M.Abs(tv)))));
        }
        Row("Rho (AR1)", res.Rho, res.RhoSe);
        for (int j = 0; j < kx; j++) Row(j < right.Count ? right[j].Name : "(Constant)", res.Beta[j], res.BetaSe[j]);
        co.Footnotes.Add($"The {(method == "PW" ? "Prais-Winsten" : "Cochrane-Orcutt")} estimation method is used.");

        // Saved series.
        int endRow = ForecastSupport.ForecastEnd(s, rows[^1]);
        int total = endRow + 1;
        double sig = M.Sqrt(res.Sse / dfe), q = StudentT.InvCDF(0, 1, dfe, 0.5 + level / 200);
        var FIT = Enumerable.Repeat(double.NaN, total).ToArray();
        var ERR = (double[])FIT.Clone(); var LCL = (double[])FIT.Clone(); var UCL = (double[])FIT.Clone(); var SEP = (double[])FIT.Clone();
        double Xb(double[] x) => x.Select((v, j) => v * res.Beta[j]).Sum();
        double lastE = 0;
        for (int t = 0; t < n; t++)
        {
            double fv = Xb(X[t]) + (t > 0 ? res.Rho * (Y[t - 1] - Xb(X[t - 1])) : 0);
            double se = t > 0 ? sig : sig / M.Sqrt(M.Max(1e-12, 1 - res.Rho * res.Rho));
            int r = rows[t];
            FIT[r] = fv; ERR[r] = Y[t] - fv; SEP[r] = se; LCL[r] = fv - q * se; UCL[r] = fv + q * se;
            lastE = Y[t] - Xb(X[t]);
        }
        double acc = 0;
        for (int r = rows[^1] + 1, h = 1; r <= endRow; r++, h++)
        {
            acc += M.Pow(res.Rho, 2 * (h - 1));
            if (r >= ds.CaseCount || right.Any(x => s.IsMissing(x, r))) continue;
            double[] x = right.Select(v => Num(s, v, r)).Concat(constant ? [1.0] : []).ToArray();
            double fv = Xb(x) + M.Pow(res.Rho, h) * lastE, se = sig * M.Sqrt(acc);
            FIT[r] = fv; SEP[r] = se; LCL[r] = fv - q * se; UCL[r] = fv + q * se;
        }
        int idx = ForecastSupport.NextIndex(ds, "FIT", "ERR", "LCL", "UCL", "SEP");
        int dec = Dec(y, 3);
        string tag = $"MOD_{idx} {method} {(constant ? "CON" : "NOCON")}";
        var cols = new List<(string, string, double[], int)>
        {
            ($"FIT_{idx}", $"Fit for {y.Name} from {proc}, {tag}", FIT, dec),
            ($"ERR_{idx}", $"Error for {y.Name} from {proc}, {tag}", ERR, dec),
            ($"LCL_{idx}", $"{level:0.##}% LCL for {y.Name} from {proc}, {tag}", LCL, dec),
            ($"UCL_{idx}", $"{level:0.##}% UCL for {y.Name} from {proc}, {tag}", UCL, dec),
            ($"SEP_{idx}", $"SE of fit for {y.Name} from {proc}, {tag}", SEP, dec),
        };
        ForecastSupport.Save(s, proc, total, cols);
        if (ForecastSupport.SaveEnabled(s))
        {
            var nv = p.Add(new PivotTable("Created Series"));
            nv.Headers("Label");
            foreach (var (name, label, _, _) in cols) nv.AddRow(name, Cell.Of(label));
        }
    }

    public sealed record AregResult(double Rho, double RhoSe, double[] Beta, double[] BetaSe, double Sse, double Ssr, double R2, int Nt, bool Converged, List<(double Rho, double Dw, double Mse)> History);

    /// <summary>Prais-Winsten (<paramref name="prais"/>) or Cochrane-Orcutt iterations: regression on quasi-differenced data,
    /// ρ re-estimated from the residuals until it changes by less than 0.001 (or the iteration limit).</summary>
    public static AregResult AregFit(double[] y, double[][] x, bool prais, double rho0, int maxIter)
    {
        int n = y.Length, k = x[0].Length;
        double rho = rho0;
        var hist = new List<(double, double, double)>();
        Vector<double> beta = Vector<double>.Build.Dense(k);
        Matrix<double> xtxInv = Matrix<double>.Build.Dense(k, k);
        double sse = 0, ssr = 0, r2 = 0;
        int nt = 0;
        bool converged = false;
        for (int it = 0; it <= maxIter; it++)
        {
            var (ys, xs) = Transform(y, x, rho, prais);
            nt = ys.Length;
            var Xm = Matrix<double>.Build.DenseOfRowArrays(xs);
            var Yv = Vector<double>.Build.DenseOfArray(ys);
            xtxInv = (Xm.TransposeThisAndMultiply(Xm)).Inverse();
            beta = xtxInv * Xm.TransposeThisAndMultiply(Yv);
            var fitted = Xm * beta;
            sse = (Yv - fitted).Sum(v => v * v);
            double ym = ys.Average();
            double sst = ys.Sum(v => (v - ym) * (v - ym));
            ssr = sst - sse;
            r2 = sst > 0 ? 1 - sse / sst : 0;
            // Residuals of the untransformed model.
            var e = y.Select((v, t) => v - x[t].Select((a, j) => a * beta[j]).Sum()).ToArray();
            var et = ys.Select((v, t) => v - fitted[t]).ToArray();
            double dw = 0;
            for (int t = 1; t < et.Length; t++) dw += (et[t] - et[t - 1]) * (et[t] - et[t - 1]);
            hist.Add((rho, dw / sse, sse / (nt - k - 1)));
            double num = 0, den = 0;
            for (int t = 1; t < n; t++) { num += e[t] * e[t - 1]; den += e[t - 1] * e[t - 1]; }
            double newRho = M.Clamp(num / den, -0.9999, 0.9999);
            if (it > 0 && M.Abs(newRho - rho) < 0.001) { converged = true; break; }
            if (it == maxIter) break;
            rho = newRho;
        }
        double s2 = sse / (nt - k - 1);
        var bse = Enumerable.Range(0, k).Select(j => M.Sqrt(s2 * xtxInv[j, j])).ToArray();
        double rhoSe = M.Sqrt((1 - rho * rho) / n);
        return new AregResult(rho, rhoSe, beta.ToArray(), bse, sse, ssr, r2, nt, converged, hist);
    }

    private static (double[] Y, double[][] X) Transform(double[] y, double[][] x, double rho, bool prais)
    {
        int n = y.Length;
        var ys = new List<double>();
        var xs = new List<double[]>();
        if (prais)
        {
            double f = M.Sqrt(1 - rho * rho);
            ys.Add(f * y[0]);
            xs.Add(x[0].Select(v => f * v).ToArray());
        }
        for (int t = 1; t < n; t++)
        {
            ys.Add(y[t] - rho * y[t - 1]);
            xs.Add(x[t].Select((v, j) => v - rho * x[t - 1][j]).ToArray());
        }
        return (ys.ToArray(), xs.ToArray());
    }
}
