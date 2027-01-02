"""Build unified self-contained HTML hub Offline~/results/index.html for Neural Transparent T1."""
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
RES = ROOT / "Offline~" / "results"


def main():
    t10_fit = json.loads((RES / "T10" / "fit.json").read_text(encoding="utf-8"))
    t10_gpu = json.loads((RES / "T10" / "gpu.json").read_text(encoding="utf-8"))
    t11 = json.loads((RES / "T11" / "report.json").read_text(encoding="utf-8"))
    t12_fit = json.loads((RES / "T12" / "fit.json").read_text(encoding="utf-8"))
    t12 = json.loads((RES / "T12" / "report.json").read_text(encoding="utf-8"))
    t46_rep_path = RES / "T46" / "report.json"
    t46_card = ""
    if t46_rep_path.exists():
        t46_rep = json.loads(t46_rep_path.read_text(encoding="utf-8"))
        rm = t46_rep.get("receiver_micro_ms", {})
        r_a3 = rm.get("AnalyticT3_SplatAnalyticFilter", {}).get("median_ms", 0.0)
        r_t45 = rm.get("NeuralT45_SplatNeuralFilter", {}).get("median_ms", 0.0)
        r_a1 = rm.get("AnalyticT1_FresnelBeer_1Tap", {}).get("median_ms", 0.0)
        t46_card = f"""
  <a class="card" href="T46/compare.html">
    <div>
      <small>STAGE T4.6 · ANALYTIC VS NEURAL PARETO BENCHMARK</small>
      <h3>透明阴影解析方程 vs 神经网络性能与精度基准</h3>
      <p>引入 Fresnel+Beer、厚透镜雅可比 1/|det J|、Splat+解析滤波 3 档非神经方程，以 16× 批处理 GPU 微基准与单帧端到端 URP 全栈对标 T4/T4.5。</p>
      <div class="kpi">
        <div><span>2048² 接收微基准</span><strong>{r_a1:.2f} / {r_a3:.2f} / {r_t45:.2f} ms</strong></div>
        <div><span>神经滤波增量</span><strong>{r_t45 - r_a3:+.3f} ms</strong></div>
        <div><span>同 Splat 阴影误差</span><strong>36.5%→19.1%</strong></div>
      </div>
    </div>
    <div class="cta">打开 T4.6 帕累托对比页 →</div>
  </a>"""
    t45_rep_path = RES / "T45" / "report.json"
    t45_card = ""
    if t45_rep_path.exists():
        t45_rep = json.loads(t45_rep_path.read_text(encoding="utf-8"))
        t45_tim = t45_rep.get("timing", {})
        t45_full = t45_tim.get("T45_FullPipeline_SplatPlusReceiver", {}).get("median_ms", 0.0)
        t45_splat = t45_tim.get("T45_ComputeSplat_256x256_Only", {}).get("median_ms", 0.0)
        t45_card = f"""
  <a class="card" href="T45/compare.html">
    <div>
      <small>STAGE T4.5 · FULL SHADOW CONTRACT UPGRADE</small>
      <h3>三项管线缺口补齐对照（RG16F + 前向 Splat + 阴影剔除）</h3>
      <p>隔离补齐双面光学厚度 RG16F、Compute 前向双面色散折射 Splat + 神经滤波与光空间阴影视锥独立剔除，验证离屏投射与 R16F 盲区改善。</p>
      <div class="kpi">
        <div><span>留出阴影区 NRMSE</span><strong>{t45_rep['t4_val_shadow_nrmse']*100:.1f}%→{t45_rep['t45_val_shadow_nrmse']*100:.1f}%</strong></div>
        <div><span>离屏阴影剔除</span><strong>{"ALL PASS" if t45_rep['culling_passed'] else "CHECK"}</strong></div>
        <div><span>2048² 全链路</span><strong>{t45_full:.2f} ms (Splat {t45_splat:.2f})</strong></div>
      </div>
    </div>
    <div class="cta">打开 T4.5 交互对比页 →</div>
  </a>"""
    t4_rep_path = RES / "T4" / "report.json"
    t4_card = ""
    if t4_rep_path.exists():
        t4_rep = json.loads(t4_rep_path.read_text(encoding="utf-8"))
        t4_tim = t4_rep.get("timing", {})
        t4_a = t4_tim.get("T4A_DirectNeuralT_1Tap", {}).get("median_ms", 0.0)
        t4_b = t4_tim.get("T4B_NeuralCaustic_5TapMLP", {}).get("median_ms", 0.0)
        t4_card = f"""
  <a class="card" href="T4/compare.html">
    <div>
      <small>STAGE T4 · TRANSPARENT SHADOW &amp; CAUSTICS</small>
      <h3>透明投影与神经焦散（同步 2-RT 契约）</h3>
      <p>完全同步 TransparentFeature 现有 ShadowColor/ShadowDepth 双 RT，验证 T4-A 互补色透射影、T4-B 动态焦散与管线输入缺口评估。</p>
      <div class="kpi">
        <div><span>阴影区误差</span><strong>121.7%→{t4_rep['val_shadow_nrmse']*100:.1f}%</strong></div>
        <div><span>全图 NRMSE</span><strong>{t4_rep['val_full_nrmse']*100:.1f}%</strong></div>
        <div><span>接收 2048²</span><strong>{t4_a:.2f}→{t4_b:.2f} ms</strong></div>
      </div>
    </div>
    <div class="cta">打开 T4 交互对比页 →</div>
  </a>"""
    t3_rep_path = RES / "T3" / "report.json"
    t3_card = ""
    if t3_rep_path.exists():
        t3_rep = json.loads(t3_rep_path.read_text(encoding="utf-8"))
        t3_card = f"""
  <a class="card" href="T3/compare.html">
    <div>
      <small>STAGE T3 · ORTHOGONAL ARTISTIC LAYER</small>
      <h3>三层正交艺术控制与 PBRToon 法线压缩</h3>
      <p>几何 / T2 中性解码 / 艺术层严格解耦。沿用 PBRToon 正背面法线压缩与独立散射轴，10 状态 × 3 材质 × 5 分量零串扰审计。</p>
      <div class="kpi">
        <div><span>非目标串扰</span><strong>{t3_rep['max_non_target_leak']:.2e}</strong></div>
        <div><span>深度/法线漂移</span><strong>{t3_rep['depth_only_max_drift']:.1f} / {t3_rep['depth_normals_max_drift']:.1f}</strong></div>
        <div><span>隔离审计</span><strong>{"ALL PASS" if t3_rep['all_passed'] else "FAIL"}</strong></div>
      </div>
    </div>
    <div class="cta">打开 T3 交互对比页 →</div>
  </a>"""
    t2_fit_path = RES / "T2" / "fit.json"
    t2_rep_path = RES / "T2" / "report.json"
    has_t2 = t2_fit_path.exists() and t2_rep_path.exists()
    t2_card = ""
    if has_t2:
        t2_fit = json.loads(t2_fit_path.read_text(encoding="utf-8"))
        t2_rep = json.loads(t2_rep_path.read_text(encoding="utf-8"))
        dep2 = t2_fit["models"][t2_fit["deployed"]]
        t2_tim = t2_rep.get("timing", {})
        t2_live = t2_tim.get("T2_Unified_SinglePass_Live", {}).get("median_ms", 0.0)
        t2_cache = t2_tim.get("T2_Unified_SinglePass_Cached", {}).get("median_ms", 0.0)
        t2_card = f"""
  <a class="card" href="T2/compare.html">
    <div>
      <small>STAGE T2 · UNIFIED TRANSPARENT</small>
      <h3>统一透明 BSDF、单 Pass 折射与方向矩缓存</h3>
      <p>单一 Shader + 单一共享解码器覆盖肥皂泡、油膜、磨砂玻璃、紫水晶、含棉冰晶与镀膜水晶 6 类材质，单 Pass 背景折射/色散 + 288 KiB 缓存降耗。</p>
      <div class="kpi">
        <div><span>12D 统一拟合</span><strong>{dep2['metrics']['full']['all_nrmse']*100:.2f}%</strong></div>
        <div><span>缓存 vs 实时</span><strong>{t2_rep['showcase_cache_vs_live_nrmse']*100:.3f}%</strong></div>
        <div><span>2048² 耗时</span><strong>{t2_live:.2f}→{t2_cache:.2f} ms</strong></div>
      </div>
    </div>
    <div class="cta">打开 T2 交互对比页 →</div>
  </a>"""

    dep10 = t10_fit["models"][t10_fit["deployed"]]
    dep12 = t12_fit["models"][t12_fit["deployed"]]
    tim = t12.get("timing", {})
    t_3w = tim.get("ThreeWav_Smooth", {}).get("median_ms", 0.0)
    t_12 = tim.get("Neural_T12_RoughIBL", {}).get("median_ms", 0.0)

    css = """*{box-sizing:border-box}body{margin:0 auto;padding:4vh 4vw 6vh;max-width:1280px;background:#0b1116;color:#e9edf2;font:15px/1.65 system-ui,"Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}
small,b{color:#9ce3bf}small{font:bold 13px monospace;letter-spacing:2px}h1{font-size:clamp(24px,3vw,36px);margin:6px 0 8px}h2{font-size:19px;margin:26px 0 12px}
p{color:#adbcc7;margin:8px 0}.cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(320px,1fr));gap:16px;margin-top:20px}
.card{display:flex;flex-direction:column;justify-content:space-between;background:#101920;border:1px solid #1f2e3a;border-radius:12px;padding:20px;text-decoration:none;color:inherit;transition:border-color .15s,transform .15s}
.card:hover{border-color:#a5e4c3;transform:translateY(-2px)}.card h3{margin:6px 0 10px;font-size:20px;color:#fff}
.kpi{display:flex;gap:14px;flex-wrap:wrap;margin:12px 0;padding-top:10px;border-top:1px solid #1d2b36}.kpi div{min-width:110px}.kpi span{display:block;font-size:12px;color:#8fa6b5}.kpi strong{font-size:18px;color:#a5e4c3}
.cta{margin-top:10px;color:#a5e4c3;font-weight:600;font-size:14px}footer{margin-top:32px;border-top:1px solid #22313d;padding-top:14px;color:#8fa6b5;font-size:14px}"""

    html = f"""<!doctype html>
<html lang="zh-CN">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Neural Transparent · T1 → T4.6 透明神经材质研究与验证总览</title>
<style>{css}</style>
<header>
  <small>NEURAL TRANSPARENT　/　T1 → T4.6 COMPLETE ARCHIVE</small>
  <h1>透明神经材质全阶段验证总览（BSDF · 统一缓存 · 艺术层 · 投影与焦散）</h1>
  <p>独立隔离于 <code>Assets/Mine/Neural/Neural Transparent</code>（零 <code>PC_Renderer</code> 改动，待其它材质/管线分支完成后统一入库）。完整覆盖 <b>T1 全光谱薄膜 BSDF</b>、<b>T2 6 类统一透明与 288 KiB 缓存</b>、<b>T3 三层正交艺术控制（PBRToon 法线压缩）</b>、<b>T4/T4.5 透明投影三缺口补齐</b> 与 <b>T4.6 解析方程 vs 神经性能帕累托基准</b>。实测设备：<b>{t12['device']}</b>。</p>
</header>

<div class="cards">
  <a class="card" href="T10/compare.html">
    <div>
      <small>STAGE T1.0 · SPECTRAL KERNEL</small>
      <h3>全光谱薄膜干涉神经核与消融</h3>
      <p>81 波长 CIE 1931 × 9 节点膜厚相干积分 + 吸收。对比 3 波长 Airy、Belcour 2017、72 KiB 6D LUT 与无相位编码 MLP。</p>
      <div class="kpi">
        <div><span>6D 全域 NRMSE</span><strong>{dep10['metrics']['full']['nrmse']*100:.2f}%</strong></div>
        <div><span>留出 900–1100nm</span><strong>{dep10['metrics']['gap_900_1100']['nrmse']*100:.2f}%</strong></div>
        <div><span>GPU 误差</span><strong>{t10_gpu['max_gpu_cpu_abs_diff']:.2e}</strong></div>
      </div>
    </div>
    <div class="cta">打开 T1.0 交互对比页 →</div>
  </a>

  <a class="card" href="T11/compare.html">
    <div>
      <small>STAGE T1.1 · TRANSPARENT BSDF</small>
      <h3>粗糙透明 BSDF（反射 + 互补背景 + 背光透射）</h3>
      <p>Smith 高度相关 GGX 双半球 BSDF + 纯 URP 双 Pass 每通道 RGB 背景互补透射混合，棋盘格透明球体正背光实测。</p>
      <div class="kpi">
        <div><span>5 预设均值 NRMSE</span><strong>{t11['mean_neural_bsdf_nrmse']*100:.2f}%</strong></div>
        <div><span>3-Wav 对照</span><strong>{t11['mean_three_wav_bsdf_nrmse']*100:.2f}%</strong></div>
        <div><span>GPU 相对误差</span><strong>{t11['max_parity_rel_peak']:.2e}</strong></div>
      </div>
    </div>
    <div class="cta">打开 T1.1 交互对比页 →</div>
  </a>

  <a class="card" href="T12/compare.html">
    <div>
      <small>STAGE T1.2 · ROUGH IBL &amp; PHYSICS</small>
      <h3>粗糙薄膜 IBL 积分、物理核查与隔离投影</h3>
      <p>7D 81-λ GGX VNDF + 多跳能量补偿网络，消除粗糙掠射过亮与色偏；含白炉/互易检查、隔离地面互补色投影与 2048² 计时。</p>
      <div class="kpi">
        <div><span>7D 粗糙 IBL NRMSE</span><strong>{dep12['metrics']['full']['nrmse']*100:.2f}%</strong></div>
        <div><span>平滑 Airy 误差</span><strong>{t12_fit['baselines']['smooth_3wav']['full']['nrmse']*100:.2f}%</strong></div>
        <div><span>2048² 中位耗时</span><strong>{t_12:.3f} ms</strong></div>
      </div>
    </div>
    <div class="cta">打开 T1.2 交互对比页 →</div>
  </a>
{t2_card}
{t3_card}
{t4_card}
{t45_card}
{t46_card}
</div>

<footer>
  <p>归档摘要：T2 统一解码器 <b>3,948 参数 (7.9 KB)</b> + <b>288 KiB 方向矩缓存</b>（2048² 0.799 ms）；T3 正交隔离 <b>0.00e+00 串扰/漂移</b>；T4.5 神经焦散滤波 <b>1,108 参数 (2.2 KB)</b>（阴影区 NRMSE 19.1%，16× 均摊 Splat 0.027 ms / 端到端实景 0.971 ms）；解析档 2/3 已收入共享库 <code>RenderProcessor/TransparentShadowAnalyticFunction.hlsl</code>。</p>
</footer>
</html>
"""
    out = RES / "index.html"
    out.write_text(html, encoding="utf-8", newline="\n")
    print(f"[index] wrote {out.relative_to(ROOT)}", flush=True)


if __name__ == "__main__":
    main()
