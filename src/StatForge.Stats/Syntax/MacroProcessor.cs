using System.Globalization;
using System.Text;

namespace StatForge.Stats.Syntax;

/// <summary>
/// The SPSS macro facility: DEFINE name (arguments) body !ENDDEFINE, and expansion of macro calls in later commands.
/// Supports !POSITIONAL and keyword arguments (!TOKENS, !CHAREND, !ENCLOSE, !CMDEND, !DEFAULT), !IF / !THEN / !ELSE /
/// !IFEND, !DO loops (numeric and !IN), !LET, !BREAK and the string functions (!CONCAT, !QUOTE, !UNQUOTE, !UPCASE,
/// !LENGTH, !SUBSTR, !INDEX, !HEAD, !TAIL, !BLANKS, !NULL, !EVAL).
/// </summary>
public sealed class MacroProcessor
{
    internal enum Kind { Ident, Str, Num, Punct }

    internal readonly record struct MTok(string Ws, string Text, Kind Kind)
    {
        public bool Is(string s) => Kind == Kind.Ident && Text.Equals(s, StringComparison.OrdinalIgnoreCase);
        public bool IsP(string s) => Kind == Kind.Punct && Text == s;
    }

    private enum ArgType { Tokens, CharEnd, Enclose, CmdEnd }

    private sealed record ArgSpec(string? Keyword, ArgType Type, int Count, string Open, string Close, string? Default);

    private sealed record Macro(string Name, List<ArgSpec> Args, List<MTok> Body);

    private readonly Dictionary<string, Macro> _macros = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _macros.Count;
    public IEnumerable<string> Names => _macros.Keys;

    // ---- tokenizer ------------------------------------------------------------------------------

    private static bool NameStart(char c) => char.IsLetter(c) || c is '@' or '#' or '$' or '!' or '_';
    private static bool NameChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '@' or '#' or '$';

    internal static List<MTok> Tokenize(string text)
    {
        var list = new List<MTok>();
        int i = 0;
        while (i < text.Length)
        {
            int ws = i;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            string w = text[ws..i];
            if (i >= text.Length) { if (w.Length > 0) list.Add(new MTok(w, "", Kind.Punct)); break; }
            char c = text[i];
            int start = i;
            Kind k;
            if (c is '\'' or '"')
            {
                for (i++; i < text.Length; i++)
                    if (text[i] == c) { if (i + 1 < text.Length && text[i + 1] == c) { i++; continue; } i++; break; }
                k = Kind.Str;
            }
            else if (char.IsDigit(c) || (c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])))
            {
                while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                if (i < text.Length && text[i] is 'e' or 'E' && i + 1 < text.Length && (char.IsDigit(text[i + 1]) || (text[i + 1] is '+' or '-' && i + 2 < text.Length && char.IsDigit(text[i + 2]))))
                {
                    i += 2;
                    while (i < text.Length && char.IsDigit(text[i])) i++;
                }
                while (i > start + 1 && text[i - 1] == '.') i--; // "5." ends a command
                k = Kind.Num;
            }
            else if (c == '!' && i + 1 < text.Length && (char.IsDigit(text[i + 1]) || text[i + 1] == '*'))
            {
                i += 2;
                if (text[i - 1] != '*') while (i < text.Length && char.IsDigit(text[i])) i++;
                k = Kind.Ident;
            }
            else if (NameStart(c))
            {
                for (i++; i < text.Length && NameChar(text[i]); i++) { }
                while (i > start + 1 && text[i - 1] == '.') i--;
                k = Kind.Ident;
            }
            else
            {
                string two = i + 1 < text.Length ? text.Substring(i, 2) : "";
                i += two is "<=" or ">=" or "<>" or "~=" or "**" ? 2 : 1;
                k = Kind.Punct;
            }
            list.Add(new MTok(w, text[start..i], k));
        }
        return list;
    }

    private static string Join(IEnumerable<MTok> toks, bool trim = true)
    {
        var sb = new StringBuilder();
        foreach (var t in toks) sb.Append(t.Ws).Append(t.Text);
        return trim ? sb.ToString().Trim() : sb.ToString();
    }

    // ---- DEFINE ---------------------------------------------------------------------------------

    /// <summary>Defines a macro from the full text "DEFINE name (args) body !ENDDEFINE".</summary>
    public void Define(string text)
    {
        var t = Tokenize(text);
        int i = 0;
        if (i >= t.Count || !t[i].Is("DEFINE")) throw new SyntaxException("DEFINE: expected DEFINE.");
        i++;
        if (i >= t.Count || t[i].Kind != Kind.Ident) throw new SyntaxException("DEFINE: the macro name is missing.");
        string name = t[i++].Text;
        if (name.StartsWith('!') && name.Length > 1 && char.IsDigit(name[1])) throw new SyntaxException($"DEFINE: {name} is not a valid macro name.");
        if (i >= t.Count || !t[i].IsP("(")) throw new SyntaxException("DEFINE: the argument list in parentheses is required, even when empty: DEFINE name ().");
        int close = Matching(t, i);
        var args = ParseArgs(t.GetRange(i + 1, close - i - 1));
        int end = t.FindLastIndex(x => x.Is("!ENDDEFINE"));
        if (end < close) throw new SyntaxException("DEFINE: !ENDDEFINE is missing.");
        var body = t.GetRange(close + 1, end - close - 1);
        if (body.Count > 0) body[0] = body[0] with { Ws = body[0].Ws.TrimStart(' ', '\t').TrimStart('\r', '\n') };
        _macros[name] = new Macro(name, args, body);
    }

    private static int Matching(List<MTok> t, int open)
    {
        int depth = 0;
        for (int j = open; j < t.Count; j++)
        {
            if (t[j].IsP("(")) depth++;
            else if (t[j].IsP(")") && --depth == 0) return j;
        }
        throw new SyntaxException("Macro: unbalanced parentheses.");
    }

    private static string Unquote(string s)
    {
        if (s.Length >= 2 && (s[0] is '\'' or '"') && s[^1] == s[0]) return s[1..^1].Replace(new string(s[0], 2), s[0].ToString());
        return s;
    }

    private static List<ArgSpec> ParseArgs(List<MTok> t)
    {
        var list = new List<ArgSpec>();
        var groups = new List<List<MTok>> { new() };
        int depth = 0;
        foreach (var x in t)
        {
            if (x.IsP("(")) depth++;
            else if (x.IsP(")")) depth--;
            if (depth == 0 && x.IsP("/")) { groups.Add([]); continue; }
            groups[^1].Add(x);
        }
        foreach (var g in groups.Where(g => g.Count > 0 && g.Any(x => x.Text.Length > 0)))
        {
            int i = 0;
            string? keyword = null;
            if (g[i].Is("!POSITIONAL")) i++;
            else
            {
                if (g[i].Kind != Kind.Ident || i + 1 >= g.Count || !g[i + 1].IsP("=")) throw new SyntaxException($"DEFINE: expected !POSITIONAL or keyword = in the argument list, found {g[i].Text}.");
                keyword = g[i].Text.TrimStart('!');
                i += 2;
            }
            var type = ArgType.Tokens;
            int count = 1;
            string open = "", closeTok = "";
            string? def = null;
            bool typed = false;
            while (i < g.Count)
            {
                var x = g[i];
                if (x.Text.Length == 0) { i++; continue; }
                List<MTok> Inner()
                {
                    if (i + 1 >= g.Count || !g[i + 1].IsP("(")) throw new SyntaxException($"DEFINE: {x.Text} needs a value in parentheses.");
                    int c = Matching(g, i + 1);
                    var inner = g.GetRange(i + 2, c - i - 2);
                    i = c + 1;
                    return inner;
                }
                if (x.Is("!TOKENS")) { var inn = Inner(); type = ArgType.Tokens; count = int.Parse(Join(inn), CultureInfo.InvariantCulture); typed = true; }
                else if (x.Is("!CHAREND")) { var inn = Inner(); type = ArgType.CharEnd; closeTok = Unquote(Join(inn)); typed = true; }
                else if (x.Is("!ENCLOSE"))
                {
                    var inn = Inner();
                    var parts = inn.Where(y => y.Kind == Kind.Str).Select(y => Unquote(y.Text)).ToList();
                    if (parts.Count != 2) throw new SyntaxException("DEFINE: !ENCLOSE needs two quoted characters, e.g. !ENCLOSE('(', ')').");
                    (type, open, closeTok, typed) = (ArgType.Enclose, parts[0], parts[1], true);
                }
                else if (x.Is("!CMDEND")) { type = ArgType.CmdEnd; typed = true; i++; }
                else if (x.Is("!DEFAULT")) def = Join(Inner());
                else if (x.Is("!NOEXPAND")) i++;
                else throw new SyntaxException($"DEFINE: unexpected {x.Text} in the argument list.");
            }
            if (!typed) throw new SyntaxException("DEFINE: each argument needs !TOKENS, !CHAREND, !ENCLOSE or !CMDEND.");
            list.Add(new ArgSpec(keyword, type, count, open, closeTok, def));
        }
        return list;
    }

    // ---- expansion ------------------------------------------------------------------------------

    /// <summary>Expands macro calls in one command (without its terminating period); false when it has none.</summary>
    public bool TryExpand(string command, out string expanded)
    {
        expanded = command;
        if (_macros.Count == 0) return false;
        var t = Tokenize(command);
        if (!t.Any(x => x.Kind == Kind.Ident && _macros.ContainsKey(x.Text))) return false;
        var sb = new StringBuilder();
        int i = 0;
        while (i < t.Count)
        {
            var x = t[i];
            if (x.Kind == Kind.Ident && _macros.TryGetValue(x.Text, out var m))
            {
                i++;
                var env = BindArgs(m, t, ref i);
                string body = new Evaluator(this, env).Run(m.Body);
                sb.Append(x.Ws).Append(body);
                continue;
            }
            sb.Append(x.Ws).Append(x.Text);
            i++;
        }
        expanded = sb.ToString();
        return true;
    }

    private Dictionary<string, string> BindArgs(Macro m, List<MTok> t, ref int i)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int pos = 0;
        var positional = new List<string>();
        foreach (var a in m.Args)
        {
            if (a.Keyword != null) continue;
            pos++;
            string v = Take(a, t, ref i) ?? a.Default ?? "";
            env["!" + pos.ToString(CultureInfo.InvariantCulture)] = v;
            positional.Add(v);
        }
        env["!*"] = string.Join(" ", positional.Where(p => p.Length > 0));
        var keywords = m.Args.Where(a => a.Keyword != null).ToList();
        foreach (var a in keywords) env["!" + a.Keyword] = a.Default ?? "";
        while (i + 1 < t.Count && t[i].Kind == Kind.Ident && t[i + 1].IsP("="))
        {
            string word = t[i].Text;
            var a = keywords.FirstOrDefault(k => k.Keyword!.Equals(word, StringComparison.OrdinalIgnoreCase));
            if (a == null) break;
            i += 2;
            env["!" + a.Keyword] = Take(a, t, ref i) ?? "";
        }
        return env;
    }

    /// <summary>The value of one argument at the call site, or null when nothing is there.</summary>
    private static string? Take(ArgSpec a, List<MTok> t, ref int i)
    {
        while (i < t.Count && t[i].Text.Length == 0) i++;
        if (i >= t.Count) return null;
        int start = i;
        switch (a.Type)
        {
            case ArgType.Tokens:
                for (int n = 0; n < a.Count && i < t.Count && t[i].Text.Length > 0; n++) i++;
                return Join(t.GetRange(start, i - start));
            case ArgType.CharEnd:
                while (i < t.Count && t[i].Text != a.Close) i++;
                var v = Join(t.GetRange(start, i - start));
                if (i < t.Count) i++;
                return v;
            case ArgType.Enclose:
            {
                if (t[i].Text != a.Open) return null;
                i++;
                int s = i, depth = 1;
                while (i < t.Count)
                {
                    if (a.Open != a.Close && t[i].Text == a.Open) depth++;
                    else if (t[i].Text == a.Close && --depth == 0) break;
                    i++;
                }
                var inner = Join(t.GetRange(s, i - s));
                if (i < t.Count) i++;
                return inner;
            }
            default:
                i = t.Count;
                return Join(t.GetRange(start, t.Count - start));
        }
    }

    private sealed class BreakSignal : Exception;

    /// <summary>Evaluates a macro body: substitutes arguments and runs the macro control statements.</summary>
    private sealed class Evaluator(MacroProcessor owner, Dictionary<string, string> env)
    {
        private int _iterations;

        public string Run(List<MTok> body)
        {
            var sb = new StringBuilder();
            Eval(body, sb);
            return sb.ToString();
        }

        private static int FindEnd(List<MTok> t, int from, string open, string close, params string[] mids)
        {
            int depth = 0;
            for (int j = from; j < t.Count; j++)
            {
                if (t[j].Is(open)) depth++;
                else if (t[j].Is(close)) { if (depth == 0) return j; depth--; }
                else if (depth == 0 && mids.Any(m => t[j].Is(m))) return j;
            }
            throw new SyntaxException($"Macro: {open} has no matching {close}.");
        }

        private void Eval(List<MTok> t, StringBuilder sb)
        {
            int i = 0;
            while (i < t.Count)
            {
                var x = t[i];
                if (x.Is("!IF"))
                {
                    if (i + 1 >= t.Count || !t[i + 1].IsP("(")) throw new SyntaxException("Macro: !IF needs a condition in parentheses.");
                    int close = Matching(t, i + 1);
                    bool cond = Condition(t.GetRange(i + 2, close - i - 2));
                    int then = close + 1;
                    if (then >= t.Count || !t[then].Is("!THEN")) throw new SyntaxException("Macro: !IF (...) must be followed by !THEN.");
                    int mid = FindEnd(t, then + 1, "!IF", "!IFEND", "!ELSE");
                    int end = t[mid].Is("!ELSE") ? FindEnd(t, mid + 1, "!IF", "!IFEND") : mid;
                    var part = cond ? t.GetRange(then + 1, mid - then - 1) : mid < end ? t.GetRange(mid + 1, end - mid - 1) : [];
                    if (part.Count > 0) part[0] = part[0] with { Ws = x.Ws + part[0].Ws.TrimStart() };
                    Eval(part, sb);
                    i = end + 1;
                    continue;
                }
                if (x.Is("!DO")) { i = Do(t, i, sb); continue; }
                if (x.Is("!LET"))
                {
                    if (i + 2 >= t.Count || t[i + 1].Kind != Kind.Ident || !t[i + 2].IsP("=")) throw new SyntaxException("Macro: expected !LET !name = value.");
                    string name = t[i + 1].Text;
                    i += 3;
                    env[name] = Term(t, ref i);
                    continue;
                }
                if (x.Is("!BREAK")) throw new BreakSignal();
                if (x.Kind == Kind.Ident && x.Text.StartsWith('!') && i + 1 < t.Count && t[i + 1].IsP("(") && IsFunction(x.Text))
                {
                    int j = i;
                    string v = Term(t, ref j);
                    sb.Append(x.Ws).Append(v);
                    i = j;
                    continue;
                }
                if (x.Kind == Kind.Ident && x.Text.StartsWith('!') && env.TryGetValue(x.Text, out var val)) { sb.Append(x.Ws).Append(val); i++; continue; }
                if (x.Is("!NULL")) { sb.Append(x.Ws); i++; continue; }
                // A period ending a command inside the body starts a new line, so the result splits into commands.
                if (x.IsP(".") && (i + 1 >= t.Count || t[i + 1].Ws.Length > 0 || t[i + 1].Text.Length == 0)) { sb.Append(x.Ws).Append(".\n"); i++; continue; }
                sb.Append(x.Ws).Append(x.Text);
                i++;
            }
        }

        private int Do(List<MTok> t, int i, StringBuilder sb)
        {
            int j = i + 1;
            if (j >= t.Count || t[j].Kind != Kind.Ident) throw new SyntaxException("Macro: expected !DO !var = start !TO end or !DO !var !IN (list).");
            string var = t[j++].Text;
            List<string> values;
            if (j < t.Count && t[j].Is("!IN"))
            {
                j++;
                if (j >= t.Count || !t[j].IsP("(")) throw new SyntaxException("Macro: !IN needs a list in parentheses.");
                int close = Matching(t, j);
                var inner = new StringBuilder();
                Eval(t.GetRange(j + 1, close - j - 1), inner);
                values = Tokenize(inner.ToString()).Where(x => x.Text.Length > 0).Select(x => x.Text).ToList();
                j = close + 1;
            }
            else
            {
                if (j >= t.Count || !t[j].IsP("=")) throw new SyntaxException("Macro: expected = after the !DO variable.");
                j++;
                double from = Num(Term(t, ref j));
                if (j >= t.Count || !t[j].Is("!TO")) throw new SyntaxException("Macro: !DO needs !TO.");
                j++;
                double to = Num(Term(t, ref j));
                double by = 1;
                if (j < t.Count && t[j].Is("!BY")) { j++; by = Num(Term(t, ref j)); }
                if (by == 0) throw new SyntaxException("Macro: !BY must not be 0.");
                values = [];
                for (double v = from; by > 0 ? v <= to + 1e-9 : v >= to - 1e-9; v += by)
                {
                    values.Add(Fmt(v));
                    if (values.Count > 100000) throw new SyntaxException("Macro: the !DO loop has too many iterations.");
                }
            }
            int end = FindEnd(t, j, "!DO", "!DOEND");
            var body = t.GetRange(j, end - j);
            try
            {
                foreach (var v in values)
                {
                    if (++_iterations > 100000) throw new SyntaxException("Macro: too many loop iterations (more than 100000).");
                    env[var] = v;
                    Eval(body, sb);
                }
            }
            catch (BreakSignal) { }
            return end + 1;
        }

        private static string Fmt(double v) => v == System.Math.Floor(v) && System.Math.Abs(v) < 1e15 ? ((long)v).ToString(CultureInfo.InvariantCulture) : v.ToString("R", CultureInfo.InvariantCulture);

        private static double Num(string s) => double.TryParse(Unquote(s), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
            ? d : throw new SyntaxException($"Macro: {s} is not a number.");

        private static bool IsFunction(string name) => name.ToUpperInvariant() is "!CONCAT" or "!QUOTE" or "!UNQUOTE" or "!UPCASE" or "!LENGTH"
            or "!SUBSTR" or "!INDEX" or "!HEAD" or "!TAIL" or "!BLANKS" or "!EVAL" or "!NULL";

        /// <summary>One value: a function call, an argument or variable reference, a quoted string or a single token.</summary>
        private string Term(List<MTok> t, ref int i)
        {
            if (i >= t.Count) return "";
            var x = t[i];
            if (x.Kind == Kind.Ident && IsFunction(x.Text) && i + 1 < t.Count && t[i + 1].IsP("("))
            {
                int close = Matching(t, i + 1);
                var args = new List<string>();
                int depth = 0, s = i + 2;
                for (int j = i + 2; j <= close; j++)
                {
                    if (t[j].IsP("(")) depth++;
                    else if (t[j].IsP(")")) { if (depth == 0) { args.Add(Value(t.GetRange(s, j - s))); break; } depth--; }
                    else if (depth == 0 && t[j].IsP(",")) { args.Add(Value(t.GetRange(s, j - s))); s = j + 1; }
                }
                i = close + 1;
                return Call(x.Text.ToUpperInvariant(), args);
            }
            if (x.Is("!NULL")) { i++; return ""; }
            i++;
            if (x.Kind == Kind.Ident && env.TryGetValue(x.Text, out var v)) return v;
            return x.Text;
        }

        private string Value(List<MTok> t)
        {
            var sb = new StringBuilder();
            Eval(t, sb);
            return sb.ToString().Trim();
        }

        private string Call(string f, List<string> a)
        {
            string A(int k) => k < a.Count ? a[k] : "";
            int N(int k) => (int)Num(A(k));
            switch (f)
            {
                case "!CONCAT": return string.Concat(a.Select(Unquote));
                case "!QUOTE":
                {
                    string s = A(0);
                    if (s.Length >= 2 && (s[0] is '\'' or '"') && s[^1] == s[0]) return s;
                    return "'" + s.Replace("'", "''") + "'";
                }
                case "!UNQUOTE": return Unquote(A(0));
                case "!UPCASE": return A(0).ToUpperInvariant();
                case "!LENGTH": return Unquote(A(0)).Length.ToString(CultureInfo.InvariantCulture);
                case "!SUBSTR":
                {
                    string s = Unquote(A(0));
                    int from = System.Math.Max(1, N(1)) - 1;
                    if (from >= s.Length) return "";
                    int len = a.Count > 2 ? System.Math.Min(N(2), s.Length - from) : s.Length - from;
                    return len <= 0 ? "" : s.Substring(from, len);
                }
                case "!INDEX":
                {
                    int k = Unquote(A(0)).IndexOf(Unquote(A(1)), StringComparison.Ordinal);
                    return (k + 1).ToString(CultureInfo.InvariantCulture);
                }
                case "!HEAD": return Tokenize(A(0)).FirstOrDefault(x => x.Text.Length > 0).Text ?? "";
                case "!TAIL":
                {
                    var toks = Tokenize(A(0)).Where(x => x.Text.Length > 0).ToList();
                    return toks.Count <= 1 ? "" : Join(toks.Skip(1));
                }
                case "!BLANKS": return new string(' ', System.Math.Max(0, N(0)));
                case "!NULL": return "";
                case "!EVAL": return owner.TryExpand(A(0), out var e) ? e.Trim() : A(0);
                default: throw new SyntaxException($"Macro: unknown function {f}.");
            }
        }

        // ---- conditions -----------------------------------------------------------------------

        private bool Condition(List<MTok> t)
        {
            int i = 0;
            bool r = Or(t, ref i);
            if (i < t.Count && t[i].Text.Length > 0) throw new SyntaxException($"Macro: unexpected {t[i].Text} in the !IF condition.");
            return r;
        }

        private bool Or(List<MTok> t, ref int i)
        {
            bool r = And(t, ref i);
            while (i < t.Count && (t[i].Is("!OR") || t[i].IsP("|"))) { i++; bool b = And(t, ref i); r = r || b; }
            return r;
        }

        private bool And(List<MTok> t, ref int i)
        {
            bool r = Not(t, ref i);
            while (i < t.Count && (t[i].Is("!AND") || t[i].IsP("&"))) { i++; bool b = Not(t, ref i); r = r && b; }
            return r;
        }

        private bool Not(List<MTok> t, ref int i)
        {
            if (i < t.Count && (t[i].Is("!NOT") || t[i].IsP("~"))) { i++; return !Not(t, ref i); }
            if (i < t.Count && t[i].IsP("("))
            {
                int close = Matching(t, i);
                int j = i + 1;
                var inner = t.GetRange(i + 1, close - i - 1);
                int k = 0;
                bool r = Or(inner, ref k);
                i = close + 1;
                _ = j;
                return r;
            }
            string left = Operand(t, ref i);
            if (i >= t.Count || t[i].Text.Length == 0) return left.Length > 0;
            string op = t[i].Text.ToUpperInvariant();
            string rel = op switch
            {
                "!EQ" or "=" => "=", "!NE" or "<>" or "~=" => "<>", "!LT" or "<" => "<", "!GT" or ">" => ">", "!LE" or "<=" => "<=", "!GE" or ">=" => ">=",
                _ => "",
            };
            if (rel == "") return left.Length > 0;
            i++;
            string right = Operand(t, ref i);
            string l = Unquote(left), r2 = Unquote(right);
            int c = double.TryParse(l, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && double.TryParse(r2, NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
                ? a.CompareTo(b) : string.CompareOrdinal(l, r2);
            return rel switch { "=" => c == 0, "<>" => c != 0, "<" => c < 0, ">" => c > 0, "<=" => c <= 0, _ => c >= 0 };
        }

        private string Operand(List<MTok> t, ref int i)
        {
            if (i >= t.Count) return "";
            var x = t[i];
            // A relational operator right away means an empty operand (an argument that expanded to nothing).
            if (x.Kind == Kind.Punct && x.Text is "=" or "<>" or "~=" or "<" or ">" or "<=" or ">=") return "";
            if (x.Kind == Kind.Ident && x.Text.ToUpperInvariant() is "!EQ" or "!NE" or "!LT" or "!GT" or "!LE" or "!GE" or "!AND" or "!OR") return "";
            return Term(t, ref i);
        }
    }
}
