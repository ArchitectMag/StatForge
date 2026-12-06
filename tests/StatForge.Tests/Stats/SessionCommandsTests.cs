using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>DATA LIST / BEGIN DATA, SET / SHOW / PRESERVE / RESTORE, INSERT, attributes, RMV, SHIFT VALUES, MRSETS.</summary>
public class SessionCommandsTests : StatsTestBase
{
    private static (Session S, OutputDocument Doc) RunOn(string syntax, Dataset? ds = null)
    {
        var doc = new OutputDocument();
        var s = new Session(new DataEditor(ds ?? new Dataset()), doc);
        s.Run(syntax);
        var errors = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind == OutputTextKind.Error).Select(t => t.Text).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return (s, doc);
    }

    private static double[] Col(Session s, string name) => s.Dataset.GetNumeric(s.Dataset[name]).Values.ToArray();

    private static void Seq(double[] expected, double[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
            if (double.IsNaN(expected[i])) Assert.True(double.IsNaN(actual[i]), $"[{i}] expected sysmis, got {actual[i]}");
            else Assert.True(System.Math.Abs(expected[i] - actual[i]) < 1e-9, $"[{i}] expected {expected[i]}, got {actual[i]}");
    }

    [Fact]
    public void DataList_free_with_inline_data()
    {
        var (s, _) = RunOn("""
            DATA LIST FREE / id (F3) name (A8) score.
            BEGIN DATA
            1 'Ann Lee' 12.5 2 Bob
            7
            3 Cem .
            END DATA.
            COMPUTE twice = score * 2.
            """);
        Assert.Equal(3, s.Dataset.CaseCount);
        Seq([1, 2, 3], Col(s, "id"));
        Assert.Equal(["Ann Lee", "Bob", "Cem"], s.Dataset.GetString(s.Dataset["name"]).Values.Select(v => v.TrimEnd()));
        Seq([12.5, 7, double.NaN], Col(s, "score"));
        Seq([25, 14, double.NaN], Col(s, "twice"));
        Assert.Equal(0, s.Dataset["id"].Decimals);
        Assert.True(s.Dataset["name"].IsString);
    }

    [Fact]
    public void DataList_list_one_case_per_line_with_commas()
    {
        var (s, _) = RunOn("""
            DATA LIST LIST / a b c.
            BEGIN DATA.
            1,2,3
            4,,6
            END DATA.
            """);
        Seq([1, 4], Col(s, "a"));
        Seq([2, double.NaN], Col(s, "b"));
        Seq([3, 6], Col(s, "c"));
    }

    [Fact]
    public void DataList_fixed_columns_implied_decimals_and_to()
    {
        var (s, _) = RunOn("""
            DATA LIST FIXED / id 1-3 sex 5 (A) q1 TO q3 7-9 amount 11-15 (2).
            BEGIN DATA
            001 F 123 12345
            002 M 4 5  9.5
            END DATA.
            """);
        Seq([1, 2], Col(s, "id"));
        Assert.Equal(["F", "M"], s.Dataset.GetString(s.Dataset["sex"]).Values.Select(v => v.TrimEnd()));
        Seq([1, 4], Col(s, "q1"));
        Seq([2, double.NaN], Col(s, "q2"));
        Seq([3, 5], Col(s, "q3"));
        Seq([123.45, 9.5], Col(s, "amount"));
    }

    [Fact]
    public void Set_seed_makes_sampling_repeatable()
    {
        string syntax = "SET SEED=20261206.\nCOMPUTE u = RV.UNIFORM(0, 1).";
        var (a, _) = RunOn(syntax, Sample());
        var (b, _) = RunOn(syntax, Sample());
        Seq(Col(a, "u"), Col(b, "u"));
    }

    [Fact]
    public void Show_preserve_restore()
    {
        var (s, doc) = RunOn("SET MXLOOPS=5 TNUMBERS=VALUES.\nPRESERVE.\nSET MXLOOPS=99.\nSHOW MXLOOPS.\nRESTORE.\nSHOW MXLOOPS TNUMBERS.");
        var first = Table(doc, "System Settings");
        var last = Table(doc, "System Settings", last: true);
        Assert.Equal("99", first.Rows[0].Cells[0].Text);
        Assert.Equal("5", last.Rows[0].Cells[0].Text);
        Assert.Equal("VALUES", last.Rows[1].Cells[0].Text);
        Assert.Equal(5, s.MaxLoops);
    }

    [Fact]
    public void Mxloops_limits_loops_without_index()
    {
        var ds = new Dataset();
        ds.AddVariable("x");
        ds.AddCase(0.0);
        var (s, _) = RunOn("SET MXLOOPS=7.\nLOOP.\nCOMPUTE x = x + 1.\nEND LOOP.\nEXECUTE.", ds);
        Seq([7], Col(s, "x"));
    }

    [Fact]
    public void Insert_runs_another_syntax_file()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"statforge_insert_{Environment.ProcessId}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "inner.sps"), "COMPUTE y = x * 10.\nEXECUTE.\n");
        var ds = new Dataset();
        ds.AddVariable("x");
        ds.AddCase(1.0);
        ds.AddCase(2.0);
        var (s, _) = RunOn($"CD '{dir}'.\nINSERT FILE='inner.sps'.\nCOMPUTE z = y + 1.", ds);
        Seq([10, 20], Col(s, "y"));
        Seq([11, 21], Col(s, "z"));
    }

    [Fact]
    public void Attributes_documents_and_file_label()
    {
        var (s, doc) = RunOn("""
            FILE LABEL Survey 2026.
            DOCUMENT First note.
            ADD DOCUMENT 'Line one' 'Line two'.
            DATAFILE ATTRIBUTE ATTRIBUTE=Source('Field study') Wave(2).
            VARIABLE ATTRIBUTE VARIABLES=s1 s2 ATTRIBUTE=Unit('cm') /VARIABLES=s1 DELETE=Unit.
            VARIABLE ALIGNMENT s1 (CENTER).
            VARIABLE WIDTH s2 (12).
            DISPLAY DOCUMENTS.
            DISPLAY ATTRIBUTES.
            """, Sample());
        var ds = s.Dataset;
        Assert.Equal("Survey 2026", ds.FileLabel);
        Assert.Equal(2, ds.Documents.Count);
        Assert.StartsWith("Line one\nLine two", ds.Documents[1]);
        Assert.Equal("Field study", ds.Attributes["Source"]);
        Assert.Equal("2", ds.Attributes["Wave"]);
        Assert.False(ds["s1"].Attributes.ContainsKey("Unit"));
        Assert.Equal("cm", ds["s2"].Attributes["Unit"]);
        Assert.Equal(Alignment.Center, ds["s1"].Align);
        Assert.Equal(12, ds["s2"].Columns);
        Assert.Equal(2, Table(doc, "Document").Rows.Count);
        Assert.Single(Table(doc, "Variable Attributes").Rows);
        s.Editor.Undo.Undo();
        Assert.Equal(8, ds["s2"].Columns);
    }

    [Fact]
    public void Rmv_functions()
    {
        var ds = new Dataset();
        ds.AddVariable("x");
        foreach (var v in new[] { 1.0, double.NaN, 5, 7, double.NaN, double.NaN, 13, 2 }) ds.AddCase(v);
        var (s, doc) = RunOn("RMV /m=SMEAN(x) /l=LINT(x) /md=MEDIAN(x,1) /mn=MEAN(x,1) /t=TREND(x).", ds);
        double mean = (1 + 5 + 7 + 13 + 2) / 5.0;
        Seq([1, mean, 5, 7, mean, mean, 13, 2], Col(s, "m"));
        Seq([1, 3, 5, 7, 9, 11, 13, 2], Col(s, "l"));
        Seq([1, 3, 5, 7, 10, 10, 13, 2], Col(s, "mn"));
        Seq([1, 3, 5, 7, 10, 10, 13, 2], Col(s, "md"));
        // Trend: least-squares line of x on case number 1..8 over the valid points.
        double[] t = [1, 3, 4, 7, 8], y = [1, 5, 7, 13, 2];
        double tm = t.Average(), ym = y.Average();
        double b = t.Zip(y, (a, c) => (a - tm) * (c - ym)).Sum() / t.Sum(a => (a - tm) * (a - tm));
        double a0 = ym - b * tm;
        Seq([1, a0 + 2 * b, 5, 7, a0 + 5 * b, a0 + 6 * b, 13, 2], Col(s, "t"));
        var res = Table(doc, "Result Variables");
        Assert.Equal(3, res.Rows[0].Cells[0].Value);
    }

    [Fact]
    public void Shift_values_lag_and_lead_within_split_groups()
    {
        var ds = new Dataset();
        ds.AddVariable("g");
        ds.AddVariable("x");
        foreach (var (g, x) in new[] { (1.0, 10.0), (1, 20), (1, 30), (2, 40), (2, 50) }) ds.AddCase(g, x);
        var (s, _) = RunOn("SHIFT VALUES VARIABLE=x RESULT=lag1 LAG=1 /VARIABLE=x RESULT=lead1 LEAD=1.\nSPLIT FILE BY g.\nSHIFT VALUES VARIABLE=x RESULT=glag LAG=1.", ds);
        Seq([double.NaN, 10, 20, 30, 40], Col(s, "lag1"));
        Seq([20, 30, 40, 50, double.NaN], Col(s, "lead1"));
        Seq([double.NaN, 10, 20, double.NaN, 40], Col(s, "glag"));
    }

    [Fact]
    public void Mrsets_define_and_display()
    {
        var (s, doc) = RunOn("MRSETS /MDGROUP NAME=$likes LABEL='Likes' VARIABLES=s1 s2 VALUE=1 /MCGROUP NAME=$cats VARIABLES=g3 cat /DISPLAY NAME=ALL.", Sample());
        Assert.Equal(2, s.MultipleResponseSets.Count);
        Assert.True(s.MultipleResponseSets["$likes"].IsDichotomy);
        Assert.Equal("1", s.MultipleResponseSets["$likes"].CountedValue);
        Assert.Equal(2, Table(doc, "Multiple Response Sets").Rows.Count);
    }

    [Fact]
    public void Echo_and_clear_transformations_produce_text()
    {
        var (_, doc) = RunOn("ECHO 'Hello there'.\nCLEAR TRANSFORMATIONS.\nFINISH.");
        var texts = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Select(t => t.Text).ToList();
        Assert.Contains("Hello there", texts);
    }
}
