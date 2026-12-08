using StatForge.Core.Data;
using StatForge.Core.Output;

namespace StatForge.Tests.Stats;

/// <summary>DATASET commands, SAVE TRANSLATE, PRINT / WRITE, APPLY DICTIONARY, COMPARE DATASETS and UPDATE.</summary>
public class FileUtilitiesTests : StatsTestBase
{
    private static Dataset Small()
    {
        var ds = new Dataset();
        ds.AddVariable("id"); ds.AddVariable("x");
        ds.AddVariable("name", VariableType.String);
        ds.Find("id")!.Decimals = 0;
        ds.AddCase(1.0, 10.5, "ann"); ds.AddCase(2.0, double.NaN, "bob"); ds.AddCase(3.0, 7.25, "c,d");
        return ds;
    }

    private static string Temp(string ext) => Path.Combine(Path.GetTempPath(), "sf_" + Guid.NewGuid().ToString("N") + ext);

    [Fact]
    public void Dataset_copy_activate_display()
    {
        var ds = Small();
        var doc = new OutputDocument();
        var s = new StatForge.Stats.Session(new DataEditor(ds), doc);
        s.Run("DATASET NAME main.\nDATASET COPY backup.\nCOMPUTE x = 99.\nDATASET ACTIVATE backup.\nDATASET DISPLAY.");
        Assert.Equal("backup", s.Dataset.Name);
        Assert.Equal(10.5, s.Dataset.GetNumeric(s.Dataset.Find("x")!)[0]);
        Assert.True(s.NamedDatasets.ContainsKey("main"));
        Assert.Equal(99, s.NamedDatasets["main"].GetNumeric(s.NamedDatasets["main"].Find("x")!)[0]);
        var t = doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().Single(x => x.Title == "Datasets");
        Assert.Equal(2, t.Rows.Count);
        s.Run("DATASET CLOSE main.");
        Assert.Empty(s.NamedDatasets);
    }

    [Fact]
    public void Save_translate_csv_and_xlsx()
    {
        string csv = Temp(".csv"), xlsx = Temp(".xlsx");
        try
        {
            Run($"SAVE TRANSLATE /OUTFILE='{csv}' /TYPE=CSV /FIELDNAMES /REPLACE.\nSAVE TRANSLATE /OUTFILE='{xlsx}' /TYPE=XLSX /FIELDNAMES /KEEP=x name.", Small());
            var lines = File.ReadAllLines(csv);
            Assert.Equal("id,x,name", lines[0]);
            Assert.Equal("1,10.50,ann", lines[1]);
            Assert.Equal("2,,bob", lines[2]);
            Assert.Equal("3,7.25,\"c,d\"", lines[3]);
            var back = StatForge.IO.ExcelImporter.Import(xlsx);
            Assert.Equal(["x", "name"], back.Variables.Select(v => v.Name));
            Assert.Equal(7.25, back.GetNumeric(back.Find("x")!)[2]);
            Assert.Equal("c,d", back.GetString(back.Find("name")!)[2].TrimEnd());
            var ex = Assert.ThrowsAny<Exception>(() => Run($"SAVE TRANSLATE /OUTFILE='{csv}' /TYPE=CSV.", Small()));
            Assert.Contains("REPLACE", ex.Message);
        }
        finally { File.Delete(csv); File.Delete(xlsx); }
    }

    [Fact]
    public void Print_and_write()
    {
        string f = Temp(".txt");
        try
        {
            var doc = Run($"PRINT / id 'is' name.\nWRITE OUTFILE='{f}' / id (F2) x.", Small());
            var txt = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().First(t => t.Title == "Print").Text;
            Assert.Equal("1 is ann\n2 is bob\n3 is c,d", txt);
            Assert.Equal(["1 10.50", "2 .", "3 7.25"], File.ReadAllLines(f));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Apply_dictionary_compare_and_update()
    {
        var ds = Small();
        var doc = new OutputDocument();
        var s = new StatForge.Stats.Session(new DataEditor(ds), doc);
        var src = Small();
        src.Find("x")!.Label = "Score";
        src.Find("x")!.ValueLabels.Set(10.5, "high");
        src.Name = "src";
        s.NamedDatasets["src"] = src;
        s.Run("APPLY DICTIONARY FROM src.");
        Assert.Equal("Score", ds.Find("x")!.Label);
        Assert.Equal("high", ds.Find("x")!.ValueLabels.Get(10.5));

        // Transaction: changes x of id 2, adds id 4; missing values do not overwrite.
        var tr = new Dataset { Name = "tr" };
        tr.AddVariable("id"); tr.AddVariable("x"); tr.AddVariable("z");
        tr.AddCase(2.0, 5.0, 1.0); tr.AddCase(3.0, double.NaN, 2.0); tr.AddCase(4.0, 8.0, 3.0);
        s.NamedDatasets["tr"] = tr;
        s.Run("DATASET COPY before.\nUPDATE FILE=* /FILE=tr /BY id.\nCOMPARE DATASETS /COMPDATASET=before /CASEID=id.");
        Assert.Equal(4, s.Dataset.CaseCount);
        var x = s.Dataset.GetNumeric(s.Dataset.Find("x")!);
        Assert.Equal([10.5, 5.0, 7.25, 8.0], Enumerable.Range(0, 4).Select(i => x[i]));
        Assert.Equal(3.0, s.Dataset.GetNumeric(s.Dataset.Find("z")!)[3]);
        var sum = doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().Single(t => t.Title == "Comparison Summary");
        Assert.Equal(1, Value(sum, "Cases with mismatches", "Value"));
        Assert.Equal(1, Value(sum, "Unmatched cases", "Value"));
        var errors = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind == OutputTextKind.Error).Select(t => t.Text);
        Assert.Empty(errors);
    }
}
