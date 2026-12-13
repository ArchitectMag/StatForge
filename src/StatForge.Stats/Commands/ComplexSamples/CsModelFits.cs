using MathNet.Numerics.LinearAlgebra;
using StatForge.Stats.Syntax;
using Link = StatForge.Stats.Commands.AdvancedRegression.Link;
using M = System.Math;

namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>
/// Pseudo-maximum-likelihood fits with sample weights for the complex samples models. Each returns the estimates, the observed
/// (weighted) information and the per-case unweighted score contributions, from which <see cref="CsModelContext.Finish"/> forms
/// the Taylor-linearization (sandwich) covariance.
/// </summary>
internal static class CsModelFits
{
    private delegate (double LogLik, double[] Grad, Matrix<double> Hess) Objective(double[] b);

    /// <summary>Newton-Raphson with step halving; converges on the relative (or absolute) parameter change.</summary>
    private static (double[] B, int Iter, bool Conv, List<(int, double, double[])> Hist) Newton(Objective f, double[] start, CsModelOptions o,
        string proc, Func<double[], bool>? valid = null)
    {
        var b = (double[])start.Clone();
        var (ll, g, h) = f(b);
        if (double.IsNaN(ll)) throw new SyntaxException($"{proc}: the model cannot be estimated at the initial values.");
        var hist = new List<(int, double, double[])> { (0, ll, (double[])b.Clone()) };
        bool conv = false;
        int iter = 0;
        while (iter < o.MaxIter)
        {
            Vector<double> step;
            try { step = (-h).Solve(Vector<double>.Build.DenseOfArray(g)); }
            catch (Exception) { throw new SyntaxException($"{proc}: the Hessian matrix is singular; the model cannot be estimated."); }
            if (step.Any(v => double.IsNaN(v) || double.IsInfinity(v))) throw new SyntaxException($"{proc}: the Hessian matrix is singular; the model cannot be estimated.");
            double t = 1;
            double[] nb = b;
            double nll = double.NaN;
            double[] ng = g;
            Matrix<double> nh = h;
            for (int half = 0; half <= M.Max(o.MaxStep, 30); half++)
            {
                nb = b.Select((v, j) => v + t * step[j]).ToArray();
                if (valid == null || valid(nb))
                {
                    (nll, ng, nh) = f(nb);
                    if (!double.IsNaN(nll) && nll >= ll - 1e-9 * (M.Abs(ll) + 1)) break;
                }
                t /= 2;
                nll = double.NaN;
            }
            if (double.IsNaN(nll)) break;
            iter++;
            double maxRel = 0, maxAbs = 0;
            for (int j = 0; j < b.Length; j++)
            {
                double d = M.Abs(nb[j] - b[j]);
                maxAbs = M.Max(maxAbs, d);
                maxRel = M.Max(maxRel, d / M.Max(M.Abs(b[j]), 1e-10));
            }
            double llChange = M.Abs(nll - ll);
            b = nb; ll = nll; g = ng; h = nh;
            hist.Add((iter, ll, (double[])b.Clone()));
            bool userConv = (o.PConvAbs ? maxAbs : maxRel) <= o.PConv
                || (o.LConv > 0 && (o.LConvAbs ? llChange : llChange / (M.Abs(ll) + 1e-300)) <= o.LConv);
            // Iterate to full precision (Newton converges quadratically), reporting convergence by the user criterion.
            if (maxAbs <= 1e-11 * (1 + b.Select(M.Abs).DefaultIfEmpty(0).Max())) { conv = true; break; }
            if (userConv) conv = true;
        }
        return (b, iter, conv, hist);
    }

    // ---- linear ---------------------------------------------------------------------------------

    public static CsFit Linear(double[][] x, double[] y, double[] w, string proc, out double[] resid)
    {
        int n = x.Length, p = x.Length == 0 ? 0 : x[0].Length;
        var xtwx = Matrix<double>.Build.Dense(p, p);
        var xtwy = new double[p];
        for (int i = 0; i < n; i++)
            for (int a = 0; a < p; a++)
            {
                if (x[i][a] == 0) continue;
                double wx = w[i] * x[i][a];
                xtwy[a] += wx * y[i];
                for (int b = 0; b < p; b++) xtwx[a, b] += wx * x[i][b];
            }
        double[] beta;
        try { beta = xtwx.Solve(Vector<double>.Build.DenseOfArray(xtwy)).ToArray(); }
        catch (Exception) { throw new SyntaxException($"{proc}: the design matrix is singular."); }
        var e = new double[n];
        var scores = new double[n][];
        for (int i = 0; i < n; i++)
        {
            double fit = 0;
            for (int a = 0; a < p; a++) fit += x[i][a] * beta[a];
            double ei = e[i] = y[i] - fit;
            scores[i] = x[i].Select(v => v * ei).ToArray();
        }
        resid = e;
        return new CsFit { B = beta, Info = xtwx, Scores = scores };
    }

    // ---- multinomial / binary logistic ----------------------------------------------------------

    /// <summary>Multinomial logit; parameters are blocks of the model columns for each non-reference category in category order.</summary>
    public static CsFit Logistic(double[][] x, int[] y, double[] w, int J, int refCat, int interceptCol, CsModelOptions o, string proc)
    {
        int n = x.Length, p = x[0].Length, K = J - 1;
        int[] cat = Enumerable.Range(0, J).Where(j => j != refCat).ToArray();
        int[] blockOf = new int[J];
        Array.Fill(blockOf, -1);
        for (int k = 0; k < K; k++) blockOf[cat[k]] = k;
        double[] Probs(double[] b, double[] xi)
        {
            var eta = new double[K];
            double mx = 0;
            for (int k = 0; k < K; k++)
            {
                double e = 0;
                for (int c = 0; c < p; c++) e += b[k * p + c] * xi[c];
                eta[k] = e;
                mx = M.Max(mx, e);
            }
            double den = M.Exp(-mx);
            for (int k = 0; k < K; k++) den += M.Exp(eta[k] - mx);
            return eta.Select(e => M.Exp(e - mx) / den).ToArray();
        }
        double LogPi(double[] pi, int yi) => blockOf[yi] >= 0 ? M.Log(pi[blockOf[yi]]) : M.Log(M.Max(1 - pi.Sum(), 1e-300));
        Objective f = b =>
        {
            double ll = 0;
            var g = new double[K * p];
            var h = Matrix<double>.Build.Dense(K * p, K * p);
            for (int i = 0; i < n; i++)
            {
                var pi = Probs(b, x[i]);
                ll += w[i] * LogPi(pi, y[i]);
                int yk = blockOf[y[i]];
                for (int k = 0; k < K; k++)
                {
                    double r = (yk == k ? 1 : 0) - pi[k];
                    for (int c = 0; c < p; c++) g[k * p + c] += w[i] * r * x[i][c];
                    for (int l = 0; l < K; l++)
                    {
                        double hh = -w[i] * pi[k] * ((k == l ? 1 : 0) - pi[l]);
                        if (hh == 0) continue;
                        for (int c = 0; c < p; c++)
                        {
                            if (x[i][c] == 0) continue;
                            double hc = hh * x[i][c];
                            for (int d = 0; d < p; d++) h[k * p + c, l * p + d] += hc * x[i][d];
                        }
                    }
                }
            }
            return (ll, g, h);
        };
        var nj = new double[J];
        for (int i = 0; i < n; i++) nj[y[i]] += w[i];
        var start = new double[K * p];
        if (interceptCol >= 0)
            for (int k = 0; k < K; k++) start[k * p + interceptCol] = nj[cat[k]] > 0 && nj[refCat] > 0 ? M.Log(nj[cat[k]] / nj[refCat]) : 0;
        var (beta, iter, conv, hist) = Newton(f, start, o, proc);
        var (llv, _, hess) = f(beta);
        var scores = new double[n][];
        for (int i = 0; i < n; i++)
        {
            var pi = Probs(beta, x[i]);
            int yk = blockOf[y[i]];
            var u = new double[K * p];
            for (int k = 0; k < K; k++)
                for (int c = 0; c < p; c++) u[k * p + c] = ((yk == k ? 1 : 0) - pi[k]) * x[i][c];
            scores[i] = u;
        }
        double total = nj.Sum();
        double ll0 = nj.Where(v => v > 0).Sum(v => v * M.Log(v / total));
        if (interceptCol < 0) ll0 = total * M.Log(1.0 / J);
        return new CsFit { B = beta, Info = -hess, Scores = scores, LogLik = llv, LogLik0 = ll0, Iterations = iter, Converged = conv, History = hist };
    }

    public static double[] LogisticProbs(double[] b, double[] xi, int J, int refCat)
    {
        int p = xi.Length, K = J - 1;
        var pr = new double[J];
        int k = 0;
        double mx = 0;
        var eta = new double[J];
        for (int j = 0; j < J; j++)
        {
            if (j == refCat) continue;
            double e = 0;
            for (int c = 0; c < p; c++) e += b[k * p + c] * xi[c];
            eta[j] = e;
            mx = M.Max(mx, e);
            k++;
        }
        double den = 0;
        for (int j = 0; j < J; j++) den += M.Exp(eta[j] - mx);
        for (int j = 0; j < J; j++) pr[j] = M.Exp(eta[j] - mx) / den;
        _ = K;
        return pr;
    }

    // ---- ordinal --------------------------------------------------------------------------------

    private static double DPdf(Link l, double x)
    {
        double f = AdvancedRegression.Pdf(l, x);
        return l switch
        {
            Link.Logit => f * (1 - 2 * AdvancedRegression.Cdf(l, x)),
            Link.Probit => -x * f,
            Link.Cloglog => f * (1 - M.Exp(x)),
            Link.Nloglog => f * (M.Exp(-x) - 1),
            _ => -2 * x / (M.PI * M.Pow(1 + x * x, 2)),
        };
    }

    /// <summary>Cumulative link model P(Y &lt;= j) = F(theta_j - x'beta); parameters [theta_1..theta_{J-1}, beta].</summary>
    public static CsFit Ordinal(double[][] x, int[] y, double[] w, int J, Link link, CsModelOptions o, string proc)
    {
        int n = x.Length, m = n == 0 ? 0 : x[0].Length, K = J - 1, q = K + m;
        // Per-case log-probability, gradient and Hessian.
        (double Lp, double[] G, double[,]? H) Case(double[] b, int i, bool hess)
        {
            double eta = 0;
            for (int c = 0; c < m; c++) eta += b[K + c] * x[i][c];
            int yi = y[i];
            double fa = 0, fb = 0, Fa = 1, Fb = 0, da = 0, db = 0;
            if (yi < K) { double a = b[yi] - eta; Fa = AdvancedRegression.Cdf(link, a); fa = AdvancedRegression.Pdf(link, a); if (hess) da = DPdf(link, a); }
            if (yi > 0) { double bb = b[yi - 1] - eta; Fb = AdvancedRegression.Cdf(link, bb); fb = AdvancedRegression.Pdf(link, bb); if (hess) db = DPdf(link, bb); }
            double P = Fa - Fb;
            if (!(P > 0)) return (double.NaN, [], null);
            // Direction vectors: d(a) = e_{theta_y} - x, d(b) = e_{theta_{y-1}} - x.
            var dA = new double[q];
            var dB = new double[q];
            if (yi < K) { dA[yi] = 1; for (int c = 0; c < m; c++) dA[K + c] = -x[i][c]; }
            if (yi > 0) { dB[yi - 1] = 1; for (int c = 0; c < m; c++) dB[K + c] = -x[i][c]; }
            var g = new double[q];
            for (int a = 0; a < q; a++) g[a] = (fa * dA[a] - fb * dB[a]) / P;
            double[,]? h = null;
            if (hess)
            {
                h = new double[q, q];
                for (int a = 0; a < q; a++)
                    for (int c = 0; c < q; c++)
                        h[a, c] = (da * dA[a] * dA[c] - db * dB[a] * dB[c]) / P - g[a] * g[c];
            }
            return (M.Log(P), g, h);
        }
        Objective f = b =>
        {
            double ll = 0;
            var g = new double[q];
            var h = Matrix<double>.Build.Dense(q, q);
            for (int i = 0; i < n; i++)
            {
                var (lp, gi, hi) = Case(b, i, true);
                if (double.IsNaN(lp)) return (double.NaN, g, h);
                ll += w[i] * lp;
                for (int a = 0; a < q; a++)
                {
                    g[a] += w[i] * gi[a];
                    for (int c = 0; c < q; c++) h[a, c] += w[i] * hi![a, c];
                }
            }
            return (ll, g, h);
        };
        var nj = new double[J];
        for (int i = 0; i < n; i++) nj[y[i]] += w[i];
        double tot = nj.Sum(), cum = 0;
        var start = new double[q];
        for (int j = 0; j < K; j++)
        {
            cum += nj[j];
            start[j] = AdvancedRegression.InvCdf(link, M.Min(M.Max(cum / tot, 1e-4), 1 - 1e-4));
        }
        bool Valid(double[] b) { for (int j = 1; j < K; j++) if (b[j] <= b[j - 1]) return false; return true; }
        var (beta, iter, conv, hist) = Newton(f, start, o, proc, Valid);
        var (llv, _, hess) = f(beta);
        var scores = Enumerable.Range(0, n).Select(i => Case(beta, i, false).G).ToArray();
        double ll0 = nj.Where(v => v > 0).Sum(v => v * M.Log(v / tot));
        return new CsFit { B = beta, Info = -hess, Scores = scores, LogLik = llv, LogLik0 = ll0, Iterations = iter, Converged = conv, History = hist };
    }

    public static double[] OrdinalCum(double[] b, double[] xi, int J, Link link)
    {
        int K = J - 1;
        double eta = 0;
        for (int c = 0; c < xi.Length; c++) eta += b[K + c] * xi[c];
        var cum = new double[J];
        for (int j = 0; j < K; j++) cum[j] = AdvancedRegression.Cdf(link, b[j] - eta);
        cum[K] = 1;
        return cum;
    }

    // ---- Cox proportional hazards ---------------------------------------------------------------

    internal sealed class CoxData
    {
        public required double[] Start { get; init; }
        public required double[] Stop { get; init; }
        public required bool[] Event { get; init; }
        public required int[] Stratum { get; init; }
        public required double[][] X { get; init; }
        public required double[] W { get; init; }
        public required bool Efron { get; init; }
    }

    private sealed class TimeStats
    {
        public double T, H, CorrH;
        public double[] HX = [], CorrHX = [], XBar = [];
    }

    /// <summary>Partial log-likelihood (Efron or Breslow ties) with gradient and Hessian; optionally the per-time hazard terms.</summary>
    private static (double, double[], Matrix<double>) CoxEval(CoxData d, double[] b, Dictionary<int, List<TimeStats>>? times)
    {
        int n = d.X.Length, p = b.Length;
        double ll = 0;
        var g = new double[p];
        var h = Matrix<double>.Build.Dense(p, p);
        var eta = new double[n];
        var r = new double[n];
        for (int i = 0; i < n; i++)
        {
            double e = 0;
            for (int c = 0; c < p; c++) e += b[c] * d.X[i][c];
            eta[i] = e;
            r[i] = M.Exp(e);
            if (double.IsInfinity(r[i])) return (double.NaN, g, h);
        }
        foreach (var grp in Enumerable.Range(0, n).GroupBy(i => d.Stratum[i]))
        {
            var ids = grp.ToArray();
            var byStop = ids.OrderByDescending(i => d.Stop[i]).ToArray();
            var byStart = ids.OrderByDescending(i => d.Start[i]).ToArray();
            var evTimes = ids.Where(i => d.Event[i]).Select(i => d.Stop[i]).Distinct().OrderByDescending(t => t).ToArray();
            double s0 = 0;
            var s1 = new double[p];
            var s2 = new double[p, p];
            int ps = 0, pr = 0;
            var list = times != null ? new List<TimeStats>() : null;
            void Change(int i, double sign)
            {
                double wr = sign * d.W[i] * r[i];
                s0 += wr;
                for (int a = 0; a < p; a++)
                {
                    s1[a] += wr * d.X[i][a];
                    for (int c = 0; c < p; c++) s2[a, c] += wr * d.X[i][a] * d.X[i][c];
                }
            }
            foreach (double t in evTimes)
            {
                while (ps < byStop.Length && d.Stop[byStop[ps]] >= t) Change(byStop[ps++], 1);
                while (pr < byStart.Length && d.Start[byStart[pr]] >= t) { if (d.Stop[byStart[pr]] >= t) Change(byStart[pr], -1); pr++; }
                var deaths = ids.Where(i => d.Event[i] && d.Stop[i] == t).ToArray();
                int D = deaths.Length;
                double dw = 0, e2 = 0;
                var a2 = new double[p];
                var b2 = new double[p, p];
                foreach (int i in deaths)
                {
                    dw += d.W[i];
                    ll += d.W[i] * eta[i];
                    double wr = d.W[i] * r[i];
                    e2 += wr;
                    for (int a = 0; a < p; a++)
                    {
                        g[a] += d.W[i] * d.X[i][a];
                        a2[a] += wr * d.X[i][a];
                        for (int c = 0; c < p; c++) b2[a, c] += wr * d.X[i][a] * d.X[i][c];
                    }
                }
                var ts = new TimeStats { T = t, HX = new double[p], CorrHX = new double[p], XBar = new double[p] };
                bool efron = d.Efron && D > 1;
                int groups = efron ? D : 1;
                double mw = efron ? dw / D : dw;
                for (int k = 0; k < groups; k++)
                {
                    double frac = efron ? (double)k / D : 0;
                    double den = s0 - frac * e2;
                    if (!(den > 0)) return (double.NaN, g, h);
                    var xb = new double[p];
                    for (int a = 0; a < p; a++) xb[a] = (s1[a] - frac * a2[a]) / den;
                    ll -= mw * M.Log(den);
                    double haz = mw / den;
                    for (int a = 0; a < p; a++)
                    {
                        g[a] -= mw * xb[a];
                        for (int c = 0; c < p; c++) h[a, c] -= mw * ((s2[a, c] - frac * b2[a, c]) / den - xb[a] * xb[c]);
                        ts.HX[a] += haz * xb[a];
                        ts.CorrHX[a] += frac * haz * xb[a];
                        ts.XBar[a] += xb[a] / groups;
                    }
                    ts.H += haz;
                    ts.CorrH += frac * haz;
                }
                list?.Add(ts);
            }
            if (list != null) { list.Reverse(); times![grp.Key] = list; }
        }
        return (ll, g, h);
    }

    /// <summary>Weighted Cox regression; scores are the score residuals and <paramref name="martingale"/> the martingale residuals.</summary>
    public static CsFit Cox(CoxData d, CsModelOptions o, string proc, out double[] martingale)
    {
        int n = d.X.Length, p = n == 0 ? 0 : d.X[0].Length;
        Objective f = b => CoxEval(d, b, null);
        var start = new double[p];
        double ll0 = CoxEval(d, start, null).Item1;
        var (beta, iter, conv, hist) = p > 0 ? Newton(f, start, o, proc) : (start, 0, true, new List<(int, double, double[])>());
        var times = new Dictionary<int, List<TimeStats>>();
        var (llv, _, hess) = CoxEval(d, beta, times);
        // Cumulative sums over event times per stratum.
        var cum = times.ToDictionary(kv => kv.Key, kv =>
        {
            var l = kv.Value;
            var ch = new double[l.Count + 1];
            var chx = new double[l.Count + 1][];
            chx[0] = new double[p];
            for (int k = 0; k < l.Count; k++)
            {
                ch[k + 1] = ch[k] + l[k].H;
                chx[k + 1] = chx[k].Zip(l[k].HX, (a, b) => a + b).ToArray();
            }
            return (Times: l.Select(t => t.T).ToArray(), H: ch, HX: chx);
        });
        int Upto(double[] ts, double t) { int lo = 0, hi = ts.Length; while (lo < hi) { int mid = (lo + hi) / 2; if (ts[mid] <= t) lo = mid + 1; else hi = mid; } return lo; }
        var scores = new double[n][];
        martingale = new double[n];
        for (int i = 0; i < n; i++)
        {
            double eta = 0;
            for (int c = 0; c < p; c++) eta += beta[c] * d.X[i][c];
            double r = M.Exp(eta);
            var u = new double[p];
            double hz = 0;
            if (cum.TryGetValue(d.Stratum[i], out var cs))
            {
                int hiK = Upto(cs.Times, d.Stop[i]), loK = Upto(cs.Times, d.Start[i]);
                hz = cs.H[hiK] - cs.H[loK];
                for (int a = 0; a < p; a++) u[a] = -r * (d.X[i][a] * hz - (cs.HX[hiK][a] - cs.HX[loK][a]));
                if (d.Event[i])
                {
                    var ts = times[d.Stratum[i]][hiK - 1];
                    for (int a = 0; a < p; a++) u[a] += d.X[i][a] - ts.XBar[a] + r * (d.X[i][a] * ts.CorrH - ts.CorrHX[a]);
                    hz -= ts.CorrH;
                }
            }
            scores[i] = u;
            martingale[i] = (d.Event[i] ? 1 : 0) - r * hz;
        }
        return new CsFit { B = beta, Info = -hess, Scores = scores, LogLik = llv, LogLik0 = ll0, Iterations = iter, Converged = conv, History = hist };
    }
}
