# SPSS 27 komut listesini (syntax_xml dosya adları) StatForge'un kayıtlı komutlarıyla karşılaştırır ve docs/spss-command-coverage.md üretir.
# Kullanım: .\tools\coverage\spss-coverage.ps1 -Repo . -SpssXml 'C:\Program Files\IBM\SPSS\Statistics\27\syntax_xml' -Out docs\spss-command-coverage.md
param([string]$Repo, [string]$SpssXml, [string]$Out)
$spss = Get-ChildItem $SpssXml -Filter *.xml | ForEach-Object { $_.BaseName } | Where-Object { $_ -ne 'SyntaxSchema' } | Sort-Object -Unique
$registered = Get-ChildItem (Join-Path $Repo 'src') -Recurse -Filter *.cs | Where-Object FullName -notmatch '\\(obj|bin)\\' | Select-String -Pattern 'Session\.Register\("([^"]+)"' -AllMatches |
    ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value }
# Names StatForge registers under a different key, and commands handled by the syntax splitter / block interpreter.
$alias = @{ 'GET' = 'GET FILE'; 'SAVE' = 'SAVE OUTFILE'; 'DELETE VARIABLES' = 'DELETE'; 'RENAME VARIABLES' = 'RENAME' }
$structural = @('BEGIN DATA', 'COMMENT', 'DO IF', 'ELSE', 'ELSE IF', 'END IF', 'LOOP', 'END LOOP', 'BREAK', 'DO REPEAT', 'END REPEAT')
$partial = @{
    'GLM' = 'tekrarlı ölçümler (WSFACTOR) yok; çok bağımlı değişkende /EMMEANS, /POSTHOC, /PLOT ve /SAVE yok'; 'GET DATA' = 'CSV ve Excel'; 'GRAPH' = 'çubuk, çizgi, pasta, histogram, saçılım';
    'DISPLAY' = 'DICTIONARY / VARIABLES'; 'FACTOR' = 'PC ve PAF; dik döndürmeler'; 'UNIANOVA' = 'Tip I/III KT';
    'MATCH FILES' = 'tek veri kümesi modeli: /FILE=* ve dosyalar'; 'ADD FILES' = 'tek veri kümesi modeli: /FILE=* ve dosyalar';
    'CLUSTER' = 'SEUCLID, EUCLID, BLOCK, CHEBYCHEV, COSINE, CORRELATION; buz saçağı grafiği yok'; 'QUICK CLUSTER' = '/INITIAL ve /FILE yok';
    'LOGLINEAR' = '/PLOT yok'; 'MULTIPLE CORRESPONDENCE' = '/CONFIGURATION, /OUTFILE ve BIPLOT, RESID, TRANS grafikleri yok'; 'BOOTSTRAP' = 'istatistikler ayrı "Bootstrap for …" tablolarında havuzlanır';
    'DISCRIMINANT' = 'doğrudan giriş (adımsal seçim yok)'; 'KM' = '/STRATA ve /SAVE yok'; 'ROC' = 'parametrik olmayan (FREE) standart hata';
    'PPLOT' = 'NORMAL, EXPONENTIAL, UNIFORM, LOGISTIC, LAPLACE; dönüşüm yok'; 'CURVEFIT' = '11 model; /SAVE yok';
    'SET' = 'SEED ve MXLOOPS uygulanır, diğerleri saklanır'; 'INSERT' = 'ERROR=CONTINUE'; 'DATA LIST' = 'FIXED, FREE, LIST';
    'NOMREG' = 'yalnız ana etkiler; adımsal yöntem yok'; 'PLUM' = 'yalnız ana etkiler; /SCALE yok'; 'COXREG' = 'ENTER ve gösterge karşıtlığı; zamana bağlı ortak değişken yok';
    'SURVIVAL' = 'tek birinci derece faktör; Gehan testi gerçek sürelerle'; 'WLS' = '/APPLY yok'; '2SLS' = 'ANOVA ikinci aşama regresyonundan; /APPLY yok';
    'PROXIMITIES' = '/MATRIX yok; aralık, sayım ve yaygın ikili ölçüler';
    'PROBIT' = '/NATRES yok'; 'ACF' = '/SEASONAL ve /APPLY yok'; 'PACF' = '/SEASONAL ve /APPLY yok'; 'CCF' = '/SEASONAL ve /APPLY yok';
    'POWER MEANS INDEPENDENT' = 'iki SD verilirse Welch yaklaşımı'; 'POWER ONEWAY ANOVA' = 'karşıtlık testleri yok'; 'CODEBOOK' = 'ayrılmış öznitelikler yok';
    'POWER UNIVARIATE LINEAR' = 'MODEL=RANDOM yok'; 'POWER PROPORTIONS RELATED' = 'VALUES biçimi SPSS belgesinden doğrulanamadı'; 'QUANTILE REGRESSION' = 'yalnız ana etkiler, REGWGT ve tahmin tabloları yok'; 'RATIO STATISTICS' = '/OUTFILE yok, ağırlıklar yok sayılır'; 'SEASON' = '/APPLY yok, STC uç noktaları yaklaşık';
    'GENLIN' = 'yalnız ana etkiler; /REPEATED (GEE), /EMMEANS, MULTINOMIAL ve TWEEDIE yok'; 'DATE' = 'MONTH DAY için takvim günleri yok'; 'TSPLOT' = '/APPLY ve /MARK yok'; 'CASEPLOT' = '/APPLY ve /MARK yok';
    'ANOVA' = 'tek dizayn belirtimi; MCA ana etkiler modelinden';
    'HILOGLINEAR' = '/CWEIGHT (yapısal sıfırlar) ve /PLOT yok'; 'GENLOG' = '/CSTRUCTURE, /GRESID, /GLOR, /PLOT ve /SAVE yok';
    'CORRESPONDENCE' = 'yalnız CHISQ ölçüsü ve vaka verisi; TABLE=ALL, /SUPPLEMENTARY, /EQUAL ve /OUTFILE yok'; 'OLAP CUBES' = '/CREATE yok'; 'MVA' = '/CROSSTAB, /DPATTERN, /MPATTERN, /REGRESSION ve EM OUTFILE yok; EM yalnız normal dağılım';
    'NPTESTS' = 'WALD_WOLFOWITZ, MOSES, HODGES_LEHMAN, MARGINAL_HOMOGENEITY, POISSON testleri ve güven aralıkları yok'; 'VARCOMP' = '/REGWGT, /OUTFILE, iç içe terimler yok; en çok 3000 vaka';
    'MANOVA' = 'tekrarlı ölçümler (WSFACTORS), /CONTRAST, /DISCRIM, /PCOMPS ve iç içe terimler yok'; 'NLR' = 'türevler sayısal; /LOSS, /BOOTSTRAP ve /OUTFILE yok'; 'CNLR' = 'yalnız tek parametreli sınırlar; CONSTRAINED FUNCTIONS, /LOSS ve /BOOTSTRAP yok'; 'MODEL PROGRAM' = 'yalnız COMPUTE ve IF'; 'DERIVATIVES' = 'okunur ama kullanılmaz (türevler sayısal)';
    'MIXED' = 'COVTYPE VC, ID, DIAG, CS, UN; /REPEATED, /EMMEANS, /TEST, iç içe terimler ve Kenward-Roger yok (Satterthwaite)';
    'SAVE TRANSLATE' = 'CSV, TAB, XLSX ve SAV; eski .xls, SAS/Stata ve veritabanları yok'; 'PRINT' = 'biçim belirtimleri yok sayılır, değişkenin kendi biçimi kullanılır'; 'WRITE' = 'biçim belirtimleri yok sayılır'; 'DATASET ACTIVATE' = 'tek veri penceresi: etkin veri kümesi değiştirilir'; 'COMPARE DATASETS' = '/SAVE yok'; 'UPDATE' = '/IN, /RENAME ve /MAP yok';
    'CTABLES' = 'çoklu yanıt kümeleri, parantezli ifadeler, /SIGTEST, /COMPARETEST, /PCOMPUTE ve alt toplamlar yok';
}
function Group-Of($n) {
    switch -Regex ($n) {
        '^(END IF|END LOOP|END REPEAT|ELSE|DO IF|DO REPEAT|LOOP|BREAK)$' { 'Veri yönetimi ve dönüştürme'; break }
        '^(BAYES|POWER) ' { 'Bayes ve güç analizi'; break }
        '^CS' { 'Karmaşık örneklem (Complex Samples)'; break }
        '^(OUTPUT|OMS|PROCEDURE OUTPUT)' { 'Çıktı yönetimi'; break }
        '^(ACF|PACF|CCF|ARIMA|EXSMOOTH|SEASON|SPECTRA|TSPLOT|TSET|TSHOW|TSAPPLY|TSMODEL|FIT|CASEPLOT|DATE|AREG|PREDICT|TCM |SPATIAL TEMPORAL|CLEAR TIME|TIME PROGRAM)' { 'Zaman serileri ve tahmin'; break }
        '^(ADP|KNN|MLP|RBF|TREE|TWOSTEP|NAIVEBAYES|LINEAR|SELECTPRED|DETECTANOMALY|OPTIMAL BINNING|AIM|DM|SPATIAL|SIM|GENLINMIXED|MODEL |SAVE MODEL|READ MODEL|TMS )' { 'Veri madenciliği, sinir ağları, modeller'; break }
        '^(BEGIN|END |DEFINE|MATRIX|MCONVERT|HOST|INSERT|INCLUDE|SCRIPT|PRESERVE|RESTORE|SET|SHOW|CD|ECHO|PERMISSIONS|CACHE|EXTENSION|FINISH|ERASE|PRINT|WRITE|XSAVE|INPUT PROGRAM|END CASE|END FILE|LEAVE|REREAD|REPEATING|RECORD TYPE|FILE TYPE|KEYED|POINT|N OF|NEW FILE|NUMERIC|STRING|EXECUTE|DOCUMENT|ADD DOCUMENT|DROP DOCUMENTS|TDISPLAY)' { 'Program, oturum ve veri girişi'; break }
        '^(GET|SAVE|EXPORT|IMPORT|DATA LIST|DATASET|FILE |REPOSITORY|STAR JOIN|UPDATE|APPLY DICTIONARY|COMPARE DATASETS|SYSFILE|DATAFILE|MATRIX DATA|GETCOGNOS|GETTM1|SAVETM1)' { 'Dosya ve veri kümeleri'; break }
        '^(VARIABLE|VALUE|MISSING|FORMATS|ALTER|RENAME|DELETE|MRSETS|CODEBOOK|SHIFT|VALIDATEDATA|RMV|MULTIPLE IMPUTATION|MVA|SAMPLE|TEMPORARY|WEIGHT|FILTER|SELECT|SPLIT|SORT|USE|IF|COMPUTE|COUNT|RECODE|AUTORECODE|RANK|AGGREGATE|FLIP|CASESTOVARS|VARSTOCASES|VECTOR|LOOP|DO |ELSE|BREAK|COMMENT|TITLE|SUBTITLE|ADD FILES|MATCH FILES|LIST|DISPLAY)' { 'Veri yönetimi ve dönüştürme'; break }
        '^(GGRAPH|GRAPH|IGRAPH|XGRAPH|VGRAPH|PPLOT|SPCHART|ROC)' { 'Grafikler'; break }
        default { 'İstatistik prosedürleri' }
    }
}
$rows = foreach ($n in $spss) {
    $key = if ($alias.ContainsKey($n)) { $alias[$n] } else { $n }
    $state = if ($registered -contains $key -or $structural -contains $n) { if ($partial.ContainsKey($n)) { 'kısmi' } else { 'var' } } else { 'yok' }
    [pscustomobject]@{ Name = $n; Group = (Group-Of $n); State = $state; Note = $partial[$n] }
}
$have = @($rows | Where-Object State -ne 'yok')
$sb = [System.Text.StringBuilder]::new()
[void]$sb.AppendLine('# SPSS komut kapsamı')
[void]$sb.AppendLine()
[void]$sb.AppendLine("IBM SPSS Statistics 27'nin komut listesi (kurulumdaki ``syntax_xml`` klasöründeki $($spss.Count) komut adı) ile StatForge'un söz dizimi işlemcisinin karşılaştırması. Yalnızca komut adları karşılaştırıldı; bir komutun ""var"" olması tüm alt komutlarının desteklendiği anlamına gelmez, desteklenmeyen seçenekler çıktıda uyarı verir.")
[void]$sb.AppendLine()
[void]$sb.AppendLine("**Toplam:** $($have.Count) / $($spss.Count) komut ($([math]::Round(100 * $have.Count / $spss.Count))%). Bu belge ``tools/coverage`` betiğiyle yeniden üretilir.")
[void]$sb.AppendLine()
foreach ($g in ($rows | Group-Object Group | Sort-Object Name)) {
    $n = @($g.Group | Where-Object State -ne 'yok').Count
    [void]$sb.AppendLine("## $($g.Name) ($n / $($g.Count))")
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('| Komut | Durum | Not |')
    [void]$sb.AppendLine('|---|---|---|')
    foreach ($r in ($g.Group | Sort-Object @{ e = { $_.State -eq 'yok' } }, Name)) {
        $icon = switch ($r.State) { 'var' { '✅ var' } 'kısmi' { '🟡 kısmi' } default { '— yok' } }
        [void]$sb.AppendLine("| ``$($r.Name)`` | $icon | $($r.Note) |")
    }
    [void]$sb.AppendLine()
}
[System.IO.File]::WriteAllText($Out, $sb.ToString(), [System.Text.UTF8Encoding]::new($false))
"$($have.Count) / $($spss.Count)"
