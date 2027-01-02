"""T1.0 Verification & Self-Contained HTML Comparison Page Generator.

Reconstructs the exported HLSL MLP directly from Runtime/T10Weights.hlsl, verifies
GPU-vs-CPU parity on Unity readbacks, computes 81-wavelength reference sweeps and
sphere slices, and renders Offline~/results/T10/compare.html.
"""
from pathlib import Path
import base64
import hashlib
import io
import json
import math
import re
import numpy as np
from PIL import Image
import torch

from t10_spectral import (
    OUT, PRESETS, ROOT, WEIGHTS, belcour_analytic_baseline, physics_components,
    spectral_airy_reference, three_wavelength_baseline,
)

GPU_DIR = OUT / "gpu"
SWEEP_W, SWEEP_H = 256, 128
SPHERE_SIZE = 256


def parse_hlsl_mlp(path: Path):
    """Parse T10DeltaNetwork from HLSL to independently verify exported weights."""
    text = path.read_text(encoding="utf-8")
    # Match lines like: float4 a0 = float4(...) + x0.x * float4(...) ... ;
    stmt_re = re.compile(r"float([34])\s+([a-z]+\d+)\s*=\s*(.*?);", re.S)
    vec_re = re.compile(r"float[34]\(([^)]+)\)")
    layers = {"a": [], "b": [], "out": []}
    for dim_s, name, body in stmt_re.findall(text):
        prefix = re.match(r"([a-z]+)", name).group(1)
        vecs = [[float(v.strip()) for v in m.split(",")] for m in vec_re.findall(body)]
        bias = np.array(vecs[0], dtype=np.float32)
        cols = np.array(vecs[1:], dtype=np.float32)  # (in_dim, out_group)
        layers[prefix].append((bias, cols.T))  # weight: (out_group, in_dim)

    def stack_layer(entries):
        b = np.concatenate([e[0] for e in entries], axis=0)
        w = np.concatenate([e[1] for e in entries], axis=0)
        return torch.from_numpy(w), torch.from_numpy(b)

    return [stack_layer(layers[k]) for k in ("a", "b", "out")]


def eval_hlsl_mlp(layers, x: torch.Tensor):
    r_base, t_base, h = physics_components(x)
    for idx, (w, b) in enumerate(layers):
        h = h @ w.T + b
        if idx < len(layers) - 1:
            h = h / (1.0 + torch.exp(-h))
    r = (r_base + h[:, :3]).clamp(0.0, 1.0)
    t = (t_base + h[:, 3:]).clamp(0.0, 1.0)
    tot = (r + t).clamp_min(1.0)
    return r / tot, t / tot


def lin_to_srgb_u8(img: np.ndarray) -> np.ndarray:
    x = np.clip(img, 0.0, 1.0)
    s = np.where(x <= 0.0031308, 12.92 * x, 1.055 * (np.maximum(x, 1e-12) ** (1.0 / 2.4)) - 0.055)
    return np.clip(np.round(s * 255.0), 0, 255).astype(np.uint8)


def to_data_uri(img_rgb: np.ndarray) -> str:
    im = Image.fromarray(lin_to_srgb_u8(img_rgb), mode="RGB")
    buf = io.BytesIO()
    im.save(buf, format="PNG", optimize=True)
    return "data:image/png;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def make_error_img(pred: np.ndarray, ref: np.ndarray, gain: float = 10.0) -> np.ndarray:
    return np.clip(np.abs(pred - ref) * gain, 0.0, 1.0)


def nrmse(pred: np.ndarray, ref: np.ndarray) -> float:
    return float(np.sqrt(np.mean((pred - ref) ** 2) / max(np.mean(ref ** 2), 1e-12)))


def build_sweep_grid(preset: dict) -> np.ndarray:
    # Matches Unity Blit UV convention: texel centers (i+0.5)/W, bottom-to-top in ReadPixels
    u = (np.arange(SWEEP_W, dtype=np.float32) + 0.5) / SWEEP_W
    v = (np.arange(SWEEP_H, dtype=np.float32) + 0.5) / SWEEP_H
    uu, vv = np.meshgrid(u, v)  # (H, W), row 0 = v=0 (bottom)
    d = uu * 2000.0
    cos_i = 0.02 + 0.98 * vv
    n1 = np.full_like(d, preset["n1"])
    n2 = np.full_like(d, preset["n2"])
    sig = np.full_like(d, preset["sigma"])
    ak = np.full_like(d, preset["abs_k"])
    return np.stack((cos_i, d, n1, n2, sig, ak), axis=-1).reshape(-1, 6)


def main():
    fit = json.loads((OUT / "fit.json").read_text(encoding="utf-8"))
    sha = hashlib.sha256(WEIGHTS.read_text(encoding="utf-8").encode()).hexdigest()
    assert sha == fit["weights_sha256"], "Weights SHA mismatch vs fit.json"

    layers = parse_hlsl_mlp(WEIGHTS)
    sweep_raw = np.fromfile(GPU_DIR / "sweep.bin", dtype=np.float32)
    sphere_raw = np.fromfile(GPU_DIR / "sphere.bin", dtype=np.float32)
    device = (GPU_DIR / "device.txt").read_text(encoding="utf-8").strip()

    preset_keys = list(PRESETS.keys())
    n_presets = len(preset_keys)
    # sweep.bin layout: [preset, mode(0..3), H, W, 4] (ReadPixels row 0 = bottom)
    sweep_gpu = sweep_raw.reshape(n_presets, 4, SWEEP_H, SWEEP_W, 4)[..., :3]
    sphere_gpu = sphere_raw.reshape(n_presets, 4, SPHERE_SIZE, SPHERE_SIZE, 4)[..., :3]

    max_parity_err = 0.0
    preset_reports = {}
    panels_html = []
    buttons_html = []

    for idx, key in enumerate(preset_keys):
        p = PRESETS[key]
        grid_x = build_sweep_grid(p)
        ref_r, ref_t = spectral_airy_reference(grid_x)
        ref_r = ref_r.reshape(SWEEP_H, SWEEP_W, 3)
        ref_t = ref_t.reshape(SWEEP_H, SWEEP_W, 3)
        bc_r, bc_t = belcour_analytic_baseline(grid_x)
        bc_r = bc_r.reshape(SWEEP_H, SWEEP_W, 3)
        bc_t = bc_t.reshape(SWEEP_H, SWEEP_W, 3)

        with torch.no_grad():
            cpu_r, cpu_t = eval_hlsl_mlp(layers, torch.from_numpy(grid_x))
        cpu_r = cpu_r.numpy().reshape(SWEEP_H, SWEEP_W, 3)
        cpu_t = cpu_t.numpy().reshape(SWEEP_H, SWEEP_W, 3)

        gpu_r = sweep_gpu[idx, 0]
        gpu_t = sweep_gpu[idx, 1]
        gpu_3w_r = sweep_gpu[idx, 2]
        gpu_3w_t = sweep_gpu[idx, 3]

        par_r = float(np.max(np.abs(gpu_r - cpu_r)))
        par_t = float(np.max(np.abs(gpu_t - cpu_t)))
        max_parity_err = max(max_parity_err, par_r, par_t)

        rep = {
            "label": p["label"],
            "n1": p["n1"], "n2": p["n2"], "sigma_nm": p["sigma"], "abs_k": p["abs_k"], "d_ref": p["d_ref"],
            "parity_max_abs": max(par_r, par_t),
            "neural_r_nrmse": nrmse(gpu_r, ref_r),
            "neural_t_nrmse": nrmse(gpu_t, ref_t),
            "three_wav_r_nrmse": nrmse(gpu_3w_r, ref_r),
            "three_wav_t_nrmse": nrmse(gpu_3w_t, ref_t),
            "belcour_r_nrmse": nrmse(bc_r, ref_r),
            "belcour_t_nrmse": nrmse(bc_t, ref_t),
            "max_rt_sum_gpu": float(np.max(gpu_r + gpu_t)),
        }
        preset_reports[key] = rep

        # Flip vertically for display so top = cosI=1.0 (normal incidence), bottom = cosI=0.02 (grazing)
        def fl(im):
            return im[::-1]

        sph_nr = fl(sphere_gpu[idx, 0])
        sph_nt = fl(sphere_gpu[idx, 1])
        sph_3r = fl(sphere_gpu[idx, 2])
        sph_3t = fl(sphere_gpu[idx, 3])

        # Also create visual side-by-side white-checkerboard background preview of T + R composition
        yy, xx = np.meshgrid(np.linspace(0, 1, SPHERE_SIZE), np.linspace(0, 1, SPHERE_SIZE), indexing="ij")
        chk = (((np.floor(xx * 10) + np.floor(yy * 10)) % 2) * 0.55 + 0.25)[..., None]
        # Mask sphere pixels using non-zero neural_r + neural_t
        mask = (np.max(sph_nr + sph_nt, axis=-1, keepdims=True) > 1e-4).astype(np.float32)
        comp_neural = chk * (1.0 - mask) + mask * np.clip(chk * sph_nt + sph_nr * 0.85, 0.0, 1.0)
        comp_3wav = chk * (1.0 - mask) + mask * np.clip(chk * sph_3t + sph_3r * 0.85, 0.0, 1.0)

        buttons_html.append(f'<button type="button">{p["label"]} (n₁={p["n1"]}, n₂={p["n2"]}, σ={int(p["sigma"])}nm)</button>')
        panels_html.append(f"""
        <section>
          <p><b>{p["label"]}</b> — n₁={p["n1"]} · n₂={p["n2"]} · σ_d={p["sigma"]:.0f} nm · k={p["abs_k"]:.5f} nm⁻¹ · 球体参考厚 {p["d_ref"]:.0f} nm。
          反射 NRMSE：Neural <b>{rep["neural_r_nrmse"]*100:.2f}%</b> vs 3-Wav {rep["three_wav_r_nrmse"]*100:.2f}% vs Belcour {rep["belcour_r_nrmse"]*100:.2f}%；
          透射 NRMSE：Neural <b>{rep["neural_t_nrmse"]*100:.2f}%</b> vs 3-Wav {rep["three_wav_t_nrmse"]*100:.2f}%；GPU R+T 上界 <b>{rep["max_rt_sum_gpu"]:.6f}</b>。</p>

          <h3>参数面扫描 · 反射率 R（横轴膜厚 0→2000 nm，纵轴掠射→法向）</h3>
          <div class="grid">
            <figure><img src="{to_data_uri(fl(ref_r))}"><figcaption>81-λ 全光谱参考 R</figcaption></figure>
            <figure><img src="{to_data_uri(fl(gpu_r))}"><figcaption>Unity GPU Neural R ({rep["neural_r_nrmse"]*100:.2f}%)</figcaption></figure>
            <figure><img src="{to_data_uri(fl(gpu_3w_r))}"><figcaption>Unity GPU 3-Wav Airy R ({rep["three_wav_r_nrmse"]*100:.2f}%)</figcaption></figure>
            <figure><img src="{to_data_uri(fl(bc_r))}"><figcaption>Belcour 2017 解析 R ({rep["belcour_r_nrmse"]*100:.2f}%)</figcaption></figure>
            <figure><img src="{to_data_uri(make_error_img(fl(gpu_r), fl(ref_r), 10.0))}"><figcaption>Neural |误差| ×10</figcaption></figure>
          </div>

          <h3>参数面扫描 · 互补透射率 T（横轴膜厚 0→2000 nm，纵轴掠射→法向）</h3>
          <div class="grid">
            <figure><img src="{to_data_uri(fl(ref_t))}"><figcaption>81-λ 全光谱参考 T</figcaption></figure>
            <figure><img src="{to_data_uri(fl(gpu_t))}"><figcaption>Unity GPU Neural T ({rep["neural_t_nrmse"]*100:.2f}%)</figcaption></figure>
            <figure><img src="{to_data_uri(fl(gpu_3w_t))}"><figcaption>Unity GPU 3-Wav Airy T ({rep["three_wav_t_nrmse"]*100:.2f}%)</figcaption></figure>
            <figure><img src="{to_data_uri(make_error_img(fl(gpu_t), fl(ref_t), 10.0))}"><figcaption>Neural T |误差| ×10</figcaption></figure>
          </div>

          <h3>Unity 3D 球体实测（d = {p["d_ref"]:.0f} nm，含棋盘格透明合成预览）</h3>
          <div class="grid">
            <figure><img src="{to_data_uri(sph_nr)}"><figcaption>GPU Neural R</figcaption></figure>
            <figure><img src="{to_data_uri(sph_nt)}"><figcaption>GPU Neural 互补透射 T</figcaption></figure>
            <figure><img src="{to_data_uri(comp_neural)}"><figcaption>Neural 背景透射 + 反射合成</figcaption></figure>
            <figure><img src="{to_data_uri(sph_3r)}"><figcaption>GPU 3-Wav R（厚膜混叠对照）</figcaption></figure>
            <figure><img src="{to_data_uri(comp_3wav)}"><figcaption>3-Wav 背景合成对照</figcaption></figure>
          </div>
        </section>
        """)

    # Build ablation table rows
    rows = []
    def add_row(label, params_str, payload_str, m, highlight=False):
        cls = ' class="hi"' if highlight else ""
        rows.append(
            f"<tr{cls}><td>{label}</td><td>{params_str}</td><td>{payload_str}</td>"
            f"<td>{m['full']['nrmse']*100:.2f}%</td><td>{m['full']['nrmse_r']*100:.2f}%</td>"
            f"<td>{m['full']['nrmse_t']*100:.2f}%</td><td>{m['thick']['nrmse']*100:.2f}%</td>"
            f"<td>{m['gap_900_1100']['nrmse']*100:.2f}%</td><td>{m['grazing']['nrmse']*100:.2f}%</td></tr>"
        )

    add_row("3-Wavelength Airy（630/532/465 nm 基线）", "解析", "0 B", fit["baselines"]["airy_3wavelength"]["metrics"])
    add_row("Belcour 2017（解析 CIE 近似，未含 σ_d）", "解析", "0 B", fit["baselines"]["belcour_2017"]["metrics"])
    add_row("6D 粗糙线性插值 LUT (4×16×4×4×3×2)", "6,144×6", f"{fit['baselines']['lut_6d_coarse']['payload_bytes']//1024} KiB",
            fit["baselines"]["lut_6d_coarse"]["metrics"])

    nice_names = {
        "raw_mlp_32": "消融：原始输入 MLP (6→32→32→6，无相位编码)",
        "physics_mlp_16": "物理相位编码 MLP (16→16→16→6)",
        "physics_mlp_24": "物理相位编码 MLP (16→24→24→6)",
        "physics_mlp_32": "物理相位编码 MLP (16→32→32→6)",
    }
    for k, info in fit["models"].items():
        is_dep = (k == fit["deployed"])
        label = nice_names.get(k, k) + (" · 已部署" if is_dep else "")
        add_row(label, str(info["parameters"]), f"{info['payload_bytes']} B", info["metrics"], highlight=is_dep)

    dep = fit["models"][fit["deployed"]]
    avg_gpu_r = float(np.mean([r["neural_r_nrmse"] for r in preset_reports.values()]))
    avg_gpu_t = float(np.mean([r["neural_t_nrmse"] for r in preset_reports.values()]))

    gpu_report = {
        "device": device,
        "weights_sha256": sha,
        "deployed": fit["deployed"],
        "max_gpu_cpu_abs_diff": max_parity_err,
        "presets": preset_reports,
    }
    (OUT / "gpu.json").write_text(json.dumps(gpu_report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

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
<title>Neural Transparent · T1.0 全光谱薄膜干涉神经核</title>
<style>{css}</style>
<header>
  <div><small>NEURAL TRANSPARENT　/　T1.0</small><h1>全光谱薄膜干涉神经核（油膜 / 肥皂泡 / 镀膜）</h1></div>
  <div>
    全域拟合 <b>{dep['metrics']['full']['nrmse']*100:.2f}%</b>　·　留出膜厚段 <b>{dep['metrics']['gap_900_1100']['nrmse']*100:.2f}%</b>　·　GPU 均差 <b>R {avg_gpu_r*100:.2f}% / T {avg_gpu_t*100:.2f}%</b>
    <p>{fit['deployed']} · {dep['parameters']} 参数 ({dep['payload_bytes']} B) · FP16 量化常量 / FP32 HLSL 运算</p>
  </div>
</header>

<nav>{"".join(buttons_html)}</nav>
<main>{"".join(panels_html)}</main>

<h2>6D 连续参数空间消融对照（32,768 独立测试点 · 81 波长 CIE × 9 节点相干积分）</h2>
<div class="table">
  <table>
    <thead>
      <tr>
        <th>方法</th><th>参数</th><th>载荷</th><th>全域联合</th><th>反射 R</th><th>透射 T</th><th>厚膜 ≥800nm</th><th>留出 900–1100nm</th><th>掠射 cos&lt;0.15</th>
      </tr>
    </thead>
    <tbody>{"".join(rows)}</tbody>
  </table>
</div>
<p>参数域：cosI ∈ [0.02, 1]，膜厚 d ∈ [0, 2000] nm（训练留出 900–1100 nm），n₁ ∈ [1.2, 2.2]，n₂ ∈ [1.0, 2.0]，膜厚相干方差 σ_d ∈ [0, 150] nm，单程吸收 k ∈ [0, 0.0012] nm⁻¹。原始输入 MLP 因频谱偏置无法拟合高频彩色条纹；3-Wav 基线在厚膜与半相干域出现剧烈彩虹混叠；显式非相干基线 + OPD 相位编码 MLP 全域误差大幅领先且严格保持 R + T ≤ 1。</p>

<footer>
  <b>Unity GPU 一致性</b>　{device}
  <p>5 组预设 × 256×128 线性浮点扫描（163,840 点 × R/T），Unity GPU 推理与独立解析 HLSL 的离线推理最大绝对差 <b>{max_parity_err:.2e}</b>。</p>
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
    print(f"[T1.0 compare] max GPU-CPU diff = {max_parity_err:.3e}, wrote {out_html.relative_to(ROOT)}", flush=True)


if __name__ == "__main__":
    main()
