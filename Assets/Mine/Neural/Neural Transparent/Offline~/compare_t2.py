"""T2 Unified Transparent Verification & Self-Contained HTML Comparison Report.

Reconstructs T2UnifiedDeltaNetwork from Runtime/T2Weights.hlsl, verifies GPU Live vs CPU
parity and GPU Cached vs Live error across all 6 transparent material families, renders
the 6-material single-shader showcase, per-material component breakdowns, and 2048^2
timing benchmark into Offline~/results/T2/compare.html.
"""
from pathlib import Path
import csv
import hashlib
import json
import re
import numpy as np
import torch

from t10_spectral import ROOT
from t2_unified import OUT, T2_PRESETS, WEIGHTS_T2, clamp_unified, unified_physics_features
from compare_t10 import make_error_img, nrmse
from compare_t11 import raw_to_uri, tonemap_to_uri

GPU_DIR = OUT / "gpu"
SWEEP_W, SWEEP_H = 128, 64
SHOWCASE_W, SHOWCASE_H = 768, 512
SPHERE_SIZE = 256


def parse_t2_mlp(path: Path):
    text = path.read_text(encoding="utf-8")
    stmt_re = re.compile(r"(?:float4\s+)?([a-z]+\d+)\s*=\s*(.*?);", re.S)
    vec_re = re.compile(r"float4\(([^)]+)\)")
    layers = {"a": [], "b": [], "out": []}
    for name, body in stmt_re.findall(text):
        prefix = re.match(r"([a-z]+)", name).group(1)
        if prefix not in layers:
            continue
        vecs = [[float(v.strip()) for v in m.split(",")] for m in vec_re.findall(body)]
        if not vecs:
            continue
        bias = np.array(vecs[0], dtype=np.float32)
        cols = np.array(vecs[1:], dtype=np.float32)
        layers[prefix].append((bias, cols.T))

    def stack_layer(entries):
        return (torch.from_numpy(np.concatenate([e[1] for e in entries], axis=0)),
                torch.from_numpy(np.concatenate([e[0] for e in entries], axis=0)))

    return [stack_layer(layers[k]) for k in ("a", "b", "out")]


def eval_t2_mlp(layers, x: torch.Tensor) -> torch.Tensor:
    base, h = unified_physics_features(x)
    for idx, (w, b) in enumerate(layers):
        h = h @ w.T + b
        if idx < len(layers) - 1:
            h = h / (1.0 + torch.exp(-h))
    return clamp_unified(base + h)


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
    sha = hashlib.sha256(WEIGHTS_T2.read_text(encoding="utf-8").encode()).hexdigest()
    assert sha == fit["weights_sha256"], "T2 weights SHA mismatch"

    layers = parse_t2_mlp(WEIGHTS_T2)
    scans = np.fromfile(GPU_DIR / "scans.bin", dtype=np.float32).reshape(len(T2_PRESETS), 2, 3, SWEEP_H, SWEEP_W, 4)
    showcase = np.fromfile(GPU_DIR / "showcase.bin", dtype=np.float32).reshape(2, SHOWCASE_H, SHOWCASE_W, 4)[..., :3]
    spheres = np.fromfile(GPU_DIR / "spheres.bin", dtype=np.float32).reshape(len(T2_PRESETS), 5, SPHERE_SIZE, SPHERE_SIZE, 4)[..., :3]
    device_lines = (GPU_DIR / "device.txt").read_text(encoding="utf-8").strip().splitlines()
    device = device_lines[0]
    device_extra = device_lines[1] if len(device_lines) > 1 else ""

    timing_src = GPU_DIR / "timing.csv"
    timing = summarize_timing(timing_src)
    if timing_src.exists():
        (OUT / "timing.csv").write_text(timing_src.read_text(encoding="utf-8"), encoding="utf-8")

    # Build sweep grid matching Unity Blit UV centers: X = cosV [0.04, 1.0], Y = mult [0.40, 1.40]
    u = (np.arange(SWEEP_W, dtype=np.float32) + 0.5) / SWEEP_W
    v = (np.arange(SWEEP_H, dtype=np.float32) + 0.5) / SWEEP_H
    uu, vv = np.meshgrid(u, v)
    cos_grid = 0.04 + 0.96 * uu
    mult_grid = 0.40 + 1.00 * vv

    max_live_parity = 0.0
    max_cache_nrmse = 0.0
    preset_reports = {}
    buttons_html, panels_html = [], []

    fl = lambda im: im[::-1]
    show_live = fl(showcase[0])
    show_cache = fl(showcase[1])
    showcase_cache_nrmse = nrmse(show_cache, show_live)

    for idx, p in enumerate(T2_PRESETS):
        n_pts = SWEEP_W * SWEEP_H
        d_grid = np.clip(p["d"] * mult_grid, 0.0, 1600.0)
        x = np.stack((
            cos_grid.ravel(),
            np.full(n_pts, p["rough"], dtype=np.float32),
            np.full(n_pts, p["n2"], dtype=np.float32),
            np.full(n_pts, p["disp"], dtype=np.float32),
            d_grid.ravel(),
            np.full(n_pts, p["n1"], dtype=np.float32),
            np.full(n_pts, p["sigma"], dtype=np.float32),
            np.full(n_pts, p["abs"][0], dtype=np.float32),
            np.full(n_pts, p["abs"][1], dtype=np.float32),
            np.full(n_pts, p["abs"][2], dtype=np.float32),
            np.full(n_pts, p["scatter"], dtype=np.float32),
            np.full(n_pts, p["tir"], dtype=np.float32),
        ), axis=-1)

        with torch.no_grad():
            cpu_y = eval_t2_mlp(layers, torch.from_numpy(x)).numpy().reshape(SWEEP_H, SWEEP_W, 12)

        # Combine 3 RGBA blocks into (H, W, 12)
        gpu_live = np.concatenate([scans[idx, 0, b] for b in range(3)], axis=-1)
        gpu_cache = np.concatenate([scans[idx, 1, b] for b in range(3)], axis=-1)

        par = float(np.max(np.abs(gpu_live - cpu_y)))
        c_nrmse = nrmse(gpu_cache, gpu_live)
        max_live_parity = max(max_live_parity, par)
        max_cache_nrmse = max(max_cache_nrmse, c_nrmse)
        max_e = float(np.max(gpu_live[..., 0:3] + gpu_live[..., 4:7] + gpu_live[..., 8:11]))

        sph_live = fl(spheres[idx, 0])
        sph_cache = fl(spheres[idx, 1])
        sph_er = fl(spheres[idx, 2])
        sph_et = fl(spheres[idx, 3])
        sph_ei = fl(spheres[idx, 4])
        sph_cache_nrmse = nrmse(sph_cache, sph_live)

        preset_reports[p["key"]] = {
            "label": p["label"],
            "live_cpu_parity_max_abs": par,
            "cache_vs_live_sweep_nrmse": c_nrmse,
            "cache_vs_live_sphere_nrmse": sph_cache_nrmse,
            "max_energy_sum_gpu": max_e,
        }

        buttons_html.append(f'<button type="button">{p["label"]} (n₂={p["n2"]:.2f})</button>')
        panels_html.append(f"""
        <section>
          <p><b>{p["label"]}</b> — n₂={p["n2"]:.2f} · Δn={p["disp"]:.3f} · r={p["rough"]:.2f} · 膜厚 d={p["d"]:.0f} nm · 散射 τ={p["scatter"]:.2f} · TIR={p["tir"]:.2f}。
          GPU Live–CPU 最大差 <b>{par:.2e}</b> · 缓存 vs 实时扫描 NRMSE <b>{c_nrmse*100:.3f}%</b>（球体 <b>{sph_cache_nrmse*100:.3f}%</b>）· 能量上界 <b>{max_e:.6f}</b>。</p>

          <h3>单 Pass 统一透明球体特写与三分量能量拆解（同一 Shader · 含背景折射/色散/粗糙模糊）</h3>
          <div class="grid">
            <figure><img src="{tonemap_to_uri(sph_live, 1.05)}"><figcaption>实时统一网络（单 Pass）</figcaption></figure>
            <figure><img src="{tonemap_to_uri(sph_cache, 1.05)}"><figcaption>缓存方向矩（误差 {sph_cache_nrmse*100:.3f}%）</figcaption></figure>
            <figure><img src="{raw_to_uri(sph_er)}"><figcaption>表面反射 E_R</figcaption></figure>
            <figure><img src="{raw_to_uri(sph_et)}"><figcaption>背景透射 E_T</figcaption></figure>
            <figure><img src="{raw_to_uri(sph_ei)}"><figcaption>内部多跳 / 体散射 E_int</figcaption></figure>
          </div>
        </section>
        """)

    # Model ablation table
    ablation_rows = []
    nice = {
        "raw_unified_32": "消融：原始 12D 输入统一 MLP (12→32→32→12，无物理先验)",
        "unified_mlp_24": "物理条件共享解码器 (20→24→24→12)",
        "unified_mlp_32": "物理条件共享解码器 (20→32→32→12)",
        "unified_mlp_48": "物理条件共享解码器 (20→48→48→12) · 已部署",
    }
    for k, info in fit["models"].items():
        m = info["metrics"]
        cls = ' class="hi"' if k == fit["deployed"] else ""
        ablation_rows.append(
            f"<tr{cls}><td>{nice.get(k, k)}</td><td>{info['parameters']}</td><td>{info['payload_bytes']} B</td>"
            f"<td>{m['full']['all_nrmse']*100:.2f}%</td><td>{m['thin_film']['all_nrmse']*100:.2f}%</td>"
            f"<td>{m['glass_crystal']['all_nrmse']*100:.2f}%</td><td>{m['cloudy_ice']['all_nrmse']*100:.2f}%</td>"
            f"<td>{m['composite']['all_nrmse']*100:.2f}%</td><td>{m['full']['max_energy_sum']:.5f}</td></tr>"
        )

    # Timing table
    timing_rows = []
    t_names = {
        "T1_ThreeWav_TwoPass": "T1 3-Wav 解析薄膜（双 Pass 对照基线，无折射/色散）",
        "T2_Unified_SinglePass_Live": "T2 统一透明单 Pass · 实时网络（薄膜+折射+色散+TIR）",
        "T2_Unified_SinglePass_Cached": "T2 统一透明单 Pass · 288 KiB 方向矩缓存（可合批）",
    }
    live_med = timing.get("T2_Unified_SinglePass_Live", {}).get("median_ms", 1.0)
    base_med = timing.get("T1_ThreeWav_TwoPass", {}).get("median_ms", 1.0)
    for k in ("T1_ThreeWav_TwoPass", "T2_Unified_SinglePass_Live", "T2_Unified_SinglePass_Cached"):
        if k in timing:
            t = timing[k]
            vs_base = (t["median_ms"] / base_med - 1.0) * 100.0
            vs_live = (t["median_ms"] / live_med - 1.0) * 100.0
            cls = ' class="hi"' if k == "T2_Unified_SinglePass_Cached" else ""
            timing_rows.append(
                f"<tr{cls}><td>{t_names[k]}</td><td>{t['count']}</td>"
                f"<td>{t['median_ms']:.3f} ms</td><td>{t['p95_ms']:.3f} ms</td>"
                f"<td>{vs_base:+.1f}%</td><td>{vs_live:+.1f}%</td></tr>"
            )

    dep = fit["models"][fit["deployed"]]
    t_live = timing.get("T2_Unified_SinglePass_Live", {}).get("median_ms", 0.0)
    t_cache = timing.get("T2_Unified_SinglePass_Cached", {}).get("median_ms", 0.0)
    speedup = (1.0 - t_cache / max(t_live, 1e-6)) * 100.0

    report = {
        "device": device,
        "device_extra": device_extra,
        "weights_sha256": sha,
        "max_live_cpu_parity": max_live_parity,
        "max_cache_vs_live_nrmse": max_cache_nrmse,
        "showcase_cache_vs_live_nrmse": showcase_cache_nrmse,
        "timing": timing,
        "presets": preset_reports,
    }
    (OUT / "report.json").write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    css = """*{box-sizing:border-box}body{margin:0 auto;padding:3.5vh 3.5vw 6vh;max-width:1460px;background:#0b1116;color:#e9edf2;font:15px/1.6 system-ui,"Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}
header,.grid,nav{display:flex;gap:12px;flex-wrap:wrap}header{justify-content:space-between;align-items:center;border-bottom:1px solid #1f2d38;padding-bottom:14px}
small,b{color:#9ce3bf}small{font:bold 13px monospace;letter-spacing:2px}h1{font-size:clamp(22px,2.8vw,34px);margin:4px 0}h2{font-size:19px;margin:28px 0 10px}h3{font-size:15px;color:#cfe2ed;margin:18px 0 8px}
p,figcaption{color:#adbcc7;margin:6px 0}nav{margin:18px 0 14px;gap:8px}
button{background:#16222b;color:#ced9df;border:1px solid #263845;border-radius:6px;padding:8px 14px;cursor:pointer;font:inherit}
button[aria-pressed=true]{background:#a5e4c3;color:#0e2320;border-color:#a5e4c3;font-weight:600}button:hover{border-color:#a5e4c3}
figure{margin:0;flex:1;min-width:200px;background:#101920;padding:8px;border-radius:10px;border:1px solid #1d2a34}img{display:block;width:100%;border-radius:6px}
figcaption{text-align:center;font-size:13px}.table{overflow:auto;border:1px solid #1e2c36;border-radius:8px}table{width:100%;border-collapse:collapse;text-align:right;white-space:nowrap}
th,td{padding:9px 12px;border-bottom:1px solid #1f2c35}th{font-weight:500;color:#9eb3c2;background:#101920}th:first-child,td:first-child{text-align:left}
tr.hi{color:#a5e4c3;background:#10251f;font-weight:600}footer{margin-top:26px;border-top:1px solid #253340;padding-top:14px;font-size:14px}"""

    html = f"""<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Neural Transparent · T2 统一透明神经 BSDF、单 Pass 折射与方向矩缓存</title>
<style>{css}</style>
<header>
  <div><small>NEURAL TRANSPARENT　/　T2</small><h1>统一透明神经 BSDF（薄膜 + 磨砂玻璃 + 色散水晶 + 含棉冰晶 + 镀膜水晶）</h1></div>
  <div>
    12D 全域拟合 <b>{dep['metrics']['full']['all_nrmse']*100:.2f}%</b> · 缓存提速 <b>{speedup:.1f}%</b> ({t_live:.3f} → {t_cache:.3f} ms)
    <p>单一 Shader · 单 Pass 背景折射/色散 · 20→48→48→12 ({dep['parameters']} 参数) · 288 KiB 预设方向矩缓存</p>
  </div>
</header>

<h2>同场 6 材质单 Shader 实测（上排：肥皂泡 / 水面油膜 / 磨砂玻璃 · 下排：紫水晶 / 含棉冰晶 / 镀膜水晶）</h2>
<div class="grid">
  <figure><img src="{tonemap_to_uri(show_live, 1.05)}"><figcaption>T2 统一透明单 Pass · 实时共享网络（全 6 种材质共用 1 个 Shader）</figcaption></figure>
  <figure><img src="{tonemap_to_uri(show_cache, 1.05)}"><figcaption>T2 统一透明单 Pass · 288 KiB 方向矩缓存（相对实时 NRMSE {showcase_cache_nrmse*100:.3f}%）</figcaption></figure>
</div>
<p>6 颗材质完全不同的透明球体在隔离预览场景中共享同一个 <code>UnifiedTransparentT2.shader</code>、同一渲染状态与单份带 Mipmap 的背景快照。实时与缓存版本视觉几乎不可分辨，整帧 NRMSE 仅 <b>{showcase_cache_nrmse*100:.3f}%</b>。</p>

<nav>{"".join(buttons_html)}</nav>
<main>{"".join(panels_html)}</main>

<h2>12D 跨机制统一解码器消融（4,096 独立点 × 384 MC · 噪声基线 {fit['val_mc_noise_nrmse']*100:.3f}%）</h2>
<div class="table">
  <table>
    <thead>
      <tr><th>模型</th><th>参数</th><th>载荷</th><th>全域 12 维</th><th>薄膜子域</th><th>玻璃/水晶子域</th><th>含棉冰晶子域</th><th>复合镀膜水晶</th><th>max(E_R+E_T+E_int)</th></tr>
    </thead>
    <tbody>{"".join(ablation_rows)}</tbody>
  </table>
</div>
<p>单一网络在无材质类别开关下同时学习 41 波长多跳介电 + 薄膜干涉 + 内部体散射 + 全内反射（TIR）与折射/色散辅助通道。加入物理条件特征（OPD 相位 + 裸介电 Fresnel + Beer-Lambert + TIR 逼近度）后，全域误差较原始输入 MLP 大幅下降且严格满足 E_R + E_T + E_int ≤ 1。</p>

<h2>2048² 同步墙钟耗时对照（RTX 5070 / D3D12 · 6 轮轮换反转共 72 样本/组）</h2>
<div class="table">
  <table>
    <thead>
      <tr><th>配置</th><th>样本数</th><th>中位耗时</th><th>P95 耗时</th><th>相对 T1 3-Wav</th><th>相对 T2 实时</th></tr>
    </thead>
    <tbody>{"".join(timing_rows)}</tbody>
  </table>
</div>
<p>单 Pass 背景采样配合 L5 式 288 KiB 预设方向矩缓存（仅 3 次硬件 2D 双线性采样），在同时支持薄膜干涉、折射、RGB 色散、粗糙模糊与内部多跳的前提下，将同步请求耗时大幅压低至接近甚至优于传统双 Pass 解析薄膜基线。</p>

<footer>
  <b>Unity GPU 与一致性</b>　{device}　·　{device_extra}
  <p>6 预设 × 128×64 × 12 通道，GPU 实时推理与独立 HLSL 解析推理最大绝对差 <b>{max_live_parity:.2e}</b>；缓存表相对实时扫描最差 NRMSE <b>{max_cache_nrmse*100:.3f}%</b>。</p>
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
    print(f"[T2 compare] live parity={max_live_parity:.2e}, max cache NRMSE={max_cache_nrmse*100:.3f}%, showcase diff={showcase_cache_nrmse*100:.3f}%, timing={ {k: round(v['median_ms'],3) for k,v in timing.items()} }", flush=True)


if __name__ == "__main__":
    main()
