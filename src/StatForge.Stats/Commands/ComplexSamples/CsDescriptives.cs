using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using M = System.Math;

namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>CSDESCRIPTIVES: design-based means, sums and ratios with standard errors, design effects, intervals and t tests.</summary>
internal static class CsDescriptives
{
    private const string Proc = "CSDESCRIPTIVES";

    private sealed record Item(string Kind, string Label, Variable Y, Variable? X, double? H0, int Dec);

    public static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var plan = CsUtil.LoadPlan(s, c, Proc);
        foreach (var g in c.Subcommands.GroupBy(x => x.Name.ToUpperInvariant()))
            if (g.Key != "RATIO" && g.Count() > 1) throw new SyntaxException($"{Proc}: the {g.Key} subcommand may be specified only once.");
        if (c.HasSub("JOINTPROB")) p.Warn($"{Proc}: JOINTPROB is used only for UNEQUAL_WOR estimation, which is not supported yet; it was ignored.");
        var opt = CsOptions.Parse(s, c, Proc, "ANALYSIS");
        var design = new CsDesign(s, plan, Proc, opt.IncludeUser);
        var planVars = design.DesignVars.ToHashSet();

        var summary = c.Sub("SUMMARY") is { } sm ? VarList.Resolve(ds, (KeyValues.Get(sm, "VARIABLES") ?? throw new SyntaxException($"{Proc}: SUMMARY needs VARIABLES=varlist.")).ToList()) : [];
        bool mean = c.HasSub("MEAN"), sum = c.HasSub("SUM");
        if ((mean || sum) && summary.Count == 0) throw new SyntaxException($"{Proc}: MEAN and SUM need a SUMMARY subcommand with analysis variables.");
        if (!mean && !sum && !c.HasSub("RATIO")) throw new SyntaxException($"{Proc}: specify MEAN, SUM or RATIO.");
        if (summary.Distinct().Count() != summary.Count) throw new SyntaxException($"{Proc}: SUMMARY variables must be unique.");
        Check(summary);

        var items = new List<Item>();
        if (mean) items.AddRange(Expand("Mean", summary, c.Sub("MEAN")!));
        if (sum) items.AddRange(Expand("Sum", summary, c.Sub("SUM")!));
        foreach (var r in c.Subs("RATIO"))
        {
            var num = VarList.Resolve(ds, KeyValues.Get(r, "NUMERATOR") ?? throw new SyntaxException($"{Proc}: RATIO needs NUMERATOR=varlist."));
            var den = VarList.Resolve(ds, KeyValues.Get(r, "DENOMINATOR") ?? throw new SyntaxException($"{Proc}: RATIO needs DENOMINATOR=varlist."));
            if (num.Distinct().Count() != num.Count || den.Distinct().Count() != den.Count) throw new SyntaxException($"{Proc}: variables within a RATIO list must be unique.");
            Check(num); Check(den);
            var pairs = num.SelectMany(n => den.Select(d => (n, d))).ToList();
            var h0 = TestValues(r, pairs.Count, "ratios");
            items.AddRange(pairs.Select((pr, i) => new Item("Ratio", $"{pr.n.DisplayName} / {pr.d.DisplayName}", pr.n, pr.d, h0?[i], 3)));
        }
        foreach (var v in opt.SubpopVars)
            if (items.Any(it => it.Y == v || it.X == v)) throw new SyntaxException($"{Proc}: the analysis variable {v.Name} cannot be a subpopulation variable.");

        // Values and validity per design row.
        int n = design.Rows.Length;
        var analysisVars = items.SelectMany(it => it.X == null ? new[] { it.Y } : [it.Y, it.X]).Distinct().ToList();
        var val = analysisVars.ToDictionary(v => v, v => design.Rows.Select(r => s.IsMissing(v, r) ? double.NaN : ds.GetNumeric(v)[r]).ToArray());
        var listwise = Enumerable.Range(0, n).Select(i => analysisVars.All(v => !double.IsNaN(val[v][i]))).ToArray();
        bool[] Use(bool[] dom, params Variable[] vars) =>
            Enumerable.Range(0, n).Select(i => dom[i] && (opt.Listwise ? listwise[i] : vars.All(v => !double.IsNaN(val[v][i])))).ToArray();
        double[] Y(Variable v) => val[v].Select(x => double.IsNaN(x) ? 0 : x).ToArray();

        var est = new CsEstimator(design);
        var domains = CsDomains.Build(s, design, opt);
        bool sub = domains.Count > 1;
        var dfNote = $"Degrees of freedom: {design.Df} (number of first-stage units {design.PsuCount} minus number of strata {design.StrataCount}).";

        // ---- population size
        {
            var groups = opt.Separate && sub ? domains.Select(d => new[] { d }).ToList() : [domains.ToArray()];
            foreach (var grp in groups)
            {
                var t = p.Add(new PivotTable(opt.Separate && sub ? $"Population Size — {grp[0].Label}" : "Population Size"));
                var popOpt = new CsOptions { Se = opt.Se, Ci = opt.Ci, Level = opt.Level, Cv = opt.Cv, DeffOn = opt.DeffOn, DeffSqrt = opt.DeffSqrt, Count = opt.Count };
                t.Headers(popOpt.Headers().ToArray());
                if (sub && !opt.Separate) t.CornerLabels.Add("Subpopulation");
                foreach (var (label, dom) in grp)
                {
                    var e = est.Total(Enumerable.Repeat(1.0, n).ToArray(), dom);
                    t.AddRow(label, popOpt.Cells(design, e, 3).ToArray());
                }
                Notes(t);
            }
        }

        // ---- univariate statistics and ratios
        foreach (var kind in new[] { "Univariate Statistics", "Ratios" })
        {
            var its = items.Where(it => (it.Kind == "Ratio") == (kind == "Ratios")).ToList();
            if (its.Count == 0) continue;
            var groups = opt.Separate && sub ? domains.Select(d => new[] { d }).ToList() : [domains.ToArray()];
            foreach (var grp in groups)
            {
                var t = p.Add(new PivotTable(opt.Separate && sub ? $"{kind} — {grp[0].Label}" : kind));
                bool layered = sub && !opt.Separate;
                t.RowLabelLevels = (layered ? 1 : 0) + (kind == "Ratios" ? 1 : 2);
                if (layered) t.CornerLabels.Add("Subpopulation");
                if (kind == "Ratios") t.CornerLabels.Add("Ratio"); else t.CornerLabels.AddRange(["Statistic", "Variable"]);
                t.Headers(opt.Headers().ToArray());
                foreach (var (label, dom) in grp)
                    foreach (var it in its)
                    {
                        var use = it.X == null ? Use(dom, it.Y) : Use(dom, it.Y, it.X);
                        var e = it.Kind switch
                        {
                            "Mean" => est.Mean(Y(it.Y), use),
                            "Sum" => est.Total(Y(it.Y), use),
                            _ => est.Ratio(Y(it.Y), Y(it.X!), use),
                        };
                        var labels = new List<string>();
                        if (layered) labels.Add(label);
                        if (kind == "Ratios") labels.Add(it.Label); else { labels.Add(it.Kind); labels.Add(it.Label); }
                        t.AddRow(labels, opt.Cells(design, e, it.Dec).ToArray());
                    }
                Notes(t);
            }
        }

        // ---- t tests
        var tested = items.Where(it => it.H0 != null).ToList();
        if (tested.Count > 0)
        {
            var t = p.Add(new PivotTable("Hypothesis Tests"));
            bool layered = sub;
            t.RowLabelLevels = (layered ? 1 : 0) + 2;
            if (layered) t.CornerLabels.Add("Subpopulation");
            t.CornerLabels.AddRange(["Statistic", "Variable"]);
            t.Headers("Test Value", "Difference", "Standard Error", "t", "df", "Sig.");
            foreach (var (label, dom) in domains)
                foreach (var it in tested)
                {
                    var use = it.X == null ? Use(dom, it.Y) : Use(dom, it.Y, it.X);
                    var e = it.Kind switch { "Mean" => est.Mean(Y(it.Y), use), "Sum" => est.Total(Y(it.Y), use), _ => est.Ratio(Y(it.Y), Y(it.X!), use) };
                    double diff = e.Estimate - it.H0!.Value, tv = diff / e.Se;
                    var labels = new List<string>();
                    if (layered) labels.Add(label);
                    labels.Add(it.Kind); labels.Add(it.Label);
                    bool ok = e.Se > 0 && !double.IsNaN(tv);
                    t.AddRow(labels, Cell.Num(it.H0.Value, it.Dec), Cell.Num(diff, it.Dec), ok ? Cell.Num(e.Se, it.Dec) : Cell.Empty, ok ? Cell.Num(tv, 3) : Cell.Empty,
                        Cell.Count(design.Df), ok ? Cell.Sig(design.TwoSidedP(tv)) : Cell.Empty);
                }
            t.Footnotes.Add(dfNote);
        }

        void Notes(PivotTable t)
        {
            if (opt.DeffOn || opt.DeffSqrt)
                t.Footnotes.Add($"Design effects compare the design variance with the variance under simple random sampling {(design.SrsWor ? "without" : "with")} replacement of the same number of cases from the same domain.");
            if (opt.Ci) t.Footnotes.Add(dfNote);
            if (design.ExcludedDesign > 0) t.Footnotes.Add($"{design.ExcludedDesign} case(s) with invalid values of design variables were excluded.");
        }

        List<Item> Expand(string kind, List<Variable> vars, Subcommand sc)
        {
            var h0 = TestValues(sc, vars.Count, "variables");
            return vars.Select((v, i) => new Item(kind, v.DisplayName, v, null, h0?[i], M.Min(v.Decimals + 2, 6))).ToList();
        }

        void Check(List<Variable> vars)
        {
            foreach (var v in vars)
            {
                if (!v.IsNumeric) throw new SyntaxException($"{Proc}: {v.Name} must be numeric.");
                if (planVars.Contains(v)) throw new SyntaxException($"{Proc}: the plan variable {v.Name} cannot be an analysis variable.");
            }
        }
    }

    private static double[]? TestValues(Subcommand sc, int count, string what)
    {
        var t = KeyValues.Get(sc, "TTEST");
        if (t == null) return null;
        var nums = new List<double>();
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i].IsPunct(",")) continue;
            if (t[i].IsPunct("-") && i + 1 < t.Count && t[i + 1].Kind == TokenKind.Number) { nums.Add(-t[++i].Number); continue; }
            if (t[i].Kind == TokenKind.Number) nums.Add(t[i].Number);
            else throw new SyntaxException($"{Proc}: TTEST needs numbers.");
        }
        if (nums.Count == 1) return Enumerable.Repeat(nums[0], count).ToArray();
        if (nums.Count != count) throw new SyntaxException($"{Proc}: TTEST needs one value or one value for each of the {count} {what}.");
        return nums.ToArray();
    }
}
