using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>OUTPUT NEW / NAME / ACTIVATE / CLOSE / DISPLAY / EXPORT / SAVE, FILE HANDLE and INSERT HIDDEN.</summary>
public class OutputCommandsTests : StatsTestBase
{
    private static (Session S, OutputDocument Doc) NewSession()
    {
        var doc = new OutputDocument();
        return (new Session(new DataEditor(Sample()), doc), doc);
    }

    private static string Temp(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "sf_output_tests");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    private static List<string> Errors(OutputDocument doc) =>
        doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind == OutputTextKind.Error).Select(t => t.Text).ToList();

    [Fact]
    public void Documents_can_be_created_switched_and_closed()
    {
        var (s, doc) = NewSession();
        int resets = 0;
        doc.Reset += (_, _) => resets++;
        s.Run("OUTPUT NAME first.\nDESCRIPTIVES VARIABLES=s1.\nOUTPUT NEW NAME=second.\nFREQUENCIES VARIABLES=g3.");
        Assert.Empty(Errors(doc));
        Assert.Equal("second", doc.Name);
        Assert.DoesNotContain(doc.Procedures, p => p.Name == "Descriptives");
        Assert.Contains(doc.Procedures, p => p.Name == "Frequencies");
        Assert.Contains(s.NamedOutputs["first"].Procedures, p => p.Name == "Descriptives");

        s.Run("OUTPUT ACTIVATE first.");
        Assert.Equal("first", doc.Name);
        Assert.Contains(doc.Procedures, p => p.Name == "Descriptives");
        Assert.True(s.NamedOutputs.ContainsKey("second"));
        Assert.True(resets >= 3);

        s.Run("OUTPUT DISPLAY.");
        var t = doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().Last(x => x.Title == "Output Documents");
        Assert.Equal(2, t.Rows.Count);

        s.Run("OUTPUT CLOSE second.");
        Assert.False(s.NamedOutputs.ContainsKey("second"));
        s.Run("OUTPUT CLOSE *.");
        Assert.NotEqual("first", doc.Name);
        s.Run("OUTPUT ACTIVATE nosuch.");
        Assert.Contains(Errors(doc), e => e.Contains("no open document named nosuch"));
    }

    [Fact]
    public void Export_writes_text_html_and_xlsx()
    {
        var (s, doc) = NewSession();
        string txt = Temp("out.txt"), htm = Temp("out.htm"), xlsx = Temp("out.xlsx"), spv = Temp("saved.spv");
        foreach (var f in new[] { txt, htm, xlsx, Path.ChangeExtension(spv, ".html") }) if (File.Exists(f)) File.Delete(f);
        s.Run($"DESCRIPTIVES VARIABLES=s1 s2.\nOUTPUT EXPORT /CONTENTS EXPORT=ALL /TEXT DOCUMENTFILE='{txt}' /HTML DOCUMENTFILE='{htm}' /XLSX DOCUMENTFILE='{xlsx}'.\nOUTPUT SAVE OUTFILE='{spv}'.");
        Assert.Empty(Errors(doc));
        Assert.Contains("Descriptive Statistics", File.ReadAllText(txt));
        Assert.Contains("<table", File.ReadAllText(htm));
        Assert.True(new FileInfo(xlsx).Length > 0);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(xlsx)) Assert.Contains(zip.Entries, e => e.FullName.Contains("sheet1"));
        Assert.True(File.Exists(Path.ChangeExtension(spv, ".html")));
    }

    [Fact]
    public void File_handle_and_insert_hidden()
    {
        var (s, doc) = NewSession();
        string sps = Temp("inc.sps");
        File.WriteAllText(sps, "COMPUTE z = s1 * 2.\nEXECUTE.\n");
        string dir = Path.GetDirectoryName(sps)!;
        s.Run($"FILE HANDLE here /NAME='{dir}'.\nINSERT HIDDEN SOURCE='here/inc.sps'.\nFILE HANDLE script /NAME='{sps}'.\nINSERT EXEC FILE='script'.");
        Assert.Empty(Errors(doc));
        Assert.NotNull(s.Dataset.Find("z"));
        Assert.Equal(sps, s.ResolvePath("script"));
        Assert.Equal(Path.Combine(dir, "a.sav"), s.ResolvePath("here/a.sav"));
    }
}
