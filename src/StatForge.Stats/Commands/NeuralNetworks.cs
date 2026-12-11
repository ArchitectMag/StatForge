using System.Diagnostics;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// Neural networks: MLP (multilayer perceptron trained by scaled conjugate gradient or gradient descent) and RBF (radial
/// basis function network: k-means centers, Gaussian units, least-squares output weights). Both share the variable
/// specification, partitioning into training / testing / holdout samples, rescaling, the output tables and SAVE.
/// </summary>
public static class NeuralNetworks
{
    public static void RegisterAll()
    {
        Session.Register("MLP", "Multilayer Perceptron", (s, c, p) => Run(s, c, p, rbf: false));
        Session.Register("RBF", "Radial Basis Function", (s, c, p) => Run(s, c, p, rbf: true));
    }

    // ================================================================ data

    /// <summary>The prepared problem: coded inputs and targets for the scoring rows, with the sample of each valid row.</summary>
    internal sealed class Problem
    {
        public required Variable Dep;
        public bool Categorical;
        public List<Category> Classes = [];
        public List<string> Features = [];
        public List<int> FeatureOf = [];       // input unit → feature
        public List<string> UnitNames = [];    // input unit labels
        public List<string> FactorNames = [], CovariateNames = [];
        public List<int> Scoring = [];         // dataset rows with valid predictors
        public double[][] X = [];              // per scoring row
        public int[] Sample = [];              // per scoring row: 0 training, 1 testing, 2 holdout, -1 dependent missing
        public double[][] Y = [];              // target units per scoring row (rescaled)
        public int[] YClass = [];
        public double[] YRaw = [];
        public double DepCenter, DepScale = 1;
        public string CovRescale = "STANDARDIZED", DepRescale = "STANDARDIZED";
        public double[] InputMeans = [];       // training means of the coded inputs (for importance)

        public int Inputs => X.Length == 0 ? FeatureOf.Count : X[0].Length;
        public int Outputs => Categorical ? Classes.Count : 1;
        public IEnumerable<int> Rows(int sample) => Enumerable.Range(0, Scoring.Count).Where(i => Sample[i] == sample);
        public double Unscale(double v) => v * DepScale + DepCenter;
    }

    internal static Problem Prepare(Session s, Command c, OutputProcedure p, string proc, bool rbf)
    {
        var ds = s.Dataset;
        var spec = c.Main.Tokens;
        Variable? dep = null;
        string? level = null;
        var factors = new List<Variable>();
        var covs = new List<Variable>();
        int part = 0;
        for (int i = 0; i < spec.Count; i++)
        {
            var t = spec[i];
            if (t.Is("BY")) { part = 1; continue; }
            if (t.Is("WITH")) { part = 2; continue; }
            if (t.IsPunct("("))
            {
                int close = spec.FindIndex(i, x => x.IsPunct(")"));
                if (part == 0) level = Or(KeyValues.Word(spec.Skip(i + 1).Take(close - i - 1).ToList(), "MLEVEL"));
                i = close < 0 ? spec.Count : close;
                continue;
            }
            if (t.Kind != TokenKind.Identifier) continue;
            int pos = i;
            var vars = VarList.Resolve(ds, spec, ref pos);
            if (vars.Count == 0) throw new SyntaxException($"{proc}: variable {t.Text} does not exist.");
            if (part == 0)
            {
                if (dep != null || vars.Count > 1) throw new SyntaxException($"{proc}: StatForge supports one dependent variable; specify a single variable before BY / WITH.");
                dep = vars[0];
            }
            else if (part == 1) factors.AddRange(vars);
            else covs.AddRange(vars);
            i = pos - 1;
        }
        if (dep == null) throw new SyntaxException($"{proc}: specify the dependent variable.");
        if (c.Sub("EXCEPT") is { } ex && KeyValues.Get(ex, "VARIABLES") is { } exv)
        {
            var drop = VarList.Resolve(ds, exv);
            factors.RemoveAll(drop.Contains);
            covs.RemoveAll(drop.Contains);
        }
        factors.Remove(dep);
        covs.Remove(dep);
        if (factors.Count + covs.Count == 0) throw new SyntaxException($"{proc}: specify at least one factor (BY) or covariate (WITH).");
        RequireNumeric(covs, proc);

        var pr = new Problem { Dep = dep };
        pr.Categorical = dep.IsString || (level ?? (dep.Measure == MeasureLevel.Scale ? "S" : "N")) is "N" or "O";
        bool userValid = KeyValues.Word(c.Sub("MISSING"), "USERMISSING") == "INCLUDE";
        bool Miss(Variable v, int r) => v.IsString ? ds.GetString(v)[r].Trim().Length == 0 : userValid ? double.IsNaN(Num(s, v, r)) : s.IsMissing(v, r);

        var all = s.Groups().SelectMany(g => g.Rows).Distinct().OrderBy(r => r).ToList();
        pr.Scoring = all.Where(r => factors.Concat(covs).All(v => !Miss(v, r))).ToList();
        var validRows = pr.Scoring.Where(r => !Miss(dep, r)).ToList();
        if (validRows.Count < 3) throw new SyntaxException($"{proc}: there are too few valid cases.");

        // Partition: a variable (positive training, 0 testing, negative holdout) or relative sizes (default 70 / 30 / 0).
        int n = pr.Scoring.Count;
        pr.Sample = new int[n];
        var validSet = validRows.ToHashSet();
        var partSub = c.Sub("PARTITION");
        if (KeyValues.Get(partSub, "VARIABLE") is { Count: > 0 } pv)
        {
            var pvar = ds.Find(pv[0].Text) ?? throw new SyntaxException($"{proc}: the partition variable {pv[0].Text} does not exist.");
            for (int i = 0; i < n; i++)
            {
                int r = pr.Scoring[i];
                double v = Num(s, pvar, r);
                pr.Sample[i] = !validSet.Contains(r) || double.IsNaN(v) ? -1 : v > 0 ? 0 : v == 0 ? 1 : 2;
            }
        }
        else
        {
            double tr = KeyValues.Number(partSub, "TRAINING") ?? (partSub == null ? 70 : 0);
            double te = KeyValues.Number(partSub, "TESTING") ?? (partSub == null ? 30 : 0);
            double ho = KeyValues.Number(partSub, "HOLDOUT") ?? 0;
            if (tr <= 0) throw new SyntaxException($"{proc}: the TRAINING sample must be larger than zero.");
            double sum = tr + te + ho;
            for (int i = 0; i < n; i++)
            {
                if (!validSet.Contains(pr.Scoring[i])) { pr.Sample[i] = -1; continue; }
                double u = Rand.Shared.NextDouble() * sum;
                pr.Sample[i] = u < tr ? 0 : u < tr + te ? 1 : 2;
            }
        }
        var train = pr.Rows(0).ToList();
        if (train.Count < 2) throw new SyntaxException($"{proc}: the training sample has fewer than two cases.");

        // Inputs: one-of-c factors, rescaled covariates (statistics from the training sample).
        var resc = c.Sub("RESCALE");
        pr.CovRescale = Or(KeyValues.Word(resc, "COVARIATE")) ?? "STANDARDIZED";
        pr.DepRescale = Or(KeyValues.Word(resc, "DEPENDENT")) ?? "STANDARDIZED";
        var cols = new List<double[]>();
        foreach (var v in factors)
        {
            var cats = Categories(s, v, validRows);
            pr.Features.Add(v.DisplayName);
            pr.FactorNames.Add(v.DisplayName);
            foreach (var cat in cats)
            {
                var key = KeyOf(cat);
                cols.Add(pr.Scoring.Select(r => Equals(Key(s, v, r), key) ? 1.0 : 0.0).ToArray());
                pr.FeatureOf.Add(pr.Features.Count - 1);
                pr.UnitNames.Add($"[{v.Name}={cat.Label}]");
            }
        }
        foreach (var v in covs)
        {
            var raw = pr.Scoring.Select(r => Num(s, v, r)).ToArray();
            var tv = train.Select(i => raw[i]).ToArray();
            double mean = tv.Average(), sd = Sd(tv), mn = tv.Min(), mx = tv.Max();
            Func<double, double> f = pr.CovRescale switch
            {
                "NONE" => x => x,
                "NORMALIZED" => x => mx == mn ? 0 : (x - mn) / (mx - mn),
                "ADJNORMALIZED" => x => mx == mn ? 0 : 2 * (x - mn) / (mx - mn) - 1,
                _ => x => sd == 0 ? 0 : (x - mean) / sd,
            };
            cols.Add(raw.Select(f).ToArray());
            pr.Features.Add(v.DisplayName);
            pr.CovariateNames.Add(v.DisplayName);
            pr.FeatureOf.Add(pr.Features.Count - 1);
            pr.UnitNames.Add(v.Name);
        }
        pr.X = Enumerable.Range(0, n).Select(i => cols.Select(col => col[i]).ToArray()).ToArray();
        pr.InputMeans = cols.Select(col => train.Average(i => col[i])).ToArray();

        // Targets.
        pr.YClass = new int[n];
        pr.YRaw = new double[n];
        pr.Y = new double[n][];
        if (pr.Categorical) pr.Classes = Categories(s, dep, validRows);
        else
        {
            var tv = train.Select(i => Num(s, dep, pr.Scoring[i])).ToArray();
            (pr.DepCenter, pr.DepScale) = pr.DepRescale switch
            {
                "NONE" => (0.0, 1.0),
                "NORMALIZED" => (tv.Min(), tv.Max() - tv.Min()),
                "ADJNORMALIZED" => ((tv.Max() + tv.Min()) / 2, (tv.Max() - tv.Min()) / 2),
                _ => (tv.Average(), Sd(tv)),
            };
            if (pr.DepScale == 0 || double.IsNaN(pr.DepScale)) pr.DepScale = 1;
        }
        for (int i = 0; i < n; i++)
        {
            int r = pr.Scoring[i];
            if (pr.Sample[i] < 0) { pr.YClass[i] = -1; pr.YRaw[i] = double.NaN; pr.Y[i] = new double[pr.Outputs]; continue; }
            if (pr.Categorical)
            {
                int k = pr.Classes.FindIndex(cat => Equals(KeyOf(cat), Key(s, dep, r)));
                pr.YClass[i] = k;
                pr.Y[i] = Enumerable.Range(0, pr.Classes.Count).Select(j => j == k ? 1.0 : 0.0).ToArray();
            }
            else
            {
                pr.YRaw[i] = Num(s, dep, r);
                pr.Y[i] = [(pr.YRaw[i] - pr.DepCenter) / pr.DepScale];
            }
        }
        if (pr.Categorical && pr.Classes.Count < 2) throw new SyntaxException($"{proc}: the dependent variable needs at least two categories.");
        return pr;
    }

    private static string? Or(string word) => word.Length == 0 ? null : word;

    private static double Sd(double[] x)
    {
        if (x.Length < 2) return 0;
        double m = x.Average();
        return M.Sqrt(x.Sum(v => (v - m) * (v - m)) / (x.Length - 1));
    }

    // ================================================================ models

    /// <summary>A trained network: outputs (on the rescaled target / class scale) for a coded input row.</summary>
    internal interface IModel
    {
        double[] Predict(double[] x);
    }

    /// <summary>Multilayer perceptron with one or two hidden layers; weights in one vector, layer by layer, bias first.</summary>
    internal sealed class Mlp : IModel
    {
        public int[] Sizes = [];
        public bool Tanh = true;
        public string Output = "IDENTITY"; // IDENTITY, SOFTMAX, SIGMOID, TANH
        public double[] W = [];

        public static int Count(int[] sizes) { int n = 0; for (int l = 1; l < sizes.Length; l++) n += sizes[l] * (sizes[l - 1] + 1); return n; }

        public double[][] Forward(double[] x, double[] w)
        {
            var acts = new double[Sizes.Length][];
            acts[0] = x;
            int o = 0;
            for (int l = 1; l < Sizes.Length; l++)
            {
                int nIn = Sizes[l - 1], nOut = Sizes[l];
                var a = new double[nOut];
                for (int j = 0; j < nOut; j++)
                {
                    double z = w[o++];
                    for (int i = 0; i < nIn; i++) z += w[o++] * acts[l - 1][i];
                    a[j] = z;
                }
                bool last = l == Sizes.Length - 1;
                if (!last) for (int j = 0; j < nOut; j++) a[j] = Tanh ? M.Tanh(a[j]) : 1 / (1 + M.Exp(-a[j]));
                else
                {
                    switch (Output)
                    {
                        case "SOFTMAX":
                        {
                            double mx = a.Max(), sum = 0;
                            for (int j = 0; j < nOut; j++) { a[j] = M.Exp(a[j] - mx); sum += a[j]; }
                            for (int j = 0; j < nOut; j++) a[j] /= sum;
                            break;
                        }
                        case "SIGMOID": for (int j = 0; j < nOut; j++) a[j] = 1 / (1 + M.Exp(-a[j])); break;
                        case "TANH": for (int j = 0; j < nOut; j++) a[j] = M.Tanh(a[j]); break;
                    }
                }
                acts[l] = a;
            }
            return acts;
        }

        public double[] Predict(double[] x) => Forward(x, W)[^1];

        /// <summary>Error over the rows (sum of squares ½Σ(y−ŷ)², or cross-entropy −Σ y ln ŷ for softmax) and, when <paramref name="grad"/> is given, its gradient.</summary>
        public double Error(double[] w, IReadOnlyList<double[]> X, IReadOnlyList<double[]> Y, IEnumerable<int> rows, double[]? grad)
        {
            if (grad != null) Array.Clear(grad);
            double e = 0;
            int L = Sizes.Length;
            var offsets = new int[L];
            for (int l = 1; l < L; l++) offsets[l] = offsets[l - 1] + (l > 1 ? Sizes[l - 1] * (Sizes[l - 2] + 1) : 0);
            foreach (int r in rows)
            {
                var acts = Forward(X[r], w);
                var y = Y[r];
                var outp = acts[L - 1];
                var delta = new double[outp.Length];
                for (int j = 0; j < outp.Length; j++)
                {
                    if (Output == "SOFTMAX")
                    {
                        if (y[j] > 0) e -= y[j] * M.Log(M.Max(outp[j], 1e-300));
                        delta[j] = outp[j] - y[j];
                    }
                    else
                    {
                        double d = outp[j] - y[j];
                        e += 0.5 * d * d;
                        delta[j] = Output switch { "SIGMOID" => d * outp[j] * (1 - outp[j]), "TANH" => d * (1 - outp[j] * outp[j]), _ => d };
                    }
                }
                if (grad == null) continue;
                for (int l = L - 1; l >= 1; l--)
                {
                    int nIn = Sizes[l - 1], o = offsets[l];
                    var prev = acts[l - 1];
                    var back = l > 1 ? new double[nIn] : null;
                    for (int j = 0; j < Sizes[l]; j++)
                    {
                        int b = o + j * (nIn + 1);
                        grad[b] += delta[j];
                        for (int i = 0; i < nIn; i++)
                        {
                            grad[b + 1 + i] += delta[j] * prev[i];
                            if (back != null) back[i] += delta[j] * w[b + 1 + i];
                        }
                    }
                    if (back != null)
                    {
                        for (int i = 0; i < nIn; i++) back[i] *= Tanh ? 1 - prev[i] * prev[i] : prev[i] * (1 - prev[i]);
                        delta = back;
                    }
                }
            }
            return e;
        }
    }

    internal sealed record TrainResult(int Epochs, string StopRule, double Seconds);

    private const int WarmUp = 20;

    internal sealed record TrainOptions(string Mode, string Optimization, int MaxEpochs, int ErrorSteps, double RelChange, double RelErrorRatio,
        double MaxMinutes, double LearnInit, double LearnLower, int LearnEpochs, double Momentum, int MiniBatch, double Sigma, double Lambda);

    /// <summary>Trains the perceptron; the testing sample (when present) drives the error-steps rule and the best weights are kept.</summary>
    internal static TrainResult Train(Mlp net, Problem pr, TrainOptions o)
    {
        var sw = Stopwatch.StartNew();
        var train = pr.Rows(0).ToList();
        var test = pr.Rows(1).ToList();
        int P = net.W.Length;
        var w = (double[])net.W.Clone();
        var g = new double[P];
        double Err(double[] ww, List<int> rows) => net.Error(ww, pr.X, pr.Y, rows, null);
        var watch = test.Count > 0 ? test : train;
        double bestWatch = Err(w, watch);
        var best = (double[])w.Clone();
        int noImprove = 0, epoch = 0;
        string stop = "Maximum number of epochs exceeded";
        double prevErr = net.Error(w, pr.X, pr.Y, train, g);
        double initErr = prevErr;

        // Relative change is measured over the last 10 accepted steps (single steps can be tiny on a plateau) after the warm-up.
        var history = new List<double>();
        bool Stalled(double e)
        {
            history.Add(e);
            if (epoch <= WarmUp || history.Count <= 10) return false;
            double old = history[^11];
            return old > 0 && M.Abs(old - e) / old < o.RelChange;
        }

        bool Check(double trainErr)
        {
            double we = test.Count > 0 ? Err(w, test) : trainErr;
            if (we < bestWatch - 1e-12) { bestWatch = we; Array.Copy(w, best, P); noImprove = 0; }
            // The rule starts after a warm-up of 20 epochs: the first conjugate-gradient steps often raise the testing error briefly.
            else if (++noImprove >= o.ErrorSteps && epoch > WarmUp) { stop = $"{o.ErrorSteps} consecutive step(s) with no decrease in error"; return true; }
            if (o.MaxMinutes > 0 && sw.Elapsed.TotalMinutes > o.MaxMinutes) { stop = "Maximum training time exceeded"; return true; }
            return false;
        }

        if (o.Mode == "BATCH" && o.Optimization != "GRADIENTDESCENT")
        {
            // Scaled conjugate gradient (Møller 1993).
            var r = g.Select(x => -x).ToArray();
            var pdir = (double[])r.Clone();
            double lambda = o.Lambda, lambdaBar = 0, delta = 0;
            bool success = true;
            double e = prevErr;
            var wTry = new double[P];
            var gTry = new double[P];
            for (epoch = 1; epoch <= o.MaxEpochs; epoch++)
            {
                double p2 = Dot(pdir, pdir);
                if (p2 < 1e-30) { stop = "Error gradient is zero"; break; }
                if (success)
                {
                    double sigma = o.Sigma / M.Sqrt(p2);
                    for (int i = 0; i < P; i++) wTry[i] = w[i] + sigma * pdir[i];
                    net.Error(wTry, pr.X, pr.Y, train, gTry);
                    delta = 0;
                    for (int i = 0; i < P; i++) delta += pdir[i] * (gTry[i] - g[i]) / sigma;
                }
                delta += (lambda - lambdaBar) * p2;
                if (delta <= 0)
                {
                    lambdaBar = 2 * (lambda - delta / p2);
                    delta = -delta + lambda * p2;
                    lambda = lambdaBar;
                }
                double mu = Dot(pdir, r);
                double alpha = mu / delta;
                for (int i = 0; i < P; i++) wTry[i] = w[i] + alpha * pdir[i];
                double eNew = Err(wTry, train);
                double comp = 2 * delta * (e - eNew) / (mu * mu);
                if (comp >= 0)
                {
                    Array.Copy(wTry, w, P);
                    double ePrev = e;
                    e = net.Error(w, pr.X, pr.Y, train, g);
                    var rNew = g.Select(x => -x).ToArray();
                    lambdaBar = 0;
                    success = true;
                    if (epoch % P == 0) pdir = (double[])rNew.Clone();
                    else
                    {
                        double beta = (Dot(rNew, rNew) - Dot(rNew, r)) / mu;
                        for (int i = 0; i < P; i++) pdir[i] = rNew[i] + beta * pdir[i];
                    }
                    r = rNew;
                    if (comp >= 0.75) lambda *= 0.25;
                    if (Check(e)) break;
                    if (Stalled(e)) { stop = "Relative change in training error criterion achieved"; break; }
                    if (epoch > WarmUp && initErr > 0 && e / initErr < o.RelErrorRatio) { stop = "Training error ratio criterion achieved"; break; }
                }
                else { lambdaBar = lambda; success = false; }
                if (comp < 0.25) lambda += delta * (1 - comp) / p2;
                if (lambda > 1e30) { stop = "Error cannot be decreased further"; break; }
            }
        }
        else
        {
            // Gradient descent: batch, online (case by case) or mini-batch, with momentum and a decaying learning rate.
            var vel = new double[P];
            int batch = o.Mode switch { "ONLINE" => 1, "MINIBATCH" => M.Max(1, o.MiniBatch), _ => train.Count };
            double e = prevErr;
            for (epoch = 1; epoch <= o.MaxEpochs; epoch++)
            {
                double lr = o.LearnEpochs > 0 ? M.Max(o.LearnLower, o.LearnInit * M.Pow(o.LearnLower / o.LearnInit, M.Min(1.0, (epoch - 1) / (double)o.LearnEpochs))) : o.LearnInit;
                var order = batch == train.Count ? train : train.OrderBy(_ => Rand.Shared.Next()).ToList();
                for (int start = 0; start < order.Count; start += batch)
                {
                    var rows = order.Skip(start).Take(batch).ToList();
                    net.Error(w, pr.X, pr.Y, rows, g);
                    double scale = 1.0 / rows.Count;
                    for (int i = 0; i < P; i++) { vel[i] = o.Momentum * vel[i] - lr * g[i] * scale; w[i] += vel[i]; }
                }
                double ePrev = e;
                e = Err(w, train);
                if (double.IsNaN(e) || double.IsInfinity(e)) { stop = "Training diverged; try a smaller learning rate"; break; }
                if (Check(e)) break;
                if (Stalled(e)) { stop = "Relative change in training error criterion achieved"; break; }
                if (epoch > WarmUp && initErr > 0 && e / initErr < o.RelErrorRatio) { stop = "Training error ratio criterion achieved"; break; }
            }
        }
        if (epoch > o.MaxEpochs) epoch = o.MaxEpochs;
        net.W = best;
        return new TrainResult(epoch, stop, sw.Elapsed.TotalSeconds);
    }

    private static double Dot(double[] a, double[] b) { double s = 0; for (int i = 0; i < a.Length; i++) s += a[i] * b[i]; return s; }

    /// <summary>Radial basis function network: Gaussian units on k-means centers (optionally normalized), linear output.</summary>
    internal sealed class Rbf : IModel
    {
        public double[][] Centers = [];
        public double[] Widths = [];
        public bool Normalized = true;
        public double Overlap = 1;
        public double[][] OutW = []; // per output: bias + weights

        public double[] Hidden(double[] x)
        {
            var h = new double[Centers.Length];
            double sum = 0;
            for (int j = 0; j < h.Length; j++)
            {
                double d2 = 0;
                for (int i = 0; i < x.Length; i++) { double d = x[i] - Centers[j][i]; d2 += d * d; }
                h[j] = M.Exp(-d2 / (2 * Widths[j] * Widths[j] * Overlap));
                sum += h[j];
            }
            if (Normalized)
            {
                if (sum <= 1e-300) { int nearest = NearestCenter(x); for (int j = 0; j < h.Length; j++) h[j] = j == nearest ? 1 : 0; }
                else for (int j = 0; j < h.Length; j++) h[j] /= sum;
            }
            return h;
        }

        private int NearestCenter(double[] x)
        {
            int best = 0;
            double bd = double.PositiveInfinity;
            for (int j = 0; j < Centers.Length; j++)
            {
                double d2 = 0;
                for (int i = 0; i < x.Length; i++) { double d = x[i] - Centers[j][i]; d2 += d * d; }
                if (d2 < bd) { bd = d2; best = j; }
            }
            return best;
        }

        public double[] Predict(double[] x)
        {
            var h = Hidden(x);
            return OutW.Select(wo => { double z = wo[0]; for (int j = 0; j < h.Length; j++) z += wo[j + 1] * h[j]; return z; }).ToArray();
        }
    }

    /// <summary>k-means with k-means++ starts on the training rows.</summary>
    internal static (double[][] Centers, int[] Assign) KMeans(double[][] X, List<int> rows, int k)
    {
        int d = X[0].Length;
        var centers = new List<double[]> { (double[])X[rows[Rand.Shared.Next(rows.Count)]].Clone() };
        double D2(double[] a, double[] b) { double s = 0; for (int i = 0; i < d; i++) { double t = a[i] - b[i]; s += t * t; } return s; }
        while (centers.Count < k)
        {
            var dist = rows.Select(r => centers.Min(c => D2(X[r], c))).ToArray();
            double total = dist.Sum();
            if (total <= 0) break;
            double u = Rand.Shared.NextDouble() * total, acc = 0;
            int pick = rows[^1];
            for (int i = 0; i < rows.Count; i++) { acc += dist[i]; if (acc >= u) { pick = rows[i]; break; } }
            centers.Add((double[])X[pick].Clone());
        }
        var assign = new int[rows.Count];
        for (int it = 0; it < 100; it++)
        {
            bool changed = false;
            for (int i = 0; i < rows.Count; i++)
            {
                int best = 0;
                double bd = double.PositiveInfinity;
                for (int j = 0; j < centers.Count; j++) { double dd = D2(X[rows[i]], centers[j]); if (dd < bd) { bd = dd; best = j; } }
                if (assign[i] != best || it == 0) { changed |= assign[i] != best; assign[i] = best; }
            }
            var sums = centers.Select(_ => new double[d]).ToArray();
            var counts = new int[centers.Count];
            for (int i = 0; i < rows.Count; i++) { counts[assign[i]]++; for (int t = 0; t < d; t++) sums[assign[i]][t] += X[rows[i]][t]; }
            for (int j = 0; j < centers.Count; j++) if (counts[j] > 0) for (int t = 0; t < d; t++) centers[j][t] = sums[j][t] / counts[j];
            if (!changed && it > 0) break;
        }
        return (centers.ToArray(), assign);
    }

    internal static Rbf FitRbf(Problem pr, int units, bool normalized, double overlap)
    {
        var train = pr.Rows(0).ToList();
        var (centers, assign) = KMeans(pr.X, train, M.Min(units, train.Count));
        int k = centers.Length, d = pr.Inputs;
        var widths = new double[k];
        for (int j = 0; j < k; j++)
        {
            var members = Enumerable.Range(0, train.Count).Where(i => assign[i] == j).ToList();
            double s2 = members.Count == 0 ? 0 : members.Average(i => { double t = 0; for (int q = 0; q < d; q++) { double z = pr.X[train[i]][q] - centers[j][q]; t += z * z; } return t; }) / d;
            widths[j] = M.Sqrt(s2);
        }
        // A unit with no spread (one case or identical cases) uses the distance to its nearest other center.
        for (int j = 0; j < k; j++)
            if (widths[j] <= 1e-8)
            {
                double nearest = Enumerable.Range(0, k).Where(q => q != j).Select(q => M.Sqrt(Enumerable.Range(0, d).Sum(t => (centers[j][t] - centers[q][t]) * (centers[j][t] - centers[q][t])))).DefaultIfEmpty(1).Min();
                widths[j] = nearest > 0 ? nearest / 2 : 1;
            }
        var net = new Rbf { Centers = centers, Widths = widths, Normalized = normalized, Overlap = overlap };
        // Output weights by least squares (a tiny ridge keeps nearly collinear units stable).
        int q2 = k + 1;
        var A = new double[q2, q2];
        var B = new double[q2, pr.Outputs];
        foreach (int r in train)
        {
            var h = net.Hidden(pr.X[r]);
            var z = new double[q2];
            z[0] = 1;
            Array.Copy(h, 0, z, 1, k);
            for (int a = 0; a < q2; a++)
            {
                for (int b = 0; b < q2; b++) A[a, b] += z[a] * z[b];
                for (int o = 0; o < pr.Outputs; o++) B[a, o] += z[a] * pr.Y[r][o];
            }
        }
        double tr = 0;
        for (int a = 0; a < q2; a++) tr += A[a, a];
        for (int a = 1; a < q2; a++) A[a, a] += 1e-10 * tr / q2;
        var mA = MathNet.Numerics.LinearAlgebra.Matrix<double>.Build.DenseOfArray(A);
        var mB = MathNet.Numerics.LinearAlgebra.Matrix<double>.Build.DenseOfArray(B);
        var sol = mA.Solve(mB);
        net.OutW = Enumerable.Range(0, pr.Outputs).Select(o => Enumerable.Range(0, q2).Select(a => sol[a, o]).ToArray()).ToArray();
        return net;
    }

    // ================================================================ evaluation

    private static double SampleError(IModel m, Problem pr, IEnumerable<int> rows, bool crossEntropy)
    {
        double e = 0;
        foreach (int r in rows)
        {
            var o = m.Predict(pr.X[r]);
            for (int j = 0; j < o.Length; j++)
            {
                if (crossEntropy) { if (pr.Y[r][j] > 0) e -= pr.Y[r][j] * M.Log(M.Max(o[j], 1e-300)); }
                else { double d = o[j] - pr.Y[r][j]; e += 0.5 * d * d; }
            }
        }
        return e;
    }

    private static int ArgMax(double[] v) { int b = 0; for (int i = 1; i < v.Length; i++) if (v[i] > v[b]) b = i; return b; }

    private static double PercentIncorrect(IModel m, Problem pr, List<int> rows) =>
        rows.Count == 0 ? double.NaN : 100.0 * rows.Count(r => ArgMax(m.Predict(pr.X[r])) != pr.YClass[r]) / rows.Count;

    private static double RelativeError(IModel m, Problem pr, List<int> rows)
    {
        if (rows.Count == 0) return double.NaN;
        double mean = rows.Average(r => pr.YRaw[r]);
        double sse = rows.Sum(r => { double d = pr.Unscale(m.Predict(pr.X[r])[0]) - pr.YRaw[r]; return d * d; });
        double sst = rows.Sum(r => (pr.YRaw[r] - mean) * (pr.YRaw[r] - mean));
        return sst <= 0 ? double.NaN : sse / sst;
    }

    /// <summary>Importance: the increase in error when a predictor's input units are held at their training means, normalized to sum 1.</summary>
    private static double[] Importance(IModel m, Problem pr, bool crossEntropy)
    {
        var rows = pr.Rows(0).Concat(pr.Rows(1)).ToList();
        double baseErr = SampleError(m, pr, rows, crossEntropy);
        var imp = new double[pr.Features.Count];
        for (int f = 0; f < imp.Length; f++)
        {
            var units = Enumerable.Range(0, pr.FeatureOf.Count).Where(u => pr.FeatureOf[u] == f).ToArray();
            double e = 0;
            foreach (int r in rows)
            {
                var x = (double[])pr.X[r].Clone();
                foreach (int u in units) x[u] = pr.InputMeans[u];
                var o = m.Predict(x);
                for (int j = 0; j < o.Length; j++)
                {
                    if (crossEntropy) { if (pr.Y[r][j] > 0) e -= pr.Y[r][j] * M.Log(M.Max(o[j], 1e-300)); }
                    else { double d = o[j] - pr.Y[r][j]; e += 0.5 * d * d; }
                }
            }
            imp[f] = M.Max(0, e - baseErr);
        }
        double sum = imp.Sum();
        return sum > 0 ? imp.Select(v => v / sum).ToArray() : imp.Select(_ => 1.0 / imp.Length).ToArray();
    }

    // ================================================================ procedure

    private static string RescaleLabel(string r) => r switch { "NONE" => "None", "NORMALIZED" => "Normalized", "ADJNORMALIZED" => "Adjusted Normalized", _ => "Standardized" };

    private static void Run(Session s, Command c, OutputProcedure p, bool rbf)
    {
        string proc = rbf ? "RBF" : "MLP";
        var pr = Prepare(s, c, p, proc, rbf);
        var arch = c.Sub("ARCHITECTURE");
        var crit = c.Sub("CRITERIA");
        var train = pr.Rows(0).ToList();
        var test = pr.Rows(1).ToList();
        var hold = pr.Rows(2).ToList();
        IModel model;
        bool crossEntropy;
        string hiddenAct, outputAct;
        int[] hiddenUnits;
        TrainResult? tr = null;
        var autoSteps = new List<(int Units, double Err)>();
        bool auto;

        if (!rbf)
        {
            auto = KeyValues.Word(arch, "AUTOMATIC") != "NO" && KeyValues.Get(arch, "HIDDENLAYERS") == null && KeyValues.Get(arch, "HIDDENFUNCTION") == null && KeyValues.Get(arch, "OUTPUTFUNCTION") == null;
            var autoInner = KeyValues.Inner(KeyValues.Get(arch, "AUTOMATIC"));
            int minUnits = (int)(KeyValues.Number(autoInner, "MINUNITS") ?? 1), maxUnits = (int)(KeyValues.Number(autoInner, "MAXUNITS") ?? 50);
            bool tanh = KeyValues.Word(arch, "HIDDENFUNCTION") != "SIGMOID";
            string outF = Or(KeyValues.Word(arch, "OUTPUTFUNCTION")) ?? (pr.Categorical ? "SOFTMAX" : "IDENTITY");
            if (outF == "SOFTMAX" && !pr.Categorical) { p.Warn("MLP: the softmax output function needs a categorical dependent variable; identity is used."); outF = "IDENTITY"; }
            var hl = KeyValues.Get(arch, "HIDDENLAYERS");
            int layers = hl is { Count: > 0 } && hl[0].Kind == TokenKind.Number ? (int)hl[0].Number : 1;
            if (layers is < 1 or > 2) throw new SyntaxException("MLP: HIDDENLAYERS must be 1 or 2.");
            var nu = KeyValues.Get(KeyValues.Inner(hl), "NUMUNITS");
            var given = nu?.Where(t => t.Kind == TokenKind.Number).Select(t => (int)t.Number).ToList() ?? [];

            string mode = Or(KeyValues.Word(crit, "TRAINING")) ?? "BATCH";
            string opt = Or(KeyValues.Word(crit, "OPTIMIZATION")) ?? (mode == "BATCH" ? "SCALEDCONJUGATE" : "GRADIENTDESCENT");
            if (mode != "BATCH" && opt == "SCALEDCONJUGATE") { p.Warn("MLP: scaled conjugate gradient needs batch training; gradient descent is used."); opt = "GRADIENTDESCENT"; }
            var stopSub = c.Sub("STOPPINGRULES");
            var me = KeyValues.Get(stopSub, "MAXEPOCHS");
            int maxEpochs = me is { Count: > 0 } && me[0].Kind == TokenKind.Number ? (int)me[0].Number : 1000;
            var es = KeyValues.Get(stopSub, "ERRORSTEPS");
            int errorSteps = es is { Count: > 0 } && es[0].Kind == TokenKind.Number ? (int)es[0].Number : test.Count > 0 ? 1 : 10;
            var timer = KeyValues.Get(stopSub, "TRAININGTIMER");
            double maxMin = timer is { Count: > 0 } && timer[0].Is("OFF") ? 0 : KeyValues.Number(KeyValues.Inner(timer), "MAXTIME") ?? 15;
            var mb = KeyValues.Get(crit, "MINIBATCHSIZE");
            var o = new TrainOptions(mode, opt, M.Max(1, maxEpochs), M.Max(1, errorSteps),
                KeyValues.Number(stopSub, "RELATIVECHANGE") ?? 1e-4, KeyValues.Number(stopSub, "TRAININGERRORRATIO") ?? 0.001, maxMin,
                KeyValues.Number(crit, "LEARNINGINITIAL") ?? 0.4, KeyValues.Number(crit, "LEARNINGLOWER") ?? 0.001,
                (int)(KeyValues.Number(crit, "LEARNINGEPOCHS") ?? 10), KeyValues.Number(crit, "MOMENTUM") ?? 0.9,
                mb is { Count: > 0 } && mb[0].Kind == TokenKind.Number ? (int)mb[0].Number : M.Max(1, M.Min(train.Count, 10)),
                KeyValues.Number(crit, "SIGMAINITIAL") ?? 5e-5, KeyValues.Number(crit, "LAMBDAINITIAL") ?? 5e-7);

            Mlp Build(int[] hidden)
            {
                var sizes = new[] { pr.Inputs }.Concat(hidden).Append(pr.Outputs).ToArray();
                var net = new Mlp { Sizes = sizes, Tanh = tanh, Output = outF, W = new double[Mlp.Count(sizes)] };
                for (int i = 0; i < net.W.Length; i++) net.W[i] = Rand.Shared.NextDouble() - 0.5;
                return net;
            }
            Mlp net;
            if (auto)
            {
                // Automatic architecture: one hidden layer; the number of units is chosen on the testing sample when there
                // is one, otherwise by BIC on the training sample.
                int hi = M.Clamp(M.Min(maxUnits, 12), minUnits, M.Max(minUnits, maxUnits));
                net = null!;
                double best = double.PositiveInfinity;
                TrainResult? bestTr = null;
                for (int u = M.Max(1, minUnits); u <= hi; u++)
                {
                    var cand = Build([u]);
                    var res = Train(cand, pr, o);
                    double score;
                    if (test.Count > 0) score = SampleError(cand, pr, test, outF == "SOFTMAX") / test.Count;
                    else
                    {
                        double e = SampleError(cand, pr, train, outF == "SOFTMAX");
                        score = 2 * e + cand.W.Length * M.Log(train.Count);
                    }
                    autoSteps.Add((u, score));
                    if (score < best) { best = score; net = cand; bestTr = res; }
                }
                tr = bestTr;
            }
            else
            {
                int[] hidden = given.Count >= layers ? given.Take(layers).ToArray()
                    : Enumerable.Range(0, layers).Select(l => l < given.Count ? given[l] : M.Max(1, (int)M.Round(M.Sqrt(pr.Inputs * pr.Outputs)) + 1)).ToArray();
                if (hidden.Any(h => h < 1)) throw new SyntaxException("MLP: NUMUNITS must be positive.");
                net = Build(hidden);
                tr = Train(net, pr, o);
            }
            model = net;
            crossEntropy = outF == "SOFTMAX";
            hiddenAct = tanh ? "Hyperbolic tangent" : "Sigmoid";
            outputAct = outF switch { "SOFTMAX" => "Softmax", "SIGMOID" => "Sigmoid", "TANH" => "Hyperbolic tangent", _ => "Identity" };
            hiddenUnits = net.Sizes[1..^1];
        }
        else
        {
            bool normalized = KeyValues.Word(arch, "HIDDENFUNCTION") != "ORBF";
            var minU = KeyValues.Get(arch, "MINUNITS");
            var maxU = KeyValues.Get(arch, "MAXUNITS");
            int lo = minU is { Count: > 0 } && minU[0].Kind == TokenKind.Number ? (int)minU[0].Number : 2;
            int hi = maxU is { Count: > 0 } && maxU[0].Kind == TokenKind.Number ? (int)maxU[0].Number : M.Max(lo, M.Min(10, train.Count - 1));
            var nUnits = KeyValues.Get(arch, "NUMUNITS");
            if (nUnits is { Count: > 0 } && nUnits[0].Kind == TokenKind.Number) lo = hi = (int)nUnits[0].Number;
            if (lo < 1 || hi < lo) throw new SyntaxException("RBF: MINUNITS and MAXUNITS must satisfy 1 <= MINUNITS <= MAXUNITS.");
            hi = M.Min(hi, train.Count);
            lo = M.Min(lo, hi);
            var ov = KeyValues.Get(crit, "OVERLAP");
            double overlap = ov is { Count: > 0 } && ov[0].Kind == TokenKind.Number ? ov[0].Number : 1 + 0.1 * pr.Outputs;
            auto = lo != hi;
            Rbf? best = null;
            double bestScore = double.PositiveInfinity;
            var sw = Stopwatch.StartNew();
            for (int u = lo; u <= hi; u++)
            {
                var cand = FitRbf(pr, u, normalized, overlap);
                double e = SampleError(cand, pr, train, false);
                int nPar = cand.Centers.Length * (pr.Inputs + 1) + (cand.Centers.Length + 1) * pr.Outputs;
                // BIC on the training sample chooses the number of units.
                double score = train.Count * M.Log(M.Max(2 * e, 1e-300) / train.Count) + nPar * M.Log(train.Count);
                autoSteps.Add((cand.Centers.Length, score));
                if (score < bestScore) { bestScore = score; best = cand; }
            }
            model = best!;
            tr = new TrainResult(1, "", sw.Elapsed.TotalSeconds);
            crossEntropy = false;
            hiddenAct = normalized ? "Softmax" : "Gaussian";
            outputAct = "Identity";
            hiddenUnits = [best!.Centers.Length];
        }

        // ---- output
        var print = c.Sub("PRINT");
        bool Has(string k, bool dflt) => print == null ? dflt : print.Has(k) && !print.Has("NONE");
        string depName = pr.Dep.DisplayName;

        if (Has("CPS", true))
        {
            var cps = p.Add(new PivotTable("Case Processing Summary") { RowLabelLevels = 2 });
            cps.Headers("N", "Percent");
            double nValid = train.Count + test.Count + hold.Count;
            cps.AddRow(["Sample", "Training"], Cell.Count(train.Count), Cell.Pct(100 * train.Count / nValid));
            if (test.Count > 0) cps.AddRow(["", "Testing"], Cell.Count(test.Count), Cell.Pct(100 * test.Count / nValid));
            if (hold.Count > 0) cps.AddRow(["", "Holdout"], Cell.Count(hold.Count), Cell.Pct(100 * hold.Count / nValid));
            int total = s.Groups().SelectMany(g => g.Rows).Distinct().Count();
            cps.AddRow(["Valid", ""], Cell.Count(nValid), Cell.Pct(100));
            cps.AddRow(["Excluded", ""], Cell.Count(total - nValid), Cell.Empty);
            cps.AddRow(["Total", ""], Cell.Count(total), Cell.Empty);
        }

        if (Has("NETWORKINFO", true))
        {
            var ni = p.Add(new PivotTable("Network Information") { RowLabelLevels = 2 });
            ni.Headers("Value");
            if (pr.FactorNames.Count > 0) ni.AddRow(["Input Layer", "Factors"], Cell.Of(string.Join(", ", pr.FactorNames)));
            if (pr.CovariateNames.Count > 0) ni.AddRow([pr.FactorNames.Count > 0 ? "" : "Input Layer", "Covariates"], Cell.Of(string.Join(", ", pr.CovariateNames)));
            ni.AddRow(["", "Number of Units"], Cell.Count(pr.Inputs).WithMarker("a"));
            if (pr.CovariateNames.Count > 0) ni.AddRow(["", "Rescaling Method for Covariates"], Cell.Of(RescaleLabel(pr.CovRescale)));
            ni.AddRow(["Hidden Layer(s)", "Number of Hidden Layers"], Cell.Count(hiddenUnits.Length));
            for (int l = 0; l < hiddenUnits.Length; l++) ni.AddRow(["", $"Number of Units in Hidden Layer {l + 1}"], Cell.Count(hiddenUnits[l]).WithMarker("a"));
            ni.AddRow(["", "Activation Function"], Cell.Of(hiddenAct));
            ni.AddRow(["Output Layer", "Dependent Variables"], Cell.Of(depName));
            ni.AddRow(["", "Number of Units"], Cell.Count(pr.Outputs));
            if (!pr.Categorical) ni.AddRow(["", "Rescaling Method for Scale Dependents"], Cell.Of(RescaleLabel(pr.DepRescale)));
            ni.AddRow(["", "Activation Function"], Cell.Of(outputAct));
            ni.AddRow(["", "Error Function"], Cell.Of(crossEntropy ? "Cross-entropy" : "Sum of Squares"));
            ni.Footnotes.Add("a. Excluding the bias unit");
            if (auto) ni.Footnotes.Add(rbf ? "The number of hidden units was chosen by the Bayesian information criterion on the training sample."
                : test.Count > 0 ? "Automatic architecture: the number of hidden units was chosen by the testing error." : "Automatic architecture: the number of hidden units was chosen by the Bayesian information criterion on the training sample.");
        }

        if (Has("SUMMARY", true))
        {
            var ms = p.Add(new PivotTable("Model Summary") { RowLabelLevels = 2 });
            ms.Headers("Value");
            string errLabel = crossEntropy ? "Cross Entropy Error" : "Sum of Squares Error";
            foreach (var (name, rows) in new[] { ("Training", train), ("Testing", test), ("Holdout", hold) })
            {
                if (rows.Count == 0) continue;
                bool first = true;
                string L() { var l = first ? name : ""; first = false; return l; }
                if (name != "Holdout") ms.AddRow([L(), errLabel], Cell.Num(SampleError(model, pr, rows, crossEntropy), 3));
                if (pr.Categorical) ms.AddRow([L(), "Percent Incorrect Predictions"], Cell.Pct(PercentIncorrect(model, pr, rows)));
                else ms.AddRow([L(), "Relative Error"], Cell.Num(RelativeError(model, pr, rows), 3));
                if (name == "Training" && !rbf && tr != null)
                {
                    ms.AddRow(["", "Stopping Rule Used"], Cell.Of(tr.StopRule));
                    ms.AddRow(["", "Training Epochs"], Cell.Count(tr.Epochs));
                }
                if (name == "Training" && tr != null) ms.AddRow(["", "Training Time"], Cell.Of(TimeSpan.FromSeconds(tr.Seconds).ToString(@"h\:mm\:ss\.fff")));
            }
            ms.Footnotes.Add($"Dependent Variable: {depName}");
            if (!rbf) ms.Footnotes.Add($"The error-steps stopping rule is applied after the first {WarmUp} epochs; the weights with the lowest {(test.Count > 0 ? "testing" : "training")} error are kept.");
            if (!crossEntropy) ms.Footnotes.Add("Sum of squares error is ½·Σ(observed − predicted)² on the rescaled dependent variable (or category indicators).");
        }

        if (Has("CLASSIFICATION", true) && pr.Categorical)
        {
            var classes = pr.Classes;
            var ct = p.Add(new PivotTable("Classification") { RowLabelLevels = 2 });
            ct.CornerLabels.Add("Sample");
            ct.CornerLabels.Add("Observed");
            ct.HeaderRow(new HeaderCell("Predicted", classes.Count + 1));
            ct.Headers(classes.Select(x => x.Label).Append("Percent Correct").ToArray());
            foreach (var (name, idx) in new[] { ("Training", train), ("Testing", test), ("Holdout", hold) })
            {
                if (idx.Count == 0) continue;
                var pred = idx.ToDictionary(i => i, i => ArgMax(model.Predict(pr.X[i])));
                for (int a = 0; a < classes.Count; a++)
                {
                    var obs = idx.Where(i => pr.YClass[i] == a).ToList();
                    var cells = Enumerable.Range(0, classes.Count).Select(b => Cell.Count(obs.Count(i => pred[i] == b))).ToList();
                    cells.Add(obs.Count > 0 ? Cell.Pct(100.0 * obs.Count(i => pred[i] == a) / obs.Count) : Cell.Empty);
                    var row = ct.AddRow([a == 0 ? name : "", classes[a].Label], cells.ToArray());
                    if (a == 0) row.GroupStart = true;
                }
                var over = Enumerable.Range(0, classes.Count).Select(b => Cell.Pct(100.0 * idx.Count(i => pred[i] == b) / idx.Count)).ToList();
                over.Add(Cell.Pct(100.0 * idx.Count(i => pred[i] == pr.YClass[i]) / idx.Count));
                ct.AddRow(["", "Overall Percent"], over.ToArray());
            }
            ct.Footnotes.Add($"Dependent Variable: {depName}");
        }

        string OutName(int j) => pr.Categorical ? $"[{pr.Dep.Name}={pr.Classes[j].Label}]" : pr.Dep.Name;
        if (Has("SOLUTION", false))
        {
            var pe = p.Add(new PivotTable("Parameter Estimates") { RowLabelLevels = 2 });
            pe.CornerLabels.Add("Predictor");
            pe.CornerLabels.Add("");
            if (model is Mlp mlp)
            {
                var layerNames = Enumerable.Range(1, mlp.Sizes.Length - 1).Select(l => l == mlp.Sizes.Length - 1 ? "Output Layer" : $"Hidden Layer {l}").ToList();
                pe.HeaderRow(Enumerable.Range(1, mlp.Sizes.Length - 1).Select(l => new HeaderCell(layerNames[l - 1], mlp.Sizes[l])).ToArray());
                var heads = new List<string>();
                for (int l = 1; l < mlp.Sizes.Length; l++)
                    for (int j = 0; j < mlp.Sizes[l]; j++) heads.Add(l == mlp.Sizes.Length - 1 ? OutName(j) : $"H({l}:{j + 1})");
                pe.Headers(heads.ToArray());
                int total = heads.Count;
                int offset = 0, colStart = 0;
                for (int l = 1; l < mlp.Sizes.Length; l++)
                {
                    int nIn = mlp.Sizes[l - 1], nOut = mlp.Sizes[l];
                    string layer = l == 1 ? "Input Layer" : $"Hidden Layer {l - 1}";
                    var names = new List<string> { "(Bias)" };
                    names.AddRange(l == 1 ? pr.UnitNames : Enumerable.Range(1, nIn).Select(j => $"H({l - 1}:{j})"));
                    for (int i = 0; i <= nIn; i++)
                    {
                        var cells = Enumerable.Repeat(Cell.Empty, total).ToArray();
                        for (int j = 0; j < nOut; j++) cells[colStart + j] = Cell.Num(mlp.W[offset + j * (nIn + 1) + i], 3);
                        pe.AddRow([i == 0 ? layer : "", names[i]], cells);
                    }
                    offset += nOut * (nIn + 1);
                    colStart += nOut;
                }
            }
            else if (model is Rbf rb)
            {
                int k = rb.Centers.Length;
                pe.HeaderRow(new HeaderCell("Hidden Layer", k), new HeaderCell("Output Layer", pr.Outputs));
                pe.Headers(Enumerable.Range(1, k).Select(j => $"H({j})").Concat(Enumerable.Range(0, pr.Outputs).Select(OutName)).ToArray());
                for (int i = 0; i < pr.Inputs; i++)
                    pe.AddRow([i == 0 ? "Input Layer" : "", pr.UnitNames[i]], Enumerable.Range(0, k).Select(j => Cell.Num(rb.Centers[j][i], 3)).Concat(Enumerable.Repeat(Cell.Empty, pr.Outputs)).ToArray());
                pe.AddRow(["Hidden Unit Width", ""], rb.Widths.Select(w => Cell.Num(w, 3)).Concat(Enumerable.Repeat(Cell.Empty, pr.Outputs)).ToArray());
                pe.AddRow(["Hidden Layer", "(Bias)"], Enumerable.Repeat(Cell.Empty, k).Concat(rb.OutW.Select(w => Cell.Num(w[0], 3))).ToArray());
                for (int j = 0; j < k; j++)
                    pe.AddRow(["", $"H({j + 1})"], Enumerable.Repeat(Cell.Empty, k).Concat(rb.OutW.Select(w => Cell.Num(w[j + 1], 3))).ToArray());
                pe.Footnotes.Add("Input-layer rows give the hidden-unit centers on the rescaled inputs.");
            }
        }

        if (Has("IMPORTANCE", false))
        {
            var imp = Importance(model, pr, crossEntropy);
            double mx = imp.Max();
            var it = p.Add(new PivotTable("Independent Variable Importance"));
            it.Headers("Importance", "Normalized Importance");
            for (int f = 0; f < imp.Length; f++) it.AddRow(pr.Features[f], Cell.Num(imp[f], 3), Cell.Pct(mx > 0 ? 100 * imp[f] / mx : 0));
            it.Footnotes.Add("Importance is the increase in error (training and testing samples) when the predictor is held at its training mean, relative to the total over all predictors.");
        }

        if (auto && autoSteps.Count > 1 && Has("SUMMARY", true))
        {
            var at = p.Add(new PivotTable("Hidden Units Selection"));
            at.CornerLabels.Add("Hidden Units");
            bool byTest = !rbf && test.Count > 0;
            at.Headers(byTest ? "Mean Testing Error" : "BIC");
            int chosen = hiddenUnits[0];
            foreach (var (u, e) in autoSteps) at.AddRow(u.ToString(), Cell.Num(e, 3).WithMarker(u == chosen ? "a" : ""));
            at.Footnotes.Add("a. Selected number of hidden units.");
        }

        // ---- SAVE PREDVAL[(name)] PSEUDOPROB[(rootname)]
        if (c.Sub("SAVE") is { } save)
        {
            var ds = s.Dataset;
            string NameOf(string key, string stem)
            {
                int at = save.Tokens.FindIndex(t => t.Is(key));
                return at >= 0 && at + 2 < save.Tokens.Count && save.Tokens[at + 1].IsPunct("(") ? save.Tokens[at + 2].Text : KeyValues.FreeName(ds, stem);
            }
            var outs = pr.X.Select(model.Predict).ToArray();
            var adds = new List<(Variable V, Column Col)>();
            if (save.Has("PREDVAL"))
            {
                string name = NameOf("PREDVAL", proc + "_PredictedValue");
                if (pr.Categorical && pr.Dep.IsString)
                {
                    var col = new string[ds.CaseCount];
                    Array.Fill(col, "");
                    for (int i = 0; i < pr.Scoring.Count; i++) col[pr.Scoring[i]] = pr.Classes[ArgMax(outs[i])].Str ?? "";
                    adds.Add((new Variable(name, VariableType.String) { Width = pr.Dep.Width, Label = "Predicted Value" }, new StringColumn(col)));
                }
                else
                {
                    var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                    for (int i = 0; i < pr.Scoring.Count; i++) col[pr.Scoring[i]] = pr.Categorical ? pr.Classes[ArgMax(outs[i])].Num : pr.Unscale(outs[i][0]);
                    var v = new Variable(name) { Label = "Predicted Value", Decimals = pr.Categorical ? pr.Dep.Decimals : M.Min(pr.Dep.Decimals + 2, 16) };
                    if (pr.Categorical) foreach (var (val, lab) in pr.Dep.ValueLabels.Numeric) v.ValueLabels.Set(val, lab);
                    adds.Add((v, new NumericColumn(col)));
                }
            }
            if (save.Has("PSEUDOPROB") && pr.Categorical)
            {
                string root = NameOf("PSEUDOPROB", proc + "_PseudoProbability");
                for (int a = 0; a < pr.Classes.Count && a < 25; a++)
                {
                    var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                    for (int i = 0; i < pr.Scoring.Count; i++) col[pr.Scoring[i]] = outs[i][a];
                    adds.Add((new Variable(KeyValues.FreeName(ds, $"{root}_{a + 1}")) { Label = $"Predicted Pseudo-probability for {depName} = {pr.Classes[a].Label}", Decimals = 3 }, new NumericColumn(col)));
                }
            }
            if (adds.Count > 0)
            {
                foreach (var (v, _) in adds) if (ds.Find(v.Name) != null) throw new SyntaxException($"{proc}: the variable {v.Name} already exists.");
                s.Editor.Transform(proc, () => { foreach (var (v, col) in adds) ds.InsertVariable(ds.VariableCount, v, col); });
            }
        }
        if (c.HasSub("OUTFILE")) p.Warn($"{proc}: OUTFILE (model XML) is not supported and was ignored.");
        if (c.HasSub("PLOT")) p.Warn($"{proc}: /PLOT charts are not produced yet.");
    }
}
