<p align="center">
  <img src="docs/images/icon.png" width="96" alt="StatForge ikonu">
</p>

<h1 align="center">StatForge</h1>

<p align="center">
  SPSS kullananların hiç zorlanmadan kullanabileceği, .NET 10 / WPF ile yazılmış masaüstü istatistik programı.<br>
  Aynı menüler, aynı kısayollar, aynı sözdizimi ve <code>.sav</code> dosyaları.
</p>

<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="WPF" src="https://img.shields.io/badge/UI-WPF-0C54C2">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows-0078D6">
  <img alt="Lisans" src="https://img.shields.io/badge/lisans-yaln%C4%B1zca%20e%C4%9Fitim-orange">
</p>

---

![Veri Düzenleyici, koyu tema](docs/images/data-editor-dark.png)

## Neden StatForge?

StatForge'un tek hedefi şudur: **IBM SPSS Statistics bilen biri, programı açtığı anda hiçbir şey öğrenmeden çalışabilmeli.** Bu yüzden etkileşim modeli SPSS ile birebir uyumludur.

- **Menüler aynı sırada ve aynı adlarla.** Dosya, Düzenle, Görünüm, Veri, Dönüştür, Çözümle, Grafikler, Yardımcı Programlar, Uzantılar, Pencere ve Yardım menüleri SPSS 32'nin hiyerarşisini izler. Henüz yapılmamış öğeler de SPSS'teki yerlerinde (pasif olarak) durur, böylece menü yolları baştan doğrudur.
- **Türkçe ve İngilizce arayüz.** Türkçe terimler IBM'in Türkçe SPSS kılavuzlarından alındı (Çözümle, Sözdizimi, Tanımlayıcılar, Araştır, Bir-Örnek T Testi…). Dil, Görünüm > Dil menüsünden değiştirilir.
- **Kısayollar IBM belgelerinden doğrulandı.** Örnekler: Ctrl+O, Ctrl+S, Ctrl+Z/Y, Ctrl+F, Ctrl+T (Veri ↔ Değişken Görünümü), Ctrl+G (bekleyen dönüşümleri çalıştır), Sözdizimi'nde Ctrl+R ve Ctrl+J/U/D/M/L/T/B, Alt+↑/↓. Tam liste için Yardım > Klavye Kısayolları.
- **Diyaloglar SPSS gibi davranır.** Solda değişken listesi (ölçü düzeyi ikonlarıyla), ok düğmeleri, hedef kutular, alt-diyalog düğmeleri ve **Tamam / Yapıştır / Sıfırla / İptal / Yardım**. Diyaloglar son seçimleri hatırlar.
- **Tek yol: sözdizimi.** *Yapıştır* düğmesi SPSS komut dilini üretir, *Tamam* aynı komutu çalıştırır. Böylece diyalogla ve sözdizimiyle alınan sonuçlar her zaman aynıdır. Elinizdeki `.sps` dosyaları desteklenen komutlarda olduğu gibi çalışır.
- **Çıktı Görüntüleyici aynı düzende.** Solda taslak ağacı, sağda SPSS'teki başlık, sütun, dipnot ve sayı biçimlerine sahip tablolar (`Sig. (2-tailed)`, `.000` vb.) ve grafikler. Çıktı HTML olarak dışa aktarılabilir.
- **Koyu tema varsayılan.** Görünüm > Tema menüsünden açık temaya geçilebilir; seçim hatırlanır.

<p>
  <img src="docs/images/dialog-dark.png" width="49%" alt="Bağımsız-Örnekler T Testi diyaloğu">
  <img src="docs/images/output-dark.png" width="49%" alt="Çıktı Görüntüleyici">
</p>

## Özellikler

### Veri
- `.sav` / `.zsav` okuma, `.sav` yazma (yerel kayıt biçimi `.sav`)
- CSV, metin ve Excel içe aktarma
- Veri Görünümü ve Değişken Görünümü: Ad, Tip, Genişlik, Ondalık, Etiket, Değerler, Eksik, Sütunlar, Hizala, Ölçü, Rol
- Değer etiketleri, eksik değer tanımları, geri al / yinele, Bul, Vakaya / Değişkene Git

### Desteklenen sözdizimi komutları

| Alan | Komutlar |
|---|---|
| Dosya | `GET FILE`, `SAVE OUTFILE`, `GET DATA`, `DATASET NAME` |
| Veri ve dönüşümler | `COMPUTE`, `IF`, `RECODE`, `AUTORECODE`, `COUNT`, `SELECT IF`, `FILTER`, `USE`, `WEIGHT`, `SPLIT FILE`, `SORT CASES`, `STRING`, `NUMERIC`, `DELETE VARIABLES`, `RENAME VARIABLES`, `EXECUTE` |
| Sözlük | `VARIABLE LABELS`, `VALUE LABELS`, `ADD VALUE LABELS`, `MISSING VALUES`, `VARIABLE LEVEL`, `VARIABLE ROLE`, `FORMATS` |
| Tanımlayıcı | `FREQUENCIES`, `DESCRIPTIVES`, `EXAMINE`, `CROSSTABS`, `MEANS` |
| Ortalamalar | `T-TEST` (tek örnek, bağımsız, eşleştirilmiş), `ONEWAY` (Tukey, Bonferroni, Scheffe, LSD, Sidak, Games-Howell) |
| Korelasyon | `CORRELATIONS`, `NONPAR CORR`, `PARTIAL CORR` |
| Regresyon | `REGRESSION`, `LOGISTIC REGRESSION` |
| Parametrik olmayan | `NPAR TESTS`: Ki-kare, Binom, K-S (Lilliefors), Mann-Whitney, Kruskal-Wallis, Wilcoxon, İşaret, Friedman |
| Ölçek | `RELIABILITY` (Cronbach alfa, madde-toplam istatistikleri) |
| Grafik | `GRAPH`: histogram (normal eğri), saçılım, çubuk, çizgi, pasta |

İstatistiksel sonuçlar `tests/` altındaki referans testlerle (SciPy / statsmodels ile hesaplanmış değerler) doğrulanır.

## İndirme ve kurulum

[Releases](https://github.com/ArchitectMag/StatForge/releases/latest) sayfasından:

- **`StatForge-Setup-<sürüm>-win-x64.exe`**: Kurulum sihirbazı (Türkçe / İngilizce). Yönetici izni gerekmez; .NET kurulu olması gerekmez, gereken her şey içindedir. Başlat menüsü ve isteğe bağlı masaüstü kısayolu oluşturur, isterseniz `.sav` / `.sps` dosyalarını StatForge ile ilişkilendirir. Denetim Masası > Programlar'dan kaldırılabilir.
- **`StatForge-<sürüm>-win-x64-portable.zip`**: Kurulumsuz sürüm. Zip'i açıp `StatForge.exe`'yi çalıştırın.

Desteklenen sistem: Windows 10 (1809) ve üzeri, Windows 11; 64 bit (x64).

> Kurulum dosyası dijital olarak imzalı olmadığı için Windows SmartScreen "Windows bilgisayarınızı korudu" uyarısı gösterebilir. **Ek bilgi > Yine de çalıştır** ile devam edebilirsiniz.

## Kaynaktan derleme

Gereksinimler: Windows 10/11 ve [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/ArchitectMag/StatForge.git
cd StatForge
dotnet run --project src/StatForge.App
```

Bir `.sav`, `.csv`, `.xlsx` ya da `.sps` dosyasının yolunu ilk argüman olarak verirseniz program o dosyayla açılır:

```powershell
dotnet run --project src/StatForge.App -- C:\veri\anket.sav
```

Testler:

```powershell
dotnet test
```

Kurulum dosyasını ve taşınabilir zip'i üretmek için ([Inno Setup 6](https://jrsoftware.org/isinfo.php) gerekir: `winget install JRSoftware.InnoSetup`):

```powershell
.\build\build-installer.ps1 -Version 0.1.0
```

Çıktılar `artifacts\installer` klasörüne yazılır.

## Proje yapısı

| Proje | Görev |
|---|---|
| `src/StatForge.Core` | Veri modeli (`Dataset`, `Variable`, değer etiketleri, eksik değerler), geri al / yinele, UI'dan bağımsız çıktı modeli (`PivotTable`, `ChartSpec`) |
| `src/StatForge.IO` | `.sav` / `.zsav` okuma-yazma, CSV ve Excel içe aktarma |
| `src/StatForge.Stats` | Sözdizimi ayrıştırıcısı, ifade derleyicisi ve SPSS prosedürleri ([MathNet.Numerics](https://numerics.mathdotnet.com/)) |
| `src/StatForge.App` | WPF uygulaması: Veri Düzenleyici, diyaloglar, Çıktı Görüntüleyici, Sözdizimi Düzenleyicisi ([ScottPlot](https://scottplot.net/) grafikleri) |
| `tests/StatForge.Tests` | xUnit: istatistik referans testleri, IO gidiş-dönüş testleri, her diyaloğun ürettiği sözdiziminin çalıştığını doğrulayan testler |
| `tools/app-icon` | Program ikonunu üreten Python betiği |
| `installer`, `build` | Inno Setup kurulum betiği ve sürüm paketini üreten PowerShell betiği |

## Yol haritası

Menüde yeri olan ama henüz çalışmayan başlıca bölümler: Genel Doğrusal Model, Faktör ve Kümeleme analizleri, Özel Tablolar, Grafik Oluşturucu, Bootstrap, Eksik Değer Analizi, Tahmin (VAR dahil), Aracılık Analizi, oran testleri ve Genomik Analiz.

## Lisans

**© MAGDEV. Tüm hakları saklıdır.**

StatForge **yalnızca öğrenim amacıyla** kullanılabilir. **Ticari kullanımı yasaktır ve para ile satılamaz.** Ayrıntılar için [LICENSE](LICENSE) dosyasına bakın.

StatForge bağımsız bir projedir ve IBM ile bağlantılı değildir. IBM ve SPSS, International Business Machines Corporation'ın ticari markalarıdır. StatForge, IBM SPSS Statistics'in kodunu, ikonlarını veya görsel kimliğini kullanmaz; yalnızca kullanıcıların alışık olduğu menü yapısı, kısayollar ve komut dili ile uyumludur.

---

## English summary

StatForge is a Windows desktop statistics program (.NET 10 / WPF) designed so that anyone who knows IBM SPSS Statistics can use it with zero learning curve: the same menu structure (Turkish and English), the same keyboard shortcuts, SPSS-style dialogs with OK / Paste / Reset / Cancel / Help, SPSS command syntax (Paste generates it, OK runs it), an Output Viewer with SPSS-style tables, and native `.sav` files. Dark theme by default.

Build and run with `dotnet run --project src/StatForge.App`; run the tests with `dotnet test`.

**License:** © MAGDEV, all rights reserved. For educational use only; commercial use is prohibited and the software may not be sold. See [LICENSE](LICENSE). StatForge is not affiliated with IBM; IBM and SPSS are trademarks of International Business Machines Corporation.
