# SPSS komut kapsamı

IBM SPSS Statistics 27'nin komut listesi (kurulumdaki `syntax_xml` klasöründeki 328 komut adı) ile StatForge'un söz dizimi işlemcisinin karşılaştırması. Yalnızca komut adları karşılaştırıldı; bir komutun "var" olması tüm alt komutlarının desteklendiği anlamına gelmez, desteklenmeyen seçenekler çıktıda uyarı verir.

**Toplam:** 237 / 328 komut (72%). Bu belge `tools/coverage` betiğiyle yeniden üretilir.

## Bayes ve güç analizi (17 / 19)

| Komut | Durum | Not |
|---|---|---|
| `BAYES ANOVA` | ✅ var |  |
| `BAYES CORRELATION` | ✅ var |  |
| `BAYES INDEPENDENT` | ✅ var |  |
| `BAYES ONESAMPLE` | ✅ var |  |
| `BAYES REGRESSION` | ✅ var |  |
| `BAYES RELATED` | ✅ var |  |
| `POWER MEANS INDEPENDENT` | 🟡 kısmi | iki SD verilirse Welch yaklaşımı |
| `POWER MEANS ONESAMPLE` | ✅ var |  |
| `POWER MEANS RELATED` | ✅ var |  |
| `POWER ONEWAY ANOVA` | 🟡 kısmi | karşıtlık testleri yok |
| `POWER PARTIALCORR` | ✅ var |  |
| `POWER PEARSON ONESAMPLE` | ✅ var |  |
| `POWER PROPORTIONS INDEPENDENT` | ✅ var |  |
| `POWER PROPORTIONS ONESAMPLE` | ✅ var |  |
| `POWER PROPORTIONS RELATED` | 🟡 kısmi | VALUES biçimi SPSS belgesinden doğrulanamadı |
| `POWER SPEARMAN ONESAMPLE` | ✅ var |  |
| `POWER UNIVARIATE LINEAR` | 🟡 kısmi | MODEL=RANDOM yok |
| `BAYES LOGLINEAR` | — yok |  |
| `BAYES REPEATED` | — yok |  |

## Çıktı yönetimi (7 / 14)

| Komut | Durum | Not |
|---|---|---|
| `OUTPUT ACTIVATE` | ✅ var |  |
| `OUTPUT CLOSE` | ✅ var |  |
| `OUTPUT DISPLAY` | ✅ var |  |
| `OUTPUT EXPORT` | ✅ var |  |
| `OUTPUT NAME` | ✅ var |  |
| `OUTPUT NEW` | ✅ var |  |
| `OUTPUT SAVE` | ✅ var |  |
| `OMS` | — yok |  |
| `OMSEND` | — yok |  |
| `OMSINFO` | — yok |  |
| `OMSLOG` | — yok |  |
| `OUTPUT MODIFY` | — yok |  |
| `OUTPUT OPEN` | — yok |  |
| `PROCEDURE OUTPUT` | — yok |  |

## Dosya ve veri kümeleri (24 / 33)

| Komut | Durum | Not |
|---|---|---|
| `APPLY DICTIONARY` | ✅ var |  |
| `COMPARE DATASETS` | 🟡 kısmi | /SAVE yok |
| `DATA LIST` | 🟡 kısmi | FIXED, FREE, LIST |
| `DATAFILE ATTRIBUTE` | ✅ var |  |
| `DATASET ACTIVATE` | 🟡 kısmi | tek veri penceresi: etkin veri kümesi değiştirilir |
| `DATASET CLOSE` | ✅ var |  |
| `DATASET COPY` | ✅ var |  |
| `DATASET DECLARE` | ✅ var |  |
| `DATASET DISPLAY` | ✅ var |  |
| `DATASET NAME` | ✅ var |  |
| `EXPORT` | ✅ var |  |
| `FILE HANDLE` | ✅ var |  |
| `FILE LABEL` | ✅ var |  |
| `GET` | ✅ var |  |
| `GET DATA` | 🟡 kısmi | CSV ve Excel |
| `GET SAS` | ✅ var |  |
| `GET STATA` | ✅ var |  |
| `GET TRANSLATE` | ✅ var |  |
| `IMPORT` | ✅ var |  |
| `SAVE` | ✅ var |  |
| `SAVE CODEPAGE` | ✅ var |  |
| `SAVE TRANSLATE` | 🟡 kısmi | CSV, TAB, XLSX ve SAV; eski .xls, SAS/Stata ve veritabanları yok |
| `SYSFILE INFO` | ✅ var |  |
| `UPDATE` | 🟡 kısmi | /IN, /RENAME ve /MAP yok |
| `GET CAPTURE` | — yok |  |
| `GETCOGNOS` | — yok |  |
| `GETTM1` | — yok |  |
| `REPOSITORY ATTRIBUTES` | — yok |  |
| `REPOSITORY CONNECT` | — yok |  |
| `REPOSITORY COPY` | — yok |  |
| `SAVE DATA COLLECTION` | — yok |  |
| `SAVETM1` | — yok |  |
| `STAR JOIN` | — yok |  |

## Grafikler (4 / 9)

| Komut | Durum | Not |
|---|---|---|
| `GRAPH` | 🟡 kısmi | çubuk, çizgi, pasta, histogram, saçılım |
| `PPLOT` | 🟡 kısmi | NORMAL, EXPONENTIAL, UNIFORM, LOGISTIC, LAPLACE; dönüşüm yok |
| `ROC` | 🟡 kısmi | parametrik olmayan (FREE) standart hata |
| `ROC ANALYSIS` | ✅ var |  |
| `GGRAPH` | — yok |  |
| `IGRAPH` | — yok |  |
| `SPCHART` | — yok |  |
| `VGRAPH` | — yok |  |
| `XGRAPH` | — yok |  |

## İstatistik prosedürleri (58 / 73)

| Komut | Durum | Not |
|---|---|---|
| `2SLS` | 🟡 kısmi | ANOVA ikinci aşama regresyonundan; /APPLY yok |
| `ADD VALUE LABELS` | ✅ var |  |
| `ANOVA` | 🟡 kısmi | tek dizayn belirtimi; MCA ana etkiler modelinden |
| `BOOTSTRAP` | 🟡 kısmi | istatistikler ayrı "Bootstrap for …" tablolarında havuzlanır |
| `CATPCA` | ✅ var |  |
| `CATREG` | ✅ var |  |
| `CLEAR TRANSFORMATIONS` | ✅ var |  |
| `CLUSTER` | 🟡 kısmi | SEUCLID, EUCLID, BLOCK, CHEBYCHEV, COSINE, CORRELATION; buz saçağı grafiği yok |
| `CNLR` | 🟡 kısmi | yalnız tek parametreli sınırlar; CONSTRAINED FUNCTIONS, /LOSS ve /BOOTSTRAP yok |
| `CORRELATIONS` | ✅ var |  |
| `CORRESPONDENCE` | 🟡 kısmi | yalnız CHISQ ölçüsü ve vaka verisi; TABLE=ALL, /SUPPLEMENTARY, /EQUAL ve /OUTFILE yok |
| `COXREG` | 🟡 kısmi | ENTER ve gösterge karşıtlığı; zamana bağlı ortak değişken yok |
| `CREATE` | ✅ var |  |
| `CROSSTABS` | ✅ var |  |
| `CTABLES` | 🟡 kısmi | çoklu yanıt kümeleri, parantezli ifadeler, /SIGTEST, /COMPARETEST, /PCOMPUTE ve alt toplamlar yok |
| `CURVEFIT` | 🟡 kısmi | 11 model; /SAVE yok |
| `DERIVATIVES` | 🟡 kısmi | okunur ama kullanılmaz (türevler sayısal) |
| `DESCRIPTIVES` | ✅ var |  |
| `DISCRIMINANT` | 🟡 kısmi | doğrudan giriş (adımsal seçim yok) |
| `EXAMINE` | ✅ var |  |
| `FACTOR` | 🟡 kısmi | PC ve PAF; dik döndürmeler |
| `FLEISS MULTIRATER KAPPA` | ✅ var |  |
| `FREQUENCIES` | ✅ var |  |
| `GENLIN` | 🟡 kısmi | yalnız ana etkiler; /REPEATED (GEE), /EMMEANS, MULTINOMIAL ve TWEEDIE yok |
| `GENLOG` | 🟡 kısmi | /CSTRUCTURE, /GRESID, /GLOR, /PLOT ve /SAVE yok |
| `GLM` | 🟡 kısmi | tekrarlı ölçümler (WSFACTOR) yok; çok bağımlı değişkende /EMMEANS, /POSTHOC, /PLOT ve /SAVE yok |
| `HILOGLINEAR` | 🟡 kısmi | /CWEIGHT (yapısal sıfırlar) ve /PLOT yok |
| `KM` | 🟡 kısmi | /STRATA ve /SAVE yok |
| `LOGISTIC REGRESSION` | ✅ var |  |
| `LOGLINEAR` | 🟡 kısmi | /PLOT yok |
| `MANOVA` | 🟡 kısmi | tekrarlı ölçümler (WSFACTORS), /CONTRAST, /DISCRIM, /PCOMPS ve iç içe terimler yok |
| `MEANS` | ✅ var |  |
| `MIXED` | 🟡 kısmi | COVTYPE VC, ID, DIAG, CS, UN; /REPEATED, /EMMEANS, /TEST, iç içe terimler ve Kenward-Roger yok (Satterthwaite) |
| `MULT RESPONSE` | ✅ var |  |
| `MULTIPLE CORRESPONDENCE` | 🟡 kısmi | /CONFIGURATION, /OUTFILE ve BIPLOT, RESID, TRANS grafikleri yok |
| `NLR` | 🟡 kısmi | türevler sayısal; /LOSS, /BOOTSTRAP ve /OUTFILE yok |
| `NOMREG` | 🟡 kısmi | yalnız ana etkiler; adımsal yöntem yok |
| `NONPAR CORR` | ✅ var |  |
| `NPAR TESTS` | ✅ var |  |
| `NPTESTS` | 🟡 kısmi | WALD_WOLFOWITZ, MOSES, HODGES_LEHMAN, MARGINAL_HOMOGENEITY, POISSON testleri ve güven aralıkları yok |
| `OLAP CUBES` | 🟡 kısmi | /CREATE yok |
| `ONEWAY` | ✅ var |  |
| `PARTIAL CORR` | ✅ var |  |
| `PLUM` | 🟡 kısmi | yalnız ana etkiler; /SCALE yok |
| `PROBIT` | 🟡 kısmi | /NATRES yok |
| `PROPORTIONS` | ✅ var |  |
| `PROXIMITIES` | 🟡 kısmi | /MATRIX yok; aralık, sayım ve yaygın ikili ölçüler |
| `QUANTILE REGRESSION` | 🟡 kısmi | yalnız ana etkiler, REGWGT ve tahmin tabloları yok |
| `QUICK CLUSTER` | 🟡 kısmi | /INITIAL ve /FILE yok |
| `RATIO STATISTICS` | 🟡 kısmi | /OUTFILE yok, ağırlıklar yok sayılır |
| `REGRESSION` | ✅ var |  |
| `RELIABILITY` | ✅ var |  |
| `SUMMARIZE` | ✅ var |  |
| `SURVIVAL` | 🟡 kısmi | tek birinci derece faktör; Gehan testi gerçek sürelerle |
| `T-TEST` | ✅ var |  |
| `UNIANOVA` | 🟡 kısmi | Tip I/III KT |
| `VARCOMP` | 🟡 kısmi | /REGWGT, /OUTFILE, iç içe terimler yok; en çok 3000 vaka |
| `WLS` | 🟡 kısmi | /APPLY yok |
| `ALSCAL` | — yok |  |
| `ANACOR` | — yok |  |
| `CONJOINT` | — yok |  |
| `HOMALS` | — yok |  |
| `ORTHOPLAN` | — yok |  |
| `OVERALS` | — yok |  |
| `PLANCARDS` | — yok |  |
| `PLS` | — yok |  |
| `PREFSCAL` | — yok |  |
| `PRINCALS` | — yok |  |
| `PROXSCAL` | — yok |  |
| `REPORT` | — yok |  |
| `RESPONSE RATE` | — yok |  |
| `TABLES` | — yok |  |
| `VERIFY` | — yok |  |

## Karmaşık örneklem (Complex Samples) (10 / 10)

| Komut | Durum | Not |
|---|---|---|
| `CSCOXREG` | ✅ var |  |
| `CSDESCRIPTIVES` | ✅ var |  |
| `CSGLM` | ✅ var |  |
| `CSLOGISTIC` | ✅ var |  |
| `CSORDINAL` | ✅ var |  |
| `CSPLAN ANALYSIS` | ✅ var |  |
| `CSPLAN SAMPLE` | ✅ var |  |
| `CSPLAN VIEW` | ✅ var |  |
| `CSSELECT` | ✅ var |  |
| `CSTABULATE` | ✅ var |  |

## Program, oturum ve veri girişi (39 / 57)

| Komut | Durum | Not |
|---|---|---|
| `ADD DOCUMENT` | ✅ var |  |
| `BEGIN DATA` | ✅ var |  |
| `CD` | ✅ var |  |
| `DEFINE` | ✅ var |  |
| `DOCUMENT` | ✅ var |  |
| `DROP DOCUMENTS` | ✅ var |  |
| `ECHO` | ✅ var |  |
| `END CASE` | ✅ var |  |
| `END FILE` | ✅ var |  |
| `END FILE TYPE` | ✅ var |  |
| `END INPUT PROGRAM` | ✅ var |  |
| `ERASE` | ✅ var |  |
| `EXECUTE` | ✅ var |  |
| `FILE TYPE` | ✅ var |  |
| `FINISH` | ✅ var |  |
| `INCLUDE` | ✅ var |  |
| `INPUT PROGRAM` | ✅ var |  |
| `INSERT` | 🟡 kısmi | ERROR=CONTINUE |
| `INSERT EXEC` | ✅ var |  |
| `INSERT HIDDEN` | ✅ var |  |
| `LEAVE` | ✅ var |  |
| `N OF CASES` | ✅ var |  |
| `NEW FILE` | ✅ var |  |
| `NUMERIC` | ✅ var |  |
| `PRESERVE` | ✅ var |  |
| `PRINT` | 🟡 kısmi | biçim belirtimleri yok sayılır, değişkenin kendi biçimi kullanılır |
| `PRINT EJECT` | ✅ var |  |
| `PRINT FORMATS` | ✅ var |  |
| `PRINT SPACE` | ✅ var |  |
| `RECORD TYPE` | ✅ var |  |
| `REPEATING DATA` | ✅ var |  |
| `REREAD` | ✅ var |  |
| `RESTORE` | ✅ var |  |
| `SET` | 🟡 kısmi | SEED ve MXLOOPS uygulanır, diğerleri saklanır |
| `SHOW` | ✅ var |  |
| `STRING` | ✅ var |  |
| `WRITE` | 🟡 kısmi | biçim belirtimleri yok sayılır |
| `WRITE FORMATS` | ✅ var |  |
| `XSAVE` | ✅ var |  |
| `BEGIN EXPR` | — yok |  |
| `BEGIN GPL` | — yok |  |
| `BEGIN GRAPHSRV` | — yok |  |
| `BEGIN PROGRAM` | — yok |  |
| `CACHE` | — yok |  |
| `END EXPR` | — yok |  |
| `END MATRIX` | — yok |  |
| `END PROGRAM` | — yok |  |
| `EXTENSION` | — yok |  |
| `HOST` | — yok |  |
| `KEYED DATA LIST` | — yok |  |
| `MATRIX` | — yok |  |
| `MATRIX DATA` | — yok |  |
| `MCONVERT` | — yok |  |
| `PERMISSIONS` | — yok |  |
| `POINT` | — yok |  |
| `SCRIPT` | — yok |  |
| `TDISPLAY` | — yok |  |

## Veri madenciliği, sinir ağları, modeller (9 / 34)

| Komut | Durum | Not |
|---|---|---|
| `GENLINMIXED` | ✅ var |  |
| `KNN` | ✅ var |  |
| `LINEAR` | ✅ var |  |
| `MLP` | ✅ var |  |
| `MODEL PROGRAM` | 🟡 kısmi | yalnız COMPUTE ve IF |
| `NAIVEBAYES` | ✅ var |  |
| `RBF` | ✅ var |  |
| `TREE` | ✅ var |  |
| `TWOSTEP CLUSTER` | ✅ var |  |
| `ADP` | — yok |  |
| `AIM` | — yok |  |
| `DETECTANOMALY` | — yok |  |
| `DMCLUSTER` | — yok |  |
| `DMLOGISTIC` | — yok |  |
| `DMROC` | — yok |  |
| `DMTABLES` | — yok |  |
| `DMTREE` | — yok |  |
| `MODEL CLOSE` | — yok |  |
| `MODEL HANDLE` | — yok |  |
| `MODEL LIST` | — yok |  |
| `MODEL NAME` | — yok |  |
| `OPTIMAL BINNING` | — yok |  |
| `READ MODEL` | — yok |  |
| `SAVE MODEL` | — yok |  |
| `SELECTPRED` | — yok |  |
| `SIMPLAN CREATE` | — yok |  |
| `SIMPLAN VIEW` | — yok |  |
| `SIMRUN` | — yok |  |
| `SPATIAL ASSOCIATION RULES` | — yok |  |
| `SPATIAL MAPSPEC` | — yok |  |
| `TMS BEGIN` | — yok |  |
| `TMS END` | — yok |  |
| `TMS IMPORT` | — yok |  |
| `TMS MERGE` | — yok |  |

## Veri yönetimi ve dönüştürme (55 / 56)

| Komut | Durum | Not |
|---|---|---|
| `ADD FILES` | 🟡 kısmi | tek veri kümesi modeli: /FILE=* ve dosyalar |
| `AGGREGATE` | ✅ var |  |
| `ALTER TYPE` | ✅ var |  |
| `AUTORECODE` | ✅ var |  |
| `BREAK` | ✅ var |  |
| `CASESTOVARS` | ✅ var |  |
| `CODEBOOK` | 🟡 kısmi | ayrılmış öznitelikler yok |
| `COMMENT` | ✅ var |  |
| `COMPUTE` | ✅ var |  |
| `COUNT` | ✅ var |  |
| `DELETE VARIABLES` | ✅ var |  |
| `DISPLAY` | 🟡 kısmi | DICTIONARY / VARIABLES |
| `DO IF` | ✅ var |  |
| `DO REPEAT` | ✅ var |  |
| `ELSE` | ✅ var |  |
| `ELSE IF` | ✅ var |  |
| `END IF` | ✅ var |  |
| `END LOOP` | ✅ var |  |
| `END REPEAT` | ✅ var |  |
| `FILTER` | ✅ var |  |
| `FLIP` | ✅ var |  |
| `FORMATS` | ✅ var |  |
| `IF` | ✅ var |  |
| `LIST` | ✅ var |  |
| `LOOP` | ✅ var |  |
| `MATCH FILES` | 🟡 kısmi | tek veri kümesi modeli: /FILE=* ve dosyalar |
| `MISSING VALUES` | ✅ var |  |
| `MRSETS` | ✅ var |  |
| `MULTIPLE IMPUTATION` | ✅ var |  |
| `MVA` | 🟡 kısmi | /CROSSTAB, /DPATTERN, /MPATTERN, /REGRESSION ve EM OUTFILE yok; EM yalnız normal dağılım |
| `RANK` | ✅ var |  |
| `RECODE` | ✅ var |  |
| `RENAME VARIABLES` | ✅ var |  |
| `RMV` | ✅ var |  |
| `SAMPLE` | ✅ var |  |
| `SELECT IF` | ✅ var |  |
| `SHIFT VALUES` | ✅ var |  |
| `SORT CASES` | ✅ var |  |
| `SORT VARIABLES` | ✅ var |  |
| `SPLIT FILE` | ✅ var |  |
| `SUBTITLE` | ✅ var |  |
| `TEMPORARY` | ✅ var |  |
| `TITLE` | ✅ var |  |
| `USE` | ✅ var |  |
| `VALUE LABELS` | ✅ var |  |
| `VARIABLE ALIGNMENT` | ✅ var |  |
| `VARIABLE ATTRIBUTE` | ✅ var |  |
| `VARIABLE LABELS` | ✅ var |  |
| `VARIABLE LEVEL` | ✅ var |  |
| `VARIABLE ROLE` | ✅ var |  |
| `VARIABLE WIDTH` | ✅ var |  |
| `VARSTOCASES` | ✅ var |  |
| `VECTOR` | ✅ var |  |
| `WEIGHT` | ✅ var |  |
| `WEIGHTED KAPPA` | ✅ var |  |
| `VALIDATEDATA` | — yok |  |

## Zaman serileri ve tahmin (14 / 23)

| Komut | Durum | Not |
|---|---|---|
| `ACF` | 🟡 kısmi | /SEASONAL ve /APPLY yok |
| `AREG` | ✅ var |  |
| `ARIMA` | ✅ var |  |
| `CASEPLOT` | 🟡 kısmi | /APPLY ve /MARK yok |
| `CCF` | 🟡 kısmi | /SEASONAL ve /APPLY yok |
| `DATE` | 🟡 kısmi | MONTH DAY için takvim günleri yok |
| `EXSMOOTH` | ✅ var |  |
| `FIT` | ✅ var |  |
| `PACF` | 🟡 kısmi | /SEASONAL ve /APPLY yok |
| `PREDICT` | ✅ var |  |
| `SEASON` | 🟡 kısmi | /APPLY yok, STC uç noktaları yaklaşık |
| `TSET` | ✅ var |  |
| `TSHOW` | ✅ var |  |
| `TSPLOT` | 🟡 kısmi | /APPLY ve /MARK yok |
| `CLEAR TIME PROGRAM` | — yok |  |
| `SPATIAL TEMPORAL PREDICTION` | — yok |  |
| `SPECTRA` | — yok |  |
| `TCM ANALYSIS` | — yok |  |
| `TCM APPLY` | — yok |  |
| `TCM MODEL` | — yok |  |
| `TIME PROGRAM` | — yok |  |
| `TSAPPLY` | — yok |  |
| `TSMODEL` | — yok |  |

