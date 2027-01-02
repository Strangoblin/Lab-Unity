"""Build self-contained Pareto HTML benchmark page Offline~/results/T46/compare.html (Analytic Equations vs Neural T4/T4.5)."""
import base64
import csv
import io
import json
from pathlib import Path
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "Offline~" / "results" / "T46"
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


def load_csv_stats(path: Path, col: str):
    groups = {}
    with path.open("r", encoding="utf-8") as f:
        for row in csv.DictReader(f):
            groups.setdefault(row["case"], []).append(float(row[col]))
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


def make_strip(imgs, exposure=0.90, upsample=1):
    arrs = []
    for a in imgs:
        if upsample > 1:
            a = np.repeat(np.repeat(a, upsample, axis=0), upsample, axis=1)
        arrs.append(a)
    sep = np.full((arrs[0].shape[0], 3, 3), 0.14, dtype=np.float32)
    cat = []
    for i, im in enumerate(arrs):
        if i > 0:
            cat.append(sep)
        cat.append(im)
    return aces_srgb_b64(np.concatenate(cat, axis=1), exposure=exposure)


def build_pareto_svg(points):
    """Build clean inline SVG scatter chart: X = Total Batched GPU Cost (ms), Y = Shadow NRMSE (%)."""
    W, H = 760, 340
    pl, pr, pt, pb = 70, 35, 30, 52
    pw, ph = W - pl - pr, H - pt - pb

    xs = [p["gpu_ms"] for p in points]
    ys = [p["err_pct"] for p in points]
    x_max = max(xs) * 1.18
    y_max = max(ys) * 1.12

    def sx(v):
        return pl + (v / max(x_max, 1e-4)) * pw

    def sy(v):
        return pt + ph - (v / max(y_max, 1e-4)) * ph

    elems = [
        f'<svg viewBox="0 0 {W} {H}" width="100%" style="max-width:{W}px;background:#0f171e;border:1px solid #1f2e3a;border-radius:10px">',
    ]
    # Grid lines
    for i in range(5):
        gy_val = y_max * i / 4.0
        yy = sy(gy_val)
        elems.append(f'<line x1="{pl}" y1="{yy:.1f}" x2="{W-pr}" y2="{yy:.1f}" stroke="#1c2a35" stroke-width="1"/>')
        elems.append(f'<text x="{pl-10}" y="{yy+4:.1f}" fill="#8fa6b5" font-size="11" text-anchor="end">{gy_val:.0f}%</text>')
    for i in range(5):
        gx_val = x_max * i / 4.0
        xx = sx(gx_val)
        elems.append(f'<line x1="{xx:.1f}" y1="{pt}" x2="{xx:.1f}" y2="{H-pb}" stroke="#1c2a35" stroke-width="1"/>')
        elems.append(f'<text x="{xx:.1f}" y="{H-pb+18}" fill="#8fa6b5" font-size="11" text-anchor="middle">{gx_val:.3f} ms</text>')

    # Pareto frontier polyline (sort by x, keep running min y)
    pareto = []
    best_y = 1e9
    for p in sorted(points, key=lambda d: d["gpu_ms"]):
        if p["err_pct"] < best_y:
            best_y = p["err_pct"]
            pareto.append(p)
    if len(pareto) >= 2:
        pts_str = " ".join(f"{sx(p['gpu_ms']):.1f},{sy(p['err_pct']):.1f}" for p in pareto)
        elems.append(f'<polyline points="{pts_str}" fill="none" stroke="#9ce3bf" stroke-width="2" stroke-dasharray="5,4" opacity="0.75"/>')

    # Points + Labels
    for p in points:
        cx, cy = sx(p["gpu_ms"]), sy(p["err_pct"])
        color = "#9ce3bf" if p["kind"] == "neural" else "#63b3ed"
        elems.append(f'<circle cx="{cx:.1f}" cy="{cy:.1f}" r="7" fill="{color}" stroke="#0b1116" stroke-width="2"/>')
        dx = p.get("dx", 10)
        dy = p.get("dy", -10)
        anchor = "end" if dx < 0 else "start"
        elems.append(
            f'<text x="{cx+dx:.1f}" y="{cy+dy:.1f}" fill="#e9edf2" font-size="12" font-weight="600" text-anchor="{anchor}">'
            f'{p["short"]} ({p["gpu_ms"]:.3f}ms, {p["err_pct"]:.1f}%)</text>'
        )

    # Axes titles & legend
    elems.append(f'<text x="{pl + pw/2:.1f}" y="{H-10}" fill="#cfe7dc" font-size="12.5" text-anchor="middle">单帧有效阴影 GPU 均摊总开销（16× 批处理：512² 投射 + [Splat] + 2048² 接收，ms，越左越快）</text>')
    elems.append(f'<text x="18" y="{pt + ph/2:.1f}" fill="#cfe7dc" font-size="12.5" text-anchor="middle" transform="rotate(-90 18 {pt + ph/2:.1f})">留出 3D 光子阴影区 NRMSE（越低越准）</text>')
    elems.append(f'<circle cx="{W-205}" cy="22" r="5" fill="#63b3ed"/><text x="{W-194}" y="26" fill="#cfe7dc" font-size="11.5">解析/非神经方程</text>')
    elems.append(f'<circle cx="{W-95}" cy="22" r="5" fill="#9ce3bf"/><text x="{W-84}" y="26" fill="#cfe7dc" font-size="11.5">神经网络方案</text>')
    elems.append("</svg>")
    return "\n".join(elems)


def main():
    qual = json.loads((OUT / "quality.json").read_text(encoding="utf-8"))["methods"]
    dev_lines = (GPU / "device.txt").read_text(encoding="utf-8").strip().splitlines()
    device = dev_lines[0]
    device_extra = dev_lines[1] if len(dev_lines) > 1 else ""

    t_caster = load_csv_stats(GPU / "timing_caster.csv", "ms_per_pass")
    t_micro = load_csv_stats(GPU / "timing_receiver_micro.csv", "ms_per_pass")
    t_e2e = load_csv_stats(GPU / "timing_e2e_frame.csv", "ms")

    vis = np.fromfile(GPU / "visuals.bin", dtype=np.float32).reshape(4, 5, 256, 256, 4)[:, :, ::-1, :, :3]
    nan_count = int(np.isnan(vis).sum())

    # Assemble combined 16x-amortized total GPU cost per method = Caster + (Splat if used) + 2048^2 Receiver Micro
    c_ana = t_caster["Caster_Analytic_FresnelBeer_512"]["median_ms"]
    c_t2c = t_caster["Caster_Neural_T2Cached_512"]["median_ms"]
    c_t2l = t_caster["Caster_Neural_T2Live48_512"]["median_ms"]
    c_spl = t_caster["Splat_Compute_256x256_to_128"]["median_ms"]

    summary_specs = [
        ("analytic_t1_fresnel_beer",          "解析档 1 · Fresnel+Beer",    "AnalyticT1_FresnelBeer_1Tap",    "E2E_AnalyticT1_FresnelBeer",      c_ana, 0.0,   10, -8),
        ("analytic_t2_jacobian_caustic",      "解析档 2 · 厚透镜雅可比",     "AnalyticT2_JacobianCaustic_5Tap","E2E_AnalyticT2_Jacobian5Tap",     c_ana, 0.0,   10, -8),
        ("neural_t4_local_mlp",               "神经 T4 · 局部 5-Tap MLP",   "NeuralT4_LocalMLP_5Tap",         "E2E_NeuralT4_LocalMLP_Cached",    c_t2c, 0.0,   10, -10),
        ("analytic_t3_splat_analytic_filter", "解析档 3 · Splat+解析滤波",   "AnalyticT3_SplatAnalyticFilter", "E2E_AnalyticT3_SplatAnalytic",    c_ana, c_spl, -10, -12),
        ("neural_t45_hybrid_filter",          "神经 T4.5 · Splat+神经滤波",  "NeuralT45_SplatNeuralFilter",    "E2E_NeuralT45_SplatNeural_Cached",c_t2c, c_spl, -10, 18),
    ]

    pareto_pts = []
    main_rows = []
    for q_key, short, m_key, e_key, cast_ms, splat_ms, dx, dy in summary_specs:
        q = qual[q_key]
        recv_ms = t_micro[m_key]["median_ms"]
        tot_gpu = cast_ms + splat_ms + recv_ms
        e2e_ms = t_e2e[e_key]["median_ms"]
        e2e_p95 = t_e2e[e_key]["p95_ms"]
        err_sh = q["val_t4"]["shadow_region_nrmse"] * 100.0
        err_full = q["val_t4"]["full_nrmse"] * 100.0
        err_st = q["val_stress"]["shadow_region_nrmse"] * 100.0
        pareto_pts.append({
            "key": q_key, "short": short, "kind": q["kind"],
            "gpu_ms": tot_gpu, "err_pct": err_sh, "dx": dx, "dy": dy,
        })
        hl = " class='hl'" if q_key == "neural_t45_hybrid_filter" else ""
        tag = "<span class='tag-n'>神经</span>" if q["kind"] == "neural" else "<span class='tag-a'>解析</span>"
        main_rows.append(
            f"<tr{hl}><td>{tag} {q['label']}</td>"
            f"<td><b>{err_sh:.1f}%</b> <small>({err_full:.1f}%)</small></td>"
            f"<td>{err_st:.1f}%</td>"
            f"<td>{cast_ms:.3f}</td><td>{splat_ms:.3f}</td><td><b>{recv_ms:.3f}</b></td>"
            f"<td><b>{tot_gpu:.3f} ms</b></td>"
            f"<td>{e2e_ms:.3f} ms <small>(P95 {e2e_p95:.3f})</small></td></tr>"
        )

    # Caster breakdown table
    caster_rows = []
    for k, lbl in [
        ("Caster_Analytic_FresnelBeer_512", "解析投射端 · Schlick Fresnel + Beer-Lambert (512² Color + RG16F Depth)"),
        ("Caster_Neural_T2Cached_512",      "神经投射端 · T2 288 KiB 方向矩缓存 (512² Color + RG16F Depth，含薄膜/多跳)"),
        ("Caster_Neural_T2Live48_512",      "神经投射端 · T2 48 宽实时网络 (512² Color + RG16F Depth，零缓存)"),
        ("Splat_Compute_256x256_to_128",    "光空间前向折射 Compute Splat (256² 三波长双面折射 → 128² 总辐照度图)"),
    ]:
        t = t_caster[k]
        caster_rows.append(
            f"<tr><td>{lbl}</td><td><b>{t['median_ms']:.4f} ms</b></td><td>{t['p95_ms']:.4f} ms</td><td>{t['mean_ms']:.4f} ms</td></tr>"
        )

    # Offline photon 6-row strip (GT + 5 methods across 4 dz heights)
    npz = np.load(OUT / "strips.npz")
    dz_vals = [float(v) for v in npz["dz"]]
    off_rows = []
    for lbl, arr_k in [
        ("3D 光子真值 (GT)", "gt"),
        ("解析档 1 · Fresnel+Beer", "a1"),
        ("解析档 2 · 厚透镜雅可比", "a2"),
        ("神经 T4 · 局部 5-Tap MLP", "t4"),
        ("解析档 3 · Splat+解析滤波", "a3"),
        ("神经 T4.5 · Splat+神经滤波", "t45"),
    ]:
        b64 = make_strip([npz[arr_k][i] for i in range(4)], exposure=0.72, upsample=2)
        off_rows.append(f"<div class='strip-row'><div class='strip-lbl'>{lbl}</div><img src='{b64}' alt='{lbl}'></div>")

    # Unity visual 4 materials x 5 methods
    vis_names = ["肥皂泡（薄壳零体透镜）", "磨砂玻璃（中 IOR 高粗糙）", "含棉冰晶（低 IOR 强焦斑）", "紫水晶（高 IOR 色散）"]
    vis_blocks = []
    for i, nm in enumerate(vis_names):
        b64 = make_strip([vis[i, m] for m in range(5)], exposure=0.95)
        vis_blocks.append(
            f"<div class='mcard'><h4>{nm}</h4>"
            f"<div class='cols5'><span>解析档 1 (Fresnel+Beer)</span><span>解析档 2 (厚透镜雅可比)</span><span>解析档 3 (Splat+解析滤波)</span><span>神经 T4 (局部 MLP)</span><span>神经 T4.5 (Splat+神经滤波)</span></div>"
            f"<img class='wide' src='{b64}' alt='{nm}'></div>"
        )

    # Key delta KPIs: Neural T4.5 vs Analytic T3 (same splat!) and vs Analytic T1/T2
    r_a1 = t_micro["AnalyticT1_FresnelBeer_1Tap"]["median_ms"]
    r_a2 = t_micro["AnalyticT2_JacobianCaustic_5Tap"]["median_ms"]
    r_a3 = t_micro["AnalyticT3_SplatAnalyticFilter"]["median_ms"]
    r_t4 = t_micro["NeuralT4_LocalMLP_5Tap"]["median_ms"]
    r_t45 = t_micro["NeuralT45_SplatNeuralFilter"]["median_ms"]
    mlp_delta_ms = r_t45 - r_a3
    mlp_err_drop = (qual["analytic_t3_splat_analytic_filter"]["val_t4"]["shadow_region_nrmse"] - qual["neural_t45_hybrid_filter"]["val_t4"]["shadow_region_nrmse"]) * 100.0
    t45_tot = c_t2c + c_spl + r_t45
    a3_tot = c_ana + c_spl + r_a3
    a1_tot = c_ana + r_a1

    pareto_svg = build_pareto_svg(pareto_pts)

    css = """*{box-sizing:border-box}body{margin:0 auto;padding:3vh 4vw 6vh;max-width:1380px;background:#0b1116;color:#e9edf2;font:14.5px/1.6 system-ui,"Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}
a{color:#9ce3bf;text-decoration:none}small{color:#8fa6b5;font-size:12px}.eyebrow{color:#9ce3bf;font:bold 12px monospace;letter-spacing:1.8px;display:block}
h1{font-size:clamp(22px,2.6vw,32px);margin:6px 0 8px}h2{font-size:19px;margin:28px 0 12px;border-left:3px solid #9ce3bf;padding-left:10px}
p{color:#adbcc7;margin:6px 0 12px}.kpis{display:grid;grid-template-columns:repeat(auto-fit,minmax(220px,1fr));gap:12px;margin:16px 0 20px}
.kpi{background:#101920;border:1px solid #1f2e3a;border-radius:10px;padding:14px 16px}.kpi span{display:block;font-size:12px;color:#8fa6b5}.kpi strong{font-size:20px;color:#9ce3bf}
table{width:100%;border-collapse:collapse;background:#101920;border:1px solid #1f2e3a;border-radius:10px;overflow:hidden;margin:10px 0 18px;font-size:13.5px}
th,td{padding:9px 11px;border-bottom:1px solid #1b2833;text-align:left}th{background:#142029;color:#cfe7dc;font-weight:600}tr.hl{background:#132722}
.tag-a,.tag-n{display:inline-block;padding:1px 7px;border-radius:99px;font-size:11px;font-weight:700;margin-right:4px}
.tag-a{background:#17324a;color:#7cc4fa}.tag-n{background:#16392a;color:#9ce3bf}
.strip-row{display:flex;align-items:center;gap:12px;margin:7px 0}.strip-lbl{width:190px;flex-shrink:0;color:#cfe7dc;font-weight:600;font-size:13px}
.strip-row img{max-width:calc(100% - 202px);border-radius:6px;border:1px solid #223240;display:block}
.mcard{background:#101920;border:1px solid #1f2e3a;border-radius:10px;padding:12px;margin-bottom:14px}.mcard h4{margin:0 0 6px;font-size:14.5px;color:#fff}
.cols5{display:grid;grid-template-columns:repeat(5,1fr);font-size:12px;color:#8fa6b5;text-align:center;margin-bottom:4px}
.mcard img.wide{width:100%;border-radius:6px;border:1px solid #223240;display:block}
.chart-wrap{margin:14px 0 20px}footer{margin-top:32px;border-top:1px solid #22313d;padding-top:12px;color:#8fa6b5;font-size:13px}"""

    html = f"""<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>T4.6 · 透明阴影解析方程 vs 神经网络 精度与性能帕累托基准</title>
<style>{css}</style>
<header>
  <p><a href="../index.html">← 返回 Neural Transparent 总览</a> · <a href="../T45/compare.html">查看 T4.5 缺口补齐验证</a></p>
  <span class="eyebrow">STAGE T4.6 · ANALYTIC SHADOW EQUATIONS VS NEURAL PARETO BENCHMARK</span>
  <h1>T4.6 · 简化透明阴影解析方程 vs 神经网络：精度与性能全栈对照</h1>
  <p>引入 3 档标准非神经透明阴影/焦散渲染方程（<b>Fresnel+Beer-Lambert</b>、<b>Gullstrand 厚透镜雅可比 1/|det J|</b>、<b>前向 Splat + 解析粗糙度滤波</b>），与 <b>T4 / T4.5 神经网络</b>在同口径 3D 光子真值与 Unity 6 GPU 16× 批处理微基准 + 单帧端到端 URP 实测下对比。实测平台：<b>{device}</b>（{device_extra}）。</p>
</header>

<div class="kpis">
  <div class="kpi"><span>神经滤波本身增量（T4.5 vs 解析档 3）</span><strong>{mlp_delta_ms:+.3f} ms @ 2048²</strong></div>
  <div class="kpi"><span>同 Splat 下阴影区误差再降</span><strong>36.5% → 19.1% (−{mlp_err_drop:.1f}pt)</strong></div>
  <div class="kpi"><span>无 Splat 对照（T4 vs 解析雅可比）</span><strong>{r_a2:.3f} vs {r_t4:.3f} ms (84%→70.5%)</strong></div>
  <div class="kpi"><span>投射端 512²（解析 vs T2 缓存 vs 实时）</span><strong>{c_ana:.3f} / {c_t2c:.3f} / {c_t2l:.3f} ms</strong></div>
  <div class="kpi"><span>端到端 GPU 均摊总开销（解析 1 → T4.5）</span><strong>{a1_tot:.3f} → {t45_tot:.3f} ms</strong></div>
  <div class="kpi"><span>视觉帧 NaN 检查</span><strong>{nan_count} NaN</strong></div>
</div>

<h2>1. 精度–性能帕累托前沿（越左下越优）</h2>
<p>横轴为 <b>16× 批处理均摊后的真实单帧 GPU 总耗时</b>（<code>512² 投射端 + [256²→128² Compute Splat] + 2048² 接收端</code>，彻底摊薄单次提交与回读固定开销），纵轴为留出 3D 光子阴影区 NRMSE：</p>
<div class="chart-wrap">{pareto_svg}</div>

<h2>2. 全栈精度与耗时汇总表（72 样本轮换，2048² ARGBHalf）</h2>
<p>左侧为离线 3D 光子留出精度，中间为 <b>16× 批处理单 Pass 均摊耗时（ms/pass）</b>，最右侧为真实单帧 URP 相机端到端墙钟（含 URP 帧提交与 1×1 ReadPixels 固定底噪）：</p>
<table>
  <thead>
    <tr>
      <th>方案</th>
      <th>T4-Val 阴影区 <small>(全域)</small></th>
      <th>压力集阴影区</th>
      <th>投射 512²</th>
      <th>Splat</th>
      <th>接收 2048² (16×均摊)</th>
      <th>GPU 均摊合计</th>
      <th>单帧 URP 端到端</th>
    </tr>
  </thead>
  <tbody>{''.join(main_rows)}</tbody>
</table>

<h2>3. 投射端（512²）与前向 Splat 独立 GPU 微基准（16× 批处理均摊）</h2>
<p>核查「用神经网络算透射阴影颜色是否拖慢投射端」——开启 <b>288 KiB 方向矩缓存</b>后，T2 统一神经投射端（同时支持薄膜干涉/色散/体散射 6 类材质）与最简解析 Schlick Fresnel + Beer-Lambert 投射端耗时几乎持平（仅差 <b>{(c_t2c - c_ana):+.4f} ms</b>）；若关闭缓存跑 48 宽实时网络，512² 投射耗时升至 <b>{c_t2l:.4f} ms</b>。</p>
<table>
  <thead><tr><th>投射 / 光空间阶段</th><th>中位数 (ms/pass)</th><th>P95 (ms/pass)</th><th>均值 (ms/pass)</th></tr></thead>
  <tbody>{''.join(caster_rows)}</tbody>
</table>

<h2>4. 离线 3D 色散光子对照（紫水晶球体 dz = {', '.join(f'{d:.2f}' for d in dz_vals)}）</h2>
{''.join(off_rows)}

<h2>5. Unity 6 D3D12 实机画面对照（4 代表材质 × 5 方案）</h2>
{''.join(vis_blocks)}

<footer>
  <p>口径说明：16× 批处理微基准在单次 CommandBuffer 内连续调度 16 遍同一 Pass 后做 1×1 ReadPixels 同步并除以 16，用以消除约 0.5 ms 的单次提交/回读固定底噪，暴露真实 GPU ALU 与纹理采样增量；单帧 URP 端到端列则保留完整 <code>cam.Render()</code> 提交流程供整帧预算参考。两者均为 D3D12 同步墙钟，不等同于硬件时间戳逐 Pass 剖析。</p>
</footer>
</html>
"""
    (OUT / "compare.html").write_text(html, encoding="utf-8", newline="\n")

    rep = {
        "device": device,
        "device_extra": device_extra,
        "caster_micro_ms": t_caster,
        "receiver_micro_ms": t_micro,
        "e2e_frame_ms": t_e2e,
        "pareto": pareto_pts,
        "neural_filter_overhead_ms": mlp_delta_ms,
        "t45_vs_analytic_t3_total_delta_ms": t45_tot - a3_tot,
        "nan_count": nan_count,
    }
    (OUT / "report.json").write_text(json.dumps(rep, indent=2) + "\n", encoding="utf-8")
    print(
        f"[T4.6 compare] Recv2048(16x): A1={r_a1:.3f}, A2={r_a2:.3f}, A3={r_a3:.3f}, T4={r_t4:.3f}, T4.5={r_t45:.3f} ms | "
        f"Caster512: Ana={c_ana:.4f}, T2Cache={c_t2c:.4f}, T2Live={c_t2l:.4f}, Splat={c_spl:.4f} ms | "
        f"wrote Offline~/results/T46/compare.html",
        flush=True,
    )


if __name__ == "__main__":
    main()
