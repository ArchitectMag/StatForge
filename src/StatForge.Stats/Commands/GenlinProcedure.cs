using MathNet.Numerics;
using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// GENLIN: generalized linear models (normal, binomial, Poisson, gamma, inverse Gaussian and negative binomial
/// distributions with the usual links), fitted by maximum likelihood with Fisher scoring.
/// </summary>
public static class GenlinProcedure
{
    public static void RegisterAll() => Session.Register("GENLIN", "Generalized Linear Models", Run);

    internal enum Dist { Normal, Binomial, Poisson, Gamma, IGauss, NegBin }
    internal enum LinkKind { Identity, Log, Logit, Probit, Cloglog, Nloglog, Power, Logc }

    internal sealed record Link(LinkKind Kind, double Power = 1)
    {
        public double G(double mu) => Kind switch
        {
            LinkKind.Identity => mu,
            LinkKind.Log => M.Log(mu),
            LinkKind.Logit => M.Log(mu / (1 - mu)),
            LinkKind.Probit => Normal.InvCDF(0, 1, mu),
            LinkKind.Cloglog => M.Log(-M.Log(1 - mu)),
            LinkKind.Nloglog => -M.Log(-M.Log(mu)),
            LinkKind.Logc => M.Log(1 - mu),
            _ => Power == 0 ? M.Log(mu) : M.Pow(mu, Power),
        };

        public double Inv(double eta) => Kind switch
        {
            LinkKind.Identity => eta,
            LinkKind.Log => M.Exp(eta),
            LinkKind.Logit => 1 / (1 + M.Exp(-eta)),
            LinkKind.Probit => Normal.CDF(0, 1, eta),
            LinkKind.Cloglog => 1 - M.Exp(-M.Exp(eta)),
            LinkKind.Nloglog => M.Exp(-M.Exp(-eta)),
            LinkKind.Logc => 1 - M.Exp(eta),
            _ => Power == 0 ? M.Exp(eta) : M.Pow(eta, 1 / Power),
        };

        /// <summary>d mu / d eta.</summary>
        public double DMu(double eta) => Kind switch
        {
            LinkKind.Identity => 1,
            LinkKind.Log => M.Exp(eta),
            LinkKind.Logit => M.Exp(-eta) / M.Pow(1 + M.Exp(-eta), 2),
            LinkKind.Probit => Normal.PDF(0, 1, eta),
            LinkKind.Cloglog => M.Exp(eta - M.Exp(eta)),
            LinkKind.Nloglog => M.Exp(-eta - M.Exp(-eta)),
            LinkKind.Logc => -M.Exp(eta),
            _ => Power == 0 ? M.Exp(eta) : M.Pow(eta, 1 / Power - 1) / Power,
        };

        public string Name => Kind switch
        {
            LinkKind.Identity => "Identity",
            LinkKind.Log => "Log",
            LinkKind.Logit => "Logit",
            LinkKind.Probit => "Probit",
            LinkKind.Cloglog => "Complementary log-log",
            LinkKind.Nloglog => "Negative log-log",
            LinkKind.Logc => "Log complement",
            _ => $"Power({Power.ToString(System.Globalization.CultureInfo.InvariantCulture)})",
        };
    }

    internal sealed class Family(Dist dist, double k)
    {
        public Dist D { get; } = dist;
        /// <summary>Negative binomial ancillary parameter.</summary>
        public double K { get; set; } = k;
        public bool FixedScale => D is Dist.Binomial or Dist.Poisson or Dist.NegBin;

        public double V(double mu) => D switch
        {
            Dist.Normal => 1,
            Dist.Binomial => mu * (1 - mu),
            Dist.Poisson => mu,
            Dist.Gamma => mu * mu,
            Dist.IGauss => mu * mu * mu,
            _ => mu + K * mu * mu,
        };

        public bool Valid(double mu) => D switch
        {
            Dist.Normal => !double.IsNaN(mu) && !double.IsInfinity(mu),
            Dist.Binomial => mu > 0 && mu < 1,
            _ => mu > 0 && !double.IsInfinity(mu),
        };

        private static double XLogX(double y, double mu) => y == 0 ? 0 : y * M.Log(y / mu);

        public double UnitDeviance(double y, double mu) => D switch
        {
            Dist.Normal => (y - mu) * (y - mu),
            Dist.Binomial => 2 * (XLogX(y, mu) + XLogX(1 - y, 1 - mu)),
            Dist.Poisson => 2 * (XLogX(y, mu) - (y - mu)),
            Dist.Gamma => 2 * (-M.Log(y / mu) + (y - mu) / mu),
            Dist.IGauss => (y - mu) * (y - mu) / (y * mu * mu),
            _ => 2 * (XLogX(y, mu) - (y + 1 / K) * M.Log((1 + K * y) / (1 + K * mu))),
        };

        /// <summary>Full log-likelihood of one observation with prior weight m (trials times case weight for binomial).</summary>
        public double LogLik(double y, double mu, double m, double phi, double trials)
        {
            switch (D)
            {
                case Dist.Normal: return -0.5 * m * ((y - mu) * (y - mu) / phi + M.Log(2 * M.PI * phi));
                case Dist.Binomial:
                {
                    double w = m / trials, r = y * trials;
                    double lc = SpecialFunctions.GammaLn(trials + 1) - SpecialFunctions.GammaLn(r + 1) - SpecialFunctions.GammaLn(trials - r + 1);
                    return w * (lc + (r > 0 ? r * M.Log(mu) : 0) + (trials - r > 0 ? (trials - r) * M.Log(1 - mu) : 0));
                }
                case Dist.Poisson: return m * ((y > 0 ? y * M.Log(mu) : 0) - mu - SpecialFunctions.GammaLn(y + 1));
                case Dist.Gamma:
                {
                    double nu = 1 / phi;
                    return m * (nu * M.Log(nu * y / mu) - nu * y / mu - M.Log(y) - SpecialFunctions.GammaLn(nu));
                }
                case Dist.IGauss: return -0.5 * m * (M.Log(2 * M.PI * phi * y * y * y) + (y - mu) * (y - mu) / (phi * y * mu * mu));
                default:
                {
                    double a = 1 / K;
                    return m * (SpecialFunctions.GammaLn(y + a) - SpecialFunctions.GammaLn(a) - SpecialFunctions.GammaLn(y + 1)
                        + (y > 0 ? y * M.Log(K * mu / (1 + K * mu)) : 0) - a * M.Log(1 + K * mu));
                }
            }
        }

        public string Name => D switch
        {
            Dist.Normal => "Normal",
            Dist.Binomial => "Binomial",
            Dist.Poisson => "Poisson",
            Dist.Gamma => "Gamma",
            Dist.IGauss => "Inverse Gaussian",
            _ => "Negative binomial",
        };
    }

    internal sealed record Fit(double[] Beta, Matrix<double> Cov, double[] Mu, double[] Eta, double Phi, double Deviance, double Pearson,
        double LogLik, int Iterations, bool Converged);

    internal enum ScaleMethod { Mle, Deviance, Pearson, Fixed }

    /// <summary>
    /// Fits the model by Fisher scoring with step halving. The covariance is the inverse of the observed information
    /// (the Hessian used by Newton-Raphson), times the scale parameter.
    /// </summary>
    internal static Fit FitModel(double[][] X, double[] y, double[] m, double[] trials, double[] offset, Family fam, Link link,
        ScaleMethod scaleMethod, double fixedScale, int maxIter = 100)
    {
        int n = y.Length, p = X.Length == 0 ? 0 : X[0].Length;
        var mu = new double[n];
        double ybar = y.Zip(m).Sum(t => t.First * t.Second) / m.Sum();
        for (int i = 0; i < n; i++)
            mu[i] = fam.D == Dist.Binomial ? (m[i] * y[i] + 0.5) / (m[i] + 1) : fam.D == Dist.Normal ? y[i] : (y[i] + ybar) / 2;
        var eta = mu.Select(link.G).ToArray();
        if (eta.Any(e => double.IsNaN(e) || double.IsInfinity(e)))
            throw new SyntaxException($"GENLIN: the {link.Name} link function is not appropriate for the values of the dependent variable with the {fam.Name} distribution.");
        var beta = new double[p];
        double Dev(double[] mus) => Enumerable.Range(0, n).Sum(i => m[i] * fam.UnitDeviance(y[i], mus[i]));
        double dev = double.PositiveInfinity;
        bool converged = false;
        int it = 0;
        if (p > 0)
        {
            // Start from weighted least squares on the working response.
            for (it = 1; it <= maxIter; it++)
            {
                var Xm = Matrix<double>.Build.DenseOfRowArrays(X);
                var w = new double[n];
                var z = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double d = link.DMu(eta[i]);
                    w[i] = m[i] * d * d / fam.V(mu[i]);
                    z[i] = eta[i] - offset[i] + (y[i] - mu[i]) / d;
                }
                var Xw = Xm.Clone();
                for (int i = 0; i < n; i++) Xw.SetRow(i, Xm.Row(i) * w[i]);
                var xtwx = Xw.TransposeThisAndMultiply(Xm);
                var newBeta = xtwx.Solve(Xw.TransposeThisAndMultiply(Vector<double>.Build.DenseOfArray(z))).ToArray();
                if (newBeta.Any(double.IsNaN)) throw new SyntaxException("GENLIN: the model cannot be estimated (singular information matrix); remove redundant predictors.");
                // Step halving until the means are valid and the deviance does not increase.
                double step = 1;
                double[] nb = newBeta, ne = eta, nm = mu;
                double nd = double.NaN;
                for (int h = 0; h < 30; h++)
                {
                    nb = beta.Select((b, j) => it == 1 ? newBeta[j] : b + step * (newBeta[j] - b)).ToArray();
                    ne = Enumerable.Range(0, n).Select(i => X[i].Select((x, j) => x * nb[j]).Sum() + offset[i]).ToArray();
                    nm = ne.Select(link.Inv).ToArray();
                    if (nm.All(fam.Valid)) { nd = Dev(nm); if (nd <= dev * (1 + 1e-12) || double.IsInfinity(dev)) break; }
                    step /= 2;
                }
                if (double.IsNaN(nd)) throw new SyntaxException("GENLIN: the iterations produced invalid predicted means; try another link function.");
                double change = nb.Zip(beta, (a, b) => M.Abs(a - b) / M.Max(M.Abs(b), 1e-8)).DefaultIfEmpty(0).Max();
                double rel = double.IsInfinity(dev) ? 1 : M.Abs(nd - dev) / (M.Abs(nd) + 1e-10);
                beta = nb; eta = ne; mu = nm; dev = nd;
                if (it > 1 && (change < 1e-10 || rel < 1e-14)) { converged = true; break; }
            }
        }
        else
        {
            eta = offset.ToArray(); mu = eta.Select(link.Inv).ToArray(); dev = Dev(mu); converged = true;
        }
        double pearson = Enumerable.Range(0, n).Sum(i => m[i] * (y[i] - mu[i]) * (y[i] - mu[i]) / fam.V(mu[i]));
        double N = m.Sum();
        double phi = 1;
        if (scaleMethod == ScaleMethod.Fixed) phi = fixedScale;
        else if (scaleMethod == ScaleMethod.Deviance) phi = dev / (n - p);
        else if (scaleMethod == ScaleMethod.Pearson) phi = pearson / (n - p);
        else if (!fam.FixedScale)
        {
            phi = fam.D switch
            {
                Dist.Normal or Dist.IGauss => dev / N,
                _ => 1 / GammaShape(dev / (2 * N)),
            };
        }
        if (fam.D == Dist.Binomial && scaleMethod == ScaleMethod.Mle) phi = 1;
        // Observed information from the analytic score, differentiated numerically.
        var cov = Matrix<double>.Build.Dense(p, p);
        if (p > 0)
        {
            double[] Score(double[] b)
            {
                var g = new double[p];
                for (int i = 0; i < n; i++)
                {
                    double e = X[i].Select((x, j) => x * b[j]).Sum() + offset[i], u = link.Inv(e);
                    double f = m[i] * (y[i] - u) / fam.V(u) * link.DMu(e);
                    for (int j = 0; j < p; j++) g[j] += f * X[i][j];
                }
                return g;
            }
            var H = Matrix<double>.Build.Dense(p, p);
            for (int j = 0; j < p; j++)
            {
                double h = 1e-5 * M.Max(1, M.Abs(beta[j]));
                var bp = (double[])beta.Clone(); bp[j] += h;
                var bm = (double[])beta.Clone(); bm[j] -= h;
                var sp = Score(bp); var sm = Score(bm);
                for (int k = 0; k < p; k++) H[k, j] = -(sp[k] - sm[k]) / (2 * h);
            }
            H = (H + H.Transpose()) / 2;
            cov = H.Inverse() * phi;
        }
        double ll = Enumerable.Range(0, n).Sum(i => fam.LogLik(y[i], mu[i], m[i], fam.FixedScale && scaleMethod != ScaleMethod.Fixed ? 1 : phi, trials[i]));
        if (fam.FixedScale) ll = Enumerable.Range(0, n).Sum(i => fam.LogLik(y[i], mu[i], m[i], 1, trials[i]));
        return new Fit(beta, cov, mu, eta, phi, dev, pearson, ll, it, converged);
    }

    /// <summary>Maximum likelihood gamma shape: solves ln(nu) - digamma(nu) = mean unit deviance / 2.</summary>
    internal static double GammaShape(double target)
    {
        if (target <= 0) return 1e10;
        double lo = 1e-8, hi = 1e10;
        for (int i = 0; i < 300; i++)
        {
            double mid = M.Sqrt(lo * hi);
            double f = M.Log(mid) - SpecialFunctions.DiGamma(mid);   // decreasing in nu
            if (f > target) lo = mid; else hi = mid;
            if (hi / lo < 1 + 1e-15) break;
        }
        return M.Sqrt(lo * hi);
    }

    private static Link ParseLink(IReadOnlyList<Token> spec, Dist dist)
    {
        string w = spec.FirstOrDefault(t => t.Kind == TokenKind.Identifier).Text?.ToUpperInvariant() ?? "";
        double pw = AdvancedRegression.Numbers(spec).FirstOrDefault(1);
        return w switch
        {
            "IDENTITY" => new Link(LinkKind.Identity),
            "LOG" => new Link(LinkKind.Log),
            "LOGIT" => new Link(LinkKind.Logit),
            "PROBIT" => new Link(LinkKind.Probit),
            "CLOGLOG" => new Link(LinkKind.Cloglog),
            "NLOGLOG" => new Link(LinkKind.Nloglog),
            "LOGC" => new Link(LinkKind.Logc),
            "POWER" => pw == 1 ? new Link(LinkKind.Identity) : pw == 0 ? new Link(LinkKind.Log) : new Link(LinkKind.Power, pw),
            "" => dist switch
            {
                Dist.Binomial => new Link(LinkKind.Logit),
                Dist.Poisson or Dist.NegBin => new Link(LinkKind.Log),
                Dist.Gamma => new Link(LinkKind.Power, -1),
                Dist.IGauss => new Link(LinkKind.Power, -2),
                _ => new Link(LinkKind.Identity),
            },
            _ => throw new SyntaxException($"GENLIN: LINK={w} is not supported in this version."),
        };
    }

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        const string proc = "GENLIN";
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        int pos = 0;
        var depList = VarList.Resolve(ds, spec, ref pos);
        if (depList.Count != 1) throw new SyntaxException($"{proc}: specify one dependent variable.");
        var dep = depList[0];
        bool refFirst = false, descending = false;
        if (pos < spec.Count && spec[pos].IsPunct("("))
        {
            var opts = new List<Token>();
            pos++;
            while (pos < spec.Count && !spec[pos].IsPunct(")")) opts.Add(spec[pos++]);
            pos++;
            refFirst = AdvancedRegression.ValueOf(opts, "REFERENCE").Any(t => t.Is("FIRST"));
            descending = AdvancedRegression.ValueOf(opts, "ORDER").Any(t => t.Is("DESCENDING"));
        }
        Variable? trialsVar = null;
        double trialsConst = double.NaN;
        var factors = new List<Variable>();
        var covs = new List<Variable>();
        while (pos < spec.Count)
        {
            if (spec[pos].Is("OF"))
            {
                pos++;
                if (spec[pos].Kind == TokenKind.Number) { trialsConst = spec[pos].Number; pos++; }
                else trialsVar = VarList.Resolve(ds, spec, ref pos).Single();
            }
            else if (spec[pos].Is("BY")) { pos++; factors.AddRange(VarList.Resolve(ds, spec, ref pos)); }
            else if (spec[pos].Is("WITH")) { pos++; covs.AddRange(VarList.Resolve(ds, spec, ref pos)); }
            else throw new SyntaxException($"{proc}: unexpected \"{spec[pos].Text}\" in the variable specification.");
        }
        RequireNumeric(covs, proc);

        var model = c.Sub("MODEL")?.Tokens ?? [];
        if (model.Any(t => t.IsPunct("*") || t.Is("BY") || t.Is("WITHIN"))) throw new SyntaxException($"{proc}: only main-effects models are supported in this version.");
        if (c.HasSub("REPEATED")) throw new SyntaxException($"{proc}: /REPEATED (generalized estimating equations) is not supported in this version.");
        if (c.HasSub("EMMEANS")) p.Warn($"{proc}: /EMMEANS is not supported yet; estimated marginal means are not shown.");
        var effectVars = new List<Variable>();
        for (int i = 0; i < model.Count; i++)
        {
            if (i + 1 < model.Count && model[i].Kind == TokenKind.Identifier && model[i + 1].IsPunct("=")) break;
            if (model[i].Kind == TokenKind.Identifier && ds.Find(model[i].Text) is { } v)
            {
                if (!factors.Contains(v) && !covs.Contains(v)) throw new SyntaxException($"{proc}: model effect {v.Name} is not a factor or covariate.");
                effectVars.Add(v);
            }
        }
        bool intercept = !AdvancedRegression.ValueOf(model, "INTERCEPT").Any(t => t.Is("NO"));
        var distTok = AdvancedRegression.ValueOf(model, "DISTRIBUTION");
        string distName = distTok.FirstOrDefault(t => t.Kind == TokenKind.Identifier).Text?.ToUpperInvariant() ?? "NORMAL";
        var dist = distName switch
        {
            "NORMAL" => Dist.Normal,
            "BINOMIAL" => Dist.Binomial,
            "POISSON" => Dist.Poisson,
            "GAMMA" => Dist.Gamma,
            "IGAUSS" => Dist.IGauss,
            "NEGBIN" => Dist.NegBin,
            _ => throw new SyntaxException($"GENLIN: DISTRIBUTION={distName} is not supported in this version."),
        };
        bool nbMle = dist == Dist.NegBin && distTok.Any(t => t.Is("MLE"));
        double nbK = dist == Dist.NegBin ? AdvancedRegression.Numbers(distTok).FirstOrDefault(1) : 1;
        var fam = new Family(dist, nbK);
        var link = ParseLink(AdvancedRegression.ValueOf(model, "LINK"), dist);
        Variable? offsetVar = AdvancedRegression.ValueOf(model, "OFFSET").FirstOrDefault(t => t.Kind == TokenKind.Identifier) is { Text: { } on } ? ds.Find(on) : null;
        double offsetConst = offsetVar == null ? AdvancedRegression.Numbers(AdvancedRegression.ValueOf(model, "OFFSET")).FirstOrDefault(0) : 0;
        if (AdvancedRegression.ValueOf(model, "SCALEWEIGHT").Count > 0) throw new SyntaxException($"{proc}: SCALEWEIGHT is not supported in this version.");

        var crit = c.Sub("CRITERIA")?.Tokens ?? [];
        var scaleTok = AdvancedRegression.ValueOf(crit, "SCALE");
        var scaleMethod = scaleTok.Any(t => t.Is("DEVIANCE")) ? ScaleMethod.Deviance : scaleTok.Any(t => t.Is("PEARSON")) ? ScaleMethod.Pearson
            : AdvancedRegression.Numbers(scaleTok).Count > 0 ? ScaleMethod.Fixed : ScaleMethod.Mle;
        double fixedScale = AdvancedRegression.Numbers(scaleTok).FirstOrDefault(1);
        if (scaleMethod == ScaleMethod.Mle && fam.FixedScale) { scaleMethod = ScaleMethod.Fixed; fixedScale = 1; }
        double level = AdvancedRegression.Numbers(AdvancedRegression.ValueOf(crit, "CILEVEL")).FirstOrDefault(95);
        bool robust = AdvancedRegression.ValueOf(crit, "COVB").Any(t => t.Is("ROBUST"));
        bool lrTests = AdvancedRegression.ValueOf(crit, "ANALYSISTYPE").Any(t => t.Is("LR"));
        int maxIter = (int)AdvancedRegression.Numbers(AdvancedRegression.ValueOf(crit, "MAXITERATIONS")).FirstOrDefault(100);

        var print = c.Sub("PRINT");
        bool Pr(string k) => print == null ? k is "CPS" or "DESCRIPTIVES" or "MODELINFO" or "FIT" or "SUMMARY" or "SOLUTION" : print.Has(k);
        var save = c.Sub("SAVE");

        ForEachGroup(s, p, g =>
        {
            var need = new List<Variable> { dep };
            need.AddRange(factors); need.AddRange(covs);
            if (trialsVar != null) need.Add(trialsVar);
            if (offsetVar != null) need.Add(offsetVar);
            var rows = Listwise(s, g.Rows, need).Where(r => s.Weight(r) > 0).ToList();
            int excluded = g.Rows.Count - rows.Count;
            if (rows.Count == 0) { p.Warn($"{proc}: there are no valid cases."); return; }

            // Response: binomial uses events / trials or a binary dependent variable.
            bool eventsTrials = dist == Dist.Binomial && (trialsVar != null || !double.IsNaN(trialsConst));
            var trials = rows.Select(r => eventsTrials ? (trialsVar != null ? Num(s, trialsVar, r) : trialsConst) : 1.0).ToArray();
            double[] y;
            string? responseNote = null;
            if (dist == Dist.Binomial && !eventsTrials)
            {
                var cats = Categories(s, dep, rows);
                if (cats.Count != 2) throw new SyntaxException($"{proc}: a binomial dependent variable needs exactly two values (found {cats.Count}); use events OF trials otherwise.");
                if (descending) cats.Reverse();
                var reference = refFirst ? cats[0] : cats[1];
                var response = refFirst ? cats[1] : cats[0];
                string Lab(Category cat) => cat.Str?.TrimEnd() ?? Session.FormatValue(dep, cat.Num);
                y = rows.Select(r => Key(s, dep, r).Equals(KeyOf(response)) ? 1.0 : 0.0).ToArray();
                responseNote = $"The procedure models {Lab(response)} as the response, treating {Lab(reference)} as the reference category.";
            }
            else
            {
                RequireNumeric([dep], proc);
                y = rows.Select((r, i) => eventsTrials ? Num(s, dep, r) / trials[i] : Num(s, dep, r)).ToArray();
                if (eventsTrials && rows.Select((r, i) => (r, i)).Any(t => trials[t.i] <= 0 || y[t.i] < 0 || y[t.i] > 1))
                    throw new SyntaxException($"{proc}: events must be between 0 and the number of trials, and trials must be positive.");
                if (dist is Dist.Poisson or Dist.NegBin && y.Any(v => v < 0)) throw new SyntaxException($"{proc}: the dependent variable must be nonnegative for the {fam.Name} distribution.");
                if (dist is Dist.Gamma or Dist.IGauss && y.Any(v => v <= 0)) throw new SyntaxException($"{proc}: the dependent variable must be positive for the {fam.Name} distribution.");
            }
            var m = rows.Select((r, i) => s.Weight(r) * trials[i]).ToArray();
            var offset = rows.Select(r => offsetVar != null ? Num(s, offsetVar, r) : offsetConst).ToArray();

            var effects = effectVars.Select(v => new AdvancedRegression.Effect(v, factors.Contains(v) ? Categories(s, v, rows) : null)).ToList();
            foreach (var e in effects) if (e.Cats != null && descending) e.Cats.Reverse();
            var names = new List<string>();
            var redundant = new List<string>();
            var effectCols = new List<(string Name, int Start, int Count)>();
            if (intercept) { names.Add("(Intercept)"); effectCols.Add(("(Intercept)", 0, 1)); }
            foreach (var e in effects)
            {
                int start = names.Count;
                if (e.Cats == null) names.Add(e.Name);
                else for (int k = 0; k < e.Cats.Count - 1; k++) names.Add(AdvancedRegression.ParamName(e, e.Cats[k]));
                effectCols.Add((e.Name, start, names.Count - start));
            }
            var X = rows.Select(r => (intercept ? new[] { 1.0 } : []).Concat(AdvancedRegression.DesignRow(s, effects, r)).ToArray()).ToArray();
            int n = rows.Count, k0 = names.Count;

            Fit fit;
            if (nbMle)
            {
                // Alternate between the regression parameters and the ancillary parameter.
                double kk = 1;
                fit = FitModel(X, y, m, trials, offset, fam, link, scaleMethod, fixedScale, maxIter);
                for (int outer = 0; outer < 50; outer++)
                {
                    var mu0 = fit.Mu;
                    double Neg(double logk) { fam.K = M.Exp(logk); return -Enumerable.Range(0, n).Sum(i => fam.LogLik(y[i], mu0[i], m[i], 1, trials[i])); }
                    double best = GoldenMin(Neg, -15, 8);
                    double newK = M.Exp(best);
                    fam.K = newK;
                    fit = FitModel(X, y, m, trials, offset, fam, link, scaleMethod, fixedScale, maxIter);
                    if (M.Abs(newK - kk) < 1e-9 * M.Max(1, kk)) break;
                    kk = newK;
                }
            }
            else fit = FitModel(X, y, m, trials, offset, fam, link, scaleMethod, fixedScale, maxIter);

            var cov = fit.Cov;
            if (robust && k0 > 0)
            {
                // Sandwich estimator: (X'WX)^-1 (sum s_i s_i') (X'WX)^-1 with the model-based inverse information.
                var meat = Matrix<double>.Build.Dense(k0, k0);
                for (int i = 0; i < n; i++)
                {
                    double d = link.DMu(fit.Eta[i]);
                    double f = (y[i] - fit.Mu[i]) / fam.V(fit.Mu[i]) * d / fit.Phi;
                    var si = Vector<double>.Build.DenseOfArray(X[i]) * (f * m[i] / s.Weight(rows[i]));
                    meat += si.OuterProduct(si) * s.Weight(rows[i]);
                }
                cov = fit.Cov * meat * fit.Cov;
            }

            double N = rows.Sum(s.Weight);
            if (Pr("MODELINFO"))
            {
                var mi = p.Add(new PivotTable("Model Information"));
                mi.Headers("");
                mi.AddRow("Dependent Variable", Cell.Of(dep.DisplayName));
                if (eventsTrials) mi.AddRow("Number of Trials", Cell.Of(trialsVar?.DisplayName ?? trialsConst.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                mi.AddRow("Probability Distribution", Cell.Of(fam.Name));
                mi.AddRow("Link Function", Cell.Of(link.Name));
                if (offsetVar != null) mi.AddRow("Offset Variable", Cell.Of(offsetVar.DisplayName));
                if (responseNote != null) mi.Footnotes.Add(responseNote);
            }
            if (Pr("CPS"))
            {
                var cps = p.Add(new PivotTable("Case Processing Summary"));
                cps.Headers("N", "Percent");
                double tot = N + g.Rows.Where(r => !rows.Contains(r)).Sum(s.Weight);
                cps.AddRow("Included", Cell.Count(N), Pct(N, tot));
                cps.AddRow("Excluded", Cell.Count(tot - N), Pct(tot - N, tot));
                cps.AddRow("Total", Cell.Count(tot), Pct(tot, tot));
            }
            if (Pr("DESCRIPTIVES"))
            {
                var catVars = (dist == Dist.Binomial && !eventsTrials ? new[] { dep } : []).Concat(factors).ToList();
                if (catVars.Count > 0)
                {
                    var ct = p.Add(new PivotTable("Categorical Variable Information") { RowLabelLevels = 3 });
                    ct.Headers("N", "Percent");
                    foreach (var v in catVars)
                    {
                        bool firstRow = true;
                        var cats = Categories(s, v, rows);
                        foreach (var cat in cats)
                        {
                            double cnt = rows.Where(r => Key(s, v, r).Equals(KeyOf(cat))).Sum(s.Weight);
                            string lab = cat.Str?.TrimEnd() ?? (v.ValueLabels.Get(cat.Num) ?? Session.FormatValue(v, cat.Num));
                            ct.AddRow([firstRow ? (v == dep ? "Dependent Variable" : "Factor") : "", firstRow ? v.DisplayName : "", lab], Cell.Count(cnt), Pct(cnt, N)).GroupStart = firstRow;
                            firstRow = false;
                        }
                        ct.AddRow(["", "", "Total"], Cell.Count(N), Pct(N, N));
                    }
                }
                var contVars = (dist == Dist.Binomial && !eventsTrials ? [] : new[] { dep }).Concat(covs).ToList();
                var cv = p.Add(new PivotTable("Continuous Variable Information") { RowLabelLevels = 2 });
                cv.Headers("N", "Minimum", "Maximum", "Mean", "Std. Deviation");
                foreach (var v in contVars)
                {
                    var xs = rows.Select(r => Num(s, v, r)).ToArray();
                    var ws = rows.Select(s.Weight).ToArray();
                    double sw = ws.Sum(), mean = xs.Zip(ws, (a, b) => a * b).Sum() / sw;
                    double sd = sw > 1 ? M.Sqrt(xs.Zip(ws, (a, b) => b * (a - mean) * (a - mean)).Sum() / (sw - 1)) : double.NaN;
                    int dec = Dec(v, 2);
                    cv.AddRow([v == dep ? "Dependent Variable" : "Covariate", v.DisplayName], Cell.Count(sw), Cell.Num(xs.Min(), dec), Cell.Num(xs.Max(), dec), Cell.Num(mean, dec), Cell.Num(sd, dec));
                }
            }

            // Number of estimated parameters for the information criteria.
            int kParams = k0 + (scaleMethod == ScaleMethod.Mle && !fam.FixedScale ? 1 : 0) + (nbMle ? 1 : 0);
            double df = n - k0;
            if (Pr("FIT"))
            {
                var gf = p.Add(new PivotTable("Goodness of Fit"));
                gf.Headers("Value", "df", "Value/df");
                double ll = fit.LogLik;
                gf.AddRow("Deviance", Cell.Num(fit.Deviance, 3), Cell.Count(df), Cell.Num(fit.Deviance / df, 3));
                gf.AddRow("Scaled Deviance", Cell.Num(fit.Deviance / fit.Phi, 3), Cell.Count(df), Cell.Empty);
                gf.AddRow("Pearson Chi-Square", Cell.Num(fit.Pearson, 3), Cell.Count(df), Cell.Num(fit.Pearson / df, 3));
                gf.AddRow("Scaled Pearson Chi-Square", Cell.Num(fit.Pearson / fit.Phi, 3), Cell.Count(df), Cell.Empty);
                gf.AddRow("Log Likelihood(a)", Cell.Num(ll, 3), Cell.Empty, Cell.Empty);
                gf.AddRow("Akaike's Information Criterion (AIC)", Cell.Num(-2 * ll + 2 * kParams, 3), Cell.Empty, Cell.Empty);
                gf.AddRow("Finite Sample Corrected AIC (AICC)", Cell.Num(-2 * ll + 2.0 * kParams * N / (N - kParams - 1), 3), Cell.Empty, Cell.Empty);
                gf.AddRow("Bayesian Information Criterion (BIC)", Cell.Num(-2 * ll + kParams * M.Log(N), 3), Cell.Empty, Cell.Empty);
                gf.AddRow("Consistent AIC (CAIC)", Cell.Num(-2 * ll + kParams * (M.Log(N) + 1), 3), Cell.Empty, Cell.Empty);
                gf.Footnotes.Add("a. The full log likelihood function is displayed and used in computing information criteria.");
                gf.Footnotes.Add("Information criteria are in smaller-is-better form.");
            }

            Fit? Reduced(int skipEffect)
            {
                var keep = Enumerable.Range(0, k0).Where(j => !(j >= effectCols[skipEffect].Start && j < effectCols[skipEffect].Start + effectCols[skipEffect].Count)).ToArray();
                var Xr = X.Select(r => keep.Select(j => r[j]).ToArray()).ToArray();
                try { return FitModel(Xr, y, m, trials, offset, fam, link, scaleMethod == ScaleMethod.Mle ? ScaleMethod.Mle : ScaleMethod.Fixed, fit.Phi, maxIter); }
                catch (SyntaxException) { return null; }
            }

            if (Pr("SUMMARY") && intercept)
            {
                var Xi = X.Select(_ => new[] { 1.0 }).ToArray();
                var nullFit = FitModel(Xi, y, m, trials, offset, fam, link, scaleMethod == ScaleMethod.Mle ? ScaleMethod.Mle : ScaleMethod.Fixed, fit.Phi, maxIter);
                double lr = scaleMethod is ScaleMethod.Mle ? 2 * (fit.LogLik - nullFit.LogLik) : (nullFit.Deviance - fit.Deviance) / fit.Phi;
                int odf = k0 - 1;
                var om = p.Add(new PivotTable("Omnibus Test(a)"));
                om.Headers("Likelihood Ratio Chi-Square", "df", "Sig.");
                om.AddRow("", Cell.Num(lr, 3), Cell.Count(odf), odf > 0 ? Cell.Sig(1 - ChiSquared.CDF(odf, M.Max(lr, 0))) : Cell.Empty);
                om.Footnotes.Add($"Dependent Variable: {dep.DisplayName}. Model: (Intercept){string.Concat(effects.Select(e => ", " + e.Name))}.");
                om.Footnotes.Add("a. Compares the fitted model against the intercept-only model.");

                var te = p.Add(new PivotTable("Tests of Model Effects"));
                te.HeaderRow(new HeaderCell(""), new HeaderCell("Type III", 3));
                te.Headers(lrTests ? "Likelihood Ratio Chi-Square" : "Wald Chi-Square", "df", "Sig.");
                for (int ei = 0; ei < effectCols.Count; ei++)
                {
                    var (name, start, count) = effectCols[ei];
                    double stat;
                    if (lrTests && name != "(Intercept)")
                    {
                        if (Reduced(ei) is not { } red) continue;
                        stat = scaleMethod is ScaleMethod.Mle ? 2 * (fit.LogLik - red.LogLik) : (red.Deviance - fit.Deviance) / fit.Phi;
                    }
                    else
                    {
                        var b = Vector<double>.Build.DenseOfEnumerable(Enumerable.Range(start, count).Select(j => fit.Beta[j]));
                        var V = cov.SubMatrix(start, count, start, count);
                        stat = b.DotProduct(V.Inverse() * b);
                    }
                    te.AddRow(name, Cell.Num(stat, 3), Cell.Count(count), Cell.Sig(1 - ChiSquared.CDF(count, M.Max(stat, 0))));
                }
                te.Footnotes.Add($"Dependent Variable: {dep.DisplayName}.");
            }

            if (Pr("SOLUTION"))
            {
                bool exp = print?.Has("EXPONENTIATED") == true;
                double z = Normal.InvCDF(0, 1, 1 - (1 - level / 100) / 2);
                var pe = p.Add(new PivotTable("Parameter Estimates"));
                var hdr = new List<HeaderCell> { new(""), new(""), new($"{level:0.#}% Wald Confidence Interval", 2), new("Hypothesis Test", 3) };
                var leaf = new List<string> { "B", "Std. Error", "Lower", "Upper", "Wald Chi-Square", "df", "Sig." };
                if (exp) { hdr.Add(new HeaderCell("")); hdr.Add(new HeaderCell($"{level:0.#}% Wald Confidence Interval for Exp(B)", 2)); leaf.AddRange(["Exp(B)", "Lower", "Upper"]); }
                pe.HeaderRow(hdr.ToArray());
                pe.Headers(leaf.ToArray());
                int idx = 0;
                void ParamRow(string name, double b, double se)
                {
                    var cells = new List<Cell> { Cell.Num(b, 3), Cell.Num(se, 3), Cell.Num(b - z * se, 3), Cell.Num(b + z * se, 3),
                        Cell.Num(b * b / (se * se), 3), Cell.Count(1), Cell.Sig(1 - ChiSquared.CDF(1, b * b / (se * se))) };
                    if (exp) cells.AddRange([Cell.Num(M.Exp(b), 3), Cell.Num(M.Exp(b - z * se), 3), Cell.Num(M.Exp(b + z * se), 3)]);
                    pe.AddRow(name, cells.ToArray());
                }
                void Redundant(string name)
                {
                    var cells = new List<Cell> { Cell.Num(0, 0).WithMarker("a"), Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty };
                    if (exp) cells.AddRange([Cell.Num(1, 0), Cell.Empty, Cell.Empty]);
                    pe.AddRow(name, cells.ToArray());
                }
                if (intercept) { ParamRow("(Intercept)", fit.Beta[0], M.Sqrt(cov[0, 0])); idx = 1; }
                bool anyRedundant = false;
                foreach (var e in effects)
                {
                    if (e.Cats == null) { ParamRow(e.Name, fit.Beta[idx], M.Sqrt(cov[idx, idx])); idx++; continue; }
                    for (int k = 0; k < e.Cats.Count - 1; k++) { ParamRow(AdvancedRegression.ParamName(e, e.Cats[k]), fit.Beta[idx], M.Sqrt(cov[idx, idx])); idx++; }
                    Redundant(AdvancedRegression.ParamName(e, e.Cats[^1]));
                    anyRedundant = true;
                }
                // Scale and ancillary parameters.
                var scaleCells = new List<Cell> { Cell.Num(fit.Phi, 3) };
                double scaleSe = double.NaN;
                if (scaleMethod == ScaleMethod.Mle && !fam.FixedScale)
                {
                    if (dist is Dist.Normal or Dist.IGauss) scaleSe = fit.Phi * M.Sqrt(2 / N);
                    else
                    {
                        double nu = 1 / fit.Phi;
                        scaleSe = fit.Phi * fit.Phi / M.Sqrt(N * (SpecialFunctions.DiGamma(nu + 1e-6) - SpecialFunctions.DiGamma(nu - 1e-6)) / 2e-6 - N / nu);
                    }
                }
                scaleCells.Add(double.IsNaN(scaleSe) ? Cell.Empty : Cell.Num(scaleSe, 3));
                while (scaleCells.Count < leaf.Count) scaleCells.Add(Cell.Empty);
                pe.AddRow("(Scale)", scaleCells.ToArray());
                if (dist == Dist.NegBin)
                {
                    var nb = new List<Cell> { Cell.Num(fam.K, 3) };
                    while (nb.Count < leaf.Count) nb.Add(Cell.Empty);
                    pe.AddRow("(Negative binomial)", nb.ToArray());
                }
                pe.Footnotes.Add($"Dependent Variable: {dep.DisplayName}. Model: {string.Join(", ", (intercept ? new[] { "(Intercept)" } : []).Concat(effects.Select(e => e.Name)))}.");
                if (anyRedundant) pe.Footnotes.Add("a. Set to zero because this parameter is redundant.");
                if (scaleMethod == ScaleMethod.Fixed && !fam.FixedScale || fam.FixedScale && scaleMethod == ScaleMethod.Fixed && fixedScale == 1) pe.Footnotes.Add("Fixed at the displayed value.");
                else if (scaleMethod is ScaleMethod.Deviance or ScaleMethod.Pearson) pe.Footnotes.Add($"Computed based on the {(scaleMethod == ScaleMethod.Deviance ? "deviance" : "Pearson chi-square")}.");
                else pe.Footnotes.Add("Maximum likelihood estimate.");
                if (robust) pe.Footnotes.Add("Robust covariance matrix.");
                if (!fit.Converged) p.Warn($"{proc}: the estimation did not converge in {maxIter} iterations; the results may not be valid.");
            }

            if (print?.Has("COVB") == true || print?.Has("CORB") == true)
            {
                foreach (bool corr in new[] { false, true })
                {
                    if (!print.Has(corr ? "CORB" : "COVB")) continue;
                    var t = p.Add(new PivotTable(corr ? "Correlations of Parameter Estimates" : "Covariances of Parameter Estimates"));
                    t.Headers(names.ToArray());
                    for (int i = 0; i < k0; i++)
                        t.AddRow(names[i], Enumerable.Range(0, k0).Select(j => Cell.Num(corr ? cov[i, j] / M.Sqrt(cov[i, i] * cov[j, j]) : cov[i, j], 3)).ToArray());
                }
            }

            if (save != null)
            {
                var cols = new List<(string, string, double[], int)>();
                double[] Col(Func<int, double> f)
                {
                    var col = Enumerable.Repeat(double.NaN, ds.CaseCount).ToArray();
                    for (int i = 0; i < n; i++) col[rows[i]] = f(i);
                    return col;
                }
                string Name(string stem)
                {
                    if (ds.Find(stem) == null && cols.All(x => x.Item1 != stem)) return stem;
                    for (int k = 1; ; k++) if (ds.Find($"{stem}_{k}") == null && cols.All(x => x.Item1 != $"{stem}_{k}")) return $"{stem}_{k}";
                }
                double Scale(int i) => eventsTrials ? trials[i] : 1;
                if (save.Has("MEANPRED")) cols.Add((Name("MeanPredicted"), "Predicted Value of Mean of Response", Col(i => fit.Mu[i] * Scale(i)), 4));
                if (save.Has("XBPRED")) cols.Add((Name("XBPredicted"), "Predicted Value of Linear Predictor", Col(i => fit.Eta[i]), 4));
                if (save.Has("RESID")) cols.Add((Name("Residual"), "Raw Residual", Col(i => (y[i] - fit.Mu[i]) * Scale(i)), 4));
                if (save.Has("PEARSONRESID"))
                    cols.Add((Name("PearsonResidual"), "Pearson Residual", Col(i => (y[i] - fit.Mu[i]) * M.Sqrt(m[i] / s.Weight(rows[i]) / fam.V(fit.Mu[i]) / fit.Phi)), 4));
                if (save.Has("DEVIANCERESID"))
                    cols.Add((Name("DevianceResidual"), "Deviance Residual", Col(i => M.Sign(y[i] - fit.Mu[i]) * M.Sqrt(M.Max(0, m[i] / s.Weight(rows[i]) * fam.UnitDeviance(y[i], fit.Mu[i]) / fit.Phi))), 4));
                if (cols.Count > 0) ClassifyProcedures.SaveColumns(s, proc, cols);
            }
        });
    }

    private static double GoldenMin(Func<double, double> f, double a, double b)
    {
        double gr = (M.Sqrt(5) - 1) / 2, c = b - gr * (b - a), d = a + gr * (b - a);
        double fc = f(c), fd = f(d);
        for (int i = 0; i < 200 && b - a > 1e-10; i++)
        {
            if (fc < fd) { b = d; d = c; fd = fc; c = b - gr * (b - a); fc = f(c); }
            else { a = c; c = d; fc = fd; d = a + gr * (b - a); fd = f(d); }
        }
        return (a + b) / 2;
    }
}
