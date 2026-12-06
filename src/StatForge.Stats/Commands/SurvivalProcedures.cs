using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>COXREG (Cox proportional hazards regression, Breslow ties) and SURVIVAL (actuarial life tables).</summary>
public static class SurvivalProcedures
{
    public static void RegisterAll()
    {
        Session.Register("COXREG", "Cox Regression", Coxreg);
        Session.Register("SURVIVAL", "Survival", Survival);
    }

    private static (Variable Var, Func<double, bool> IsEvent) ParseStatus(Session s, Command c, string proc)
    {
        var sub = c.Sub("STATUS") ?? throw new SyntaxException($"{proc}: /STATUS=variable(event values) is required.");
        var v = s.Dataset.Find(sub.Tokens.FirstOrDefault().Text ?? "") ?? throw new SyntaxException($"{proc}: the status variable does not exist.");
        var spec = sub.Args(v.Name) ?? throw new SyntaxException($"{proc}: give the event value(s) in parentheses, e.g. /STATUS={v.Name}(1).");
        return (v, CurveProcedures.EventTest(spec));
    }

    // ---- COXREG -------------------------------------------------------------------------------

    internal sealed record CoxCase(double Time, bool Event, double W, double[] X, int Stratum);

    /// <summary>Breslow partial log-likelihood with its gradient and information.</summary>
    internal static (double LL, double[] G, Matrix<double> H) CoxObjective(List<CoxCase> data, double[] b)
    {
        int p = b.Length;
        double ll = 0;
        var g = new double[p];
        var H = Matrix<double>.Build.Dense(p, p);
        foreach (var stratum in data.GroupBy(d => d.Stratum))
        {
            var cases = stratum.OrderByDescending(d => d.Time).ToList();
            double s0 = 0;
            var s1 = new double[p];
            var s2 = new double[p, p];
            int i = 0;
            while (i < cases.Count)
            {
                double t = cases[i].Time;
                int j = i;
                double d = 0;
                var xe = new double[p];
                for (; j < cases.Count && cases[j].Time == t; j++)
                {
                    var c = cases[j];
                    double eta = 0;
                    for (int k = 0; k < p; k++) eta += b[k] * c.X[k];
                    double r = c.W * M.Exp(eta);
                    s0 += r;
                    for (int k = 0; k < p; k++)
                    {
                        s1[k] += r * c.X[k];
                        for (int l = 0; l < p; l++) s2[k, l] += r * c.X[k] * c.X[l];
                    }
                    if (c.Event)
                    {
                        d += c.W;
                        ll += c.W * eta;
                        for (int k = 0; k < p; k++) xe[k] += c.W * c.X[k];
                    }
                }
                if (d > 0)
                {
                    ll -= d * M.Log(s0);
                    for (int k = 0; k < p; k++)
                    {
                        g[k] += xe[k] - d * s1[k] / s0;
                        for (int l = 0; l < p; l++) H[k, l] -= d * (s2[k, l] / s0 - s1[k] * s1[l] / (s0 * s0));
                    }
                }
                i = j;
            }
        }
        return (ll, g, H);
    }

    /// <summary>Breslow baseline cumulative hazard (at covariates = 0) per stratum: event times and H0.</summary>
    internal static Dictionary<int, (List<double> T, List<double> H)> BaselineHazard(List<CoxCase> data, double[] b)
    {
        var result = new Dictionary<int, (List<double>, List<double>)>();
        foreach (var stratum in data.GroupBy(d => d.Stratum))
        {
            var times = stratum.Where(c => c.Event).Select(c => c.Time).Distinct().OrderBy(t => t).ToList();
            var T = new List<double>();
            var Hs = new List<double>();
            double h = 0;
            foreach (double t in times)
            {
                double d = stratum.Where(c => c.Event && c.Time == t).Sum(c => c.W);
                double s0 = stratum.Where(c => c.Time >= t).Sum(c => c.W * M.Exp(b.Select((v, k) => v * c.X[k]).Sum()));
                h += d / s0;
                T.Add(t);
                Hs.Add(h);
            }
            result[stratum.Key] = (T, Hs);
        }
        return result;
    }

    private static void Coxreg(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var main = c.VariablesSpec();
        int pos = 0;
        var timeList = VarList.Resolve(ds, main, ref pos);
        if (timeList.Count != 1) throw new SyntaxException("COXREG: specify one survival time variable.");
        var time = timeList[0];
        var covs = new List<Variable>();
        if (pos < main.Count && main[pos].Is("WITH")) { pos++; covs.AddRange(VarList.Resolve(ds, main, ref pos)); }
        foreach (var m in c.Subs("METHOD"))
        {
            if (m.Tokens.Count > 0 && m.Tokens[0].Kind == TokenKind.Identifier && !m.Tokens[0].Is("ENTER") && ds.Find(m.Tokens[0].Text) == null)
                throw new SyntaxException("COXREG: only /METHOD=ENTER is supported in this version.");
            var toks = m.Tokens.SkipWhile(t => t.Is("ENTER")).ToList();
            covs.AddRange(VarList.Resolve(ds, toks).Where(v => !covs.Contains(v)));
        }
        if (covs.Count == 0) throw new SyntaxException("COXREG: no covariates are specified.");
        var (statusVar, isEvent) = ParseStatus(s, c, "COXREG");
        Variable? strata = c.Sub("STRATA") is { } st ? VarList.Resolve(ds, st.Tokens).FirstOrDefault() : null;
        var categorical = c.Sub("CATEGORICAL") is { } cs ? VarList.Resolve(ds, cs.Tokens) : [];
        var firstRef = new HashSet<Variable>();
        foreach (var con in c.Subs("CONTRAST"))
        {
            var vs = con.Tokens.TakeWhile(t => !t.IsPunct("=")).Where(t => t.Kind == TokenKind.Identifier).Select(t => ds.Find(t.Text)).OfType<Variable>().ToList();
            var after = con.Tokens.SkipWhile(t => !t.IsPunct("=")).ToList();
            if (after.Any(t => t.Kind == TokenKind.Identifier && !t.Is("INDICATOR")))
                throw new SyntaxException("COXREG: only INDICATOR contrasts are supported in this version.");
            if (after.Any(t => t.Kind == TokenKind.Number && t.Number == 1)) foreach (var v in vs) { firstRef.Add(v); if (!categorical.Contains(v)) categorical.Add(v); }
        }
        RequireNumeric(covs.Where(v => !categorical.Contains(v)).Append(time), "COXREG");
        var print = c.Sub("PRINT");
        double ci = print?.NumberArg("CI") ?? double.NaN;
        bool baseline = print?.Has("BASELINE") == true;
        int maxIter = (int)(c.Sub("CRITERIA")?.NumberArg("ITERATE") ?? 20);
        var plot = c.Sub("PLOT");
        var save = c.Sub("SAVE");
        var savedCols = new Dictionary<string, double[]>();

        ForEachGroup(s, p, g =>
        {
            var need = covs.Append(time).Append(statusVar).Concat(strata != null ? [strata] : []).ToList();
            var complete = Listwise(s, g.Rows, need);
            var negative = complete.Where(r => Num(s, time, r) < 0).ToList();
            var rows = complete.Except(negative).ToList();
            var effects = covs.Select(v =>
            {
                if (!categorical.Contains(v)) return new AdvancedRegression.Effect(v, null);
                var cats = Categories(s, v, rows);
                if (firstRef.Contains(v) && cats.Count > 1) { var f = cats[0]; cats.RemoveAt(0); cats.Add(f); }
                return new AdvancedRegression.Effect(v, cats);
            }).ToList();
            var strataCats = strata != null ? Categories(s, strata, rows) : null;
            var data = rows.Select(r => new CoxCase(Num(s, time, r), isEvent(Num(s, statusVar, r)), s.Weight(r),
                AdvancedRegression.DesignRow(s, effects, r), strataCats == null ? 0 : strataCats.FindIndex(k => KeyOf(k).Equals(Key(s, strata!, r))))).ToList();
            // Censored cases before the earliest event of their stratum carry no information.
            var earliest = data.Where(d => d.Event).GroupBy(d => d.Stratum).ToDictionary(x => x.Key, x => x.Min(d => d.Time));
            var early = data.Where(d => !d.Event && (!earliest.TryGetValue(d.Stratum, out var e) || d.Time < e)).ToList();
            var used = data.Except(early).ToList();

            double total = SumW(s, g.Rows), nEvent = used.Where(d => d.Event).Sum(d => d.W), nCens = used.Where(d => !d.Event).Sum(d => d.W);
            double missing = total - complete.Sum(s.Weight), neg = negative.Sum(s.Weight), earlyW = early.Sum(d => d.W);
            var cps = p.Add(new PivotTable("Case Processing Summary") { RowLabelLevels = 2 });
            cps.Headers("N", "Percent");
            cps.AddRow(["Cases available in analysis", "Event(a)"], Cell.Count(nEvent), Cell.Pct(100 * nEvent / total)).GroupStart = true;
            cps.AddRow(["", "Censored"], Cell.Count(nCens), Cell.Pct(100 * nCens / total));
            cps.AddRow(["", "Total"], Cell.Count(nEvent + nCens), Cell.Pct(100 * (nEvent + nCens) / total));
            cps.AddRow(["Cases dropped", "Cases with missing values"], Cell.Count(missing), Cell.Pct(100 * missing / total)).GroupStart = true;
            cps.AddRow(["", "Cases with negative time"], Cell.Count(neg), Cell.Pct(100 * neg / total));
            cps.AddRow(["", "Censored cases before the earliest event in a stratum"], Cell.Count(earlyW), Cell.Pct(100 * earlyW / total));
            cps.AddRow(["", "Total"], Cell.Count(missing + neg + earlyW), Cell.Pct(100 * (missing + neg + earlyW) / total));
            cps.AddRow(["Total", ""], Cell.Count(total), Cell.Pct(100)).GroupStart = true;
            cps.Footnotes.Add($"a. Dependent Variable: {time.DisplayName}");
            if (nEvent == 0) { p.Warn("COXREG: there are no events in the analysis."); return; }

            if (strataCats != null)
            {
                var sst = p.Add(new PivotTable("Stratum Status(a)"));
                sst.CornerLabels.Add("Stratum");
                sst.Headers("Strata Label", "Event", "Censored", "Censored Percent");
                for (int k = 0; k < strataCats.Count; k++)
                {
                    double ev = used.Where(d => d.Stratum == k && d.Event).Sum(d => d.W), ce = used.Where(d => d.Stratum == k && !d.Event).Sum(d => d.W);
                    sst.AddRow(Session.FormatValue(strata!, strataCats[k].Num), Cell.Of(strataCats[k].Label), Cell.Count(ev), Cell.Count(ce), Cell.Pct(100 * ce / (ev + ce)));
                }
                sst.AddRow("Total", Cell.Empty, Cell.Count(nEvent), Cell.Count(nCens), Cell.Pct(100 * nCens / (nEvent + nCens))).GroupStart = true;
                sst.Footnotes.Add($"a. The strata variable is : {strata!.DisplayName}");
            }

            if (effects.Any(e => e.Cats != null))
            {
                var cc = p.Add(new PivotTable("Categorical Variable Codings(a)") { RowLabelLevels = 2 });
                int maxCols = effects.Where(e => e.Cats != null).Max(e => e.Columns);
                cc.Headers(new[] { "Frequency" }.Concat(Enumerable.Range(1, maxCols).Select(i => $"({i})")).ToArray());
                foreach (var e in effects.Where(e => e.Cats != null))
                {
                    var ordered = e.Cats!.OrderBy(k => k).ToList();
                    bool first = true;
                    foreach (var cat in ordered)
                    {
                        int idx = e.Cats!.IndexOf(cat);
                        double freq = rows.Where(r => Key(s, e.Var, r).Equals(KeyOf(cat))).Sum(s.Weight);
                        var cells = new List<Cell> { Cell.Count(freq) };
                        for (int k = 0; k < maxCols; k++) cells.Add(k < e.Columns ? Cell.Count(idx == k ? 1 : 0) : Cell.Empty);
                        cc.AddRow([first ? e.Name + "(b)" : "", $"{(cat.Str != null ? cat.Str.TrimEnd() : Session.FormatValue(e.Var, cat.Num))}={cat.Label}"], cells.ToArray()).GroupStart = first;
                        first = false;
                    }
                }
                cc.Footnotes.Add("a. Category variable: " + string.Join(", ", effects.Where(e => e.Cats != null).Select(e => e.Name)));
                cc.Footnotes.Add("b. Indicator Parameter Coding");
            }

            int np = used[0].X.Length;
            var zero = new double[np];
            var (ll0, g0, h0) = CoxObjective(used, zero);
            p.Add(new OutputTitle("Block 0: Beginning Block"));
            var o0 = p.Add(new PivotTable("Omnibus Tests of Model Coefficients"));
            o0.Headers("-2 Log Likelihood");
            o0.AddRow("", Cell.Num(-2 * ll0, 3));

            var fit = Newton.Maximize(b => { var (l, gr, hh) = CoxObjective(used, b); return (l, gr, hh); }, zero, maxIter)
                ?? throw new SyntaxException("COXREG: the model could not be estimated (singular information matrix).");
            double score;
            try
            {
                var gv = Vector<double>.Build.DenseOfArray(g0);
                score = gv * ((-h0).Inverse() * gv);
            }
            catch (Exception) { score = double.NaN; }
            p.Add(new OutputTitle("Block 1: Method = Enter"));
            var om = p.Add(new PivotTable("Omnibus Tests of Model Coefficients(a)"));
            om.HeaderRow(new HeaderCell(""), new HeaderCell("Overall (score)", 3), new HeaderCell("Change From Previous Step", 3), new HeaderCell("Change From Previous Block", 3));
            om.Headers("-2 Log Likelihood", "Chi-square", "df", "Sig.", "Chi-square", "df", "Sig.", "Chi-square", "df", "Sig.");
            double chg = 2 * (fit.LogLik - ll0);
            Cell Sg(double x) => Cell.Sig(1 - ChiSquared.CDF(np, x));
            om.AddRow("", Cell.Num(-2 * fit.LogLik, 3), Cell.Num(score, 3), Cell.Count(np), Sg(score), Cell.Num(chg, 3), Cell.Count(np), Sg(chg), Cell.Num(chg, 3), Cell.Count(np), Sg(chg));
            om.Footnotes.Add("a. Beginning Block Number 1. Method = Enter");
            if (!fit.Converged) p.Warn("COXREG: the maximum number of iterations was reached before convergence.");

            var vin = p.Add(new PivotTable("Variables in the Equation"));
            var leaf = new List<string> { "B", "SE", "Wald", "df", "Sig.", "Exp(B)" };
            double z = double.IsNaN(ci) ? 0 : Normal.InvCDF(0, 1, 1 - (1 - ci / 100) / 2);
            if (!double.IsNaN(ci))
            {
                vin.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"{ci:0.0}% CI for Exp(B)", 2));
                leaf.AddRange(["Lower", "Upper"]);
            }
            vin.Headers(leaf.ToArray());
            Cell[] Coef(int j)
            {
                double b = fit.B[j], se = fit.Se(j), w = b * b / (se * se);
                var cells = new List<Cell> { Cell.Num(b, 3), Cell.Num(se, 3), Cell.Num(w, 3), Cell.Count(1), Cell.Sig(1 - ChiSquared.CDF(1, w)), Cell.Num(M.Exp(b), 3) };
                if (!double.IsNaN(ci)) cells.AddRange([Cell.Num(M.Exp(b - z * se), 3), Cell.Num(M.Exp(b + z * se), 3)]);
                return cells.ToArray();
            }
            int col = 0;
            foreach (var e in effects)
            {
                if (e.Cats == null) { vin.AddRow(e.Name, Coef(col++)); continue; }
                var idx = Enumerable.Range(col, e.Columns).ToArray();
                var bv = Vector<double>.Build.DenseOfEnumerable(idx.Select(i => fit.B[i]));
                var V = Matrix<double>.Build.Dense(idx.Length, idx.Length, (a, bb) => fit.Cov[idx[a], idx[bb]]);
                double wald = bv * (V.Inverse() * bv);
                var cells = new List<Cell> { Cell.Empty, Cell.Empty, Cell.Num(wald, 3), Cell.Count(e.Columns), Cell.Sig(1 - ChiSquared.CDF(e.Columns, wald)), Cell.Empty };
                if (!double.IsNaN(ci)) cells.AddRange([Cell.Empty, Cell.Empty]);
                vin.AddRow(e.Name, cells.ToArray());
                for (int k = 0; k < e.Columns; k++) vin.AddRow($"{e.Name}({k + 1})", Coef(col++));
            }

            double wsum = used.Sum(d => d.W);
            var means = Enumerable.Range(0, np).Select(k => used.Sum(d => d.W * d.X[k]) / wsum).ToArray();
            var names = effects.SelectMany(e => e.Cats == null ? [e.Name] : Enumerable.Range(1, e.Columns).Select(k => $"{e.Name}({k})")).ToList();
            var cm = p.Add(new PivotTable("Covariate Means"));
            cm.Headers("Mean");
            for (int k = 0; k < np; k++) cm.AddRow(names[k], Cell.Num(means[k], 3));

            var bh = BaselineHazard(used, fit.B);
            double xbMean = means.Select((m, k) => m * fit.B[k]).Sum();
            if (baseline)
            {
                var bt = p.Add(new PivotTable("Survival Table") { RowLabelLevels = strataCats != null ? 2 : 1 });
                bt.HeaderRow(new HeaderCell(""), new HeaderCell("At mean of covariates", 3));
                bt.Headers("Baseline Cum Hazard", "Survival", "SE", "Cum Hazard");
                bt.CornerLabels.Add("Time");
                foreach (var (stratum, (T, Hc)) in bh.OrderBy(kv => kv.Key))
                    for (int i = 0; i < T.Count; i++)
                    {
                        double hm = Hc[i] * M.Exp(xbMean);
                        string[] labels = strataCats != null ? [i == 0 ? strataCats[stratum].Label : "", Cell.FormatNumber(T[i], Dec(time, 2), OutputSettings.Default)] : [Cell.FormatNumber(T[i], Dec(time, 2), OutputSettings.Default)];
                        bt.AddRow(labels, Cell.Num(Hc[i], 3), Cell.Num(M.Exp(-hm), 3), Cell.Empty, Cell.Num(hm, 3));
                    }
            }

            if (plot != null)
            {
                foreach (var kind in new[] { "SURVIVAL", "HAZARD", "LML", "OMS" }.Where(plot.Has))
                {
                    var series = new List<XYSeries>();
                    foreach (var (stratum, (T, Hc)) in bh.OrderBy(kv => kv.Key))
                    {
                        var xs = new List<double> { 0 };
                        var ys = new List<double>();
                        double Val(double h) => kind switch
                        {
                            "SURVIVAL" => M.Exp(-h * M.Exp(xbMean)),
                            "HAZARD" => h * M.Exp(xbMean),
                            "OMS" => 1 - M.Exp(-h * M.Exp(xbMean)),
                            _ => M.Log(h * M.Exp(xbMean)),
                        };
                        ys.Add(kind == "LML" ? double.NaN : Val(0));
                        for (int i = 0; i < T.Count; i++) { xs.Add(T[i]); ys.Add(Val(Hc[i])); }
                        if (kind == "LML") { xs.RemoveAt(0); ys.RemoveAt(0); }
                        series.Add(new XYSeries(strataCats != null ? strataCats[stratum].Label : "Survival", xs, ys, XYStyle.Step));
                    }
                    string title = kind switch { "SURVIVAL" => "Survival Function at mean of covariates", "HAZARD" => "Hazard Function at mean of covariates", "OMS" => "One Minus Survival Function at mean of covariates", _ => "LML Function at mean of covariates" };
                    p.Add(new ChartItem(title, new XYChartSpec(series) { Title = title, XLabel = time.DisplayName, YLabel = kind switch { "SURVIVAL" => "Cum Survival", "HAZARD" => "Cum Hazard", "OMS" => "1 - Cum Survival", _ => "Log minus log" }, HideLegend = strataCats == null }));
                }
            }

            if (save != null)
            {
                int n = s.Dataset.CaseCount;
                double[] Col(string key) { if (!savedCols.TryGetValue(key, out var a)) savedCols[key] = a = Enumerable.Repeat(double.NaN, n).ToArray(); return a; }
                for (int i = 0; i < data.Count; i++)
                {
                    var d = data[i];
                    double xb = d.X.Select((v, k) => v * fit.B[k]).Sum();
                    double H0 = 0;
                    if (bh.TryGetValue(d.Stratum, out var bs)) { int ix = bs.T.FindLastIndex(t => t <= d.Time); if (ix >= 0) H0 = bs.H[ix]; }
                    double Hc = H0 * M.Exp(xb);
                    if (save.Has("SURVIVAL")) Col("SUR")[rows[i]] = M.Exp(-Hc);
                    if (save.Has("HAZARD")) Col("HZA")[rows[i]] = Hc;
                    if (save.Has("LML")) Col("LML")[rows[i]] = M.Log(Hc);
                    if (save.Has("XBETA")) Col("XBE")[rows[i]] = xb - xbMean;
                }
            }
        });
        if (savedCols.Count > 0)
        {
            var labels = new Dictionary<string, string> { ["SUR"] = "Survival Function", ["HZA"] = "Cumulative Hazard Function", ["LML"] = "Log Minus Log Function", ["XBE"] = "X*Beta Linear Combination" };
            ClassifyProcedures.SaveColumns(s, "COXREG", savedCols.Select(kv => (ClassifyProcedures.FreeName(s.Dataset, kv.Key), labels[kv.Key], kv.Value, 5)));
        }
    }

    // ---- SURVIVAL (life tables) -----------------------------------------------------------------

    internal sealed record LifeRow(double Start, double Width, double Entering, double Withdrawn, double Exposed, double Events,
        double Q, double P, double CumP, double SeCumP, double Density, double SeDensity, double Hazard, double SeHazard);

    /// <summary>Interval boundaries from "THRU a BY b [THRU c BY d ...]"; the last interval starts at the final THRU value.</summary>
    internal static List<double> IntervalStarts(IReadOnlyList<Token> spec)
    {
        var nums = AdvancedRegression.Numbers(spec);
        var starts = new List<double> { 0 };
        double cur = 0;
        for (int i = 0; i + 1 < nums.Count; i += 2)
        {
            double to = nums[i], by = nums[i + 1];
            if (by <= 0) throw new SyntaxException("SURVIVAL: the interval width must be positive.");
            while (cur + by <= to + 1e-9) { cur = M.Round(cur + by, 10); starts.Add(cur); }
        }
        if (starts.Count < 2) throw new SyntaxException("SURVIVAL: /INTERVAL=THRU n BY width is required.");
        return starts;
    }

    internal static List<LifeRow> LifeTable(IReadOnlyList<(double T, bool E, double W)> data, List<double> starts)
    {
        var rows = new List<LifeRow>();
        double entering = data.Sum(d => d.W), cumP = 1, varSum = 0;
        for (int i = 0; i < starts.Count; i++)
        {
            double a = starts[i], bnd = i + 1 < starts.Count ? starts[i + 1] : double.PositiveInfinity;
            double h = bnd - a;
            var inI = data.Where(d => d.T >= a && d.T < bnd).ToList();
            double wd = inI.Where(d => !d.E).Sum(d => d.W), ev = inI.Where(d => d.E).Sum(d => d.W);
            double exposed = entering - wd / 2;
            double q = exposed > 0 ? ev / exposed : 0, pp = 1 - q;
            double prevP = cumP;
            cumP *= pp;
            double prevVar = varSum;
            if (exposed > 0 && pp > 0) varSum += q / (exposed * pp);
            double seP = cumP * M.Sqrt(varSum);
            double dens = double.NaN, seDens = double.NaN, haz = double.NaN, seHaz = double.NaN;
            if (double.IsFinite(h))
            {
                dens = prevP * q / h;
                seDens = q > 0 && pp > 0 ? dens * M.Sqrt(prevVar + pp / (exposed * q)) : 0;
                haz = 2 * q / (h * (1 + pp));
                seHaz = ev > 0 ? haz * M.Sqrt((1 - M.Pow(h * haz / 2, 2)) / ev) : 0;
            }
            rows.Add(new LifeRow(a, h, entering, wd, exposed, ev, q, pp, cumP, seP, dens, seDens, haz, seHaz));
            entering -= wd + ev;
            if (entering <= 1e-12 && i + 1 < starts.Count && data.All(d => d.T < bnd)) break;
        }
        return rows;
    }

    /// <summary>Median survival time by linear interpolation within the interval where the cumulative proportion crosses .5.</summary>
    internal static (double Value, bool Censored) LifeMedian(List<LifeRow> rows)
    {
        double prev = 1;
        foreach (var r in rows)
        {
            if (r.CumP <= 0.5)
            {
                if (!double.IsFinite(r.Width)) return (r.Start, false);
                return (r.Start + r.Width * (prev - 0.5) / (prev - r.CumP), false);
            }
            prev = r.CumP;
        }
        return (rows[^1].Start, true);
    }

    /// <summary>Gehan's generalized Wilcoxon test for k groups (Lee-Desu statistic).</summary>
    internal static (double Stat, int Df) GehanWilcoxon(List<List<(double T, bool E, double W)>> groups)
    {
        var all = groups.SelectMany((g, k) => g.Select(d => (d.T, d.E, d.W, G: k))).ToList();
        int n = all.Count;
        var score = new double[n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                if (i == j) continue;
                var a = all[i]; var b = all[j];
                // +1 if i definitely outlives j, -1 if i definitely dies first.
                bool iLonger = b.E && (a.T > b.T || (a.T == b.T && !a.E));
                bool iShorter = a.E && (a.T < b.T || (a.T == b.T && !b.E));
                score[i] += b.W * ((iLonger ? 1 : 0) - (iShorter ? 1 : 0));
            }
        double nw = all.Sum(d => d.W);
        double ss = Enumerable.Range(0, n).Sum(i => all[i].W * score[i] * score[i]);
        double stat = 0;
        for (int k = 0; k < groups.Count; k++)
        {
            double wk = Enumerable.Range(0, n).Where(i => all[i].G == k).Sum(i => all[i].W * score[i]);
            double nk = groups[k].Sum(d => d.W);
            if (nk > 0) stat += wk * wk / nk;
        }
        stat *= (nw - 1) / ss;
        return (stat, groups.Count - 1);
    }

    private static void Survival(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var table = c.Sub("TABLE")?.Tokens ?? (c.Main.Tokens.Count > 0 && c.Main.Tokens[0].Is("TABLE") ? c.Main.Tokens.Skip(c.Main.Tokens.Count > 1 && c.Main.Tokens[1].IsPunct("=") ? 2 : 1).ToList() : c.Main.Tokens);
        int pos = 0;
        var times = VarList.Resolve(ds, table, ref pos);
        if (times.Count == 0) throw new SyntaxException("SURVIVAL: TABLE=survival variable is required.");
        RequireNumeric(times, "SURVIVAL");
        Variable? factor = null;
        double lo = double.NegativeInfinity, hi = double.PositiveInfinity;
        if (pos < table.Count && table[pos].Is("BY"))
        {
            pos++;
            factor = ds.Find(table[pos].Text) ?? throw new SyntaxException($"SURVIVAL: variable {table[pos].Text} does not exist.");
            pos++;
            var range = AdvancedRegression.Numbers(table.Skip(pos).TakeWhile(t => !t.IsPunct(")")).ToList());
            if (range.Count >= 2) { lo = range[0]; hi = range[1]; }
            else throw new SyntaxException($"SURVIVAL: give the value range of the factor, e.g. BY {factor.Name}(1 3).");
        }
        var interval = c.Sub("INTERVAL") ?? throw new SyntaxException("SURVIVAL: /INTERVAL=THRU n BY width is required.");
        var starts = IntervalStarts(interval.Tokens);
        var (statusVar, isEvent) = ParseStatus(s, c, "SURVIVAL");
        bool printTable = c.Sub("PRINT") is not { } pr || pr.Has("TABLE") || !pr.Has("NOTABLE");
        var plots = c.Sub("PLOTS");
        bool compare = c.Sub("COMPARE") != null;

        foreach (var time in times)
        {
            ForEachGroup(s, p, g =>
            {
                var need = new List<Variable> { time, statusVar };
                if (factor != null) need.Add(factor);
                var rows = Listwise(s, g.Rows, need).Where(r => Num(s, time, r) >= 0).ToList();
                var levels = factor == null ? [(Label: "", Rows: rows)]
                    : rows.Where(r => Num(s, factor, r) >= lo && Num(s, factor, r) <= hi && Num(s, factor, r) == M.Floor(Num(s, factor, r)))
                        .GroupBy(r => Num(s, factor, r)).OrderBy(x => x.Key)
                        .Select(x => (Label: Session.FormatValue(factor, x.Key), Rows: x.ToList())).ToList();
                var groupData = levels.Select(l => l.Rows.Select(r => (T: Num(s, time, r), E: isEvent(Num(s, statusVar, r)), W: s.Weight(r))).ToList()).ToList();
                var tables = groupData.Select(d => LifeTable(d, starts)).ToList();
                int dec = Dec(time, 0);

                if (printTable)
                {
                    var lt = p.Add(new PivotTable("Life Table(a)") { RowLabelLevels = factor != null ? 3 : 1 });
                    lt.Headers("Number Entering Interval", "Number Withdrawing during Interval", "Number Exposed to Risk", "Number of Terminal Events",
                        "Proportion Terminating", "Proportion Surviving", "Cumulative Proportion Surviving at End of Interval",
                        "Std. Error of Cumulative Proportion Surviving at End of Interval", "Probability Density", "Std. Error of Probability Density",
                        "Hazard Rate", "Std. Error of Hazard Rate");
                    if (factor != null) lt.CornerLabels.AddRange(["First-order Controls", "", "Interval Start Time"]); else lt.CornerLabels.Add("Interval Start Time");
                    for (int k = 0; k < tables.Count; k++)
                    {
                        bool first = true;
                        foreach (var r in tables[k])
                        {
                            Cell Opt(double v) => double.IsNaN(v) ? Cell.Empty : Cell.Num(v, 3);
                            string st = Cell.FormatNumber(r.Start, dec, OutputSettings.Default);
                            string[] labels = factor != null ? [first ? factor.DisplayName : "", first ? levels[k].Label : "", st] : [st];
                            lt.AddRow(labels, Cell.Num(r.Entering, 0), Cell.Num(r.Withdrawn, 0), Cell.Num(r.Exposed, 1), Cell.Num(r.Events, 0),
                                Cell.Num(r.Q, 2), Cell.Num(r.P, 2), Cell.Num(r.CumP, 2), Cell.Num(r.SeCumP, 2), Opt(r.Density), Opt(r.SeDensity), Opt(r.Hazard), Opt(r.SeHazard)).GroupStart = first;
                            first = false;
                        }
                    }
                    lt.Footnotes.Add($"a. The median survival time is {string.Join("; ", tables.Select((t, k) => (factor != null ? levels[k].Label + ": " : "") + MedianText(t, dec)))}");
                    var med = p.Add(new PivotTable("Median Survival Time") { RowLabelLevels = factor != null ? 2 : 1 });
                    med.Headers("Med Time");
                    if (factor != null) med.CornerLabels.AddRange(["First-order Controls", ""]);
                    for (int k = 0; k < tables.Count; k++)
                    {
                        var (mv, cens) = LifeMedian(tables[k]);
                        var cell = Cell.Num(mv, 2);
                        if (cens) cell = cell.WithMarker("+");
                        med.AddRow(factor != null ? [k == 0 ? factor.DisplayName : "", levels[k].Label] : [time.DisplayName], cell);
                    }
                }

                if (plots != null)
                {
                    var kinds = new[] { "SURVIVAL", "LOGSURV", "HAZARD", "DENSITY", "OMS" }.Where(k => plots.Has(k) || plots.Has("ALL") || !plots.Tokens.Any(t => t.Is("SURVIVAL") || t.Is("LOGSURV") || t.Is("HAZARD") || t.Is("DENSITY") || t.Is("OMS")) && k == "SURVIVAL").ToList();
                    foreach (var kind in kinds)
                    {
                        var series = new List<XYSeries>();
                        for (int k = 0; k < tables.Count; k++)
                        {
                            var t = tables[k];
                            var xs = new List<double>();
                            var ys = new List<double>();
                            if (kind is "SURVIVAL" or "LOGSURV" or "OMS")
                            {
                                xs.Add(0); ys.Add(kind == "SURVIVAL" ? 1 : kind == "OMS" ? 0 : 0);
                                foreach (var r in t.Where(r => double.IsFinite(r.Width)))
                                {
                                    xs.Add(r.Start + r.Width);
                                    ys.Add(kind == "SURVIVAL" ? r.CumP : kind == "OMS" ? 1 - r.CumP : M.Log(r.CumP));
                                }
                            }
                            else
                                foreach (var r in t.Where(r => double.IsFinite(r.Width))) { xs.Add(r.Start); ys.Add(kind == "HAZARD" ? r.Hazard : r.Density); }
                            series.Add(new XYSeries(factor != null ? levels[k].Label : time.DisplayName, xs, ys, kind is "SURVIVAL" or "LOGSURV" or "OMS" ? XYStyle.LinePoints : XYStyle.Step));
                        }
                        string title = kind switch { "SURVIVAL" => "Survival Function", "LOGSURV" => "Log Survival Function", "HAZARD" => "Hazard Function", "DENSITY" => "Density Function", _ => "One Minus Survival Function" };
                        p.Add(new ChartItem(title, new XYChartSpec(series) { Title = title, XLabel = time.DisplayName, YLabel = kind switch { "SURVIVAL" => "Cumulative Proportion Surviving", "LOGSURV" => "Log Cumulative Proportion Surviving", "HAZARD" => "Hazard Rate", "DENSITY" => "Probability Density", _ => "1 - Cumulative Proportion Surviving" }, HideLegend = factor == null }));
                    }
                }

                if (compare && factor != null && groupData.Count > 1)
                {
                    var (stat, df) = GehanWilcoxon(groupData);
                    var oc = p.Add(new PivotTable("Overall Comparisons(a)"));
                    oc.Headers("Wilcoxon (Gehan) Statistic", "df", "Sig.");
                    oc.AddRow("", Cell.Num(stat, 3), Cell.Count(df), Cell.Sig(1 - ChiSquared.CDF(df, stat)));
                    oc.Footnotes.Add($"a. Comparisons of {factor.DisplayName} levels by the generalized Wilcoxon (Gehan) test.");
                    var ms = p.Add(new PivotTable("Mean Scores"));
                    ms.CornerLabels.Add(factor.DisplayName);
                    ms.Headers("N", "Censored", "Mean Score");
                    var all = groupData.SelectMany(x => x).ToList();
                    for (int k = 0; k < groupData.Count; k++)
                    {
                        double meanScore = groupData[k].Sum(a => a.W * all.Sum(b => b.W * ((b.E && (a.T > b.T || (a.T == b.T && !a.E)) ? 1 : 0) - (a.E && (a.T < b.T || (a.T == b.T && !b.E)) ? 1 : 0)))) / groupData[k].Sum(a => a.W);
                        ms.AddRow(levels[k].Label, Cell.Count(groupData[k].Sum(a => a.W)), Cell.Count(groupData[k].Where(a => !a.E).Sum(a => a.W)), Cell.Num(meanScore, 3));
                    }
                }
            });
        }
    }

    private static string MedianText(List<LifeRow> t, int dec)
    {
        var (v, cens) = LifeMedian(t);
        return Cell.FormatNumber(v, 2, OutputSettings.Default) + (cens ? "+" : "");
    }
}
