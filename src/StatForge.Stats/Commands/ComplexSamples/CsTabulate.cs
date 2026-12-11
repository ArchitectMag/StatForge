using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using M = System.Math;

namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>
/// CSTABULATE: design-based one-way frequency tables and two-way crosstabulations (population sizes and percentages with standard
/// errors, intervals and design effects), Rao-Scott adjusted F tests of homogeneity and independence, and 2×2 risk estimates.
/// </summary>
internal static class CsTab
{
    private const string Proc = "CSTABULATE";

    internal static bool Valid(Session s, Variable v, int r, bool includeUser)
    {
        if (v.IsNumeric)
        {
            double d = s.Dataset.GetNumeric(v)[r];
            return !double.IsNaN(d) && (includeUser || !v.Missing.IsUserMissing(d));
        }
        return includeUser || !v.Missing.IsUserMissing(s.Dataset.GetString(v)[r]);
    }

    public static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var plan = CsUtil.LoadPlan(s, c, Proc);
        foreach (var g in c.Subcommands.GroupBy(x => x.Name.ToUpperInvariant()))
            if (g.Count() > 1) throw new SyntaxException($"{Proc}: the {g.Key} subcommand may be specified only once.");
        if (c.HasSub("JOINTPROB")) p.Warn($"{Proc}: JOINTPROB is used only for UNEQUAL_WOR estimation, which is not supported yet; it was ignored.");
        var opt = CsOptions.Parse(s, c, Proc, "TABLE");
        var tab = c.Sub("TABLES") ?? throw new SyntaxException($"{Proc}: the TABLES subcommand is required.");
        var toks = KeyValues.Get(tab, "VARIABLES") ?? throw new SyntaxException($"{Proc}: TABLES needs VARIABLES=varlist [BY varname].");
        int by = toks.FindIndex(t => t.Is("BY"));
        var rowsVars = VarList.Resolve(ds, by < 0 ? toks : toks.Take(by).ToList());
        Variable? colVar = null;
        if (by >= 0)
        {
            var right = VarList.Resolve(ds, toks.Skip(by + 1).ToList());
            if (right.Count != 1) throw new SyntaxException($"{Proc}: exactly one variable can follow BY.");
            colVar = right[0];
            if (rowsVars.Contains(colVar)) throw new SyntaxException($"{Proc}: the variable after BY must differ from the variables before it.");
        }
        if (rowsVars.Count == 0) throw new SyntaxException($"{Proc}: TABLES needs at least one variable.");
        if (rowsVars.Distinct().Count() != rowsVars.Count) throw new SyntaxException($"{Proc}: tabulation variables must be unique.");
        var design = new CsDesign(s, plan, Proc, opt.IncludeUser);
        var tabVars = rowsVars.Concat(colVar == null ? [] : new[] { colVar }).ToList();
        foreach (var v in tabVars)
        {
            if (design.DesignVars.Contains(v)) throw new SyntaxException($"{Proc}: the plan variable {v.Name} cannot be a tabulation variable.");
            if (opt.SubpopVars.Contains(v)) throw new SyntaxException($"{Proc}: the tabulation variable {v.Name} cannot be a subpopulation variable.");
        }

        var cells = c.Sub("CELLS");
        bool popsize = cells == null || cells.Has("POPSIZE");
        bool rowPct = cells?.Has("ROWPCT") == true, colPct = cells?.Has("COLPCT") == true, tablePct = cells?.Has("TABLEPCT") == true;
        var stats = c.Sub("STATISTICS");
        bool cumulative = stats?.Has("CUMULATIVE") == true, expected = stats?.Has("EXPECTED") == true, resid = stats?.Has("RESID") == true, asresid = stats?.Has("ASRESID") == true;
        var test = c.Sub("TEST");
        bool homog = test?.Has("HOMOGENEITY") == true, indep = test?.Has("INDEPENDENCE") == true;
        bool odds = test?.Has("ODDSRATIO") == true, rr = test?.Has("RELRISK") == true, rd = test?.Has("RISKDIFF") == true;
        if (colVar == null && (rowPct || colPct)) { tablePct = true; rowPct = colPct = false; }

        int n = design.Rows.Length;
        var est = new CsEstimator(design);
        var domains = CsDomains.Build(s, design, opt);
        bool sub = domains.Count > 1;
        var valid = tabVars.ToDictionary(v => v, v => design.Rows.Select(r => Valid(s, v, r, opt.IncludeUser)).ToArray());
        var listwise = Enumerable.Range(0, n).Select(i => tabVars.All(v => valid[v][i])).ToArray();
        string dfNote = $"Degrees of freedom: {design.Df} (number of first-stage units {design.PsuCount} minus number of strata {design.StrataCount}).";

        foreach (var rv in rowsVars)
        {
            var vars = colVar == null ? new[] { rv } : [rv, colVar];
            var baseUse = Enumerable.Range(0, n).Select(i => opt.Listwise ? listwise[i] : vars.All(v => valid[v][i])).ToArray();
            var rCats = Cats(s, design, rv, baseUse);
            var cCats = colVar == null ? [] : Cats(s, design, colVar, baseUse);
            var rIdx = Index(s, design, rv, rCats, baseUse);
            var cIdx = colVar == null ? null : Index(s, design, colVar, cCats, baseUse);
            string title = colVar == null ? rv.DisplayName : $"{rv.DisplayName} * {colVar.DisplayName}";
            var groups = opt.Separate && sub ? domains.Select(d => new[] { d }).ToList() : [domains.ToArray()];
            bool layered = sub && !opt.Separate;

            foreach (var grp in groups)
            {
                var t = p.Add(new PivotTable(opt.Separate && sub ? $"{title} — {grp[0].Label}" : title));
                var statNames = opt.Headers();
                if (colVar == null)
                {
                    // One-way: rows category × statistic, columns the summaries.
                    var heads = new List<string>();
                    if (popsize) { heads.Add("Population Size"); if (cumulative) heads.Add("Cumulative Population Size"); }
                    if (tablePct) { heads.Add("% of Total"); if (cumulative) heads.Add("Cumulative % of Total"); }
                    t.Headers(heads.ToArray());
                    t.RowLabelLevels = (layered ? 1 : 0) + 2;
                    if (layered) t.CornerLabels.Add("Subpopulation");
                    t.CornerLabels.AddRange([rv.DisplayName, ""]);
                    foreach (var (dl, dom) in grp)
                    {
                        var use = And(dom, baseUse);
                        for (int k = 0; k <= rCats.Count; k++)
                        {
                            bool total = k == rCats.Count;
                            var ind = Ind(i => total || rIdx[i] == k);
                            var cum = Ind(i => total || (rIdx[i] >= 0 && rIdx[i] <= k));
                            var cols = new List<List<Cell>>();
                            if (popsize)
                            {
                                cols.Add(opt.Cells(design, est.Total(ind, use), 3, true, null, true));
                                if (cumulative) cols.Add(opt.Cells(design, est.Total(cum, use), 3));
                            }
                            if (tablePct)
                            {
                                cols.Add(Pct(est.Mean(ind, use), total));
                                if (cumulative) cols.Add(Pct(est.Mean(cum, use), total));
                            }
                            AddBlock(t, layered ? [dl] : [], total ? "Total" : rCats[k].Label, statNames, cols);
                        }
                    }
                }
                else
                {
                    // Two-way: rows row category × summary × statistic, columns the column categories and the total.
                    t.HeaderRow(new HeaderCell(colVar.DisplayName, cCats.Count), new HeaderCell("", 1));
                    t.Headers([.. cCats.Select(x => x.Label), "Total"]);
                    t.RowLabelLevels = (layered ? 1 : 0) + 3;
                    if (layered) t.CornerLabels.Add("Subpopulation");
                    t.CornerLabels.AddRange([rv.DisplayName, "", ""]);
                    foreach (var (dl, dom) in grp)
                    {
                        var use = And(dom, baseUse);
                        for (int a = 0; a <= rCats.Count; a++)
                        {
                            bool rowTotal = a == rCats.Count;
                            string rl = rowTotal ? "Total" : rCats[a].Label;
                            var summaries = new List<(string Name, Func<int, CsEst> Get, bool Pct)>();
                            Func<int, bool> InCell(int b) => i => (rowTotal || rIdx[i] == a) && (b == cCats.Count || cIdx![i] == b);
                            if (popsize) summaries.Add(("Population Size", b => est.Total(Ind(InCell(b)), use), false));
                            if (rowPct) summaries.Add(($"% within {rv.DisplayName}", b => est.Mean(Ind(InCell(b)), And(use, Enumerable.Range(0, n).Select(i => rowTotal || rIdx[i] == a).ToArray())), true));
                            if (colPct) summaries.Add(($"% within {colVar.DisplayName}", b => est.Mean(Ind(InCell(b)), And(use, Enumerable.Range(0, n).Select(i => b == cCats.Count || cIdx![i] == b).ToArray())), true));
                            if (tablePct)
                            {
                                summaries.Add(("% of Total", b => est.Mean(Ind(InCell(b)), use), true));
                                if (!rowTotal && (expected || resid || asresid))
                                {
                                    var exp = Expected(est, rIdx, cIdx!, a, cCats.Count, use);
                                    if (expected) summaries.Add(("Expected % of Total", b => exp(b).Expected, true));
                                    if (resid) summaries.Add(("Residual % of Total", b => exp(b).Resid, true));
                                    if (asresid) summaries.Add(("Adjusted Residual", b => exp(b).Adjusted, false));
                                }
                            }
                            foreach (var (name, get, pct) in summaries)
                            {
                                var ests = Enumerable.Range(0, cCats.Count + 1).Select(get).ToList();
                                bool adj = name == "Adjusted Residual";
                                var names = adj ? new List<string> { "Estimate" } : statNames;
                                var colsCells = ests.Select((e, b) => adj ? [double.IsNaN(e.Estimate) ? Cell.Empty : Cell.Num(e.Estimate, 3)]
                                    : pct ? Pct(e, false) : opt.Cells(design, e, 3)).ToList();
                                // Transpose: one row per statistic, one column per column category.
                                for (int sIdx = 0; sIdx < names.Count; sIdx++)
                                {
                                    var labels = new List<string>();
                                    if (layered) labels.Add(dl);
                                    labels.AddRange([rl, name, names[sIdx]]);
                                    t.AddRow(labels, colsCells.Select(cc => sIdx < cc.Count ? cc[sIdx] : Cell.Empty).ToArray());
                                }
                            }
                        }
                    }
                }
                if (opt.DeffOn || opt.DeffSqrt) t.Footnotes.Add($"Design effects compare the design variance with the variance under simple random sampling {(design.SrsWor ? "without" : "with")} replacement of the same number of cases from the same domain.");
                if (opt.Ci) { t.Footnotes.Add(dfNote); if (tablePct || rowPct || colPct) t.Footnotes.Add("Confidence intervals for percentages are computed on the logit scale."); }
                if (design.ExcludedDesign > 0) t.Footnotes.Add($"{design.ExcludedDesign} case(s) with invalid values of design variables were excluded.");
            }

            // ---- tests
            if ((colVar == null && homog) || (colVar != null && indep))
            {
                var t = p.Add(new PivotTable(colVar == null ? $"Tests of Homogeneity — {title}" : $"Tests of Independence — {title}"));
                t.RowLabelLevels = sub ? 2 : 1;
                if (sub) t.CornerLabels.Add("Subpopulation");
                t.CornerLabels.Add("");
                t.Headers("Value", "df1", "df2", "Sig.");
                foreach (var (dl, dom) in domains)
                {
                    var use = And(dom, baseUse);
                    var rs = RaoScott(est, rIdx, cIdx, rCats.Count, colVar == null ? 1 : cCats.Count, use);
                    var pre = sub ? new List<string> { dl } : [];
                    if (rs == null) { t.AddRow([.. pre, "Pearson Chi-Square"], Cell.Empty, Cell.Empty, Cell.Empty, Cell.Empty); continue; }
                    var (x2, df0, f, ndf, ddf) = rs.Value;
                    t.AddRow([.. pre, "Pearson Chi-Square"], Cell.Num(x2, 3), Cell.Count(df0), Cell.Empty, Cell.Sig(1 - ChiSquared.CDF(df0, x2)));
                    t.AddRow([.. pre, "Adjusted F"], Cell.Num(f, 3), Cell.Num(ndf, 3), Cell.Num(ddf, 3), Cell.Sig(1 - FisherSnedecor.CDF(ndf, ddf, f)));
                }
                t.Footnotes.Add("The adjusted F is the Rao-Scott second-order corrected Pearson statistic; the chi-square is computed from the estimated proportions scaled to the unweighted number of cases.");
            }
            if (colVar != null && (odds || rr || rd))
            {
                var t = p.Add(new PivotTable($"Risk Estimate — {title}"));
                t.RowLabelLevels = sub ? 2 : 1;
                if (sub) t.CornerLabels.Add("Subpopulation");
                t.CornerLabels.Add("");
                var ro = new CsOptions { Se = opt.Se, Ci = true, Level = opt.Level };
                t.Headers(ro.Headers().ToArray());
                if (rCats.Count != 2 || cCats.Count != 2)
                {
                    t.Footnotes.Add("Risk estimates are computed only for 2×2 tables.");
                }
                else foreach (var (dl, dom) in domains)
                    {
                        var use = And(dom, baseUse);
                        var pre = sub ? new List<string> { dl } : [];
                        foreach (var (name, e, ci) in Risks(est, rIdx, cIdx!, use, odds, rr, rd, opt.Level, rv, colVar, rCats, cCats))
                            t.AddRow([.. pre, name], ro.Cells(design, e, 3, true, ci).ToArray());
                    }
                t.Footnotes.Add("Intervals for odds ratios and relative risks are computed on the log scale. " + dfNote);
            }
        }

        double[] Ind(Func<int, bool> f) => Enumerable.Range(0, n).Select(i => f(i) ? 1.0 : 0.0).ToArray();
        bool[] And(bool[] a, bool[] b) => a.Select((x, i) => x && b[i]).ToArray();

        List<Cell> Pct(CsEst e, bool total)
        {
            // Percentages: estimate and SE ×100, logit-scale interval.
            var e100 = e with { Estimate = 100 * e.Estimate, Se = 100 * e.Se };
            (double, double)? ci = null;
            if (opt.Ci)
            {
                double pr = e.Estimate, tq = design.TQuantile(opt.Level);
                if (pr > 0 && pr < 1 && e.Se > 0)
                {
                    double lg = M.Log(pr / (1 - pr)), sl = e.Se / (pr * (1 - pr));
                    ci = (100 / (1 + M.Exp(-(lg - tq * sl))), 100 / (1 + M.Exp(-(lg + tq * sl))));
                }
                else ci = (100 * pr, 100 * pr);
            }
            return opt.Cells(design, e100, 1, true, ci);
        }
    }

    private static void AddBlock(PivotTable t, List<string> pre, string cat, List<string> statNames, List<List<Cell>> cols)
    {
        for (int sIdx = 0; sIdx < statNames.Count; sIdx++)
            t.AddRow([.. pre, cat, statNames[sIdx]], cols.Select(cc => sIdx < cc.Count ? cc[sIdx] : Cell.Empty).ToArray());
    }

    private static List<Category> Cats(Session s, CsDesign d, Variable v, bool[] use) =>
        d.Rows.Where((r, i) => use[i]).Select(r => ProcUtil.CategoryOf(s, v, r))
            .GroupBy(x => x.Str?.TrimEnd() ?? x.Num.ToString("R")).Select(g => g.First()).OrderBy(x => x).ToList();

    private static int[] Index(Session s, CsDesign d, Variable v, List<Category> cats, bool[] use)
    {
        var map = new Dictionary<string, int>();
        for (int k = 0; k < cats.Count; k++) map[cats[k].Str?.TrimEnd() ?? cats[k].Num.ToString("R")] = k;
        return d.Rows.Select((r, i) =>
        {
            if (!use[i]) return -1;
            var cat = ProcUtil.CategoryOf(s, v, r);
            return map[cat.Str?.TrimEnd() ?? cat.Num.ToString("R")];
        }).ToArray();
    }

    /// <summary>Expected cell proportion under independence p(a.)p(.b), residual and adjusted residual for row <paramref name="a"/>.</summary>
    private static Func<int, (CsEst Expected, CsEst Resid, CsEst Adjusted)> Expected(CsEstimator est, int[] rIdx, int[] cIdx, int a, int nc, bool[] use)
    {
        int n = rIdx.Length;
        double[] I(Func<int, bool> f) => Enumerable.Range(0, n).Select(i => f(i) ? 1.0 : 0.0).ToArray();
        var (pa, za, _, _) = est.MeanZ(I(i => rIdx[i] == a), use);
        return b =>
        {
            bool tot = b == nc;
            var (pb, zb, cnt, pop) = est.MeanZ(I(i => tot || cIdx[i] == b), use);
            var (pab, zab, _, _) = est.MeanZ(I(i => rIdx[i] == a && (tot || cIdx[i] == b)), use);
            double e = pa * pb;
            var ze = za.Select((x, i) => pb * x + pa * zb[i]).ToArray();
            var zr = zab.Select((x, i) => x - ze[i]).ToArray();
            double se = M.Sqrt(est.D.Variance(ze)), sr = M.Sqrt(est.D.Variance(zr));
            return (new CsEst(e, se, double.NaN, cnt, pop), new CsEst(pab - e, sr, double.NaN, cnt, pop),
                new CsEst(sr > 0 ? (pab - e) / sr : double.NaN, double.NaN, double.NaN, cnt, pop));
        };
    }

    /// <summary>Rao-Scott second-order corrected Pearson test of independence (or of equal proportions for a one-way table).</summary>
    internal static (double X2, int Df, double F, double Ndf, double Ddf)? RaoScott(CsEstimator est, int[] rIdx, int[]? cIdx, int nr, int nc, bool[] use)
    {
        int n = rIdx.Length, kCells = nr * nc;
        if (nr < 2 || (cIdx != null && nc < 2)) return null;
        var p = new double[kCells];
        var z = new List<double[]>();
        double count = 0;
        for (int k = 0; k < kCells; k++)
        {
            int a = k % nr, b = k / nr;
            var y = Enumerable.Range(0, n).Select(i => rIdx[i] == a && (cIdx == null || cIdx[i] == b) ? 1.0 : 0.0).ToArray();
            var (m, zz, cnt, _) = est.MeanZ(y, use);
            p[k] = m; z.Add(zz); count = cnt;
        }
        if (count < 2 || p.Any(double.IsNaN)) return null;
        var V = est.D.Covariance(z);
        // Design matrices over the cells (rows vary fastest).
        Matrix<double> X1, X12;
        if (cIdx == null)
        {
            X1 = Matrix<double>.Build.Dense(kCells, 1, 1.0);
            X12 = Matrix<double>.Build.Dense(kCells, kCells - 1, (i, j) => i == j + 1 ? 1 : 0);
        }
        else
        {
            X1 = Matrix<double>.Build.Dense(kCells, nr + nc - 1, (k, j) =>
            {
                int a = k % nr, b = k / nr;
                return j == 0 ? 1 : j < nr ? (a == j ? 1 : 0) : (b == j - nr + 1 ? 1 : 0);
            });
            X12 = Matrix<double>.Build.Dense(kCells, (nr - 1) * (nc - 1), (k, j) =>
            {
                int a = k % nr, b = k / nr, ja = j % (nr - 1) + 1, jb = j / (nr - 1) + 1;
                return a == ja && b == jb ? 1 : 0;
            });
        }
        var C = X12 - X1 * (X1.TransposeThisAndMultiply(X1)).Inverse() * X1.TransposeThisAndMultiply(X12);
        var iD = Matrix<double>.Build.DenseOfDiagonalArray(p.Select(x => x > 0 ? 1 / x : 0).ToArray());
        var denom = C.TransposeThisAndMultiply(iD / count) * C;
        var numr = C.TransposeThisAndMultiply(iD) * V * iD * C;
        Matrix<double> delta;
        try { delta = denom.Solve(numr); } catch { return null; }
        double tr = delta.Trace(), tr2 = (delta * delta).Trace();
        if (!(tr > 0) || !(tr2 > 0)) return null;
        // Pearson X² of the estimated table scaled to the unweighted count.
        double x2 = 0;
        int df0;
        if (cIdx == null)
        {
            for (int k = 0; k < kCells; k++) { double e = count / kCells, o = count * p[k]; x2 += (o - e) * (o - e) / e; }
            df0 = kCells - 1;
        }
        else
        {
            var pr = new double[nr];
            var pc = new double[nc];
            for (int k = 0; k < kCells; k++) { pr[k % nr] += p[k]; pc[k / nr] += p[k]; }
            for (int k = 0; k < kCells; k++)
            {
                double e = count * pr[k % nr] * pc[k / nr];
                if (e > 0) x2 += (count * p[k] - e) * (count * p[k] - e) / e;
            }
            df0 = (nr - 1) * (nc - 1);
        }
        double ndf = tr * tr / tr2;
        return (x2, df0, x2 / tr, ndf, ndf * est.D.Df);
    }

    private static IEnumerable<(string Name, CsEst Est, (double, double)? Ci)> Risks(CsEstimator est, int[] rIdx, int[] cIdx, bool[] use,
        bool odds, bool rr, bool rd, double level, Variable rv, Variable cv, List<Category> rc, List<Category> cc)
    {
        var d = est.D;
        int n = rIdx.Length;
        var w = d.W;
        double[] I(Func<int, bool> f) => Enumerable.Range(0, n).Select(i => use[i] && f(i) ? 1.0 : 0.0).ToArray();
        double T(double[] y) => y.Select((x, i) => x * w[i]).Sum();
        var c11 = I(i => rIdx[i] == 0 && cIdx[i] == 0); var c12 = I(i => rIdx[i] == 0 && cIdx[i] == 1);
        var c21 = I(i => rIdx[i] == 1 && cIdx[i] == 0); var c22 = I(i => rIdx[i] == 1 && cIdx[i] == 1);
        var r1 = I(i => rIdx[i] == 0); var r2 = I(i => rIdx[i] == 1);
        double n11 = T(c11), n12 = T(c12), n21 = T(c21), n22 = T(c22), n1 = T(r1), n2 = T(r2);
        double cnt = use.Count(u => u), tq = d.TQuantile(level);
        double[] Z(params (double[] Y, double Coef)[] terms) => Enumerable.Range(0, n).Select(i => w[i] * terms.Sum(t => t.Coef * t.Y[i])).ToArray();
        (string, CsEst, (double, double)?) LogScale(string name, double estimate, double[] z)
        {
            double sl = M.Sqrt(d.Variance(z));
            return (name, new CsEst(estimate, estimate * sl, double.NaN, cnt, n1 + n2), (estimate * M.Exp(-tq * sl), estimate * M.Exp(tq * sl)));
        }
        if (odds) yield return LogScale("Odds Ratio", n11 * n22 / (n12 * n21), Z((c11, 1 / n11), (c22, 1 / n22), (c12, -1 / n12), (c21, -1 / n21)));
        for (int col = 0; col < 2; col++)
        {
            var a = col == 0 ? c11 : c12;
            var b = col == 0 ? c21 : c22;
            double na = col == 0 ? n11 : n12, nb = col == 0 ? n21 : n22;
            string lbl = $"({cv.DisplayName} = {cc[col].Label}): {rv.DisplayName} {rc[0].Label} vs. {rc[1].Label}";
            if (rr) yield return LogScale($"Relative Risk {lbl}", (na / n1) / (nb / n2), Z((a, 1 / na), (r1, -1 / n1), (b, -1 / nb), (r2, 1 / n2)));
            if (rd)
            {
                double p1 = na / n1, p2 = nb / n2;
                var z = Z((a, 1 / n1), (r1, -p1 / n1), (b, -1 / n2), (r2, p2 / n2));
                double se = M.Sqrt(d.Variance(z));
                yield return ($"Risk Difference {lbl}", new CsEst(p1 - p2, se, double.NaN, cnt, n1 + n2), null);
            }
        }
    }
}
