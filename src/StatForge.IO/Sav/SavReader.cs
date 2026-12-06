using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using StatForge.Core.Data;

namespace StatForge.IO.Sav;

/// <summary>
/// Reads SPSS system files (.sav, and compressed .zsav). Supports uncompressed, bytecode and zlib
/// compression, both byte orders, long names, very long strings, long string value labels/missing values,
/// display parameters (measure, columns, alignment) and roles.
/// </summary>
public static class SavReader
{
    static SavReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Dataset Read(string path)
    {
        using var fs = File.OpenRead(path);
        var ds = Read(fs);
        ds.FilePath = path;
        ds.Name = Path.GetFileNameWithoutExtension(path);
        ds.IsDirty = false;
        return ds;
    }

    public static Dataset Read(Stream stream) => new Reader(stream).Read();

    private sealed class RawVar
    {
        public int Width;               // 0 numeric, >0 string width, -1 continuation
        public byte[] ShortName = [];
        public byte[]? Label;
        public int MissingCount;
        public double[] MissingNumbers = [];
        public byte[][] MissingStrings = [];
        public int PrintFormat;
        public int SlotIndex;           // 0-based slot position in the case
    }

    private sealed class Segmented
    {
        public required RawVar First;
        public List<RawVar> Segments = [];
        public int Width;               // full width (may exceed 255)
        public int SlotCount => Segments.Sum(s => SavFormat.SlotsFor(s.Width));
    }

    private sealed class Reader(Stream input)
    {
        private readonly BinaryReader _r = new(input, Encoding.ASCII, leaveOpen: true);
        private bool _bigEndian;
        private Encoding _enc = Encoding.GetEncoding(1252);
        private double _sysmis = SavFormat.SysMis;
        private double _bias = SavFormat.Bias;
        private int _compression;
        private int _caseCount;
        private byte[] _fileLabel = [];

        private readonly List<RawVar> _raw = [];
        private readonly List<(List<(byte[] Value, byte[] Label)> Labels, List<int> VarIndexes)> _valueLabels = [];
        private byte[]? _longNames, _veryLong, _longLabels, _longMissing, _varAttributes;
        private int[]? _display;
        private int? _codePage;
        private string? _encodingName;

        public Dataset Read()
        {
            ReadHeader();
            ReadDictionary();
            ApplyEncoding();
            var segs = BuildVariables();
            var ds = new Dataset();
            var vars = new List<(Variable V, Segmented S)>();
            foreach (var s in segs)
            {
                var v = CreateVariable(s, ds);
                ds.InsertVariable(ds.VariableCount, v);
                vars.Add((v, s));
            }
            ApplyValueLabels(vars);
            ApplyLongStringLabels(ds);
            ApplyLongStringMissing(ds);
            ApplyDisplay(vars);
            ApplyRoles(ds);
            ReadData(ds, vars);
            return ds;
        }

        // ---- primitives -----------------------------------------------------------------------

        private int I32() { var v = _r.ReadInt32(); return _bigEndian ? BinaryPrimitives.ReverseEndianness(v) : v; }
        private long I64() { var v = _r.ReadInt64(); return _bigEndian ? BinaryPrimitives.ReverseEndianness(v) : v; }
        private double F64() => BitConverter.Int64BitsToDouble(I64());
        private double F64(byte[] b, int offset)
        {
            long bits = BitConverter.ToInt64(b, offset);
            if (_bigEndian) bits = BinaryPrimitives.ReverseEndianness(bits);
            return BitConverter.Int64BitsToDouble(bits);
        }
        private byte[] Bytes(int n)
        {
            var b = _r.ReadBytes(n);
            if (b.Length != n) throw new SavFormatException("Unexpected end of file.");
            return b;
        }
        private string Str(byte[] b) => _enc.GetString(b).TrimEnd(' ', '\0');

        // ---- header ---------------------------------------------------------------------------

        private void ReadHeader()
        {
            string magic = Encoding.ASCII.GetString(Bytes(4));
            if (magic != "$FL2" && magic != "$FL3") throw new SavFormatException("Not an SPSS system file.");
            Bytes(60); // product name
            int layout = _r.ReadInt32();
            if (layout != 2 && layout != 3)
            {
                _bigEndian = true;
                layout = BinaryPrimitives.ReverseEndianness(layout);
                if (layout != 2 && layout != 3) throw new SavFormatException("Unrecognized layout code.");
            }
            I32(); // nominal case size
            _compression = I32();
            if (magic == "$FL3") _compression = 2;
            I32(); // weight index
            _caseCount = I32();
            _bias = F64();
            Bytes(9); Bytes(8); // creation date/time
            _fileLabel = Bytes(64);
            Bytes(3);
        }

        // ---- dictionary -----------------------------------------------------------------------

        private void ReadDictionary()
        {
            int slot = 0;
            while (true)
            {
                int type = I32();
                switch (type)
                {
                    case 2:
                        var rv = ReadVariableRecord();
                        rv.SlotIndex = slot++;
                        _raw.Add(rv);
                        break;
                    case 3:
                        ReadValueLabels();
                        break;
                    case 6:
                        int lines = I32();
                        Bytes(80 * lines);
                        break;
                    case 7:
                        ReadExtension();
                        break;
                    case 999:
                        I32();
                        return;
                    default:
                        throw new SavFormatException($"Unrecognized record type {type}.");
                }
            }
        }

        private RawVar ReadVariableRecord()
        {
            var v = new RawVar { Width = I32() };
            int hasLabel = I32();
            v.MissingCount = I32();
            v.PrintFormat = I32();
            I32(); // write format
            v.ShortName = Bytes(8);
            if (hasLabel == 1)
            {
                int len = I32();
                v.Label = Bytes(len);
                Bytes((4 - len % 4) % 4);
            }
            int nMiss = Math.Abs(v.MissingCount);
            if (nMiss > 0)
            {
                if (v.Width == 0) v.MissingNumbers = Enumerable.Range(0, nMiss).Select(_ => F64()).ToArray();
                else v.MissingStrings = Enumerable.Range(0, nMiss).Select(_ => Bytes(8)).ToArray();
            }
            return v;
        }

        private void ReadValueLabels()
        {
            int count = I32();
            var labels = new List<(byte[], byte[])>(count);
            for (int i = 0; i < count; i++)
            {
                var value = Bytes(8);
                int len = _r.ReadByte();
                var label = Bytes(len);
                Bytes((8 - (len + 1) % 8) % 8);
                labels.Add((value, label));
            }
            if (I32() != 4) throw new SavFormatException("Value label record not followed by variable index record.");
            int n = I32();
            var idx = Enumerable.Range(0, n).Select(_ => I32() - 1).ToList();
            _valueLabels.Add((labels, idx));
        }

        private void ReadExtension()
        {
            int subtype = I32();
            int size = I32();
            int count = I32();
            long total = (long)size * count;
            switch (subtype)
            {
                case 3 when size == 4 && count == 8:
                    var ints = Enumerable.Range(0, 8).Select(_ => I32()).ToArray();
                    _codePage = ints[7];
                    break;
                case 4 when size == 8 && count == 3:
                    _sysmis = F64(); F64(); F64();
                    break;
                case 11 when size == 4:
                    _display = Enumerable.Range(0, count).Select(_ => I32()).ToArray();
                    break;
                case 13: _longNames = Bytes((int)total); break;
                case 14: _veryLong = Bytes((int)total); break;
                case 18: _varAttributes = Bytes((int)total); break;
                case 20: _encodingName = Encoding.ASCII.GetString(Bytes((int)total)).TrimEnd('\0', ' '); break;
                case 21: _longLabels = Bytes((int)total); break;
                case 22: _longMissing = Bytes((int)total); break;
                default: Bytes((int)total); break;
            }
        }

        private void ApplyEncoding()
        {
            try
            {
                if (!string.IsNullOrEmpty(_encodingName)) _enc = Encoding.GetEncoding(_encodingName);
                else if (_codePage is { } cp and > 2 && cp != 65000) _enc = Encoding.GetEncoding(cp);
            }
            catch (ArgumentException) { /* keep Windows-1252 */ }
        }

        // ---- variables ------------------------------------------------------------------------

        private List<Segmented> BuildVariables()
        {
            var veryLong = ParsePairs(_veryLong, '\t', '\0')
                .ToDictionary(p => p.Key.ToUpperInvariant(), p => int.Parse(p.Value));
            var list = new List<Segmented>();
            var real = _raw.Where(r => r.Width != -1).ToList();
            for (int i = 0; i < real.Count; i++)
            {
                var r = real[i];
                var s = new Segmented { First = r, Width = r.Width };
                s.Segments.Add(r);
                if (r.Width > 0 && veryLong.TryGetValue(Str(r.ShortName).ToUpperInvariant(), out int full) && full > 255)
                {
                    int segCount = SavFormat.SegmentCount(full);
                    for (int k = 1; k < segCount && i + 1 < real.Count; k++) s.Segments.Add(real[++i]);
                    s.Width = full;
                }
                list.Add(s);
            }
            return list;
        }

        private Variable CreateVariable(Segmented s, Dataset ds)
        {
            var r = s.First;
            string shortName = Str(r.ShortName);
            string name = LongName(shortName) ?? shortName;
            if (!Variable.IsValidName(name, out _) || ds.Find(name) != null) name = UniqueName(ds, shortName);

            var (fmtType, fmtWidth, fmtDec) = SavFormat.DecodeFormat(r.PrintFormat);
            var type = s.Width > 0 ? VariableType.String : SavFormat.ToVariableType(fmtType);
            if (s.Width == 0 && type == VariableType.String) type = VariableType.Numeric;
            var v = new Variable(name, type)
            {
                Width = s.Width > 0 ? s.Width : Math.Max(1, fmtWidth),
                Decimals = s.Width > 0 ? 0 : fmtDec,
                Label = r.Label != null ? Str(r.Label) : "",
            };

            if (r.MissingCount != 0)
            {
                if (s.Width == 0)
                {
                    var m = r.MissingNumbers.Select(FixMissing).ToArray();
                    v.Missing = r.MissingCount switch
                    {
                        -2 => MissingSpec.Range(m[0], m[1]),
                        -3 => MissingSpec.Range(m[0], m[1], m[2]),
                        _ => MissingSpec.Discrete(m),
                    };
                }
                else if (r.MissingCount > 0)
                {
                    v.Missing = MissingSpec.Discrete(r.MissingStrings.Select(Str).ToArray());
                }
            }
            return v;
        }

        private double FixMissing(double d) => d == SavFormat.Lowest ? double.MinValue : d == SavFormat.Highest ? double.MaxValue : d;

        private string? LongName(string shortName)
        {
            foreach (var (k, v) in ParsePairs(_longNames, '\t', null))
                if (string.Equals(k, shortName, StringComparison.OrdinalIgnoreCase)) return v;
            return null;
        }

        private static string UniqueName(Dataset ds, string baseName)
        {
            string b = Variable.IsValidName(baseName, out _) ? baseName : "V";
            if (ds.Find(b) == null) return b;
            for (int i = 1; ; i++) if (ds.Find(b + "_" + i) == null) return b + "_" + i;
        }

        private IEnumerable<KeyValuePair<string, string>> ParsePairs(byte[]? data, char sep, char? terminator)
        {
            if (data == null) yield break;
            string text = _enc.GetString(data);
            foreach (var part in text.Split(sep, StringSplitOptions.RemoveEmptyEntries))
            {
                string p = terminator.HasValue ? part.TrimEnd(terminator.Value) : part;
                int eq = p.IndexOf('=');
                if (eq > 0) yield return new(p[..eq], p[(eq + 1)..].TrimEnd('\0'));
            }
        }

        private void ApplyValueLabels(List<(Variable V, Segmented S)> vars)
        {
            // Map slot index -> variable.
            var bySlot = new Dictionary<int, Variable>();
            foreach (var (v, s) in vars) bySlot[s.First.SlotIndex] = v;
            foreach (var (labels, idxs) in _valueLabels)
            {
                foreach (int slot in idxs)
                {
                    if (!bySlot.TryGetValue(slot, out var v)) continue;
                    foreach (var (value, label) in labels)
                    {
                        if (v.IsString) v.ValueLabels.Set(Str(value), Str(label));
                        else v.ValueLabels.Set(F64(value, 0), Str(label));
                    }
                }
            }
        }

        private void ApplyLongStringLabels(Dataset ds)
        {
            if (_longLabels == null) return;
            var b = _longLabels;
            int p = 0;
            int Int() { int v = BitConverter.ToInt32(b, p); p += 4; return _bigEndian ? BinaryPrimitives.ReverseEndianness(v) : v; }
            string S(int n) { var s = _enc.GetString(b, p, n); p += n; return s; }
            while (p < b.Length)
            {
                string name = S(Int());
                Int(); // width
                int n = Int();
                var v = ds.Find(name);
                for (int i = 0; i < n; i++)
                {
                    string value = S(Int()).TrimEnd();
                    string label = S(Int());
                    v?.ValueLabels.Set(value, label);
                }
            }
        }

        private void ApplyLongStringMissing(Dataset ds)
        {
            if (_longMissing == null) return;
            var b = _longMissing;
            int p = 0;
            int Int() { int v = BitConverter.ToInt32(b, p); p += 4; return _bigEndian ? BinaryPrimitives.ReverseEndianness(v) : v; }
            while (p < b.Length)
            {
                int len = Int();
                string name = _enc.GetString(b, p, len);
                p += len;
                int n = b[p++];
                int valueLen = Int();
                var values = new List<string>();
                for (int i = 0; i < n; i++) { values.Add(_enc.GetString(b, p, valueLen).TrimEnd()); p += valueLen; }
                if (ds.Find(name) is { } v) v.Missing = MissingSpec.Discrete(values.ToArray());
            }
        }

        private void ApplyDisplay(List<(Variable V, Segmented S)> vars)
        {
            if (_display == null) return;
            int segTotal = vars.Sum(x => x.S.Segments.Count);
            int per = _display.Length == segTotal * 3 ? 3 : _display.Length == segTotal * 2 ? 2 : 0;
            if (per == 0) return;
            int i = 0;
            foreach (var (v, s) in vars)
            {
                v.Measure = SavFormat.MeasureFromCode(_display[i * per]);
                if (per == 3)
                {
                    v.Columns = Math.Max(1, _display[i * per + 1]);
                    v.Align = SavFormat.AlignFromCode(_display[i * per + 2]);
                }
                else v.Align = SavFormat.AlignFromCode(_display[i * per + 1]);
                i += s.Segments.Count;
            }
        }

        private void ApplyRoles(Dataset ds)
        {
            if (_varAttributes == null) return;
            // Format: name:attr('value'\n)attr2('v'\n)/name2:...
            string text = _enc.GetString(_varAttributes);
            foreach (var entry in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = entry.IndexOf(':');
                if (colon <= 0) continue;
                var v = ds.Find(entry[..colon]);
                int r = entry.IndexOf("$@Role('", StringComparison.Ordinal);
                if (v == null || r < 0) continue;
                int start = r + 8;
                int end = entry.IndexOf('\'', start);
                if (end > start && int.TryParse(entry[start..end], out int code) && code is >= 0 and <= 5)
                    v.Role = (VariableRole)code;
            }
        }

        // ---- data -----------------------------------------------------------------------------

        private void ReadData(Dataset ds, List<(Variable V, Segmented S)> vars)
        {
            Stream data = _compression == 2 ? DecompressZlib() : _r.BaseStream;
            var src = _compression == 0 ? (ISlotSource)new RawSlots(data) : new BytecodeSlots(data, _bias);

            var numeric = new List<double>[vars.Count];
            var strings = new List<string>[vars.Count];
            for (int i = 0; i < vars.Count; i++)
            {
                if (vars[i].V.IsString) strings[i] = []; else numeric[i] = [];
            }

            var slot = new byte[8];
            int cases = 0;
            while (_caseCount < 0 || cases < _caseCount)
            {
                bool eof = false;
                for (int i = 0; i < vars.Count && !eof; i++)
                {
                    var (v, s) = vars[i];
                    if (!v.IsString)
                    {
                        if (!src.Next(slot, out double? direct)) { eof = i == 0 ? true : throw new SavFormatException("Truncated case data."); break; }
                        double d = direct ?? F64(slot, 0);
                        if (d == _sysmis) d = double.NaN;
                        numeric[i].Add(d);
                    }
                    else
                    {
                        var buf = new List<byte>(s.Width);
                        for (int seg = 0; seg < s.Segments.Count; seg++)
                        {
                            int segWidth = s.Segments[seg].Width;
                            int useful = s.Segments.Count == 1 ? s.Width : SavFormat.SegmentWidth(s.Width, seg);
                            if (s.Segments.Count > 1 && seg < s.Segments.Count - 1) useful = 252;
                            int slots = SavFormat.SlotsFor(segWidth);
                            for (int k = 0; k < slots; k++)
                            {
                                if (!src.Next(slot, out _)) { if (i == 0 && seg == 0 && k == 0) { eof = true; break; } throw new SavFormatException("Truncated case data."); }
                                int take = Math.Min(8, useful - k * 8);
                                for (int t = 0; t < take; t++) buf.Add(slot[t]);
                            }
                            if (eof) break;
                        }
                        if (eof) break;
                        strings[i].Add(_enc.GetString(buf.ToArray()).TrimEnd(' ', '\0'));
                    }
                }
                if (eof) break;
                cases++;
            }

            // Rebuild the dataset columns with the loaded data.
            var metas = vars.Select(x => x.V).ToList();
            while (ds.VariableCount > 0) ds.RemoveVariable(ds.VariableCount - 1);
            ds.InsertCases(0, 0);
            for (int i = 0; i < metas.Count; i++)
            {
                Column col = metas[i].IsString ? new StringColumn(strings[i].Take(cases)) : new NumericColumn(numeric[i].Take(cases));
                if (i == 0 && cases > 0) ds.InsertCases(0, cases);
                ds.InsertVariable(i, metas[i], col);
            }
            if (metas.Count == 0 && cases > 0) ds.InsertCases(0, cases);
        }

        private Stream DecompressZlib()
        {
            long zheaderOfs = I64();
            long ztrailerOfs = I64();
            I64(); // trailer length
            var bs = _r.BaseStream;
            bs.Seek(ztrailerOfs, SeekOrigin.Begin);
            I64(); I64(); // bias, zero
            I32(); // block size
            int nBlocks = I32();
            var blocks = new List<(long Ofs, int Size)>();
            for (int i = 0; i < nBlocks; i++)
            {
                I64(); long cofs = I64(); I32(); int csize = I32();
                blocks.Add((cofs, csize));
            }
            var output = new MemoryStream();
            foreach (var (ofs, size) in blocks)
            {
                bs.Seek(ofs, SeekOrigin.Begin);
                var compressed = Bytes(size);
                using var z = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
                z.CopyTo(output);
            }
            _ = zheaderOfs;
            output.Position = 0;
            return output;
        }
    }

    private interface ISlotSource
    {
        /// <summary>Fills <paramref name="slot"/> with the next 8 bytes. Returns false at end of data.</summary>
        bool Next(byte[] slot, out double? direct);
    }

    private sealed class RawSlots(Stream s) : ISlotSource
    {
        public bool Next(byte[] slot, out double? direct)
        {
            direct = null;
            int read = 0;
            while (read < 8)
            {
                int n = s.Read(slot, read, 8 - read);
                if (n == 0) return false;
                read += n;
            }
            return true;
        }
    }

    private sealed class BytecodeSlots(Stream s, double bias) : ISlotSource
    {
        private readonly byte[] _cmd = new byte[8];
        private int _pos = 8;
        private bool _eof;

        public bool Next(byte[] slot, out double? direct)
        {
            direct = null;
            while (!_eof)
            {
                if (_pos == 8)
                {
                    if (!ReadExact(_cmd)) { _eof = true; return false; }
                    _pos = 0;
                }
                byte code = _cmd[_pos++];
                switch (code)
                {
                    case 0: continue;
                    case 252: _eof = true; return false;
                    case 253:
                        if (!ReadExact(slot)) { _eof = true; return false; }
                        return true;
                    case 254:
                        Array.Fill(slot, (byte)' ');
                        return true;
                    case 255:
                        direct = double.NaN;
                        return true;
                    default:
                        direct = code - bias;
                        return true;
                }
            }
            return false;
        }

        private bool ReadExact(byte[] buf)
        {
            int read = 0;
            while (read < buf.Length)
            {
                int n = s.Read(buf, read, buf.Length - read);
                if (n == 0) return false;
                read += n;
            }
            return true;
        }
    }
}
