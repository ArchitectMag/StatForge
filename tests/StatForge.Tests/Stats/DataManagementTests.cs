using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

[Collection("FileLoader")]
public class DataManagementTests : StatsTestBase
{
    private static readonly double NaN = double.NaN;

    /// <summary>Small dataset from columns; string columns become string variables.</summary>
    private static Dataset Make(params (string Name, object[] Values)[] cols)
    {
        var ds = new Dataset();
        foreach (var (name, values) in cols)
        {
            if (values[0] is string)
            {
                var v = ds.InsertVariable(ds.VariableCount, new Variable(name, VariableType.String));
                v.Width = values.Max(x => ((string)x).Length);
            }
            else ds.AddVariable(name);
        }
        for (int r = 0; r < cols[0].Values.Length; r++) ds.AddCase(cols.Select(c => c.Values[r]).ToArray());
        return ds;
    }

    private static (Session S, OutputDocument Doc) RunOn(Dataset ds, string syntax)
    {
        var doc = new OutputDocument();
        var s = new Session(new DataEditor(ds), doc);
        s.Run(syntax);
        var errors = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind == OutputTextKind.Error).Select(t => t.Text).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return (s, doc);
    }

    private static double[] Col(Session s, string name) => s.Dataset.GetNumeric(s.Dataset[name]).Values.ToArray();
    private static string[] SCol(Session s, string name) => s.Dataset.GetString(s.Dataset[name]).Values.Select(x => x.TrimEnd()).ToArray();

    private static void Seq(double[] expected, double[] actual, double tol = 1e-9)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            if (double.IsNaN(expected[i])) Assert.True(double.IsNaN(actual[i]), $"[{i}] expected sysmis, got {actual[i]}");
            else Assert.True(System.Math.Abs(expected[i] - actual[i]) <= tol, $"[{i}] expected {expected[i]}, got {actual[i]}");
        }
    }

    private static Dataset Groups() => Make(("g", [1.0, 1.0, 2.0, 2.0, 2.0]), ("x", [1.0, 3.0, 2.0, 4.0, 9.0]), ("name", ["a", "b", "c", "d", "e"]));

    // ---- AGGREGATE ------------------------------------------------------------------------------

    [Fact]
    public void Aggregate_add_variables()
    {
        var (s, _) = RunOn(Groups(), "AGGREGATE /OUTFILE=* MODE=ADDVARIABLES /BREAK=g /m 'Mean x' = MEAN(x) /n = N /sd = SD(x) /md = MEDIAN(x).");
        Seq([2, 2, 5, 5, 5], Col(s, "m"));
        Seq([2, 2, 3, 3, 3], Col(s, "n"));
        Seq([System.Math.Sqrt(2), System.Math.Sqrt(2), System.Math.Sqrt(13), System.Math.Sqrt(13), System.Math.Sqrt(13)], Col(s, "sd"));
        Seq([2, 2, 4, 4, 4], Col(s, "md"));
        Assert.Equal("Mean x", s.Dataset["m"].Label);
        Assert.Equal(5, s.Dataset.CaseCount);
    }

    [Fact]
    public void Aggregate_replaces_active_file_and_undo_restores()
    {
        var (s, _) = RunOn(Groups(), "AGGREGATE /OUTFILE=* /BREAK=g /sum = SUM(x) /first last = FIRST(name x) /p = PGT(x 2) /cnt = CIN(x 2 4).");
        Assert.Equal(2, s.Dataset.CaseCount);
        Assert.Equal(["g", "sum", "first", "last", "p", "cnt"], s.Dataset.Variables.Select(v => v.Name));
        Seq([1, 2], Col(s, "g"));
        Seq([4, 15], Col(s, "sum"));
        Assert.Equal(["a", "c"], SCol(s, "first"));
        Seq([1, 2], Col(s, "last"));
        Seq([50, 200.0 / 3], Col(s, "p"));
        Seq([1, 2], Col(s, "cnt"));
        s.Editor.Undo.Undo();
        Assert.Equal(5, s.Dataset.CaseCount);
        Assert.Equal(3, s.Dataset.VariableCount);
    }

    [Fact]
    public void Aggregate_without_break_is_one_group()
    {
        var (s, _) = RunOn(Groups(), "AGGREGATE /OUTFILE=* MODE=ADDVARIABLES /BREAK= /mx = MAX(x).");
        Seq([9, 9, 9, 9, 9], Col(s, "mx"));
    }

    // ---- RANK -----------------------------------------------------------------------------------

    private static Dataset Ranks() => Make(("x", [10.0, 20.0, 20.0, 30.0, 40.0]), ("g", [1.0, 1.0, 2.0, 2.0, 2.0]));

    [Fact]
    public void Rank_functions_and_names()
    {
        var (s, doc) = RunOn(Ranks(), "RANK VARIABLES=x (A) /RANK /NTILES(4) /RFRACTION /PERCENT /PROPORTION /PRINT=YES /TIES=MEAN.");
        Seq([1, 2.5, 2.5, 4, 5], Col(s, "Rx"));
        Seq([1, 2, 2, 3, 4], Col(s, "Nx"));
        Seq([0.2, 0.5, 0.5, 0.8, 1.0], Col(s, "RFRx"));
        Seq([20, 50, 50, 80, 100], Col(s, "Px"));
        Seq([(1 - 0.375) / 5.25, (2.5 - 0.375) / 5.25, (2.5 - 0.375) / 5.25, (4 - 0.375) / 5.25, (5 - 0.375) / 5.25], Col(s, "PROx"));
        Assert.Equal("Rank of x", s.Dataset["Rx"].Label);
        var t = Table(doc, "Created Variables");
        Assert.Equal(5, t.Rows.Count);
    }

    [Fact]
    public void Rank_ties_descending_and_by_groups()
    {
        var (s, _) = RunOn(Ranks(), "RANK VARIABLES=x /RANK INTO lo /TIES=LOW.");
        Seq([1, 2, 2, 4, 5], Col(s, "lo"));
        (s, _) = RunOn(Ranks(), "RANK VARIABLES=x /RANK INTO c /TIES=CONDENSE.");
        Seq([1, 2, 2, 3, 4], Col(s, "c"));
        (s, _) = RunOn(Ranks(), "RANK VARIABLES=x (D) BY g /RANK INTO r.");
        Seq([2, 1, 3, 2, 1], Col(s, "r"));
    }

    // ---- ADD FILES / MATCH FILES ----------------------------------------------------------------

    private static readonly Dictionary<string, Dataset> Files = new(StringComparer.OrdinalIgnoreCase);

    private static void UseFiles() => Session.FileLoader = path => Clone(Files[Path.GetFileName(path)]);

    private static Dataset Clone(Dataset d)
    {
        var c = new Dataset();
        c.RestoreSnapshot(d.TakeSnapshot());
        return c;
    }

    [Fact]
    public void Add_files_concatenates_and_marks_source()
    {
        UseFiles();
        Files["add_b.sav"] = Make(("id", [3.0, 4.0]), ("y", [30.0, 40.0]));
        var (s, _) = RunOn(Make(("id", [1.0, 2.0]), ("x", [5.0, 6.0])), "ADD FILES /FILE=* /IN=fromA /FILE='add_b.sav'.");
        Assert.Equal(["id", "x", "y", "fromA"], s.Dataset.Variables.Select(v => v.Name));
        Seq([1, 2, 3, 4], Col(s, "id"));
        Seq([5, 6, NaN, NaN], Col(s, "x"));
        Seq([NaN, NaN, 30, 40], Col(s, "y"));
        Seq([1, 1, 0, 0], Col(s, "fromA"));
    }

    [Fact]
    public void Add_files_by_interleaves()
    {
        UseFiles();
        Files["add_c.sav"] = Make(("id", [2.0, 3.0]));
        var (s, _) = RunOn(Make(("id", [1.0, 3.0])), "ADD FILES /FILE=* /FILE='add_c.sav' /BY id /FIRST=f.");
        Seq([1, 2, 3, 3], Col(s, "id"));
        Seq([1, 1, 1, 0], Col(s, "f"));
    }

    [Fact]
    public void Match_files_table_lookup()
    {
        UseFiles();
        Files["lookup.sav"] = Make(("id", [1.0, 2.0]), ("z", [100.0, 200.0]));
        var (s, _) = RunOn(Make(("id", [1.0, 1.0, 2.0, 3.0]), ("x", [1.0, 2.0, 3.0, 4.0])), "MATCH FILES /FILE=* /TABLE='lookup.sav' /IN=found /BY id.");
        Seq([1, 1, 2, 3], Col(s, "id"));
        Seq([100, 100, 200, NaN], Col(s, "z"));
        Seq([1, 1, 1, 0], Col(s, "found"));
    }

    [Fact]
    public void Match_files_full_outer_join_and_keep()
    {
        UseFiles();
        Files["right.sav"] = Make(("id", [2.0, 3.0]), ("y", [20.0, 30.0]));
        var (s, _) = RunOn(Make(("id", [1.0, 2.0]), ("x", [1.0, 2.0])), "MATCH FILES /FILE=* /FILE='right.sav' /BY id /KEEP=id y.");
        Assert.Equal(["id", "y"], s.Dataset.Variables.Select(v => v.Name));
        Seq([1, 2, 3], Col(s, "id"));
        Seq([NaN, 20, 30], Col(s, "y"));
    }

    // ---- FLIP / restructure ---------------------------------------------------------------------

    [Fact]
    public void Flip_with_new_names()
    {
        var (s, _) = RunOn(Make(("who", ["ann", "bob"]), ("a", [1.0, 2.0]), ("b", [3.0, 4.0])), "FLIP VARIABLES=a b /NEWNAMES=who.");
        Assert.Equal(["CASE_LBL", "ann", "bob"], s.Dataset.Variables.Select(v => v.Name));
        Assert.Equal(["a", "b"], SCol(s, "CASE_LBL"));
        Seq([1, 3], Col(s, "ann"));
        Seq([2, 4], Col(s, "bob"));
    }

    private static Dataset Wide() => Make(("id", [1.0, 2.0]), ("s1", [10.0, 20.0]), ("s2", [11.0, NaN]), ("s3", [12.0, 22.0]));

    [Fact]
    public void Vars_to_cases_drops_null_rows()
    {
        var (s, _) = RunOn(Wide(), "VARSTOCASES /MAKE score FROM s1 s2 s3 /INDEX=time(3) /KEEP=id /NULL=DROP.");
        Assert.Equal(["id", "time", "score"], s.Dataset.Variables.Select(v => v.Name));
        Seq([1, 1, 1, 2, 2], Col(s, "id"));
        Seq([1, 2, 3, 1, 3], Col(s, "time"));
        Seq([10, 11, 12, 20, 22], Col(s, "score"));
    }

    [Fact]
    public void Cases_to_vars_round_trip()
    {
        var (s, _) = RunOn(Wide(), """
            VARSTOCASES /MAKE score FROM s1 s2 s3 /INDEX=time(3) /KEEP=id /NULL=KEEP.
            CASESTOVARS /ID=id /INDEX=time /GROUPBY=VARIABLE.
            """);
        Assert.Equal(["id", "score.1", "score.2", "score.3"], s.Dataset.Variables.Select(v => v.Name));
        Seq([10, 20], Col(s, "score.1"));
        Seq([11, NaN], Col(s, "score.2"));
        Seq([12, 22], Col(s, "score.3"));
    }

    // ---- DO IF / LOOP / DO REPEAT / VECTOR ------------------------------------------------------

    [Fact]
    public void Do_if_else_if_else()
    {
        var (s, _) = RunOn(Make(("x", [1.0, 5.0, 9.0, NaN])), """
            DO IF (x < 3).
              COMPUTE c = 1.
            ELSE IF (x < 7).
              COMPUTE c = 2.
            ELSE.
              COMPUTE c = 3.
            END IF.
            """);
        Seq([1, 2, 3, NaN], Col(s, "c"));
    }

    [Fact]
    public void Loop_with_vector_and_scratch_index()
    {
        var (s, _) = RunOn(Wide(), """
            VECTOR v = s1 TO s3.
            COMPUTE tot = 0.
            LOOP #i = 1 TO 3.
              IF (NOT MISSING(v(#i))) tot = tot + v(#i).
            END LOOP.
            """);
        Seq([33, 42], Col(s, "tot"));
        Assert.Null(s.Dataset.Find("#i"));
    }

    [Fact]
    public void Loop_break_and_end_loop_if()
    {
        var (s, _) = RunOn(Make(("n", [3.0, 10.0])), """
            COMPUTE k = 0.
            LOOP.
              COMPUTE k = k + 1.
              DO IF (k >= 5).
                BREAK.
              END IF.
            END LOOP IF (k >= n).
            """);
        Seq([3, 5], Col(s, "k"));
    }

    [Fact]
    public void Vector_short_form_creates_variables()
    {
        var (s, _) = RunOn(Make(("x", [2.0, 3.0])), """
            VECTOR p(3).
            LOOP #j = 1 TO 3.
              COMPUTE p(#j) = x ** #j.
            END LOOP.
            """);
        Seq([2, 3], Col(s, "p1"));
        Seq([4, 9], Col(s, "p2"));
        Seq([8, 27], Col(s, "p3"));
    }

    [Fact]
    public void Do_repeat_expands_stand_ins()
    {
        var (s, _) = RunOn(Wide(), """
            DO REPEAT a = s1 s3 /b = d1 d2 /k = 2 3.
              COMPUTE b = a * k.
            END REPEAT.
            """);
        Seq([20, 40], Col(s, "d1"));
        Seq([36, 66], Col(s, "d2"));
    }

    // ---- TEMPORARY / SAMPLE / N OF CASES --------------------------------------------------------

    [Fact]
    public void Temporary_transformations_end_after_the_next_procedure()
    {
        var (s, doc) = RunOn(Groups(), """
            TEMPORARY.
            SELECT IF (g = 2).
            COMPUTE tmp = 1.
            DESCRIPTIVES VARIABLES=x.
            """);
        Assert.Equal(5, s.Dataset.CaseCount);
        Assert.Null(s.Dataset.Find("tmp"));
        Near(3, Value(Table(doc, "Descriptive Statistics"), "x", "N"));
    }

    [Fact]
    public void Sample_and_n_of_cases()
    {
        var (s, _) = RunOn(Groups(), "SAMPLE 2 FROM 5.");
        Assert.Equal(2, s.Dataset.CaseCount);
        (s, _) = RunOn(Groups(), "N OF CASES 3.");
        Seq([1, 3, 2], Col(s, "x"));
    }

    // ---- dictionary -----------------------------------------------------------------------------

    [Fact]
    public void Sort_variables_and_alter_type()
    {
        var (s, _) = RunOn(Make(("zeta", [1.0]), ("alpha", [12.5])), """
            SORT VARIABLES BY NAME.
            ALTER TYPE zeta (A4).
            """);
        Assert.Equal(["alpha", "zeta"], s.Dataset.Variables.Select(v => v.Name));
        Assert.True(s.Dataset["zeta"].IsString);
        Assert.Equal("1.00", SCol(s, "zeta")[0]);
    }

    // ---- reports --------------------------------------------------------------------------------

    [Fact]
    public void Summarize_counts_and_means_by_group()
    {
        var (_, doc) = RunOn(Groups(), "SUMMARIZE /TABLES=x BY g /FORMAT=NOLIST TOTAL /CELLS=COUNT MEAN.");
        var t = Table(doc, "Case Summaries");
        Near(2, Value(t, ["1.00", "N"], "x"));
        Near(5, Value(t, ["2.00", "Mean"], "x"));
        Near(19.0 / 5, Value(t, ["Total", "Mean"], "x"));
    }

    [Fact]
    public void Summarize_lists_cases()
    {
        var (_, doc) = RunOn(Groups(), "SUMMARIZE /TABLES=name x /FORMAT=VALIDLIST NOCASENUM TOTAL LIMIT=100 /CELLS=COUNT.");
        var t = Table(doc, "Case Summaries");
        Assert.Equal("e", t.Rows[4].Cells[0].Display());
        Near(5, t.Rows[5].Cells[1].Value!.Value);
    }

    [Fact]
    public void List_prints_values()
    {
        var (_, doc) = RunOn(Groups(), "LIST VARIABLES=name x /CASES=FROM 2 TO 3.");
        var text = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Single(t => t.Title == "List").Text;
        Assert.Contains("b", text);
        Assert.Contains("3.00", text);
        Assert.DoesNotContain("9.00", text);
    }

    [Fact]
    public void Mult_response_dichotomy_frequencies_and_crosstab()
    {
        var ds = Make(("q1", [1.0, 1.0, 0.0, 0.0]), ("q2", [1.0, 0.0, 1.0, 0.0]), ("q3", [0.0, 1.0, 1.0, 0.0]), ("sex", [1.0, 2.0, 2.0, 1.0]));
        var (_, doc) = RunOn(ds, """
            MULT RESPONSE GROUPS=$q 'Choices' (q1 q2 q3 (1))
              /VARIABLES=sex (1,2)
              /FREQUENCIES=$q
              /TABLES=$q BY sex.
            """);
        var cs = Table(doc, "Case Summary");
        Near(3, Value(cs, "$qa", "Valid", "N"));
        var f = Table(doc, "$q Frequencies");
        Near(2, Value(f, "q1", "Responses", "N"));
        Near(100.0 * 2 / 6, Value(f, "q1", "Responses", "Percent"));
        Near(100.0 * 2 / 3, Value(f, "q1", "Percent of Cases"));
        Near(6, Value(f, "Total", "Responses", "N"));
        var x = Table(doc, "$q*sex Crosstabulation");
        Near(1, Value(x, ["q1", "Count"], "1"));
        Near(2, Value(x, ["q3", "Count"], "2"));
        Near(2, Value(x, ["Total", "Count"], "2"));
        Near(3, Value(x, ["Total", "Count"], "Total"));
    }
}
