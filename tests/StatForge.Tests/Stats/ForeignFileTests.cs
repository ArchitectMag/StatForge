using StatForge.App.Syntax;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.IO.Foreign;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>GET STATA / GET SAS / GET TRANSLATE / IMPORT / EXPORT / SAVE CODEPAGE, against files written by pyreadstat.</summary>
public class ForeignFileTests : StatsTestBase
{
    private static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "TestData", "foreign");

    private static (Session S, OutputDocument Doc) NewSession()
    {
        ForeignFileCommands.RegisterAll();
        Session.FileSaver = (ds, path) => StatForge.IO.Sav.SavWriter.Write(ds, path, compress: true);
        var doc = new OutputDocument();
        var s = new Session(new DataEditor(Sample()), doc);
        return (s, doc);
    }

    private static List<string> Errors(OutputDocument doc) =>
        doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind == OutputTextKind.Error).Select(t => t.Text).ToList();

    private static double Num(Dataset ds, string v, int r) => ds.GetNumeric(ds.Find(v)!)[r];
    private static string Str(Dataset ds, string v, int r) => ds.GetString(ds.Find(v)!)[r].TrimEnd();

    private static void CheckSample(Dataset ds, bool upper = false, bool accents = true, bool dates = true)
    {
        string N(string n) => upper ? n.ToUpperInvariant() : n;
        Assert.Equal(5, ds.CaseCount);
        Assert.Equal(new[] { 1.0, 2, 3, 4, 5 }, Enumerable.Range(0, 5).Select(r => Num(ds, N("id"), r)));
        Assert.Equal(1.5, Num(ds, N("score"), 0));
        Assert.True(double.IsNaN(Num(ds, N("score"), 1)));
        Assert.Equal(3.25, Num(ds, N("score"), 2));
        Assert.Equal(-4, Num(ds, N("score"), 3));
        Assert.Equal(1e6, Num(ds, N("score"), 4));
        Assert.Equal("Bob", Str(ds, N("name"), 1));
        Assert.Equal("", Str(ds, N("name"), 2));
        Assert.Equal(accents ? "Çiğdem" : "Cigdem", Str(ds, N("name"), 3));
        if (dates)
        {
            var day = ds.Find("day")!;
            Assert.Equal(VariableType.Date, day.Type);
            Assert.Equal(new DateTime(2021, 6, 15), SpssDate.FromSeconds(Num(ds, "day", 1)));
            Assert.True(double.IsNaN(Num(ds, "day", 3)));
        }
    }

    [Fact]
    public void Get_stata_reads_formats_118_and_115()
    {
        foreach (var file in new[] { "sample.dta", "sample_v12.dta" })
        {
            var (s, doc) = NewSession();
            s.Run($"GET STATA FILE='{Path.Combine(Dir, file)}'.");
            Assert.Empty(Errors(doc));
            CheckSample(s.Dataset);
            var grp = s.Dataset.Find("grp")!;
            Assert.Equal("Treatment", grp.ValueLabels.Get(2));
            Assert.Equal("Test score", s.Dataset.Find("score")!.Label);
        }
    }

    [Fact]
    public void Get_sas_reads_xport_and_import_reads_portable()
    {
        var (s, doc) = NewSession();
        s.Run($"GET SAS DATA='{Path.Combine(Dir, "sample.xpt")}'.");
        Assert.Empty(Errors(doc));
        CheckSample(s.Dataset, upper: true, accents: false, dates: false);
        Assert.Equal("Test score", s.Dataset.Find("SCORE")!.Label);

        s.Run($"IMPORT FILE='{Path.Combine(Dir, "sample.por")}' /RENAME=(ID=caseid) /DROP=GRP.");
        Assert.Empty(Errors(doc));
        Assert.NotNull(s.Dataset.Find("caseid"));
        Assert.Null(s.Dataset.Find("GRP"));
        Assert.Equal(3.25, Num(s.Dataset, "SCORE", 2));
        Assert.Equal(1e6, Num(s.Dataset, "SCORE", 4));
    }

    [Fact]
    public void Get_translate_reads_dbf()
    {
        var (s, doc) = NewSession();
        s.Run($"GET TRANSLATE FILE='{Path.Combine(Dir, "sample.dbf")}' /TYPE=DBF.");
        Assert.Empty(Errors(doc));
        var ds = s.Dataset;
        Assert.Equal(3, ds.CaseCount); // the deleted record is skipped
        Assert.Equal(12.5, Num(ds, "PRICE", 0));
        Assert.True(double.IsNaN(Num(ds, "PRICE", 1)));
        Assert.Equal("Del", Str(ds, "NAME", 2));
        Assert.Equal(new DateTime(1999, 12, 31), SpssDate.FromSeconds(Num(ds, "BORN", 1)));
        Assert.Equal(0, Num(ds, "OK", 1));
        Assert.True(double.IsNaN(Num(ds, "OK", 2)));
    }

    [Fact]
    public void Export_and_save_translate_stata_round_trip()
    {
        var (s, doc) = NewSession();
        string tmp = Path.Combine(Path.GetTempPath(), "sf_foreign_tests");
        Directory.CreateDirectory(tmp);
        string por = Path.Combine(tmp, "rt.por"), dta = Path.Combine(tmp, "rt.dta"), sav = Path.Combine(tmp, "rt.sav");
        s.Run($"GET STATA FILE='{Path.Combine(Dir, "sample.dta")}'.\nEXPORT OUTFILE='{por}'.\nSAVE TRANSLATE OUTFILE='{dta}' /TYPE=STATA /REPLACE.\nSAVE CODEPAGE OUTFILE='{sav}' /ENCODING='UTF8'.");
        Assert.Empty(Errors(doc));

        var back = StataFile.Read(dta);
        CheckSample(back);
        Assert.Equal("Treatment", back.Find("grp")!.ValueLabels.Get(2));

        var p = PortableFile.Read(por);
        CheckSample(p, upper: true, accents: false, dates: false);
        Assert.Equal(new DateTime(2021, 6, 15), SpssDate.FromSeconds(Num(p, "DAY", 1)));
        Assert.Equal("Control", p.Find("GRP")!.ValueLabels.Get(1));
        Assert.Equal("Test score", p.Find("SCORE")!.Label);

        CheckSample(StatForge.IO.Sav.SavReader.Read(sav));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.5)]
    [InlineData(-3.25)]
    [InlineData(1e6)]
    [InlineData(0.001)]
    [InlineData(123456.789)]
    [InlineData(1e-12)]
    [InlineData(6.02e23)]
    [InlineData(1.0 / 3)]
    public void Portable_numbers_round_trip(double v)
    {
        string text = PortableFile.Base30(v);
        var ds = new Dataset();
        ds.InsertCases(0, 1);
        ds.InsertVariable(0, new Variable("x"), new NumericColumn([v]));
        string path = Path.Combine(Path.GetTempPath(), $"sf_por_{Guid.NewGuid():N}.por");
        PortableFile.Write(ds, path);
        var rd = PortableFile.Read(path);
        double back = rd.GetNumeric(rd.Variables[0])[0];
        File.Delete(path);
        Assert.True(Math.Abs(back - v) <= Math.Abs(v) * 1e-14, $"{v} → {text} → {back}");
    }
}
