using System.Net;
using System.Text;
using StatForge.Core.Output;

namespace StatForge.App.Output;

/// <summary>File &gt; Export output as a single self-contained HTML file (charts embedded as PNG).</summary>
public static class HtmlExporter
{
    public static string Export(OutputDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(E(doc.Name)).AppendLine("</title><style>");
        sb.AppendLine("body{font-family:Segoe UI,Arial,sans-serif;font-size:13px;margin:24px;color:#000}");
        sb.AppendLine("h2{font-size:16px;margin:22px 0 6px}pre.log{font-family:Consolas,monospace;font-size:12px;color:#333;margin:4px 0 10px}");
        sb.AppendLine("table{border-collapse:collapse;margin:4px 0 2px}caption{font-weight:bold;padding:4px}");
        sb.AppendLine("th,td{padding:2px 8px;border:0}thead th{color:#264078;font-weight:normal;border-bottom:1px solid #a0a0a0;vertical-align:bottom}");
        sb.AppendLine("thead tr:first-child th{border-top:1px solid #a0a0a0}td.n{text-align:right}th.l{text-align:left;background:#f4f6f9;font-weight:normal}");
        sb.AppendLine("tr.g td,tr.g th{border-top:1px solid #a0a0a0}tbody tr:last-child td,tbody tr:last-child th{border-bottom:1px solid #a0a0a0}");
        sb.AppendLine(".fn{font-size:11px}.warn{border:1px solid #c0a000;background:#fff8d0;padding:6px;display:inline-block}.err{color:#b00000}");
        sb.AppendLine("</style></head><body>");
        foreach (var p in doc.Procedures)
        {
            if (!string.IsNullOrWhiteSpace(p.Syntax)) sb.Append("<pre class=\"log\">").Append(E(p.Syntax)).AppendLine("</pre>");
            foreach (var item in p.Items.Where(i => i.Visible))
            {
                switch (item)
                {
                    case OutputTitle t: sb.Append("<h2>").Append(E(t.Title)).AppendLine("</h2>"); break;
                    case OutputText tx:
                        string cls = tx.Kind switch { OutputTextKind.Warning => "warn", OutputTextKind.Error => "err", _ => "" };
                        sb.Append($"<div class=\"{cls}\"><pre>").Append(E(tx.Text)).AppendLine("</pre></div>");
                        break;
                    case PivotTable pt: Table(sb, pt); break;
                    case ChartItem ch:
                        var plot = new ScottPlot.Plot();
                        ChartRenderer.Apply(plot, ch.Spec);
                        var png = plot.GetImageBytes(640, 480, ScottPlot.ImageFormat.Png);
                        sb.Append("<p><img alt=\"").Append(E(ch.Title)).Append("\" src=\"data:image/png;base64,").Append(Convert.ToBase64String(png)).AppendLine("\"></p>");
                        break;
                }
            }
        }
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    private static void Table(StringBuilder sb, PivotTable t)
    {
        int labelCols = Math.Max(t.RowLabelLevels, 1);
        sb.Append("<table><caption>").Append(E(t.Title)).AppendLine("</caption><thead>");
        for (int h = 0; h < t.ColumnHeaders.Count; h++)
        {
            bool last = h == t.ColumnHeaders.Count - 1;
            sb.Append("<tr>");
            for (int c = 0; c < labelCols; c++) sb.Append("<th class=\"l\">").Append(last && c < t.CornerLabels.Count ? E(t.CornerLabels[c]) : "").Append("</th>");
            foreach (var hc in t.ColumnHeaders[h]) sb.Append($"<th colspan=\"{hc.Span}\">").Append(E(hc.Text)).Append("</th>");
            sb.AppendLine("</tr>");
        }
        sb.AppendLine("</thead><tbody>");
        foreach (var r in t.Rows)
        {
            sb.Append(r.GroupStart ? "<tr class=\"g\">" : "<tr>");
            for (int c = 0; c < labelCols; c++) sb.Append("<th class=\"l\">").Append(c < r.Labels.Count ? E(r.Labels[c]) : "").Append("</th>");
            foreach (var cell in r.Cells) sb.Append(cell.Value != null ? "<td class=\"n\">" : "<td>").Append(E(cell.Display())).Append("</td>");
            sb.AppendLine("</tr>");
        }
        sb.AppendLine("</tbody></table>");
        foreach (var f in t.Footnotes) sb.Append("<div class=\"fn\">").Append(E(f)).AppendLine("</div>");
        sb.AppendLine("<br>");
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);
}
