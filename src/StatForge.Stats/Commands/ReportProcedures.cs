using System.Text;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands;

/// <summary>Case listings and reports: LIST, SUMMARIZE (Case Summaries) and MULT RESPONSE.</summary>
public static class ReportProcedures
{
    public static void RegisterAll()
    {
        Session.Register("LIST", "List", List);
        Session.Register("SUMMARIZE", "Summarize", Summarize);
        Session.Register("MULT RESPONSE", "Multiple Response", MultResponse);
    }

    // ---- LIST -----------------------------------------------------------------------------------

    private static void List(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var spec = c.VariablesSpec();
        var vars = spec.Count == 0 ? ds.Variables.ToList() : VarList.Resolve(ds, spec);
        int from = 1, to = int.MaxValue, by = 1;
        if (c.Sub("CASES") is { } cs)
        {
            var t = cs.Tokens;
            for (int i = 0; i + 1 < t.Count; i++)
            {
                if (t[i].Is("FROM")) from = (int)t[i + 1].Number;
                else if (t[i].Is("TO")) to = (int)t[i + 1].Number;
                else if (t[i].Is("BY")) by = System.Math.Max(1, (int)t[i + 1].Number);
            }
        }
        bool numbered = c.Sub("FORMAT")?.Has("NUMBERED") == true;
        ProcUtil.ForEachGroup(s, p, g =>
        {
            var rows = g.Rows.Where(r => r + 1 >= from && r + 1 <= to && (r + 1 - from) % by == 0).ToList();
            var header = vars.Select(v => v.Name).ToList();
            var cells = rows.Select(r => vars.Select(v => ds.FormatValue(r, ds.IndexOf(v.Name))).ToList()).ToList();
            var widths = header.Select((h, i) => System.Math.Max(h.Length, cells.Select(x => x[i].Length).DefaultIfEmpty(0).Max())).ToList();
            int numWidth = rows.Count == 0 ? 0 : (rows[^1] + 1).ToString().Length;
            var sb = new StringBuilder();
            string Line(IEnumerable<string> parts) => string.Join(" ", parts).TrimEnd();
            sb.AppendLine(Line((numbered ? [new string(' ', numWidth)] : Array.Empty<string>()).Concat(header.Select((h, i) => h.PadLeft(widths[i])))));
            sb.AppendLine();
            for (int k = 0; k < rows.Count; k++)
            {
                var vals = cells[k].Select((x, i) => vars[i].IsString ? x.PadRight(widths[i]) : x.PadLeft(widths[i]));
                sb.AppendLine(Line((numbered ? [(rows[k] + 1).ToString().PadLeft(numWidth)] : Array.Empty<string>()).Concat(vals)));
            }
            sb.AppendLine();
            sb.Append($"Number of cases read:  {rows.Count}    Number of cases listed:  {rows.Count}");
            p.Add(new OutputText("List", sb.ToString()));
        });
    }

    // ---- SUMMARIZE ------------------------------------------------------------------------------

    private static readonly Dictionary<string, string> CellNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["COUNT"] = "N", ["MEAN"] = "Mean", ["MEDIAN"] = "Median", ["SUM"] = "Sum", ["MIN"] = "Minimum", ["MAX"] = "Maximum",
        ["RANGE"] = "Range", ["STDDEV"] = "Std. Deviation", ["VARIANCE"] = "Variance", ["SEMEAN"] = "Std. Error of Mean",
        ["FIRST"] = "First", ["LAST"] = "Last", ["NPCT"] = "% of Total N",
    };

    private static void Summarize(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var tables = c.Sub("TABLES")?.Tokens ?? throw new SyntaxException("SUMMARIZE: the TABLES subcommand is required.");
        int pos = 0;
        var vars = VarList.Resolve(ds, tables, ref pos);
        var by = new List<Variable>();
        while (pos < tables.Count && tables[pos].Is("BY"))
        {
            pos++;
            by.AddRange(VarList.Resolve(ds, tables, ref pos));
        }
        if (vars.Count == 0) throw new SyntaxException("SUMMARIZE: TABLES needs at least one variable.");

        var fmt = c.Sub("FORMAT");
        bool list = fmt != null && (fmt.Has("LIST") || fmt.Has("VALIDLIST"));
        bool validOnly = fmt?.Has("VALIDLIST") == true;
        bool caseNum = fmt?.Has("CASENUM") == true;
        bool total = fmt?.Has("NOTOTAL") != true;
        int limit = (int?)(fmt?.Tokens.SkipWhile(t => !t.Is("LIMIT")).Skip(2).FirstOrDefault().Number) is int l and > 0 ? l : int.MaxValue;
        var cells = c.Sub("CELLS")?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToList() ?? ["COUNT"];
        if (cells.Contains("NONE")) cells.Clear();
        foreach (var x in cells)
            if (!CellNames.ContainsKey(x)) throw new SyntaxException($"SUMMARIZE: statistic {x} is not supported.");
        string title = c.Sub("TITLE")?.Tokens.FirstOrDefault(t => t.Kind == TokenKind.String).Text ?? "Case Summaries";

        ProcUtil.ForEachGroup(s, p, g =>
        {
            var rows = g.Rows.Where(r => by.All(b => !s.IsMissing(b, r))).ToList();
            double totalW = ProcUtil.SumW(s, g.Rows);

            // Case Processing Summary: Included / Excluded per variable.
            var cps = p.Add(new PivotTable("Case Processing Summary"));
            cps.HeaderRow(new HeaderCell("Cases", 6));
            cps.HeaderRow(new HeaderCell("Included", 2), new HeaderCell("Excluded", 2), new HeaderCell("Total", 2));
            cps.Headers("N", "Percent", "N", "Percent", "N", "Percent");
            foreach (var v in vars)
            {
                string label = by.Count == 0 ? v.DisplayName : $"{v.DisplayName}  * {string.Join("  * ", by.Select(b => b.DisplayName))}";
                double inc = rows.Where(r => !s.IsMissing(v, r)).Sum(s.Weight);
                cps.AddRow(label, Cell.Count(inc), ProcUtil.Pct(inc, totalW), Cell.Count(totalW - inc), ProcUtil.Pct(totalW - inc, totalW), Cell.Count(totalW), ProcUtil.Pct(totalW, totalW));
            }
            if (list && limit < int.MaxValue) cps.Footnotes.Add($"a. Limited to first {limit} cases.");

            var t = p.Add(new PivotTable(title + (list && limit < int.MaxValue ? "a" : "")));
            int levels = by.Count + (list ? 1 : 0) + (cells.Count > 0 ? 1 : 0);
            t.RowLabelLevels = System.Math.Max(1, levels);
            t.Headers(vars.Select(v => v.DisplayName).ToArray());

            var groups = rows.GroupBy(r => string.Join("\u0001", by.Select(b => ProcUtil.Key(s, b, r).ToString())))
                .Select(gr => gr.ToList())
                .OrderBy(gr => gr[0], Comparer<int>.Create((a, b2) => CompareBy(s, by, a, b2)))
                .ToList();
            int listed = 0;
            foreach (var gr in groups)
            {
                var groupLabels = by.Select(b => ProcUtil.CategoryOf(s, b, gr[0]).Label).ToList();
                bool firstRow = true;
                List<string> Labels(params string[] rest)
                {
                    var l = (firstRow ? groupLabels : groupLabels.Select(_ => "")).Concat(rest).ToList();
                    firstRow = false;
                    return l;
                }
                if (list)
                {
                    int k = 0;
                    foreach (int r in gr)
                    {
                        if (validOnly && vars.Any(v => s.IsMissing(v, r))) continue;
                        if (listed >= limit) break;
                        listed++;
                        k++;
                        var labels = Labels(caseNum ? (r + 1).ToString() : k.ToString());
                        if (cells.Count > 0) labels.Add("");
                        t.AddRow(labels, vars.Select(v => Cell.Of(s.StringValue(v, r))).ToArray());
                    }
                }
                AddStats(s, t, vars, gr, cells, totalW, () => Labels(list ? ["Total"] : []), by.Count > 0 || list);
            }
            if (total && by.Count > 0)
            {
                bool first = true;
                AddStats(s, t, vars, rows, cells, totalW, () =>
                {
                    var l = new List<string> { first ? "Total" : "" };
                    l.AddRange(Enumerable.Repeat("", by.Count - 1 + (list ? 1 : 0)));
                    first = false;
                    return l;
                }, true).ForEach(r => r.GroupStart = false);
                if (t.Rows.Count > 0 && cells.Count > 0) t.Rows[^cells.Count].GroupStart = true;
            }
            if (list && limit < int.MaxValue) t.Footnotes.Add($"a. Limited to first {limit} cases.");
        });
    }

    private static int CompareBy(Session s, List<Variable> by, int a, int b)
    {
        foreach (var v in by)
        {
            int c = ProcUtil.CategoryOf(s, v, a).CompareTo(ProcUtil.CategoryOf(s, v, b));
            if (c != 0) return c;
        }
        return 0;
    }

    private static List<PivotRow> AddStats(Session s, PivotTable t, List<Variable> vars, List<int> rows, List<string> cells, double totalW,
        Func<List<string>> labels, bool hasPrefix)
    {
        var added = new List<PivotRow>();
        foreach (var stat in cells)
        {
            var l = hasPrefix ? labels() : [];
            l.Add(CellNames[stat]);
            var row = t.AddRow(l, vars.Select(v => Stat(s, v, rows, stat, totalW)).ToArray());
            added.Add(row);
        }
        if (added.Count > 0) added[0].GroupStart = true;
        return added;
    }

    private static Cell Stat(Session s, Variable v, List<int> rows, string stat, double totalW)
    {
        var valid = rows.Where(r => !s.IsMissing(v, r)).ToList();
        double n = valid.Sum(s.Weight);
        switch (stat)
        {
            case "COUNT": return Cell.Count(n);
            case "NPCT": return ProcUtil.Pct(n, totalW);
            case "FIRST": return valid.Count == 0 ? Cell.Of(".") : Cell.Of(s.StringValue(v, valid[0]));
            case "LAST": return valid.Count == 0 ? Cell.Of(".") : Cell.Of(s.StringValue(v, valid[^1]));
        }
        if (v.IsString || valid.Count == 0) return Cell.Of(valid.Count == 0 ? "." : "");
        var x = valid.Select(r => s.Dataset.GetNumeric(v)[r]).ToArray();
        var w = valid.Select(s.Weight).ToArray();
        double mean = x.Zip(w, (a, b) => a * b).Sum() / n;
        double var = n > 1 ? x.Zip(w, (a, b) => b * (a - mean) * (a - mean)).Sum() / (n - 1) : double.NaN;
        int dec = ProcUtil.Dec(v, 2);
        return stat switch
        {
            "MEAN" => Cell.Num(mean, dec),
            "SUM" => Cell.Num(x.Zip(w, (a, b) => a * b).Sum(), v.Decimals),
            "MIN" => Cell.Num(x.Min(), v.Decimals),
            "MAX" => Cell.Num(x.Max(), v.Decimals),
            "RANGE" => Cell.Num(x.Max() - x.Min(), v.Decimals),
            "MEDIAN" => Cell.Num(MathNet.Numerics.Statistics.Statistics.Median(x), dec),
            "STDDEV" => Cell.Num(System.Math.Sqrt(var), dec + 1),
            "VARIANCE" => Cell.Num(var, dec + 1),
            "SEMEAN" => Cell.Num(System.Math.Sqrt(var / n), dec + 1),
            _ => Cell.Of(""),
        };
    }

    // ---- MULT RESPONSE --------------------------------------------------------------------------

    /// <summary>A multiple-response set or an elementary variable used in MULT RESPONSE tables.</summary>
    private sealed class Item
    {
        public required string Name { get; init; }
        public required string Label { get; init; }
        public bool IsDichotomy { get; init; }
        public bool IsGroup { get; init; }
        public double CountedValue { get; init; }
        public required List<Variable> Vars { get; init; }
        public required List<(double Key, string Label)> Categories { get; init; }
        public double Lo { get; init; } = double.NegativeInfinity;
        public double Hi { get; init; } = double.PositiveInfinity;

        /// <summary>Category keys present in a case (a key repeats when several variables have that value).</summary>
        public IEnumerable<double> Responses(Session s, int r)
        {
            for (int i = 0; i < Vars.Count; i++)
            {
                var v = Vars[i];
                if (s.IsMissing(v, r)) continue;
                double d = s.Dataset.GetNumeric(v)[r];
                if (IsDichotomy) { if (d == CountedValue) yield return i; }
                else if (d >= Lo && d <= Hi && d == System.Math.Floor(d)) yield return d;
            }
        }

        public string DisplayName => Label.Length > 0 ? Label : Name;
    }

    private static void MultResponse(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var groups = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        var elementary = new Dictionary<string, (double Lo, double Hi)>(StringComparer.OrdinalIgnoreCase);
        var freqs = new List<string>();
        var tables = new List<(List<string> Rows, List<string> Cols)>();
        var cells = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "COUNT" };
        bool baseResponses = false;
        foreach (var g in Transforms.SlashGroups(c.Raw))
        {
            var a = g.Count > 1 && g[1].IsPunct("=") ? g.Skip(2).ToList() : g.Skip(1).ToList();
            switch (g[0].Text.ToUpperInvariant())
            {
                case "GROUPS": ParseGroups(s, a, groups); break;
                case "VARIABLES": ParseElementary(ds, a, elementary); break;
                case "FREQUENCIES": freqs.AddRange(a.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text)); break;
                case "TABLES":
                {
                    // rows BY cols [BY ...]; extra BY layers are not supported.
                    var parts = new List<List<string>> { new() };
                    foreach (var t in a)
                    {
                        if (t.Is("BY")) parts.Add([]);
                        else if (t.Kind == TokenKind.Identifier) parts[^1].Add(t.Text);
                    }
                    if (parts.Count != 2) throw new SyntaxException("MULT RESPONSE: TABLES must be rows BY columns.");
                    tables.Add((parts[0], parts[1]));
                    break;
                }
                case "CELLS":
                    cells = a.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToHashSet();
                    if (cells.Remove("ALL")) cells.UnionWith(["COUNT", "ROW", "COLUMN", "TOTAL"]);
                    break;
                case "BASE": baseResponses = a.Any(t => t.Is("RESPONSES")); break;
                case "MISSING" or "FORMAT": break;
                default: throw new SyntaxException($"MULT RESPONSE: unknown subcommand {g[0].Text}.");
            }
        }
        if (groups.Count == 0 && elementary.Count == 0) throw new SyntaxException("MULT RESPONSE: GROUPS or VARIABLES is required.");
        if (freqs.Count == 0 && tables.Count == 0) throw new SyntaxException("MULT RESPONSE: FREQUENCIES or TABLES is required.");

        Item Get(string name)
        {
            if (groups.TryGetValue(name, out var it)) return it;
            var v = ds.Find(name) ?? throw new SyntaxException($"MULT RESPONSE: {name} is not a defined group or variable.");
            if (v.IsString) throw new SyntaxException($"MULT RESPONSE: {name} is a string variable.");
            var (lo, hi) = elementary.TryGetValue(name, out var range) ? range : (double.NegativeInfinity, double.PositiveInfinity);
            return new Item
            {
                Name = v.Name, Label = v.Label, Vars = [v], Lo = lo, Hi = hi,
                Categories = Observed(s, [v], lo, hi),
            };
        }

        var rows = s.Groups().SelectMany(g => g.Rows).ToList();
        if (freqs.Count > 0)
        {
            var items = freqs.Select(Get).ToList();
            var cs = p.Add(new PivotTable("Case Summary"));
            cs.HeaderRow(new HeaderCell("Cases", 6));
            cs.HeaderRow(new HeaderCell("Valid", 2), new HeaderCell("Missing", 2), new HeaderCell("Total", 2));
            cs.Headers("N", "Percent", "N", "Percent", "N", "Percent");
            double all = ProcUtil.SumW(s, rows);
            foreach (var it in items)
            {
                double valid = rows.Where(r => it.Responses(s, r).Any()).Sum(s.Weight);
                cs.AddRow(it.Name + (it.IsDichotomy ? "a" : ""), Cell.Count(valid), ProcUtil.Pct(valid, all), Cell.Count(all - valid), ProcUtil.Pct(all - valid, all), Cell.Count(all), ProcUtil.Pct(all, all));
            }
            foreach (var note in DichotomyNotes(items)) cs.Footnotes.Add(note);

            foreach (var it in items)
            {
                var t = p.Add(new PivotTable(it.Name + " Frequencies"));
                t.RowLabelLevels = 2;
                t.HeaderRow(new HeaderCell("Responses", 2), new HeaderCell(""));
                t.Headers("N", "Percent", "Percent of Cases");
                var validRows = rows.Where(r => it.Responses(s, r).Any()).ToList();
                double cases = validRows.Sum(s.Weight);
                var counts = it.Categories.Select(cat => validRows.Sum(r => it.Responses(s, r).Count(k => k == cat.Key) * s.Weight(r))).ToList();
                double responses = counts.Sum();
                for (int i = 0; i < it.Categories.Count; i++)
                    t.AddRow([i == 0 ? it.DisplayName + (it.IsDichotomy ? "a" : "") : "", it.Categories[i].Label],
                        Cell.Count(counts[i]), ProcUtil.Pct(counts[i], responses), ProcUtil.Pct(counts[i], cases));
                t.AddRow(["Total", ""], Cell.Count(responses), ProcUtil.Pct(responses, responses), ProcUtil.Pct(responses, cases)).GroupStart = true;
                foreach (var note in DichotomyNotes([it])) t.Footnotes.Add(note);
            }
        }

        foreach (var (rowNames, colNames) in tables)
            foreach (var rn in rowNames)
                foreach (var cn in colNames)
                    Crosstab(s, p, Get(rn), Get(cn), rows, cells, baseResponses);
    }

    private static IEnumerable<string> DichotomyNotes(IEnumerable<Item> items) =>
        items.Where(i => i.IsDichotomy).Select(i => i.CountedValue).Distinct()
            .Select(v => $"a. Dichotomy group tabulated at value {Session.Fmt(v)}.");

    private static void Crosstab(Session s, OutputProcedure p, Item row, Item col, List<int> rows, HashSet<string> cells, bool baseResponses)
    {
        var valid = rows.Where(r => row.Responses(s, r).Any() && col.Responses(s, r).Any()).ToList();
        int nr = row.Categories.Count, nc = col.Categories.Count;
        var count = new double[nr, nc];
        var rowCases = new double[nr];
        var colCases = new double[nc];
        double totalCases = 0, totalResponses = 0;
        foreach (int r in valid)
        {
            double w = s.Weight(r);
            var rr = row.Responses(s, r).ToList();
            var cr = col.Responses(s, r).ToList();
            totalCases += w;
            for (int i = 0; i < nr; i++)
            {
                int ri = rr.Count(k => k == row.Categories[i].Key);
                if (ri > 0) rowCases[i] += w;
                for (int j = 0; j < nc; j++)
                {
                    int cj = cr.Count(k => k == col.Categories[j].Key);
                    count[i, j] += w * ri * cj;
                    totalResponses += w * ri * cj;
                }
            }
            for (int j = 0; j < nc; j++) if (cr.Contains(col.Categories[j].Key)) colCases[j] += w;
        }
        double[] RowTot() => Enumerable.Range(0, nr).Select(i => baseResponses ? Enumerable.Range(0, nc).Sum(j => count[i, j]) : rowCases[i]).ToArray();
        double[] ColTot() => Enumerable.Range(0, nc).Select(j => baseResponses ? Enumerable.Range(0, nr).Sum(i => count[i, j]) : colCases[j]).ToArray();
        var rowTot = RowTot();
        var colTot = ColTot();
        double grand = baseResponses ? totalResponses : totalCases;

        var stats = new List<string>();
        if (cells.Contains("COUNT")) stats.Add("COUNT");
        if (cells.Contains("ROW")) stats.Add("ROW");
        if (cells.Contains("COLUMN")) stats.Add("COLUMN");
        if (cells.Contains("TOTAL")) stats.Add("TOTAL");
        if (stats.Count == 0) stats.Add("COUNT");
        string StatName(string st) => st switch
        {
            "COUNT" => "Count", "ROW" => $"% within {row.Name}", "COLUMN" => $"% within {col.DisplayName}", _ => "% of Total",
        };

        var t = p.Add(new PivotTable($"{row.Name}*{col.Name} Crosstabulation"));
        t.RowLabelLevels = 3;
        t.HeaderRow(new HeaderCell(col.DisplayName + (col.IsDichotomy ? "a" : ""), nc), new HeaderCell(""));
        t.Headers(col.Categories.Select(x => x.Label).Append("Total").ToArray());
        Cell Fmt(string st, double v, double rTot, double cTot) => st switch
        {
            "COUNT" => Cell.Count(v),
            "ROW" => ProcUtil.Pct(v, rTot),
            "COLUMN" => ProcUtil.Pct(v, cTot),
            _ => ProcUtil.Pct(v, grand),
        };
        for (int i = 0; i < nr; i++)
        {
            for (int k = 0; k < stats.Count; k++)
            {
                var st = stats[k];
                var labels = new List<string> { i == 0 && k == 0 ? row.DisplayName + (row.IsDichotomy ? "a" : "") : "", k == 0 ? row.Categories[i].Label : "", StatName(st) };
                var cellsRow = Enumerable.Range(0, nc).Select(j => Fmt(st, count[i, j], rowTot[i], colTot[j])).Append(Fmt(st, rowTot[i], rowTot[i], grand)).ToArray();
                var pr = t.AddRow(labels, cellsRow);
                if (k == 0 && i > 0) pr.GroupStart = true;
            }
        }
        for (int k = 0; k < stats.Count; k++)
        {
            var st = stats[k];
            if (st == "ROW") continue;
            var pr = t.AddRow([k == 0 ? "Total" : "", "", StatName(st)],
                Enumerable.Range(0, nc).Select(j => Fmt(st, colTot[j], grand, colTot[j])).Append(Fmt(st, grand, grand, grand)).ToArray());
            if (k == 0) pr.GroupStart = true;
        }
        t.Footnotes.Add(baseResponses ? "Percentages and totals are based on responses." : "Percentages and totals are based on respondents.");
        foreach (var note in DichotomyNotes([row, col])) t.Footnotes.Add(note);
    }

    private static void ParseGroups(Session s, List<Token> a, Dictionary<string, Item> groups)
    {
        var ds = s.Dataset;
        int i = 0;
        while (i < a.Count)
        {
            if (a[i].Kind != TokenKind.Identifier || !a[i].Text.StartsWith('$'))
                throw new SyntaxException($"MULT RESPONSE: group names must begin with $ (found '{a[i]}').");
            string name = a[i++].Text;
            string label = "";
            if (i < a.Count && a[i].Kind == TokenKind.String) label = a[i++].Text;
            if (i >= a.Count || !a[i].IsPunct("(")) throw new SyntaxException($"MULT RESPONSE: expected (variables (value)) after {name}.");
            int depth = 0, close = -1;
            for (int j = i; j < a.Count; j++)
            {
                if (a[j].IsPunct("(")) depth++;
                if (a[j].IsPunct(")") && --depth == 0) { close = j; break; }
            }
            if (close < 0) throw new SyntaxException("MULT RESPONSE: unbalanced parentheses in GROUPS.");
            var inner = a.Skip(i + 1).Take(close - i - 1).ToList();
            int open = inner.FindIndex(t => t.IsPunct("("));
            if (open < 1) throw new SyntaxException($"MULT RESPONSE: group {name} needs a value specification, e.g. (1) or (1,5).");
            var vars = VarList.Resolve(ds, inner.Take(open).ToList());
            ProcUtil.RequireNumeric(vars, "MULT RESPONSE");
            var nums = inner.Skip(open + 1).Where(t => t.Kind == TokenKind.Number).Select(t => t.Number).ToList();
            Item item;
            if (nums.Count == 1)
            {
                item = new Item
                {
                    Name = name, Label = label, IsDichotomy = true, IsGroup = true, CountedValue = nums[0], Vars = vars,
                    Categories = vars.Select((v, k) => ((double)k, v.DisplayName)).ToList(),
                };
            }
            else if (nums.Count == 2)
            {
                item = new Item
                {
                    Name = name, Label = label, IsGroup = true, Vars = vars, Lo = nums[0], Hi = nums[1],
                    Categories = Observed(s, vars, nums[0], nums[1]),
                };
            }
            else throw new SyntaxException($"MULT RESPONSE: group {name} needs one value (dichotomy) or a range (categories).");
            groups[name] = item;
            i = close + 1;
        }
    }

    private static void ParseElementary(Dataset ds, List<Token> a, Dictionary<string, (double, double)> elementary)
    {
        int pos = 0;
        while (pos < a.Count)
        {
            var vars = VarList.Resolve(ds, a, ref pos);
            if (vars.Count == 0 || pos >= a.Count || !a[pos].IsPunct("(")) throw new SyntaxException("MULT RESPONSE: VARIABLES needs variable (min, max) pairs.");
            int close = a.FindIndex(pos, t => t.IsPunct(")"));
            var nums = a.Skip(pos + 1).Take(close - pos - 1).Where(t => t.Kind == TokenKind.Number).Select(t => t.Number).ToList();
            if (nums.Count != 2) throw new SyntaxException("MULT RESPONSE: VARIABLES needs a range such as (1,2).");
            foreach (var v in vars) elementary[v.Name] = (nums[0], nums[1]);
            pos = close + 1;
        }
    }

    /// <summary>Integer values in [lo, hi] that occur in any of the variables, labelled with the first variable's value labels.</summary>
    private static List<(double, string)> Observed(Session s, List<Variable> vars, double lo, double hi)
    {
        var values = new SortedSet<double>();
        foreach (var v in vars)
            for (int r = 0; r < s.Dataset.CaseCount; r++)
            {
                if (s.IsMissing(v, r)) continue;
                double d = s.Dataset.GetNumeric(v)[r];
                if (d >= lo && d <= hi && d == System.Math.Floor(d)) values.Add(d);
            }
        return values.Select(d => (d, vars.Select(v => v.ValueLabels.Get(d)).FirstOrDefault(l => l != null) ?? Session.Fmt(d))).ToList();
    }
}
