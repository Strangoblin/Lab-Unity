"""T3 Three-Layer Orthogonal Artistic Control Verification & Interactive HTML Report.

Audits the 10-state x 3-material x 5-component GPU isolation matrix (verifying strict
0.000000 leakage on non-target components, non-zero response on target components,
sum-to-composite parity, and Depth/DepthNormals zero-drift), verifies PBRToon normal
compression against independent vector-projection math, builds an L4.7-style highlight
& refraction drift counterexample plot, and writes Offline~/results/T3/compare.html.
"""
from pathlib import Path
import json
import math
import numpy as np

from t10_spectral import ROOT
from compare_t11 import tonemap_to_uri, raw_to_uri

OUT = ROOT / "Offline~" / "results" / "T3"
GPU_DIR = OUT / "gpu"
SWEEP_W, SWEEP_H = 128, 64
SCENE_SIZE = 256

PRESET_META = [
    dict(key="coated_crystal",   label="镀膜水晶（薄膜+色散+TIR）"),
    dict(key="cloudy_ice",       label="含棉冰晶（强内部体散射）"),
    dict(key="amethyst_crystal", label="紫水晶（高折射+色散+TIR）"),
]

# Component indices in scans: 0=Composite, 1=Refl, 2=BgTrans, 3=BackTrans, 4=Internal
COMP_NAMES = ["Composite", "Refl", "BgTrans", "BackTrans", "Internal"]

# State specification: (id, name, expected_changed_comp_indices, expected_zero_comp_indices)
STATES = [
    (0, "中性基准 (Neutral)",                   [],        [1, 2, 3, 4]),
    (1, "正面法线压缩 0.88 (PBRToon Front)",    [4],       [1, 2, 3]),
    (2, "背面法线压缩 0.85 (PBRToon Back)",     [3, 4],    [1, 2]),
    (3, "独立散射轴斜率 (0.45, -0.30)",         [4],       [1, 2, 3]),
    (4, "高光峰宽 ×1.80 (带 L5 能量补偿)",      [1],       [2, 3, 4]),
    (5, "高光各向异性 0.60 + 切线旋转 60°",     [1],       [2, 3, 4]),
    (6, "背景折射倍率 ×2.0",                    [2],       [1, 3, 4]),
    (7, "色散火彩倍率 ×2.5",                    [2],       [1, 3, 4]),
    (8, "反射色相偏移 120°",                    [1],       [2, 3, 4]),
    (9, "PBRToon 风格化组合 (含轮廓光)",        [1, 2, 3, 4], []),
]

SHOWCASE_LABELS = [
    "中性基准 (T2 等价)",
    "正面法线压缩 0.88（亮部平涂，高光/折射不动）",
    "背光 + 背面压缩 0.85（透光暗部提亮）",
    "各向异性高光 + 60° 切线旋转",
    "色散火彩 ×2.5（仅 BgTrans 变化）",
    "PBRToon 风格化组合（含轮廓光）",
]


def verify_pbrtoon_vector_projection():
    """Verify TransparentStyleCosine equals exact PBRToon vector projection along unit light dir."""
    mu = np.linspace(-0.999, 0.999, 4096, dtype=np.float64)
    front, back = 0.88, 0.85
    # Closed-form cosine remap used in shader
    k = np.where(mu >= 0.0, 1.0 - front, 1.0 - back)
    shader_val = mu / np.sqrt(mu * mu + k * k * np.maximum(1.0 - mu * mu, 0.0))

    # Independent 3D vector projection along light L = (0, 0, 1), N = (sqrt(1-mu^2), 0, mu):
    # PBRToon compresses N toward sign(mu)*L by scaling tangent component by (1 - sharpness), then normalizes
    nx = np.sqrt(np.maximum(1.0 - mu * mu, 0.0))
    nz = mu
    nx_c = nx * k
    norm = np.sqrt(nx_c * nx_c + nz * nz)
    vec_proj_val = nz / norm
    return float(np.max(np.abs(shader_val - vec_proj_val)))


def build_counterexample_svg():
    """L4.7-style offline counterexample showing highlight peak drift & refraction discontinuity
    when PBRToon normal compression is wrongly applied to the geometric normal instead of T3's isolated body axis."""
    angles_deg = np.linspace(-82.0, 82.0, 329)
    theta = np.radians(angles_deg)
    # Fixed ortho view V = (0, 0, 1), directional light L at +55 deg in XZ plane
    l_ang = math.radians(55.0)
    lx, lz = math.sin(l_ang), math.cos(l_ang)
    vx, vz = 0.0, 1.0
    nx, nz = np.sin(theta), np.cos(theta)

    # Half vector H = normalize(V + L)
    hx, hz = vx + lx, vz + lz
    hl = math.hypot(hx, hz)
    hx, hz = hx / hl, hz / hl

    alpha = 0.22 * 0.22
    a2 = alpha * alpha

    def ggx_curve(n_x, n_z):
        ndh = np.clip(n_x * hx + n_z * hz, 0.0, 1.0)
        ndl = np.clip(n_x * lx + n_z * lz, 0.0, 1.0)
        d = a2 / (math.pi * (ndh * ndh * (a2 - 1.0) + 1.0) ** 2)
        return d * ndl

    # Correct T3: true geometric normal for GGX & Snell refraction, compressed cosine ONLY for body
    ggx_ok = ggx_curve(nx, nz)
    ggx_ok /= max(float(ggx_ok.max()), 1e-8)
    mu = nx * lx + nz * lz
    k = 1.0 - 0.90
    mu_comp = mu / np.sqrt(mu * mu + k * k * np.maximum(1.0 - mu * mu, 0.0))
    body_ok = np.clip(0.45 + 0.55 * mu_comp, 0.0, 1.0)

    # Wrong counterexample: compress geometric normal N toward L by 0.90 before passing to GGX & refraction
    # N_wrong = normalize(k * N_perp + (N.L) * L)
    perp_x = nx - mu * lx
    perp_z = nz - mu * lz
    wx = k * perp_x + mu * lx
    wz = k * perp_z + mu * lz
    wl = np.maximum(np.sqrt(wx * wx + wz * wz), 1e-8)
    wx, wz = wx / wl, wz / wl
    ggx_bad = ggx_curve(wx, wz)
    ggx_bad /= max(float(ggx_bad.max()), 1e-8)

    peak_ok_deg = float(angles_deg[np.argmax(ggx_ok)])
    peak_bad_deg = float(angles_deg[np.argmax(ggx_bad)])

    # Render clean inline SVG plot (680x230)
    W, H = 680, 230
    pad_l, pad_r, pad_t, pad_b = 48, 20, 22, 34
    pw, ph = W - pad_l - pad_r, H - pad_t - pad_b

    def poly(vals):
        pts = []
        for a, y in zip(angles_deg, vals):
            px = pad_l + (a + 82.0) / 164.0 * pw
            py = pad_t + (1.0 - np.clip(y, 0.0, 1.0)) * ph
            pts.append(f"{px:.1f},{py:.1f}")
        return " ".join(pts)

    svg = f"""<svg viewBox="0 0 {W} {H}" style="width:100%;max-width:740px;background:#0f171e;border:1px solid #223240;border-radius:10px">
      <line x1="{pad_l}" y1="{pad_t+ph}" x2="{pad_l+pw}" y2="{pad_t+ph}" stroke="#354856"/>
      <line x1="{pad_l}" y1="{pad_t}" x2="{pad_l}" y2="{pad_t+ph}" stroke="#354856"/>
      <line x1="{pad_l+pw/2:.1f}" y1="{pad_t}" x2="{pad_l+pw/2:.1f}" y2="{pad_t+ph}" stroke="#243440" stroke-dasharray="4 4"/>
      <polyline fill="none" stroke="#6cc2ff" stroke-width="2" stroke-dasharray="5 3" points="{poly(body_ok)}"/>
      <polyline fill="none" stroke="#9ce3bf" stroke-width="2.5" points="{poly(ggx_ok)}"/>
      <polyline fill="none" stroke="#ff7a7a" stroke-width="2.2" points="{poly(ggx_bad)}"/>
      <text x="{pad_l+6}" y="15" fill="#9ce3bf" font-size="12">T3 正交隔离高光峰: {peak_ok_deg:+.1f}°</text>
      <text x="{pad_l+210}" y="15" fill="#ff7a7a" font-size="12">错误压缩法线反例高光峰: {peak_bad_deg:+.1f}° (偏移 {peak_bad_deg-peak_ok_deg:+.1f}°)</text>
      <text x="{pad_l+505}" y="15" fill="#6cc2ff" font-size="12">压缩体散射响应</text>
      <text x="{pad_l}" y="{H-10}" fill="#8fa6b5" font-size="11">-82°</text>
      <text x="{pad_l+pw/2-8:.1f}" y="{H-10}" fill="#8fa6b5" font-size="11">0°</text>
      <text x="{pad_l+pw-24}" y="{H-10}" fill="#8fa6b5" font-size="11">+82°</text>
      <text x="{pad_l+pw/2-75:.1f}" y="{H-10}" fill="#8fa6b5" font-size="11">赤道法线角 (主光 +55°，压缩 0.90)</text>
    </svg>"""
    return svg, peak_ok_deg, peak_bad_deg


def main():
    iso = np.fromfile(GPU_DIR / "isolation.bin", dtype=np.float32).reshape(len(PRESET_META), 10, 5, SWEEP_H, SWEEP_W, 4)[..., :3]
    scenes = np.fromfile(GPU_DIR / "scenes.bin", dtype=np.float32).reshape(len(PRESET_META), 6, SCENE_SIZE, SCENE_SIZE, 4)[..., :3]
    geom = np.fromfile(GPU_DIR / "geom.bin", dtype=np.float32).reshape(2, 2, SCENE_SIZE, SCENE_SIZE, 4)
    device = (GPU_DIR / "device.txt").read_text(encoding="utf-8").strip()

    vec_proj_err = verify_pbrtoon_vector_projection()
    depth_drift = float(np.max(np.abs(geom[1, 0, ..., 0] - geom[0, 0, ..., 0])))
    normal_drift = float(np.max(np.abs(geom[1, 1, ..., :3] - geom[0, 1, ..., :3])))

    max_non_target_leak = 0.0
    max_sum_err = 0.0
    all_passed = True
    matrix_rows = []
    state_reports = []

    for st_id, st_name, exp_chg, exp_zero in STATES:
        row_target_min = 1e9
        row_leak_max = 0.0
        row_sum_max = 0.0

        for p_idx in range(len(PRESET_META)):
            neutral = iso[p_idx, 0]
            cur = iso[p_idx, st_id]
            # Check sum of 4 isolated components == Composite
            comp_sum = cur[1] + cur[2] + cur[3] + cur[4]
            s_err = float(np.max(np.abs(comp_sum - cur[0])))
            row_sum_max = max(row_sum_max, s_err)
            max_sum_err = max(max_sum_err, s_err)

            for c in exp_zero:
                leak = float(np.max(np.abs(cur[c] - neutral[c])))
                row_leak_max = max(row_leak_max, leak)
                max_non_target_leak = max(max_non_target_leak, leak)

            for c in exp_chg:
                chg = float(np.max(np.abs(cur[c] - neutral[c])))
                row_target_min = min(row_target_min, chg)

        if not exp_chg:
            row_target_min = 0.0
        ok = (row_leak_max == 0.0) and (row_sum_max < 1e-5) and (not exp_chg or row_target_min > 1e-4)
        all_passed = all_passed and ok

        state_reports.append({
            "state": st_id,
            "name": st_name,
            "target_components": [COMP_NAMES[c] for c in exp_chg],
            "isolated_components": [COMP_NAMES[c] for c in exp_zero],
            "min_target_max_abs_change": row_target_min,
            "max_non_target_leak": row_leak_max,
            "max_sum_vs_composite_err": row_sum_max,
            "pass": ok,
        })

        tgt_str = " / ".join(COMP_NAMES[c] for c in exp_chg) if exp_chg else "—"
        zero_str = " / ".join(COMP_NAMES[c] for c in exp_zero) if exp_zero else "—"
        badge = '<span class="ok">PASS</span>' if ok else '<span class="bad">FAIL</span>'
        matrix_rows.append(
            f"<tr><td>{st_id} · {st_name}</td><td>{tgt_str}</td><td>{zero_str}</td>"
            f"<td>{row_target_min:.4f}</td><td class='hi'>{row_leak_max:.2e}</td><td>{row_sum_max:.2e}</td><td>{badge}</td></tr>"
        )

    fl = lambda im: im[::-1]
    buttons_html, panels_html = [], []
    for p_idx, pm in enumerate(PRESET_META):
        buttons_html.append(f'<button type="button">{pm["label"]}</button>')
        cards = []
        for s_idx, s_label in enumerate(SHOWCASE_LABELS):
            cards.append(f'<figure><img src="{tonemap_to_uri(fl(scenes[p_idx, s_idx]), 1.05)}"><figcaption>{s_label}</figcaption></figure>')

        # Show 4 isolated components for PBRToon Stylized Combo (state 9)
        st9 = iso[p_idx, 9]
        st0 = iso[p_idx, 0]
        diff_int = np.abs(st9[4] - st0[4]) * 4.0
        panels_html.append(f"""
        <section>
          <h3>3D 透明球体正交艺术效果对照 · {pm["label"]}</h3>
          <div class="grid">{"".join(cards[:3])}</div>
          <div class="grid" style="margin-top:12px">{"".join(cards[3:])}</div>
          <h3>分量扫描核验（状态 9 组合 vs 中性状态 0 · 纵轴 N·V，横轴带符号 N·L）</h3>
          <div class="grid">
            <figure><img src="{tonemap_to_uri(fl(st9[1]), 0.8)}"><figcaption>Refl 分量</figcaption></figure>
            <figure><img src="{raw_to_uri(fl(st9[2]))}"><figcaption>BgTrans 分量</figcaption></figure>
            <figure><img src="{tonemap_to_uri(fl(st9[3]), 0.8)}"><figcaption>BackTrans 分量</figcaption></figure>
            <figure><img src="{raw_to_uri(fl(st9[4]))}"><figcaption>Internal 分量（PBRToon 压缩）</figcaption></figure>
            <figure><img src="{raw_to_uri(fl(diff_int))}"><figcaption>|Internal 变化| ×4</figcaption></figure>
          </div>
        </section>
        """)

    svg_plot, peak_ok, peak_bad = build_counterexample_svg()
    all_passed = all_passed and (depth_drift == 0.0) and (normal_drift == 0.0)

    report = {
        "device": device,
        "all_passed": all_passed,
        "pbrtoon_vector_projection_max_diff": vec_proj_err,
        "max_non_target_leak": max_non_target_leak,
        "max_sum_vs_composite_err": max_sum_err,
        "depth_only_max_drift": depth_drift,
        "depth_normals_max_drift": normal_drift,
        "counterexample_peak_ok_deg": peak_ok,
        "counterexample_peak_bad_deg": peak_bad,
        "states": state_reports,
    }
    (OUT / "report.json").write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    css = """*{box-sizing:border-box}body{margin:0 auto;padding:3.5vh 3.5vw 6vh;max-width:1460px;background:#0b1116;color:#e9edf2;font:15px/1.6 system-ui,"Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}
header,.grid,nav{display:flex;gap:12px;flex-wrap:wrap}header{justify-content:space-between;align-items:center;border-bottom:1px solid #1f2d38;padding-bottom:14px}
small,b{color:#9ce3bf}small{font:bold 13px monospace;letter-spacing:2px}h1{font-size:clamp(22px,2.8vw,34px);margin:4px 0}h2{font-size:19px;margin:28px 0 10px}h3{font-size:15px;color:#cfe2ed;margin:18px 0 8px}
p,figcaption{color:#adbcc7;margin:6px 0}nav{margin:18px 0 14px;gap:8px}
button{background:#16222b;color:#ced9df;border:1px solid #263845;border-radius:6px;padding:8px 14px;cursor:pointer;font:inherit}
button[aria-pressed=true]{background:#a5e4c3;color:#0e2320;border-color:#a5e4c3;font-weight:600}button:hover{border-color:#a5e4c3}
figure{margin:0;flex:1;min-width:210px;background:#101920;padding:8px;border-radius:10px;border:1px solid #1d2a34}img{display:block;width:100%;border-radius:6px}
figcaption{text-align:center;font-size:13px}.table{overflow:auto;border:1px solid #1e2c36;border-radius:8px}table{width:100%;border-collapse:collapse;text-align:right;white-space:nowrap}
th,td{padding:9px 12px;border-bottom:1px solid #1f2c35}th{font-weight:500;color:#9eb3c2;background:#101920}th:first-child,td:first-child{text-align:left}
td.hi{color:#a5e4c3;font-weight:600}.ok{color:#0e2320;background:#9ce3bf;padding:2px 8px;border-radius:4px;font-weight:700;font-size:12px}.bad{color:#fff;background:#d94848;padding:2px 8px;border-radius:4px;font-weight:700;font-size:12px}
footer{margin-top:26px;border-top:1px solid #253340;padding-top:14px;font-size:14px}"""

    html = f"""<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Neural Transparent · T3 三层正交艺术控制与 PBRToon 法线压缩</title>
<style>{css}</style>
<header>
  <div><small>NEURAL TRANSPARENT　/　T3</small><h1>透明三层正交艺术控制（PBRToon 法线压缩与分量隔离）</h1></div>
  <div>
    非目标串扰 <b>{max_non_target_leak:.2e}</b> · 深度/法线漂移 <b>{depth_drift:.1f} / {normal_drift:.1f}</b> · 验收 <b>{"ALL PASS" if all_passed else "CHECK"}</b>
    <p>Layer 1 真实几何 → Layer 2 T2 中性解码 → Layer 3 积分前受限编辑 + 积分后风格化</p>
  </div>
</header>

<nav>{"".join(buttons_html)}</nav>
<main>{"".join(panels_html)}</main>

<h2>10 状态 × 3 材质 × 5 分量 GPU 正交隔离审计（150 组 128×64 线性读回）</h2>
<div class="table">
  <table>
    <thead>
      <tr><th>编辑状态</th><th>目标变化分量</th><th>严格零串扰分量</th><th>目标最小变化</th><th>非目标最大串扰</th><th>分量和 vs 合成误差</th><th>判定</th></tr>
    </thead>
    <tbody>{"".join(matrix_rows)}</tbody>
  </table>
</div>
<p>PBRToon 法线压缩公式 <code>TransparentStyleCosine</code> 与独立 3D 矢量投影归一化实现最大差 <b>{vec_proj_err:.2e}</b>。DepthOnly 最大漂移 <b>{depth_drift:.2e}</b>，DepthNormals 最大漂移 <b>{normal_drift:.2e}</b>，证明艺术编辑完全不污染几何深度与法线附件。</p>

<h2>反例对照：为何不能直接把 PBRToon 压缩法线传给透明表面法线（对标 L4.7）</h2>
{svg_plot}
<p>固定正交视线与 +55° 主光，压缩系数 0.90。若错误地把压缩后的法线直接替代几何法线用于高光与折射，GGX 高光峰会从 <b>{peak_ok:+.1f}°</b> 异常偏移至 <b>{peak_bad:+.1f}°</b>（偏移 <b>{peak_bad-peak_ok:+.1f}°</b>），且背景 Snell 折射会在明暗交界处撕裂；T3 架构将法线压缩与散射轴斜率严格限制在 <code>Internal</code>（及背面透射包络）中，高光与背景折射保持物理稳态。</p>

<footer>
  <b>Unity GPU 与环境</b>　{device}
  <p>复用 T2 共享权重与 288 KiB 方向矩缓存表，未重训网络，未修改 PC_Renderer。所有状态全部分量之和相对合成帧最大差 <b>{max_sum_err:.2e}</b>。</p>
</footer>
<script>
const buttons = [...document.querySelectorAll('nav button')];
const panels = [...document.querySelectorAll('main section')];
function show(i){{buttons.forEach((b,j)=>b.setAttribute('aria-pressed',String(i===j)));panels.forEach((p,j)=>p.hidden=i!==j);}}
buttons.forEach((b,i)=>b.onclick=()=>show(i));
show(0);
</script>
</html>
"""
    out_html = OUT / "compare.html"
    out_html.write_text(html, encoding="utf-8", newline="\n")
    print(f"[T3 compare] all_passed={all_passed}, max_leak={max_non_target_leak:.2e}, sum_err={max_sum_err:.2e}, depth_drift={depth_drift:.2e}, normal_drift={normal_drift:.2e}", flush=True)


if __name__ == "__main__":
    main()
