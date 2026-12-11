using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using StatForge.Core.Data;

namespace StatForge.IO.Foreign;

/// <summary>
/// Stata .dta files. Reads formats 113–115 (Stata 8–12) and 117–119 (Stata 13 and later); writes format 118.
/// Stata's extended missing values (.a–.z) become system-missing; %td / %tc dates become SPSS dates.
/// </summary>
public static class StataFile
{
    private static readonly DateTime StataEpoch = new(1960, 1, 1);
    private static readonly double EpochOffset = SpssDate.ToSeconds(StataEpoch);

    private sealed class Reader(byte[] b)
    {
        public int Pos;
        public bool Big;

        public byte U8() => b[Pos++];
        public ushort U16() { var v = Big ? BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(Pos)) : BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(Pos)); Pos += 2; return v; }
        public short I16() => unchecked((short)U16());
        public uint U32() { var v = Big ? BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(Pos)) : BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(Pos)); Pos += 4; return v; }
        public int I32() => unchecked((int)U32());
        public ulong U64() { var v = Big ? BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(Pos)) : BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(Pos)); Pos += 8; return v; }
        public float F32() { var v = BitConverter.Int32BitsToSingle(I32()); return v; }
        public double F64() => BitConverter.Int64BitsToDouble(unchecked((long)U64()));
        public byte[] Bytes(int n) { var r = b.AsSpan(Pos, n).ToArray(); Pos += n; return r; }

        public void Expect(string tag)
        {
            var t = Encoding.ASCII.GetBytes(tag);
            if (Pos + t.Length > b.Length || !b.AsSpan(Pos, t.Length).SequenceEqual(t)) throw new InvalidDataException($"Stata file: expected {tag} at byte {Pos}.");
            Pos += t.Length;
        }

        public int Find(string tag, int from)
        {
            var t = Encoding.ASCII.GetBytes(tag);
            int i = b.AsSpan(from).IndexOf(t);
            return i < 0 ? -1 : from + i;
        }

        public int Length => b.Length;
    }

    private static string Text(byte[] raw, Encoding enc)
    {
        int n = Array.IndexOf(raw, (byte)0);
        return enc.GetString(raw, 0, n < 0 ? raw.Length : n);
    }

    /// <summary>
    /// Stata 13 and earlier store text in the computer's code page (Windows-1252 on Western systems), but many other
    /// programs write UTF-8 there: valid UTF-8 is read as UTF-8, anything else as Windows-1252.
    /// </summary>
    private sealed class LegacyEncoding : Encoding
    {
        private static readonly Encoding Strict = new UTF8Encoding(false, true);
        private static readonly Encoding Ansi = GetAnsi();

        private static Encoding GetAnsi()
        {
            try { RegisterProvider(CodePagesEncodingProvider.Instance); return GetEncoding(1252); }
            catch (Exception) { return Latin1; }
        }

        public override int GetByteCount(char[] chars, int index, int count) => UTF8.GetByteCount(chars, index, count);
        public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex) => UTF8.GetBytes(chars, charIndex, charCount, bytes, byteIndex);
        public override int GetCharCount(byte[] bytes, int index, int count) => GetString(bytes, index, count).Length;
        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
        {
            string str = GetString(bytes, byteIndex, byteCount);
            str.CopyTo(0, chars, charIndex, str.Length);
            return str.Length;
        }
        public override string GetString(byte[] bytes, int index, int count)
        {
            try { return Strict.GetString(bytes, index, count); }
            catch (DecoderFallbackException) { return Ansi.GetString(bytes, index, count); }
        }
        public override int GetMaxByteCount(int charCount) => UTF8.GetMaxByteCount(charCount);
        public override int GetMaxCharCount(int byteCount) => byteCount;
    }

    private static readonly Encoding Legacy = new LegacyEncoding();

    public static Dataset Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 10) throw new InvalidDataException("This is not a Stata file.");
        return bytes[0] == (byte)'<' ? ReadXml(bytes) : ReadOld(bytes);
    }

    private sealed record Spec(int Type, string Name, string Format, string LabelName, string Label);

    // Types for formats 117+: 1..2045 strF, 32768 strL, 65526 double, 65527 float, 65528 long, 65529 int, 65530 byte.
    private static Dataset ReadXml(byte[] bytes)
    {
        var r = new Reader(bytes);
        r.Expect("<stata_dta><header><release>");
        int release = int.Parse(Encoding.ASCII.GetString(r.Bytes(3)), CultureInfo.InvariantCulture);
        if (release is < 117 or > 119) throw new InvalidDataException($"Stata file format {release} is not supported.");
        r.Expect("</release><byteorder>");
        r.Big = Encoding.ASCII.GetString(r.Bytes(3)) == "MSF";
        r.Expect("</byteorder><K>");
        int k = release == 119 ? (int)r.U32() : r.U16();
        r.Expect("</K><N>");
        long n = release == 117 ? r.U32() : (long)r.U64();
        r.Expect("</N><label>");
        int ll = release == 117 ? r.U8() : r.U16();
        var enc = release == 117 ? Legacy : Encoding.UTF8;
        r.Bytes(ll);
        r.Expect("</label><timestamp>");
        int tl = r.U8();
        r.Bytes(tl);
        r.Expect("</timestamp></header><map>");
        var map = new long[14];
        for (int i = 0; i < 14; i++) map[i] = (long)r.U64();
        r.Expect("</map><variable_types>");
        var types = new int[k];
        for (int i = 0; i < k; i++) types[i] = r.U16();
        r.Expect("</variable_types><varnames>");
        int nameLen = release == 117 ? 33 : 129;
        var names = new string[k];
        for (int i = 0; i < k; i++) names[i] = Text(r.Bytes(nameLen), enc);
        r.Expect("</varnames><sortlist>");
        r.Bytes((k + 1) * (release == 119 ? 4 : 2));
        r.Expect("</sortlist><formats>");
        int fmtLen = release == 117 ? 49 : 57;
        var formats = new string[k];
        for (int i = 0; i < k; i++) formats[i] = Text(r.Bytes(fmtLen), enc);
        r.Expect("</formats><value_label_names>");
        var lblNames = new string[k];
        for (int i = 0; i < k; i++) lblNames[i] = Text(r.Bytes(nameLen), enc);
        r.Expect("</value_label_names><variable_labels>");
        int vlLen = release == 117 ? 81 : 321;
        var varLabels = new string[k];
        for (int i = 0; i < k; i++) varLabels[i] = Text(r.Bytes(vlLen), enc);
        r.Expect("</variable_labels>");
        // Data, strLs and value labels are found through the map (characteristics are skipped).
        r.Pos = (int)map[9];
        r.Expect("<data>");
        var specs = Enumerable.Range(0, k).Select(i => new Spec(types[i], names[i], formats[i], lblNames[i], varLabels[i])).ToList();
        var cells = new object?[k][];
        for (int i = 0; i < k; i++) cells[i] = new object?[n];
        var strlRefs = new (ulong V, ulong O)[k][];
        for (int i = 0; i < k; i++) if (types[i] == 32768) strlRefs[i] = new (ulong, ulong)[n];
        for (long row = 0; row < n; row++)
            for (int i = 0; i < k; i++)
            {
                int t = types[i];
                if (t <= 2045) cells[i][row] = Text(r.Bytes(t), enc);
                else if (t == 32768)
                {
                    if (release == 117) strlRefs[i][row] = (r.U32(), r.U32());
                    else
                    {
                        var raw = r.Bytes(8);
                        ulong v = r.Big ? BinaryPrimitives.ReadUInt16BigEndian(raw) : BinaryPrimitives.ReadUInt16LittleEndian(raw);
                        ulong o = 0;
                        if (r.Big) for (int j = 2; j < 8; j++) o = (o << 8) | raw[j];
                        else for (int j = 7; j >= 2; j--) o = (o << 8) | raw[j];
                        strlRefs[i][row] = (v, o);
                    }
                }
                else cells[i][row] = ReadNumber(r, t switch { 65526 => 255, 65527 => 254, 65528 => 253, 65529 => 252, 65530 => 251, _ => throw new InvalidDataException($"Stata file: unknown variable type {t}.") });
            }
        // strLs
        r.Pos = (int)map[10];
        r.Expect("<strls>");
        var gso = new Dictionary<(ulong, ulong), string>();
        while (r.Pos + 3 <= r.Length && bytes[r.Pos] == 'G')
        {
            r.Expect("GSO");
            ulong v = r.U32();
            ulong o = release == 117 ? r.U32() : r.U64();
            int t = r.U8();
            int len = (int)r.U32();
            var data = r.Bytes(len);
            gso[(v, o)] = t == 130 ? Text(data, enc) : enc.GetString(data);
        }
        for (int i = 0; i < k; i++)
            if (types[i] == 32768)
                for (long row = 0; row < n; row++)
                    cells[i][row] = strlRefs[i][row] is var key && key != (0UL, 0UL) && gso.TryGetValue(key, out var sv) ? sv : "";
        // Value labels
        r.Pos = (int)map[11];
        r.Expect("<value_labels>");
        var tables = new Dictionary<string, Dictionary<double, string>>();
        while (r.Find("<lbl>", r.Pos) == r.Pos)
        {
            r.Expect("<lbl>");
            r.I32();
            string name = Text(r.Bytes(nameLen), enc);
            r.Bytes(3);
            tables[name] = ReadLabelTable(r, enc);
            r.Expect("</lbl>");
        }
        return Build(specs, cells, tables, n);
    }

    private static Dictionary<double, string> ReadLabelTable(Reader r, Encoding enc)
    {
        int count = r.I32();
        int txtLen = r.I32();
        var offs = new int[count];
        var vals = new int[count];
        for (int j = 0; j < count; j++) offs[j] = r.I32();
        for (int j = 0; j < count; j++) vals[j] = r.I32();
        var txt = r.Bytes(txtLen);
        var d = new Dictionary<double, string>();
        for (int j = 0; j < count; j++)
        {
            int end = Array.IndexOf(txt, (byte)0, offs[j]);
            d[vals[j]] = enc.GetString(txt, offs[j], (end < 0 ? txtLen : end) - offs[j]);
        }
        return d;
    }

    /// <summary>A numeric cell; Stata missing values (. and .a–.z) give NaN. Codes: 251 byte, 252 int, 253 long, 254 float, 255 double.</summary>
    private static double ReadNumber(Reader r, int code)
    {
        switch (code)
        {
            case 251: { sbyte v = unchecked((sbyte)r.U8()); return v > 100 ? double.NaN : v; }
            case 252: { short v = r.I16(); return v > 32740 ? double.NaN : v; }
            case 253: { int v = r.I32(); return v > 2147483620 ? double.NaN : v; }
            case 254:
            {
                int bits = r.I32();
                if (bits >= 0x7f000000) return double.NaN;
                float f = BitConverter.Int32BitsToSingle(bits);
                // Floats are stored with 7 significant digits; give the value as typed rather than its binary expansion.
                return double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            }
            default:
            {
                long bits = unchecked((long)r.U64());
                if (bits >= 0x7fe0000000000000L) return double.NaN;
                return BitConverter.Int64BitsToDouble(bits);
            }
        }
    }

    // Formats 113–115: header, then fixed-width descriptor arrays.
    private static Dataset ReadOld(byte[] bytes)
    {
        var r = new Reader(bytes);
        int release = r.U8();
        if (release is < 113 or > 115) throw new InvalidDataException(release is >= 102 and <= 112
            ? $"Stata file format {release} (Stata 7 or earlier) is not supported; save it from Stata 8 or later."
            : "This is not a Stata file.");
        r.Big = r.U8() == 1;
        r.U8(); r.U8();
        int k = r.U16();
        int n = r.I32();
        r.Bytes(81);
        r.Bytes(18);
        var enc = Legacy;
        var types = new int[k];
        for (int i = 0; i < k; i++) types[i] = r.U8();
        var names = Enumerable.Range(0, k).Select(_ => Text(r.Bytes(33), enc)).ToArray();
        r.Bytes(2 * (k + 1));
        var formats = Enumerable.Range(0, k).Select(_ => Text(r.Bytes(49), enc)).ToArray();
        var lblNames = Enumerable.Range(0, k).Select(_ => Text(r.Bytes(33), enc)).ToArray();
        var varLabels = Enumerable.Range(0, k).Select(_ => Text(r.Bytes(81), enc)).ToArray();
        while (true)
        {
            int dt = r.U8();
            int len = r.I32();
            if (dt == 0 && len == 0) break;
            r.Bytes(len);
        }
        var cells = new object?[k][];
        for (int i = 0; i < k; i++) cells[i] = new object?[n];
        for (int row = 0; row < n; row++)
            for (int i = 0; i < k; i++)
                cells[i][row] = types[i] <= 244 ? Text(r.Bytes(types[i]), enc) : ReadNumber(r, types[i]);
        var tables = new Dictionary<string, Dictionary<double, string>>();
        while (r.Pos + 4 <= r.Length)
        {
            r.I32();
            if (r.Pos + 36 > r.Length) break;
            string name = Text(r.Bytes(33), enc);
            r.Bytes(3);
            tables[name] = ReadLabelTable(r, enc);
        }
        var specs = Enumerable.Range(0, k).Select(i => new Spec(types[i] <= 244 ? types[i] : 65526, names[i], formats[i], lblNames[i], varLabels[i])).ToList();
        return Build(specs, cells, tables, n);
    }

    private static Dataset Build(List<Spec> specs, object?[][] cells, Dictionary<string, Dictionary<double, string>> tables, long n)
    {
        var ds = new Dataset();
        if (n > 0) ds.InsertCases(0, (int)n);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < specs.Count; i++)
        {
            var sp = specs[i];
            string name = Variable.MakeValidName(sp.Name, taken);
            Variable v;
            Column col;
            if (sp.Type <= 2045 || sp.Type == 32768)
            {
                var strs = cells[i].Select(x => ((string?)x ?? "").TrimEnd()).ToList();
                int width = Math.Clamp(Math.Max(sp.Type == 32768 ? 1 : sp.Type, strs.Select(x => Encoding.UTF8.GetByteCount(x)).DefaultIfEmpty(1).Max()), 1, 32767);
                v = new Variable(name, VariableType.String) { Width = width, Measure = MeasureLevel.Nominal, Columns = Math.Clamp(width, 8, 40) };
                col = new StringColumn(strs);
            }
            else
            {
                var nums = cells[i].Select(x => (double)x!).ToList();
                string f = sp.Format.ToLowerInvariant();
                if (f.StartsWith("%td") || f.StartsWith("%d"))
                {
                    v = new Variable(name, VariableType.Date) { Width = 11, Decimals = 0, Measure = MeasureLevel.Scale };
                    nums = nums.Select(d => double.IsNaN(d) ? d : EpochOffset + d * 86400).ToList();
                }
                else if (f.StartsWith("%tc") || f.StartsWith("%tC"))
                {
                    v = new Variable(name, VariableType.Date) { Width = 20, Decimals = 0, Measure = MeasureLevel.Scale };
                    nums = nums.Select(d => double.IsNaN(d) ? d : EpochOffset + d / 1000).ToList();
                }
                else
                {
                    var (w, dec) = NumericFormat(f, nums);
                    v = new Variable(name, VariableType.Numeric) { Width = w, Decimals = dec };
                    if (tables.TryGetValue(sp.LabelName, out var tab) && sp.LabelName.Length > 0)
                        foreach (var (key, l) in tab) v.ValueLabels.Set(key, l);
                    v.Measure = v.ValueLabels.Count > 0 ? MeasureLevel.Nominal : MeasureLevel.Scale;
                }
                col = new NumericColumn(nums);
            }
            v.Label = sp.Label;
            ds.InsertVariable(ds.VariableCount, v, col);
        }
        ds.IsDirty = false;
        return ds;
    }

    /// <summary>Width and decimals from a Stata display format such as %9.2f or %8.0g.</summary>
    private static (int Width, int Decimals) NumericFormat(string f, List<double> nums)
    {
        var m = System.Text.RegularExpressions.Regex.Match(f, @"^%-?0?(\d+)(?:\.(\d+))?([fgec])");
        if (m.Success && m.Groups[3].Value == "f")
            return (Math.Clamp(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 1, 40), Math.Clamp(m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0, 0, 16));
        // %g: use the decimals the data actually need.
        int dec = nums.Where(d => !double.IsNaN(d)).Select(d =>
        {
            string s = d.ToString("R", CultureInfo.InvariantCulture);
            if (s.Contains('E')) return 16;
            int p = s.IndexOf('.');
            return p < 0 ? 0 : s.Length - p - 1;
        }).DefaultIfEmpty(0).Max();
        dec = Math.Min(dec, 16);
        return (Math.Clamp(Math.Max(8, dec + 6), 8, 40), dec);
    }

    // ---- writer (format 118) --------------------------------------------------------------------

    public static void Write(Dataset ds, string path)
    {
        using var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        void Tag(string s) => w.Write(Encoding.ASCII.GetBytes(s));
        void Fixed(string s, int len)
        {
            var buf = new byte[len];
            var b = Encoding.UTF8.GetBytes(s);
            // Never cut a UTF-8 sequence in half; keep one byte for the terminator.
            int count = Math.Min(b.Length, len - 1);
            while (count > 0 && count < b.Length && (b[count] & 0xC0) == 0x80) count--;
            Array.Copy(b, buf, count);
            w.Write(buf);
        }
        int k = ds.VariableCount, n = ds.CaseCount;
        var names = StataNames(ds);
        var strWidth = new int[k];
        for (int i = 0; i < k; i++)
            if (ds.Variables[i].IsString)
                strWidth[i] = Math.Clamp(Enumerable.Range(0, n).Select(r => Encoding.UTF8.GetByteCount((((StringColumn)ds.GetColumn(i))[r] ?? "").TrimEnd())).DefaultIfEmpty(1).Max(), 1, 2045);

        Tag("<stata_dta><header><release>118</release><byteorder>LSF</byteorder><K>");
        w.Write((ushort)k);
        Tag("</K><N>");
        w.Write((ulong)n);
        Tag("</N><label>");
        w.Write((ushort)0);
        Tag("</label><timestamp>");
        string ts = DateTime.Now.ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);
        w.Write((byte)ts.Length);
        Tag(ts);
        Tag("</timestamp></header>");
        long mapPos = ms.Position;
        Tag("<map>");
        for (int i = 0; i < 14; i++) w.Write(0UL);
        Tag("</map>");
        var map = new long[14];
        map[0] = 0; map[1] = mapPos;
        map[2] = ms.Position; Tag("<variable_types>");
        for (int i = 0; i < k; i++) w.Write((ushort)(ds.Variables[i].IsString ? strWidth[i] : 65526));
        Tag("</variable_types>");
        map[3] = ms.Position; Tag("<varnames>");
        foreach (var nm in names) Fixed(nm, 129);
        Tag("</varnames>");
        map[4] = ms.Position; Tag("<sortlist>");
        for (int i = 0; i <= k; i++) w.Write((ushort)0);
        Tag("</sortlist>");
        map[5] = ms.Position; Tag("<formats>");
        for (int i = 0; i < k; i++)
        {
            var v = ds.Variables[i];
            string f = v.IsString ? $"%{strWidth[i]}s"
                : v.Type == VariableType.Date ? (v.Width > 11 || HasTime(ds, i) ? "%tc" : "%td")
                : $"%{Math.Clamp(v.Width, 1, 40)}.{Math.Clamp(v.Decimals, 0, 16)}f";
            Fixed(f, 57);
        }
        Tag("</formats>");
        map[6] = ms.Position; Tag("<value_label_names>");
        for (int i = 0; i < k; i++) Fixed(!ds.Variables[i].IsString && ds.Variables[i].ValueLabels.Numeric.Any(IsIntLabel) ? names[i] : "", 129);
        Tag("</value_label_names>");
        map[7] = ms.Position; Tag("<variable_labels>");
        for (int i = 0; i < k; i++) Fixed(ds.Variables[i].Label ?? "", 321);
        Tag("</variable_labels>");
        map[8] = ms.Position; Tag("<characteristics></characteristics>");
        map[9] = ms.Position; Tag("<data>");
        for (int r = 0; r < n; r++)
            for (int i = 0; i < k; i++)
            {
                var v = ds.Variables[i];
                if (v.IsString)
                {
                    var buf = new byte[strWidth[i]];
                    var b = Encoding.UTF8.GetBytes((((StringColumn)ds.GetColumn(i))[r] ?? "").TrimEnd());
                    int count = Math.Min(b.Length, buf.Length);
                    while (count > 0 && count < b.Length && (b[count] & 0xC0) == 0x80) count--;
                    Array.Copy(b, buf, count);
                    w.Write(buf);
                }
                else
                {
                    double d = ((NumericColumn)ds.GetColumn(i))[r];
                    if (!double.IsNaN(d) && v.Missing.IsUserMissing(d)) d = double.NaN; // user-missing values have no Stata equivalent
                    if (double.IsNaN(d)) w.Write(BitConverter.Int64BitsToDouble(0x7fe0000000000000L));
                    else if (v.Type == VariableType.Date) w.Write(v.Width > 11 || HasTime(ds, i) ? (d - EpochOffset) * 1000 : Math.Floor((d - EpochOffset) / 86400));
                    else w.Write(d);
                }
            }
        Tag("</data>");
        map[10] = ms.Position; Tag("<strls></strls>");
        map[11] = ms.Position; Tag("<value_labels>");
        for (int i = 0; i < k; i++)
        {
            var v = ds.Variables[i];
            if (v.IsString) continue;
            var labels = v.ValueLabels.Numeric.Where(IsIntLabel).OrderBy(kv => kv.Key).ToList();
            if (labels.Count == 0) continue;
            var txt = new MemoryStream();
            var offs = new List<int>();
            foreach (var (_, l) in labels)
            {
                offs.Add((int)txt.Length);
                var b = Encoding.UTF8.GetBytes(l.Length > 32000 ? l[..32000] : l);
                txt.Write(b);
                txt.WriteByte(0);
            }
            int len = 8 + 8 * labels.Count + (int)txt.Length;
            Tag("<lbl>");
            w.Write(len);
            Fixed(names[i], 129);
            w.Write(new byte[3]);
            w.Write(labels.Count);
            w.Write((int)txt.Length);
            foreach (var o in offs) w.Write(o);
            foreach (var (key, _) in labels) w.Write((int)key);
            w.Write(txt.ToArray());
            Tag("</lbl>");
        }
        Tag("</value_labels>");
        map[12] = ms.Position; Tag("</stata_dta>");
        map[13] = ms.Position;
        ms.Position = mapPos + 5;
        foreach (var m in map) w.Write((ulong)m);
        w.Flush();
        File.WriteAllBytes(path, ms.ToArray());
    }

    private static bool IsIntLabel(KeyValuePair<double, string> kv) => kv.Key == Math.Floor(kv.Key) && Math.Abs(kv.Key) <= 2147483620;

    private static bool HasTime(Dataset ds, int i)
    {
        var c = (NumericColumn)ds.GetColumn(i);
        for (int r = 0; r < ds.CaseCount; r++) if (!double.IsNaN(c[r]) && c[r] % 86400 != 0) return true;
        return false;
    }

    /// <summary>Stata names: up to 32 characters, letters, digits and underscores, not starting with a digit.</summary>
    private static List<string> StataNames(Dataset ds)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var v in ds.Variables)
        {
            var sb = new StringBuilder();
            foreach (char ch in v.Name) sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
            string nm = sb.ToString();
            if (nm.Length == 0 || char.IsDigit(nm[0])) nm = "_" + nm;
            if (nm.Length > 32) nm = nm[..32];
            string baseName = nm;
            for (int j = 1; !taken.Add(nm); j++) nm = (baseName.Length > 28 ? baseName[..28] : baseName) + "_" + j.ToString(CultureInfo.InvariantCulture);
            list.Add(nm);
        }
        return list;
    }
}
