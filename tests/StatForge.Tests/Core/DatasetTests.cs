using StatForge.Core.Data;
using StatForge.Core.Output;

namespace StatForge.Tests.Core;

public class DatasetTests
{
    private static Dataset Sample()
    {
        var ds = new Dataset();
        ds.AddVariable("age");
        ds.AddVariable("name", VariableType.String);
        ds.AddCase(30.0, "Ali");
        ds.AddCase(41.0, "Ayşe");
        return ds;
    }

    [Theory]
    [InlineData("age", true)]
    [InlineData("yaş_1", true)]
    [InlineData("@x", true)]
    [InlineData("1abc", false)]
    [InlineData("a b", false)]
    [InlineData("BY", false)]
    [InlineData("with", false)]
    [InlineData("x.", false)]
    public void Variable_name_rules_follow_spss(string name, bool valid) =>
        Assert.Equal(valid, Variable.IsValidName(name, out _));

    [Fact]
    public void Writing_past_end_extends_with_sysmis()
    {
        var ds = Sample();
        ds.SetValue(4, 0, 5.0);
        Assert.Equal(5, ds.CaseCount);
        Assert.True(ds.IsSysMis(2, 0));
        Assert.Equal(".", ds.FormatValue(3, 0));
        Assert.Equal("", ds.GetValue(3, 1));
    }

    [Fact]
    public void User_missing_values_are_detected()
    {
        var ds = Sample();
        ds.Variables[0].Missing = MissingSpec.Discrete(41);
        Assert.False(ds.IsMissing(0, 0));
        Assert.True(ds.IsMissing(1, 0));
        Assert.False(ds.IsMissing(1, 0, includeUserMissing: false));
        Assert.True(MissingSpec.Range(90, 99, 0).IsUserMissing(0));
    }

    [Fact]
    public void Value_labels_shown_when_requested()
    {
        var ds = new Dataset();
        var g = ds.AddVariable("gender");
        g.Decimals = 0;
        g.ValueLabels.Set(1, "Erkek");
        ds.AddCase(1.0);
        Assert.Equal("1", ds.FormatValue(0, 0));
        Assert.Equal("Erkek", ds.FormatValue(0, 0, showValueLabels: true));
    }

    [Fact]
    public void Paste_block_is_one_undo_step_and_grows_the_file()
    {
        var ds = Sample();
        var ed = new DataEditor(ds);
        int vars = ds.VariableCount, cases = ds.CaseCount;
        var old = ds.GetValue(0, 0);
        ed.SetCells("Paste", [(0, 0, 99.0), (cases, vars, 7.0)]);
        Assert.Equal(99.0, ds.GetValue(0, 0));
        Assert.Equal(vars + 1, ds.VariableCount);
        Assert.Equal(cases + 1, ds.CaseCount);
        ed.Undo.Undo();
        Assert.Equal(old, ds.GetValue(0, 0));
        Assert.Equal(vars, ds.VariableCount);
        Assert.Equal(cases, ds.CaseCount);
    }
    [Fact]
    public void Change_type_converts_and_undo_restores()
    {
        var ds = Sample();
        var ed = new DataEditor(ds);
        var name = ds.Variables[1];
        ed.ChangeType(name, VariableType.Numeric);
        Assert.True(ds.IsSysMis(0, 1));
        ed.Undo.Undo();
        Assert.Equal("Ali", ds.GetValue(0, 1));
        Assert.True(name.IsString);

        ed.ChangeType(ds.Variables[0], VariableType.String);
        Assert.Equal("30.00", ds.GetValue(0, 0));
    }

    [Fact]
    public void Edits_are_undoable_and_redoable()
    {
        var ds = Sample();
        var ed = new DataEditor(ds);
        ed.SetCell(0, 0, 99.0);
        ed.DeleteCases([1]);
        ed.InsertVariable(0);
        Assert.Equal("VAR00001", ds.Variables[0].Name);
        Assert.Equal(1, ds.CaseCount);

        ed.Undo.Undo(); ed.Undo.Undo(); ed.Undo.Undo();
        Assert.Equal(2, ds.VariableCount);
        Assert.Equal(2, ds.CaseCount);
        Assert.Equal(30.0, ds.GetValue(0, 0));

        ed.Undo.Redo();
        Assert.Equal(99.0, ds.GetValue(0, 0));
    }

    [Fact]
    public void Typing_in_empty_column_creates_default_variables()
    {
        var ds = Sample();
        var ed = new DataEditor(ds);
        ed.SetCellCreatingVariables(0, 3, 7.0);
        Assert.Equal(4, ds.VariableCount);
        Assert.Equal("VAR00001", ds.Variables[2].Name);
        ed.Undo.Undo();
        Assert.Equal(2, ds.VariableCount);
    }

    [Fact]
    public void Duplicate_names_are_rejected()
    {
        var ds = Sample();
        var ed = new DataEditor(ds);
        Assert.Throws<ArgumentException>(() => ed.Rename(ds.Variables[1], "AGE"));
        Assert.False(ed.Undo.CanUndo);
    }

    [Theory]
    [InlineData(0.5, CellFormat.Sig, ".500")]
    [InlineData(0.0001, CellFormat.Sig, ".000")]
    [InlineData(-0.1234, CellFormat.Correlation, "-.123")]
    [InlineData(12345.0, CellFormat.Count, "12,345")]
    [InlineData(45.678, CellFormat.Percent, "45.7")]
    [InlineData(-0.0001, CellFormat.Sig, ".000")]
    public void Cells_use_spss_number_style(double v, CellFormat f, string expected)
    {
        var c = new Cell { Value = v, Format = f, Marker = "" };
        Assert.Equal(expected, c.Display());
    }
}
