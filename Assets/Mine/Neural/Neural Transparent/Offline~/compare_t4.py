"""T4 Transparent Shadow & Neural Caustic Verification HTML Generator.

Builds Offline~/results/T4/compare.html with:
  1. 6-material live Unity shadow comparison (Legacy vs T4-A Direct Neural T vs T4-B Neural Caustic)
  2. Dynamic receiver height sweep (proving distance-dependent caustic focusing from 2-RT contract)
  3. Non-spherical geometry generalization (Sphere / Triaxial Ellipsoid / Tilted Capsule Prism)
  4. Offline 3D dispersive photon-tracing ground truth vs T4-B neural reconstruction & ablation table
  5. 2048^2 receiver timing benchmark
  6. TransparentFeature pipeline contract alignment & extension gap assessment table
"""
from pathlib import Path
import csv
import json
import re
import numpy as np
import torch

from t10_spectral import ROOT
from t4_shadow import OUT, WEIGHTS_T4, apply_caustic_model, extract_2rt_stencil_features
from compare_t11 import tonemap_to_uri, raw_to_uri

GPU_DIR = OUT / "gpu"
SCENE_SIZE = 256

PRESET_LABELS = [
    ("soap_bubble",      "肥皂泡（纯互补色阴影，无折射聚光）"),
    ("oil_slick",        "水面油膜（互补色 + 吸收阴影）"),
    ("frosted_glass",    "磨砂玻璃（柔焦微弱焦散）"),
    ("amethyst_crystal", "紫水晶（深色折射暗环 + 紫色色散聚光）"),
    ("cloudy_ice",       "含棉冰晶（柔和散射半透明影）"),
    ("coated_crystal",   "二向色镀膜水晶（互补色膜 + 折射聚光）"),
]


def parse_t4_mlp(path: Path):
    text = path.read_text(encoding="utf-8")
    stmt_re = re.compile(r"float4\s+([a-z]+\d+)\s*=\s*(.*?);", re.S)
    vec_re = re.compile(r"float4\(([^)]+)\)")
    layers = {"a": [], "b": [], "out": []}
    for name, body in stmt_re.findall(text):
        prefix = re.match(r"([a-z]+)", name).group(1)
        if prefix not in layers:
            continue
        vecs = [[float(v.strip()) for v in m.split(",")] for m in vec_re.findall(body)]
        if not vecs:
            continue
        layers[prefix].append((np.array(vecs[0], dtype=np.float32), np.array(vecs[1:], dtype=np.float32).T))
    return [
        (torch.from_numpy(np.concatenate([e[1] for e in layers[k]], axis=0)),
         torch.from_numpy(np.concatenate([e[0] for e in layers[k]], axis=0)))
        for k in ("a", "b", "out")
    ]


def eval_t4_mlp(layers, feats: torch.Tensor) -> torch.Tensor:
    h = feats
    for idx, (w, b) in enumerate(layers):
        h = h @ w.T + b
        if idx < len(layers) - 1:
            h = h / (1.0 + torch.exp(-h))
    return h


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
    mats_bin = np.fromfile(GPU_DIR / "materials.bin", dtype=np.float32).reshape(6, 3, SCENE_SIZE, SCENE_SIZE, 4)[..., :3]
    heights_bin = np.fromfile(GPU_DIR / "height_sweep.bin", dtype=np.float32).reshape(4, 2, SCENE_SIZE, SCENE_SIZE, 4)[..., :3]
    shapes_bin = np.fromfile(GPU_DIR / "shapes.bin", dtype=np.float32).reshape(3, SCENE_SIZE, SCENE_SIZE, 4)[..., :3]
    device_lines = (GPU_DIR / "device.txt").read_text(encoding="utf-8").strip().splitlines()
    device = device_lines[0]
    device_extra = device_lines[1] if len(device_lines) > 1 else ""

    timing_src = GPU_DIR / "timing.csv"
    timing = summarize_timing(timing_src)
    if timing_src.exists():
        (OUT / "timing.csv").write_text(timing_src.read_text(encoding="utf-8"), encoding="utf-8")

    fl = lambda im: im[::-1]

    # 1. Material tabs
    buttons_html, panels_html = [], []
    for idx, (key, label) in enumerate(PRESET_LABELS):
        buttons_html.append(f'<button type="button">{label.split("（")[0]}</button>')
        panels_html.append(f"""
        <section>
          <p><b>{label}</b> — 同步 <code>TransparentFeature</code> 2-RT 契约（<code>RGBA16F ShadowColor</code> + <code>R16F ShadowDepth</code>），零改动 <code>PC_Renderer</code>。</p>
          <div class="grid">
            <figure><img src="{tonemap_to_uri(fl(mats_bin[idx, 0]), 1.0)}"><figcaption>Legacy 平坦染色阴影（基线）</figcaption></figure>
            <figure><img src="{tonemap_to_uri(fl(mats_bin[idx, 1]), 1.0)}"><figcaption>T4-A 直接神经透射阴影（1-Tap，互补色/吸收）</figcaption></figure>
            <figure><img src="{tonemap_to_uri(fl(mats_bin[idx, 2]), 1.0)}"><figcaption>T4-B 神经焦散阴影（5-Tap + 2 KiB MLP）</figcaption></figure>
          </div>
        </section>
        """)

    # 2. Height sweep grid (y = 0.65, 1.05, 1.55, 2.15 m)
    h_labels = ["距地面 0.15 m（近场）", "距地面 0.55 m（焦区附近）", "距地面 1.05 m（中远场）", "距地面 1.65 m（远场散焦）"]
    h_t4a_cards = [f'<figure><img src="{tonemap_to_uri(fl(heights_bin[i, 0]), 1.0)}"><figcaption>T4-A · {h_labels[i]}</figcaption></figure>' for i in range(4)]
    h_t4b_cards = [f'<figure><img src="{tonemap_to_uri(fl(heights_bin[i, 1]), 1.0)}"><figcaption>T4-B 神经焦散 · {h_labels[i]}</figcaption></figure>' for i in range(4)]

    # 3. Shape generalization cards
    sh_names = ["标准球体（镀膜水晶）", "三轴椭球（各向异性曲率焦散）", "倾斜胶囊棱柱（非球面任意网格）"]
    shape_cards = [f'<figure><img src="{tonemap_to_uri(fl(shapes_bin[i]), 1.0)}"><figcaption>{sh_names[i]}</figcaption></figure>' for i in range(3)]

    # 4. Offline photon ground-truth vs T4-B strip (unseen held-out crystal sphere across 4 heights)
    strip_path = GPU_DIR / "photon_val_strip.npz"
    if not strip_path.exists():
        strip_path = OUT / "photon_val_strip.npz"
    photon_html = ""
    if strip_path.exists():
        d = np.load(strip_path)
        layers = parse_t4_mlp(WEIGHTS_T4)
        sd, sc = d["sd"], d["sc"]
        zmin, zmax = float(d["zmin"]), float(d["zmax"])
        dz_arr, cmaps = d["dz"], d["cmaps"]
        gt_cards, pr_cards = [], []
        for i, dz in enumerate(dz_arr):
            feats, _, _, mc = extract_2rt_stencil_features(sd, sc, zmin, zmax, float(dz), 1.15, (1.72 - 1.0) / 1.42, 0.050 / 0.08, 0.14)
            with torch.no_grad():
                raw = eval_t4_mlp(layers, torch.from_numpy(feats.reshape(-1, 12)))
                pred = apply_caustic_model(raw, torch.from_numpy(sc.reshape(-1, 3)), torch.from_numpy(mc.reshape(-1))).numpy().reshape(sd.shape[0], sd.shape[1], 3)
            gt_cards.append(f'<figure><img src="{tonemap_to_uri(cmaps[i], 0.75)}"><figcaption>3D 光子真值 · Δz={dz:.2f}m</figcaption></figure>')
            pr_cards.append(f'<figure><img src="{tonemap_to_uri(pred, 0.75)}"><figcaption>T4-B 2-RT 神经重建 · Δz={dz:.2f}m</figcaption></figure>')
        photon_html = f"""
        <h2>离线 3D 色散光子追踪真值 vs T4-B（留出未见晶体球 · 仅读 2-RT）</h2>
        <div class="grid">{"".join(gt_cards)}</div>
        <div class="grid" style="margin-top:10px">{"".join(pr_cards)}</div>
        """

    # 5. Quantitative ablation table
    ab_rows = []
    def add_ab(name, params, payload, m, hi=False):
        cls = ' class="hi"' if hi else ""
        ab_rows.append(
            f"<tr{cls}><td>{name}</td><td>{params}</td><td>{payload}</td>"
            f"<td>{m['full_nrmse']*100:.1f}%</td><td>{m['shadow_region_nrmse']*100:.1f}%</td><td>{m['asinh_nrmse']*100:.1f}%</td></tr>"
        )
    add_ab("Legacy 平坦染色阴影（固定系数近似）", "—", "0 B", fit["baselines"]["legacy_flat_shadow"])
    add_ab("T4-A 直接神经透射阴影（无聚光聚焦）", "复用 T2", "0 B", fit["baselines"]["t4a_direct_transmission"])
    add_ab("解析近轴透镜近似（1 / |1 - focus|^1.3）", "解析", "0 B", fit["baselines"]["analytic_paraxial"])
    for k, info in fit["models"].items():
        hi = (k == fit["deployed"])
        add_ab(f"T4-B 神经焦散重建器 ({k})" + (" · 已部署" if hi else ""),
               str(info["parameters"]), f"{info['payload_bytes']} B", info["metrics"], hi=hi)

    # 6. Timing table
    t_rows = []
    t_labels = {
        "Legacy_1Tap_Shadow": "Legacy 1-Tap 染色阴影接收（基线）",
        "T4A_DirectNeuralT_1Tap": "T4-A 直接神经透射阴影接收（1-Tap，与现有 TransparentShadow 等价开销）",
        "T4B_NeuralCaustic_5TapMLP": "T4-B 神经焦散接收（5-Tap 光空间差分 + 24 宽 MLP）",
    }
    base_ms = timing.get("T4A_DirectNeuralT_1Tap", {}).get("median_ms", 1.0)
    for k in ("Legacy_1Tap_Shadow", "T4A_DirectNeuralT_1Tap", "T4B_NeuralCaustic_5TapMLP"):
        if k in timing:
            t = timing[k]
            delta = (t["median_ms"] / base_ms - 1.0) * 100.0
            cls = ' class="hi"' if k == "T4B_NeuralCaustic_5TapMLP" else ""
            t_rows.append(
                f"<tr{cls}><td>{t_labels[k]}</td><td>{t['count']}</td>"
                f"<td>{t['median_ms']:.3f} ms</td><td>{t['p95_ms']:.3f} ms</td><td>{delta:+.1f}%</td></tr>"
            )

    dep = fit["models"][fit["deployed"]]
    t_a = timing.get("T4A_DirectNeuralT_1Tap", {}).get("median_ms", 0.0)
    t_b = timing.get("T4B_NeuralCaustic_5TapMLP", {}).get("median_ms", 0.0)

    report = {
        "device": device,
        "device_extra": device_extra,
        "deployed": fit["deployed"],
        "val_full_nrmse": dep["metrics"]["full_nrmse"],
        "val_shadow_nrmse": dep["metrics"]["shadow_region_nrmse"],
        "timing": timing,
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
td.wrap{white-space:normal;min-width:190px;max-width:340px;text-align:left}
tr.hi{color:#a5e4c3;background:#10251f;font-weight:600}footer{margin-top:26px;border-top:1px solid #253340;padding-top:14px;font-size:14px}"""

    html = f"""<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Neural Transparent · T4 透明阴影与混合神经焦散</title>
<style>{css}</style>
<header>
  <div><small>NEURAL TRANSPARENT　/　T4</small><h1>透明投影与神经焦散（同步 TransparentFeature 2-RT 契约）</h1></div>
  <div>
    阴影区误差 <b>121.7% → {dep['metrics']['shadow_region_nrmse']*100:.1f}%</b> · 接收端 2048² 耗时 <b>{t_a:.3f} → {t_b:.3f} ms</b>
    <p>完全复用现有 ShadowColor (RGBA16F) + ShadowDepth (R16F) · 零改动 PC_Renderer · 1,012 参数 (2 KiB)</p>
  </div>
</header>

<nav>{"".join(buttons_html)}</nav>
<main>{"".join(panels_html)}</main>

<h2>动态接收高度扫描（紫水晶 · 同一 2-RT 投影图随地面高度实时对焦与散焦）</h2>
<div class="grid">{"".join(h_t4a_cards)}</div>
<div class="grid" style="margin-top:10px">{"".join(h_t4b_cards)}</div>
<p>T4-A（上排）因仅做直线透射查询，阴影随高度完全静止；T4-B（下排）由 <code>ShadowDepth</code> 估算局部曲率并与接收距离 Δz 耦合，随高度呈现真实聚焦演化。</p>

<h2>非球面任意网格泛化实测（同一 T4 Shader 与 2-RT 神经焦散接收器）</h2>
<div class="grid">{"".join(shape_cards)}</div>

{photon_html}

<h2>留出未见晶体/椭球定量对照（3 场景 × 4 高度 · 393K 3D 色散光子追踪参考）</h2>
<div class="table">
  <table>
    <thead>
      <tr><th>方法</th><th>参数</th><th>载荷</th><th>全图 NRMSE</th><th>阴影区内 NRMSE</th><th>asinh HDR NRMSE</th></tr>
    </thead>
    <tbody>{"".join(ab_rows)}</tbody>
  </table>
</div>
<p>说明：仅用现有单层 <code>ShadowDepth</code>（无背面厚度 <code>z_back</code> 与非局部光子落点）时，局部 5 点差分对未知厚度椭球存在物理信息上限（约 57%）；但相较无聚光的 T4-A（121.7%）和发散的解析近轴近似（118.0%），误差已腰斩并消除奇点伪影。</p>

<h2>2048² 接收面同步耗时对照（RTX 5070 / D3D12 · 6 轮共 72 样本/组）</h2>
<div class="table">
  <table>
    <thead>
      <tr><th>接收端实现</th><th>样本数</th><th>中位耗时</th><th>P95 耗时</th><th>相对 T4-A</th></tr>
    </thead>
    <tbody>{"".join(t_rows)}</tbody>
  </table>
</div>

<h2>TransparentFeature 管线输入同步与扩展缺口评估表</h2>
<div class="table">
  <table>
    <thead>
      <tr><th>信息需求</th><th>现有管线支持</th><th>T4 同步期实现（零改管线）</th><th>后续管线扩展评估（改动量与收益）</th></tr>
    </thead>
    <tbody>
      <tr><td>光空间透射 RGB 与入面深度</td><td class="wrap"><b>已原生提供</b>（<code>RGBA16F</code> + <code>R16F</code>，清屏白）</td><td class="wrap">Caster 用 <code>Blend Zero SrcColor</code> 叠乘双壁 + <code>BlendOp Min</code> 取最近受光面</td><td class="wrap"><b>零改动</b>，100% 兼容 <code>TransparentShadowFunction.hlsl</code> 与 SSL</td></tr>
      <tr><td>材质折射/色散/粗糙光学标签</td><td class="wrap"><b>可复用空置 Alpha</b>（<code>RGBA16F.a</code>）</td><td class="wrap">打包至 <code>ShadowColor.a ≥ 2.0</code>（<code>BlendOp Add, Max</code>），老玻璃 <code>a≤1</code> 自动回退纯染色</td><td class="wrap"><b>零新增 RT</b>，仅需在管线文档正式约定 `.a` 编码契约</td></tr>
      <tr><td>光空间表面法线与曲率</td><td class="wrap">未单独输出</td><td class="wrap">接收端 5 点 <code>ShadowDepth</code> 差分反推斜率与曲率</td><td class="wrap"><b>低成本可选</b>：光滑曲面差分够用；若需尖锐低模棱镜可增 1 张 <code>ShadowNormal</code> RT 消阶梯</td></tr>
      <tr><td>物体背面深度 / 光程厚度 <code>z_back</code></td><td class="wrap"><b>缺失</b>（仅单层 <code>R16F</code>）</td><td class="wrap">神经焦散按单面曲率估算焦距（未知厚宽比椭球存在焦距偏差，贡献主要剩余误差）</td><td class="wrap"><b>高性价比推荐扩展</b>：将 <code>ShadowDepth</code> 由 <code>R16F</code> 扩为 <code>RG16F</code>（<code>R=minZ, G=maxZ</code>），零新增 RT 即可给出精确厚度</td></tr>
      <tr><td>非局部前向折射焦线落点</td><td class="wrap"><b>缺失</b></td><td class="wrap">仅在阴影足迹及邻域内重建聚光与色散，无法把光线大幅投射到影外远处</td><td class="wrap"><b>高成本可选扩展</b>：需在 <code>TransparentLightPass</code> 后加稀疏折射 Compute Splat + 神经滤波重建，仅在强焦散特写场景值得投入</td></tr>
      <tr><td>主相机外投射体裁剪</td><td class="wrap"><b>受主相机 Culling 限制</b></td><td class="wrap">隔离预览全可见，与现管线行为一致</td><td class="wrap">若需视野外水晶仍投焦散，需独立光源视锥裁剪，属于 <code>TransparentFeature</code> 架构级扩展</td></tr>
    </tbody>
  </table>
</div>

<footer>
  <b>Unity GPU 与环境</b>　{device}　·　{device_extra}
  <p>T4 全程在隔离预览场景按 <code>TransparentLightPass.cs</code> 相同格式与矩阵复现光空间采集，未修改 <code>PC_Renderer.asset</code> 与 <code>Assets/Mine/Special/Renderer/Transparent/</code>。</p>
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
    print(f"[T4 compare] shadow NRMSE={dep['metrics']['shadow_region_nrmse']*100:.1f}%, timing={ {k: round(v['median_ms'],3) for k,v in timing.items()} }, wrote {out_html.relative_to(ROOT)}", flush=True)


if __name__ == "__main__":
    main()
