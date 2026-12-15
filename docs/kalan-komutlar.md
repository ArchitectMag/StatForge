# Kalan SPSS komutları — öncelik sırası

SPSS 27'de olup StatForge'da henüz olmayan komutlar, en çok ihtiyaç duyulandan en aza doğru. Sıralama; komutun
günlük analizde ne kadar sık kullanıldığına, menüden ulaşılan bir özellik olup olmadığına ve başka komutların ona
dayanıp dayanmadığına göre yapıldı. Her satır bir sürüm grubudur; gruplar sırayla yapılıp yayımlanır.

| Sıra | Grup | Komutlar | Not |
|---|---|---|---|
| 1 | Çıktı ve söz dizimi iş akışı | OUTPUT NEW, OUTPUT NAME, OUTPUT ACTIVATE, OUTPUT CLOSE, OUTPUT DISPLAY, OUTPUT EXPORT, OUTPUT SAVE, FILE HANDLE, INSERT HIDDEN, INSERT EXEC | ✅ 0.16.0 |
| 2 | Veri içe/dışa aktarma | GET STATA, GET SAS, GET TRANSLATE, IMPORT, EXPORT, SAVE CODEPAGE | ✅ 0.17.0 |
| 3 | Makro ve giriş programları | DEFINE–!ENDDEFINE, INPUT PROGRAM, END INPUT PROGRAM, END CASE, END FILE, LEAVE, REREAD, FILE TYPE, RECORD TYPE, END FILE TYPE, REPEATING DATA | ✅ 0.18.0 (LEAVE yalnızca INPUT PROGRAM içinde) |
| 4 | Sinir ağları | MLP, RBF | ✅ 0.19.0 (tek bağımlı değişken; /PLOT ve OUTFILE yok) |
| 5 | Genelleştirilmiş doğrusal karma modeller | GENLINMIXED | ✅ 0.20.0 (pseudo-likelihood; çok kategorili/sıralı hedef, negatif binom, tekrarlı ölçüm kovaryansı ve EMMEANS karşılaştırmaları yok) |
| 6 | Karmaşık örneklem I | CSPLAN, CSSELECT, CSDESCRIPTIVES, CSTABULATE | ✅ 0.21.0 (Taylor doğrusallaştırması; UNEQUAL_WOR tahmini, ortak olasılık dosyası ve Chromy seçimi yok) |
| 7 | Karmaşık örneklem II | CSGLM, CSLOGISTIC, CSORDINAL, CSCOXREG | ✅ 0.22.0 (sözde-olabilirlik + sandviç varyans; iç içe etkiler, NONPARALLEL, OUTFILE, Cox taban fonksiyonu/grafikleri ve TESTASSUMPTIONS yok) |
| 8 | Log-doğrusal ve uyum | LOGLINEAR, MULTIPLE CORRESPONDENCE, BOOTSTRAP | ✅ 0.23.0 (LOGLINEAR /PLOT yok; MCA /CONFIGURATION, /OUTFILE ve BIPLOT/RESID/TRANS grafikleri yok; BOOTSTRAP sonuçları ayrı tablolarda) |
| 9 | Grafikler | GGRAPH (GPL alt kümesi), BEGIN GPL / END GPL, SPCHART | Grafik Oluşturucu söz dizimi |
| 10 | Matris dili | MATRIX–END MATRIX, MATRIX DATA, MCONVERT | |
| 11 | Zaman serisi modelleyici | TSMODEL, TSAPPLY, SPECTRA | |
| 12 | Veri hazırlama | OPTIMAL BINNING, ADP, SELECTPRED, DETECTANOMALY, VALIDATEDATA | |
| 13 | Çıktı yönetim sistemi ve raporlar | OMS, OMSEND, OMSINFO, OMSLOG, OUTPUT MODIFY, REPORT, TABLES, PROCEDURE OUTPUT | |
| 14 | Ölçekleme | PROXSCAL, ALSCAL, PREFSCAL, OVERALS, PRINCALS, ANACOR, HOMALS | |
| 15 | Deney tasarımı ve diğer | CONJOINT, ORTHOPLAN, PLANCARDS, BAYES LOGLINEAR, BAYES REPEATED, PLS, RESPONSE RATE, VERIFY | |
| 16 | Seyrek kullanılanlar | TCM ANALYSIS/APPLY/MODEL, TIME PROGRAM, CLEAR TIME PROGRAM, SIMPLAN CREATE/VIEW, SIMRUN, MODEL CLOSE/HANDLE/LIST/NAME, READ MODEL, SAVE MODEL, TMS BEGIN/END/IMPORT/MERGE, SPATIAL ASSOCIATION RULES, SPATIAL MAPSPEC, SPATIAL TEMPORAL PREDICTION, IGRAPH, VGRAPH, XGRAPH, POINT, KEYED DATA LIST, BEGIN EXPR/END EXPR, BEGIN GRAPHSRV, CACHE, TDISPLAY, OUTPUT OPEN, STAR JOIN | Modeler/eklenti özellikleri, eski grafik komutları |
| — | Kapsam dışı | GETCOGNOS, GETTM1, SAVETM1, REPOSITORY ATTRIBUTES/CONNECT/COPY, GET CAPTURE, SAVE DATA COLLECTION, BEGIN PROGRAM/END PROGRAM, SCRIPT, HOST, EXTENSION, PERMISSIONS, AIM, DMCLUSTER, DMLOGISTIC, DMROC, DMTABLES, DMTREE | IBM sunucuları, Python/R eklentileri veya kabuk komutu gerektirir |
