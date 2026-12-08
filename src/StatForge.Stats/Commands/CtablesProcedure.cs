using System.Globalization;
using System.Text.RegularExpressions;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// CTABLES (custom tables): row BY column BY layer expressions with stacking (+) and nesting (&gt;), categorical [C] and scale [S]
/// variables, count / percentage summaries (COLPCT, ROWPCT, TABLEPCT, SUBTABLEPCT, LAYERPCT, also of sums) and scale statistics
/// (MEAN, MEDIAN, MODE, MINIMUM, MAXIMUM, RANGE, SUM, STDDEV, VARIANCE, SEMEAN, VALIDN, TOTALN, PTILE), /CATEGORIES (order, totals,
/// empty categories, explicit lists), /TITLES, /SLABELS, /VLABELS and /FORMAT EMPTY.
/// </summary>
public static partial class CtablesProcedure
{
    private const string Proc = "CTABLES";

    public static void RegisterAll() => Session.Register("CTABLES", "Custom Tables", Run);

    private sealed record Summary(string Func, double? Arg, string Label, int? Decimals);

    private sealed class VarSpec
    {
        public required Variable Var { get; init; }
        public bool Scale { get; set; }
        public List<Summary>? Summaries { get; set; }
    }

    /// <summary>Category settings from /CATEGORIES.</summary>
    private sealed class CatSpec
    {
        public bool Descending, ByLabel, Total, TotalBefore, IncludeEmpty = true;
        public string TotalLabel = "Total";
        public List<object>? Explicit;
    }

    /// <summary>One category of a categorical variable in a path: an index into its categories, or −1 for the total.</summary>
    private sealed record PathItem(VarSpec V, int Cat);

    // ================================================================ parsing

    [GeneratedRegex(@"^(F|PCT|COMMA|DOLLAR|N|E|NEGPAREN|NEQUAL|PAREN|PCTPAREN|DOT)(\d+)(\.(\d+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex FormatRx();

    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["COUNT"] = "Count", ["COLPCT"] = "Column N %", ["ROWPCT"] = "Row N %", ["TABLEPCT"] = "Table N %", ["SUBTABLEPCT"] = "Subtable N %",
        ["LAYERPCT"] = "Layer N %", ["LAYERROWPCT"] = "Layer Row N %", ["LAYERCOLPCT"] = "Layer Column N %",
        ["MEAN"] = "Mean", ["MEDIAN"] = "Median", ["MODE"] = "Mode", ["MINIMUM"] = "Minimum", ["MAXIMUM"] = "Maximum", ["RANGE"] = "Range",
        ["SUM"] = "Sum", ["STDDEV"] = "Standard Deviation", ["VARIANCE"] = "Variance", ["SEMEAN"] = "Standard Error of Mean",
        ["VALIDN"] = "Valid N", ["TOTALN"] = "Total N", ["MISSING"] = "Missing", ["PTILE"] = "Percentile",
    };

    private static readonly HashSet<string> CountFuncs = new(StringComparer.OrdinalIgnoreCase) { "COUNT", "COLPCT", "ROWPCT", "TABLEPCT", "SUBTABLEPCT", "LAYERPCT", "LAYERROWPCT", "LAYERCOLPCT", "TOTALN", "VALIDN", "MISSING" };

    private static List<Summary> ParseSummaries(List<Token> toks)
    {
        var list = new List<Summary>();
        var parts = new List<List<Token>> { new() };
        foreach (var t in toks) { if (t.IsPunct(",")) parts.Add([]); else parts[^1].Add(t); }
        foreach (var part in parts.Where(x => x.Count > 0))
        {
            if (part[0].Kind != TokenKind.Identifier) throw new SyntaxException($"{Proc}: unexpected \"{part[0].Text}\" in a summary list.");
            string func = part[0].Text.ToUpperInvariant();
            // A dotted suffix (COLPCT.COUNT, ROWPCT.SUM) may come as one identifier or as separate tokens.
            int i = 1;
            if (i < part.Count && part[i].IsPunct(".") && i + 1 < part.Count) { func += "." + part[i + 1].Text.ToUpperInvariant(); i += 2; }
            string baseFunc = func.Split('.')[0];
            string suffix = func.Contains('.') ? func.Split('.')[1] : "";
            if (!Labels.ContainsKey(baseFunc)) throw new SyntaxException($"{Proc}: summary function {func} is not supported yet.");
            double? arg = null;
            string? label = null;
            int? dec = null;
            for (; i < part.Count; i++)
            {
                var t = part[i];
                if (t.Kind == TokenKind.Number && baseFunc == "PTILE" && arg == null) arg = t.Number;
                else if (t.Kind == TokenKind.String) label = t.Text;
                else if (t.Kind == TokenKind.Identifier && FormatRx().Match(t.Text) is { Success: true } fm)
                {
                    dec = fm.Groups[4].Success ? int.Parse(fm.Groups[4].Value, CultureInfo.InvariantCulture) : 0;
                    if (!fm.Groups[4].Success && i + 1 < part.Count && part[i + 1].Kind == TokenKind.Number && part[i + 1].Number < 1)
                    {
                        string frac = part[i + 1].Text.TrimStart('0', '.');
                        dec = frac.Length == 0 ? 0 : int.Parse(frac, CultureInfo.InvariantCulture);
                        i++;
                    }
                }
                else if (t.Kind == TokenKind.Number) { }
                else throw new SyntaxException($"{Proc}: unexpected \"{t.Text}\" in the summary for {func}.");
            }
            if (baseFunc == "PTILE" && arg == null) throw new SyntaxException($"{Proc}: PTILE needs a percentile, as in PTILE 25.");
            string defLabel = baseFunc == "PTILE" ? $"Percentile {arg!.Value.ToString("0.##", CultureInfo.InvariantCulture)}"
                : suffix == "SUM" && baseFunc.EndsWith("PCT") ? Labels[baseFunc].Replace("N %", "Sum %")
                : suffix == "VALIDN" && baseFunc.EndsWith("PCT") ? Labels[baseFunc].Replace("N %", "Valid N %")
                : suffix == "TOTALN" && baseFunc.EndsWith("PCT") ? Labels[baseFunc].Replace("N %", "Total N %")
                : Labels[baseFunc];
            list.Add(new Summary(func, arg, label ?? defLabel, dec));
        }
        return list;
    }

    /// <summary>Splits tokens at a top-level separator (outside brackets and parentheses).</summary>
    private static List<List<Token>> SplitTop(List<Token> toks, Func<Token, bool> sep)
    {
        var parts = new List<List<Token>> { new() };
        int depth = 0;
        foreach (var t in toks)
        {
            if (t.IsPunct("[") || t.IsPunct("(")) depth++;
            if (t.IsPunct("]") || t.IsPunct(")")) depth--;
            if (depth == 0 && sep(t)) { parts.Add([]); continue; }
            parts[^1].Add(t);
        }
        return parts;
    }

    private static List<List<VarSpec>> ParseDimension(Session s, List<Token> toks)
    {
        var chains = new List<List<VarSpec>>();
        foreach (var stack in SplitTop(toks, t => t.IsPunct("+")))
        {
            if (stack.Count == 0) throw new SyntaxException($"{Proc}: an empty term in the table expression.");
            var chain = new List<VarSpec>();
            foreach (var nest in SplitTop(stack, t => t.IsPunct(">")))
            {
                if (nest.Count == 0 || nest[0].Kind != TokenKind.Identifier) throw new SyntaxException($"{Proc}: expected a variable in the table expression.");
                if (nest[0].Text.StartsWith('$')) throw new SyntaxException($"{Proc}: multiple response sets are not supported yet.");
                if (nest.Any(t => t.IsPunct("("))) throw new SyntaxException($"{Proc}: parentheses in table expressions are not supported yet.");
                var v = s.Dataset.Find(nest[0].Text) ?? throw new SyntaxException($"{Proc}: variable {nest[0].Text} does not exist.");
                var spec = new VarSpec { Var = v, Scale = DefaultScale(s, v) };
                // Brackets: [C] / [S] and [summary list].
                int i = 1;
                while (i < nest.Count)
                {
                    if (!nest[i].IsPunct("[")) throw new SyntaxException($"{Proc}: unexpected \"{nest[i].Text}\" after {v.Name}.");
                    int j = i + 1, depth = 1;
                    for (; j < nest.Count; j++) { if (nest[j].IsPunct("[")) depth++; else if (nest[j].IsPunct("]") && --depth == 0) break; }
                    var inner = nest.Skip(i + 1).Take(j - i - 1).ToList();
                    if (inner.Count == 1 && (inner[0].Is("C") || inner[0].Is("S"))) spec.Scale = inner[0].Is("S");
                    else spec.Summaries = ParseSummaries(inner);
                    i = j + 1;
                }
                if (spec.Scale && v.IsString) throw new SyntaxException($"{Proc}: string variable {v.Name} cannot be a scale variable.");
                chain.Add(spec);
            }
            if (chain.Take(chain.Count - 1).Any(x => x.Scale)) throw new SyntaxException($"{Proc}: a scale variable must be the innermost variable of a nesting.");
            chains.Add(chain);
        }
        return chains;
    }

    private static bool DefaultScale(Session s, Variable v)
    {
        if (v.IsString) return false;
        return v.Measure switch
        {
            MeasureLevel.Scale => true,
            MeasureLevel.Nominal or MeasureLevel.Ordinal => false,
            _ => v.ValueLabels.Count == 0 && Enumerable.Range(0, s.Dataset.CaseCount).Select(r => s.Dataset.GetNumeric(v)[r]).Distinct().Count() > 24,
        };
    }

    // ================================================================ run

    private static void Run(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var tables = c.Subs("TABLE").ToList();
        if (tables.Count == 0) throw new SyntaxException($"{Proc}: /TABLE is required.");
        foreach (var name in new[] { "SIGTEST", "COMPARETEST", "CLABELS", "MRSETS", "PCOMPUTE", "PPROPERTIES", "HIDESMALLCOUNTS", "SMISSING", "WEIGHT" })
            if (c.HasSub(name)) p.Warn($"{Proc}: /{name} is not supported yet and was ignored.");

        // Global settings come before the first /TABLE; /CATEGORIES, /TITLES and /SLABELS after a /TABLE apply to it.
        var subs = c.Subcommands.ToList();
        var vlabels = new Dictionary<Variable, string>();
        string defaultVlabel = "DEFAULT";
        foreach (var vl in c.Subs("VLABELS"))
        {
            var toks = vl.Tokens.Where(t => !t.IsPunct("=")).ToList();
            int di = toks.FindIndex(t => t.Is("DISPLAY"));
            string disp = di >= 0 && di + 1 < toks.Count ? toks[di + 1].Text.ToUpperInvariant() : "DEFAULT";
            var vars = VarList.Resolve(ds, toks.Skip(toks.FindIndex(t => t.Is("VARIABLES")) + 1).Take(di < 0 ? toks.Count : di - toks.FindIndex(t => t.Is("VARIABLES")) - 1).ToList());
            foreach (var v in vars) vlabels[v] = disp;
        }
        string emptyText = "0";
        if (c.Sub("FORMAT") is { } fmt)
        {
            int ei = fmt.Tokens.FindIndex(t => t.Is("EMPTY"));
            if (ei >= 0)
            {
                var et = fmt.Tokens.Skip(ei + 1).FirstOrDefault(t => !t.IsPunct("="));
                emptyText = et.Is("BLANK") ? "" : et.Is("ZERO") ? "0" : et.Kind == TokenKind.String ? et.Text : "0";
            }
        }
        bool listwise = c.Sub("MISSING")?.Has("LISTWISE") == true;

        for (int ti = 0; ti < subs.Count; ti++)
        {
            if (!subs[ti].Name.Equals("TABLE", StringComparison.OrdinalIgnoreCase)) continue;
            var local = new List<Subcommand>();
            for (int k = ti + 1; k < subs.Count && !subs[k].Name.Equals("TABLE", StringComparison.OrdinalIgnoreCase); k++) local.Add(subs[k]);
            RunTable(s, p, subs[ti], local, vlabels, defaultVlabel, emptyText, listwise);
        }
    }

    private static void RunTable(Session s, OutputProcedure p, Subcommand table, List<Subcommand> local, Dictionary<Variable, string> vlabels,
        string defaultVlabel, string emptyText, bool listwise)
    {
        var ds = s.Dataset;
        var dims = SplitTop(table.Tokens.Where(t => !t.IsPunct("=")).ToList(), t => t.Is("BY"));
        if (dims.Count > 3) throw new SyntaxException($"{Proc}: a table has at most rows BY columns BY layers.");
        var rowChains = dims[0].Count > 0 ? ParseDimension(s, dims[0]) : [];
        var colChains = dims.Count > 1 && dims[1].Count > 0 ? ParseDimension(s, dims[1]) : [];
        var layerChains = dims.Count > 2 && dims[2].Count > 0 ? ParseDimension(s, dims[2]) : [];
        if (layerChains.SelectMany(x => x).Any(v => v.Scale)) throw new SyntaxException($"{Proc}: layer variables must be categorical.");
        bool rowScale = rowChains.Any(ch => ch[^1].Scale), colScale = colChains.Any(ch => ch[^1].Scale);
        if (rowScale && colScale) throw new SyntaxException($"{Proc}: scale variables in both rows and columns are not supported.");

        // Category settings.
        var catSpecs = new Dictionary<Variable, CatSpec>();
        var allSpecs = rowChains.Concat(colChains).Concat(layerChains).SelectMany(x => x).ToList();
        foreach (var cs in local.Where(x => x.Name.Equals("CATEGORIES", StringComparison.OrdinalIgnoreCase)))
        {
            var toks = cs.Tokens.Where(t => !t.IsPunct("=")).ToList();
            int vi = toks.FindIndex(t => t.Is("VARIABLES"));
            int end = vi + 1;
            while (end < toks.Count && toks[end].Kind == TokenKind.Identifier && !IsCatKeyword(toks[end])) end++;
            var vars = toks.Skip(vi + 1).Take(end - vi - 1).Any(t => t.Is("ALL")) ? allSpecs.Select(x => x.Var).Distinct().ToList() : VarList.Resolve(ds, toks.Skip(vi + 1).Take(end - vi - 1).ToList());
            var spec = new CatSpec();
            for (int i = end; i < toks.Count; i++)
            {
                var t = toks[i];
                string Next() => i + 1 < toks.Count ? toks[++i].Text.ToUpperInvariant() : "";
                if (t.IsPunct("["))
                {
                    spec.Explicit = [];
                    for (i++; i < toks.Count && !toks[i].IsPunct("]"); i++)
                    {
                        if (toks[i].IsPunct(",")) continue;
                        if (toks[i].Kind == TokenKind.Number) spec.Explicit.Add(toks[i].Number);
                        else if (toks[i].Kind == TokenKind.String) spec.Explicit.Add(toks[i].Text);
                        else if (toks[i].Is("OTHERNM") || toks[i].Is("MISSING")) { }
                        else throw new SyntaxException($"{Proc}: only values are supported in an explicit category list.");
                    }
                }
                else if (t.Is("ORDER")) spec.Descending = Next() == "D";
                else if (t.Is("KEY")) spec.ByLabel = Next() == "LABEL";
                else if (t.Is("TOTAL")) spec.Total = Next() == "YES";
                else if (t.Is("LABEL")) spec.TotalLabel = i + 1 < toks.Count ? toks[++i].Text : "Total";
                else if (t.Is("POSITION")) spec.TotalBefore = Next() == "BEFORE";
                else if (t.Is("EMPTY")) spec.IncludeEmpty = Next() == "INCLUDE";
                else if (t.Is("MISSING")) Next();
            }
            foreach (var v in vars) catSpecs[v] = spec;
        }
        var titles = local.FirstOrDefault(x => x.Name.Equals("TITLES", StringComparison.OrdinalIgnoreCase));
        string? Title(string key)
        {
            if (titles == null) return null;
            int i = titles.Tokens.FindIndex(t => t.Is(key));
            if (i < 0) return null;
            var parts = titles.Tokens.Skip(i + 1).Where(t => !t.IsPunct("=")).TakeWhile(t => t.Kind == TokenKind.String).Select(t => t.Text);
            return string.Join("\n", parts);
        }
        var sl = local.FirstOrDefault(x => x.Name.Equals("SLABELS", StringComparison.OrdinalIgnoreCase));
        bool summariesInRows = sl?.Has("ROW") == true;
        bool showSummaryLabels = sl == null || !sl.Tokens.Any(t => t.Is("NO"));

        // Rows used: valid on the layer variables; listwise also on every table variable.
        var rows = Enumerable.Range(0, ds.CaseCount).Where(r => s.IsSelected(r) && s.Weight(r) > 0).ToList();
        if (listwise) rows = rows.Where(r => allSpecs.All(v => !s.IsMissing(v.Var, r))).ToList();

        // Categories and each case's category index (−1: missing or not listed).
        var cats = new Dictionary<Variable, List<Category>>();
        var idx = new Dictionary<Variable, int[]>();
        foreach (var spec in allSpecs.Where(x => !x.Scale).Select(x => x.Var).Distinct())
        {
            var cs = catSpecs.GetValueOrDefault(spec) ?? new CatSpec();
            var valid = rows.Where(r => !s.IsMissing(spec, r)).ToList();
            var list = Categories(s, spec, valid);
            // Value labels with no cases (EMPTY=INCLUDE).
            if (cs.IncludeEmpty && spec.IsNumeric)
                foreach (var (val, lab) in spec.ValueLabels.Numeric)
                    if (!list.Any(k => k.Num == val) && !spec.Missing.IsUserMissing(val)) list.Add(new Category(val, null, lab));
            if (cs.Explicit != null)
                list = cs.Explicit.Select(e => e is double d ? list.FirstOrDefault(k => k.Num == d) ?? new Category(d, null, s.Dataset.Find(spec.Name) is { } vv ? Session.FormatValue(vv, d) : d.ToString(CultureInfo.InvariantCulture))
                                                             : list.FirstOrDefault(k => k.Str?.TrimEnd() == ((string)e).TrimEnd()) ?? new Category(double.NaN, (string)e, (string)e)).ToList();
            else
            {
                list = (cs.ByLabel ? list.OrderBy(k => k.Label, StringComparer.CurrentCulture) : spec.IsString ? list.OrderBy(k => k.Str, StringComparer.Ordinal) : list.OrderBy(k => k.Num)).ToList();
                if (cs.Descending) list.Reverse();
            }
            cats[spec] = list;
            var keys = list.Select(KeyOf).ToList();
            var arr = new int[ds.CaseCount];
            Array.Fill(arr, -1);
            foreach (int r in valid) arr[r] = keys.FindIndex(k => k.Equals(Key(s, spec, r)));
            idx[spec] = arr;
        }
        if (!cats.Any() && !allSpecs.Any()) throw new SyntaxException($"{Proc}: the table has no variables.");

        string VarText(Variable v)
        {
            string mode = vlabels.GetValueOrDefault(v, defaultVlabel);
            return mode switch { "NAME" => v.Name, "BOTH" => $"{v.Name} {v.Label}".Trim(), "NONE" => "", _ => v.DisplayName };
        }

        // Paths of a chain: every combination of categories (with totals where requested).
        List<List<PathItem>> Paths(List<VarSpec> chain)
        {
            var result = new List<List<PathItem>> { new() };
            foreach (var vs in chain.Where(x => !x.Scale))
            {
                var cs = catSpecs.GetValueOrDefault(vs.Var) ?? new CatSpec();
                var opts = Enumerable.Range(0, cats[vs.Var].Count).ToList();
                if (cs.Total) { if (cs.TotalBefore) opts.Insert(0, -1); else opts.Add(-1); }
                result = result.SelectMany(pth => opts.Select(o => pth.Append(new PathItem(vs, o)).ToList())).ToList();
            }
            return result;
        }
        List<string> PathLabels(List<VarSpec> chain, List<PathItem> path)
        {
            var labels = new List<string>();
            foreach (var it in path)
            {
                labels.Add(VarText(it.V.Var));
                labels.Add(it.Cat < 0 ? (catSpecs.GetValueOrDefault(it.V.Var)?.TotalLabel ?? "Total") : cats[it.V.Var][it.Cat].Label);
            }
            if (chain.Count > 0 && chain[^1].Scale) labels.Add(VarText(chain[^1].Var));
            return labels;
        }
        bool Match(List<PathItem> path, int r) => path.All(it => it.Cat < 0 ? idx[it.V.Var][r] >= 0 : idx[it.V.Var][r] == it.Cat);

        // Summaries of a cell: from the scale variable of the row or column chain, else from any categorical summary spec.
        var catSummary = allSpecs.Where(x => !x.Scale && x.Summaries != null).Select(x => x.Summaries!).LastOrDefault() ?? [new Summary("COUNT", null, "Count", null)];
        List<Summary> SummariesOf(List<VarSpec>? rc, List<VarSpec>? cc) =>
            rc is { Count: > 0 } && rc[^1].Scale ? rc[^1].Summaries ?? [new Summary("MEAN", null, "Mean", null)]
            : cc is { Count: > 0 } && cc[^1].Scale ? cc[^1].Summaries ?? [new Summary("MEAN", null, "Mean", null)]
            : catSummary;

        var rowList = rowChains.Count == 0 ? [null!] : rowChains;
        var colList = colChains.Count == 0 ? [null!] : colChains;
        // Summary labels go in the dimension that carries them; with scale variables in rows and SLABELS default, still columns.
        var layerPaths = layerChains.Count == 0 ? [new List<PathItem>()] : layerChains.SelectMany(Paths).ToList();

        foreach (var layer in layerPaths)
        {
            var layerRows = rows.Where(r => Match(layer, r)).ToList();
            // Columns: (chain, path, summary).
            var cols = new List<(List<VarSpec>? Chain, List<PathItem> Path, Summary? Sum, List<string> Head)>();
            foreach (var cc in colList)
            {
                var paths = cc == null ? [new List<PathItem>()] : Paths(cc);
                foreach (var cp in paths)
                {
                    var head = cc == null ? new List<string>() : PathLabels(cc, cp);
                    if (summariesInRows) cols.Add((cc, cp, null, head));
                    else
                    {
                        // Summaries may differ by row chain only if a row chain is scale; then the union of their labels is used.
                        var sums = rowScale ? rowList.SelectMany(rc => SummariesOf(rc, cc)).DistinctBy(x => x.Func + x.Arg + x.Label).ToList() : SummariesOf(null, cc);
                        foreach (var sm in sums) cols.Add((cc, cp, sm, showSummaryLabels ? [.. head, sm.Label] : head));
                    }
                }
            }
            string title = Title("TITLE") ?? "Custom Table";
            var t = new PivotTable(title);
            int depth = cols.Count == 0 ? 0 : cols.Max(x => x.Head.Count);
            if (depth == 0) t.Headers(cols.Select(_ => "").ToArray());
            else
            {
                // Pad the top so that summary labels share the last header row.
                var heads = cols.Select(x => Enumerable.Repeat("", depth - x.Head.Count).Concat(x.Head).ToList()).ToList();
                for (int level = 0; level < depth - 1; level++)
                {
                    var row = new List<HeaderCell>();
                    for (int i = 0; i < heads.Count; i++)
                    {
                        int j = i;
                        while (j + 1 < heads.Count && heads[j + 1].Take(level + 1).SequenceEqual(heads[i].Take(level + 1))) j++;
                        row.Add(new HeaderCell(heads[i][level], j - i + 1));
                        i = j;
                    }
                    t.HeaderRow([.. row]);
                }
                t.Headers(heads.Select(h => h[^1]).ToArray());
            }

            // Rows: (chain, path, summary).
            var rowItems = new List<(List<VarSpec>? Chain, List<PathItem> Path, Summary? Sum, List<string> Labels)>();
            foreach (var rc in rowList)
            {
                var paths = rc == null ? [new List<PathItem>()] : Paths(rc);
                foreach (var rp in paths)
                {
                    var labels = rc == null ? new List<string>() : PathLabels(rc, rp);
                    if (summariesInRows)
                        foreach (var sm in SummariesOf(rc, colChains.FirstOrDefault()))
                            rowItems.Add((rc, rp, sm, showSummaryLabels ? [.. labels, sm.Label] : labels));
                    else rowItems.Add((rc, rp, null, labels));
                }
            }
            int levels = M.Max(1, rowItems.Max(x => x.Labels.Count));
            t.RowLabelLevels = levels;
            string[]? prev = null;
            foreach (var (rc, rp, rsum, labels) in rowItems)
            {
                var full = labels.Concat(Enumerable.Repeat("", levels - labels.Count)).ToArray();
                if (full.All(x => x == "")) full[0] = "Total";
                // Repeated outer labels are left blank, as in SPSS.
                var shown = (string[])full.Clone();
                if (prev != null)
                    for (int i = 0; i < full.Length - 1; i++) { if (full[i] == prev[i] && full.Take(i).SequenceEqual(prev.Take(i))) shown[i] = ""; else break; }
                prev = full;
                var cells = new List<Cell>();
                foreach (var (cc, cp, csum, _) in cols)
                {
                    var sm = rsum ?? csum ?? SummariesOf(rc, cc)[0];
                    var scaleVar = rc is { Count: > 0 } && rc[^1].Scale ? rc[^1].Var : cc is { Count: > 0 } && cc[^1].Scale ? cc[^1].Var : null;
                    if (rsum == null && csum != null && !SummariesOf(rc, cc).Any(x => x.Func == csum.Func && x.Arg == csum.Arg)) { cells.Add(Cell.Empty); continue; }
                    cells.Add(Compute(s, layerRows, rows, layer, rp, cp, rc, cc, sm, scaleVar, Match, emptyText));
                }
                var row = t.AddRow(shown, cells.ToArray());
                row.GroupStart = shown[0] != "";
            }
            if (Title("CAPTION") is { } cap) t.Footnotes.Add(cap);
            if (layer.Count > 0) t.Footnotes.Add(string.Join(", ", layer.Select(it => $"{VarText(it.V.Var)}: {(it.Cat < 0 ? "Total" : cats[it.V.Var][it.Cat].Label)}")));
            if (Title("CORNER") is { } corner) t.CornerLabels.Add(corner);
            p.Add(t);
        }
    }

    private static bool IsCatKeyword(Token t) => t.Is("ORDER") || t.Is("KEY") || t.Is("MISSING") || t.Is("TOTAL") || t.Is("LABEL") || t.Is("POSITION") || t.Is("EMPTY");

    /// <summary>The value of one summary in one cell.</summary>
    private static Cell Compute(Session s, List<int> layerRows, List<int> allRows, List<PathItem> layer, List<PathItem> rp, List<PathItem> cp,
        List<VarSpec>? rc, List<VarSpec>? cc, Summary sm, Variable? scaleVar, Func<List<PathItem>, int, bool> match, string emptyText)
    {
        string baseFunc = sm.Func.Split('.')[0];
        string suffix = sm.Func.Contains('.') ? sm.Func.Split('.')[1] : "COUNT";
        bool sumBase = suffix == "SUM";
        double Measure(IEnumerable<int> rs)
        {
            if (sumBase && scaleVar != null) return rs.Where(r => !s.IsMissing(scaleVar, r)).Sum(r => s.Weight(r) * ProcUtil.Num(s, scaleVar, r));
            if (suffix == "TOTALN" || baseFunc == "TOTALN") return rs.Sum(s.Weight);
            if (scaleVar != null && (suffix == "VALIDN" || CountFuncs.Contains(baseFunc))) return rs.Where(r => !s.IsMissing(scaleVar, r)).Sum(s.Weight);
            return rs.Sum(s.Weight);
        }
        // Totals over the innermost categorical variable of a path: that item becomes the total (−1).
        static List<PathItem> Outer(List<PathItem> path) => path.Count == 0 ? path : [.. path.Take(path.Count - 1), path[^1] with { Cat = -1 }];
        static List<PathItem> AllTotal(List<PathItem> path) => path.Select(it => it with { Cat = -1 }).ToList();
        IEnumerable<int> Cell(List<PathItem> r, List<PathItem> c) => layerRows.Where(x => match(r, x) && match(c, x));
        var here = Cell(rp, cp).ToList();
        int dec = sm.Decimals ?? (baseFunc.EndsWith("PCT") ? 1 : CountFuncs.Contains(baseFunc) ? 0 : scaleVar?.Decimals ?? 2);
        Cell Num(double v) => double.IsNaN(v) ? StatForge.Core.Output.Cell.Of(".") : StatForge.Core.Output.Cell.Num(v, dec);
        Cell Pct(double num, double den) => den == 0 ? (emptyText == "0" ? StatForge.Core.Output.Cell.Pct(0) with { Decimals = dec } : StatForge.Core.Output.Cell.Of(emptyText)) : StatForge.Core.Output.Cell.Pct(100 * num / den) with { Decimals = dec };
        switch (baseFunc)
        {
            case "COUNT":
            {
                double n = Measure(here);
                return n == 0 && emptyText != "0" ? StatForge.Core.Output.Cell.Of(emptyText) : StatForge.Core.Output.Cell.Num(n, dec);
            }
            case "VALIDN": return StatForge.Core.Output.Cell.Num(scaleVar == null ? here.Sum(s.Weight) : here.Where(r => !s.IsMissing(scaleVar, r)).Sum(s.Weight), dec);
            case "TOTALN": return StatForge.Core.Output.Cell.Num(here.Sum(s.Weight), dec);
            case "MISSING": return StatForge.Core.Output.Cell.Num(scaleVar == null ? 0 : here.Where(r => s.IsMissing(scaleVar, r)).Sum(s.Weight), dec);
            case "COLPCT": return Pct(Measure(here), Measure(Cell(Outer(rp), cp)));
            case "ROWPCT": return Pct(Measure(here), Measure(Cell(rp, Outer(cp))));
            case "SUBTABLEPCT": return Pct(Measure(here), Measure(Cell(Outer(rp), Outer(cp))));
            case "TABLEPCT":
            case "LAYERPCT": return Pct(Measure(here), Measure(Cell(AllTotal(rp), AllTotal(cp))));
            case "LAYERROWPCT": return Pct(Measure(here), Measure(Cell(rp, AllTotal(cp))));
            case "LAYERCOLPCT": return Pct(Measure(here), Measure(Cell(AllTotal(rp), cp)));
        }
        if (scaleVar == null) throw new SyntaxException($"{Proc}: {sm.Func} needs a scale variable in the table.");
        var vals = here.Where(r => !s.IsMissing(scaleVar, r)).Select(r => (X: ProcUtil.Num(s, scaleVar, r), W: s.Weight(r))).OrderBy(x => x.X).ToList();
        double w = vals.Sum(x => x.W);
        if (w == 0) return StatForge.Core.Output.Cell.Of(".");
        double mean = vals.Sum(x => x.X * x.W) / w;
        double var = w > 1 ? vals.Sum(x => x.W * (x.X - mean) * (x.X - mean)) / (w - 1) : double.NaN;
        double Pctile(double pc)
        {
            // Weighted HAVERAGE definition: position (W + 1)·p.
            double pos = (w + 1) * pc / 100, cum = 0;
            for (int i = 0; i < vals.Count; i++)
            {
                double next = cum + vals[i].W;
                if (pos <= next) return pos - cum >= 1 || i == 0 || pos >= next ? vals[i].X : vals[i - 1].X + (pos - cum) * (vals[i].X - vals[i - 1].X);
                cum = next;
            }
            return vals[^1].X;
        }
        return baseFunc switch
        {
            "MEAN" => Num(mean),
            "SUM" => Num(vals.Sum(x => x.X * x.W)),
            "MINIMUM" => Num(vals[0].X),
            "MAXIMUM" => Num(vals[^1].X),
            "RANGE" => Num(vals[^1].X - vals[0].X),
            "STDDEV" => Num(M.Sqrt(var)),
            "VARIANCE" => Num(var),
            "SEMEAN" => Num(M.Sqrt(var / w)),
            "MEDIAN" => Num(Pctile(50)),
            "PTILE" => Num(Pctile(sm.Arg!.Value)),
            "MODE" => Num(vals.GroupBy(x => x.X).Select(gr => (gr.Key, W: gr.Sum(x => x.W))).OrderByDescending(x => x.W).ThenBy(x => x.Key).First().Key),
            _ => throw new SyntaxException($"{Proc}: summary function {sm.Func} is not supported yet."),
        };
    }
}
