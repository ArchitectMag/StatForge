using System.Globalization;
using System.Net;
using System.Text;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands;

/// <summary>
/// Output Viewer documents from syntax: OUTPUT NEW / NAME / ACTIVATE / CLOSE / DISPLAY / EXPORT / SAVE, plus FILE HANDLE
/// and the INSERT HIDDEN / INSERT EXEC forms. The active document is the one the application shows; the others are kept
/// by name in the session.
/// </summary>
public static class OutputCommands
{
    /// <summary>Renders a document as HTML; set by the application (its Viewer exporter). A plain built-in rendering is used otherwise.</summary>
    public static Func<OutputDocument, string>? HtmlRenderer { get; set; }

    public static void RegisterAll()
    {
        Session.Register("OUTPUT NEW", "Output New", New, silent: true);
        Session.Register("OUTPUT NAME", "Output Name", Name, silent: true);
        Session.Register("OUTPUT ACTIVATE", "Output Activate", Activate, silent: true);
        Session.Register("OUTPUT CLOSE", "Output Close", Close, silent: true);
        Session.Register("OUTPUT DISPLAY", "Output Display", Display);
        Session.Register("OUTPUT EXPORT", "Output Export", Export, silent: true);
        Session.Register("OUTPUT SAVE", "Output Save", Save, silent: true);
        Session.Register("FILE HANDLE", "File Handle", FileHandle, silent: true);
        Session.Register("INSERT HIDDEN", "Insert", (s, c, p) => Session.RunRegistered("INSERT", s, c, p), silent: true);
        Session.Register("INSERT EXEC", "Insert", (s, c, p) => Session.RunRegistered("INSERT", s, c, p), silent: true);
    }

    /// <summary>NAME=x or a bare name as the first token; null when absent.</summary>
    private static string? DocName(Command c)
    {
        var t = c.Main.Tokens;
        if (KeyValues.Get(t, "NAME") is { Count: > 0 } n) return n[0].IsPunct("*") ? "*" : n[0].Text;
        var first = t.FirstOrDefault();
        if (first.Text == null) return null;
        if (first.IsPunct("*")) return "*";
        if (t.Count > 1 && t[1].IsPunct("=")) return null; // a KEY=value specification, not a name
        return first.Kind is TokenKind.Identifier or TokenKind.String ? first.Text : null;
    }

    private static OutputDocument Snapshot(OutputDocument d)
    {
        var copy = new OutputDocument { Name = d.Name };
        copy.Procedures.AddRange(d.Procedures);
        return copy;
    }

    private static string NextName(Session s)
    {
        int i = 1;
        while (s.Output.Name.Equals($"Document{i}", StringComparison.OrdinalIgnoreCase) || s.NamedOutputs.ContainsKey($"Document{i}")) i++;
        return $"Document{i}";
    }

    private static void Stash(Session s)
    {
        if (s.Output.Procedures.Count > 0 || !s.NamedOutputs.ContainsKey(s.Output.Name))
            s.NamedOutputs[s.Output.Name] = Snapshot(s.Output);
    }

    private static void CheckName(string name, string cmd)
    {
        if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] is '@' or '#' or '$') || name.Any(ch => char.IsWhiteSpace(ch)))
            throw new SyntaxException($"{cmd}: {name} is not a valid document name.");
    }

    private static void New(Session s, Command c, OutputProcedure p)
    {
        string name = DocName(c) is { } n && n != "*" ? n : NextName(s);
        CheckName(name, "OUTPUT NEW");
        Stash(s);
        s.NamedOutputs.Remove(name);
        s.Output.Load(name, []);
    }

    private static void Name(Session s, Command c, OutputProcedure p)
    {
        string name = DocName(c) ?? throw new SyntaxException("OUTPUT NAME: specify the new document name.");
        CheckName(name, "OUTPUT NAME");
        if (s.NamedOutputs.ContainsKey(name) && !name.Equals(s.Output.Name, StringComparison.OrdinalIgnoreCase))
            throw new SyntaxException($"OUTPUT NAME: another open document is already named {name}.");
        s.NamedOutputs.Remove(s.Output.Name);
        s.Output.Rename(name);
    }

    private static void Activate(Session s, Command c, OutputProcedure p)
    {
        string name = DocName(c) ?? throw new SyntaxException("OUTPUT ACTIVATE: specify the document name.");
        if (name == "*" || name.Equals(s.Output.Name, StringComparison.OrdinalIgnoreCase)) return;
        if (!s.NamedOutputs.Remove(name, out var target)) throw new SyntaxException($"OUTPUT ACTIVATE: there is no open document named {name}.");
        Stash(s);
        s.Output.Load(target.Name, target.Procedures);
    }

    private static void Close(Session s, Command c, OutputProcedure p)
    {
        string name = DocName(c) ?? "*";
        if (name.Equals("ALL", StringComparison.OrdinalIgnoreCase))
        {
            s.NamedOutputs.Clear();
            s.Output.Load(NextName(s), []);
            return;
        }
        if (name == "*" || name.Equals(s.Output.Name, StringComparison.OrdinalIgnoreCase))
        {
            // SPSS opens a new Viewer for later output when the active one is closed.
            s.NamedOutputs.Remove(s.Output.Name);
            string next = NextName(s);
            s.Output.Load(next, []);
            return;
        }
        if (!s.NamedOutputs.Remove(name)) throw new SyntaxException($"OUTPUT CLOSE: there is no open document named {name}.");
    }

    private static void Display(Session s, Command c, OutputProcedure p)
    {
        var t = p.Add(new PivotTable("Output Documents"));
        t.CornerLabels.Add("Document");
        t.Headers("Status", "Procedures");
        t.AddRow(s.Output.Name, Cell.Of("Active"), Cell.Count(s.Output.Procedures.Count));
        foreach (var (n, d) in s.NamedOutputs.Where(kv => !kv.Key.Equals(s.Output.Name, StringComparison.OrdinalIgnoreCase)).OrderBy(kv => kv.Key))
            t.AddRow(n, Cell.Of("Open"), Cell.Count(d.Procedures.Count));
    }

    private static OutputDocument Target(Session s, Command c, string cmd)
    {
        string? name = DocName(c);
        if (name == null || name == "*" || name.Equals(s.Output.Name, StringComparison.OrdinalIgnoreCase)) return s.Output;
        return s.NamedOutputs.TryGetValue(name, out var d) ? d : throw new SyntaxException($"{cmd}: there is no open document named {name}.");
    }

    private static string FilePath(Session s, Subcommand sub, string key, string cmd)
    {
        var v = KeyValues.Get(sub, key);
        if (v is not { Count: > 0 } || v[0].Kind != TokenKind.String) throw new SyntaxException($"{cmd}: /{sub.Name} needs {key}='file'.");
        string path = s.ResolvePath(v[0].Text);
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir != null && !Directory.Exists(dir)) throw new SyntaxException($"{cmd}: the folder {dir} does not exist.");
        return path;
    }

    /// <summary>The items to export: all, or only visible ones (CONTENTS EXPORT=VISIBLE).</summary>
    private static List<(OutputProcedure Proc, OutputItem Item)> Items(OutputDocument d, bool visibleOnly) =>
        d.Procedures.SelectMany(pr => pr.Items.Select(i => (pr, i))).Where(t => !visibleOnly || t.i.Visible).ToList();

    private static void Export(Session s, Command c, OutputProcedure p)
    {
        const string cmd = "OUTPUT EXPORT";
        var doc = Target(s, c, cmd);
        bool visible = KeyValues.Word(c.Sub("CONTENTS"), "EXPORT") == "VISIBLE";
        int written = 0;
        foreach (var sub in c.Subcommands)
        {
            switch (sub.Name)
            {
                case "CONTENTS": break;
                case "HTML":
                {
                    string path = FilePath(s, sub, "DOCUMENTFILE", cmd);
                    File.WriteAllText(path, Html(doc, visible), new UTF8Encoding(false));
                    written++;
                    break;
                }
                case "TEXT":
                {
                    string path = FilePath(s, sub, "DOCUMENTFILE", cmd);
                    File.WriteAllText(path, Text(doc, visible), KeyValues.Word(sub, "ENCODING") == "LOCALE" ? Encoding.Default : new UTF8Encoding(false));
                    written++;
                    break;
                }
                case "XLSX" or "XLS":
                {
                    string path = FilePath(s, sub, "DOCUMENTFILE", cmd);
                    if (sub.Name == "XLS") { path = Path.ChangeExtension(path, ".xlsx"); p.Warn($"{cmd}: the older .xls format is written as .xlsx: {path}."); }
                    Xlsx(doc, visible, path);
                    written++;
                    break;
                }
                default:
                    p.Warn($"{cmd}: export to /{sub.Name} is not supported; use HTML, TEXT or XLSX.");
                    break;
            }
        }
        if (written == 0 && !c.Subcommands.Any(x => x.Name is not "CONTENTS")) throw new SyntaxException($"{cmd}: specify an export format: /HTML, /TEXT or /XLSX with DOCUMENTFILE='file'.");
    }

    private static void Save(Session s, Command c, OutputProcedure p)
    {
        const string cmd = "OUTPUT SAVE";
        var doc = Target(s, c, cmd);
        var file = KeyValues.Get(c.Main.Tokens, "OUTFILE");
        if (file is not { Count: > 0 } || file[0].Kind != TokenKind.String) throw new SyntaxException($"{cmd}: specify OUTFILE='file'.");
        string path = s.ResolvePath(file[0].Text);
        // StatForge has no .spv format; the document is kept as a self-contained HTML file next to the requested name.
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".htm" or ".html"))
        {
            path = Path.ChangeExtension(path, ".html");
            p.Add(new OutputText("Output Save", $"Viewer files are saved in HTML format: {path}", OutputTextKind.Note));
        }
        File.WriteAllText(path, Html(doc, false), new UTF8Encoding(false));
    }

    private static void FileHandle(Session s, Command c, OutputProcedure p)
    {
        var t = c.Main.Tokens;
        if (t.Count == 0 || t[0].Kind != TokenKind.Identifier) throw new SyntaxException("FILE HANDLE: specify the handle name.");
        string handle = t[0].Text;
        var name = c.Sub("NAME") is { } ns ? ns.Tokens.FirstOrDefault(x => x.Kind == TokenKind.String) : KeyValues.Get(t, "NAME")?.FirstOrDefault() ?? default;
        if (name.Text == null || name.Kind != TokenKind.String) throw new SyntaxException("FILE HANDLE: specify /NAME='file or folder'.");
        s.FileHandles[handle] = name.Text;
    }

    // ---- renderers ------------------------------------------------------------------------------

    public static string Text(OutputDocument doc, bool visibleOnly)
    {
        var sb = new StringBuilder();
        foreach (var (_, item) in Items(doc, visibleOnly))
        {
            switch (item)
            {
                case OutputTitle t: sb.AppendLine(t.Title).AppendLine(new string('=', t.Title.Length)).AppendLine(); break;
                case PivotTable pt: sb.AppendLine(pt.ToText()).AppendLine(); break;
                case OutputText ot: sb.AppendLine(ot.Title).AppendLine(ot.Text).AppendLine(); break;
                case ChartItem ch: sb.AppendLine($"[Chart: {ch.Title}]").AppendLine(); break;
            }
        }
        return sb.ToString();
    }

    private static string Html(OutputDocument doc, bool visibleOnly)
    {
        if (!visibleOnly && HtmlRenderer != null) return HtmlRenderer(doc);
        var sb = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>")
            .Append(WebUtility.HtmlEncode(doc.Name)).Append("</title><style>body{font-family:Segoe UI,Arial,sans-serif}table{border-collapse:collapse;margin:8px 0}td,th{border:1px solid #bbb;padding:2px 6px}td.n{text-align:right}</style></head><body>");
        foreach (var (_, item) in Items(doc, visibleOnly))
        {
            switch (item)
            {
                case OutputTitle t: sb.Append("<h2>").Append(WebUtility.HtmlEncode(t.Title)).Append("</h2>"); break;
                case PivotTable pt:
                {
                    sb.Append("<table><caption><b>").Append(WebUtility.HtmlEncode(pt.Title)).Append("</b></caption>");
                    int lv = pt.RowLabelLevels;
                    foreach (var hr in pt.ColumnHeaders)
                    {
                        sb.Append("<tr>");
                        for (int i = 0; i < lv; i++) sb.Append("<th></th>");
                        foreach (var h in hr) sb.Append($"<th colspan=\"{h.Span}\">").Append(WebUtility.HtmlEncode(h.Text)).Append("</th>");
                        sb.Append("</tr>");
                    }
                    foreach (var r in pt.Rows)
                    {
                        sb.Append("<tr>");
                        for (int i = 0; i < lv; i++) sb.Append("<th>").Append(WebUtility.HtmlEncode(i < r.Labels.Count ? r.Labels[i] : "")).Append("</th>");
                        foreach (var cell in r.Cells) sb.Append(cell.Value.HasValue ? "<td class=\"n\">" : "<td>").Append(WebUtility.HtmlEncode(cell.Display())).Append("</td>");
                        sb.Append("</tr>");
                    }
                    sb.Append("</table>");
                    foreach (var f in pt.Footnotes) sb.Append("<div><small>").Append(WebUtility.HtmlEncode(f)).Append("</small></div>");
                    break;
                }
                case OutputText ot: sb.Append("<pre>").Append(WebUtility.HtmlEncode(ot.Text)).Append("</pre>"); break;
                case ChartItem ch: sb.Append("<p><i>").Append(WebUtility.HtmlEncode("Chart: " + ch.Title)).Append("</i></p>"); break;
            }
        }
        return sb.Append("</body></html>").ToString();
    }

    /// <summary>All tables on one worksheet, one below the other with a title row; text items as single cells.</summary>
    private static void Xlsx(OutputDocument doc, bool visibleOnly, string path)
    {
        var rows = new List<object?[]>();
        foreach (var (_, item) in Items(doc, visibleOnly))
        {
            switch (item)
            {
                case OutputTitle t: rows.Add([t.Title]); break;
                case PivotTable pt:
                {
                    rows.Add([pt.Title]);
                    int lv = pt.RowLabelLevels;
                    foreach (var hr in pt.ColumnHeaders)
                    {
                        var line = new List<object?>();
                        for (int i = 0; i < lv; i++) line.Add(i < pt.CornerLabels.Count && hr == pt.ColumnHeaders[^1] ? pt.CornerLabels[i] : "");
                        foreach (var h in hr) { line.Add(h.Text); for (int k = 1; k < h.Span; k++) line.Add(""); }
                        rows.Add(line.ToArray());
                    }
                    foreach (var r in pt.Rows)
                    {
                        var line = new List<object?>();
                        for (int i = 0; i < lv; i++) line.Add(i < r.Labels.Count ? r.Labels[i] : "");
                        foreach (var cell in r.Cells) line.Add(cell.Value is { } v && double.IsFinite(v) && cell.Text == null ? v : cell.Display());
                        rows.Add(line.ToArray());
                    }
                    foreach (var f in pt.Footnotes) rows.Add([f]);
                    rows.Add([]);
                    break;
                }
                case OutputText ot: rows.Add([ot.Title]); foreach (var l in ot.Text.Split('\n')) rows.Add([l.TrimEnd('\r')]); rows.Add([]); break;
                case ChartItem ch: rows.Add(["Chart: " + ch.Title]); rows.Add([]); break;
            }
        }
        int width = rows.Count == 0 ? 1 : rows.Max(r => r.Length);
        var columns = Enumerable.Range(0, width).Select(ci => (Func<int, object?>)(ri => ci < rows[ri].Length ? rows[ri][ci] : null)).ToList();
        FileUtilities.WriteXlsx(path, null, rows.Count, columns);
    }
}
