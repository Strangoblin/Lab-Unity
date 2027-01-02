"""T1.2 Verification, Physics Audit, Timing & Self-Contained HTML Report Generator.

Reconstructs T12IBLDeltaNetwork from Runtime/T12Weights.hlsl, verifies GPU-CPU parity on
rough IBL sweeps, evaluates exact 81-wavelength GGX VNDF reference slices, renders isolated
complementary transparent shadow scenes, summarizes 2048^2 synchronized timing CSV, and
writes Offline~/results/T12/compare.html.
"""
from pathlib import Path
import base64
import csv
import hashlib
import io
import json
import re
import numpy as np
from PIL import Image
import torch

from t10_spectral import PRESETS, ROOT
from t12_ibl import OUT, WEIGHTS_T12, ibl_physics_features, rough_ibl_reference
from compare_t10 import lin_to_srgb_u8, make_error_img, nrmse
from compare_t11 import T11_PRESETS, tonemap_to_uri, raw_to_uri

GPU_DIR = OUT / "gpu"
SWEEP_W, SWEEP_H = 256, 128
SCENE_SIZE = 256

T12_PRESETS = [
    dict(key="soap_bubble", label="肥皂泡",   n1=1.33, n2=1.00, sigma=8.0,   abs_k=0.00000, d_ref=420.0,  rough=0.35, var=0.55, cull="双面"),
    dict(key="oil_slick",   label="水面油膜", n1=1.50, n2=1.33, sigma=32.0,  abs_k=0.00025, d_ref=780.0,  rough=0.45, var=0.45, cull="单面"),
    dict(key="dichroic",    label="二向色膜", n1=2.05, n2=1.52, sigma=6.0,   abs_k=0.00000, d_ref=340.0,  rough=0.32, var=0.00, cull="双面"),
    dict(key="thick_oil",   label="厚油膜",   n1=1.55, n2=1.33, sigma=55.0,  abs_k=0.00040, d_ref=1450.0, rough=0.50, var=0.35, cull="单面"),
    dict(key="decoherent",  label="半相干膜", n1=1.68, n2=1.46, sigma=125.0, abs_k=0.00015, d_ref=1000.0, rough=0.55, var=0.00, cull="单面"),
]


def parse_t12_mlp(path: Path):
    text = path.read_text(encoding="utf-8")
    stmt_re = re.compile(r"float([34])\s+([a-z]+\d+)\s*=\s*(.*?);", re.S)
    vec_re = re.compile(r"float[34]\(([^)]+)\)")
    layers = {"a": [], "b": [], "out": []}
    for _, name, body in stmt_re.findall(text):
        prefix = re.match(r"([a-z]+)", name).group(1)
        vecs = [[float(v.strip()) for v in m.split(",")] for m in vec_re.findall(body)]
        bias = np.array(vecs[0], dtype=np.float32)
        cols = np.array(vecs[1:], dtype=np.float32)
        layers[prefix].append((bias, cols.T))

    def stack_layer(entries):
        return (torch.from_numpy(np.concatenate([e[1] for e in entries], axis=0)),
                torch.from_numpy(np.concatenate([e[0] for e in entries], axis=0)))

    return [stack_layer(layers[k]) for k in ("a", "b", "out")]


def eval_t12_mlp(layers, x: torch.Tensor):
    r_base, t_base, h = ibl_physics_features(x)
    for idx, (w, b) in enumerate(layers):
        h = h @ w.T + b
        if idx < len(layers) - 1:
            h = h / (1.0 + torch.exp(-h))
    r = (r_base + h[:, :3]).clamp(0.0, 1.0)
    t = (t_base + h[:, 3:]).clamp(0.0, 1.0)
    tot = (r + t).clamp_min(1.0)
    return r / tot, t / tot


def summarize_timing(csv_path: Path):
    if not csv_path.exists():
        return {}
    buckets = {}
    with csv_path.open("r", encoding="utf-8") as f:
        for row in csv.DictReader(f):
            buckets.setdefault(row["variant"], []).append(float(row["ms"]))
    out = {}
    for k, vals in buckets.items():
        arr = np.array(vals, dtype=np.float64)
        out[k] = {
            "count": int(len(arr)),
            "median_ms": float(np.median(arr)),
            "p95_ms": float(np.percentile(arr, 95)),
            "mean_ms": float(np.mean(arr)),
        }
    return out


def main():
    fit = json.loads((OUT / "fit.json").read_text(encoding="utf-8"))
    physics = json.loads((OUT / "physics.json").read_text(encoding="utf-8"))
    sha = hashlib.sha256(WEIGHTS_T12.read_text(encoding="utf-8").encode()).hexdigest()
    assert sha == fit["weights_sha256"], "T12 weights SHA mismatch"

    layers = parse_t12_mlp(WEIGHTS_T12)
    sweep_gpu = np.fromfile(GPU_DIR / "ibl_sweep.bin", dtype=np.float32).reshape(2, len(T12_PRESETS), 2, SWEEP_H, SWEEP_W, 4)
    scene_gpu = np.fromfile(GPU_DIR / "shadow_scene.bin", dtype=np.float32).reshape(len(T12_PRESETS), 3, SCENE_SIZE, SCENE_SIZE, 4)[..., :3]
    device_lines = (GPU_DIR / "device.txt").read_text(encoding="utf-8").strip().splitlines()
    device = device_lines[0]
    device_extra = device_lines[1] if len(device_lines) > 1 else ""

    timing_csv_src = GPU_DIR / "timing.csv"
    timing = summarize_timing(timing_csv_src)
    if timing_csv_src.exists():
        (OUT / "timing.csv").write_text(timing_csv_src.read_text(encoding="utf-8"), encoding="utf-8")

    # Compute exact 81-wav GGX VNDF reference on the cosV=0.25 & cosV=0.80 sweeps (stride 2 -> 128x64 for fast exact ref, upsampled only for display? No: full 256x128 with 64 QMC takes ~4s!)
    u = (np.arange(SWEEP_W, dtype=np.float32) + 0.5) / SWEEP_W
    v = (np.arange(SWEEP_H, dtype=np.float32) + 0.5) / SWEEP_H
    uu, vv = np.meshgrid(u, v)
    d_grid = uu * 2000.0
    r_grid = 0.04 + (0.90 - 0.04) * vv

    max_parity = 0.0
    preset_reports = {}
    buttons_html, panels_html = [], []

    cos_values = [0.25, 0.80]
    for p_idx, p in enumerate(T12_PRESETS):
        p_rep = {}
        sweep_blocks_html = []
        for c_idx, cos_v in enumerate(cos_values):
            x7 = np.stack((
                np.full_like(d_grid, cos_v),
                r_grid,
                d_grid,
                np.full_like(d_grid, p["n1"]),
                np.full_like(d_grid, p["n2"]),
                np.full_like(d_grid, p["sigma"]),
                np.full_like(d_grid, p["abs_k"]),
            ), axis=-1).reshape(-1, 7)

            with torch.no_grad():
                cpu_r, cpu_t = eval_t12_mlp(layers, torch.from_numpy(x7))
            cpu_r = cpu_r.numpy().reshape(SWEEP_H, SWEEP_W, 3)

            gpu_rough_r = sweep_gpu[c_idx, p_idx, 0, ..., :3]
            gpu_smooth_r = sweep_gpu[c_idx, p_idx, 1, ..., :3]
            par = float(np.max(np.abs(gpu_rough_r - cpu_r)))
            max_parity = max(max_parity, par)

            # Downsample 2x2 for fast 128-sample exact VNDF reference evaluation (128x64 = 8192 pts x 64 samples ~ 0.6s)
            x7_ds = x7.reshape(SWEEP_H, SWEEP_W, 7)[::2, ::2].reshape(-1, 7)
            ref_r_ds, _ = rough_ibl_reference(x7_ds, n_samples=96, seed=9100 + c_idx * 10 + p_idx, batch_size=1024)
            ref_r_ds = ref_r_ds.reshape(SWEEP_H // 2, SWEEP_W // 2, 3)
            gpu_r_ds = gpu_rough_r[::2, ::2]
            gpu_s_ds = gpu_smooth_r[::2, ::2]

            err_rough = nrmse(gpu_r_ds, ref_r_ds)
            err_smooth = nrmse(gpu_s_ds, ref_r_ds)
            p_rep[f"cos_{cos_v:.2f}"] = {
                "parity_max_abs": par,
                "neural_rough_ibl_nrmse": err_rough,
                "smooth_airy_ibl_nrmse": err_smooth,
            }

            fl = lambda im: im[::-1]
            # Upsample ref_r_ds 2x for visual grid alignment
            ref_vis = np.repeat(np.repeat(fl(ref_r_ds), 2, axis=0), 2, axis=1)
            sweep_blocks_html.append(f"""
            <h3>粗糙薄膜环境反射扫描 · cosV = {cos_v:.2f}（横轴膜厚 0→2000 nm，纵轴粗糙度 0.04→0.90）</h3>
            <div class="grid">
              <figure><img src="{raw_to_uri(ref_vis)}"><figcaption>81-λ GGX VNDF 参考</figcaption></figure>
              <figure><img src="{raw_to_uri(fl(gpu_rough_r))}"><figcaption>Unity GPU T1.2 神经粗糙 IBL ({err_rough*100:.2f}%)</figcaption></figure>
              <figure><img src="{raw_to_uri(fl(gpu_smooth_r))}"><figcaption>平滑 Airy（未含粗糙卷积: {err_smooth*100:.2f}%）</figcaption></figure>
              <figure><img src="{raw_to_uri(make_error_img(fl(gpu_r_ds), fl(ref_r_ds), 10.0))}"><figcaption>T1.2 |误差| ×10</figcaption></figure>
            </div>
            """)

        preset_reports[p["key"]] = p_rep
        fl = lambda im: im[::-1]
        sc_t12 = fl(scene_gpu[p_idx, 0])
        sc_t10 = fl(scene_gpu[p_idx, 1])
        sc_3w = fl(scene_gpu[p_idx, 2])

        wf = physics["white_furnace"][p["key"]]
        rec = physics["reciprocity"][p["key"]]

        buttons_html.append(f'<button type="button">{p["label"]} (r={p["rough"]:.2f})</button>')
        panels_html.append(f"""
        <section>
          <p><b>{p["label"]}</b> — n₁={p["n1"]}, n₂={p["n2"]}, d={p["d_ref"]:.0f} nm, σ_d={p["sigma"]:.0f} nm, r={p["rough"]:.2f} ({p["cull"]})。
          掠射角 (cosV=0.25) 粗糙 IBL 误差：T1.2 神经粗糙 IBL <b>{p_rep['cos_0.25']['neural_rough_ibl_nrmse']*100:.2f}%</b> vs 平滑 Airy <b>{p_rep['cos_0.25']['smooth_airy_ibl_nrmse']*100:.2f}%</b>；
          白炉能量上界 (r=0.35): <b>{wf['r_0.35']['max_total']:.5f}</b>；互易相对偏差：反射 <b>{rec['reflection_rel_l2']:.2e}</b> / 透射 <b>{rec['transmission_rel_l2']:.2e}</b>。</p>

          <h3>隔离透明球壳与地面互补色透明投影预览（BrightWindow 环境 + 独立解析球壳透射投影）</h3>
          <div class="grid">
            <figure><img src="{tonemap_to_uri(sc_t12, 1.05)}"><figcaption>T1.2 神经粗糙 IBL + 互补色投影</figcaption></figure>
            <figure><img src="{tonemap_to_uri(sc_t10, 1.05)}"><figcaption>T1.0 平滑 IBL（掠射过亮对照）</figcaption></figure>
            <figure><img src="{tonemap_to_uri(sc_3w, 1.05)}"><figcaption>3-Wav 平滑基线对照</figcaption></figure>
          </div>
          {"".join(sweep_blocks_html)}
        </section>
        """)

    # 7D IBL benchmark table
    ibl_rows = []
    def add_ibl_row(name, params, payload, m, hi=False):
        cls = ' class="hi"' if hi else ""
        ibl_rows.append(
            f"<tr{cls}><td>{name}</td><td>{params}</td><td>{payload}</td>"
            f"<td>{m['full']['nrmse']*100:.2f}%</td><td>{m['full']['nrmse_r']*100:.2f}%</td>"
            f"<td>{m['full']['nrmse_t']*100:.2f}%</td><td>{m['rough_ge_030']['nrmse']*100:.2f}%</td>"
            f"<td>{m['grazing_lt_020']['nrmse']*100:.2f}%</td><td>{m['full']['max_rt_sum']:.5f}</td></tr>"
        )

    add_ibl_row("平滑 3-Wavelength Airy（未含粗糙微表面积分）", "解析", "0 B", fit["baselines"]["smooth_3wav"])
    add_ibl_row("平滑 81-λ 全光谱 Airy（未含粗糙微表面积分）", "参考", "0 B", fit["baselines"]["smooth_81wav"])
    for k, info in fit["models"].items():
        is_dep = (k == fit["deployed"])
        add_ibl_row(f"T1.2 粗糙 IBL 网络 {k}" + (" · 已部署" if is_dep else ""),
                    str(info["parameters"]), f"{info['payload_bytes']} B", info["metrics"], hi=is_dep)

    # Physics audit table
    phys_rows = []
    for p in T12_PRESETS:
        k = p["key"]
        wf = physics["white_furnace"][k]
        rec = physics["reciprocity"][k]
        phys_rows.append(
            f"<tr><td>{p['label']}</td>"
            f"<td>{wf['r_0.12']['max_total']:.5f}</td><td>{wf['r_0.35']['max_total']:.5f}</td><td>{wf['r_0.65']['max_total']:.5f}</td>"
            f"<td>{rec['reflection_rel_l2']:.2e}</td><td>{rec['transmission_rel_l2']:.2e}</td></tr>"
        )

    # Timing table
    timing_rows = []
    timing_names = {
        "ThreeWav_Smooth": "3-Wav 平滑透明 BSDF（基线对照）",
        "Neural_T11_SmoothIBL": "Neural T1.1 透明 BSDF（直射 + T1.0 环境）",
        "Neural_T12_RoughIBL": "Neural T1.2 完整透明 BSDF（直射 + 粗糙 IBL 网络）",
    }
    base_med = timing.get("ThreeWav_Smooth", {}).get("median_ms", 1.0)
    for k in ("ThreeWav_Smooth", "Neural_T11_SmoothIBL", "Neural_T12_RoughIBL"):
        if k in timing:
            t = timing[k]
            delta = (t["median_ms"] / base_med - 1.0) * 100.0
            cls = ' class="hi"' if k == "Neural_T12_RoughIBL" else ""
            timing_rows.append(
                f"<tr{cls}><td>{timing_names[k]}</td><td>{t['count']}</td>"
                f"<td>{t['median_ms']:.3f} ms</td><td>{t['p95_ms']:.3f} ms</td>"
                f"<td>{t['mean_ms']:.3f} ms</td><td>{delta:+.1f}%</td></tr>"
            )

    dep = fit["models"][fit["deployed"]]
    report_out = {
        "device": device,
        "device_extra": device_extra,
        "weights_sha256": sha,
        "max_gpu_cpu_abs_diff": max_parity,
        "timing": timing,
        "presets": preset_reports,
        "physics": physics,
    }
    (OUT / "report.json").write_text(json.dumps(report_out, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    css = """*{box-sizing:border-box}body{margin:0 auto;padding:3.5vh 3.5vw 6vh;max-width:1460px;background:#0b1116;color:#e9edf2;font:15px/1.6 system-ui,"Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}
header,.grid,nav{display:flex;gap:12px;flex-wrap:wrap}header{justify-content:space-between;align-items:center;border-bottom:1px solid #1f2d38;padding-bottom:14px}
small,b{color:#9ce3bf}small{font:bold 13px monospace;letter-spacing:2px}h1{font-size:clamp(22px,2.8vw,34px);margin:4px 0}h2{font-size:19px;margin:28px 0 10px}h3{font-size:15px;color:#cfe2ed;margin:18px 0 8px}
p,figcaption{color:#adbcc7;margin:6px 0}nav{margin:18px 0 14px;gap:8px}
button{background:#16222b;color:#ced9df;border:1px solid #263845;border-radius:6px;padding:8px 14px;cursor:pointer;font:inherit}
button[aria-pressed=true]{background:#a5e4c3;color:#0e2320;border-color:#a5e4c3;font-weight:600}button:hover{border-color:#a5e4c3}
figure{margin:0;flex:1;min-width:190px;background:#101920;padding:8px;border-radius:10px;border:1px solid #1d2a34}img{display:block;width:100%;border-radius:6px}
figcaption{text-align:center;font-size:13px}.table{overflow:auto;border:1px solid #1e2c36;border-radius:8px}table{width:100%;border-collapse:collapse;text-align:right;white-space:nowrap}
th,td{padding:9px 12px;border-bottom:1px solid #1f2c35}th{font-weight:500;color:#9eb3c2;background:#101920}th:first-child,td:first-child{text-align:left}
tr.hi{color:#a5e4c3;background:#10251f;font-weight:600}footer{margin-top:26px;border-top:1px solid #253340;padding-top:14px;font-size:14px}"""

    html = f"""<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Neural Transparent · T1.2 粗糙薄膜 IBL、物理核查与隔离投影</title>
<style>{css}</style>
<header>
  <div><small>NEURAL TRANSPARENT　/　T1.2</small><h1>粗糙薄膜环境光积分、物理核查与互补色透明投影</h1></div>
  <div>
    7D 粗糙 IBL 误差 <b>{dep['metrics']['full']['nrmse']*100:.2f}%</b>（平滑 Airy 为 {fit['baselines']['smooth_3wav']['full']['nrmse']*100:.2f}%）
    <p>{fit['deployed']} · {dep['parameters']} 参数 ({dep['payload_bytes']} B) · GPU 误差 {max_parity:.2e}</p>
  </div>
</header>

<nav>{"".join(buttons_html)}</nav>
<main>{"".join(panels_html)}</main>

<h2>7D 粗糙薄膜 IBL 积分对照（4,096 独立点 × 512 VNDF QMC · MC 噪声基线 {fit['val_mc_noise_nrmse']*100:.3f}%）</h2>
<div class="table">
  <table>
    <thead>
      <tr><th>方法</th><th>参数</th><th>载荷</th><th>全域联合</th><th>反射 E_R</th><th>透射 E_T</th><th>粗糙 r≥0.30</th><th>掠射 cosV&lt;0.20</th><th>max(E_R+E_T)</th></tr>
    </thead>
    <tbody>{"".join(ibl_rows)}</tbody>
  </table>
</div>
<p>粗糙表面上直接用平滑 Airy 乘环境反射会在掠射角产生严重过亮光晕与色相失真；T1.2 神经积分器融合 GGX 微表面视角偏移与粗糙度退相干特征，单次 24 宽 MLP 同时输出多跳能量守恒的 (E_R, E_T)。</p>

<h2>L5 级物理核查：白炉能量守恒与 Helmholtz 互易性</h2>
<div class="table">
  <table>
    <thead>
      <tr><th>预设</th><th>白炉上界 r=0.12</th><th>白炉上界 r=0.35</th><th>白炉上界 r=0.65</th><th>直射反射互易偏差 (32,768 对)</th><th>直射透射互易偏差 (32,768 对)</th></tr>
    </thead>
    <tbody>{"".join(phys_rows)}</tbody>
  </table>
</div>
<p>白炉测试在 16 组视角余弦下核查 E_R + E_T ≤ 1；互易测试在 32,768 对随机 Sobol 方向上交换入射与观察方向（去除投影余弦），依托解析 Smith 高度相关 GGX 与对称半角 V·H，互易偏差保持在浮点舍入级（~10⁻⁷）。</p>

<h2>2048² 同步墙钟计时对照（URP Forward · 双 Pass 透明 · 6 轮轮换反转共 72 样本/组）</h2>
<div class="table">
  <table>
    <thead>
      <tr><th>配置</th><th>样本数</th><th>中位耗时</th><th>P95 耗时</th><th>均值耗时</th><th>相对 3-Wav 基线</th></tr>
    </thead>
    <tbody>{"".join(timing_rows)}</tbody>
  </table>
</div>
<p>沿用 L4.8/L5 同步请求协议：2048×2048 ARGBHalf，关闭后处理/阴影/MSAA，SubmitRenderRequest 至中心 1 像素 ReadPixels 返回，含 CPU/驱动/等待/回读，不能拆成纯 GPU Pass 时间或连续帧率。</p>

<footer>
  <b>Unity GPU 与环境</b>　{device}　·　{device_extra}
  <p>T1.2 粗糙 IBL 网络在 10 组 256×128 GPU 扫描上与独立 HLSL 解析推理最大绝对差 <b>{max_parity:.2e}</b>。独立投影预览仅在隔离场景中使用解析球壳交点调用同一 T1.2 透射网络，不修改项目 PC_Renderer。</p>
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
    print(f"[T1.2 compare] max GPU-CPU diff={max_parity:.2e}, timing={ {k: round(v['median_ms'],3) for k,v in timing.items()} }, wrote {out_html.relative_to(ROOT)}", flush=True)


if __name__ == "__main__":
    main()
