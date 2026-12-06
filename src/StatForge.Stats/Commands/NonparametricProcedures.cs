using MathNet.Numerics.Distributions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>NPAR TESTS (legacy dialogs) and RELIABILITY.</summary>
public static class NonparametricProcedures
{
    public static void RegisterAll()
    {
        Session.Register("NPAR TESTS", "NPar Tests", NparTests);
        Session.Register("RELIABILITY", "Reliability", Reliability);
    }

    private static void NparTests(Session s, Command c, OutputProcedure p)
    {
        if (c.Subcommands.Count == 0) throw new SyntaxException("NPAR TESTS: no test specified.");
        ForEachGroup(s, p, g =>
        {
            foreach (var sub in c.Subcommands)
            {
                switch (sub.Name)
                {
                    case "CHISQUARE": ChiSquareTest(s, c, sub, g.Rows, p); break;
                    case "BINOMIAL": Binomial(s, sub, g.Rows, p); break;
                    case "K-S": OneSampleKs(s, sub, g.Rows, p); break;
                    case "M-W": MannWhitney(s, sub, g.Rows, p); break;
                    case "K-W": KruskalWallis(s, sub, g.Rows, p); break;
                    case "WILCOXON": Wilcoxon(s, sub, g.Rows, p); break;
                    case "SIGN": SignTest(s, sub, g.Rows, p); break;
                    case "FRIEDMAN": Friedman(s, sub, g.Rows, p); break;
                    case "EXPECTED": case "MISSING": case "STATISTICS": case "METHOD": break;
                    default: p.Warn($"NPAR TESTS: /{sub.Name} is not supported yet."); break;
                }
            }
        });
    }

    private static List<double> Values(Session s, Variable v, IEnumerable<int> rows) =>
        rows.Where(r => !s.IsMissing(v, r)).SelectMany(r => Enumerable.Repeat(Num(s, v, r), (int)M.Round(s.Weight(r)))).ToList();

    // ---- one-sample tests -----------------------------------------------------------------------

    private static void ChiSquareTest(Session s, Command c, Subcommand sub, IReadOnlyList<int> rows, OutputProcedure p)
    {
        var vars = VarList.Resolve(s.Dataset, sub.Tokens);
        RequireNumeric(vars, "NPAR TESTS");
        var expSub = c.Sub("EXPECTED");
        var expected = expSub != null && !expSub.Has("EQUAL") ? expSub.Tokens.Where(t => t.Kind == TokenKind.Number).Select(t => t.Number).ToList() : null;
        var stat = new PivotTable("Test Statistics");
        stat.Headers(vars.Select(v => v.DisplayName).ToArray());
        var chiCells = new List<Cell>(); var dfCells = new List<Cell>(); var pCells = new List<Cell>();
        var notes = new List<string>();
        char fn = 'a';
        foreach (var v in vars)
        {
            var groups = rows.Where(r => !s.IsMissing(v, r)).GroupBy(r => Num(s, v, r)).OrderBy(gr => gr.Key)
                .Select(gr => (Value: gr.Key, N: gr.Sum(s.Weight))).ToList();
            double n = groups.Sum(x => x.N);
            var exp = expected != null && expected.Count == groups.Count
                ? expected.Select(e => e / expected.Sum() * n).ToList()
                : groups.Select(_ => n / groups.Count).ToList();
            var t = p.Add(new PivotTable(v.DisplayName));
            t.Headers("Observed N", "Expected N", "Residual");
            double chi = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                chi += M.Pow(groups[i].N - exp[i], 2) / exp[i];
                t.AddRow(Session.FormatValue(v, groups[i].Value), Cell.Count(groups[i].N), Cell.Num(exp[i], 1), Cell.Num(groups[i].N - exp[i], 1));
            }
            t.AddRow("Total", Cell.Count(n), Cell.Empty, Cell.Empty);
            int df = groups.Count - 1;
            int low = exp.Count(e => e < 5);
            chiCells.Add(Cell.Num(chi, 3).WithMarker(fn.ToString()));
            dfCells.Add(Cell.Count(df));
            pCells.Add(Cell.Sig(df > 0 ? 1 - ChiSquared.CDF(df, chi) : double.NaN));
            notes.Add($"{fn}. {low} cells ({100.0 * low / groups.Count:0.0}%) have expected frequencies less than 5. The minimum expected cell frequency is {exp.DefaultIfEmpty(0).Min():0.0}.");
            fn++;
        }
        stat.AddRow("Chi-Square", chiCells.ToArray());
        stat.AddRow("df", dfCells.ToArray());
        stat.AddRow("Asymp. Sig.", pCells.ToArray());
        stat.Footnotes.AddRange(notes);
        p.Add(stat);
    }

    private static void Binomial(Session s, Subcommand sub, IReadOnlyList<int> rows, OutputProcedure p)
    {
        var tokens = sub.Tokens.ToList();
        double testProp = 0.5;
        if (tokens.Count > 2 && tokens[0].IsPunct("(") && tokens[1].Kind == TokenKind.Number)
        {
            testProp = tokens[1].Number;
            tokens = tokens.Skip(3).ToList();
            if (tokens.Count > 0 && tokens[0].IsPunct("=")) tokens = tokens.Skip(1).ToList();
        }
        var vars = VarList.Resolve(s.Dataset, tokens);
        var t = p.Add(new PivotTable("Binomial Test") { RowLabelLevels = 2 });
        t.Headers("Category", "N", "Observed Prop.", "Test Prop.", testProp == 0.5 ? "Exact Sig. (2-tailed)" : "Exact Sig. (1-tailed)");
        foreach (var v in vars)
        {
            var cats = Categories(s, v, rows);
            if (cats.Count != 2) { p.Warn($"Binomial Test: {v.Name} does not have exactly two categories."); continue; }
            double n1 = rows.Where(r => !s.IsMissing(v, r) && Key(s, v, r).Equals(KeyOf(cats[0]))).Sum(s.Weight);
            double n2 = rows.Where(r => !s.IsMissing(v, r) && Key(s, v, r).Equals(KeyOf(cats[1]))).Sum(s.Weight);
            int n = (int)M.Round(n1 + n2), k = (int)M.Round(n1);
            double pv;
            if (testProp == 0.5)
            {
                int kk = M.Min(k, n - k);
                pv = M.Min(1, 2 * MathNet.Numerics.Distributions.Binomial.CDF(0.5, n, kk));
            }
            else pv = k <= n * testProp ? MathNet.Numerics.Distributions.Binomial.CDF(testProp, n, k) : 1 - MathNet.Numerics.Distributions.Binomial.CDF(testProp, n, k - 1);
            t.AddRow([v.DisplayName, "Group 1"], cats[0].Label, Cell.Count(n1), Cell.Num(n1 / n, 2), Cell.Num(testProp, 2), Cell.Sig(pv)).GroupStart = true;
            t.AddRow(["", "Group 2"], cats[1].Label, Cell.Count(n2), Cell.Num(n2 / n, 2), Cell.Empty, Cell.Empty);
            t.AddRow(["", "Total"], Cell.Empty, Cell.Count(n), Cell.Num(1, 2), Cell.Empty, Cell.Empty);
        }
    }

    private static void OneSampleKs(Session s, Subcommand sub, IReadOnlyList<int> rows, OutputProcedure p)
    {
        var tokens = sub.Tokens.ToList();
        if (tokens.Count > 0 && tokens[0].IsPunct("(")) tokens = tokens.SkipWhile(t => !t.IsPunct(")")).Skip(1).ToList();
        if (tokens.Count > 0 && tokens[0].IsPunct("=")) tokens = tokens.Skip(1).ToList();
        var vars = VarList.Resolve(s.Dataset, tokens);
        RequireNumeric(vars, "NPAR TESTS");
        var t = p.Add(new PivotTable("One-Sample Kolmogorov-Smirnov Test") { RowLabelLevels = 2 });
        t.Headers(vars.Select(v => v.DisplayName).ToArray());
        var data = vars.Select(v => Values(s, v, rows).OrderBy(x => x).ToArray()).ToList();
        var mom = data.Select(d => new Moments(d)).ToList();
        var ks = data.Select(d =>
        {
            int n = d.Length;
            var m = new Moments(d);
            double pos = 0, neg = 0;
            for (int i = 0; i < n; i++)
            {
                double f = Normal.CDF(m.Mean, m.StdDev, d[i]);
                if (i + 1 < n && d[i + 1] == d[i]) continue; // evaluate the empirical CDF after ties
                pos = M.Max(pos, (i + 1.0) / n - f);
                int first = i; while (first > 0 && d[first - 1] == d[i]) first--;
                neg = M.Min(neg, (double)first / n - f);
            }
            var (_, pl) = NormalityTests.Lilliefors(d);
            return (Abs: M.Max(pos, -neg), Pos: pos, Neg: neg, P: pl);
        }).ToList();
        t.AddRow(["N", ""], data.Select(d => Cell.Count(d.Length)).ToArray());
        t.AddRow(["Normal Parameters(a,b)", "Mean"], mom.Select((m, i) => Cell.Num(m.Mean, Dec(vars[i], 2))).ToArray()).GroupStart = true;
        t.AddRow(["", "Std. Deviation"], mom.Select((m, i) => Cell.Num(m.StdDev, Dec(vars[i], 3))).ToArray());
        t.AddRow(["Most Extreme Differences", "Absolute"], ks.Select(k => Cell.Num(k.Abs, 3)).ToArray()).GroupStart = true;
        t.AddRow(["", "Positive"], ks.Select(k => Cell.Num(k.Pos, 3)).ToArray());
        t.AddRow(["", "Negative"], ks.Select(k => Cell.Num(k.Neg, 3)).ToArray());
        t.AddRow(["Test Statistic", ""], ks.Select(k => Cell.Num(k.Abs, 3)).ToArray()).GroupStart = true;
        t.AddRow(["Asymp. Sig. (2-tailed)(c)", ""], ks.Select(k => k.P >= 0.2 ? Cell.Sig(0.2).WithMarker("d") : Cell.Sig(k.P)).ToArray());
        t.Footnotes.AddRange(["a. Test distribution is Normal.", "b. Calculated from data.", "c. Lilliefors Significance Correction."]);
        if (ks.Any(k => k.P >= 0.2)) t.Footnotes.Add("d. This is a lower bound of the true significance.");
    }

    // ---- two / k independent samples ------------------------------------------------------------

    private static (List<Variable> Tests, Variable Group, double Lo, double Hi) ParseGroups(Session s, Subcommand sub, string test)
    {
        var tokens = sub.Tokens;
        int pos = 0;
        var tests = VarList.Resolve(s.Dataset, tokens, ref pos);
        if (pos >= tokens.Count || !tokens[pos].Is("BY")) throw new SyntaxException($"{test}: expected test variables BY grouping variable(lo hi).");
        var gv = s.Dataset.Find(tokens[pos + 1].Text) ?? throw new SyntaxException($"Variable {tokens[pos + 1].Text} does not exist.");
        var nums = tokens.Skip(pos + 2).Where(t => t.Kind == TokenKind.Number).Select(t => t.Number).ToList();
        if (nums.Count < 2) throw new SyntaxException($"{test}: the grouping variable needs two values, e.g. group(1 2).");
        RequireNumeric(tests.Append(gv), test);
        return (tests, gv, nums[0], nums[1]);
    }

    private static void MannWhitney(Session s, Subcommand sub, IReadOnlyList<int> rows, OutputProcedure p)
    {
        var (tests, gv, g1, g2) = ParseGroups(s, sub, "M-W");
        var ranksT = p.Add(new PivotTable("Ranks") { RowLabelLevels = 2 });
        ranksT.CornerLabels.AddRange(["", gv.DisplayName]);
        ranksT.Headers("N", "Mean Rank", "Sum of Ranks");
        var stat = new PivotTable("Test Statistics(a)");
        stat.Headers(tests.Select(v => v.DisplayName).ToArray());
        var uC = new List<Cell>(); var wC = new List<Cell>(); var zC = new List<Cell>(); var pC = new List<Cell>();
        foreach (var v in tests)
        {
            var a = Values(s, v, rows.Where(r => !s.IsMissing(gv, r) && Num(s, gv, r) == g1));
            var b = Values(s, v, rows.Where(r => !s.IsMissing(gv, r) && Num(s, gv, r) == g2));
            var all = a.Concat(b).ToList();
            var ranks = CorrelationProcedures.Ranks(all);
            double r1 = ranks.Take(a.Count).Sum(), r2 = ranks.Skip(a.Count).Sum();
            double n1 = a.Count, n2 = b.Count, n = n1 + n2;
            double u1 = r1 - n1 * (n1 + 1) / 2;
            double u = M.Min(u1, n1 * n2 - u1);
            double w = u == u1 ? r1 : r2;
            double ties = all.GroupBy(x => x).Sum(gr => M.Pow(gr.Count(), 3) - gr.Count());
            double sd = M.Sqrt(n1 * n2 / (n * (n - 1)) * ((n * n * n - n) / 12 - ties / 12));
            double z = (u - n1 * n2 / 2) / sd;
            ranksT.AddRow([v.DisplayName, Session.FormatValue(gv, g1)], Cell.Count(n1), Cell.Num(r1 / n1, 2), Cell.Num(r1, 2)).GroupStart = true;
            ranksT.AddRow(["", Session.FormatValue(gv, g2)], Cell.Count(n2), Cell.Num(r2 / n2, 2), Cell.Num(r2, 2));
            ranksT.AddRow(["", "Total"], Cell.Count(n), Cell.Empty, Cell.Empty);
            uC.Add(Cell.Num(u, 3)); wC.Add(Cell.Num(w, 3)); zC.Add(Cell.Num(z, 3)); pC.Add(Cell.Sig(2 * Normal.CDF(0, 1, -M.Abs(z))));
        }
        stat.AddRow("Mann-Whitney U", uC.ToArray());
        stat.AddRow("Wilcoxon W", wC.ToArray());
        stat.AddRow("Z", zC.ToArray());
        stat.AddRow("Asymp. Sig. (2-tailed)", pC.ToArray());
        stat.Footnotes.Add($"a. Grouping Variable: {gv.DisplayName}");
        p.Add(stat);
    }

    private static void KruskalWallis(Session s, Subcommand sub, IReadOnlyList<int> rows, OutputProcedure p)
    {
        var (tests, gv, lo, hi) = ParseGroups(s, sub, "K-W");
        var ranksT = p.Add(new PivotTable("Ranks") { RowLabelLevels = 2 });
        ranksT.CornerLabels.AddRange(["", gv.DisplayName]);
        ranksT.Headers("N", "Mean Rank");
        var stat = new PivotTable("Test Statistics(a,b)");
        stat.Headers(tests.Select(v => v.DisplayName).ToArray());
        var hC = new List<Cell>(); var dC = new List<Cell>(); var pC = new List<Cell>();
        foreach (var v in tests)
        {
            var groupRows = rows.Where(r => !s.IsMissing(gv, r) && Num(s, gv, r) >= lo && Num(s, gv, r) <= hi && !s.IsMissing(v, r))
                .GroupBy(r => Num(s, gv, r)).OrderBy(gr => gr.Key).ToList();
            var values = groupRows.Select(gr => (Key: gr.Key, X: Values(s, v, gr))).ToList();
            var all = values.SelectMany(x => x.X).ToList();
            var ranks = CorrelationProcedures.Ranks(all);
            double n = all.Count, h = 0;
            int offset = 0;
            bool first = true;
            foreach (var (key, x) in values)
            {
                double rs = ranks.Skip(offset).Take(x.Count).Sum();
                h += rs * rs / x.Count;
                ranksT.AddRow([first ? v.DisplayName : "", Session.FormatValue(gv, key)], Cell.Count(x.Count), Cell.Num(rs / x.Count, 2)).GroupStart = first;
                first = false;
                offset += x.Count;
            }
            ranksT.AddRow(["", "Total"], Cell.Count(n), Cell.Empty);
            h = 12 / (n * (n + 1)) * h - 3 * (n + 1);
            double ties = all.GroupBy(x => x).Sum(gr => M.Pow(gr.Count(), 3) - gr.Count());
            h /= 1 - ties / (n * n * n - n);
            int df = values.Count - 1;
            hC.Add(Cell.Num(h, 3)); dC.Add(Cell.Count(df)); pC.Add(Cell.Sig(1 - ChiSquared.CDF(df, h)));
        }
        stat.AddRow("Kruskal-Wallis H", hC.ToArray());
        stat.AddRow("df", dC.ToArray());
        stat.AddRow("Asymp. Sig.", pC.ToArray());
        stat.Footnotes.AddRange(["a. Kruskal Wallis Test", $"b. Grouping Variable: {gv.DisplayName}"]);
        p.Add(stat);
    }

    // ---- related samples ------------------------------------------------------------------------

    private static List<(Variable A, Variable B)> Pairs(Session s, Subcommand sub)
    {
        var tokens = sub.Tokens;
        int pos = 0;
        var left = VarList.Resolve(s.Dataset, tokens, ref pos);
        var right = new List<Variable>();
        if (pos < tokens.Count && tokens[pos].Is("WITH")) { pos++; right = VarList.Resolve(s.Dataset, tokens, ref pos); }
        bool paired = tokens.Any(t => t.Is("PAIRED"));
        var pairs = new List<(Variable, Variable)>();
        if (right.Count == 0) { for (int i = 0; i < left.Count; i++) for (int j = i + 1; j < left.Count; j++) pairs.Add((left[i], left[j])); }
        else if (paired) pairs.AddRange(left.Zip(right));
        else foreach (var a in left) foreach (var b in right) pairs.Add((a, b));
        RequireNumeric(pairs.SelectMany(x => new[] { x.Item1, x.Item2 }), "NPAR TESTS");
        return pairs;
    }

    private static void Wilcoxon(Session s, Subcommand sub, IReadOnlyList<int> rows, OutputProcedure p)
    {
        var pairs = Pairs(s, sub);
        var ranksT = p.Add(new PivotTable("Ranks") { RowLabelLevels = 2 });
        ranksT.Headers("N", "Mean Rank", "Sum of Ranks");
        var stat = new PivotTable("Test Statistics(a)");
        stat.Headers(pairs.Select(x => $"{x.B.DisplayName} - {x.A.DisplayName}").ToArray());
        var zC = new List<Cell>(); var pC = new List<Cell>();
        var notes = new List<string>();
        char fn = 'a';
        foreach (var (a, b) in pairs)
        {
            var diffs = Listwise(s, rows, [a, b]).SelectMany(r => Enumerable.Repeat(Num(s, b, r) - Num(s, a, r), (int)M.Round(s.Weight(r)))).ToList();
            var nz = diffs.Where(d => d != 0).ToList();
            var ranks = CorrelationProcedures.Ranks(nz.Select(M.Abs).ToList());
            double sumNeg = 0, sumPos = 0; int nNeg = 0, nPos = 0;
            for (int i = 0; i < nz.Count; i++) { if (nz[i] < 0) { sumNeg += ranks[i]; nNeg++; } else { sumPos += ranks[i]; nPos++; } }
            int ties0 = diffs.Count - nz.Count;
            double n = nz.Count;
            double tieCorr = nz.Select(M.Abs).GroupBy(x => x).Sum(gr => M.Pow(gr.Count(), 3) - gr.Count());
            double t = M.Min(sumNeg, sumPos);
            double z = (t - n * (n + 1) / 4) / M.Sqrt(n * (n + 1) * (2 * n + 1) / 24 - tieCorr / 48);
            string label = $"{b.DisplayName} - {a.DisplayName}";
            char na = fn++, pb = fn++, tc = fn++;
            ranksT.AddRow([label, "Negative Ranks"], Cell.Count(nNeg).WithMarker(na.ToString()), Cell.Num(nNeg > 0 ? sumNeg / nNeg : double.NaN, 2), Cell.Num(sumNeg, 2)).GroupStart = true;
            ranksT.AddRow(["", "Positive Ranks"], Cell.Count(nPos).WithMarker(pb.ToString()), Cell.Num(nPos > 0 ? sumPos / nPos : double.NaN, 2), Cell.Num(sumPos, 2));
            ranksT.AddRow(["", "Ties"], Cell.Count(ties0).WithMarker(tc.ToString()), Cell.Empty, Cell.Empty);
            ranksT.AddRow(["", "Total"], Cell.Count(diffs.Count), Cell.Empty, Cell.Empty);
            ranksT.Footnotes.AddRange([$"{na}. {b.DisplayName} < {a.DisplayName}", $"{pb}. {b.DisplayName} > {a.DisplayName}", $"{tc}. {b.DisplayName} = {a.DisplayName}"]);
            zC.Add(Cell.Num(z, 3).WithMarker("b"));
            pC.Add(Cell.Sig(2 * Normal.CDF(0, 1, -M.Abs(z))));
            notes.Add(sumNeg <= sumPos ? "b. Based on negative ranks." : "b. Based on positive ranks.");
        }
        stat.AddRow("Z", zC.ToArray());
        stat.AddRow("Asymp. Sig. (2-tailed)", pC.ToArray());
        stat.Footnotes.Add("a. Wilcoxon Signed Ranks Test");
        stat.Footnotes.AddRange(notes.Distinct());
        p.Add(stat);
    }

    private static void SignTest(Session s, Subcommand sub, IReadOnlyList<int> rows, OutputProcedure p)
    {
        var pairs = Pairs(s, sub);
        var freq = p.Add(new PivotTable("Frequencies") { RowLabelLevels = 2 });
        freq.Headers("N");
        var stat = new PivotTable("Test Statistics(a)");
        stat.Headers(pairs.Select(x => $"{x.B.DisplayName} - {x.A.DisplayName}").ToArray());
        var cells = new List<Cell>();
        foreach (var (a, b) in pairs)
        {
            var diffs = Listwise(s, rows, [a, b]).SelectMany(r => Enumerable.Repeat(Num(s, b, r) - Num(s, a, r), (int)M.Round(s.Weight(r)))).ToList();
            int neg = diffs.Count(d => d < 0), pos = diffs.Count(d => d > 0), ties = diffs.Count(d => d == 0);
            string label = $"{b.DisplayName} - {a.DisplayName}";
            freq.AddRow([label, "Negative Differences"], Cell.Count(neg)).GroupStart = true;
            freq.AddRow(["", "Positive Differences"], Cell.Count(pos));
            freq.AddRow(["", "Ties"], Cell.Count(ties));
            freq.AddRow(["", "Total"], Cell.Count(diffs.Count));
            int n = neg + pos, k = M.Min(neg, pos);
            cells.Add(Cell.Sig(n == 0 ? 1 : M.Min(1, 2 * MathNet.Numerics.Distributions.Binomial.CDF(0.5, n, k))));
        }
        stat.AddRow("Exact Sig. (2-tailed)", cells.ToArray());
        stat.Footnotes.Add("a. Sign Test");
        p.Add(stat);
    }

    private static void Friedman(Session s, Subcommand sub, IReadOnlyList<int> rows, OutputProcedure p)
    {
        var vars = VarList.Resolve(s.Dataset, sub.Tokens);
        RequireNumeric(vars, "NPAR TESTS");
        int k = vars.Count;
        if (k < 2) throw new SyntaxException("FRIEDMAN: at least two variables are required.");
        var cases = Listwise(s, rows, vars).SelectMany(r => Enumerable.Repeat(r, (int)M.Round(s.Weight(r)))).ToList();
        var rankSums = new double[k];
        double tieSum = 0;
        foreach (int r in cases)
        {
            var x = vars.Select(v => Num(s, v, r)).ToList();
            var rk = CorrelationProcedures.Ranks(x);
            for (int j = 0; j < k; j++) rankSums[j] += rk[j];
            tieSum += x.GroupBy(v => v).Sum(gr => M.Pow(gr.Count(), 3) - gr.Count());
        }
        double n = cases.Count;
        double chi = 12 * rankSums.Sum(rs => rs * rs) / (n * k * (k + 1)) - 3 * n * (k + 1);
        chi /= 1 - tieSum / (n * (k * k * k - k));
        var ranksT = p.Add(new PivotTable("Ranks"));
        ranksT.Headers("Mean Rank");
        for (int j = 0; j < k; j++) ranksT.AddRow(vars[j].DisplayName, Cell.Num(rankSums[j] / n, 2));
        var stat = p.Add(new PivotTable("Test Statistics(a)"));
        stat.Headers("");
        stat.AddRow("N", Cell.Count(n));
        stat.AddRow("Chi-Square", Cell.Num(chi, 3));
        stat.AddRow("df", Cell.Count(k - 1));
        stat.AddRow("Asymp. Sig.", Cell.Sig(1 - ChiSquared.CDF(k - 1, chi)));
        stat.Footnotes.Add("a. Friedman Test");
    }

    // ---- RELIABILITY ----------------------------------------------------------------------------

    private static void Reliability(Session s, Command c, OutputProcedure p)
    {
        var vars = VarList.Resolve(s.Dataset, c.VariablesSpec());
        if (vars.Count < 2) throw new SyntaxException("RELIABILITY: at least two items are required.");
        RequireNumeric(vars, "RELIABILITY");
        var statSub = c.Sub("STATISTICS");
        bool descriptive = statSub?.Has("DESCRIPTIVE") == true;
        bool scale = statSub?.Has("SCALE") == true;
        bool total = c.Sub("SUMMARY")?.Has("TOTAL") == true || c.Sub("SUMMARY")?.Has("ALL") == true;
        string scaleName = c.Sub("SCALE")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.String).Text ?? "ALL VARIABLES";

        ForEachGroup(s, p, g =>
        {
            p.Add(new OutputText("Scale", $"Scale: {scaleName}", OutputTextKind.Note));
            var rows = Listwise(s, g.Rows, vars);
            double totalW = SumW(s, g.Rows), valid = rows.Sum(s.Weight);
            var cps = p.Add(new PivotTable("Case Processing Summary") { RowLabelLevels = 2 });
            cps.Headers("N", "%");
            cps.AddRow(["Cases", "Valid"], Cell.Count(valid), Cell.Num(100 * valid / totalW, 1));
            cps.AddRow(["", "Excluded(a)"], Cell.Count(totalW - valid), Cell.Num(100 * (totalW - valid) / totalW, 1));
            cps.AddRow(["", "Total"], Cell.Count(totalW), Cell.Num(100, 1));
            cps.Footnotes.Add("a. Listwise deletion based on all variables in the procedure.");

            int k = vars.Count;
            var items = vars.Select(v => { var m = new Moments(); foreach (int r in rows) m.Add(Num(s, v, r), s.Weight(r)); return m; }).ToList();
            var sum = new Moments();
            foreach (int r in rows) sum.Add(vars.Sum(v => Num(s, v, r)), s.Weight(r));
            double alpha = k / (k - 1.0) * (1 - items.Sum(m => m.Variance) / sum.Variance);
            // Standardized alpha from the mean inter-item correlation.
            var cors = new List<double>();
            for (int i = 0; i < k; i++)
                for (int j = i + 1; j < k; j++)
                    cors.Add(CorrelationProcedures.Pearson(rows.Select(r => (Num(s, vars[i], r), Num(s, vars[j], r), s.Weight(r))).ToList()).R);
            double rbar = cors.Average();
            double stdAlpha = k * rbar / (1 + (k - 1) * rbar);

            var rs = p.Add(new PivotTable("Reliability Statistics"));
            rs.Headers("Cronbach's Alpha", "Cronbach's Alpha Based on Standardized Items", "N of Items");
            rs.AddRow("", Cell.Num(alpha, 3), Cell.Num(stdAlpha, 3), Cell.Count(k));

            if (descriptive)
            {
                var it = p.Add(new PivotTable("Item Statistics"));
                it.Headers("Mean", "Std. Deviation", "N");
                for (int i = 0; i < k; i++) it.AddRow(vars[i].DisplayName, Cell.Num(items[i].Mean, 4), Cell.Num(items[i].StdDev, 5), Cell.Count(items[i].W));
            }
            if (total)
            {
                var itt = p.Add(new PivotTable("Item-Total Statistics"));
                itt.Headers("Scale Mean if Item Deleted", "Scale Variance if Item Deleted", "Corrected Item-Total Correlation", "Cronbach's Alpha if Item Deleted");
                for (int i = 0; i < k; i++)
                {
                    var rest = new Moments();
                    var pairs = new List<(double, double, double)>();
                    foreach (int r in rows)
                    {
                        double rv = vars.Where((_, j) => j != i).Sum(v => Num(s, v, r));
                        rest.Add(rv, s.Weight(r));
                        pairs.Add((Num(s, vars[i], r), rv, s.Weight(r)));
                    }
                    double citc = CorrelationProcedures.Pearson(pairs).R;
                    double a2 = (k - 1) / (k - 2.0) * (1 - items.Where((_, j) => j != i).Sum(m => m.Variance) / rest.Variance);
                    itt.AddRow(vars[i].DisplayName, Cell.Num(rest.Mean, 4), Cell.Num(rest.Variance, 3), Cell.Num(citc, 3), Cell.Num(k > 2 ? a2 : double.NaN, 3));
                }
            }
            if (scale)
            {
                var ss = p.Add(new PivotTable("Scale Statistics"));
                ss.Headers("Mean", "Variance", "Std. Deviation", "N of Items");
                ss.AddRow("", Cell.Num(sum.Mean, 4), Cell.Num(sum.Variance, 3), Cell.Num(sum.StdDev, 5), Cell.Count(k));
            }
        });
    }
}
