using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>File > Export (SAVE TRANSLATE), File > Rename Dataset, Data > Copy Data Properties (APPLY DICTIONARY), Compare Datasets and Analyze > Tables > Custom Tables.</summary>
    private static IEnumerable<DialogDef> FileUtilityDialogs()
    {
        static string Q(string path) => "'" + path.Trim().Trim('\'', '"').Replace("'", "''") + "'";
        static bool LooksLikeFile(string x) => x.IndexOfAny(['.', '\\', '/', ':']) >= 0;
        DialogDef Export(string cmd, string en, string tr, string type, string ext) => new(cmd, en, tr,
        [
            new VarBox("vars", "Variables to export (none: all)", "Dışa aktarılacak değişkenler (boş: tümü)"),
            new Field("outfile", $"Output file ({ext})", $"Çıktı dosyası ({ext})", "", Required: true, Width: 380),
            new Check("names", "Write variable names to the first row", "Değişken adlarını ilk satıra yaz", true),
            new Check("labels", "Save value labels instead of values", "Değerler yerine değer etiketlerini kaydet"),
        ], v =>
        {
            var lines = new List<string?>
            {
                $"SAVE TRANSLATE OUTFILE={Q(v.S("outfile"))}",
                Sub($"TYPE={type}"),
                Sub("ENCODING='UTF8'"),
                If(v.B("names"), Sub("FIELDNAMES")),
                Sub("CELLS=" + (v.B("labels") ? "LABELS" : "VALUES")),
                Sub("REPLACE"),
            };
            if (v.Vars("vars").Count > 0) lines.Add(Sub($"KEEP={v.VarText("vars")}"));
            return Join([.. lines]);
        });
        yield return Export(Cmd.FileExportCsv, "Export to CSV", "CSV Olarak Dışa Aktar", "CSV", ".csv");
        yield return Export(Cmd.FileExportExcel, "Export to Excel", "Excel Olarak Dışa Aktar", "XLSX", ".xlsx");
        yield return new DialogDef(Cmd.FileExportStata, "Export to Stata", "Stata Olarak Dışa Aktar",
        [
            new VarBox("vars", "Variables to export (none: all)", "Dışa aktarılacak değişkenler (boş: tümü)"),
            new Field("outfile", "Output file (.dta, Stata 14 and later)", "Çıktı dosyası (.dta, Stata 14 ve sonrası)", "", Required: true, Width: 380),
        ], v => Join($"SAVE TRANSLATE OUTFILE={Q(v.S("outfile"))}", Sub("TYPE=STATA"), Sub("REPLACE"), If(v.Vars("vars").Count > 0, Sub($"KEEP={v.VarText("vars")}"))));
        yield return new DialogDef(Cmd.FileExportPortable, "Export to Portable File", "Taşınabilir Dosya Olarak Dışa Aktar",
        [
            new VarBox("vars", "Variables to export (none: all)", "Dışa aktarılacak değişkenler (boş: tümü)"),
            new Field("outfile", "Output file (.por)", "Çıktı dosyası (.por)", "", Required: true, Width: 380),
        ], v => Join($"EXPORT OUTFILE={Q(v.S("outfile"))}", If(v.Vars("vars").Count > 0, Sub($"KEEP={v.VarText("vars")}"))));

        yield return new DialogDef(Cmd.FileRenameDataset, "Rename Dataset", "Veri Kümesini Yeniden Adlandır",
            [new Field("dsname", "Dataset name", "Veri kümesi adı", "DataSet1", Required: true, Width: 200)],
            v => Join($"DATASET NAME {v.S("dsname").Trim()}"))
        {
            Validate = v => System.Text.RegularExpressions.Regex.IsMatch(v.S("dsname").Trim(), @"^[A-Za-z@#$][\w.@#$]*$") ? null
                : Loc.T("Enter a valid dataset name (letters, digits, _ . @ # $; starting with a letter).", "Geçerli bir veri kümesi adı girin (harf, rakam, _ . @ # $; harfle başlamalı)."),
        };

        yield return new DialogDef(Cmd.DataCopyProperties, "Copy Data Properties", "Veri Özelliklerini Kopyala",
        [
            new Field("file", "Source data file (.sav) or open dataset name", "Kaynak veri dosyası (.sav) veya açık veri kümesi adı", "", Required: true, Width: 380),
            new Group("Properties to copy", "Kopyalanacak özellikler",
            [
                new Check("varlabel", "Variable labels", "Değişken etiketleri", true), new Check("vallabels", "Value labels", "Değer etiketleri", true),
                new Check("missing", "Missing values", "Eksik değerler", true), new Check("level", "Measurement level", "Ölçüm düzeyi", true),
                new Check("formats", "Formats", "Biçimler", true), new Check("role", "Role", "Rol"), new Check("attributes", "Custom attributes", "Özel öznitelikler"),
            ]),
        ], v =>
        {
            string src = v.S("file").Trim();
            string from = LooksLikeFile(src) ? Q(src) : src;
            string info = Words(v, ("varlabel", "VARLABEL"), ("vallabels", "VALLABELS=REPLACE"), ("missing", "MISSING"), ("level", "LEVEL"), ("formats", "FORMATS"), ("role", "ROLE"), ("attributes", "ATTRIBUTES=REPLACE"));
            return Join($"APPLY DICTIONARY FROM {from}", If(info != "", Sub($"VARINFO {info}")));
        });

        yield return new DialogDef(Cmd.DataCompareDatasets, "Compare Datasets", "Veri Kümelerini Karşılaştır",
        [
            new Field("file", "Dataset to compare with: data file or open dataset name", "Karşılaştırılacak veri kümesi: veri dosyası veya açık veri kümesi adı", "", Required: true, Width: 380),
            new VarBox("ids", "Case ID variables (none: by case order)", "Vaka kimliği değişkenleri (boş: vaka sırasına göre)"),
            new VarBox("vars", "Variables to compare (none: all)", "Karşılaştırılacak değişkenler (boş: tümü)"),
        ], v =>
        {
            string src = v.S("file").Trim();
            string comp = LooksLikeFile(src) ? Q(src) : src;
            return Join("COMPARE DATASETS",
                Sub($"COMPDATASET={comp}"),
                Sub("VARIABLES=" + (v.Vars("vars").Count > 0 ? v.VarText("vars") : "ALL")),
                If(v.Vars("ids").Count > 0, Sub($"CASEID={v.VarText("ids")}")),
                Sub("OUTPUT VARCASES=YES"));
        });
        // ================= Analyze > Tables > Custom Tables (CTABLES) =================
        yield return new DialogDef(Cmd.AnalyzeCustomTables, "Custom Tables", "Özel Tablolar",
        [
            new VarBox("rows", "Rows", "Satırlar", Min: 1),
            new VarBox("cols", "Columns", "Sütunlar"),
            new VarBox("layers", "Layers", "Katmanlar"),
            new Radio("arrange", "Several row variables", "Birden çok satır değişkeni",
                [new("STACK", "Stack (+)", "Yığ (+)"), new("NEST", "Nest (>)", "İç içe (>)")], "STACK"),
            new Group("Summary statistics for categorical variables", "Kategorik değişkenler için özet istatistikler",
            [
                new Check("count", "Count", "Sayı", true), new Check("colpct", "Column N %", "Sütun N %"), new Check("rowpct", "Row N %", "Satır N %"),
                new Check("tablepct", "Table N %", "Tablo N %"),
            ]),
            new Group("Summary statistics for scale variables", "Ölçek değişkenleri için özet istatistikler",
            [
                new Check("mean", "Mean", "Ortalama", true), new Check("median", "Median", "Medyan"), new Check("sd", "Standard deviation", "Standart sapma"),
                new Check("minmax", "Minimum and maximum", "En küçük ve en büyük"), new Check("validn", "Valid N", "Geçerli N"), new Check("sum", "Sum", "Toplam"),
            ]),
            new Sub("Categories and Totals...", "Kategoriler ve Toplamlar...",
            [
                new Check("totals", "Show totals", "Toplamları göster", true),
                new Radio("order", "Sort categories", "Kategorileri sırala", [new("A", "Ascending", "Artan"), new("D", "Descending", "Azalan")], "A"),
                new Radio("key", "Sort by", "Sıralama ölçütü", [new("VALUE", "Value", "Değer"), new("LABEL", "Label", "Etiket")], "VALUE"),
                new Check("empty", "Show empty categories", "Boş kategorileri göster", true),
            ]),
            new Sub("Titles...", "Başlıklar...", [new Field("title", "Title", "Başlık", "", Width: 380), new Field("caption", "Caption", "Alt yazı", "", Width: 380)]),
        ], v =>
        {
            var rows = v.Vars("rows");
            var ds = v.Dataset;
            bool IsScale(string name) => ds.Find(name) is { } x && !x.IsString && x.Measure == StatForge.Core.Data.MeasureLevel.Scale;
            string catSum = string.Join(", ", new[] { ("count", "COUNT F40.0"), ("colpct", "COLPCT.COUNT PCT40.1"), ("rowpct", "ROWPCT.COUNT PCT40.1"), ("tablepct", "TABLEPCT.COUNT PCT40.1") }
                .Where(x => v.B(x.Item1)).Select(x => x.Item2));
            string scaleSum = string.Join(", ", new[] { ("mean", "MEAN"), ("median", "MEDIAN"), ("sd", "STDDEV"), ("minmax", "MINIMUM, MAXIMUM"), ("validn", "VALIDN F40.0"), ("sum", "SUM") }
                .Where(x => v.B(x.Item1)).Select(x => x.Item2));
            if (catSum == "") catSum = "COUNT F40.0";
            if (scaleSum == "") scaleSum = "MEAN";
            string Term(string name, bool innermost) => IsScale(name) ? $"{name} [S][{scaleSum}]" : innermost && !rows.Any(IsScale) ? $"{name} [C][{catSum}]" : $"{name} [C]";
            string rowExpr = v.S("arrange") == "NEST"
                ? string.Join(" > ", rows.Select((r, i) => Term(r, i == rows.Count - 1)))
                : string.Join(" + ", rows.Select(r => Term(r, true)));
            var cols = v.Vars("cols").Where(cn => !IsScale(cn)).ToList();
            var layers = v.Vars("layers").Where(ln => !IsScale(ln)).ToList();
            string expr = rowExpr + (cols.Count > 0 || layers.Count > 0 ? " BY " + string.Join(" + ", cols.Select(cn => $"{cn} [C]")) : "")
                + (layers.Count > 0 ? " BY " + string.Join(" + ", layers.Select(ln => $"{ln} [C]")) : "");
            var catVars = rows.Concat(cols).Concat(layers).Where(n => !IsScale(n)).Distinct().ToList();
            string titles = (v.S("title").Trim() != "" ? $" TITLE={Quote(v.S("title").Trim())}" : "") + (v.S("caption").Trim() != "" ? $" CAPTION={Quote(v.S("caption").Trim())}" : "");
            return Join("CTABLES",
                Sub("VLABELS VARIABLES=" + string.Join(" ", rows.Concat(cols).Concat(layers).Distinct()) + " DISPLAY=DEFAULT"),
                Sub($"TABLE {expr}"),
                If(catVars.Count > 0, Sub($"CATEGORIES VARIABLES={string.Join(" ", catVars)} ORDER={v.S("order")} KEY={v.S("key")} EMPTY={(v.B("empty") ? "INCLUDE" : "EXCLUDE")} TOTAL={(v.B("totals") ? "YES" : "NO")} POSITION=AFTER")),
                If(titles != "", Sub("TITLES" + titles)));
        })
        {
            Validate = v => v.Vars("rows").Count(n => v.Dataset.Find(n) is { } x && !x.IsString && x.Measure == StatForge.Core.Data.MeasureLevel.Scale) > 1 && v.S("arrange") == "NEST"
                ? Loc.T("Only the innermost nested row variable can be a scale variable.", "İç içe satırlarda yalnızca en içteki değişken ölçek olabilir.") : null,
        };

    }
}
