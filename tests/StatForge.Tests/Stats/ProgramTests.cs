using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>DEFINE macros, INPUT PROGRAM (END CASE, END FILE, LEAVE, REREAD, REPEATING DATA) and FILE TYPE.</summary>
public class ProgramTests : StatsTestBase
{
    private static (Session S, OutputDocument Doc) NewSession()
    {
        var doc = new OutputDocument();
        return (new Session(new DataEditor(Sample()), doc), doc);
    }

    private static List<string> Errors(OutputDocument doc) =>
        doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind is OutputTextKind.Error).Select(t => t.Text).ToList();

    private static double[] Nums(Session s, string v) => Enumerable.Range(0, s.Dataset.CaseCount).Select(r => s.Dataset.GetNumeric(s.Dataset.Find(v)!)[r]).ToArray();

    private static double[] Run(string syntax, string v)
    {
        var (s, doc) = NewSession();
        s.Run(syntax);
        Assert.Empty(Errors(doc));
        return Nums(s, v);
    }

    [Fact]
    public void Macro_with_cmdend_argument_runs_its_commands()
    {
        var (s, doc) = NewSession();
        s.Run("""
            DEFINE !desc (vars = !CMDEND)
            DESCRIPTIVES VARIABLES = !vars.
            FREQUENCIES VARIABLES = !vars /FORMAT=NOTABLE /STATISTICS=MEAN.
            !ENDDEFINE.
            !desc vars = s1 s2.
            """);
        Assert.Empty(Errors(doc));
        var t = doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().First(x => x.Title == "Descriptive Statistics");
        Assert.Contains(t.Rows, r => r.Labels[0] == "s1");
        Assert.Contains(t.Rows, r => r.Labels[0] == "s2");
        Assert.Contains(doc.Procedures, p => p.Name == "Frequencies");
    }

    [Fact]
    public void Macro_loops_conditions_and_functions()
    {
        var (s, doc) = NewSession();
        s.Run("""
            DEFINE !mk (!POSITIONAL !TOKENS(1) / kind = !DEFAULT(sq) !TOKENS(1))
            !DO !i = 1 !TO !1
            !IF (!kind !EQ sq) !THEN
            COMPUTE !CONCAT(v, !i) = !i * !i.
            !ELSE
            COMPUTE !CONCAT(v, !i) = !i.
            !IFEND
            !DOEND
            !ENDDEFINE.
            !mk 3.
            !mk 2 kind = id.
            DEFINE !vl () s1 s2 !ENDDEFINE.
            DEFINE !names (!POSITIONAL !ENCLOSE('(', ')'))
            !LET !first = !HEAD(!1)
            !DO !n !IN (!TAIL(!1))
            COMPUTE !CONCAT(!first, _, !n) = !LENGTH(!n).
            !DOEND
            !ENDDEFINE.
            !names (w ab cde).
            DESCRIPTIVES VARIABLES=!vl.
            """);
        Assert.Empty(Errors(doc));
        // !mk 2 kind=id overwrote v1 and v2 with their index; v3 keeps 9.
        Assert.Equal(1, Nums(s, "v1")[0]);
        Assert.Equal(2, Nums(s, "v2")[0]);
        Assert.Equal(9, Nums(s, "v3")[0]);
        Assert.Equal(2, Nums(s, "w_ab")[0]);
        Assert.Equal(3, Nums(s, "w_cde")[0]);
        Assert.Contains(doc.Procedures, p => p.Name == "Descriptives");
    }

    [Fact]
    public void Undefined_macro_end_is_reported()
    {
        var (s, doc) = NewSession();
        s.Run("DEFINE !m ()\nFREQUENCIES g3.\n");
        Assert.Contains(Errors(doc), e => e.Contains("!ENDDEFINE"));
    }

    [Fact]
    public void Input_program_generates_cases()
    {
        var x = Run("""
            INPUT PROGRAM.
            LOOP #i = 1 TO 5.
            COMPUTE x = #i * 2.
            END CASE.
            END LOOP.
            END FILE.
            END INPUT PROGRAM.
            """, "x");
        Assert.Equal(new double[] { 2, 4, 6, 8, 10 }, x);
    }

    [Fact]
    public void Input_program_reads_mixed_records_with_reread()
    {
        var (s, doc) = NewSession();
        s.Run("""
            INPUT PROGRAM.
            DATA LIST FIXED END=#eof /type 1 (A).
            DO IF #eof.
            END FILE.
            END IF.
            DO IF type = 'A'.
            REREAD.
            DATA LIST FIXED /type 1 (A) x 3-4.
            ELSE.
            REREAD.
            DATA LIST FIXED /type 1 (A) y 3-5.
            END IF.
            END INPUT PROGRAM.
            BEGIN DATA
            A 12
            B 345
            A 7
            END DATA.
            """);
        Assert.Empty(Errors(doc));
        Assert.Equal(3, s.Dataset.CaseCount);
        Assert.Null(s.Dataset.Find("#eof"));
        var x = Nums(s, "x");
        var y = Nums(s, "y");
        Assert.Equal(12, x[0]); Assert.True(double.IsNaN(x[1])); Assert.Equal(7, x[2]);
        Assert.True(double.IsNaN(y[0])); Assert.Equal(345, y[1]);
    }

    [Fact]
    public void Repeating_data_makes_a_case_per_occurrence()
    {
        var (s, doc) = NewSession();
        s.Run("""
            INPUT PROGRAM.
            DATA LIST FIXED /id 1-2 n 4.
            REPEATING DATA STARTS=6 /OCCURS=n /LENGTH=3 /DATA=v 1-2.
            END INPUT PROGRAM.
            BEGIN DATA
            01 3 10 20 30
            02 1 99
            END DATA.
            """);
        Assert.Empty(Errors(doc));
        Assert.Equal(new double[] { 1, 1, 1, 2 }, Nums(s, "id"));
        Assert.Equal(new double[] { 10, 20, 30, 99 }, Nums(s, "v"));
    }

    [Fact]
    public void Leave_keeps_running_totals()
    {
        var total = Run("""
            INPUT PROGRAM.
            DATA LIST LIST /x.
            COMPUTE total = total + x.
            LEAVE total.
            END INPUT PROGRAM.
            BEGIN DATA
            1
            2
            3
            END DATA.
            """, "total");
        Assert.Equal(new double[] { 1, 3, 6 }, total);
    }

    private const string Records = """
        BEGIN DATA
        01 1 10
        01 2 20
        02 1 30
        END DATA.
        """;

    [Fact]
    public void File_type_grouped_and_mixed()
    {
        var (s, doc) = NewSession();
        s.Run("FILE TYPE GROUPED RECORD=#rec 4 CASE=id 1-2.\nRECORD TYPE 1.\nDATA LIST /a 6-7.\nRECORD TYPE 2.\nDATA LIST /b 6-7.\nEND FILE TYPE.\n" + Records);
        Assert.Empty(Errors(doc));
        Assert.Equal(new double[] { 1, 2 }, Nums(s, "id"));
        Assert.Equal(new double[] { 10, 30 }, Nums(s, "a"));
        Assert.Equal(20, Nums(s, "b")[0]);
        Assert.True(double.IsNaN(Nums(s, "b")[1]));

        s.Run("FILE TYPE MIXED RECORD=rec 4.\nRECORD TYPE 1.\nDATA LIST /a 6-7.\nRECORD TYPE 2.\nDATA LIST /b 6-7.\nEND FILE TYPE.\n" + Records);
        Assert.Empty(Errors(doc));
        Assert.Equal(new double[] { 1, 2, 1 }, Nums(s, "rec"));
        Assert.Equal(20, Nums(s, "b")[1]);
        Assert.True(double.IsNaN(Nums(s, "a")[1]));
    }

    [Fact]
    public void File_type_nested_spreads_higher_level_values()
    {
        var (s, doc) = NewSession();
        s.Run("""
            FILE TYPE NESTED RECORD=#r 1.
            RECORD TYPE 1.
            DATA LIST /hh 3-4.
            RECORD TYPE 2.
            DATA LIST /age 3-4.
            END FILE TYPE.
            BEGIN DATA
            1 01
            2 30
            2 31
            1 02
            2 40
            END DATA.
            """);
        Assert.Empty(Errors(doc));
        Assert.Equal(new double[] { 1, 1, 2 }, Nums(s, "hh"));
        Assert.Equal(new double[] { 30, 31, 40 }, Nums(s, "age"));
    }
}
