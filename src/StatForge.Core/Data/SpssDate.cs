using System.Globalization;

namespace StatForge.Core.Data;

/// <summary>SPSS stores dates as seconds since 14 October 1582 (start of the Gregorian calendar).</summary>
public static class SpssDate
{
    public static readonly DateTime Epoch = new(1582, 10, 14, 0, 0, 0, DateTimeKind.Unspecified);

    public static double ToSeconds(DateTime dt) => (dt - Epoch).TotalSeconds;

    public static DateTime FromSeconds(double seconds) => Epoch.AddSeconds(seconds);

    /// <summary>DATE11 format: dd-MMM-yyyy.</summary>
    public static string Format(double seconds)
    {
        if (double.IsNaN(seconds)) return ".";
        try
        {
            var dt = FromSeconds(seconds);
            return dt.TimeOfDay == TimeSpan.Zero
                ? dt.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture)
                : dt.ToString("dd-MMM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return seconds.ToString(CultureInfo.InvariantCulture);
        }
    }
}
