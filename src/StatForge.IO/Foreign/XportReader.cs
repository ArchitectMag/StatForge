using System.Text;
using StatForge.Core.Data;

namespace StatForge.IO.Foreign;

/// <summary>
/// SAS transport (XPORT version 5) files, as written by SAS's XPORT engine and required by many agencies.
/// Numbers are IBM System/370 floating point; only the first member (dataset) of a library is read.
/// </summary>
public static class XportReader
{
    public sealed record Result(Dataset Data, string Member, int MemberCount);

    public static Result Read(string path, string? member = null)
    {
        var b = File.ReadAllBytes(path);
        string Ascii(int pos, int len) => Encoding.Latin1.GetString(b, pos, Math.Min(len, b.Length - pos));
        if (b.Length < 80 * 8 || !Ascii(0, 80).StartsWith("HEADER RECORD*******LIBRARY HEADER RECORD!!!!!!!"))
        {
            if (b.Length > 32 && b[12] == 0xC2 && b[13] == 0xEA && b[14] == 0x81 && b[15] == 0x60)
                throw new InvalidDataException("This is a SAS data file (.sas7bdat). Only SAS transport (XPORT) files can be read; in SAS, write it with LIBNAME x XPORT 'file.xpt' or PROC COPY.");
            if (Ascii(0, 80).Contains("LIBV8"))
                throw new InvalidDataException("SAS transport version 8 files are not supported; write version 5 (XPORT engine).");
            throw new InvalidDataException("This is not a SAS transport (XPORT) file.");
        }
        // Member header positions.
        var members = new List<int>();
        for (int p = 240; p + 80 <= b.Length; p += 80)
            if (Ascii(p, 48) == "HEADER RECORD*******MEMBER  HEADER RECORD!!!!!!!") members.Add(p);
        if (members.Count == 0) throw new InvalidDataException("SAS transport file: no dataset found.");
        int chosen = 0;
        var memberNames = members.Select(p => Ascii(p + 160 + 8, 8).TrimEnd()).ToList();
        if (member != null)
        {
            chosen = memberNames.FindIndex(m => m.Equals(member, StringComparison.OrdinalIgnoreCase));
            if (chosen < 0) throw new InvalidDataException($"SAS transport file: there is no dataset named {member}; it holds {string.Join(", ", memberNames)}.");
        }
        int mh = members[chosen];
        int namestrLen = int.Parse(Ascii(mh + 74, 4).Trim());
        string dsName = memberNames[chosen];
        int nsHeader = mh + 80 * 4;
        if (Ascii(nsHeader, 48) != "HEADER RECORD*******NAMESTR HEADER RECORD!!!!!!!") throw new InvalidDataException("SAS transport file: NAMESTR header missing.");
        int nvars = int.Parse(Ascii(nsHeader + 54, 4));
        int pos = nsHeader + 80;
        var vars = new List<(bool Num, int Len, string Name, string Label, string Format, int Fl, int Fd, int Pos)>();
        static short S16(byte[] a, int i) => (short)((a[i] << 8) | a[i + 1]);
        static int S32(byte[] a, int i) => (a[i] << 24) | (a[i + 1] << 16) | (a[i + 2] << 8) | a[i + 3];
        for (int i = 0; i < nvars; i++)
        {
            int q = pos + i * namestrLen;
            vars.Add((S16(b, q) == 1, S16(b, q + 4), Ascii(q + 8, 8).TrimEnd(), Ascii(q + 16, 40).TrimEnd(), Ascii(q + 56, 8).TrimEnd(), S16(b, q + 64), S16(b, q + 66), S32(b, q + 84)));
        }
        pos += nvars * namestrLen;
        pos = (pos + 79) / 80 * 80;
        if (Ascii(pos, 48) != "HEADER RECORD*******OBS     HEADER RECORD!!!!!!!") throw new InvalidDataException("SAS transport file: OBS header missing.");
        pos += 80;
        int end = chosen + 1 < members.Count ? members[chosen + 1] : b.Length;
        int rowLen = vars.Sum(v => v.Len);
        int rows = rowLen == 0 ? 0 : (end - pos) / rowLen;
        // Trailing blank padding (to the 80-byte record) is not an observation.
        while (rows > 0)
        {
            int start = pos + (rows - 1) * rowLen;
            bool blank = true;
            for (int j = 0; j < rowLen && blank; j++) blank = b[start + j] == (byte)' ';
            if (!blank || end - (start) > 80 + rowLen) break;
            rows--;
        }
        var ds = new Dataset();
        if (rows > 0) ds.InsertCases(0, rows);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in vars)
        {
            string name = Variable.MakeValidName(v.Name, taken);
            Variable sv;
            Column col;
            if (v.Num)
            {
                var vals = new double[rows];
                for (int r = 0; r < rows; r++) vals[r] = Ibm(b, pos + r * rowLen + v.Pos, v.Len);
                bool date = v.Format is "DATE" or "MMDDYY" or "DDMMYY" or "YYMMDD" or "E8601DA" or "DATE9" or "WORDDATE";
                bool dateTime = v.Format is "DATETIME" or "E8601DT";
                if (date || dateTime)
                {
                    double off = SpssDate.ToSeconds(new DateTime(1960, 1, 1));
                    for (int r = 0; r < rows; r++) if (!double.IsNaN(vals[r])) vals[r] = off + (date ? vals[r] * 86400 : vals[r]);
                    sv = new Variable(name, VariableType.Date) { Width = dateTime ? 20 : 11, Decimals = 0, Measure = MeasureLevel.Scale };
                }
                else
                {
                    int dec = v.Fd > 0 ? v.Fd : vals.Where(d => !double.IsNaN(d)).Select(Decimals).DefaultIfEmpty(0).Max();
                    sv = new Variable(name, VariableType.Numeric) { Width = Math.Clamp(v.Fl > 0 ? v.Fl : 8, 1, 40), Decimals = Math.Min(dec, 16), Measure = MeasureLevel.Scale };
                }
                col = new NumericColumn(vals);
            }
            else
            {
                var vals = new string[rows];
                for (int r = 0; r < rows; r++) vals[r] = Encoding.Latin1.GetString(b, pos + r * rowLen + v.Pos, v.Len).TrimEnd(' ', '\0');
                sv = new Variable(name, VariableType.String) { Width = Math.Max(1, v.Len), Measure = MeasureLevel.Nominal, Columns = Math.Clamp(v.Len, 8, 40) };
                col = new StringColumn(vals);
            }
            sv.Label = v.Label;
            ds.InsertVariable(ds.VariableCount, sv, col);
        }
        ds.IsDirty = false;
        return new Result(ds, dsName, members.Count);
    }

    private static int Decimals(double d)
    {
        string s = d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        if (s.Contains('E')) return 16;
        int p = s.IndexOf('.');
        return p < 0 ? 0 : s.Length - p - 1;
    }

    /// <summary>IBM hexadecimal floating point (2–8 bytes, big-endian). SAS missing values (., .A–.Z, ._) give NaN.</summary>
    internal static double Ibm(byte[] b, int pos, int len)
    {
        byte first = b[pos];
        bool restZero = true;
        for (int i = 1; i < len; i++) if (b[pos + i] != 0) { restZero = false; break; }
        if (restZero && (first == 0x2e || first == 0x5f || first is >= 0x41 and <= 0x5a)) return double.NaN;
        ulong mant = 0;
        for (int i = 1; i < 8; i++) mant = (mant << 8) | (i < len ? b[pos + i] : (byte)0);
        if (mant == 0) return 0;
        int exp = (first & 0x7f) - 64;
        double v = mant / 72057594037927936.0 * Math.Pow(16, exp); // mantissa / 2^56
        v = (first & 0x80) != 0 ? -v : v;
        // Give the value with the 15 significant digits a double can hold, as SAS shows it.
        return double.Parse(v.ToString("G15", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
    }
}
