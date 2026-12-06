using System.Globalization;
using System.Text;
using StatForge.Core.Data;

namespace StatForge.IO.Sav;

/// <summary>Writes SPSS system files (.sav), UTF-8 encoded, bytecode-compressed by default.</summary>
public static class SavWriter
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    public static void Write(Dataset ds, string path, bool compress = true)
    {
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp)) Write(ds, fs, compress);
        File.Move(tmp, path, overwrite: true);
        ds.FilePath = path;
        ds.IsDirty = false;
    }

    public static void Write(Dataset ds, Stream stream, bool compress = true)
    {
        var plan = Plan(ds);
        using var w = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        WriteHeader(w, ds, plan, compress);
        foreach (var vp in plan) WriteVariableRecords(w, vp);
        WriteValueLabels(w, plan);
        WriteExtensions(w, plan);
        w.Write(999);
        w.Write(0);
        WriteData(w, ds, plan, compress);
    }

    private sealed class VarPlan
    {
        public required Variable V;
        public required int Index;           // variable index in dataset
        public required string ShortName;
        public int Width;                    // 0 numeric, else string width in bytes
        public List<(string ShortName, int Width)> Segments = [];
        public int FirstSlot;                // 0-based
        public int SlotCount => Segments.Sum(s => SavFormat.SlotsFor(s.Width));
    }

    // ---- planning --------------------------------------------------------------------------------

    private static List<VarPlan> Plan(Dataset ds)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plans = new List<VarPlan>();
        int slot = 0, counter = 0;
        string NewShort(string? from)
        {
            if (from != null)
            {
                var sb = new StringBuilder();
                foreach (char c in from.ToUpperInvariant())
                {
                    if (c > 127) continue;
                    if (char.IsLetterOrDigit(c) || c is '_' or '.' or '@' or '#' or '$') sb.Append(c);
                    if (sb.Length == 8) break;
                }
                string s = sb.ToString().TrimEnd('.');
                if (s.Length > 0 && Variable.IsValidName(s, out _) && used.Add(s)) return s;
            }
            while (true)
            {
                string s = $"V{++counter}";
                if (used.Add(s)) return s;
            }
        }

        for (int i = 0; i < ds.VariableCount; i++)
        {
            var v = ds.Variables[i];
            int width = 0;
            if (v.IsString)
            {
                var col = ds.GetString(v);
                int maxBytes = col.Values.Count == 0 ? 0 : col.Values.Max(s => Utf8.GetByteCount(s));
                width = Math.Clamp(Math.Max(v.Width, maxBytes), 1, 32767);
            }
            var p = new VarPlan { V = v, Index = i, ShortName = NewShort(v.Name), Width = width, FirstSlot = slot };
            if (width <= 255) p.Segments.Add((p.ShortName, width));
            else
            {
                int n = SavFormat.SegmentCount(width);
                for (int k = 0; k < n; k++)
                    p.Segments.Add((k == 0 ? p.ShortName : NewShort(null), SavFormat.SegmentWidth(width, k)));
            }
            slot += p.SlotCount;
            plans.Add(p);
        }
        return plans;
    }

    // ---- dictionary ------------------------------------------------------------------------------

    private static void WritePadded(BinaryWriter w, string s, int len, Encoding? enc = null)
    {
        var b = (enc ?? Encoding.ASCII).GetBytes(s);
        var buf = Enumerable.Repeat((byte)' ', len).ToArray();
        Array.Copy(b, buf, Math.Min(b.Length, len));
        w.Write(buf);
    }

    private static void WriteHeader(BinaryWriter w, Dataset ds, List<VarPlan> plan, bool compress)
    {
        w.Write(Encoding.ASCII.GetBytes("$FL2"));
        WritePadded(w, "@(#) SPSS DATA FILE StatForge", 60);
        w.Write(2);                                // layout code
        w.Write(plan.Sum(p => p.SlotCount));        // nominal case size
        w.Write(compress ? 1 : 0);
        w.Write(0);                                // weight index
        w.Write(ds.CaseCount);
        w.Write(SavFormat.Bias);
        var now = DateTime.Now;
        WritePadded(w, now.ToString("dd MMM yy", CultureInfo.InvariantCulture), 9);
        WritePadded(w, now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), 8);
        WritePadded(w, "", 64);
        w.Write(new byte[3]);
    }

    private static int PrintFormat(Variable v, int segWidth)
    {
        if (v.IsString) return SavFormat.EncodeFormat(SavFormat.FmtA, Math.Min(segWidth, 255), 0);
        int type = SavFormat.ToFormatType(v.Type);
        if (type == SavFormat.FmtDate) return SavFormat.EncodeFormat(type, 11, 0);
        int width = Math.Clamp(v.Width, 1, 40);
        int dec = Math.Clamp(v.Decimals, 0, Math.Min(16, width - 1));
        return SavFormat.EncodeFormat(type, width, dec);
    }

    private static void WriteVariableRecords(BinaryWriter w, VarPlan p)
    {
        var v = p.V;
        for (int seg = 0; seg < p.Segments.Count; seg++)
        {
            var (shortName, segWidth) = p.Segments[seg];
            bool first = seg == 0;
            w.Write(2);
            w.Write(v.IsString ? segWidth : 0);
            byte[]? label = first && !string.IsNullOrEmpty(v.Label) ? Truncate(Utf8.GetBytes(v.Label), 255) : null;
            w.Write(label != null ? 1 : 0);

            var miss = first ? v.Missing : MissingSpec.None;
            bool stringMissInline = v.IsString && p.Width <= 8;
            int nMiss = 0;
            if (!miss.IsEmpty)
            {
                if (!v.IsString) nMiss = miss.HasRange ? -(2 + miss.DiscreteNumbers.Count) : miss.DiscreteNumbers.Count;
                else if (stringMissInline) nMiss = miss.DiscreteStrings.Count;
            }
            w.Write(nMiss);
            int fmt = PrintFormat(v, segWidth);
            w.Write(fmt);
            w.Write(fmt);
            WritePadded(w, shortName, 8);
            if (label != null)
            {
                w.Write(label.Length);
                w.Write(label);
                w.Write(new byte[(4 - label.Length % 4) % 4]);
            }
            if (nMiss != 0)
            {
                if (!v.IsString)
                {
                    if (miss.HasRange)
                    {
                        w.Write(miss.RangeLow!.Value == double.MinValue ? SavFormat.Lowest : miss.RangeLow.Value);
                        w.Write(miss.RangeHigh!.Value == double.MaxValue ? SavFormat.Highest : miss.RangeHigh.Value);
                    }
                    foreach (var d in miss.DiscreteNumbers) w.Write(d);
                }
                else foreach (var s in miss.DiscreteStrings) WritePadded(w, s, 8, Utf8);
            }

            // Continuation records for the remaining 8-byte slots of this segment.
            for (int k = 1; k < SavFormat.SlotsFor(v.IsString ? segWidth : 0); k++)
            {
                w.Write(2); w.Write(-1); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                WritePadded(w, "", 8);
            }
        }
    }

    private static void WriteValueLabels(BinaryWriter w, List<VarPlan> plan)
    {
        foreach (var p in plan)
        {
            var v = p.V;
            if (v.ValueLabels.Count == 0 || (v.IsString && p.Width > 8)) continue;
            var entries = v.IsString
                ? v.ValueLabels.Strings.Select(kv => (Value: PadBytes(kv.Key, 8), kv.Value)).ToList()
                : v.ValueLabels.Numeric.Select(kv => (Value: BitConverter.GetBytes(kv.Key), kv.Value)).ToList();
            w.Write(3);
            w.Write(entries.Count);
            foreach (var (value, label) in entries)
            {
                w.Write(value);
                var lb = Truncate(Utf8.GetBytes(label), 120);
                w.Write((byte)lb.Length);
                w.Write(lb);
                w.Write(new byte[(8 - (lb.Length + 1) % 8) % 8]);
            }
            w.Write(4);
            w.Write(1);
            w.Write(p.FirstSlot + 1);
        }
    }

    private static void WriteExtension(BinaryWriter w, int subtype, int size, int count, Action<BinaryWriter> body)
    {
        w.Write(7); w.Write(subtype); w.Write(size); w.Write(count);
        body(w);
    }

    private static void WriteTextExtension(BinaryWriter w, int subtype, byte[] data) =>
        WriteExtension(w, subtype, 1, data.Length, x => x.Write(data));

    private static void WriteExtensions(BinaryWriter w, List<VarPlan> plan)
    {
        // 3: machine integer info (version, IEEE float, little-endian, UTF-8).
        WriteExtension(w, 3, 4, 8, x => { foreach (int i in new[] { 1, 0, 0, -1, 1, 1, 2, 65001 }) x.Write(i); });
        // 4: machine floating point info.
        WriteExtension(w, 4, 8, 3, x => { x.Write(SavFormat.SysMis); x.Write(SavFormat.Highest); x.Write(SavFormat.Lowest); });

        // 11: display parameters (one triple per segment).
        var display = new List<int>();
        foreach (var p in plan)
            for (int s = 0; s < p.Segments.Count; s++)
            {
                display.Add(SavFormat.MeasureCode(p.V.Measure));
                display.Add(Math.Max(1, p.V.Columns));
                display.Add(SavFormat.AlignCode(p.V.Align));
            }
        if (display.Count > 0) WriteExtension(w, 11, 4, display.Count, x => display.ForEach(x.Write));

        // 13: long variable names.
        var names = string.Join("\t", plan.Select(p => $"{p.ShortName}={p.V.Name}"));
        if (names.Length > 0) WriteTextExtension(w, 13, Utf8.GetBytes(names));

        // 14: very long strings.
        var vls = plan.Where(p => p.Width > 255).Select(p => $"{p.ShortName}={p.Width:00000}\0").ToList();
        if (vls.Count > 0) WriteTextExtension(w, 14, Utf8.GetBytes(string.Join("\t", vls) + "\t"));

        // 18: variable attributes (role).
        var attrs = string.Join("/", plan.Select(p => $"{p.V.Name}:$@Role('{(int)p.V.Role}'\n)"));
        if (attrs.Length > 0) WriteTextExtension(w, 18, Utf8.GetBytes(attrs));

        // 20: character encoding.
        WriteTextExtension(w, 20, Encoding.ASCII.GetBytes("UTF-8"));

        // 21: long string value labels.
        var ms = new MemoryStream();
        using (var b = new BinaryWriter(ms, Utf8, leaveOpen: true))
        {
            foreach (var p in plan.Where(p => p.V.IsString && p.Width > 8 && p.V.ValueLabels.Count > 0))
            {
                var name = Utf8.GetBytes(p.V.Name);
                b.Write(name.Length); b.Write(name);
                b.Write(p.Width);
                b.Write(p.V.ValueLabels.Count);
                foreach (var kv in p.V.ValueLabels.Strings)
                {
                    var value = PadBytes(kv.Key, p.Width);
                    b.Write(value.Length); b.Write(value);
                    var label = Truncate(Utf8.GetBytes(kv.Value), 120);
                    b.Write(label.Length); b.Write(label);
                }
            }
        }
        if (ms.Length > 0) WriteTextExtension(w, 21, ms.ToArray());

        // 22: long string missing values.
        ms = new MemoryStream();
        using (var b = new BinaryWriter(ms, Utf8, leaveOpen: true))
        {
            foreach (var p in plan.Where(p => p.V.IsString && p.Width > 8 && p.V.Missing.DiscreteStrings.Count > 0))
            {
                var name = Utf8.GetBytes(p.V.Name);
                b.Write(name.Length); b.Write(name);
                b.Write((byte)p.V.Missing.DiscreteStrings.Count);
                b.Write(8);
                foreach (var s in p.V.Missing.DiscreteStrings) b.Write(PadBytes(s, 8));
            }
        }
        if (ms.Length > 0) WriteTextExtension(w, 22, ms.ToArray());
    }

    // ---- data ------------------------------------------------------------------------------------

    private static void WriteData(BinaryWriter w, Dataset ds, List<VarPlan> plan, bool compress)
    {
        var sink = compress ? (ISlotSink)new BytecodeSink(w) : new RawSink(w);
        var slot = new byte[8];
        for (int row = 0; row < ds.CaseCount; row++)
        {
            foreach (var p in plan)
            {
                var col = ds.GetColumn(p.Index);
                if (col is NumericColumn n)
                {
                    sink.Number(n[row]);
                    continue;
                }
                var bytes = Truncate(Utf8.GetBytes(((StringColumn)col)[row]), p.Width);
                int offset = 0;
                for (int seg = 0; seg < p.Segments.Count; seg++)
                {
                    int segWidth = p.Segments[seg].Width;
                    int useful = p.Segments.Count == 1 ? p.Width : seg < p.Segments.Count - 1 ? 252 : segWidth;
                    int slots = SavFormat.SlotsFor(segWidth);
                    for (int k = 0; k < slots; k++)
                    {
                        Array.Fill(slot, (byte)' ');
                        int start = k * 8;
                        int take = Math.Max(0, Math.Min(8, useful - start));
                        for (int t = 0; t < take; t++)
                        {
                            int src = offset + start + t;
                            if (src < bytes.Length) slot[t] = bytes[src];
                        }
                        sink.Raw(slot);
                    }
                    offset += useful;
                }
            }
        }
        sink.Finish();
    }

    private interface ISlotSink
    {
        void Number(double d);
        void Raw(byte[] slot);
        void Finish();
    }

    private sealed class RawSink(BinaryWriter w) : ISlotSink
    {
        public void Number(double d) => w.Write(double.IsNaN(d) ? SavFormat.SysMis : d);
        public void Raw(byte[] slot) => w.Write(slot);
        public void Finish() { }
    }

    private sealed class BytecodeSink(BinaryWriter w) : ISlotSink
    {
        private readonly byte[] _cmd = new byte[8];
        private readonly List<byte[]> _pending = [];
        private int _n;

        public void Number(double d)
        {
            if (double.IsNaN(d)) Push(255, null);
            else if (d == Math.Floor(d) && d >= 1 - SavFormat.Bias && d <= 251 - SavFormat.Bias) Push((byte)(d + SavFormat.Bias), null);
            else Push(253, BitConverter.GetBytes(d));
        }

        public void Raw(byte[] slot)
        {
            if (slot.All(b => b == (byte)' ')) Push(254, null);
            else Push(253, (byte[])slot.Clone());
        }

        private void Push(byte code, byte[]? data)
        {
            _cmd[_n++] = code;
            if (data != null) _pending.Add(data);
            if (_n == 8) Flush();
        }

        private void Flush()
        {
            if (_n == 0) return;
            for (int i = _n; i < 8; i++) _cmd[i] = 0;
            w.Write(_cmd);
            foreach (var d in _pending) w.Write(d);
            _pending.Clear();
            _n = 0;
        }

        public void Finish() => Flush();
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private static byte[] PadBytes(string s, int len)
    {
        var b = Truncate(Utf8.GetBytes(s), len);
        var buf = Enumerable.Repeat((byte)' ', len).ToArray();
        Array.Copy(b, buf, b.Length);
        return buf;
    }

    /// <summary>Truncates UTF-8 bytes without splitting a multi-byte character.</summary>
    private static byte[] Truncate(byte[] b, int max)
    {
        if (b.Length <= max) return b;
        int n = max;
        while (n > 0 && (b[n] & 0xC0) == 0x80) n--;
        return b[..n];
    }
}
