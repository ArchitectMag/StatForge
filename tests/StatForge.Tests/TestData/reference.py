import numpy as np, pandas as pd, sys
from scipy import stats
import statsmodels.api as sm
rng = np.random.default_rng(42)
n = 60
grp = np.repeat([1,2], 30)
g3 = np.tile([1,2,3], 20)
s1 = np.round(rng.normal(50, 10, n) + (grp-1)*4, 1)
s2 = np.round(s1*0.6 + rng.normal(20, 6, n), 1)
s3 = np.round(rng.normal(30, 5, n) + g3*1.5, 1)
sex = np.where(rng.random(n) < 0.5, 'M', 'F')
lin = -8 + 0.12*s1 + 0.05*s2
y = (rng.random(n) < 1/(1+np.exp(-lin))).astype(int)
cat = rng.integers(1, 4, n)
df = pd.DataFrame(dict(id=np.arange(1,n+1), grp=grp, g3=g3, s1=s1, s2=s2, s3=s3, sex=sex, y=y, cat=cat))
df.to_csv(sys.argv[1], index=False)
out = {}
a, b = df.s1[df.grp==1], df.s1[df.grp==2]
t = stats.ttest_ind(a, b); out['ind_t'] = t.statistic; out['ind_p'] = t.pvalue
tw = stats.ttest_ind(a, b, equal_var=False); out['welch_t'] = tw.statistic
lev = stats.levene(a, b, center='mean'); out['levene_F'] = lev.statistic
t1 = stats.ttest_1samp(df.s1, 50); out['one_t'] = t1.statistic
tp = stats.ttest_rel(df.s1, df.s2); out['paired_t'] = tp.statistic
f = stats.f_oneway(*[df.s3[df.g3==k] for k in (1,2,3)]); out['anova_F'] = f.statistic; out['anova_p'] = f.pvalue
r = stats.pearsonr(df.s1, df.s2); out['pearson_r'] = r.statistic
rs = stats.spearmanr(df.s1, df.s2); out['spearman'] = rs.statistic
kt = stats.kendalltau(df.s1, df.s2); out['kendall'] = kt.statistic
ct = pd.crosstab(df.sex, df.cat); chi = stats.chi2_contingency(ct, correction=False); out['chisq'] = chi.statistic
mw = stats.mannwhitneyu(a, b, method='asymptotic', use_continuity=False); out['mw_U'] = min(mw.statistic, len(a)*len(b)-mw.statistic)
kw = stats.kruskal(*[df.s3[df.g3==k] for k in (1,2,3)]); out['kw_H'] = kw.statistic
X = sm.add_constant(df[['s1','s3']]); m = sm.OLS(df.s2, X).fit()
out['ols_b1'] = m.params['s1']; out['ols_se1'] = m.bse['s1']; out['ols_r2'] = m.rsquared; out['ols_F'] = m.fvalue
lg = sm.Logit(df.y, sm.add_constant(df[['s1','s2']])).fit(disp=0)
out['logit_b1'] = lg.params['s1']; out['logit_m2ll'] = -2*lg.llf
items = df[['s1','s2','s3']]; k=3
out['alpha'] = k/(k-1)*(1 - items.var(ddof=1).sum()/items.sum(axis=1).var(ddof=1))
sk = stats.skew(df.s1, bias=False); out['skew'] = sk
ku = stats.kurtosis(df.s1, bias=False); out['kurt'] = ku
sw = stats.shapiro(df.s1); out['sw_W'] = sw.statistic
fr = stats.friedmanchisquare(df.s1, df.s2, df.s3); out['friedman'] = fr.statistic
wil = stats.wilcoxon(df.s1, df.s2, correction=False, method='approx'); 
d = df.s2-df.s1; d = d[d!=0]; rk = stats.rankdata(abs(d)); npos = rk[d>0].sum(); nneg = rk[d<0].sum(); nn=len(d)
_, tc = np.unique(abs(d), return_counts=True); ties = (tc**3 - tc).sum()
z = (min(npos,nneg) - nn*(nn+1)/4)/np.sqrt(nn*(nn+1)*(2*nn+1)/24 - ties/48); out['wilcoxon_z'] = z  # SPSS applies the tie correction
for k_, v in out.items(): print(f'{k_}={v:.10g}')
