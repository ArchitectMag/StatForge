using System.Globalization;
using MathNet.Numerics.Distributions;
using StatForge.Core.Data;

namespace StatForge.Stats.Syntax;

/// <summary>Value of an expression: a number (NaN = system-missing) or a string.</summary>
public readonly record struct XValue(double N, string? S)
{
    public bool IsString => S != null;
    public bool IsMissing => S == null && double.IsNaN(N);
    public static XValue Num(double d) => new(d, null);
    public static XValue Str(string s) => new(double.NaN, s);
    public static readonly XValue Missing = new(double.NaN, null);
    public static XValue Bool(bool b) => new(b ? 1 : 0, null);
}

/// <summary>
/// Compiles SPSS transformation expressions (COMPUTE, IF, SELECT IF) into per-case evaluators,
/// with SPSS missing-value semantics.
/// </summary>
public sealed class ExpressionCompiler
{
    private readonly Dataset _ds;
    private readonly List<Token> _t;
    private int _p;
    private static Random Rng => StatForge.Stats.Rand.Shared;

    private readonly IReadOnlyDictionary<string, List<string>>? _vectors;
    private Func<string, Func<int, XValue>?>? _resolve;

    private ExpressionCompiler(Dataset ds, List<Token> tokens, IReadOnlyDictionary<string, List<string>>? vectors)
    {
        _ds = ds;
        _t = tokens;
        _vectors = vectors;
    }

    /// <summary>Compiles an expression. <paramref name="vectors"/> (VECTOR command) makes <c>v(i)</c> refer to the i-th element variable.</summary>
    public static Func<int, XValue> Compile(Dataset ds, List<Token> tokens, IReadOnlyDictionary<string, List<string>>? vectors = null)
    {
        var c = new ExpressionCompiler(ds, tokens, vectors);
        var f = c.Or();
        if (c._p < tokens.Count) throw new SyntaxException($"Unexpected '{tokens[c._p]}' in expression.");
        return f;
    }

    /// <summary>Compiles an expression in which <paramref name="resolve"/> may supply names that are not variables (model parameters, temporary values).</summary>
    public static Func<int, XValue> Compile(Dataset ds, List<Token> tokens, Func<string, Func<int, XValue>?> resolve)
    {
        var c = new ExpressionCompiler(ds, tokens, null) { _resolve = resolve };
        var f = c.Or();
        if (c._p < tokens.Count) throw new SyntaxException($"Unexpected '{tokens[c._p]}' in expression.");
        return f;
    }

    private Token Peek => _p < _t.Count ? _t[_p] : new Token(TokenKind.End, "");
    private bool Accept(params string[] ops)
    {
        if (ops.Any(o => Peek.Is(o))) { _p++; return true; }
        return false;
    }
    private void Expect(string p)
    {
        if (!Peek.IsPunct(p)) throw new SyntaxException($"Expected '{p}' in expression but found '{Peek}'.");
        _p++;
    }

    // ---- grammar --------------------------------------------------------------------------------

    private Func<int, XValue> Or()
    {
        var left = And();
        while (Accept("OR", "|"))
        {
            var l = left; var r = And();
            left = row =>
            {
                var a = l(row); var b = r(row);
                if (a.N == 1 || b.N == 1) return XValue.Num(1);
                if (a.IsMissing || b.IsMissing) return XValue.Missing;
                return XValue.Num(0);
            };
        }
        return left;
    }

    private Func<int, XValue> And()
    {
        var left = Not();
        while (Accept("AND", "&"))
        {
            var l = left; var r = Not();
            left = row =>
            {
                var a = l(row); var b = r(row);
                if (a.N == 0 && !a.IsMissing || b.N == 0 && !b.IsMissing) return XValue.Num(0);
                if (a.IsMissing || b.IsMissing) return XValue.Missing;
                return XValue.Num(1);
            };
        }
        return left;
    }

    private Func<int, XValue> Not()
    {
        if (Accept("NOT", "~"))
        {
            var inner = Not();
            return row => inner(row) is var v && v.IsMissing ? XValue.Missing : XValue.Num(v.N == 0 ? 1 : 0);
        }
        return Relational();
    }

    private Func<int, XValue> Relational()
    {
        var left = Additive();
        string? op = Peek.Text.ToUpperInvariant() switch
        {
            "=" or "EQ" => "=", "<>" or "~=" or "NE" => "<>", "<" or "LT" => "<", "<=" or "LE" => "<=",
            ">" or "GT" => ">", ">=" or "GE" => ">=", _ => null,
        };
        if (op == null || Peek.Kind == TokenKind.String || Peek.Kind == TokenKind.Number) return left;
        _p++;
        var l = left; var r = Additive();
        return row =>
        {
            var a = l(row); var b = r(row);
            int cmp;
            if (a.IsString || b.IsString)
            {
                if (!(a.IsString && b.IsString)) throw new SyntaxException("Cannot compare a string with a number.");
                cmp = string.CompareOrdinal(a.S!.TrimEnd(), b.S!.TrimEnd());
            }
            else
            {
                if (a.IsMissing || b.IsMissing) return XValue.Missing;
                cmp = a.N.CompareTo(b.N);
            }
            return XValue.Bool(op switch
            {
                "=" => cmp == 0, "<>" => cmp != 0, "<" => cmp < 0, "<=" => cmp <= 0, ">" => cmp > 0, _ => cmp >= 0,
            });
        };
    }

    private Func<int, XValue> Additive()
    {
        var left = Multiplicative();
        while (Peek.IsPunct("+") || Peek.IsPunct("-"))
        {
            bool plus = Peek.IsPunct("+");
            _p++;
            var l = left; var r = Multiplicative();
            left = row => Arith(l(row), r(row), (a, b) => plus ? a + b : a - b);
        }
        return left;
    }

    private Func<int, XValue> Multiplicative()
    {
        var left = Power();
        while (Peek.IsPunct("*") || Peek.IsPunct("/"))
        {
            bool mul = Peek.IsPunct("*");
            _p++;
            var l = left; var r = Power();
            left = row => Arith(l(row), r(row), (a, b) => mul ? a * b : (b == 0 ? double.NaN : a / b));
        }
        return left;
    }

    private Func<int, XValue> Power()
    {
        var left = Unary();
        if (Peek.IsPunct("**"))
        {
            _p++;
            var l = left; var r = Power();
            return row => Arith(l(row), r(row), System.Math.Pow);
        }
        return left;
    }

    private Func<int, XValue> Unary()
    {
        if (Peek.IsPunct("-"))
        {
            _p++;
            var inner = Unary();
            return row => Arith(inner(row), XValue.Num(0), (a, _) => -a);
        }
        if (Peek.IsPunct("+")) { _p++; return Unary(); }
        return Primary();
    }

    private static XValue Arith(XValue a, XValue b, Func<double, double, double> f)
    {
        if (a.IsString || b.IsString) throw new SyntaxException("Arithmetic on a string value.");
        if (a.IsMissing || b.IsMissing) return XValue.Missing;
        double r = f(a.N, b.N);
        return XValue.Num(double.IsInfinity(r) ? double.NaN : r);
    }

    private Func<int, XValue> Primary()
    {
        var t = Peek;
        switch (t.Kind)
        {
            case TokenKind.Number:
                _p++;
                return _ => XValue.Num(t.Number);
            case TokenKind.String:
                _p++;
                return _ => XValue.Str(t.Text);
            case TokenKind.Punct when t.IsPunct("("):
                _p++;
                var inner = Or();
                Expect(")");
                return inner;
            case TokenKind.Identifier:
                _p++;
                if (t.Is("$CASENUM")) return row => XValue.Num(row + 1);
                if (t.Is("$SYSMIS")) return _ => XValue.Missing;
                if (Peek.IsPunct("(") && _vectors != null && _vectors.TryGetValue(t.Text, out var elems)) return VectorElement(t.Text, elems);
                if (Peek.IsPunct("(")) return Function(t.Text);
                if (_resolve?.Invoke(t.Text) is { } named) return named;
                var v = _ds.Find(t.Text) ?? throw new SyntaxException($"Variable {t.Text} does not exist.");
                return VariableRef(v, userMissingAsMissing: true);
            default:
                throw new SyntaxException($"Unexpected '{t}' in expression.");
        }
    }

    private Func<int, XValue> VariableRef(Variable v, bool userMissingAsMissing)
    {
        if (v.IsString)
        {
            var col = _ds.GetString(v);
            return row => XValue.Str(col[row]);
        }
        var n = _ds.GetNumeric(v);
        return row =>
        {
            double d = n[row];
            if (userMissingAsMissing && v.Missing.IsUserMissing(d)) return XValue.Missing;
            return XValue.Num(d);
        };
    }

    /// <summary>v(index): the element variable selected per case; an index out of range gives system-missing.</summary>
    private Func<int, XValue> VectorElement(string name, List<string> elems)
    {
        Expect("(");
        var index = Or();
        Expect(")");
        var refs = elems.Select(e => VariableRef(_ds.Find(e) ?? throw new SyntaxException($"Vector {name}: variable {e} does not exist."), true)).ToArray();
        return row =>
        {
            var i = index(row);
            if (i.IsMissing || i.IsString) return XValue.Missing;
            int k = (int)System.Math.Truncate(i.N);
            return k >= 1 && k <= refs.Length ? refs[k - 1](row) : XValue.Missing;
        };
    }

    // ---- functions ------------------------------------------------------------------------------

    private sealed record Format(Func<int, XValue> Arg, int Width, int Decimals, bool Comma, bool Dollar);

    /// <summary>"(expr, Fw.d)" for NUMBER and STRING; null (position restored) when the second argument is not a format.</summary>
    private Format? FormatArg()
    {
        int save = _p;
        _p++;
        var arg = Or();
        if (!Peek.IsPunct(",") || _p + 1 >= _t.Count || _t[_p + 1].Kind != TokenKind.Identifier) { _p = save; return null; }
        var m = System.Text.RegularExpressions.Regex.Match(_t[_p + 1].Text, @"^(F|N|COMMA|DOLLAR|DOT|E|A|PCT)(\d+)(?:\.(\d+))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success || _ds.Find(_t[_p + 1].Text) != null) { _p = save; return null; }
        _p += 2;
        int dec = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0;
        // A decimal part lexed as a separate number (F8 .2).
        if (!m.Groups[3].Success && Peek.Kind == TokenKind.Number && Peek.Text.StartsWith('.')) { dec = (int)System.Math.Round(Peek.Number * System.Math.Pow(10, Peek.Text.Length - 1)); _p++; }
        Expect(")");
        string kind = m.Groups[1].Value.ToUpperInvariant();
        return new Format(arg, int.Parse(m.Groups[2].Value), dec, kind is "COMMA" or "DOLLAR", kind == "DOLLAR");
    }

    private List<Func<int, XValue>> Args()
    {
        Expect("(");
        var args = new List<Func<int, XValue>>();
        if (Peek.IsPunct(")")) { _p++; return args; }
        while (true)
        {
            // Variable ranges inside statistical functions: MEAN(a TO d).
            if (Peek.Kind == TokenKind.Identifier && _p + 2 < _t.Count && _t[_p + 1].Is("TO") && _ds.Find(Peek.Text) != null)
            {
                int pos = _p;
                foreach (var v in VarList.Resolve(_ds, _t, ref pos, stopAtKeyword: true)) args.Add(VariableRef(v, true));
                _p = pos;
            }
            else args.Add(Or());
            if (Peek.IsPunct(",")) { _p++; continue; }
            Expect(")");
            return args;
        }
    }

    private Func<int, XValue> Function(string rawName)
    {
        string name = rawName.ToUpperInvariant();
        int minValid = 1;
        int dot = name.LastIndexOf('.');
        if (dot > 0 && int.TryParse(name[(dot + 1)..], out int mv)) { minValid = mv; name = name[..dot]; }

        // Functions that take a variable, not a value.
        if (name is "MISSING" or "SYSMIS" or "VALUE" or "NMISS" or "NVALID" && Peek.IsPunct("("))
        {
            int save = _p;
            _p++;
            if (Peek.Kind == TokenKind.Identifier && _ds.Find(Peek.Text) is { } v0 && (_t.Count > _p + 1 && (_t[_p + 1].IsPunct(")") || _t[_p + 1].IsPunct(",") || _t[_p + 1].Is("TO"))))
            {
                int pos = _p;
                var vars = VarList.Resolve(_ds, _t, ref pos, stopAtKeyword: true);
                while (_t.Count > pos && _t[pos].IsPunct(","))
                {
                    pos++;
                    vars.AddRange(VarList.Resolve(_ds, _t, ref pos, stopAtKeyword: true));
                }
                _p = pos;
                Expect(")");
                var raw = vars.Select(v => VariableRef(v, userMissingAsMissing: false)).ToList();
                return name switch
                {
                    "VALUE" => raw[0],
                    "SYSMIS" => row => XValue.Bool(!vars[0].IsString && double.IsNaN(raw[0](row).N)),
                    "MISSING" => row => XValue.Bool(IsMissing(vars[0], raw[0](row))),
                    "NMISS" => row => XValue.Num(vars.Select((v, i) => IsMissing(v, raw[i](row))).Count(b => b)),
                    _ => row => XValue.Num(vars.Select((v, i) => IsMissing(v, raw[i](row))).Count(b => !b)),
                };
            }
            _p = save;
        }

        // NUMBER(string, format) and STRING(number, format): the second argument is a format such as F8.2.
        if (name is "NUMBER" or "STRING" && Peek.IsPunct("(") && FormatArg() is { } fmt)
        {
            var arg = fmt.Arg;
            int w = fmt.Width, d = fmt.Decimals;
            if (name == "NUMBER")
                return row =>
                {
                    string text = S(arg(row));
                    if (w > 0 && text.Length > w) text = text[..w];
                    text = text.Trim().Replace(",", fmt.Comma ? "" : ",").Replace("$", "");
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return XValue.Num(double.NaN);
                    if (d > 0 && !text.Contains('.') && !text.Contains('e', StringComparison.OrdinalIgnoreCase)) v /= System.Math.Pow(10, d);
                    return XValue.Num(v);
                };
            return row =>
            {
                var x = arg(row);
                if (x.IsMissing) return XValue.Str(w > 0 ? new string(' ', w - 1) + "." : "");
                string t = fmt.Comma ? x.N.ToString("#,0." + new string('0', d), CultureInfo.InvariantCulture).TrimEnd('.') : x.N.ToString("F" + d, CultureInfo.InvariantCulture);
                if (fmt.Dollar) t = "$" + t;
                if (w > 0 && t.Length > w) t = new string('*', w);
                return XValue.Str(w > 0 ? t.PadLeft(w) : t);
            };
        }

        var a = Args();
        Func<int, XValue> Num1(Func<double, double> f)
        {
            if (a.Count != 1) throw new SyntaxException($"{name} requires one argument.");
            return row => Arith(a[0](row), XValue.Num(0), (x, _) => f(x));
        }
        double[] Valid(int row) => a.Select(f => f(row)).Where(x => !x.IsMissing && !x.IsString).Select(x => x.N).ToArray();
        Func<int, XValue> Stat(Func<double[], double> f, int min = 1) => row =>
        {
            var v = Valid(row);
            return v.Length >= System.Math.Max(min, minValid) ? XValue.Num(f(v)) : XValue.Missing;
        };
        string S(XValue x) => x.S ?? throw new SyntaxException($"{name} requires a string argument.");

        return name switch
        {
            // MISSING / SYSMIS / VALUE of an expression (e.g. a vector element): only system-missing is known here.
            "MISSING" or "SYSMIS" when a.Count == 1 => row => XValue.Bool(a[0](row).IsMissing),
            "VALUE" when a.Count == 1 => a[0],
            "ABS" => Num1(System.Math.Abs),
            "SQRT" => Num1(x => x < 0 ? double.NaN : System.Math.Sqrt(x)),
            "EXP" => Num1(System.Math.Exp),
            "LN" => Num1(x => x <= 0 ? double.NaN : System.Math.Log(x)),
            "LG10" => Num1(x => x <= 0 ? double.NaN : System.Math.Log10(x)),
            "SIN" => Num1(System.Math.Sin), "COS" => Num1(System.Math.Cos), "TAN" => Num1(System.Math.Tan),
            "ARSIN" or "ASIN" => Num1(System.Math.Asin), "ARTAN" or "ATAN" => Num1(System.Math.Atan), "ARCOS" or "ACOS" => Num1(System.Math.Acos),
            "TRUNC" => Num1(System.Math.Truncate),
            "RND" when a.Count == 1 => Num1(x => System.Math.Round(x, MidpointRounding.AwayFromZero)),
            "RND" => row => Arith(a[0](row), a[1](row), (x, m) => m == 0 ? double.NaN : System.Math.Round(x / m, MidpointRounding.AwayFromZero) * m),
            "MOD" => row => Arith(a[0](row), a[1](row), (x, m) => m == 0 ? double.NaN : x % m), // sign follows x, as in SPSS
            "MEAN" => Stat(v => v.Average()),
            "SUM" => Stat(v => v.Sum()),
            "MIN" => Stat(v => v.Min()),
            "MAX" => Stat(v => v.Max()),
            "SD" => Stat(v => System.Math.Sqrt(Variance(v)), 2),
            "VARIANCE" => Stat(Variance, 2),
            "CFVAR" => Stat(v => System.Math.Sqrt(Variance(v)) / v.Average(), 2),
            "MEDIAN" => Stat(v => MathNet.Numerics.Statistics.Statistics.Median(v)),
            "ANY" => row =>
            {
                var x = a[0](row);
                if (x.IsMissing) return XValue.Missing;
                return XValue.Bool(a.Skip(1).Any(f => Equal(x, f(row))));
            },
            "RANGE" => row =>
            {
                var x = a[0](row);
                if (x.IsMissing) return XValue.Missing;
                for (int i = 1; i + 1 < a.Count; i += 2)
                    if (Compare(x, a[i](row)) >= 0 && Compare(x, a[i + 1](row)) <= 0) return XValue.Num(1);
                return XValue.Num(0);
            },
            "CONCAT" => row => XValue.Str(string.Concat(a.Select(f => S(f(row))))),
            "LENGTH" or "CHAR.LENGTH" => row => XValue.Num(S(a[0](row)).TrimEnd().Length),
            "UPCASE" => row => XValue.Str(S(a[0](row)).ToUpper(CultureInfo.CurrentCulture)),
            "LOWER" => row => XValue.Str(S(a[0](row)).ToLower(CultureInfo.CurrentCulture)),
            "LTRIM" => row => XValue.Str(S(a[0](row)).TrimStart()),
            "RTRIM" => row => XValue.Str(S(a[0](row)).TrimEnd()),
            "SUBSTR" or "CHAR.SUBSTR" => row =>
            {
                string s = S(a[0](row));
                int pos = (int)a[1](row).N - 1;
                if (pos < 0 || pos >= s.Length) return XValue.Str("");
                int len = a.Count > 2 ? (int)a[2](row).N : s.Length - pos;
                return XValue.Str(s.Substring(pos, System.Math.Clamp(len, 0, s.Length - pos)));
            },
            "INDEX" or "CHAR.INDEX" => row => XValue.Num(S(a[0](row)).IndexOf(S(a[1](row)), StringComparison.Ordinal) + 1),
            "NUMBER" => row => XValue.Num(double.TryParse(S(a[0](row)).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN),
            "STRING" => row => a[0](row) is var x && x.IsMissing ? XValue.Str("") : XValue.Str(x.N.ToString(CultureInfo.InvariantCulture)),
            "CDF.NORMAL" => row => Arith3(a, row, (x, m, s) => Normal.CDF(m, s, x)),
            "IDF.NORMAL" => row => Arith3(a, row, (p, m, s) => Normal.InvCDF(m, s, p)),
            "RV.NORMAL" => row => Arith(a[0](row), a[1](row), (m, s) => Normal.Sample(Rng, m, s)),
            "RV.UNIFORM" => row => Arith(a[0](row), a[1](row), (lo, hi) => lo + Rng.NextDouble() * (hi - lo)),
            "CDFNORM" => Num1(x => Normal.CDF(0, 1, x)),
            "PROBIT" => Num1(p => p <= 0 || p >= 1 ? double.NaN : Normal.InvCDF(0, 1, p)),
            "UNIFORM" => Num1(x => Rng.NextDouble() * x),
            "NORMAL" => Num1(sd => Normal.Sample(Rng, 0, sd)),
            "XDATE.YEAR" => Num1(s => SpssDate.FromSeconds(s).Year),
            "XDATE.MONTH" => Num1(s => SpssDate.FromSeconds(s).Month),
            "XDATE.MDAY" => Num1(s => SpssDate.FromSeconds(s).Day),
            "DATE.DMY" => row => Arith3(a, row, (d, m, y) => SpssDate.ToSeconds(new DateTime((int)y, (int)m, (int)d))),
            "DATE.MDY" => row => Arith3(a, row, (m, d, y) => SpssDate.ToSeconds(new DateTime((int)y, (int)m, (int)d))),
            "CTIME.DAYS" => Num1(s => s / 86400.0),
            _ => throw new SyntaxException($"Unknown function {rawName}."),
        };
    }

    private static XValue Arith3(List<Func<int, XValue>> a, int row, Func<double, double, double, double> f)
    {
        var x = a[0](row); var y = a[1](row); var z = a[2](row);
        if (x.IsMissing || y.IsMissing || z.IsMissing) return XValue.Missing;
        try { return XValue.Num(f(x.N, y.N, z.N)); }
        catch (ArgumentException) { return XValue.Missing; }
    }

    private static bool IsMissing(Variable v, XValue x) =>
        v.IsString ? v.Missing.IsUserMissing(x.S ?? "") : double.IsNaN(x.N) || v.Missing.IsUserMissing(x.N);

    private static double Variance(double[] v)
    {
        double m = v.Average();
        return v.Sum(x => (x - m) * (x - m)) / (v.Length - 1);
    }

    private static bool Equal(XValue a, XValue b) => Compare(a, b) == 0;

    private static int Compare(XValue a, XValue b) =>
        a.IsString && b.IsString ? string.CompareOrdinal(a.S!.TrimEnd(), b.S!.TrimEnd())
        : a.IsString || b.IsString ? int.MinValue
        : a.N.CompareTo(b.N);
}
