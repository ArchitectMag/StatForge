using StatForge.App.Dialogs;

namespace StatForge.Tests.Stats;

/// <summary>Every function the Compute / Select Cases formula builder offers is accepted by the expression compiler.</summary>
public class FormulaPadTests : StatsTestBase
{
    public static IEnumerable<object[]> Functions() => FormulaPad.Functions.Select(f => new object[] { f.Name });

    [Theory]
    [MemberData(nameof(Functions))]
    public void Function_compiles_and_runs(string name)
    {
        var f = FormulaPad.Functions.Single(x => x.Name == name);
        string expr = f.GroupEn switch
        {
            "String" => f.Template.Replace("?,?,?", "sex,1,1").Replace("?,?", "sex,'M'").Replace("?", "sex"),
            "Date Creation" => f.Template.Replace("?,?,?", "1,2,2000"),
            "Date Extraction" => f.Template.Replace("?", "DATE.DMY(1,2,2000)"),
            "CDF & Noncentral CDF" or "Inverse DF" => f.Template.Replace("?,?,?", "0.5,0,1").Replace("?", "0.5"),
            "Random Numbers" => f.Template.Replace("?", "1"),
            "Conversion" when name == "NUMBER" => "NUMBER('12.5',F8.2)",
            "Search" => f.Template.Replace("?,?,?", "s1,1,60"),
            _ => f.Template.Replace("?", "s1"),
        };
        bool stringResult = f.GroupEn == "String" && name is not ("CHAR.INDEX" or "CHAR.LENGTH") || name == "STRING";
        string syntax = stringResult ? $"STRING z (A40).\nCOMPUTE z = {expr}.\nEXECUTE." : $"COMPUTE z = {expr}.\nEXECUTE.";
        Run(syntax);
    }

    [Fact]
    public void Number_and_string_use_their_format()
    {
        var ds = Sample();
        Run("""
            STRING t (A10).
            COMPUTE t = STRING(3.14159, F8.2).
            COMPUTE n1 = NUMBER('1234', F8.2).
            COMPUTE n2 = NUMBER(' 12.5', F8.2).
            COMPUTE n3 = NUMBER('7', F8).
            EXECUTE.
            """, ds);
        Assert.Equal("    3.14", ds.GetString(ds.Find("t")!)[0].TrimEnd());
        Assert.Equal(12.34, ds.GetNumeric(ds.Find("n1")!)[0], 10);
        Assert.Equal(12.5, ds.GetNumeric(ds.Find("n2")!)[0], 10);
        Assert.Equal(7, ds.GetNumeric(ds.Find("n3")!)[0], 10);
    }
}
