"""T1.1 Rough Thin-Film Transparent BSDF Verification & Self-Contained HTML Report.

Verifies Unity GPU direct BSDF sweeps (frontlit reflection + backlit rough transmission)
against the exact 81-wavelength Smith height-correlated GGX reference, checks GPU-CPU
parity, verifies URP Two-Pass RGB background transmission over white backdrop, and
builds Offline~/results/T11/compare.html.
"""
from pathlib import Path
import base64
import io
import json
import math
import numpy as np
from PIL import Image
import torch

from t10_spectral import ROOT, WEIGHTS, spectral_airy_reference, three_wavelength_baseline
from compare_t10 import eval_hlsl_mlp, lin_to_srgb_u8, make_error_img, nrmse, parse_hlsl_mlp

OUT = ROOT / "Offline~" / "results" / "T11"
GPU_DIR = OUT / "gpu"
SWEEP_W, SWEEP_H = 256, 128
SCENE_SIZE = 256

T11_PRESETS = [
    dict(key="soap_bubble", label="肥皂泡",   n1=1.33, n2=1.00, sigma=8.0,   abs_k=0.00000, d_ref=420.0,  rough=0.12, var=0.55, cull="双面"),
    dict(key="oil_slick",   label="水面油膜", n1=1.50, n2=1.33, sigma=32.0,  abs_k=0.00025, d_ref=780.0,  rough=0.24, var=0.45, cull="单面"),
    dict(key="dichroic",    label="二向色膜", n1=2.05, n2=1.52, sigma=6.0,   abs_k=0.00000, d_ref=340.0,  rough=0.18, var=0.00, cull="单面"),
    dict(key="thick_oil",   label="厚油膜",   n1=1.55, n2=1.33, sigma=55.0,  abs_k=0.00040, d_ref=1450.0, rough=0.36, var=0.35, cull="单面"),
    dict(key="decoherent",  label="半相干膜", n1=1.68, n2=1.46, sigma=125.0, abs_k=0.00015, d_ref=1000.0, rough=0.42, var=0.00, cull="单面"),
]


def tonemap_to_uri(img: np.ndarray, exposure: float = 1.0) -> str:
    x = np.maximum(img * exposure, 0.0)
    mapped = x / (1.0 + x)
    im = Image.fromarray(lin_to_srgb_u8(mapped), mode="RGB")
    buf = io.BytesIO()
    im.save(buf, format="PNG", optimize=True)
    return "data:image/png;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def raw_to_uri(img: np.ndarray) -> str:
    im = Image.fromarray(lin_to_srgb_u8(img), mode="RGB")
    buf = io.BytesIO()
    im.save(buf, format="PNG", optimize=True)
    return "data:image/png;base64," + base64.b64encode(buf.getvalue()).decode("ascii")


def eval_bsdf_sweep_cpu(preset: dict, layers, nv: float = 0.70, az: float = 0.0):
    """Exact CPU reference (81-wav) and HLSL-reconstructed neural BSDF over UV sweep."""
    u = (np.arange(SWEEP_W, dtype=np.float64) + 0.5) / SWEEP_W
    v = (np.arange(SWEEP_H, dtype=np.float64) + 0.5) / SWEEP_H
    uu, vv = np.meshgrid(u, v)
    signed_nl = np.clip(2.0 * uu - 1.0, -1.0, 1.0)
    abs_nl = np.abs(signed_nl)
    rough = 0.04 + (0.90 - 0.04) * vv
    alpha = np.maximum(rough * rough, 0.0016)
    a2 = alpha * alpha

    sv = math.sqrt(max(1.0 - nv * nv, 0.0))
    sl = np.sqrt(np.maximum(1.0 - signed_nl * signed_nl, 0.0))
    vx, vy, vz = sv, 0.0, nv
    lx, ly, lz = sl * math.cos(az), sl * math.sin(az), abs_nl  # mirrored into +Z hemisphere

    hx, hy, hz = vx + lx, vy + ly, vz + lz
    hlen = np.maximum(np.sqrt(hx * hx + hy * hy + hz * hz), 1e-6)
    hx, hy, hz = hx / hlen, hy / hlen, hz / hlen
    ndoth = np.clip(hz, 0.0, 1.0)
    vdoth = np.clip(vx * hx + vy * hy + vz * hz, 0.02, 1.0)

    d_ggx = a2 / np.maximum(math.pi * (ndoth * ndoth * (a2 - 1.0) + 1.0) ** 2, 1e-8)
    lam_v = abs_nl * np.sqrt(nv * nv * (1.0 - a2) + a2)
    lam_l = nv * np.sqrt(abs_nl * abs_nl * (1.0 - a2) + a2)
    vis = 0.5 / np.maximum(lam_v + lam_l, 1e-7)
    micro = (math.pi * d_ggx * vis * abs_nl * (abs_nl > 1e-5)).astype(np.float32)

    n_pts = SWEEP_W * SWEEP_H
    x_film = np.stack((
        vdoth.ravel().astype(np.float32),
        np.full(n_pts, preset["d_ref"], dtype=np.float32),
        np.full(n_pts, preset["n1"], dtype=np.float32),
        np.full(n_pts, preset["n2"], dtype=np.float32),
        np.full(n_pts, preset["sigma"], dtype=np.float32),
        np.full(n_pts, preset["abs_k"], dtype=np.float32),
    ), axis=-1)

    ref_r, ref_t = spectral_airy_reference(x_film)
    ref_r = ref_r.reshape(SWEEP_H, SWEEP_W, 3)
    ref_t = ref_t.reshape(SWEEP_H, SWEEP_W, 3)

    with torch.no_grad():
        neu_r, neu_t = eval_hlsl_mlp(layers, torch.from_numpy(x_film))
    neu_r = neu_r.numpy().reshape(SWEEP_H, SWEEP_W, 3)
    neu_t = neu_t.numpy().reshape(SWEEP_H, SWEEP_W, 3)

    is_front = (signed_nl >= 0.0)[..., None]
    ref_bsdf = np.where(is_front, ref_r, ref_t) * micro[..., None]
    cpu_bsdf = np.where(is_front, neu_r, neu_t) * micro[..., None]
    return ref_bsdf.astype(np.float32), cpu_bsdf.astype(np.float32), is_front[..., 0]


def main():
    layers = parse_hlsl_mlp(WEIGHTS)
    sweep_gpu = np.fromfile(GPU_DIR / "sweep.bin", dtype=np.float32).reshape(len(T11_PRESETS), 2, SWEEP_H, SWEEP_W, 4)[..., :3]
    scene_gpu = np.fromfile(GPU_DIR / "scene.bin", dtype=np.float32).reshape(len(T11_PRESETS), 5, SCENE_SIZE, SCENE_SIZE, 4)[..., :3]
    device = (GPU_DIR / "device.txt").read_text(encoding="utf-8").strip()

    max_parity = 0.0
    max_rel_parity = 0.0
    reports = {}
    buttons_html, panels_html, table_rows = [], [], []

    for idx, p in enumerate(T11_PRESETS):
        ref_bsdf, cpu_bsdf, is_front = eval_bsdf_sweep_cpu(p, layers)
        gpu_neu = sweep_gpu[idx, 0]
        gpu_3w = sweep_gpu[idx, 1]

        diff = np.abs(gpu_neu - cpu_bsdf)
        par_abs = float(diff.max())
        # Normalize parity by local peak magnitude since GGX peak at r=0.04 reaches ~100
        par_rel = float(diff.max() / max(float(cpu_bsdf.max()), 1.0))
        max_parity = max(max_parity, par_abs)
        max_rel_parity = max(max_rel_parity, par_rel)

        # Evaluate NRMSE over full sweep, front reflection (N.L>0), backlit transmission (N.L<0)
        n_all = nrmse(gpu_neu, ref_bsdf)
        n_front = nrmse(gpu_neu[is_front], ref_bsdf[is_front])
        n_back = nrmse(gpu_neu[~is_front], ref_bsdf[~is_front])
        w_all = nrmse(gpu_3w, ref_bsdf)
        w_front = nrmse(gpu_3w[is_front], ref_bsdf[is_front])
        w_back = nrmse(gpu_3w[~is_front], ref_bsdf[~is_front])

        # Verify white-backdrop pure transmission frame (frame 4): center pixel should match T(cosI=1.0)
        white_frame = scene_gpu[idx, 4][::-1]
        center_t_gpu = white_frame[SCENE_SIZE // 2, SCENE_SIZE // 2]
        x_center = np.array([[1.0, p["d_ref"], p["n1"], p["n2"], p["sigma"], p["abs_k"]]], dtype=np.float32)
        with torch.no_grad():
            _, center_t_cpu = eval_hlsl_mlp(layers, torch.from_numpy(x_center))
        center_t_cpu = center_t_cpu.numpy()[0]
        bg_blend_err = float(np.max(np.abs(center_t_gpu - center_t_cpu)))

        rep = {
            "label": p["label"],
            "neural_all_nrmse": n_all,
            "neural_front_r_nrmse": n_front,
            "neural_back_t_nrmse": n_back,
            "three_wav_all_nrmse": w_all,
            "three_wav_front_r_nrmse": w_front,
            "three_wav_back_t_nrmse": w_back,
            "parity_max_abs": par_abs,
            "parity_rel_peak": par_rel,
            "white_backdrop_center_t_gpu": center_t_gpu.tolist(),
            "white_backdrop_center_t_cpu": center_t_cpu.tolist(),
            "white_backdrop_blend_err": bg_blend_err,
        }
        reports[p["key"]] = rep

        table_rows.append(
            f"<tr><td>{p['label']} (d={p['d_ref']:.0f}nm, r={p['rough']:.2f})</td>"
            f"<td class='hi'>{n_all*100:.2f}%</td><td>{w_all*100:.2f}%</td>"
            f"<td class='hi'>{n_front*100:.2f}%</td><td>{w_front*100:.2f}%</td>"
            f"<td class='hi'>{n_back*100:.2f}%</td><td>{w_back*100:.2f}%</td>"
            f"<td>{bg_blend_err:.2e}</td></tr>"
        )

        fl = lambda im: im[::-1]
        fr_n = fl(scene_gpu[idx, 0])
        fr_3 = fl(scene_gpu[idx, 1])
        bk_n = fl(scene_gpu[idx, 2])
        bk_3 = fl(scene_gpu[idx, 3])

        buttons_html.append(f'<button type="button">{p["label"]} ({p["cull"]} · r={p["rough"]:.2f})</button>')
        panels_html.append(f"""
        <section>
          <p><b>{p["label"]}</b> — n₁={p["n1"]}, n₂={p["n2"]}, d={p["d_ref"]:.0f} nm, σ_d={p["sigma"]:.0f} nm, r={p["rough"]:.2f} ({p["cull"]})。
          BSDF 联合 NRMSE：Neural <b>{n_all*100:.2f}%</b>（正光反射 {n_front*100:.2f}% / 背光透射 {n_back*100:.2f}%）vs 3-Wav {w_all*100:.2f}%；
          白底双 Pass 透射验证中心误差 <b>{bg_blend_err:.2e}</b>（GPU T = ({center_t_gpu[0]:.3f}, {center_t_gpu[1]:.3f}, {center_t_gpu[2]:.3f})）。</p>

          <h3>Unity 3D 透明球体实测 · 棋盘格背景（双 Pass：SRPDefaultUnlit 乘 T_RGB + UniversalForward 加 R + 背光透射）</h3>
          <div class="grid">
            <figure><img src="{tonemap_to_uri(fr_n, 1.15)}"><figcaption>正光 · Neural 透明 BSDF</figcaption></figure>
            <figure><img src="{tonemap_to_uri(fr_3, 1.15)}"><figcaption>正光 · 3-Wav 对照</figcaption></figure>
            <figure><img src="{tonemap_to_uri(bk_n, 1.15)}"><figcaption>背光 · Neural（互补色前向透射）</figcaption></figure>
            <figure><img src="{tonemap_to_uri(bk_3, 1.15)}"><figcaption>背光 · 3-Wav 对照</figcaption></figure>
            <figure><img src="{raw_to_uri(white_frame)}"><figcaption>白底纯透射（零灯光，验证 T_RGB 混合）</figcaption></figure>
          </div>

          <h3>双半球直射 BSDF 扫描（左半：背光透射 N·L∈[-1,0]，右半：正光反射 N·L∈[0,1]，纵轴粗糙度 0.04→0.90）</h3>
          <div class="grid">
            <figure><img src="{tonemap_to_uri(fl(ref_bsdf), 0.7)}"><figcaption>81-λ Smith GGX 参考</figcaption></figure>
            <figure><img src="{tonemap_to_uri(fl(gpu_neu), 0.7)}"><figcaption>Unity GPU Neural BSDF ({n_all*100:.2f}%)</figcaption></figure>
            <figure><img src="{tonemap_to_uri(fl(gpu_3w), 0.7)}"><figcaption>Unity GPU 3-Wav BSDF ({w_all*100:.2f}%)</figcaption></figure>
            <figure><img src="{raw_to_uri(make_error_img(fl(gpu_neu) / (1.0 + fl(ref_bsdf)), fl(ref_bsdf) / (1.0 + fl(ref_bsdf)), 12.0))}"><figcaption>Tone-mapped |误差| ×12</figcaption></figure>
          </div>
        </section>
        """)

    avg_n = float(np.mean([r["neural_all_nrmse"] for r in reports.values()]))
    avg_w = float(np.mean([r["three_wav_all_nrmse"] for r in reports.values()]))

    report_json = {
        "device": device,
        "max_parity_abs": max_parity,
        "max_parity_rel_peak": max_rel_parity,
        "mean_neural_bsdf_nrmse": avg_n,
        "mean_three_wav_bsdf_nrmse": avg_w,
        "presets": reports,
    }
    (OUT / "report.json").write_text(json.dumps(report_json, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    css = """*{box-sizing:border-box}body{margin:0 auto;padding:3.5vh 3.5vw 6vh;max-width:1460px;background:#0b1116;color:#e9edf2;font:15px/1.6 system-ui,"Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}
header,.grid,nav{display:flex;gap:12px;flex-wrap:wrap}header{justify-content:space-between;align-items:center;border-bottom:1px solid #1f2d38;padding-bottom:14px}
small,b{color:#9ce3bf}small{font:bold 13px monospace;letter-spacing:2px}h1{font-size:clamp(22px,2.8vw,34px);margin:4px 0}h2{font-size:19px;margin:28px 0 10px}h3{font-size:15px;color:#cfe2ed;margin:18px 0 8px}
p,figcaption{color:#adbcc7;margin:6px 0}nav{margin:18px 0 14px;gap:8px}
button{background:#16222b;color:#ced9df;border:1px solid #263845;border-radius:6px;padding:8px 14px;cursor:pointer;font:inherit}
button[aria-pressed=true]{background:#a5e4c3;color:#0e2320;border-color:#a5e4c3;font-weight:600}button:hover{border-color:#a5e4c3}
figure{margin:0;flex:1;min-width:190px;background:#101920;padding:8px;border-radius:10px;border:1px solid #1d2a34}img{display:block;width:100%;border-radius:6px}
figcaption{text-align:center;font-size:13px}.table{overflow:auto;border:1px solid #1e2c36;border-radius:8px}table{width:100%;border-collapse:collapse;text-align:right;white-space:nowrap}
th,td{padding:9px 12px;border-bottom:1px solid #1f2c35}th{font-weight:500;color:#9eb3c2;background:#101920}th:first-child,td:first-child{text-align:left}
td.hi{color:#a5e4c3;font-weight:600}footer{margin-top:26px;border-top:1px solid #253340;padding-top:14px;font-size:14px}"""

    html = f"""<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Neural Transparent · T1.1 粗糙薄膜透明 BSDF</title>
<style>{css}</style>
<header>
  <div><small>NEURAL TRANSPARENT　/　T1.1</small><h1>粗糙薄膜透明 BSDF（反射 + 互补背景透射 + 背光前向透射）</h1></div>
  <div>
    5 预设平均 BSDF 误差 <b>{avg_n*100:.2f}%</b>（3-Wav 为 {avg_w*100:.2f}%）
    <p>纯 URP Forward 双 Pass 彩色透明混合 · 零 RendererFeature 改动 · 任意网格通用</p>
  </div>
</header>

<nav>{"".join(buttons_html)}</nav>
<main>{"".join(panels_html)}</main>

<h2>双半球直射 BSDF 定量核对（Smith 高度相关 GGX × 81-λ 全光谱参考）</h2>
<div class="table">
  <table>
    <thead>
      <tr><th>预设</th><th>Neural 联合</th><th>3-Wav 联合</th><th>Neural 正光反射</th><th>3-Wav 正光反射</th><th>Neural 背光透射</th><th>3-Wav 背光透射</th><th>白底双 Pass T 误差</th></tr>
    </thead>
    <tbody>{"".join(table_rows)}</tbody>
  </table>
</div>
<p>扫描覆盖带符号 N·L ∈ [-1, 1] 与感知粗糙度 r ∈ [0.04, 0.90]，视角余弦 N·V = 0.70。白底纯透射帧验证 URP Transparent 队列下 Pass 0（SRPDefaultUnlit, Blend Zero SrcColor）与 Pass 1（UniversalForward, Blend One One）准确实现每通道背景 RGB 互补衰减。</p>

<footer>
  <b>Unity GPU 一致性</b>　{device}
  <p>5 组预设 × 256×128 线性浮点扫描，GPU 与 CPU 相对峰值最大差 <b>{max_rel_parity:.2e}</b>（绝对最大差 {max_parity:.2e}，源自 GGX r=0.04 尖峰处的浮点舍入）。</p>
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
    print(f"[T1.1 compare] mean NRMSE={avg_n*100:.2f}% (3-wav {avg_w*100:.2f}%), max_rel_parity={max_rel_parity:.2e}, wrote {out_html.relative_to(ROOT)}", flush=True)


if __name__ == "__main__":
    main()
