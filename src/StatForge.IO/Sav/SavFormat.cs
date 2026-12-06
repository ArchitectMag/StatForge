using StatForge.Core.Data;

namespace StatForge.IO.Sav;

/// <summary>Constants and helpers shared by the .sav reader and writer (SPSS system file format).</summary>
internal static class SavFormat
{
    public const double SysMis = -double.MaxValue;
    public const double Highest = double.MaxValue;
    public static readonly double Lowest = BitConverter.Int64BitsToDouble(unchecked((long)0xffeffffffffffffeUL));
    public const double Bias = 100.0;

    // Print/write format type codes.
    public const int FmtA = 1, FmtAHex = 2, FmtComma = 3, FmtDollar = 4, FmtF = 5, FmtIB = 6, FmtPIBHex = 7, FmtP = 8,
        FmtPIB = 9, FmtPK = 10, FmtRB = 11, FmtRBHex = 12, FmtZ = 15, FmtN = 16, FmtE = 17, FmtDate = 20, FmtTime = 21,
        FmtDateTime = 22, FmtADate = 23, FmtJDate = 24, FmtDTime = 25, FmtWkday = 26, FmtMonth = 27, FmtMoyr = 28,
        FmtQyr = 29, FmtWkyr = 30, FmtPct = 31, FmtDot = 32, FmtCCA = 33, FmtEDate = 38, FmtSDate = 39;

    public static int EncodeFormat(int type, int width, int decimals) => (type << 16) | (width << 8) | decimals;

    public static (int Type, int Width, int Decimals) DecodeFormat(int f) => ((f >> 16) & 0xff, (f >> 8) & 0xff, f & 0xff);

    public static VariableType ToVariableType(int fmtType) => fmtType switch
    {
        FmtA or FmtAHex => VariableType.String,
        FmtComma => VariableType.Comma,
        FmtDot => VariableType.Dot,
        FmtE => VariableType.ScientificNotation,
        FmtDollar => VariableType.Dollar,
        FmtCCA or 34 or 35 or 36 or 37 => VariableType.CustomCurrency,
        FmtN => VariableType.RestrictedNumeric,
        FmtDate or FmtTime or FmtDateTime or FmtADate or FmtJDate or FmtDTime or FmtWkday or FmtMonth or FmtMoyr
            or FmtQyr or FmtWkyr or FmtEDate or FmtSDate => VariableType.Date,
        _ => VariableType.Numeric,
    };

    public static int ToFormatType(VariableType t) => t switch
    {
        VariableType.String => FmtA,
        VariableType.Comma => FmtComma,
        VariableType.Dot => FmtDot,
        VariableType.ScientificNotation => FmtE,
        VariableType.Date => FmtDate,
        VariableType.Dollar => FmtDollar,
        VariableType.CustomCurrency => FmtCCA,
        VariableType.RestrictedNumeric => FmtN,
        _ => FmtF,
    };

    public static int MeasureCode(MeasureLevel m) => m switch
    {
        MeasureLevel.Nominal => 1,
        MeasureLevel.Ordinal => 2,
        MeasureLevel.Scale => 3,
        _ => 0,
    };

    public static MeasureLevel MeasureFromCode(int c) => c switch
    {
        1 => MeasureLevel.Nominal,
        2 => MeasureLevel.Ordinal,
        3 => MeasureLevel.Scale,
        _ => MeasureLevel.Unknown,
    };

    public static int AlignCode(Alignment a) => a switch { Alignment.Left => 0, Alignment.Center => 2, _ => 1 };
    public static Alignment AlignFromCode(int c) => c switch { 0 => Alignment.Left, 2 => Alignment.Center, _ => Alignment.Right };

    /// <summary>Number of 8-byte slots a variable of this width occupies (0 = numeric). Widths up to 255 only.</summary>
    public static int SlotsFor(int stringWidth) => stringWidth == 0 ? 1 : (stringWidth + 7) / 8;

    /// <summary>Segments used by a very long string (> 255 bytes); each segment holds up to 255 bytes in 256-byte slots.</summary>
    public static int SegmentCount(int width) => width <= 255 ? 1 : (width + 251) / 252;

    public static int SegmentWidth(int width, int segment)
    {
        int n = SegmentCount(width);
        if (n == 1) return width;
        return segment < n - 1 ? 255 : width - segment * 252;
    }
}

public sealed class SavFormatException(string message) : Exception(message);
