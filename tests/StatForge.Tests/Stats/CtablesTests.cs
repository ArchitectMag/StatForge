using StatForge.Core.Data;
using StatForge.Core.Output;

namespace StatForge.Tests.Stats;

/// <summary>CTABLES (reference: pandas crosstab / groupby).</summary>
public class CtablesTests : StatsTestBase
{
    private static readonly double[] Sex = [1, 1, 2, 2, 1, 2, 1, 2, 2, 1, 1, 2, 2, 2, 1, 1, 2, 1, 2, 2];
    private static readonly double[] Reg = [1, 2, 3, 1, 1, 2, 3, 3, 2, 1, 2, 2, 1, 3, 3, 1, 2, 2, 3, 1];
    private static readonly double[] Inc = [42.5, 51.0, 38.2, 47.9, 55.1, 40.3, 61.2, 36.8, 44.4, 49.9, 52.3, 39.5, 45.0, 41.7, 58.8, 47.2, 43.1, 50.6, 37.9, 46.4];

    private static Dataset Data()
    {
        var ds = new Dataset();
        var sex = ds.AddVariable("sex"); sex.Measure = MeasureLevel.Nominal; sex.ValueLabels.Set(1, "Male"); sex.ValueLabels.Set(2, "Female");
        var reg = ds.AddVariable("region"); reg.Measure = MeasureLevel.Nominal; reg.Label = "Region";
        var inc = ds.AddVariable("income"); inc.Measure = MeasureLevel.Scale;
        for (int i = 0; i < Sex.Length; i++) ds.AddCase(Sex[i], Reg[i], Inc[i]);
        return ds;
    }

    [Fact]
    public void Counts_and_percentages_with_totals()
    {
        var doc = Run("CTABLES /TABLE region [COUNT, COLPCT.COUNT PCT40.1, ROWPCT.COUNT] BY sex /CATEGORIES VARIABLES=region sex TOTAL=YES /TITLES TITLE='Region by sex'.", Data());
        var t = Table(doc, "Region by sex");
        Assert.Equal(4, Value(t, ["1.00"], "Male", "Count"));
        Assert.Equal(44.4444, Value(t, ["1.00"], "Male", "Column N %"), 3);
        Assert.Equal(57.1429, Value(t, ["1.00"], "Male", "Row N %"), 3);
        Assert.Equal(36.3636, Value(t, ["3.00"], "Female", "Column N %"), 3);
        Assert.Equal(20, Value(t, ["Total"], "Total", "Count"));
        Assert.Equal(9, Value(t, ["Total"], "Male", "Count"));
        Assert.Equal(100, Value(t, ["Total"], "Female", "Column N %"), 6);
    }

    [Fact]
    public void Scale_statistics_by_category_and_nesting()
    {
        var doc = Run("CTABLES /TABLE income [MEAN, MEDIAN, STDDEV, VALIDN, SUM] BY sex.\nCTABLES /TABLE region > income [MEAN F8.4] BY sex.", Data());
        var t = Table(doc, "Custom Table");
        Assert.Equal(52.066667, Value(t, ["income"], "Male", "Mean"), 4);
        Assert.Equal(51.0, Value(t, ["income"], "Male", "Median"), 6);
        Assert.Equal(41.7, Value(t, ["income"], "Female", "Median"), 6);
        Assert.Equal(3.709472, Value(t, ["income"], "Female", "Standard Deviation"), 5);
        Assert.Equal(11, Value(t, ["income"], "Female", "Valid N"));
        Assert.Equal(461.2, Value(t, ["income"], "Female", "Sum"), 6);
        var n = Table(doc, "Custom Table", last: true);
        Assert.Equal(46.433333, Value(n, ["Region", "1.00", "income"], "Female", "Mean"), 4);
        Assert.Equal(60.0, Value(n, ["Region", "3.00", "income"], "Male", "Mean"), 6);
        Assert.Equal(38.65, Value(n, ["Region", "3.00", "income"], "Female", "Mean"), 6);
    }

    [Fact]
    public void Layers_make_one_table_per_category()
    {
        var doc = Run("CTABLES /TABLE region BY BY sex.", Data());
        var tables = doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().Where(x => x.Title == "Custom Table").ToList();
        Assert.Equal(2, tables.Count);
        Assert.Equal(4, Value(tables[0], ["1.00"], "Count"));
        Assert.Equal(3, Value(tables[1], ["1.00"], "Count"));
    }
}
