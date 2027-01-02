"""Build unified Neural Opaque L0 -> L6 overview index page (Offline~/results/index.html)."""
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
RESULTS = ROOT / "Offline~/results"


def main():
    l6 = json.loads((RESULTS / "L6/report.json").read_text(encoding="utf-8"))
    ts = l6["timing"]["stats"]
    ggx_l6 = l6["grazing"]["ggx"]["OpaqueL6"]["heldout"] * 100
    aniso0 = l6["grazing"]["aniso"]["rot_0"]["all_yaws"] * 100
    hdri9 = l6["hdri9"]["pooled"] * 100
    max_recip = max(v["reciprocity"]["relative"] for v in l6["physics"]["tests"].values())

    rows = [
        ("L0", "薄层解析散射基线（419 参数）", "球体 NRMSE 2.25%（留出 2.25%）", "L0/compare.html"),
        ("L1 / L1.5", "三层 Kubelka–Munk 与 9 连续光学参数 + LUT 对比", "L1.5 球体 MLP 0.73% / LUT 0.17%", "L15/compare.html"),
        ("L2", "3D 椭球体多次散射（路径追踪 48 弹）", "留出三轴椭球 1.74%–1.95%，轮廓解析背光 0.81%", "L2/compare.html"),
        ("L3", "单层通用辐射传输薄层（242 参数）+ 卡通法线压缩", "测试 NRMSE 2.29%，逆向拟合与正交风格压缩", "L3/compare.html"),
        ("L4", "四类材质共享解码器 + 材质码拼接", "Slab/GGX/Brushed/Sheen 0.79%–3.42%，拼接 1.95%", "L4/compare.html"),
        ("L4.5", "直接光与环境方向矩统一积分", "直射叠加 NRMSE 0.25%，统一 EnvPeak + EnvSheen", "L45/compare.html"),
        ("L4.6", "离线 .l46sky HDRI 光源分类路由", "9 张 Poly Haven HDRI 误差 22.49% → 6.25%", "L46/compare.html"),
        ("L4.7", "三层风格正交化 + 独立散射法线 + 匹配 SH 卷积", "阴天压缩薄层误差 12.96% → 1.87%，Depth/Normal 零漂移", "L47/compare.html"),
        ("L4.8", "高阶天空 SH3–4 + PBRToon 对照与 RGB 散射网络", "全 HDR 误差降至 4.93%，RGB 散射 60° 误差 0.00111%", "L48/compare.html"),
        ("L5", "物理检查 + 320 KiB 方向矩缓存 + 掠射角根因隔离", "缓存降耗 22.8%–33.1%；定位 GGX 44.66% 误差主因（Smith 失配）", "L5/compare.html"),
        ("L6（归档）", "视无关互易物理瓣 + 显式各向异性 Smith + 320 KiB 缓存 + URP 全管线验收",
         f"GGX 留出 {ggx_l6:.2f}%，拉丝零拟合 {aniso0:.3f}%，全预设互易 ≤{max_recip:.2e}，9 HDRI {hdri9:.2f}%，2048² 探针缓存 {ts['L6ProbeCache']['median']:.3f} ms",
         "L6/compare.html"),
    ]

    tr = "\n".join(
        f"<tr{' class=\"hi\"' if stage.startswith('L6') else ''}>"
        f"<td><b>{stage}</b></td><td>{goal}</td><td>{metric}</td>"
        f"<td><a href=\"{href}\">打开对照页 →</a></td></tr>"
        for stage, goal, metric, href in rows
    )

    html = f"""<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Neural Opaque · L0 → L6 验证总览（归档）</title>
<style>
*{{box-sizing:border-box}}body{{margin:0;background:#101517;color:#f3f3ef;font:15px/1.6 system-ui,"Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}}
main{{width:min(1120px,94%);margin:32px auto 64px}}h1{{font-size:28px;margin:8px 0 6px}}b,a{{color:#90e6ca}}p,small{{color:#b2c2c7}}
.banner{{background:#192226;border-left:3px solid #90e6ca;padding:14px 18px;border-radius:10px;margin:16px 0 22px}}
.box{{background:#192226;border-radius:12px;padding:16px;overflow:auto}}
table{{width:100%;border-collapse:collapse;font-size:14px}}th,td{{padding:9px 10px;border-bottom:1px solid #2e3c41;text-align:left}}th{{color:#aec0c7;font-weight:500}}
tr.hi{{background:#1f3832}}tr:last-child td{{border:none}}
</style>
<main>
<small>NEURAL OPAQUE · ARCHIVE INDEX · {l6['device']}</small>
<h1>不透明神经材质（L0 → L6 阶段归档）</h1>
<div class="banner">
  <b>归档状态：</b>本分支全部物理建模、环境积分缓存与 URP 17 管线离线材质验证已在隔离沙箱 <code>Assets/Mine/Neural/Neural Opaque</code> 内收口（未修改 <code>PC_Renderer.asset</code> 与既有场景）。材质面板参数精简与正式项目统一接入已登记延后，待全部神经类渲染研发完成后统一实施。
</div>
<div class="box">
<table>
<tr><th>阶段</th><th>核心目标</th><th>关键实测指标</th><th>交互对照</th></tr>
{tr}
</table>
</div>
</main>
</html>
"""
    (RESULTS / "index.html").write_text(html, encoding="utf-8")
    print("Generated Offline~/results/index.html", flush=True)


if __name__ == "__main__":
    main()
