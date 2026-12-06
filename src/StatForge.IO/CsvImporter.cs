using System.Globalization;
using System.Text;
using StatForge.Core.Data;

namespace StatForge.IO;

public sealed record CsvOptions
{
    /// <summary>Null = auto-detect among comma, semicolon, tab and pipe.</summary>
    public string? Delimiter { get; init; }
    public bool FirstRowIsHeader { get; init; } = true;
    /// <summary>Culture for numbers (decimal separator). Null = auto: comma decimals when the delimiter is ';'.</summary>
    public CultureInfo? Culture { get; init; }
    /// <summary>Null = UTF-8 if valid (with or without BOM), otherwise Windows-1254 (Turkish).</summary>
    public Encoding? Encoding { get; init; }
}

/// <summary>Imports delimited text files (File > Import Data > CSV Data).</summary>
public static class CsvImporter
{
    static CsvImporter() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Dataset Import(string path, CsvOptions? options = null)
    {
        options ??= new CsvOptions();
        var bytes = File.ReadAllBytes(path);
        var enc = options.Encoding ?? DetectEncoding(bytes);
        var text = enc.GetString(bytes);
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var ds = ImportText(text, options);
        ds.Name = Path.GetFileNameWithoutExtension(path);
        return ds;
    }

    public static Dataset ImportText(string text, CsvOptions? options = null)
    {
        options ??= new CsvOptions();
        string delimiter = options.Delimiter ?? DetectDelimiter(text);
        var culture = options.Culture ?? (delimiter == ";" ? new CultureInfo("tr-TR") : CultureInfo.InvariantCulture);

        var records = Parse(text, delimiter[0])
            .Where(r => !r.All(string.IsNullOrWhiteSpace))
            .ToList();

        IReadOnlyList<string?> headers = [];
        if (options.FirstRowIsHeader && records.Count > 0)
        {
            headers = records[0];
            records.RemoveAt(0);
        }
        var rows = records.Select(r => r.Cast<object?>().ToArray()).ToList();
        return TableBuilder.Build(headers, rows, culture);
    }

    /// <summary>RFC 4180 parser: quoted fields, doubled quotes, embedded delimiters and newlines. Unquoted fields are trimmed.</summary>
    public static IEnumerable<string[]> Parse(string text, char delimiter)
    {
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false, wasQuoted = false;
        int i = 0;

        string Take()
        {
            string s = wasQuoted ? field.ToString() : field.ToString().Trim();
            field.Clear();
            wasQuoted = false;
            return s;
        }

        while (i < text.Length)
        {
            char c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i += 2; continue; }
                    inQuotes = false;
                }
                else field.Append(c);
                i++;
                continue;
            }
            if (c == '"' && field.ToString().Trim().Length == 0)
            {
                field.Clear();
                inQuotes = wasQuoted = true;
            }
            else if (c == delimiter) row.Add(Take());
            else if (c == '\r' || c == '\n')
            {
                row.Add(Take());
                yield return row.ToArray();
                row.Clear();
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            }
            else if (!wasQuoted) field.Append(c);
            i++;
        }
        if (field.Length > 0 || row.Count > 0 || wasQuoted)
        {
            row.Add(Take());
            yield return row.ToArray();
        }
    }

    public static string DetectDelimiter(string text)
    {
        var lines = text.Split('\n').Take(20).Where(l => l.Trim().Length > 0).ToList();
        string[] candidates = [",", ";", "\t", "|"];
        string best = ",";
        double bestScore = -1;
        foreach (var d in candidates)
        {
            var counts = lines.Select(l => CountOutsideQuotes(l, d[0])).ToList();
            if (counts.Count == 0 || counts[0] == 0) continue;
            // Prefer delimiters that appear a consistent number of times per line.
            double consistency = counts.Count(c => c == counts[0]) / (double)counts.Count;
            double score = consistency * 1000 + counts[0];
            if (score > bestScore) { bestScore = score; best = d; }
        }
        return best;
    }

    private static int CountOutsideQuotes(string line, char d)
    {
        int n = 0;
        bool q = false;
        foreach (char c in line)
        {
            if (c == '"') q = !q;
            else if (c == d && !q) n++;
        }
        return n;
    }

    public static Encoding DetectEncoding(byte[] bytes)
    {
        try
        {
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return new UTF8Encoding(false);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1254);
        }
    }
}
