using StatForge.Core.Data;
using StatForge.IO;
using StatForge.IO.Sav;

namespace StatForge.Tests.IO;

public class IoTests
{
    private static Dataset Rich()
    {
        var ds = new Dataset();
        var id = ds.AddVariable("id");
        id.Decimals = 0; id.Measure = MeasureLevel.Scale; id.Role = VariableRole.None;
        var cinsiyet = ds.AddVariable("cinsiyet");
        cinsiyet.Decimals = 0; cinsiyet.Label = "Cinsiyet (öğrenci)"; cinsiyet.Measure = MeasureLevel.Nominal;
        cinsiyet.ValueLabels.Set(1, "Erkek"); cinsiyet.ValueLabels.Set(2, "Kadın");
        cinsiyet.Missing = MissingSpec.Discrete(9);
        var gelir = ds.AddVariable("gelir_aylık_tl", VariableType.Comma); gelir.Missing = MissingSpec.Range(-99, -1, 999999);
        gelir.Align = Alignment.Center; gelir.Columns = 12;
        var sehir = ds.AddVariable("şehir", VariableType.String);
        sehir.Width = 20; sehir.ValueLabels.Set("İstanbul", "Büyükşehir"); sehir.Missing = MissingSpec.Discrete("YOK");
        var kod = ds.AddVariable("kod", VariableType.String);
        kod.Width = 3; kod.ValueLabels.Set("A", "Alfa");
        var notlar = ds.AddVariable("notlar", VariableType.String);
        notlar.Width = 600;
        var tarih = ds.AddVariable("tarih", VariableType.Date);

        ds.AddCase(1.0, 1.0, 12500.75, "İstanbul", "A", new string('x', 500) + "ğüşiöç", SpssDate.ToSeconds(new DateTime(2024, 5, 17)));
        ds.AddCase(2.0, 2.0, double.NaN, "Ankara", "B", "", double.NaN);
        ds.AddCase(300.0, 9.0, -1e10, "", "", "kısa", SpssDate.ToSeconds(new DateTime(1990, 1, 1)));
        return ds;
    }

    private static void AssertSame(Dataset a, Dataset b)
    {
        Assert.Equal(a.VariableCount, b.VariableCount);
        Assert.Equal(a.CaseCount, b.CaseCount);
        for (int c = 0; c < a.VariableCount; c++)
        {
            var va = a.Variables[c]; var vb = b.Variables[c];
            Assert.Equal(va.Name, vb.Name);
            Assert.Equal(va.Type, vb.Type);
            Assert.Equal(va.Label, vb.Label);
            Assert.Equal(va.Measure, vb.Measure);
            Assert.Equal(va.Align, vb.Align);
            Assert.Equal(va.Columns, vb.Columns);
            Assert.Equal(va.Role, vb.Role);
            Assert.Equal(va.Missing.ToString(), vb.Missing.ToString());
            Assert.Equal(va.ValueLabels.Numeric, vb.ValueLabels.Numeric);
            Assert.Equal(va.ValueLabels.Strings, vb.ValueLabels.Strings);
            for (int r = 0; r < a.CaseCount; r++) Assert.Equal(a.GetValue(r, c), b.GetValue(r, c));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sav_round_trip_preserves_dictionary_and_data(bool compress)
    {
        var ds = Rich();
        var ms = new MemoryStream();
        SavWriter.Write(ds, ms, compress);
        ms.Position = 0;
        var back = SavReader.Read(ms);
        AssertSame(ds, back);
    }

    [Fact]
    public void Sav_round_trip_many_variables_and_cases()
    {
        var ds = new Dataset();
        for (int i = 0; i < 50; i++) ds.AddVariable($"çokuzunbirdeğişkenadı_{i}");
        var rnd = new Random(1);
        for (int r = 0; r < 1000; r++)
            ds.AddCase(Enumerable.Range(0, 50).Select(_ => (object?)(rnd.Next(10) == 0 ? double.NaN : Math.Round(rnd.NextDouble() * 400 - 150, rnd.Next(3)))).ToArray());
        var ms = new MemoryStream();
        SavWriter.Write(ds, ms);
        ms.Position = 0;
        AssertSame(ds, SavReader.Read(ms));
    }

    [Fact]
    public void Csv_infers_types_and_sanitizes_names()
    {
        var ds = CsvImporter.ImportText("Ad Soyad,yaş,boy (cm),tarih,cinsiyet\n\"Ali, Veli\",30,175.5,2024-01-05,1\nAyşe,,162,2023-12-31,2\n");
        Assert.Equal(["Ad_Soyad", "yaş", "boy_cm", "tarih", "cinsiyet"], ds.Variables.Select(v => v.Name));
        Assert.True(ds.Variables[0].IsString);
        Assert.Equal("Ali, Veli", ds.GetValue(0, 0));
        Assert.True(ds.IsSysMis(1, 1));
        Assert.Equal(1, ds.Variables[2].Decimals);
        Assert.Equal(VariableType.Date, ds.Variables[3].Type);
        Assert.Equal(MeasureLevel.Nominal, ds.Variables[4].Measure);
        Assert.Equal("Ad Soyad", ds.Variables[0].Label);
    }

    [Fact]
    public void Csv_semicolon_uses_comma_decimals()
    {
        var ds = CsvImporter.ImportText("a;b\n1,5;x\n2,25;y\n");
        Assert.Equal(1.5, ds.GetValue(0, 0));
        Assert.Equal(2, ds.Variables[0].Decimals);
    }
}
