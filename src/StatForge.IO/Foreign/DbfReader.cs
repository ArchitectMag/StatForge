using System.Globalization;
using System.Text;
using StatForge.Core.Data;

namespace StatForge.IO.Foreign;

/// <summary>dBASE (.dbf) files: character, numeric, float, date and logical fields. Deleted records are skipped.</summary>
public static class DbfReader
{
    public static Dataset Read(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length < 33) throw new InvalidDataException("This is not a dBASE file.");
        int nrec = BitConverter.ToInt32(b, 4);
        int headerLen = BitConverter.ToUInt16(b, 8);
        int recLen = BitConverter.ToUInt16(b, 10);
        // Code page byte 29: 0x57/0x03 Windows-1252, 0x01 code page 437, 0x7D... default ANSI.
        Encoding enc;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            enc = b[29] switch { 0x01 => Encoding.GetEncoding(437), 0x02 => Encoding.GetEncoding(850), 0x7B or 0x7C or 0x7D or 0x7E => Encoding.GetEncoding(857), 0x64 => Encoding.GetEncoding(852), _ => Encoding.GetEncoding(1252) };
        }
        catch (Exception) { enc = Encoding.Latin1; }
        var fields = new List<(string Name, char Type, int Len, int Dec, int Off)>();
        int off = 1;
        for (int p = 32; p + 32 <= headerLen && b[p] != 0x0D; p += 32)
        {
            int nameEnd = Array.IndexOf(b, (byte)0, p, 11);
            string name = Encoding.ASCII.GetString(b, p, (nameEnd < 0 ? p + 11 : nameEnd) - p).Trim();
            char type = (char)b[p + 11];
            int len = b[p + 16], dec = b[p + 17];
            fields.Add((name, type, len, dec, off));
            off += len;
        }
        var rows = new List<int>();
        for (int r = 0; r < nrec; r++)
        {
            int start = headerLen + r * recLen;
            if (start + recLen > b.Length) break;
            if (b[start] != (byte)'*') rows.Add(start);
        }
        var ds = new Dataset();
        if (rows.Count > 0) ds.InsertCases(0, rows.Count);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in fields)
        {
            string name = Variable.MakeValidName(f.Name, taken);
            string Raw(int start) => enc.GetString(b, start + f.Off, f.Len).Trim();
            Variable v;
            Column col;
            switch (f.Type)
            {
                case 'N' or 'F':
                {
                    var vals = rows.Select(s => double.TryParse(Raw(s), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN).ToList();
                    v = new Variable(name, VariableType.Numeric) { Width = Math.Clamp(f.Len, 1, 40), Decimals = Math.Min(f.Dec, 16) };
                    v.Measure = f.Dec == 0 && vals.Where(d => !double.IsNaN(d)).Distinct().Count() < TableBuilder.NominalThreshold ? MeasureLevel.Nominal : MeasureLevel.Scale;
                    col = new NumericColumn(vals);
                    break;
                }
                case 'D':
                {
                    var vals = rows.Select(s => DateTime.TryParseExact(Raw(s), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? SpssDate.ToSeconds(dt) : double.NaN).ToList();
                    v = new Variable(name, VariableType.Date) { Width = 11, Decimals = 0, Measure = MeasureLevel.Scale };
                    col = new NumericColumn(vals);
                    break;
                }
                case 'L':
                {
                    var vals = rows.Select(s => Raw(s).ToUpperInvariant() switch { "T" or "Y" => 1.0, "F" or "N" => 0.0, _ => double.NaN }).ToList();
                    v = new Variable(name, VariableType.Numeric) { Width = 1, Decimals = 0, Measure = MeasureLevel.Nominal };
                    v.ValueLabels.Set(0, "False");
                    v.ValueLabels.Set(1, "True");
                    col = new NumericColumn(vals);
                    break;
                }
                default:
                {
                    var vals = rows.Select(Raw).ToList();
                    int width = Math.Max(1, f.Len);
                    v = new Variable(name, VariableType.String) { Width = width, Measure = MeasureLevel.Nominal, Columns = Math.Clamp(width, 8, 40) };
                    col = new StringColumn(vals);
                    break;
                }
            }
            ds.InsertVariable(ds.VariableCount, v, col);
        }
        ds.IsDirty = false;
        return ds;
    }
}
