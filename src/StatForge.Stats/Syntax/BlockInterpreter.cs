using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StatForge.Core.Data;

namespace StatForge.Stats.Syntax;

/// <summary>
/// Case-by-case transformation programs: DO IF / ELSE IF / ELSE / END IF, LOOP / BREAK / END LOOP,
/// COMPUTE and IF inside them, vector elements as targets, and the DO REPEAT macro.
/// Like SPSS, every statement of a structure runs for one case before the next case starts.
/// </summary>
internal static partial class BlockInterpreter
{
    private const int MaxIndexedLoops = 1_000_000;

    private static readonly string[][] Heads =
        [["DO", "IF"], ["DO", "REPEAT"], ["ELSE", "IF"], ["END", "IF"], ["END", "LOOP"], ["END", "REPEAT"]];

    /// <summary>Command keyword(s) of a command text, upper case ("DO IF", "LOOP", "COMPUTE", ...).</summary>
    public static string Head(string text)
    {
        // Only the first words matter (BEGIN DATA commands can be long).
        var t = Lexer.Tokenize(text.Length > 200 ? text[..200] : text);
        if (t.Count == 0) return "";
        foreach (var h in Heads)
            if (t.Count >= 2 && t[0].Is(h[0]) && t[1].Is(h[1])) return h[0] + " " + h[1];
        return t[0].Text.ToUpperInvariant();
    }

    public static bool IsStart(string head) => head is "DO IF" or "LOOP" or "DO REPEAT";
    public static bool IsEnd(string head) => head is "END IF" or "END LOOP" or "END REPEAT";
    public static string EndOf(string head) => head switch { "DO IF" => "END IF", "LOOP" => "END LOOP", _ => "END REPEAT" };

    /// <summary>Index of the command that closes the structure starting at <paramref name="start"/>, or -1.</summary>
    public static int FindEnd(IReadOnlyList<string> commands, int start)
    {
        var stack = new Stack<string>();
        for (int i = start; i < commands.Count; i++)
        {
            string h = Head(commands[i]);
            if (IsStart(h)) stack.Push(h);
            else if (IsEnd(h))
            {
                if (stack.Count == 0 || EndOf(stack.Peek()) != h) return -1;
                stack.Pop();
                if (stack.Count == 0) return i;
            }
        }
        return -1;
    }

    /// <summary>True for "COMPUTE v(i) = ..." or "IF (c) v(i) = ..." where v is a defined vector.</summary>
    public static bool HasVectorTarget(string text, IReadOnlyDictionary<string, List<string>> vectors)
    {
        var cmd = Command.Parse(text);
        var raw = cmd.Raw;
        int pos = 0;
        if (cmd.Name == "IF") pos = SkipParens(raw, 0);
        return pos + 1 < raw.Count && raw[pos].Kind == TokenKind.Identifier && raw[pos + 1].IsPunct("(") && vectors.ContainsKey(raw[pos].Text);
    }

    private static int SkipParens(List<Token> raw, int pos)
    {
        if (pos >= raw.Count || !raw[pos].IsPunct("(")) return pos;
        int depth = 0;
        for (int i = pos; i < raw.Count; i++)
        {
            if (raw[i].IsPunct("(")) depth++;
            if (raw[i].IsPunct(")") && --depth == 0) return i + 1;
        }
        throw new SyntaxException("Unbalanced parentheses.");
    }

    // ---- DO REPEAT ------------------------------------------------------------------------------

    /// <summary>Expands DO REPEAT stand-in variables into one copy of the inner commands per replacement value.</summary>
    public static List<string> ExpandRepeat(Session s, List<string> block)
    {
        var header = Command.Parse(block[0]);
        var standIns = new List<(string Name, List<string> Values)>();
        foreach (var g in Commands.Transforms.SlashGroups(header.Raw))
        {
            if (g.Count < 3 || g[0].Kind != TokenKind.Identifier || !g[1].IsPunct("="))
                throw new SyntaxException("DO REPEAT: expected stand-in = replacement list.");
            standIns.Add((g[0].Text, ReplacementList(s.Dataset, g.Skip(2).ToList())));
        }
        if (standIns.Count == 0) throw new SyntaxException("DO REPEAT: no stand-in variable was defined.");
        int n = standIns[0].Values.Count;
        if (standIns.Any(x => x.Values.Count != n))
            throw new SyntaxException("DO REPEAT: all replacement lists must have the same number of items.");

        var body = block.Skip(1).Take(block.Count - 2).ToList();
        var result = new List<string>();
        for (int k = 0; k < n; k++)
            foreach (var cmd in body)
                result.Add(Substitute(cmd, standIns.ToDictionary(x => x.Name, x => x.Values[k], StringComparer.OrdinalIgnoreCase)));
        return result;
    }

    private static List<string> ReplacementList(Dataset ds, List<Token> t)
    {
        var list = new List<string>();
        for (int i = 0; i < t.Count; i++)
        {
            var tok = t[i];
            if (tok.IsPunct(",")) continue;
            bool range = i + 2 < t.Count && t[i + 1].Is("TO");
            if (tok.Kind == TokenKind.Number)
            {
                if (range && t[i + 2].Kind == TokenKind.Number)
                {
                    for (double v = tok.Number; v <= t[i + 2].Number; v++) list.Add(v.ToString(CultureInfo.InvariantCulture));
                    i += 2;
                }
                else list.Add(tok.Text);
            }
            else if (tok.Kind == TokenKind.String) list.Add("'" + tok.Text.Replace("'", "''") + "'");
            else if (tok.IsPunct("-") && i + 1 < t.Count && t[i + 1].Kind == TokenKind.Number) { list.Add("-" + t[i + 1].Text); i++; }
            else if (tok.Kind == TokenKind.Identifier)
            {
                if (range)
                {
                    list.AddRange(NameRange(ds, tok.Text, t[i + 2].Text));
                    i += 2;
                }
                else list.Add(tok.Text);
            }
            else throw new SyntaxException($"DO REPEAT: unexpected '{tok}' in a replacement list.");
        }
        return list;
    }

    /// <summary>"a TO d": existing variables in file order, otherwise new names with a numeric suffix (x1 TO x5).</summary>
    internal static List<string> NameRange(Dataset ds, string from, string to)
    {
        int a = ds.IndexOf(from), b = ds.IndexOf(to);
        if (a >= 0 && b >= a) return ds.Variables.Skip(a).Take(b - a + 1).Select(v => v.Name).ToList();
        var ma = SuffixRegex().Match(from);
        var mb = SuffixRegex().Match(to);
        if (!ma.Success || !mb.Success || !ma.Groups[1].Value.Equals(mb.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
            throw new SyntaxException($"\"{from} TO {to}\" is not a valid variable range.");
        int lo = int.Parse(ma.Groups[2].Value), hi = int.Parse(mb.Groups[2].Value);
        if (hi < lo) throw new SyntaxException($"In \"{from} TO {to}\" the second number is smaller than the first.");
        int width = ma.Groups[2].Value.Length;
        return Enumerable.Range(lo, hi - lo + 1).Select(k => ma.Groups[1].Value + k.ToString(new string('0', width))).ToList();
    }

    [GeneratedRegex(@"^(.*?)(\d+)$")]
    private static partial Regex SuffixRegex();

    /// <summary>Replaces whole identifiers outside quoted strings.</summary>
    private static string Substitute(string text, Dictionary<string, string> map)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c is '\'' or '"')
            {
                int j = i + 1;
                while (j < text.Length && !(text[j] == c && (j + 1 >= text.Length || text[j + 1] != c))) j += text[j] == c ? 2 : 1;
                sb.Append(text, i, System.Math.Min(j + 1, text.Length) - i);
                i = j + 1;
                continue;
            }
            if (char.IsLetter(c) || c is '@' or '#' or '$' or '_')
            {
                int j = i;
                while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] is '_' or '.' or '@' or '#' or '$')) j++;
                while (j > i + 1 && text[j - 1] == '.') j--;
                string id = text[i..j];
                sb.Append(map.TryGetValue(id, out var rep) ? rep : id);
                i = j;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    // ---- statements -----------------------------------------------------------------------------

    private enum Flow { Next, Break, Stop }

    private abstract class Stmt
    {
        public abstract void Compile(Program p);
        public abstract Flow Exec(int row);
    }

    private sealed class Program(Session s, Dataset? ds = null, InputContext? input = null)
    {
        public Session S { get; } = s;
        public Dataset Ds => ds ?? S.Dataset;
        public InputContext? Input => input;
        public Func<int, XValue> Expr(List<Token> t) => ExpressionCompiler.Compile(Ds, t, S.Vectors);
    }

    private sealed class Assign(string target, List<Token>? index, List<Token> expr, List<Token>? cond) : Stmt
    {
        public string Target => target;
        public bool IsVector => index != null;
        private Func<int, XValue> _value = null!;
        private Func<int, XValue>? _cond, _index;
        private Action<int, XValue>[] _writers = [];

        public override void Compile(Program p)
        {
            _value = p.Expr(expr);
            _cond = cond == null ? null : p.Expr(cond);
            if (index != null)
            {
                _index = p.Expr(index);
                _writers = p.S.Vectors[target].Select(n => Writer(p.Ds, p.Ds.Find(n)!)).ToArray();
            }
            else _writers = [Writer(p.Ds, p.Ds.Find(target)!)];
        }

        private static Action<int, XValue> Writer(Dataset ds, Variable v)
        {
            if (v.IsString)
            {
                var col = ds.GetString(v);
                return (row, x) =>
                {
                    if (!x.IsString) throw new SyntaxException($"A numeric value cannot be assigned to the string variable {v.Name}.");
                    col[row] = x.S!.Length > v.Width ? x.S[..v.Width] : x.S;
                };
            }
            var n = ds.GetNumeric(v);
            return (row, x) =>
            {
                if (x.IsString) throw new SyntaxException($"A string value cannot be assigned to the numeric variable {v.Name}.");
                n[row] = x.N;
            };
        }

        public override Flow Exec(int row)
        {
            if (_cond != null && _cond(row).N != 1) return Flow.Next;
            int k = 0;
            if (_index != null)
            {
                var ix = _index(row);
                if (ix.IsMissing || ix.IsString) return Flow.Next;
                k = (int)System.Math.Truncate(ix.N) - 1;
                if (k < 0 || k >= _writers.Length) return Flow.Next;   // SPSS: out-of-range index leaves the case unchanged
            }
            _writers[k](row, _value(row));
            return Flow.Next;
        }
    }

    private sealed class DoIf(List<(List<Token>? Cond, List<Stmt> Body)> branches) : Stmt
    {
        public List<(List<Token>? Cond, List<Stmt> Body)> Branches => branches;
        private Func<int, XValue>?[] _conds = [];

        public override void Compile(Program p)
        {
            _conds = branches.Select(b => b.Cond == null ? null : p.Expr(b.Cond)).ToArray();
            foreach (var b in branches) foreach (var st in b.Body) st.Compile(p);
        }

        public override Flow Exec(int row)
        {
            for (int i = 0; i < branches.Count; i++)
            {
                if (_conds[i] is { } c)
                {
                    var v = c(row);
                    if (v.IsMissing) return Flow.Next;   // missing condition: the whole structure is skipped
                    if (v.N != 1) continue;
                }
                return RunAll(branches[i].Body, row);
            }
            return Flow.Next;
        }
    }

    private sealed class Loop(string? indexVar, List<Token>? from, List<Token>? to, List<Token>? by, List<Token>? loopIf, List<Token>? endIf, List<Stmt> body) : Stmt
    {
        public string? IndexVar => indexVar;
        public List<Stmt> Body => body;
        private Func<int, XValue>? _from, _to, _by, _loopIf, _endIf;
        private NumericColumn? _index;
        private int _maxLoops = 40;

        public override void Compile(Program p)
        {
            _maxLoops = p.S.MaxLoops;
            if (indexVar != null)
            {
                _index = p.Ds.GetNumeric(p.Ds.Find(indexVar)!);
                _from = p.Expr(from!);
                _to = p.Expr(to!);
                _by = by == null ? null : p.Expr(by);
            }
            _loopIf = loopIf == null ? null : p.Expr(loopIf);
            _endIf = endIf == null ? null : p.Expr(endIf);
            foreach (var st in body) st.Compile(p);
        }

        public override Flow Exec(int row)
        {
            double i = 0, last = 0, step = 1;
            if (_index != null)
            {
                var f = _from!(row); var t = _to!(row); var b = _by?.Invoke(row) ?? XValue.Num(1);
                if (f.IsMissing || t.IsMissing || b.IsMissing || b.N == 0) return Flow.Next;
                i = f.N; last = t.N; step = b.N;
            }
            int limit = _index != null ? MaxIndexedLoops : _maxLoops;
            for (int n = 0; n < limit; n++)
            {
                if (_index != null)
                {
                    if (step > 0 ? i > last : i < last) break;
                    _index[row] = i;
                }
                if (_loopIf != null && _loopIf(row).N != 1) break;
                var flow = RunAll(body, row);
                if (flow == Flow.Stop) return Flow.Stop;
                if (flow == Flow.Break) break;
                if (_endIf != null && _endIf(row).N == 1) break;
                i += step;
            }
            return Flow.Next;
        }
    }

    private sealed class Break : Stmt
    {
        public override void Compile(Program p) { }
        public override Flow Exec(int row) => Flow.Break;
    }

    private static Flow RunAll(List<Stmt> body, int row)
    {
        foreach (var st in body)
            if (st.Exec(row) is var f and not Flow.Next) return f;
        return Flow.Next;
    }

    // ---- parsing --------------------------------------------------------------------------------

    private static List<Stmt> ParseList(Session s, List<string> cmds, ref int i, params string[] stopAt)
    {
        var list = new List<Stmt>();
        while (i < cmds.Count)
        {
            var cmd = Command.Parse(cmds[i]);
            string head = cmd.Name;
            if (stopAt.Contains(head)) return list;
            i++;
            switch (head)
            {
                case "COMPUTE":
                    list.Add(ParseAssign(cmd.Raw, null));
                    break;
                case "IF":
                {
                    int close = SkipParens(cmd.Raw, 0);
                    if (close == 0) throw new SyntaxException("IF: the condition must be in parentheses.");
                    list.Add(ParseAssign(cmd.Raw.Skip(close).ToList(), cmd.Raw.Skip(1).Take(close - 2).ToList()));
                    break;
                }
                case "DO IF":
                {
                    var branches = new List<(List<Token>?, List<Stmt>)>();
                    var cond = cmd.Raw;
                    while (true)
                    {
                        var body = ParseList(s, cmds, ref i, "ELSE IF", "ELSE", "END IF");
                        branches.Add((cond, body));
                        if (i >= cmds.Count) throw new SyntaxException("DO IF has no matching END IF.");
                        var next = Command.Parse(cmds[i++]);
                        if (next.Name == "END IF") break;
                        if (cond == null) throw new SyntaxException("ELSE must be the last clause of DO IF.");
                        cond = next.Name == "ELSE IF" ? next.Raw : null;
                    }
                    list.Add(new DoIf(branches));
                    break;
                }
                case "LOOP":
                {
                    var (index, from, to, by, loopIf) = ParseLoopHeader(cmd.Raw);
                    var body = ParseList(s, cmds, ref i, "END LOOP");
                    if (i >= cmds.Count) throw new SyntaxException("LOOP has no matching END LOOP.");
                    var end = Command.Parse(cmds[i++]);
                    List<Token>? endIf = end.Raw.Count > 0 && end.Raw[0].Is("IF") ? end.Raw.Skip(1).ToList() : null;
                    list.Add(new Loop(index, from, to, by, loopIf, endIf, body));
                    break;
                }
                case "BREAK":
                    list.Add(new Break());
                    break;
                case "VECTOR":
                    DataManagementVector(s, cmd);
                    break;
                case "EXECUTE":
                    break;
                default:
                    if (_input != null && ParseInputStatement(s, cmd, list)) break;
                    throw new SyntaxException($"{head} is not supported inside DO IF / LOOP structures (supported: COMPUTE, IF, DO IF, LOOP, BREAK, VECTOR).");
            }
        }
        return list;
    }

    private static void DataManagementVector(Session s, Command cmd) => Commands.DataManagement.DefineVectors(s, cmd);

    private static Assign ParseAssign(List<Token> raw, List<Token>? cond)
    {
        if (raw.Count < 3 || raw[0].Kind != TokenKind.Identifier) throw new SyntaxException("Expected \"target = expression\".");
        if (raw[1].IsPunct("="))
            return new Assign(raw[0].Text, null, raw.Skip(2).ToList(), cond);
        if (raw[1].IsPunct("("))
        {
            int close = SkipParens(raw, 1);
            if (close >= raw.Count || !raw[close].IsPunct("=")) throw new SyntaxException("Expected \"vector(index) = expression\".");
            return new Assign(raw[0].Text, raw.Skip(2).Take(close - 3).ToList(), raw.Skip(close + 1).ToList(), cond);
        }
        throw new SyntaxException("Expected \"target = expression\".");
    }

    private static (string?, List<Token>?, List<Token>?, List<Token>?, List<Token>?) ParseLoopHeader(List<Token> raw)
    {
        int ifAt = TopLevel(raw, "IF");
        List<Token>? loopIf = ifAt >= 0 ? raw.Skip(ifAt + 1).ToList() : null;
        var spec = ifAt >= 0 ? raw.Take(ifAt).ToList() : raw;
        if (spec.Count == 0) return (null, null, null, null, loopIf);
        if (spec.Count < 3 || spec[0].Kind != TokenKind.Identifier || !spec[1].IsPunct("="))
            throw new SyntaxException("LOOP: expected index = first TO last [BY increment].");
        int toAt = TopLevel(spec, "TO");
        if (toAt < 0) throw new SyntaxException("LOOP: the index specification needs TO.");
        int byAt = TopLevel(spec, "BY");
        var from = spec.Skip(2).Take(toAt - 2).ToList();
        var to = spec.Skip(toAt + 1).Take((byAt < 0 ? spec.Count : byAt) - toAt - 1).ToList();
        var by = byAt < 0 ? null : spec.Skip(byAt + 1).ToList();
        return (spec[0].Text, from, to, by, loopIf);
    }

    private static int TopLevel(List<Token> t, string keyword)
    {
        int depth = 0;
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i].IsPunct("(")) depth++;
            else if (t[i].IsPunct(")")) depth--;
            else if (depth == 0 && t[i].Is(keyword)) return i;
        }
        return -1;
    }

    // ---- execution ------------------------------------------------------------------------------

    /// <summary>Runs one structure (or a single vector COMPUTE) over all cases as one undoable transformation.</summary>
    public static void Run(Session s, List<string> block)
    {
        s.Editor.Transform(Head(block[0]), () =>
        {
            int i = 0;
            List<Stmt> program;
            Commands.DataManagement.InsideBlock = true;
            try { program = ParseList(s, block, ref i); }
            finally { Commands.DataManagement.InsideBlock = false; }
            if (i < block.Count) throw new SyntaxException($"Unexpected {Head(block[i])}.");

            // Targets and loop indexes are created before compiling, so expressions can refer to them.
            var ds = s.Dataset;
            var scratch = new List<string>();
            foreach (var name in Targets(program))
            {
                if (ds.Find(name) != null) continue;
                if (!Variable.IsValidName(name, out var err)) throw new SyntaxException(err);
                ds.AddVariable(name);
                if (name.StartsWith('#')) scratch.Add(name);
            }
            var p = new Program(s);
            foreach (var st in program) st.Compile(p);

            // Scratch variables start at 0 and keep their value from case to case.
            var scratchCols = scratch.Select(n => ds.GetNumeric(ds.Find(n)!)).ToList();
            for (int row = 0; row < ds.CaseCount; row++)
            {
                foreach (var col in scratchCols) col[row] = row == 0 ? 0 : col[row - 1];
                RunAll(program, row);
            }
            foreach (var n in scratch) ds.RemoveVariable(ds.IndexOf(n));
            ds.NotifyReset();
        });
    }

    private static IEnumerable<string> Targets(IEnumerable<Stmt> stmts)
    {
        foreach (var st in stmts)
        {
            switch (st)
            {
                case Assign a when !a.IsVector: yield return a.Target; break;
                case DoIf d:
                    foreach (var b in d.Branches) foreach (var n in Targets(b.Body)) yield return n;
                    break;
                case Loop l:
                    if (l.IndexVar != null) yield return l.IndexVar;
                    foreach (var n in Targets(l.Body)) yield return n;
                    break;
            }
        }
    }
}
