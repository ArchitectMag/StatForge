using System.Globalization;
using System.Text;
using StatForge.Core.Data;

namespace StatForge.IO.Foreign;

/// <summary>
/// SPSS portable files (.por): IMPORT reads them, EXPORT writes them. The format is text: 80-character lines, a
/// character translation table, then tagged records whose numbers are written in base 30.
/// </summary>
public static class PortableFile
{
    // Portable character codes 64..155 in the standard order.
    private const string Standard = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz .<(+|&[]!$*);^-/|,%_>?`:#@'=\"";

    public static Dataset Read(string path)
    {
        var raw = File.ReadAllBytes(path);
        // Lines are 80 characters; line breaks are not data and short lines are padded with spaces.
        var bytes = new List<byte>(raw.Length);
        int col = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            byte b = raw[i];
            if (b is (byte)'\r' or (byte)'\n')
            {
                if (b == '\r' && i + 1 < raw.Length && raw[i + 1] == '\n') i++;
                if (bytes.Count >= 464) while (col < 80 && col > 0) { bytes.Add((byte)' '); col++; }
                col = 0;
                continue;
            }
            bytes.Add(b);
            if (++col == 80) col = 0;
        }
        if (bytes.Count < 464) throw new InvalidDataException("This is not an SPSS portable file (it is too short).");
        // Translation: file byte → portable code (from the table at offset 200) → standard character.
        var map = new char[256];
        for (int i = 0; i < 256; i++) map[i] = (char)i;
        var seen = new HashSet<byte>();
        for (int code = 64; code < 64 + Standard.Length; code++)
        {
            byte local = bytes[200 + code];
            if (seen.Add(local)) map[local] = Standard[code - 64];
        }
        var text = new StringBuilder(bytes.Count);
        foreach (var b in bytes) text.Append(map[b]);
        string s = text.ToString();
        if (s.Substring(456, 8) != "SPSSPORT") throw new InvalidDataException("This is not an SPSS portable file (SPSSPORT signature missing).");
        return new Parser(s, 464).Parse();
    }

    private sealed class Parser(string s, int pos)
    {
        private int _p = pos;

        private char Peek() => _p < s.Length ? s[_p] : 'Z';
        private char Next() => _p < s.Length ? s[_p++] : 'Z';

        private static int Digit(char c) => c is >= '0' and <= '9' ? c - '0' : c is >= 'A' and <= 'T' ? c - 'A' + 10 : -1;

        /// <summary>A base-30 number terminated by '/', or system-missing ("*.").</summary>
        public double Number()
        {
            while (Peek() == ' ') _p++;
            if (Peek() == '*') { _p += 2; return double.NaN; }
            bool neg = false;
            if (Peek() == '-') { neg = true; _p++; }
            double v = 0, scale = 0;
            bool frac = false;
            int exp = 0;
            while (true)
            {
                char c = Next();
                if (c == '/') break;
                if (c == '.') { frac = true; scale = 1; continue; }
                if (c is '+' or '-')
                {
                    bool eneg = c == '-';
                    int e = 0;
                    while (Peek() != '/') e = e * 30 + Digit(Next());
                    exp = eneg ? -e : e;
                    continue;
                }
                int d = Digit(c);
                if (d < 0) throw new InvalidDataException($"Portable file: unexpected character '{c}' in a number.");
                if (frac) { scale /= 30; v += d * scale; } else v = v * 30 + d;
            }
            if (exp != 0) v *= Math.Pow(30, exp);
            return neg ? -v : v;
        }

        public int Int() => (int)Number();

        public string Str()
        {
            int n = Int();
            string r = s.Substring(_p, n);
            _p += n;
            return r;
        }

        private sealed class Var
        {
            public required string Name;
            public int Width;
            public int FmtType, FmtW, FmtD;
            public string Label = "";
            public List<double> Missing = [];
            public List<string> MissingS = [];
            public double? Low, High;
            public Dictionary<double, string> Labels = [];
            public Dictionary<string, string> LabelsS = [];
        }

        public Dataset Parse()
        {
            if (Next() != 'A') throw new InvalidDataException("Portable file: unsupported version.");
            Str(); Str(); // creation date and time
            var vars = new List<Var>();
            string? weight = null;
            Var? last = null;
            while (true)
            {
                char tag = Next();
                switch (tag)
                {
                    case '1' or '2' or '3': Str(); break;
                    case '4': Int(); break;
                    case '5': Int(); break;
                    case '6': weight = Str(); break;
                    case '7':
                    {
                        int w = Int();
                        string name = Str();
                        int ft = Int(), fw = Int(), fd = Int();
                        Int(); Int(); Int();
                        last = new Var { Name = name, Width = w, FmtType = ft, FmtW = fw, FmtD = fd };
                        vars.Add(last);
                        break;
                    }
                    case '8':
                        if (last!.Width > 0) last.MissingS.Add(Str()); else last.Missing.Add(Number());
                        break;
                    case '9': last!.Low = double.NegativeInfinity; last.High = Number(); break;
                    case 'A': last!.Low = Number(); last.High = double.PositiveInfinity; break;
                    case 'B': last!.Low = Number(); last.High = Number(); break;
                    case 'C': last!.Label = Str(); break;
                    case 'D':
                    {
                        int nv = Int();
                        var targets = Enumerable.Range(0, nv).Select(_ => Str()).Select(n => vars.First(v => v.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
                        int nl = Int();
                        bool str = targets[0].Width > 0;
                        for (int i = 0; i < nl; i++)
                        {
                            if (str) { string k = Str(); string l = Str(); foreach (var t in targets) t.LabelsS[k] = l; }
                            else { double k = Number(); string l = Str(); foreach (var t in targets) t.Labels[k] = l; }
                        }
                        break;
                    }
                    case 'E': { int n = Int(); for (int i = 0; i < n; i++) Str(); break; }
                    case 'F': return Data(vars, weight);
                    default: throw new InvalidDataException($"Portable file: unknown record tag '{tag}'.");
                }
            }
        }

        private Dataset Data(List<Var> vars, string? weight)
        {
            var cols = vars.Select(v => v.Width > 0 ? (object)new List<string>() : new List<double>()).ToList();
            while (true)
            {
                while (Peek() == ' ' && _p < s.Length) _p++;
                if (Peek() == 'Z' || _p >= s.Length) break;
                for (int i = 0; i < vars.Count; i++)
                {
                    if (vars[i].Width > 0) ((List<string>)cols[i]).Add(Str().TrimEnd());
                    else ((List<double>)cols[i]).Add(Number());
                }
            }
            var ds = new Dataset();
            int n = vars.Count == 0 ? 0 : cols[0] is List<string> l0 ? l0.Count : ((List<double>)cols[0]).Count;
            if (n > 0) ds.InsertCases(0, n);
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < vars.Count; i++)
            {
                var pv = vars[i];
                string name = Variable.MakeValidName(pv.Name, taken);
                Variable v;
                Column c;
                if (pv.Width > 0)
                {
                    v = new Variable(name, VariableType.String) { Width = pv.Width, Measure = MeasureLevel.Nominal, Columns = Math.Clamp(pv.Width, 8, 40) };
                    c = new StringColumn((List<string>)cols[i]);
                    foreach (var (k, l) in pv.LabelsS) v.ValueLabels.Set(k, l);
                    if (pv.MissingS.Count > 0) v.Missing = new MissingSpec { DiscreteStrings = pv.MissingS };
                }
                else
                {
                    var type = Sav.SavFormat.ToVariableType(pv.FmtType);
                    var values = (List<double>)cols[i];
                    v = new Variable(name, type) { Width = Math.Max(1, pv.FmtW), Decimals = pv.FmtD };
                    foreach (var (k, l) in pv.Labels) v.ValueLabels.Set(k, l);
                    v.Missing = pv.Low.HasValue
                        ? new MissingSpec { RangeLow = double.IsInfinity(pv.Low.Value) ? -double.MaxValue : pv.Low, RangeHigh = double.IsInfinity(pv.High!.Value) ? double.MaxValue : pv.High, DiscreteNumbers = pv.Missing.Take(1).ToList() }
                        : pv.Missing.Count > 0 ? new MissingSpec { DiscreteNumbers = pv.Missing } : MissingSpec.None;
                    v.Measure = pv.Labels.Count > 0 ? MeasureLevel.Nominal : MeasureLevel.Scale;
                    c = new NumericColumn(values);
                }
                v.Label = pv.Label;
                ds.InsertVariable(ds.VariableCount, v, c);
            }
            ds.IsDirty = false;
            return ds;
        }
    }

    // ---- writer ---------------------------------------------------------------------------------

    private const string Digits30 = "0123456789ABCDEFGHIJKLMNOPQRST";

    /// <summary>A number in portable base 30, with up to <paramref name="precision"/> significant base-30 digits.</summary>
    public static string Base30(double v, int precision = 12)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "*.";
        var sb = new StringBuilder();
        if (v < 0) { sb.Append('-'); v = -v; }
        if (v == 0) return sb.Append("0/").ToString();
        // Scale into an integer of `precision` digits times 30^exp.
        int exp = (int)Math.Floor(Math.Log(v) / Math.Log(30)) - precision + 1;
        double scaled = Math.Round(v / Math.Pow(30, exp));
        if (scaled >= Math.Pow(30, precision)) { exp++; scaled = Math.Round(v / Math.Pow(30, exp)); }
        var digits = new StringBuilder();
        for (double x = scaled; x >= 1; x = Math.Floor(x / 30)) digits.Insert(0, Digits30[(int)(x % 30)]);
        string d = digits.ToString();
        // Place the point: value = d × 30^exp.
        if (exp >= 0)
        {
            if (exp <= 6) sb.Append(d).Append('0', exp);
            else sb.Append(d).Append('+').Append(IntBase30(exp));
        }
        else
        {
            int point = d.Length + exp; // digits before the point
            if (point > 0) sb.Append(d[..point]).Append('.').Append(d[point..].TrimEnd('0'));
            else if (point > -6) sb.Append('.').Append('0', -point).Append(d.TrimEnd('0'));
            else sb.Append(d).Append('-').Append(IntBase30(-exp));
            if (sb[^1] == '.') sb.Length--;
        }
        return sb.Append('/').ToString();
    }

    private static string IntBase30(int n)
    {
        if (n == 0) return "0";
        var sb = new StringBuilder();
        for (; n > 0; n /= 30) sb.Insert(0, Digits30[n % 30]);
        return sb.ToString();
    }

    private static string Str(string text) => Base30(text.Length) + text;

    public static void Write(Dataset ds, string path)
    {
        var body = new StringBuilder();
        var now = DateTime.Now;
        body.Append('A').Append(Str(now.ToString("yyyyMMdd", CultureInfo.InvariantCulture))).Append(Str(now.ToString("HHmmss", CultureInfo.InvariantCulture)));
        body.Append('1').Append(Str("StatForge"));
        body.Append('4').Append(Base30(ds.VariableCount));
        body.Append('5').Append(Base30(11));
        var names = new List<string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in ds.Variables)
        {
            // Portable files keep SPSS's original 8-character upper-case names.
            string baseName = new string(v.Name.ToUpperInvariant().Where(ch => ch < 128 && (char.IsLetterOrDigit(ch) || ch is '_' or '@' or '#' or '$' or '.')).ToArray());
            if (baseName.Length == 0 || !char.IsLetter(baseName[0])) baseName = "V" + baseName;
            string nm = baseName.Length > 8 ? baseName[..8] : baseName;
            for (int k = 1; !taken.Add(nm); k++) nm = (baseName.Length > 6 ? baseName[..6] : baseName) + k.ToString(CultureInfo.InvariantCulture);
            names.Add(nm);
        }
        for (int i = 0; i < ds.VariableCount; i++)
        {
            var v = ds.Variables[i];
            int width = v.IsString ? Math.Clamp(MaxLen(ds, i, v), 1, 255) : 0;
            int ft = v.IsString ? Sav.SavFormat.FmtA : Sav.SavFormat.ToFormatType(v.Type);
            int fw = v.IsString ? width : Math.Clamp(v.Width, 1, 40), fd = v.IsString ? 0 : Math.Clamp(v.Decimals, 0, 16);
            body.Append('7').Append(Base30(width)).Append(Str(names[i]));
            for (int k = 0; k < 2; k++) body.Append(Base30(ft)).Append(Base30(fw)).Append(Base30(fd));
            if (v.IsString) foreach (var m in v.Missing.DiscreteStrings) body.Append('8').Append(Str(Pad(m, width)));
            else
            {
                if (v.Missing.HasRange)
                {
                    double lo = v.Missing.RangeLow!.Value, hi = v.Missing.RangeHigh!.Value;
                    if (lo <= -double.MaxValue) body.Append('9').Append(Base30(hi));
                    else if (hi >= double.MaxValue) body.Append('A').Append(Base30(lo));
                    else body.Append('B').Append(Base30(lo)).Append(Base30(hi));
                }
                foreach (var m in v.Missing.DiscreteNumbers) body.Append('8').Append(Base30(m));
            }
            if (!string.IsNullOrEmpty(v.Label)) body.Append('C').Append(Str(Ascii(v.Label, 255)));
        }
        for (int i = 0; i < ds.VariableCount; i++)
        {
            var v = ds.Variables[i];
            if (v.ValueLabels.Count == 0) continue;
            body.Append('D').Append(Base30(1)).Append(Str(names[i]));
            if (v.IsString)
            {
                var ls = v.ValueLabels.Strings.ToList();
                body.Append(Base30(ls.Count));
                int width = Math.Clamp(MaxLen(ds, i, v), 1, 255);
                foreach (var (k, l) in ls) body.Append(Str(Pad(k, width))).Append(Str(Ascii(l, 255)));
            }
            else
            {
                var ln = v.ValueLabels.Numeric.ToList();
                body.Append(Base30(ln.Count));
                foreach (var (k, l) in ln) body.Append(Base30(k)).Append(Str(Ascii(l, 255)));
            }
        }
        body.Append('F');
        for (int r = 0; r < ds.CaseCount; r++)
            for (int i = 0; i < ds.VariableCount; i++)
            {
                var v = ds.Variables[i];
                var c = ds.GetColumn(i);
                if (v.IsString) { string sv = Ascii(((StringColumn)c)[r] ?? "", 255).TrimEnd(); body.Append(Str(sv.Length == 0 ? " " : sv)); }
                else body.Append(Base30(((NumericColumn)c)[r]));
            }
        body.Append('Z');

        var head = new StringBuilder();
        head.Append(new string('0', 40)).Append("ASCII SPSS PORT FILE".PadRight(40));
        head.Append(new string('0', 120));
        var table = new char[256];
        Array.Fill(table, '0');
        for (int k = 0; k < Standard.Length; k++) table[64 + k] = Standard[k];
        head.Append(table).Append("SPSSPORT").Append(body);
        while (head.Length % 80 != 0) head.Append('Z');
        var outText = new StringBuilder();
        for (int i = 0; i < head.Length; i += 80) outText.Append(head, i, 80).Append("\r\n");
        File.WriteAllText(path, outText.ToString(), Encoding.Latin1);
    }

    private static int MaxLen(Dataset ds, int i, Variable v) =>
        Math.Max(v.Width, Enumerable.Range(0, ds.CaseCount).Select(r => (((StringColumn)ds.GetColumn(i))[r] ?? "").TrimEnd().Length).DefaultIfEmpty(1).Max());

    private static string Pad(string s, int width) => s.Length >= width ? s[..width] : s.PadRight(width);

    /// <summary>Portable files are 7-bit text: accented letters lose their accents; other characters become '?'.</summary>
    private static string Ascii(string s, int max)
    {
        var norm = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (char ch in norm)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            char m = ch switch { 'ı' => 'i', 'İ' => 'I', 'ß' => 's', 'ø' => 'o', 'Ø' => 'O', 'ł' => 'l', 'Ł' => 'L', _ => ch };
            sb.Append(m < 128 && (m >= ' ') && (Standard.Contains(m) || m is '{' or '}' or '\\' or '~') ? m : '?');
            if (sb.Length == max) break;
        }
        return sb.ToString();
    }
}
