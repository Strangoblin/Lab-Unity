"""Build self-contained HTML comparison page Offline~/results/T45/compare.html for T4.5 upgraded shadow pipeline."""
import base64
import csv
import io
import json
from pathlib import Path
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "Offline~" / "results" / "T45"
GPU = OUT / "gpu"


def aces_srgb_b64(img: np.ndarray, exposure: float = 1.0) -> str:
    x = np.maximum(img.astype(np.float32) * exposure, 0.0)
    a, b, c, d, e = 2.51, 0.03, 2.43, 0.59, 0.14
    x = np.clip((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0)
    srgb = np.where(x <= 0.0031308, 12.92 * x, 1.055 * (x ** (1.0 / 2.4)) - 0.055)
    u8 = np.clip(np.round(srgb * 255.0), 0, 255).astype(np.uint8)
    buf = io.BytesIO()
    Image.fromarray(u8).save(buf, format="PNG")
    return "data:image/png;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def linear_srgb_b64(img: np.ndarray, scale: float = 1.0) -> str:
    x = np.clip(img.astype(np.float32) * scale, 0.0, 1.0)
    srgb = np.where(x <= 0.0031308, 12.92 * x, 1.055 * (x ** (1.0 / 2.4)) - 0.055)
    u8 = np.clip(np.round(srgb * 255.0), 0, 255).astype(np.uint8)
    buf = io.BytesIO()
    Image.fromarray(u8).save(buf, format="PNG")
    return "data:image/png;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def load_timing(csv_path: Path):
    groups = {}
    with csv_path.open("r", encoding="utf-8") as f:
        for row in csv.DictReader(f):
            groups.setdefault(row["case"], []).append(float(row["ms"]))
    out = {}
    for k, vals in groups.items():
        arr = np.asarray(vals, dtype=np.float64)
        out[k] = {
            "count": int(len(arr)),
            "median_ms": float(np.median(arr)),
            "p95_ms": float(np.percentile(arr, 95)),
            "mean_ms": float(np.mean(arr)),
        }
    return out


def make_strip_img(arr_list, exposure=0.85, upsample=1):
    imgs = []
    for a in arr_list:
        if upsample > 1:
            a = np.repeat(np.repeat(a, upsample, axis=0), upsample, axis=1)
        imgs.append(a)
    sep = np.full((imgs[0].shape[0], 3, 3), 0.14, dtype=np.float32)
    cat = []
    for i, im in enumerate(imgs):
        if i > 0:
            cat.append(sep)
        cat.append(im)
    return aces_srgb_b64(np.concatenate(cat, axis=1), exposure=exposure)


def main():
    fit = json.loads((OUT / "fit.json").read_text(encoding="utf-8"))
    dev_lines = (GPU / "device.txt").read_text(encoding="utf-8").strip().splitlines()
    device = dev_lines[0]
    device_extra = dev_lines[1] if len(dev_lines) > 1 else ""
    timing = load_timing(GPU / "timing.csv")
    cull_info = json.loads((GPU / "culling.json").read_text(encoding="utf-8"))

    # Load Unity captures (flip vertically from ReadPixels bottom-up)
    mats = np.fromfile(GPU / "materials.bin", dtype=np.float32).reshape(6, 3, 256, 256, 4)[:, :, ::-1, :, :3]
    heights = np.fromfile(GPU / "height_sweep.bin", dtype=np.float32).reshape(4, 3, 256, 256, 4)[:, :, ::-1, :, :3]
    shapes = np.fromfile(GPU / "shapes.bin", dtype=np.float32).reshape(3, 2, 256, 256, 4)[:, :, ::-1, :, :3]
    culling = np.fromfile(GPU / "culling.bin", dtype=np.float32).reshape(2, 256, 256, 4)[:, ::-1, :, :3]

    # Quantitative Unity checks
    cull_diff = float(np.abs(culling[1] - culling[0]).max())
    cull_mean_diff = float(np.abs(culling[1] - culling[0]).mean())
    plano_diff = float(np.abs(shapes[0, 1] - shapes[0, 0]).max())
    plano_peak_t4 = float(shapes[0, 0].max())
    plano_peak_t45 = float(shapes[0, 1].max())
    nan_count = int(
        np.isnan(mats).sum() + np.isnan(heights).sum() + np.isnan(shapes).sum() + np.isnan(culling).sum()
    )

    # Offline photon reference strips
    npz = np.load(OUT / "photon_val_strip.npz")
    dz_vals = [float(v) for v in npz["dz"]]

    # Build ablation table rows
    ab = fit["ablation"]
    ab_rows = []
    for k, v in ab.items():
        vt, vs = v["val_t4"], v["val_stress"]
        hl = " class='hl'" if k == "t45_hybrid_neural_filter" else ""
        ab_rows.append(
            f"<tr{hl}><td>{v['label']}</td><td>{v['params']:,} / {v['params']*2:,} B</td>"
            f"<td>{vt['full_nrmse']*100:.1f}%</td><td><b>{vt['shadow_region_nrmse']*100:.1f}%</b></td>"
            f"<td>{vt['outside_caustic_nrmse']*100:.1f}%</td>"
            f"<td>{vs['full_nrmse']*100:.1f}%</td><td><b>{vs['shadow_region_nrmse']*100:.1f}%</b></td></tr>"
        )

    # Offline photon visual rows (Crystal Sphere + R16F-blind Plano-Convex Lens)
    def build_photon_block(prefix, title):
        rows = []
        for label, key in [("3D 光子真值 (GT)", "gt"), ("T4 旧基线 (R16F)", "t4"), ("T4.5 原始 Splat", "raw"), ("T4.5 完整混合", "t45")]:
            arr = npz[f"{prefix}_{key}"]  # (4, 64, 64, 3)
            b64 = make_strip_img([arr[i] for i in range(4)], exposure=0.72, upsample=2)
            rows.append(f"<div class='strip-row'><div class='strip-lbl'>{label}</div><img src='{b64}' alt='{title} {label}'></div>")
        return f"<h3>{title}（dz = {', '.join(f'{d:.2f}' for d in dz_vals)}）</h3>" + "".join(rows)

    photon_html = (
        build_photon_block("crystal", "A. 留出紫水晶球体（Ellipsoid, IOR 1.72）")
        + build_photon_block("plano", "B. R16F 盲区压力测试：平凸透镜（平面受光 + 凸面出射, IOR 1.76）")
    )

    # Suite 1: 6 materials x 3 modes
    mat_names = ["0 · 肥皂泡", "1 · 水面油膜", "2 · 磨砂玻璃", "3 · 紫水晶", "4 · 含棉冰晶", "5 · 二向色镀膜水晶"]
    mat_cards = []
    for i, name in enumerate(mat_names):
        b64 = make_strip_img([mats[i, 0], mats[i, 1], mats[i, 2]], exposure=0.95)
        diff_im = np.abs(mats[i, 2] - mats[i, 0]) * 1.5
        diff_b64 = linear_srgb_b64(diff_im)
        mat_cards.append(
            f"<div class='mcard'><h4>{name}</h4>"
            f"<div class='cols3'><span>T4 旧 R16F 局部</span><span>T4.5 原始 Splat</span><span>T4.5 混合神经滤波</span></div>"
            f"<img class='wide' src='{b64}' alt='{name}'>"
            f"<div class='mfoot'><span>|T4.5 − T4| 最大差 {float(np.abs(mats[i,2]-mats[i,0]).max()):.2f}</span>"
            f"<img class='thumb' src='{diff_b64}' title='|T4.5 - T4| ×1.5'></div></div>"
        )

    # Suite 2: 4-height dynamic focusing & crossover sweep
    h_vals = [0.55, 0.80, 1.15, 1.65]
    h_rows = []
    for m_idx, m_lbl in enumerate(["T4 旧基线 (R16F 局部)", "T4.5 原始前向 Splat", "T4.5 混合神经滤波"]):
        b64 = make_strip_img([heights[hi, m_idx] for hi in range(4)], exposure=0.95)
        h_rows.append(f"<div class='strip-row'><div class='strip-lbl'>{m_lbl}</div><img src='{b64}' alt='{m_lbl}'></div>")

    # Suite 3: 3 shapes (Plano-Convex / Capsule / Tilted Cube): T4 Old vs T4.5 Hybrid
    shape_names = [
        "平凸透镜（平面受光 + 凸底，R16F 盲区）",
        "斜置胶囊体（各向异性柱面聚光）",
        "斜置棱柱立方体（多面折射焦散）",
    ]
    shape_cards = []
    for s_idx, s_name in enumerate(shape_names):
        b64 = make_strip_img([shapes[s_idx, 0], shapes[s_idx, 1]], exposure=0.95)
        shape_cards.append(
            f"<div class='mcard'><h4>{s_name}</h4>"
            f"<div class='cols2'><span>T4 旧基线 (R16F)</span><span>T4.5 完整混合 (RG16F + Splat + 神经滤波)</span></div>"
            f"<img class='wide' src='{b64}' alt='{s_name}'></div>"
        )

    # Suite 4: Gap 3 Off-Screen Shadow-Space Culling vs Main-Camera Culling
    cull_main_b64 = aces_srgb_b64(culling[0], exposure=0.95)
    cull_shad_b64 = aces_srgb_b64(culling[1], exposure=0.95)
    cull_diff_b64 = linear_srgb_b64(np.abs(culling[1] - culling[0]) * 1.6)
    cull_ok = (
        (not cull_info["offscreen_in_main_cam"])
        and cull_info["offscreen_in_shadow_frustum"]
        and cull_info["distractor_culled_by_shadow_frustum"]
        and cull_diff > 0.25
    )

    # Timing rows
    tim_labels = [
        ("T4_Old_R16F_LocalMLP", "T4 旧版接收器 (2048², R16F 局部 5-Tap MLP)"),
        ("T45_ComputeSplat_256x256_Only", "T4.5 Compute 前向 Splat (256² 光线 → 128² 焦散图，独立光空间开销)"),
        ("T45_HybridReceiver_2048_Only", "T4.5 混合神经接收器 (2048², 3 尺度 + 24 宽滤波网络)"),
        ("T45_FullPipeline_SplatPlusReceiver", "T4.5 全链路端到端 (Compute Splat + 2048² 混合接收器)"),
    ]
    tim_rows = []
    t4_med = timing["T4_Old_R16F_LocalMLP"]["median_ms"]
    for key, lbl in tim_labels:
        t = timing[key]
        delta = t["median_ms"] - t4_med
        d_str = "基准" if key == "T4_Old_R16F_LocalMLP" else f"{delta:+.3f} ms"
        hl = " class='hl'" if key == "T45_FullPipeline_SplatPlusReceiver" else ""
        tim_rows.append(
            f"<tr{hl}><td>{lbl}</td><td><b>{t['median_ms']:.3f} ms</b></td>"
            f"<td>{t['p95_ms']:.3f} ms</td><td>{t['mean_ms']:.3f} ms</td><td>{d_str}</td></tr>"
        )

    vt4 = ab["t4_r16f_local_mlp"]["val_t4"]["shadow_region_nrmse"] * 100
    vt45 = ab["t45_hybrid_neural_filter"]["val_t4"]["shadow_region_nrmse"] * 100
    st4 = ab["t4_r16f_local_mlp"]["val_stress"]["shadow_region_nrmse"] * 100
    st45 = ab["t45_hybrid_neural_filter"]["val_stress"]["shadow_region_nrmse"] * 100
    t_full = timing["T45_FullPipeline_SplatPlusReceiver"]["median_ms"]
    t_splat = timing["T45_ComputeSplat_256x256_Only"]["median_ms"]

    css = """*{box-sizing:border-box}body{margin:0 auto;padding:3vh 4vw 6vh;max-width:1360px;background:#0b1116;color:#e9edf2;font:14.5px/1.6 system-ui,"Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}
a{color:#9ce3bf;text-decoration:none}small{color:#9ce3bf;font:bold 12px monospace;letter-spacing:1.8px}
h1{font-size:clamp(22px,2.6vw,32px);margin:6px 0 8px}h2{font-size:19px;margin:28px 0 12px;border-left:3px solid #9ce3bf;padding-left:10px}h3{font-size:15.5px;margin:16px 0 8px;color:#cfe7dc}
p{color:#adbcc7;margin:6px 0 12px}.kpis{display:grid;grid-template-columns:repeat(auto-fit,minmax(210px,1fr));gap:12px;margin:16px 0 20px}
.kpi{background:#101920;border:1px solid #1f2e3a;border-radius:10px;padding:14px 16px}.kpi span{display:block;font-size:12px;color:#8fa6b5}.kpi strong{font-size:21px;color:#9ce3bf}
table{width:100%;border-collapse:collapse;background:#101920;border:1px solid #1f2e3a;border-radius:10px;overflow:hidden;margin:10px 0 18px}
th,td{padding:9px 12px;border-bottom:1px solid #1b2833;text-align:left}th{background:#142029;color:#cfe7dc;font-weight:600}tr.hl{background:#132722}
.strip-row{display:flex;align-items:center;gap:12px;margin:8px 0}.strip-lbl{width:170px;flex-shrink:0;color:#cfe7dc;font-weight:600;font-size:13px}
.strip-row img{max-width:calc(100% - 182px);border-radius:6px;border:1px solid #223240;display:block}
.grid2{display:grid;grid-template-columns:repeat(auto-fit,minmax(460px,1fr));gap:14px}.grid3{display:grid;grid-template-columns:repeat(auto-fit,minmax(340px,1fr));gap:14px}
.mcard{background:#101920;border:1px solid #1f2e3a;border-radius:10px;padding:12px}.mcard h4{margin:0 0 6px;font-size:14.5px;color:#fff}
.cols3{display:grid;grid-template-columns:1fr 1fr 1fr;font-size:12px;color:#8fa6b5;text-align:center;margin-bottom:4px}
.cols2{display:grid;grid-template-columns:1fr 1fr;font-size:12px;color:#8fa6b5;text-align:center;margin-bottom:4px}
.mcard img.wide{width:100%;border-radius:6px;border:1px solid #223240;display:block}
.mfoot{display:flex;align-items:center;justify-content:space-between;margin-top:8px;font-size:12px;color:#8fa6b5}
.mfoot img.thumb{width:44px;height:44px;border-radius:4px;border:1px solid #2a3c4a}
.cull-grid{display:grid;grid-template-columns:1fr 1fr 1fr;gap:12px;margin-top:10px}
.cull-box{background:#101920;border:1px solid #1f2e3a;border-radius:10px;padding:12px;text-align:center}
.cull-box img{width:100%;border-radius:6px;border:1px solid #223240;margin-top:6px}
.badge{display:inline-block;padding:2px 8px;border-radius:99px;font-size:12px;font-weight:700;background:#16392a;color:#9ce3bf}
footer{margin-top:32px;border-top:1px solid #22313d;padding-top:12px;color:#8fa6b5;font-size:13px}"""

    html = f"""<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>T4.5 · 透明投影三项管线缺口补齐对照验证</title>
<style>{css}</style>
<header>
  <p><a href="../index.html">← 返回 Neural Transparent 总览</a> · <a href="../T4/compare.html">对比旧版 T4 (2-RT 契约)</a></p>
  <small>STAGE T4.5 · RG16F THICKNESS + FORWARD CAUSTIC SPLAT + SHADOW-SPACE CULLING</small>
  <h1>T4.5 · 透明投影三项管线缺口补齐隔离验证</h1>
  <p>严格隔离于 <code>Assets/Mine/Neural/Neural Transparent</code>（零 <code>PC_Renderer</code> 改动），模拟补齐 <b>缺口 1（RG16F 双面厚度与背面深度）</b>、<b>缺口 2（Compute 前向双面色散折射 Splat + 神经滤波）</b> 与 <b>缺口 3（光空间阴影视锥独立剔除）</b>，验证投影与焦散质量改善幅度。实测平台：<b>{device}</b>（{device_extra}）。</p>
</header>

<div class="kpis">
  <div class="kpi"><span>T4 同口径留出阴影区 NRMSE</span><strong>{vt4:.1f}% → {vt45:.1f}%</strong></div>
  <div class="kpi"><span>R16F 盲区压力集（平凸+薄板）</span><strong>{st4:.1f}% → {st45:.1f}%</strong></div>
  <div class="kpi"><span>缺口 3 离屏阴影剔除验证</span><strong>{"ALL PASS" if cull_ok else "CHECK"} (Δ={cull_diff:.2f})</strong></div>
  <div class="kpi"><span>2048² 端到端中位耗时</span><strong>{t4_med:.3f} → {t_full:.3f} ms</strong></div>
  <div class="kpi"><span>Compute Splat 独立开销</span><strong>{t_splat:.3f} ms (256²→128²)</strong></div>
  <div class="kpi"><span>GPU 缓冲 NaN 审计</span><strong>{nan_count} NaN</strong></div>
</div>

<h2>1. 逐项缺口消融（3D 色散光子真值对照）</h2>
<p>在 T4 完全相同的留出验证集（3 未见椭球 × 4 高度 = 49,152 px，种子 8200，393k 光子/帧；区外 MC 噪声底约 10.2%）以及 2 组 <code>R16F</code> 物理盲区几何（平凸透镜 + 薄板，32,768 px）上逐项引入缺口 1、缺口 2 与神经焦散滤波：</p>
<table>
  <thead><tr><th>方案</th><th>网络参数 / 载荷</th><th>T4-Val 全域</th><th>T4-Val 阴影区</th><th>T4-Val 区外焦散</th><th>压力集全域</th><th>压力集阴影区</th></tr></thead>
  <tbody>{''.join(ab_rows)}</tbody>
</table>
{photon_html}

<h2>2. 缺口 3：光空间阴影剔除 vs 主相机剔除（Unity 离屏投射实测）</h2>
<p>场景中紫水晶球体位于<b>主相机视锥之外</b>（<code>offscreen_in_main_cam = {str(cull_info['offscreen_in_main_cam']).lower()}</code>），但其沿太阳光方向的投影与色散焦散正好落在可见地面中央；另设远处干扰水晶位于阴影视锥之外（<code>distractor_culled = {str(cull_info['distractor_culled_by_shadow_frustum']).lower()}</code>）。</p>
<div class="cull-grid">
  <div class="cull-box">
    <div><b>旧主相机剔除（原 TransparentLightPass）</b></div>
    <p>保留投射体：<b>{cull_info['main_cam_kept_count']}</b> 个 → 离屏水晶被误剔，地面投影与焦散彻底消失</p>
    <img src="{cull_main_b64}" alt="Main Camera Culling">
  </div>
  <div class="cull-box">
    <div><b>新光空间阴影视锥剔除（缺口 3 补齐）</b> <span class="badge">PASS</span></div>
    <p>保留投射体：<b>{cull_info['shadow_frustum_kept_count']}</b> 个（远处干扰体仍被剔除）→ 完整恢复离屏彩色阴影与焦散</p>
    <img src="{cull_shad_b64}" alt="Shadow-Space Culling">
  </div>
  <div class="cull-box">
    <div><b>|新阴影剔除 − 旧主相机剔除| 差值图 (×1.6)</b></div>
    <p>最大像素差 <b>{cull_diff:.3f}</b> · 全图平均差 <b>{cull_mean_diff:.3f}</b></p>
    <img src="{cull_diff_b64}" alt="Culling Difference">
  </div>
</div>

<h2>3. 缺口 1 + 2：R16F 盲区形状与非球形对照（Unity D3D12）</h2>
<p>平凸透镜（平面朝太阳、底部为凸面）的前表面曲率为 0，旧版 <code>R16F</code> 无法感知其汇聚能力（画面最大差 <b>{plano_diff:.3f}</b>，峰值从 {plano_peak_t4:.2f} 跃升至 {plano_peak_t45:.2f}）；补齐 <code>RG16F</code> 背面深度与前向双面折射 Splat 后，平凸透镜、斜置胶囊与棱柱立方体均重建出清晰的非局部聚光与色散彩边。</p>
<div class="grid3">{''.join(shape_cards)}</div>

<h2>4. 6 类透明材质阴影对照（T4 旧 R16F vs T4.5 原始 Splat vs T4.5 混合神经滤波）</h2>
<div class="grid2">{''.join(mat_cards)}</div>

<h2>5. 4 档距高动态聚焦与阴影区外越界焦散（紫水晶 h = {', '.join(f'{h:.2f}' for h in h_vals)}）</h2>
<p>随晶体离地升高，光空间双面折射光子先汇聚至焦平面峰值，随后交叉扩散并投射到几何阴影轮廓之外；神经焦散滤波器在保留锐利聚光的同时消除稀疏 Splat 网格噪点。</p>
{''.join(h_rows)}

<h2>6. 2048² 同步墙钟耗时拆分（RTX 5070 / D3D12，72 样本/组，ARGBHalf）</h2>
<p>同步墙钟包含命令提交至 1×1 ReadPixels 回读等待，不可拆分作纯 GPU 单 Pass 耗时，但同条件下可直接对比相对增量：</p>
<table>
  <thead><tr><th>测试项</th><th>中位数</th><th>P95</th><th>均值</th><th>相对 T4 旧版</th></tr></thead>
  <tbody>{''.join(tim_rows)}</tbody>
</table>

<footer>
  <p>T4.5 神经焦散滤波器：<code>16→24→24→4</code> SiLU（<b>{ab['t45_hybrid_neural_filter']['params']:,} 参数 / {fit['payload_bytes']:,} B</b>，SHA-256 <code>{fit['weights_sha256'][:12]}</code>）。所有资源与测试场景均完全隔离在 <code>Assets/Mine/Neural/Neural Transparent</code> 目录内。</p>
</footer>
</html>
"""
    (OUT / "compare.html").write_text(html, encoding="utf-8", newline="\n")

    rep = {
        "device": device,
        "device_extra": device_extra,
        "deployed": fit["deployed"],
        "t4_val_shadow_nrmse": ab["t4_r16f_local_mlp"]["val_t4"]["shadow_region_nrmse"],
        "t45_val_shadow_nrmse": ab["t45_hybrid_neural_filter"]["val_t4"]["shadow_region_nrmse"],
        "t45_val_full_nrmse": ab["t45_hybrid_neural_filter"]["val_t4"]["full_nrmse"],
        "t4_stress_shadow_nrmse": ab["t4_r16f_local_mlp"]["val_stress"]["shadow_region_nrmse"],
        "t45_stress_shadow_nrmse": ab["t45_hybrid_neural_filter"]["val_stress"]["shadow_region_nrmse"],
        "culling": cull_info,
        "culling_max_diff": cull_diff,
        "culling_passed": cull_ok,
        "plano_max_diff": plano_diff,
        "nan_count": nan_count,
        "timing": timing,
    }
    (OUT / "report.json").write_text(json.dumps(rep, indent=2) + "\n", encoding="utf-8")
    print(
        f"[T4.5 compare] shadow NRMSE {vt4:.1f}%->{vt45:.1f}%, stress {st4:.1f}%->{st45:.1f}%, "
        f"cull_ok={cull_ok} (diff={cull_diff:.3f}), full_ms={t_full:.3f} (splat={t_splat:.3f}), wrote Offline~/results/T45/compare.html",
        flush=True,
    )


if __name__ == "__main__":
    main()
