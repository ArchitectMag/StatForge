using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>MEANS, T-TEST (one-sample, independent, paired), ONEWAY.</summary>
public static class MeansProcedures
{
    public static void RegisterAll()
    {
        Session.Register("MEANS", "Means", Means);
        Session.Register("T-TEST", "T-Test", TTest);
        Session.Register("ONEWAY", "Oneway", Oneway);
    }

    internal sealed record GroupStats(string Label, double N, double Mean, double Sd, double Var, double Se, double Min, double Max, List<(double X, double W)> Data);

    internal static GroupStats Stats(Session s, Variable v, IEnumerable<int> rows, string label)
    {
        var m = new Moments();
        foreach (int r in rows) if (!s.IsMissing(v, r)) m.Add(Num(s, v, r), s.Weight(r));
        return new GroupStats(label, m.W, m.Mean, m.StdDev, m.Variance, m.SeMean, m.Min, m.Max, m.Data.ToList());
    }

    private static double Confidence(Command c)
    {
        var crit = c.Sub("CRITERIA");
        double ci = crit?.NumberArg("CI") ?? crit?.NumberArg("CIN") ?? 0.95;
        return ci > 1 ? ci / 100 : ci;
    }

    // ---- MEANS ----------------------------------------------------------------------------------

    private static void Means(Session s, Command c, OutputProcedure p)
    {
        var spec = c.Sub("TABLES")?.Tokens ?? c.Main.Tokens;
        if (spec.Count >= 2 && spec[0].Is("TABLES") && spec[1].IsPunct("=")) spec = spec.Skip(2).ToList();
        var (deps, factors, _) = VarList.SplitAt(s.Dataset, spec, "BY");
        if (deps.Count == 0) throw new SyntaxException("MEANS: no dependent variables specified.");
        RequireNumeric(deps, "MEANS");
        var cells = c.Sub("CELLS")?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToList()
                    ?? ["MEAN", "COUNT", "STDDEV"];
        if (cells.Contains("DEFAULT")) cells = ["MEAN", "COUNT", "STDDEV"];
        var factor = factors.FirstOrDefault();

        ForEachGroup(s, p, g =>
        {
            var summary = new List<(string, double, double)>();
            foreach (var d in deps)
            {
                var vars = factor == null ? new List<Variable> { d } : [d, factor];
                double inc = Listwise(s, g.Rows, vars).Sum(s.Weight);
                summary.Add((factor == null ? d.DisplayName : $"{d.DisplayName}  * {factor.DisplayName}", inc, SumW(s, g.Rows) - inc));
            }
            var cps = CaseSummary("Case Processing Summary", summary);
            cps.ColumnHeaders[1] = [new("Included", 2), new("Excluded", 2), new("Total", 2)];
            p.Add(cps);

            var names = new Dictionary<string, string>
            {
                ["MEAN"] = "Mean", ["COUNT"] = "N", ["STDDEV"] = "Std. Deviation", ["SEMEAN"] = "Std. Error of Mean",
                ["SUM"] = "Sum", ["MIN"] = "Minimum", ["MAX"] = "Maximum", ["RANGE"] = "Range", ["VARIANCE"] = "Variance",
                ["MEDIAN"] = "Median", ["KURT"] = "Kurtosis", ["SKEW"] = "Skewness",
            };
            var shown = cells.Where(names.ContainsKey).ToList();
            foreach (var d in deps)
            {
                var t = p.Add(new PivotTable("Report"));
                t.Headers(shown.Select(k => names[k]).ToArray());
                var rows = factor == null ? g.Rows.Where(r => !s.IsMissing(d, r)).ToList() : Listwise(s, g.Rows, [d, factor]);
                var parts = new List<(string Label, List<int> Rows)>();
                if (factor != null)
                {
                    t.CornerLabels.Add(factor.DisplayName);
                    foreach (var cat in Categories(s, factor, rows))
                        parts.Add((cat.Label, rows.Where(r => Key(s, factor, r).Equals(KeyOf(cat))).ToList()));
                }
                parts.Add(("Total", rows));
                foreach (var (label, pr) in parts)
                {
                    var m = new Moments();
                    foreach (int r in pr) m.Add(Num(s, d, r), s.Weight(r));
                    int dec = Dec(d, 2);
                    t.AddRow(label, shown.Select(k => k switch
                    {
                        "MEAN" => Cell.Num(m.Mean, dec),
                        "COUNT" => Cell.Count(m.W),
                        "STDDEV" => Cell.Num(m.StdDev, Dec(d, 3)),
                        "SEMEAN" => Cell.Num(m.SeMean, Dec(d, 3)),
                        "SUM" => Cell.Num(m.Sum, d.Decimals),
                        "MIN" => Cell.Num(m.Min, d.Decimals),
                        "MAX" => Cell.Num(m.Max, d.Decimals),
                        "RANGE" => Cell.Num(m.Range, d.Decimals),
                        "VARIANCE" => Cell.Num(m.Variance, Dec(d, 3)),
                        "MEDIAN" => Cell.Num(m.Median, dec),
                        "KURT" => Cell.Num(m.Kurtosis, 3),
                        "SKEW" => Cell.Num(m.Skewness, 3),
                        _ => Cell.Empty,
                    }).ToArray());
                }
                // SPSS shows the dependent variable as a header above the statistics.
                t.ColumnHeaders.Insert(0, [new HeaderCell(d.DisplayName, shown.Count)]);
            }
        });
    }

    // ---- T-TEST ---------------------------------------------------------------------------------

    private static void TTest(Session s, Command c, OutputProcedure p)
    {
        double conf = Confidence(c);
        if (c.HasSub("PAIRS") || c.Main.Has("PAIRS")) PairedT(s, c, p, conf);
        else if (c.HasSub("GROUPS") || c.Main.Has("GROUPS")) IndependentT(s, c, p, conf);
        else if (c.HasSub("TESTVAL") || c.Main.Has("TESTVAL")) OneSampleT(s, c, p, conf);
        else throw new SyntaxException("T-TEST: specify TESTVAL, GROUPS or PAIRS.");
    }

    private static List<Token> SpecOf(Command c, string name)
    {
        if (c.Sub(name) is { } sub) return sub.Tokens;
        var t = c.Main.Tokens;
        if (t.Count >= 2 && t[0].Is(name)) return t.Skip(t[1].IsPunct("=") ? 2 : 1).ToList();
        return [];
    }

    private static bool IsListwise(Command c) => c.Sub("MISSING")?.Has("LISTWISE") == true;

    private static void OneSampleT(Session s, Command c, OutputProcedure p, double conf)
    {
        var tv = SpecOf(c, "TESTVAL");
        double testValue = tv.Count > 0 ? (tv[0].IsPunct("-") ? -tv[1].Number : tv[0].Number) : 0;
        var vars = VarList.Resolve(s.Dataset, SpecOf(c, "VARIABLES"));
        if (vars.Count == 0) throw new SyntaxException("T-TEST: no test variables specified.");
        RequireNumeric(vars, "T-TEST");

        ForEachGroup(s, p, g =>
        {
            var rows = IsListwise(c) ? ProcUtil.Listwise(s, g.Rows, vars) : g.Rows;
            var st = p.Add(new PivotTable("One-Sample Statistics"));
            st.Headers("N", "Mean", "Std. Deviation", "Std. Error Mean");
            var test = p.Add(new PivotTable("One-Sample Test"));
            test.HeaderRow(new HeaderCell($"Test Value = {Session.Fmt(testValue)}", 7));
            test.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell("Significance", 2), new HeaderCell(""), new HeaderCell($"{conf * 100:0.#}% Confidence Interval of the Difference", 2));
            test.Headers("t", "df", "One-Sided p", "Two-Sided p", "Mean Difference", "Lower", "Upper");
            foreach (var v in vars)
            {
                var gs = Stats(s, v, rows, v.DisplayName);
                st.AddRow(v.DisplayName, Cell.Count(gs.N), Cell.Num(gs.Mean, Dec(v, 2)), Cell.Num(gs.Sd, Dec(v, 3)), Cell.Num(gs.Se, Dec(v, 3)));
                double df = gs.N - 1;
                double diff = gs.Mean - testValue;
                double t = diff / gs.Se;
                double p2 = 2 * StudentT.CDF(0, 1, df, -M.Abs(t));
                double tc = StudentT.InvCDF(0, 1, df, 1 - (1 - conf) / 2);
                test.AddRow(v.DisplayName, Cell.Num(t, 3), Cell.Count(df), Cell.Sig(p2 / 2), Cell.Sig(p2), Cell.Num(diff, Dec(v, 3)),
                    Cell.Num(diff - tc * gs.Se, Dec(v, 3)), Cell.Num(diff + tc * gs.Se, Dec(v, 3)));
            }
        });
    }

    /// <summary>Levene's test based on absolute deviations from group means (SPSS T-TEST / ONEWAY "Based on Mean").</summary>
    internal static (double F, double Df1, double Df2, double P) Levene(IReadOnlyList<List<(double X, double W)>> groups, bool median = false)
    {
        var z = groups.Select(gr =>
        {
            double center = median ? Percentiles.Haverage(gr, 0.5) : gr.Sum(d => d.X * d.W) / gr.Sum(d => d.W);
            return gr.Select(d => (X: M.Abs(d.X - center), d.W)).ToList();
        }).ToList();
        return OneWayF(z);
    }

    /// <summary>One-way ANOVA F on weighted groups: (F, df1, df2, p).</summary>
    internal static (double F, double Df1, double Df2, double P) OneWayF(IReadOnlyList<List<(double X, double W)>> groups)
    {
        var gs = groups.Where(gr => gr.Sum(d => d.W) > 0).ToList();
        double n = gs.Sum(gr => gr.Sum(d => d.W));
        double grand = gs.Sum(gr => gr.Sum(d => d.X * d.W)) / n;
        double ssb = 0, ssw = 0;
        foreach (var gr in gs)
        {
            double w = gr.Sum(d => d.W), mean = gr.Sum(d => d.X * d.W) / w;
            ssb += w * (mean - grand) * (mean - grand);
            ssw += gr.Sum(d => d.W * (d.X - mean) * (d.X - mean));
        }
        double df1 = gs.Count - 1, df2 = n - gs.Count;
        double f = ssb / df1 / (ssw / df2);
        return (f, df1, df2, df1 > 0 && df2 > 0 ? 1 - FisherSnedecor.CDF(df1, df2, f) : double.NaN);
    }

    private static void IndependentT(Session s, Command c, OutputProcedure p, double conf)
    {
        var gspec = SpecOf(c, "GROUPS");
        if (gspec.Count == 0) throw new SyntaxException("T-TEST: GROUPS requires a grouping variable.");
        var gv = s.Dataset.Find(gspec[0].Text) ?? throw new SyntaxException($"Variable {gspec[0].Text} does not exist.");
        var vals = gspec.Skip(1).Where(t => t.Kind is TokenKind.Number or TokenKind.String).ToList();
        Func<int, int> groupOf;
        string label1, label2;
        if (vals.Count == 1 && gv.IsNumeric)
        {
            double cut = vals[0].Number;
            groupOf = r => Num(s, gv, r) >= cut ? 0 : 1;
            label1 = $">= {Session.Fmt(cut)}"; label2 = $"< {Session.Fmt(cut)}";
        }
        else if (vals.Count == 2)
        {
            if (gv.IsString)
            {
                string a = vals[0].Text, b = vals[1].Text;
                groupOf = r => s.Dataset.GetString(gv)[r].TrimEnd() is var x && x == a ? 0 : x == b ? 1 : -1;
                label1 = Session.Label(gv, a); label2 = Session.Label(gv, b);
            }
            else
            {
                double a = vals[0].Number, b = vals[1].Number;
                groupOf = r => Num(s, gv, r) is var x && x == a ? 0 : x == b ? 1 : -1;
                label1 = Session.FormatValue(gv, a); label2 = Session.FormatValue(gv, b);
            }
        }
        else if (vals.Count == 0 && gv.IsNumeric)
        {
            groupOf = r => Num(s, gv, r) is var x && x == 1 ? 0 : x == 2 ? 1 : -1;
            label1 = Session.FormatValue(gv, 1); label2 = Session.FormatValue(gv, 2);
        }
        else throw new SyntaxException("T-TEST: GROUPS needs one cut point or two group values, e.g. GROUPS=sex(1 2).");

        var vars = VarList.Resolve(s.Dataset, SpecOf(c, "VARIABLES"));
        if (vars.Count == 0) throw new SyntaxException("T-TEST: no test variables specified.");
        RequireNumeric(vars, "T-TEST");

        ForEachGroup(s, p, g =>
        {
            var baseRows = g.Rows.Where(r => !s.IsMissing(gv, r) && groupOf(r) >= 0).ToList();
            if (IsListwise(c)) baseRows = ProcUtil.Listwise(s, baseRows, vars);
            var st = p.Add(new PivotTable("Group Statistics") { RowLabelLevels = 2 });
            st.CornerLabels.AddRange(["", gv.DisplayName]);
            st.Headers("N", "Mean", "Std. Deviation", "Std. Error Mean");
            var test = p.Add(new PivotTable("Independent Samples Test") { RowLabelLevels = 2 });
            test.HeaderRow(new HeaderCell("Levene's Test for Equality of Variances", 2), new HeaderCell("t-test for Equality of Means", 8));
            test.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell("Significance", 2),
                new HeaderCell(""), new HeaderCell(""), new HeaderCell($"{conf * 100:0.#}% Confidence Interval of the Difference", 2));
            test.Headers("F", "Sig.", "t", "df", "One-Sided p", "Two-Sided p", "Mean Difference", "Std. Error Difference", "Lower", "Upper");

            foreach (var v in vars)
            {
                var g1 = Stats(s, v, baseRows.Where(r => groupOf(r) == 0), label1);
                var g2 = Stats(s, v, baseRows.Where(r => groupOf(r) == 1), label2);
                st.AddRow([v.DisplayName, label1], Cell.Count(g1.N), Cell.Num(g1.Mean, Dec(v, 2)), Cell.Num(g1.Sd, Dec(v, 3)), Cell.Num(g1.Se, Dec(v, 3))).GroupStart = true;
                st.AddRow(["", label2], Cell.Count(g2.N), Cell.Num(g2.Mean, Dec(v, 2)), Cell.Num(g2.Sd, Dec(v, 3)), Cell.Num(g2.Se, Dec(v, 3)));

                var (lf, _, _, lp) = Levene([g1.Data, g2.Data]);
                double diff = g1.Mean - g2.Mean;
                // Equal variances assumed (pooled).
                double dfp = g1.N + g2.N - 2;
                double sp2 = ((g1.N - 1) * g1.Var + (g2.N - 1) * g2.Var) / dfp;
                double sep = M.Sqrt(sp2 * (1 / g1.N + 1 / g2.N));
                double tp = diff / sep;
                double pp = 2 * StudentT.CDF(0, 1, dfp, -M.Abs(tp));
                double tcp = StudentT.InvCDF(0, 1, dfp, 1 - (1 - conf) / 2);
                // Not assumed (Welch-Satterthwaite).
                double a = g1.Var / g1.N, b = g2.Var / g2.N;
                double sew = M.Sqrt(a + b);
                double dfw = (a + b) * (a + b) / (a * a / (g1.N - 1) + b * b / (g2.N - 1));
                double tw = diff / sew;
                double pw = 2 * StudentT.CDF(0, 1, dfw, -M.Abs(tw));
                double tcw = StudentT.InvCDF(0, 1, dfw, 1 - (1 - conf) / 2);
                int d3 = Dec(v, 3);
                test.AddRow([v.DisplayName, "Equal variances assumed"], Cell.Num(lf, 3), Cell.Sig(lp), Cell.Num(tp, 3), Cell.Count(dfp),
                    Cell.Sig(pp / 2), Cell.Sig(pp), Cell.Num(diff, d3), Cell.Num(sep, d3), Cell.Num(diff - tcp * sep, d3), Cell.Num(diff + tcp * sep, d3)).GroupStart = true;
                test.AddRow(["", "Equal variances not assumed"], Cell.Empty, Cell.Empty, Cell.Num(tw, 3), Cell.Num(dfw, 3),
                    Cell.Sig(pw / 2), Cell.Sig(pw), Cell.Num(diff, d3), Cell.Num(sew, d3), Cell.Num(diff - tcw * sew, d3), Cell.Num(diff + tcw * sew, d3));
            }
        });
    }

    private static void PairedT(Session s, Command c, OutputProcedure p, double conf)
    {
        var spec = SpecOf(c, "PAIRS");
        int pos = 0;
        var left = VarList.Resolve(s.Dataset, spec, ref pos);
        var right = new List<Variable>();
        bool paired = spec.Any(t => t.Is("PAIRED"));
        if (pos < spec.Count && spec[pos].Is("WITH")) { pos++; right = VarList.Resolve(s.Dataset, spec, ref pos); }
        var pairs = new List<(Variable A, Variable B)>();
        if (right.Count == 0)
            for (int i = 0; i < left.Count; i++) for (int j = i + 1; j < left.Count; j++) pairs.Add((left[i], left[j]));
        else if (paired)
        {
            if (left.Count != right.Count) throw new SyntaxException("T-TEST: with (PAIRED), both lists must have the same length.");
            pairs.AddRange(left.Zip(right));
        }
        else foreach (var a in left) foreach (var b in right) pairs.Add((a, b));
        if (pairs.Count == 0) throw new SyntaxException("T-TEST: no pairs specified.");
        RequireNumeric(pairs.SelectMany(x => new[] { x.A, x.B }), "T-TEST");

        ForEachGroup(s, p, g =>
        {
            var st = p.Add(new PivotTable("Paired Samples Statistics") { RowLabelLevels = 2 });
            st.Headers("Mean", "N", "Std. Deviation", "Std. Error Mean");
            var corr = p.Add(new PivotTable("Paired Samples Correlations") { RowLabelLevels = 2 });
            corr.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell("Significance", 2));
            corr.Headers("N", "Correlation", "One-Sided p", "Two-Sided p");
            var test = p.Add(new PivotTable("Paired Samples Test") { RowLabelLevels = 2 });
            test.HeaderRow(new HeaderCell("Paired Differences", 5), new HeaderCell(""), new HeaderCell(""), new HeaderCell("Significance", 2));
            test.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"{conf * 100:0.#}% Confidence Interval of the Difference", 2),
                new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""));
            test.Headers("Mean", "Std. Deviation", "Std. Error Mean", "Lower", "Upper", "t", "df", "One-Sided p", "Two-Sided p");

            var allVars = pairs.SelectMany(x => new[] { x.A, x.B }).Distinct().ToList();
            var lw = IsListwise(c) ? ProcUtil.Listwise(s, g.Rows, allVars) : null;
            int k = 1;
            foreach (var (a, b) in pairs)
            {
                var rows = ProcUtil.Listwise(s, lw ?? (IReadOnlyList<int>)g.Rows, [a, b]);
                var ga = Stats(s, a, rows, a.DisplayName);
                var gb = Stats(s, b, rows, b.DisplayName);
                st.AddRow([$"Pair {k}", a.DisplayName], Cell.Num(ga.Mean, Dec(a, 2)), Cell.Count(ga.N), Cell.Num(ga.Sd, Dec(a, 3)), Cell.Num(ga.Se, Dec(a, 3))).GroupStart = true;
                st.AddRow(["", b.DisplayName], Cell.Num(gb.Mean, Dec(b, 2)), Cell.Count(gb.N), Cell.Num(gb.Sd, Dec(b, 3)), Cell.Num(gb.Se, Dec(b, 3)));

                double n = ga.N;
                var (r, pr) = CorrelationProcedures.Pearson(rows.Select(x => (Num(s, a, x), Num(s, b, x), s.Weight(x))).ToList());
                corr.AddRow([$"Pair {k}", $"{a.DisplayName} & {b.DisplayName}"], Cell.Count(n), Cell.Num(r, 3), Cell.Sig(pr / 2), Cell.Sig(pr));

                var dm = new Moments();
                foreach (int x in rows) dm.Add(Num(s, a, x) - Num(s, b, x), s.Weight(x));
                double df = dm.W - 1;
                double t = dm.Mean / dm.SeMean;
                double pv = 2 * StudentT.CDF(0, 1, df, -M.Abs(t));
                double tc = StudentT.InvCDF(0, 1, df, 1 - (1 - conf) / 2);
                int d3 = Dec(a, 3);
                test.AddRow([$"Pair {k}", $"{a.DisplayName} - {b.DisplayName}"], Cell.Num(dm.Mean, d3), Cell.Num(dm.StdDev, d3), Cell.Num(dm.SeMean, d3),
                    Cell.Num(dm.Mean - tc * dm.SeMean, d3), Cell.Num(dm.Mean + tc * dm.SeMean, d3), Cell.Num(t, 3), Cell.Count(df), Cell.Sig(pv / 2), Cell.Sig(pv));
                k++;
            }
        });
    }

    // ---- ONEWAY ---------------------------------------------------------------------------------

    private static void Oneway(Session s, Command c, OutputProcedure p)
    {
        var (deps, factors, _) = VarList.SplitAt(s.Dataset, c.Main.Tokens, "BY");
        if (deps.Count == 0 || factors.Count != 1) throw new SyntaxException("ONEWAY: expected dependent list BY one factor.");
        RequireNumeric(deps, "ONEWAY");
        var factor = factors[0];
        var stats = c.Sub("STATISTICS")?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToHashSet() ?? [];
        if (stats.Contains("ALL")) stats.UnionWith(["DESCRIPTIVES", "HOMOGENEITY", "WELCH", "BROWNFORSYTHE"]);
        var post = c.Sub("POSTHOC");
        var postTests = post?.Tokens.Where(t => t.Kind == TokenKind.Identifier && !t.Is("ALPHA")).Select(t => t.Text.ToUpperInvariant()).ToList() ?? [];
        double alpha = post?.NumberArg("ALPHA") ?? 0.05;
        bool listwise = c.Sub("MISSING")?.Has("LISTWISE") == true;
        bool plotMeans = c.Sub("PLOT")?.Has("MEANS") == true;

        ForEachGroup(s, p, g =>
        {
            var baseRows = g.Rows.Where(r => !s.IsMissing(factor, r)).ToList();
            if (listwise) baseRows = ProcUtil.Listwise(s, baseRows, deps);
            var cats = Categories(s, factor, baseRows);

            PivotTable? desc = null, homog = null, robust = null;
            var anova = new PivotTable("ANOVA") { RowLabelLevels = 2 };
            anova.Headers("Sum of Squares", "df", "Mean Square", "F", "Sig.");
            var postTables = new List<PivotTable>();
            if (stats.Contains("DESCRIPTIVES"))
            {
                desc = new PivotTable("Descriptives") { RowLabelLevels = 2 };
                desc.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell("95% Confidence Interval for Mean", 2), new HeaderCell(""), new HeaderCell(""));
                desc.Headers("N", "Mean", "Std. Deviation", "Std. Error", "Lower Bound", "Upper Bound", "Minimum", "Maximum");
            }
            if (stats.Contains("HOMOGENEITY"))
            {
                homog = new PivotTable("Tests of Homogeneity of Variances") { RowLabelLevels = 2 };
                homog.Headers("Levene Statistic", "df1", "df2", "Sig.");
            }
            if (stats.Contains("WELCH") || stats.Contains("BROWNFORSYTHE"))
            {
                robust = new PivotTable("Robust Tests of Equality of Means") { RowLabelLevels = 2 };
                robust.Headers("Statistic(a)", "df1", "df2", "Sig.");
                robust.Footnotes.Add("a. Asymptotically F distributed.");
            }

            foreach (var d in deps)
            {
                var rows = baseRows.Where(r => !s.IsMissing(d, r)).ToList();
                var groups = cats.Select(cat => Stats(s, d, rows.Where(r => Key(s, factor, r).Equals(KeyOf(cat))), cat.Label)).Where(x => x.N > 0).ToList();
                var total = Stats(s, d, rows, "Total");
                int k = groups.Count;
                double n = total.N;
                double ssb = groups.Sum(x => x.N * (x.Mean - total.Mean) * (x.Mean - total.Mean));
                double ssw = groups.Sum(x => (x.N - 1) * x.Var);
                double dfb = k - 1, dfw = n - k;
                double msb = ssb / dfb, msw = ssw / dfw;
                double f = msb / msw;
                double pf = 1 - FisherSnedecor.CDF(dfb, dfw, f);
                anova.AddRow([d.DisplayName, "Between Groups"], Cell.Num(ssb, 3), Cell.Count(dfb), Cell.Num(msb, 3), Cell.Num(f, 3), Cell.Sig(pf)).GroupStart = true;
                anova.AddRow(["", "Within Groups"], Cell.Num(ssw, 3), Cell.Count(dfw), Cell.Num(msw, 3), Cell.Empty, Cell.Empty);
                anova.AddRow(["", "Total"], Cell.Num(ssb + ssw, 3), Cell.Count(n - 1), Cell.Empty, Cell.Empty, Cell.Empty);

                if (desc != null)
                {
                    bool first = true;
                    foreach (var x in groups.Append(total))
                    {
                        double tc = x.N > 1 ? StudentT.InvCDF(0, 1, x.N - 1, 0.975) : double.NaN;
                        desc.AddRow([first ? d.DisplayName : "", x.Label], Cell.Count(x.N), Cell.Num(x.Mean, Dec(d, 4)), Cell.Num(x.Sd, Dec(d, 5)),
                            Cell.Num(x.Se, Dec(d, 5)), Cell.Num(x.Mean - tc * x.Se, Dec(d, 4)), Cell.Num(x.Mean + tc * x.Se, Dec(d, 4)),
                            Cell.Num(x.Min, d.Decimals), Cell.Num(x.Max, d.Decimals)).GroupStart = first;
                        first = false;
                    }
                }
                if (homog != null)
                {
                    var (lf, l1, l2, lp) = Levene(groups.Select(x => x.Data).ToList());
                    var (mf, m1, m2, mp) = Levene(groups.Select(x => x.Data).ToList(), median: true);
                    homog.AddRow([d.DisplayName, "Based on Mean"], Cell.Num(lf, 3), Cell.Count(l1), Cell.Count(l2), Cell.Sig(lp)).GroupStart = true;
                    homog.AddRow(["", "Based on Median"], Cell.Num(mf, 3), Cell.Count(m1), Cell.Count(m2), Cell.Sig(mp));
                }
                if (robust != null)
                {
                    if (stats.Contains("WELCH"))
                    {
                        var (wf, w1, w2, wp) = Welch(groups);
                        robust.AddRow([d.DisplayName, "Welch"], Cell.Num(wf, 3), Cell.Count(w1), Cell.Num(w2, 3), Cell.Sig(wp)).GroupStart = true;
                    }
                    if (stats.Contains("BROWNFORSYTHE"))
                    {
                        var (bf, b1, b2, bp) = BrownForsythe(groups, total.Mean);
                        robust.AddRow([stats.Contains("WELCH") ? "" : d.DisplayName, "Brown-Forsythe"], Cell.Num(bf, 3), Cell.Count(b1), Cell.Num(b2, 3), Cell.Sig(bp));
                    }
                }
                if (postTests.Count > 0) postTables.Add(MultipleComparisons(d, factor, groups, msw, dfw, postTests, alpha));
                if (plotMeans)
                    p.Add(new ChartItem("Means Plot", new LineChartSpec(groups.Select(x => x.Label).ToList(), groups.Select(x => x.Mean).ToList())
                    { XLabel = factor.DisplayName, YLabel = $"Mean of {d.DisplayName}" }));
            }
            if (desc != null) p.Add(desc);
            if (homog != null) p.Add(homog);
            p.Add(anova);
            if (robust != null) p.Add(robust);
            if (postTables.Count > 0)
            {
                p.Add(new OutputTitle("Post Hoc Tests"));
                foreach (var t in postTables) p.Add(t);
            }
            // Move charts after tables, as in SPSS.
            var charts = p.Items.OfType<ChartItem>().ToList();
            p.Items.RemoveAll(i => i is ChartItem);
            p.Items.AddRange(charts);
        });
    }

    private static (double F, double Df1, double Df2, double P) Welch(List<GroupStats> groups)
    {
        var w = groups.Select(x => x.N / x.Var).ToList();
        double sw = w.Sum();
        double mw = groups.Select((x, i) => w[i] * x.Mean).Sum() / sw;
        int k = groups.Count;
        double num = groups.Select((x, i) => w[i] * (x.Mean - mw) * (x.Mean - mw)).Sum() / (k - 1);
        double lambda = groups.Select((x, i) => M.Pow(1 - w[i] / sw, 2) / (x.N - 1)).Sum();
        double den = 1 + 2 * (k - 2) / (k * k - 1.0) * lambda;
        double f = num / den;
        double df2 = (k * k - 1.0) / (3 * lambda);
        return (f, k - 1, df2, 1 - FisherSnedecor.CDF(k - 1, df2, f));
    }

    private static (double F, double Df1, double Df2, double P) BrownForsythe(List<GroupStats> groups, double grand)
    {
        double n = groups.Sum(x => x.N);
        double num = groups.Sum(x => x.N * (x.Mean - grand) * (x.Mean - grand));
        double den = groups.Sum(x => (1 - x.N / n) * x.Var);
        double f = num / den;
        var c = groups.Select(x => (1 - x.N / n) * x.Var / den).ToList();
        double df2 = 1 / groups.Select((x, i) => c[i] * c[i] / (x.N - 1)).Sum();
        int k = groups.Count;
        return (f, k - 1, df2, 1 - FisherSnedecor.CDF(k - 1, df2, f));
    }

    internal static PivotTable MultipleComparisons(Variable d, Variable factor, List<GroupStats> groups, double mse, double dfe, List<string> tests, double alpha, string? errorNote = null)
    {
        var t = new PivotTable("Multiple Comparisons") { RowLabelLevels = 3 };
        t.CornerLabels.AddRange(["", $"(I) {factor.DisplayName}", $"(J) {factor.DisplayName}"]);
        t.HeaderRow(new HeaderCell(""), new HeaderCell(""), new HeaderCell(""), new HeaderCell($"{(1 - alpha) * 100:0.#}% Confidence Interval", 2));
        t.Headers("Mean Difference (I-J)", "Std. Error", "Sig.", "Lower Bound", "Upper Bound");
        t.Title = "Multiple Comparisons";
        int k = groups.Count;
        double pairsCount = k * (k - 1) / 2.0;
        var names = new Dictionary<string, string>
        {
            ["TUKEY"] = "Tukey HSD", ["BONFERRONI"] = "Bonferroni", ["SCHEFFE"] = "Scheffe", ["LSD"] = "LSD", ["GH"] = "Games-Howell", ["SIDAK"] = "Sidak",
        };
        bool anySig = false;
        foreach (var test in tests.Where(names.ContainsKey))
        {
            bool firstTest = true;
            for (int i = 0; i < k; i++)
            {
                bool firstI = true;
                for (int j = 0; j < k; j++)
                {
                    if (i == j) continue;
                    var gi = groups[i]; var gj = groups[j];
                    double diff = gi.Mean - gj.Mean;
                    double se, sig, half;
                    switch (test)
                    {
                        case "GH":
                        {
                            double a = gi.Var / gi.N, b = gj.Var / gj.N;
                            se = M.Sqrt(a + b);
                            double df = (a + b) * (a + b) / (a * a / (gi.N - 1) + b * b / (gj.N - 1));
                            sig = 1 - Tukey.Cdf(M.Abs(diff) / se * M.Sqrt(2), k, df);
                            half = Tukey.InvCdf(1 - alpha, k, df) / M.Sqrt(2) * se;
                            break;
                        }
                        case "TUKEY":
                            se = M.Sqrt(mse * (1 / gi.N + 1 / gj.N));
                            sig = 1 - Tukey.Cdf(M.Abs(diff) / se * M.Sqrt(2), k, dfe);
                            half = Tukey.InvCdf(1 - alpha, k, dfe) / M.Sqrt(2) * se;
                            break;
                        case "SCHEFFE":
                            se = M.Sqrt(mse * (1 / gi.N + 1 / gj.N));
                            sig = 1 - FisherSnedecor.CDF(k - 1, dfe, diff * diff / (se * se * (k - 1)));
                            half = M.Sqrt((k - 1) * FisherSnedecor.InvCDF(k - 1, dfe, 1 - alpha)) * se;
                            break;
                        default:
                            se = M.Sqrt(mse * (1 / gi.N + 1 / gj.N));
                            double praw = 2 * StudentT.CDF(0, 1, dfe, -M.Abs(diff / se));
                            double adj = test switch
                            {
                                "BONFERRONI" => M.Min(1, praw * pairsCount),
                                "SIDAK" => 1 - M.Pow(1 - praw, pairsCount),
                                _ => praw,
                            };
                            sig = adj;
                            double a2 = test switch
                            {
                                "BONFERRONI" => alpha / pairsCount,
                                "SIDAK" => 1 - M.Pow(1 - alpha, 1 / pairsCount),
                                _ => alpha,
                            };
                            half = StudentT.InvCDF(0, 1, dfe, 1 - a2 / 2) * se;
                            break;
                    }
                    bool flag = sig < alpha;
                    anySig |= flag;
                    var row = t.AddRow([firstTest ? names[test] : "", firstI ? gi.Label : "", gj.Label],
                        Cell.Num(diff, Dec(d, 5)).WithMarker(flag ? "*" : ""), Cell.Num(se, Dec(d, 5)), Cell.Sig(sig),
                        Cell.Num(diff - half, Dec(d, 4)), Cell.Num(diff + half, Dec(d, 4)));
                    row.GroupStart = firstI;
                    firstTest = false;
                    firstI = false;
                }
            }
        }
        t.Footnotes.Add($"Dependent Variable: {d.DisplayName}");
        if (errorNote != null) t.Footnotes.Add(errorNote);
        if (anySig) t.Footnotes.Add($"*. The mean difference is significant at the {alpha:0.00} level.");
        return t;
    }
}
