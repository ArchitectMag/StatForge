using StatForge.Core.Data;

namespace StatForge.Stats.Syntax;

/// <summary>A subcommand: "/NAME = tokens..." (Name is empty for the part before the first slash).</summary>
public sealed class Subcommand(string name, List<Token> tokens)
{
    public string Name { get; } = name;
    public List<Token> Tokens { get; } = tokens;

    /// <summary>True if any token (keyword) equals <paramref name="keyword"/>.</summary>
    public bool Has(string keyword) => Tokens.Any(t => t.Is(keyword));

    /// <summary>Tokens inside KEYWORD( ... ), e.g. CI(.95) → [.95]. Null if absent.</summary>
    public List<Token>? Args(string keyword)
    {
        for (int i = 0; i < Tokens.Count - 1; i++)
        {
            if (!Tokens[i].Is(keyword) || !Tokens[i + 1].IsPunct("(")) continue;
            var list = new List<Token>();
            int depth = 0;
            for (int j = i + 1; j < Tokens.Count; j++)
            {
                if (Tokens[j].IsPunct("(")) { if (depth++ > 0) list.Add(Tokens[j]); continue; }
                if (Tokens[j].IsPunct(")")) { if (--depth == 0) return list; list.Add(Tokens[j]); continue; }
                list.Add(Tokens[j]);
            }
            return list;
        }
        return null;
    }

    public double? NumberArg(string keyword) =>
        Args(keyword) is { Count: > 0 } a && a[0].Kind == TokenKind.Number ? a[0].Number : null;

    public override string ToString() => $"/{Name} {string.Join(" ", Tokens)}";
}

/// <summary>A parsed command: keyword(s), the main specification and its subcommands.</summary>
public sealed class Command
{
    public required string Name { get; init; }
    public required string Text { get; init; }
    public required Subcommand Main { get; init; }
    public List<Subcommand> Subcommands { get; } = [];
    /// <summary>All tokens after the command name, unsplit (for COMPUTE, RECODE, VALUE LABELS... where "/" is data).</summary>
    public List<Token> Raw { get; private init; } = [];

    /// <summary>The variable list of procedures written "PROC VARIABLES=a b /..." or "PROC a b /...".</summary>
    public List<Token> VariablesSpec()
    {
        if (Main.Tokens.Count >= 2 && Main.Tokens[0].Is("VARIABLES") && Main.Tokens[1].IsPunct("=")) return Main.Tokens.Skip(2).ToList();
        if (Main.Tokens.Count >= 1 && Main.Tokens[0].Is("VARIABLES") && Main.Tokens.Count == 1 && Sub("VARIABLES") == null) return [];
        // LOGISTIC REGRESSION VARIABLES y ... : the keyword may appear without '='.
        if (Main.Tokens.Count >= 2 && Main.Tokens[0].Is("VARIABLES")) return Main.Tokens.Skip(1).ToList();
        if (Main.Tokens.Count == 0 && Sub("VARIABLES") is { } s) return s.Tokens;
        return Main.Tokens;
    }

    public Subcommand? Sub(string name) => Subcommands.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public IEnumerable<Subcommand> Subs(string name) => Subcommands.Where(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public bool HasSub(string name) => Sub(name) != null;

    /// <summary>Multi-word command names, longest first.</summary>
    private static readonly string[][] MultiWord =
    [
        ["LOGISTIC", "REGRESSION"], ["PARTIAL", "CORR"], ["NPAR", "TESTS"], ["NONPAR", "CORR"], ["VARIABLE", "LABELS"], ["VALUE", "LABELS"],
        ["ADD", "VALUE", "LABELS"], ["MISSING", "VALUES"], ["VARIABLE", "LEVEL"], ["VARIABLE", "ROLE"], ["SORT", "CASES"],
        ["SELECT", "IF"], ["SPLIT", "FILE"], ["DISPLAY", "DICTIONARY"], ["DATASET", "NAME"], ["DATASET", "ACTIVATE"],
        ["SAVE", "OUTFILE"], ["GET", "FILE"], ["GET", "DATA"], ["NEW", "FILE"], ["SORT", "VARIABLES"], ["USE", "ALL"],
        ["FILTER", "OFF"], ["WEIGHT", "OFF"], ["AUTORECODE"], ["RANK"], ["FREQUENCIES"],
        ["ADD", "FILES"], ["MATCH", "FILES"], ["N", "OF", "CASES"], ["MULT", "RESPONSE"], ["ALTER", "TYPE"],
        ["DO", "IF"], ["ELSE", "IF"], ["END", "IF"], ["END", "LOOP"], ["DO", "REPEAT"], ["END", "REPEAT"],
        ["CLEAR", "TRANSFORMATIONS"], ["DATA", "LIST"], ["FILE", "LABEL"], ["ADD", "DOCUMENT"], ["DROP", "DOCUMENTS"],
        ["DATAFILE", "ATTRIBUTE"], ["VARIABLE", "ATTRIBUTE"], ["VARIABLE", "ALIGNMENT"], ["VARIABLE", "WIDTH"],
        ["PRINT", "FORMATS"], ["WRITE", "FORMATS"], ["SHIFT", "VALUES"], ["QUICK", "CLUSTER"], ["ROC", "ANALYSIS"], ["WEIGHTED", "KAPPA"], ["FLEISS", "MULTIRATER", "KAPPA"], ["POWER", "MEANS", "ONESAMPLE"], ["POWER", "MEANS", "INDEPENDENT"], ["POWER", "MEANS", "RELATED"], ["POWER", "ONEWAY", "ANOVA"], ["POWER", "PEARSON", "ONESAMPLE"], ["POWER", "PROPORTIONS", "ONESAMPLE"], ["POWER", "PROPORTIONS", "INDEPENDENT"], ["POWER", "PROPORTIONS", "RELATED"], ["POWER", "SPEARMAN", "ONESAMPLE"], ["POWER", "PARTIALCORR"], ["POWER", "UNIVARIATE", "LINEAR"], ["RATIO", "STATISTICS"], ["QUANTILE", "REGRESSION"], ["OLAP", "CUBES"], ["MODEL", "PROGRAM"], ["CONSTRAINED", "FUNCTIONS"], ["DATASET", "COPY"], ["DATASET", "DECLARE"], ["DATASET", "CLOSE"], ["DATASET", "DISPLAY"], ["SAVE", "TRANSLATE"], ["APPLY", "DICTIONARY"], ["COMPARE", "DATASETS"], ["SYSFILE", "INFO"], ["PRINT", "EJECT"], ["PRINT", "SPACE"], ["TWOSTEP", "CLUSTER"], ["BAYES", "ONESAMPLE"], ["BAYES", "RELATED"], ["BAYES", "INDEPENDENT"], ["BAYES", "CORRELATION"], ["BAYES", "REGRESSION"], ["BAYES", "ANOVA"], ["MULTIPLE", "IMPUTATION"], ["OUTPUT", "NEW"], ["OUTPUT", "NAME"], ["OUTPUT", "ACTIVATE"], ["OUTPUT", "CLOSE"], ["OUTPUT", "DISPLAY"], ["OUTPUT", "EXPORT"], ["OUTPUT", "SAVE"], ["FILE", "HANDLE"], ["INSERT", "HIDDEN"], ["INSERT", "EXEC"], ["GET", "STATA"], ["INPUT", "PROGRAM"], ["END", "INPUT", "PROGRAM"], ["END", "CASE"], ["END", "FILE"], ["END", "FILE", "TYPE"], ["FILE", "TYPE"], ["RECORD", "TYPE"], ["REPEATING", "DATA"], ["GET", "SAS"], ["GET", "TRANSLATE"], ["SAVE", "CODEPAGE"], ["CSPLAN", "SAMPLE"], ["CSPLAN", "ANALYSIS"], ["CSPLAN", "VIEW"], ["MULTIPLE", "CORRESPONDENCE"],
    ];

    public static Command Parse(string text)
    {
        var tokens = Lexer.Tokenize(text);
        if (tokens.Count == 0) throw new SyntaxException("Empty command.");
        string name = tokens[0].Text.ToUpperInvariant();
        int consumed = 1;
        if (tokens.Count > 1 && tokens[0].Kind == TokenKind.Number && tokens[0].Text == "2" && tokens[1].Is("SLS")) { name = "2SLS"; consumed = 2; }
        foreach (var mw in MultiWord.OrderByDescending(m => m.Length))
        {
            if (tokens.Count < mw.Length) continue;
            if (mw.Select((w, i) => tokens[i].Is(w)).All(x => x))
            {
                // "SAVE OUTFILE" and "GET FILE" keep the second word as part of the spec.
                if (mw is ["SAVE", "OUTFILE"] or ["GET", "FILE"] or ["GET", "DATA"] or ["FILTER", "OFF"] or ["WEIGHT", "OFF"] or ["USE", "ALL"]) break;
                name = string.Join(" ", mw);
                consumed = mw.Length;
                break;
            }
        }
        var rest = tokens.Skip(consumed).ToList();
        var main = new List<Token>();
        var subs = new List<Subcommand>();
        List<Token> current = main;
        string? subName = null;
        int depth = 0;
        for (int i = 0; i < rest.Count; i++)
        {
            var t = rest[i];
            if (t.IsPunct("(")) depth++;
            if (t.IsPunct(")")) depth--;
            // A fraction such as 1/3 in an L matrix (CUSTOM / LMATRIX / KMATRIX) is not a subcommand separator.
            bool fraction = subName is "CUSTOM" or "LMATRIX" or "KMATRIX" && i > 0 && rest[i - 1].Kind == TokenKind.Number
                && i + 1 < rest.Count && rest[i + 1].Kind == TokenKind.Number;
            if (depth == 0 && t.IsPunct("/") && !fraction)
            {
                if (subName != null) subs.Add(new Subcommand(subName, current));
                // "/NAME =" or "/NAME" ; a bare "/" followed by a non-identifier starts an unnamed group.
                if (i + 1 < rest.Count && rest[i + 1].Kind == TokenKind.Identifier)
                {
                    subName = rest[++i].Text.ToUpperInvariant();
                    if (i + 1 < rest.Count && rest[i + 1].IsPunct("=")) i++;
                }
                else subName = "";
                current = [];
                continue;
            }
            current.Add(t);
        }
        if (subName != null) subs.Add(new Subcommand(subName, current));
        var cmd = new Command { Name = name, Text = text, Main = new Subcommand("", main), Raw = rest };
        cmd.Subcommands.AddRange(subs);
        return cmd;
    }
}

/// <summary>Resolves variable lists: names, "a TO c", and ALL.</summary>
public static class VarList
{
    public static List<Variable> Resolve(Dataset ds, IReadOnlyList<Token> tokens, ref int pos, bool stopAtKeyword = true)
    {
        var result = new List<Variable>();
        while (pos < tokens.Count)
        {
            var t = tokens[pos];
            if (t.Kind != TokenKind.Identifier) break;
            if (t.Is("ALL"))
            {
                result.AddRange(ds.Variables);
                pos++;
                continue;
            }
            if (stopAtKeyword && (t.Is("BY") || t.Is("WITH") || t.Is("INTO"))) break;
            if (t.Is("TO") && result.Count > 0 && pos + 1 < tokens.Count)
            {
                var from = result[^1];
                var to = ds.Find(tokens[pos + 1].Text) ?? throw new SyntaxException($"Variable {tokens[pos + 1].Text} does not exist.");
                int a = ds.IndexOf(from.Name), b = ds.IndexOf(to.Name);
                if (b < a) throw new SyntaxException($"In \"{from.Name} TO {to.Name}\", {to.Name} precedes {from.Name} in the file.");
                for (int k = a + 1; k <= b; k++) result.Add(ds.Variables[k]);
                pos += 2;
                continue;
            }
            var v = ds.Find(t.Text);
            if (v == null)
            {
                if (stopAtKeyword) break;
                throw new SyntaxException($"Variable {t.Text} does not exist.");
            }
            result.Add(v);
            pos++;
        }
        return result;
    }

    public static List<Variable> Resolve(Dataset ds, IReadOnlyList<Token> tokens)
    {
        int pos = 0;
        var list = Resolve(ds, tokens, ref pos);
        if (pos < tokens.Count && tokens[pos].Kind == TokenKind.Identifier && !tokens[pos].Is("BY") && !tokens[pos].Is("WITH"))
            throw new SyntaxException($"Variable {tokens[pos].Text} does not exist.");
        return list;
    }

    /// <summary>Splits tokens at a keyword (BY / WITH), resolving both halves.</summary>
    public static (List<Variable> Left, List<Variable> Right, List<Token> After) SplitAt(Dataset ds, IReadOnlyList<Token> tokens, string keyword)
    {
        int pos = 0;
        var left = Resolve(ds, tokens, ref pos);
        var right = new List<Variable>();
        if (pos < tokens.Count && tokens[pos].Is(keyword))
        {
            pos++;
            right = Resolve(ds, tokens, ref pos);
        }
        return (left, right, tokens.Skip(pos).ToList());
    }
}
