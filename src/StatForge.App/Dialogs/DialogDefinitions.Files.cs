using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>File > Export (SAVE TRANSLATE), File > Rename Dataset, Data > Copy Data Properties (APPLY DICTIONARY) and Compare Datasets.</summary>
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
    }
}
