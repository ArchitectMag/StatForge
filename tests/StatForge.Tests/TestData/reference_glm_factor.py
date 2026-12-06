"""Generates glm_factor.csv and prints reference values for UNIANOVA and FACTOR tests.

Reference values come from statsmodels (Type I/III ANOVA, sum-to-zero coding), scipy (Levene) and
factor_analyzer (KMO, Bartlett); varimax is optimized exactly; PCA and PAF follow the IBM SPSS
FACTOR algorithms (PAF: SMC start, convergence .001, 25 iterations).

usage: python reference_glm_factor.py glm_factor.csv
"""
import sys
import numpy as np, pandas as pd
from scipy import stats
import statsmodels.formula.api as smf
from statsmodels.stats.anova import anova_lm
from factor_analyzer.factor_analyzer import calculate_kmo, calculate_bartlett_sphericity
from scipy.optimize import minimize_scalar

rng = np.random.default_rng(7)
n = 150
A = rng.integers(1, 4, n)            # 3 levels, unbalanced
B = rng.integers(1, 3, n)            # 2 levels
x = np.round(rng.normal(10, 2, n), 2)
y = np.round(20 + 2.0 * (A == 2) + 4.0 * (A == 3) + 1.5 * (B == 2) + 2.5 * ((A == 3) & (B == 2)) + 0.8 * x + rng.normal(0, 3, n), 2)
f1 = rng.normal(0, 1, n); f2 = rng.normal(0, 1, n)
items = {}
for j, (l1, l2) in enumerate([(.8, .1), (.75, .2), (.7, 0), (.65, .15), (.1, .8), (.2, .7), (0, .75), (.15, .6)], 1):
    items[f"q{j}"] = np.round(3 + l1 * f1 + l2 * f2 + rng.normal(0, .6, n), 2)
df = pd.DataFrame(dict(id=np.arange(1, n + 1), A=A, B=B, x=x, y=y, **items))
df.to_csv(sys.argv[1], index=False)

out = {}
# ---- UNIANOVA y BY A B (full factorial, Type III) --------------------------------------------
m = smf.ols("y ~ C(A, Sum) * C(B, Sum)", df).fit()
a3 = anova_lm(m, typ=3)
out["ab_ss_int"] = a3.loc["Intercept", "sum_sq"]
out["ab_ss_A"] = a3.loc["C(A, Sum)", "sum_sq"]; out["ab_F_A"] = a3.loc["C(A, Sum)", "F"]
out["ab_ss_B"] = a3.loc["C(B, Sum)", "sum_sq"]; out["ab_F_B"] = a3.loc["C(B, Sum)", "F"]
out["ab_ss_AB"] = a3.loc["C(A, Sum):C(B, Sum)", "sum_sq"]; out["ab_F_AB"] = a3.loc["C(A, Sum):C(B, Sum)", "F"]
out["ab_ss_err"] = a3.loc["Residual", "sum_sq"]
out["ab_ss_model"] = m.ess; out["ab_r2"] = m.rsquared; out["ab_adjr2"] = m.rsquared_adj
out["ab_peta_A"] = out["ab_ss_A"] / (out["ab_ss_A"] + out["ab_ss_err"])
# Type I (sequential) for B after A
a1 = anova_lm(m, typ=1)
out["ab_ss1_A"] = a1.loc["C(A, Sum)", "sum_sq"]; out["ab_ss1_B"] = a1.loc["C(B, Sum)", "sum_sq"]
# Levene on the 6 cells
cells = [g.y.values for _, g in df.groupby(["A", "B"])]
out["lev_mean"] = stats.levene(*cells, center="mean").statistic
out["lev_median"] = stats.levene(*cells, center="median").statistic
# Estimated marginal means of A (equal weights over B)
cov = m.cov_params().values
EX = np.asarray(m.model.exog)
def emm(a):
    # Design rows of the two cells (A=a, B=1/2) taken from the fitted model's own design matrix.
    L = np.mean([EX[np.where((df.A == a) & (df.B == b))[0][0]] for b in (1, 2)], axis=0)
    return L @ m.params.values, np.sqrt(L @ cov @ L)
for a in (1, 2, 3):
    out[f"emm_A{a}"], out[f"emm_se_A{a}"] = emm(a)

# ---- UNIANOVA y BY A WITH x -----------------------------------------------------------------------
mc = smf.ols("y ~ x + C(A, Sum)", df).fit()
c3 = anova_lm(mc, typ=3)
out["cov_ss_x"] = c3.loc["x", "sum_sq"]; out["cov_F_x"] = c3.loc["x", "F"]
out["cov_ss_A"] = c3.loc["C(A, Sum)", "sum_sq"]; out["cov_ss_int"] = c3.loc["Intercept", "sum_sq"]
covc = mc.cov_params().values
xbar = df.x.mean()
for a in (1, 2, 3):
    L = np.asarray(mc.model.exog)[np.where(df.A == a)[0][0]].copy()
    L[list(mc.model.exog_names).index("x")] = xbar
    out[f"cemm_A{a}"] = L @ mc.params.values; out[f"cemm_se_A{a}"] = np.sqrt(L @ covc @ L)

# ---- FACTOR q1..q8 ---------------------------------------------------------------------------------
Q = df[[f"q{j}" for j in range(1, 9)]]
R = Q.corr().values
out["fa_det"] = np.linalg.det(R)
out["fa_kmo"] = calculate_kmo(Q)[1]
chi, p = calculate_bartlett_sphericity(Q); out["fa_bartlett"] = chi
vals, vecs = np.linalg.eigh(R); order = np.argsort(vals)[::-1]; vals, vecs = vals[order], vecs[:, order]
for j in range(3): out[f"fa_eig{j + 1}"] = vals[j]
L = vecs[:, :2] * np.sqrt(vals[:2])
L *= np.sign(L.sum(axis=0))
out["pc_load_q1_1"] = L[0, 0]; out["pc_load_q5_2"] = L[4, 1]
out["pc_comm_q1"] = (L[0] ** 2).sum()
# Varimax with Kaiser normalization. With two factors the rotation is a single angle, so the exact optimum is
# found directly (factor_analyzer's Rotator stops at a relative tolerance about 1e-5 short of it).
hk = np.sqrt((L ** 2).sum(axis=1)); An = L / hk[:, None]
def _rot(phi): return np.array([[np.cos(phi), -np.sin(phi)], [np.sin(phi), np.cos(phi)]])
def _vcrit(phi):
    q = (An @ _rot(phi)) ** 2
    return -((q ** 2).sum(0) - q.sum(0) ** 2 / len(q)).sum()
phi = minimize_scalar(_vcrit, bounds=(-np.pi / 4, np.pi / 4), method="bounded", options={"xatol": 1e-14}).x
Lr = (An @ _rot(phi)) * hk[:, None]
Lr *= np.sign(Lr.sum(axis=0))
out["vari_q1_1"] = Lr[0, 0]; out["vari_q1_2"] = Lr[0, 1]; out["vari_q5_2"] = Lr[4, 1]; out["vari_q5_1"] = Lr[4, 0]
out["vari_ssl1"] = (Lr[:, 0] ** 2).sum(); out["vari_ssl2"] = (Lr[:, 1] ** 2).sum()
# PAF
h = 1 - 1 / np.diag(np.linalg.inv(R))
out["paf_init_q1"] = h[0]
for it in range(25):
    Rr = R.copy(); np.fill_diagonal(Rr, h)
    w, V = np.linalg.eigh(Rr); o = np.argsort(w)[::-1]; w, V = w[o], V[:, o]
    Lp = V[:, :2] * np.sqrt(np.maximum(w[:2], 0))
    hn = (Lp ** 2).sum(axis=1)
    done = np.max(np.abs(hn - h)) < 0.001
    h = hn
    if done: break
Lp *= np.sign(Lp.sum(axis=0))
out["paf_iter"] = it + 1
out["paf_comm_q1"] = h[0]; out["paf_load_q1_1"] = Lp[0, 0]

for k, v in out.items():
    print(f"{k} = {v:.10g}")
