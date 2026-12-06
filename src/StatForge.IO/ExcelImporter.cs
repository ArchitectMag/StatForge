using System.Text;
using ExcelDataReader;
using StatForge.Core.Data;

namespace StatForge.IO;

/// <summary>Imports a worksheet from .xlsx / .xls (File > Import Data > Excel).</summary>
public static class ExcelImporter
{
    static ExcelImporter() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Lists worksheet names, for the "Read Excel File" dialog.</summary>
    public static IReadOnlyList<string> SheetNames(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var names = new List<string>();
        do names.Add(reader.Name); while (reader.NextResult());
        return names;
    }

    public static Dataset Import(string path, string? sheet = null, bool firstRowIsHeader = true)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        do
        {
            if (sheet != null && !string.Equals(reader.Name, sheet, StringComparison.OrdinalIgnoreCase)) continue;
            var rows = new List<object?[]>();
            while (reader.Read())
            {
                var row = new object?[reader.FieldCount];
                for (int i = 0; i < reader.FieldCount; i++) row[i] = reader.GetValue(i);
                if (row.All(x => x is null || (x is string s && string.IsNullOrWhiteSpace(s)))) continue;
                rows.Add(row);
            }
            IReadOnlyList<string?> headers = [];
            if (firstRowIsHeader && rows.Count > 0)
            {
                headers = rows[0].Select(x => x?.ToString()).ToList();
                rows.RemoveAt(0);
            }
            var ds = TableBuilder.Build(headers, rows);
            ds.Name = Path.GetFileNameWithoutExtension(path);
            return ds;
        } while (reader.NextResult());
        throw new ArgumentException($"Worksheet '{sheet}' not found.");
    }
}
