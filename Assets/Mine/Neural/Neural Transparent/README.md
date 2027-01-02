# Neural Transparent · 透明神经材质（T1 → T4.6 阶段归档）

[证据归档](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/README.md) · [T4.6 阶段记忆](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t46.md) · [T4.5 阶段记忆](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t45.md) · [T4 阶段记忆](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t4.md) · [T3 阶段记忆](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t3.md) · [T2 阶段记忆](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t2.md) · [T1 阶段记忆](../../../../.agents/memory/unity/2026-12-31-neural-transparent-t1.md) · [T3 风格示例材质](Runtime/StyleTransparentT3.mat)

> **当前状态（暂存归档，待联合入库）**：本分支全部研究验证已在隔离沙箱 `Assets/Mine/Neural/Neural Transparent` 内收口（未修改 `PC_Renderer.asset`、`TransparentFeature` 或项目既有场景）；其中 **解析档 2（厚透镜雅可比）与解析档 3（前向 Splat + 粗糙度自适应滤波）** 已先行收入项目共享库 [TransparentShadowAnalyticFunction.hlsl](../../Special/HLSL/RenderProcessor/TransparentShadowAnalyticFunction.hlsl)（接入 [RenderProcessor.hlsl](../../Special/HLSL/RenderProcessor.hlsl)）。其余神经透明本体、三层艺术控制与神经焦散系统待其它材质/管线分支完成后统一合入。

> **历史数据清理（2027-01-02）**：`Offline~/results/` 下的交互页、报告、GPU 读回与缓存已移出仓库，阶段链接改指阶段记忆与 [证据归档](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/README.md)；可用本目录 `Offline~` 脚本重新生成（输出目录已被 `.gitignore` 忽略）。

## 研究总览（T1.0 → T4.6）

| 阶段 | 核心目标 | 关键指标（Unity `6000.7.1f1 / D3D12 / RTX 5070`） | 对比页 |
|---|---|---|---|
| **T1.0–T1.2** | 81 波长粗糙薄膜干涉透明 BSDF + 7D 粗糙 IBL 积分 | 6D 光谱核 `1.21%`、7D IBL `1.52%`（平滑 Airy `31.97%`）、白炉守恒 `≤1.00000`、互易 `≤2.1e-6` | [T10](../../../../.agents/memory/unity/2026-12-31-neural-transparent-t1.md) · [T11](../../../../.agents/memory/unity/2026-12-31-neural-transparent-t1.md) · [T12](../../../../.agents/memory/unity/2026-12-31-neural-transparent-t1.md) |
| **T2** | 单一解码器统一 6 类透明材质 + 单 Pass 折射 + 288 KiB 方向矩缓存 | 12D 全域 `4.58%`，缓存误差 `0.337%`，2048² 耗时 `1.602 → 0.799 ms`（−50.1%，与 3-Wav 持平） | [T2](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t2.md) |
| **T3** | 几何 / 中性解码 / 艺术三层正交解耦 + PBRToon 法线压缩 | 10 状态 × 3 材质 × 5 分量 **ALL PASS**，非目标串扰 `0.00e+00`，`DepthOnly`/`DepthNormals` 漂移 `0.00e+00` | [T3](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t3.md) |
| **T4** | 同步 `TransparentFeature` 现有 2-RT 的透明投影与局部神经焦散 | 零管线改动，阴影区误差 `121.7% → 57.4%`，2048² 接收 `0.759 → 0.813 ms`，定位出三项管线信息缺口 | [T4](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t4.md) |
| **T4.5** | 隔离补齐三缺口（`RG16F` 厚度 + Compute Splat + 光空间阴影剔除） | 同口径阴影区 `70.5% → 19.1%`（全域 `10.8%`），平凸盲区 `60.9% → 34.6%`，离屏阴影剔除 **ALL PASS** | [T45](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t45.md) |
| **T4.6** | 引入 3 档简化解析透明阴影方程做精度–性能帕累托基准 | 16× 均摊 GPU：解析 1/2 `0.06–0.07 ms`、解析 3 `0.159 ms (36.5%)`、神经 T4.5 `0.311 ms (19.1%)`（实景 `+0.064 ms`） | [T46](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t46.md) |

## 目录资产索引与后续合入蓝图

- **已收入项目共享 HLSL 库**：
  - [TransparentShadowAnalyticFunction.hlsl](../../Special/HLSL/RenderProcessor/TransparentShadowAnalyticFunction.hlsl)（已接入 `RenderProcessor.hlsl`）：提供光学打包解包、解析投射 Fresnel+Beer、**解析档 2（Gullstrand 厚透镜雅可比）** 与 **解析档 3（前向 Splat + 粗糙度 3 尺度滤波）**，零 CBUFFER / 零全局纹理冲突。
- **未来正式入库的核心候选组件（位于本目录 `Runtime/`）**：
  1. **统一透明本体与缓存**：`UnifiedTransparent.hlsl` + `T2Weights.hlsl` + `T2PresetMoments.asset`（288 KiB）
  2. **三层正交艺术控制层**：`TransparentStyle.hlsl` + `UnifiedTransparentT3.shader`（与 T4.5 的 `TransparentShadowColor` / `TransparentShadowDepthRG` Pass 合并即可成生产级统一透明 Shader）
  3. **透明投影与神经焦散**：`CausticSplatT45.compute`（`256²→128²`，16× 均摊 `0.027 ms`）+ `TransparentShadowT45.hlsl` + `T45CausticWeights.hlsl`（1,108 参数 / 2.2 KB）
- **未来接入 `TransparentFeature` / `PC_Renderer` 清单（4 步）**：
  1. 将 `TransparentLightPass` 的 `_TransparentShadowDepthTexture` 由 `R16_SFloat` 扩为 `R16G16_SFloat`（单次 `BlendOp Min` 写 `(zFront, 1 - zBack)`，零新增 RT）。
  2. 用光空间正交阴影视锥剔除替代主相机 `cullResults`，恢复视野外透明体投射。
  3. 在 `TransparentLightPass` 后按画质档位可选调度 `CausticSplatT45.compute`（复用主光深度/接收面深度），产出 `_TransparentCausticTexture`（`128² RGBA16F`）。
  4. 接收端按画质分级调用：低档走 `TransparentShadow_AnalyticJacobian`（`0.07 ms`）、中档走 `TransparentShadow_AnalyticSplatFilter`（`0.16 ms`）、高档走 `TransparentShadowT45_HybridCaustic`（`0.31 ms` 满屏 / 实景 `+0.06 ms`）；本体背景快照由测试期 `_BackgroundTex` 切换为 `_TransparentColorBeforeTexture`；补测 macOS / Metal。

---

## T4.6 · 简化透明阴影解析方程 vs 神经网络（精度–性能帕累托基准）

[帕累托对比页](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t46.md) · [精度汇总](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T46/quality.json) · [GPU 计时报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T46/report.json) · [解析阴影库](Runtime/TransparentShadowAnalyticBench.hlsl) · [解析投射 Shader](Runtime/AnalyticShadowCasterT45.shader) · [基准接收 Shader](Runtime/ShadowBenchmarkT45.shader)

补充 3 档业内标准非神经透明阴影方程（**解析档 1 · Fresnel+Beer-Lambert 1-Tap**、**解析档 2 · Gullstrand 厚透镜雅可比 $1/|\det J|$ 5-Tap `RG16F`**、**解析档 3 · 前向 Splat + 解析粗糙度自适应 3 尺度滤波**），与 T4 / T4.5 神经网络在同口径 3D 光子真值与 Unity 6 `6000.7.1f1 / D3D12 / RTX 5070` 实测（**16× 批处理单 Pass GPU 均摊微基准** + **单帧端到端 URP 实测**，72 样本轮换）下全栈对标：

| 方案 | T4-Val 阴影区 (全域) | 压力集阴影区 | 投射 512² (16×) | Splat (16×) | 接收 2048² (16×) | GPU 均摊合计 | 单帧 URP 端到端 |
|---|---:|---:|---:|---:|---:|---:|---:|
| 解析档 1 · Fresnel + Beer-Lambert (1-Tap) | 121.7% (27.5%) | 79.8% | 0.012 ms | — | 0.049 ms | **0.061 ms** | 0.828 ms |
| 解析档 2 · 厚透镜雅可比 `1/\|det J\|` (5-Tap) | 84.0% (20.7%) | 63.7% | 0.012 ms | — | 0.061 ms | **0.073 ms** | 0.794 ms |
| 神经 T4 · 局部 5-Tap MLP（旧 `R16F`，无 Splat） | 70.5% (18.3%) | 60.9% | 0.015 ms | — | 0.163 ms | **0.178 ms** | 0.837 ms |
| 解析档 3 · 前向 Splat + 解析粗糙度滤波（无网络） | 36.5% (13.2%) | 38.6% | 0.012 ms | 0.027 ms | 0.120 ms | **0.159 ms** | 0.906 ms |
| **神经 T4.5 · 前向 Splat + 神经焦散滤波 (1,108 参数)** | **19.1% (10.8%)** | **34.6%** | **0.015 ms** | **0.027 ms** | **0.268 ms** | **0.311 ms** | **0.971 ms** |

### 核心工程结论

1. **投射端几乎零额外代价**：开启 T2 288 KiB 方向矩缓存后，统一神经投射端（512² `0.0152 ms`）仅比最简解析 Schlick Fresnel + Beer-Lambert（`0.0120 ms`）慢 **+3.2 µs**，却一站式支持薄膜干涉/色散/体散射 6 类材质（不走缓存的实时 48 宽网络为 `0.0259 ms`）。
2. **纯局部网络（T4）被「物理 Splat + 解析滤波（解析档 3）」严格帕累托支配**：无 Splat 时靠 MLP 硬猜非局部焦散耗时 `0.178 ms`、误差 `70.5%`；而先做 `0.027 ms` 前向折射 Compute Splat 再走纯解析滤波仅需 `0.159 ms`、误差减半至 `36.5%`。
3. **神经网络的真正收益区间在 T4.5 混合滤波**：在共享 `RG16F + Splat` 管线上，以 `16→24→24→4` 神经滤波替换解析滤波，满屏 2048² 阴影微基准增量 **`+0.148 ms`**（真实 3D 场景走早退后端到端增量仅 **`+0.064 ms`**，`0.906 → 0.971 ms`），即可将阴影区 NRMSE 再压低近一半（**`36.5% → 19.1%`**），且天然支持同管线 **低（解析 1/2）/ 中（解析 3 Splat）/ 高（神经 T4.5）** 三档画质分级。

---

## T4.5 · 透明投影三项管线缺口补齐（隔离实验对照）

[交互对比页](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t45.md) · [离线 5 档消融数据](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T45/fit.json) · [GPU 与计时报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T45/report.json) · [前向 Splat Compute](Runtime/CausticSplatT45.compute) · [升级接收库](Runtime/TransparentShadowT45.hlsl) · [升级投射 Shader](Runtime/UnifiedTransparentT45.shader) · [升级接收 Shader](Runtime/ShadowReceiverT45.shader)

仍保持 100% 隔离（不改 `PC_Renderer.asset` 与项目管线），在独立 PreviewScene 中模拟补齐 T4 记录的全部三项管线信息缺口，量化评估投影与焦散改善：

1. **缺口 1 · `RG16F` 双面深度与光学厚度（零新增 RT）**：将 `_TransparentShadowDepthTexture` 从 `R16F` 扩为 `R16G16_SFloat`，投射端以单次 `BlendOp Min` 同时写入 `(zFront, 1 - zBack)`，兼容 D3D12 / Metal，直接给出光学厚度 `zBack - zFront` 与前后双面法线/曲率。
2. **缺口 2 · Compute 前向双面色散折射 Splat + 神经焦散滤波**：[CausticSplatT45.compute](Runtime/CausticSplatT45.compute) 在光空间以 `256²` 光线对双界面（入口 `zFront` + 2 步固定点出口 `zBack`）执行 R/G/B 三波长 Snell 折射，与光空间不透明接收面深度（3 步求交，支持任意 3D 接收高度）求交，并将无遮挡直射光（`1.0`）与折射透射光统一双线性原子累加至 `128² RGBA16F` 总辐照度图 `_TransparentCausticTexture`（严格能量守恒、零轮廓重影），再由 `16→24→24→4` SiLU 神经滤波器（[T45CausticWeights.hlsl](Runtime/T45CausticWeights.hlsl)，1,108 参数 / 2,216 B）完成粗糙度自适应降噪与边缘修正。
3. **缺口 3 · 光空间阴影视锥独立剔除**：以对齐主光的独立正交阴影视锥替代主相机 `cullResults` 剔除透明投射体，既解决「主相机视锥外投射体丢阴影」，仍正常剔除阴影视锥外的远处干扰体。

### 5 档逐项消融（3D 色散光子真值：T4 同口径留出 49,152 px + `R16F` 盲区压力集 32,768 px）

| 方案 | 参数 / 载荷 | T4-Val 全域 | T4-Val 阴影区 | T4-Val 区外 | 压力集全域（平凸+薄板） | 压力集阴影区 |
|---|---|---:|---:|---:|---:|---:|
| T4 旧基线（`R16F` 局部 5-Tap MLP） | 1,012 / 2,024 B | 18.3% | 70.5% | 11.3% | 20.9% | 60.9% |
| +缺口 1（`RG16F` 厚度 + 背面深度，无 Splat） | 1,108 / 2,216 B | 15.2% | 50.7% | 11.3% | 20.3% | 58.3% |
| +缺口 1+2 原始前向 Splat（无滤波） | 0 B | 14.2% | 39.1% | 12.0% | 19.9% | 53.7% |
| +缺口 1+2 固定盒式滤波 Splat（非神经对照） | 0 B | 12.7% | 34.6% | 10.8% | 16.6% | 42.3% |
| **T4.5 完整混合（`RG16F` + Splat + 神经滤波，已部署）** | **1,108 / 2,216 B** | **10.8%** | **19.1%** | **10.3%** | **14.4%** | **34.6%** |

> T4-Val 区外 393k 光子的蒙特卡洛散粒噪声底约为 10.2%，T4.5 区外 `10.3%` 已逼近理论噪声上限；阴影区误差相对旧版 T4 降低 **3.7×**（`70.5% → 19.1%`），相对固定非神经滤波再降近一半（`34.6% → 19.1%`）。

### Unity 6 D3D12 实测与 2048² 耗时拆分（RTX 5070）

- **编译与 GPU 活体核验**：`CausticSplatT45.compute`、`UnifiedTransparentT45.shader`、`ShadowReceiverT45.shader` 与 `TransparentShadowT45Check.cs` **0 错误 / 0 警告**；紫水晶 `causticRt` 实测回读峰值 **`5.922×`**、均值 **`0.9534`**（严格能量守恒）；全部 4 组捕获缓冲 **0 NaN**；平凸透镜（平面朝太阳，`R16F` 盲区）相对旧版 T4 最大像素差 **`8.283`**。
- **缺口 3 离屏阴影视锥剔除审计**：`offscreen_in_main_cam = false`、`offscreen_in_shadow_frustum = true`、`distractor_culled = true`（`ALL PASS`），旧主相机剔除保留 `0` 个投射体导致地面阴影/焦散全失，新光空间阴影剔除保留 `1` 个离屏水晶并完整恢复地面投影与焦散（最大像素差 **`1.946`**）。
- **2048² 同步墙钟耗时**（6 轮轮换反转共 72 样本/组，ARGBHalf，含提交至 1×1 ReadPixels 等待）：
  - `T4 旧版接收器（2048²，R16F 局部 MLP）`：中位 **0.806 ms**（P95 0.961 ms）
  - `T4.5 Compute 前向 Splat（256²→128²，独立光空间开销）`：中位 **0.092 ms**（P95 0.195 ms）
  - `T4.5 混合神经接收器（2048²）`：中位 **0.904 ms**（P95 1.084 ms）
  - **`T4.5 端到端全链路（Compute Splat + 2048² 混合接收器）`**：中位 **0.944 ms**（P95 1.135 ms，相对 T4 旧版仅 **+0.138 ms**）。

---

## T4 · 透明投影与混合神经焦散（对齐 `TransparentFeature` 契约）

[交互对比页](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t4.md) · [离线光子消融数据](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T4/fit.json) · [GPU 与计时报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T4/report.json) · [接收器库](Runtime/TransparentShadowT4.hlsl) · [投射器 Shader](Runtime/UnifiedTransparentT4.shader) · [孤立接收器 Shader](Runtime/ShadowReceiverT4.shader) · [焦散权重](Runtime/T4CausticWeights.hlsl)

### 与现有 `TransparentFeature` 管线的契约同步

严格复现项目既有 `TransparentLightPass.cs` 提供的全部 5 项全局输入（零管线修改即可 drop-in，隔离期在独立 PreviewScene 1:1 复现）：

- `_TransparentShadowColorTexture`（`R16G16B16A16_SFloat`，清白 `1,1,1,1`，无硬件深度）：RGB 由 `BlendOp Add, Max` / `Blend Zero SrcColor, One One` 叠乘 T2 解码出的视角相关透射率 $T_{\text{RGB}}(N\cdot L)$；**利用原管线未消费的 `.a` 通道**以 `2.0 + packed(lensPower, dispNorm, roughNorm)` 编码光学透镜标签（传统 `ColoredGlass` `a ≤ 1.0` 自动向后兼容退回普通彩色阴影）。
- `_TransparentShadowDepthTexture`（`R16_SFloat`，`BlendOp Min`）：记录光空间归一化最近透明面深度。
- `_TransparentShadowWorldToLight` / `_TransparentShadowParams` / `_TransparentShadowDepth`：直接沿用原投影边界与深度区间，不引入任何新全局常量。

### 两级架构与 3D 折射光子消融（留出 3 椭球 × 4 高度 = 49,152 px）

| 方案 | 参数 / 载荷 | 留出全域 NRMSE | 阴影区内 NRMSE | 说明 |
|---|---|---:|---:|---|
| Legacy 固定单色透射（原 ColoredGlass） | 0 B | 32.1% | 97.4% | 无视角 Fresnel/干涉与焦散 |
| T4-A 神经直透阴影（同步 2-RT · 1-Tap） | 0 B（复用 T2） | 35.1% | 121.7% | 互补/吸收透射准确，但无折射聚光（HDR 聚光峰导致 L2 误差高） |
| 解析薄透镜近轴近似（5-Tap） | 0 B | 34.4% | 118.0% | 高曲率与色散边缘易过冲或欠焦 |
| **T4-B 混合神经焦散（5-Tap + 12→24→24→4 SiLU，已部署）** | **1,012 / 2,024 B** | **16.2%** | **57.4%** | 在既有 2-RT 信息上限内重建动态距高聚光与 RGB 色散彩边 |

### Unity D3D12 验证与 2048² 接收器耗时（RTX 5070）

- **编译与视觉验证**：`UnifiedTransparentT4.shader`、`ShadowReceiverT4.shader` 与 `TransparentShadowT4Check.cs` 在 Unity `6000.7.1f1 / Direct3D12` 下 **0 错误 / 0 警告**；覆盖 6 材质 × 3 档阴影、4 档距高动态聚焦扫测与 3 种未见非球形（圆柱 / 胶囊 / 立方体），全部无 NaN。油膜（零体透镜力）不产生伪焦散（`max|B−A| = 0.002`），紫水晶/镀膜水晶随距高进入焦平面时 HDR 焦散峰值自然增强至 `2.6×–3.2×`。
- **2048² 同步墙钟耗时**（6 轮轮换反转共 72 样本/组，ARGBHalf，含提交至 1×1 ReadPixels 等待）：
  - `Legacy 1-Tap 阴影`：中位 **0.759 ms**（P95 0.839 ms）
  - `T4-A 神经直透（1-Tap）`：中位 **0.772 ms**（P95 0.845 ms，与旧版基本持平）
  - **`T4-B 混合神经焦散（5-Tap + 24 宽 MLP）`**：中位 **0.813 ms**（P95 0.925 ms，仅比旧版 **+0.054 ms**）。

### 管线信息缺口与扩展评估（为何阴影区仍有 ~57% 残差）

1. **高性价比推荐扩展 —— 光学厚度 `RG16F`（零新增 RT）**：当前 `TransparentShadowDepth` 为单通道 `R16F`（仅前表面 `minZ`），接收器无法区分空心薄壳（肥皂泡）与实心厚晶（水晶），也无法反推背面二次折射偏转；将 `_TransparentShadowDepthTexture` 扩为 **`RG16F`**（`R = minZ`，`G = maxZ`，开启背面写入与 `BlendOp Min, Max`），即可给出准确光空间厚度 `dz_thick = maxZ - minZ`，显著降低任意未见几何的焦距误差。
2. **可选重型扩展 —— 非局部前向折射 Splat + 神经滤波**：阴影贴图上的 5-Tap 局部邻域本质上无法跨超大距离搬运斜射折射光子（极高 IOR 或长距离焦时焦散中心偏离几何投影区）；若未来需要高精度非局部焦散，可在 `TransparentLightPass` 后追加稀疏前向折射 Compute Splat（如 128²/256² 光线）并由轻量神经滤波器去噪与色散重建。
3. **既有剔除边界记录**：`TransparentLightPass` 复用主相机 `cullResults`，屏幕外透明体不会投射阴影，若需离屏透明投射需在 Feature 中补独立光空间裁剪或扩大裁剪边界。

---

## T3 · 透明三层正交艺术控制与 PBRToon 法线压缩

[交互对比页](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t3.md) · [分量隔离报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T3/report.json) · [艺术控制库](Runtime/TransparentStyle.hlsl) · [风格化透明 Shader](Runtime/UnifiedTransparentT3.shader) · [示例材质](Runtime/StyleTransparentT3.mat)

严格对标隔壁 [L4.7 风格正交规范](../Neural%20Opaque/README.md#l47-散射法线与风格正交)，直接复用 T2 共享权重与 288 KiB 预设方向矩缓存（不重训网络），将透明渲染解耦为三层：

1. **Layer 1 · 真实几何与光学骨架**：保留真实网格 `TBN`、双面法线、`N·V`、`L`、Snell 折射基准方向以及独立 `DepthOnly` / `DepthNormals` Pass，不受任何艺术参数污染。
2. **Layer 2 · T2 中性神经解码**：仅凭真实 `N·V` 与物理参数解码中性四分量（`envR` / `envT` / `envInt` / 折射与色散辅助量）；艺术参数归零时逐像素退回 T2 中性结果。
3. **Layer 3 · 积分前受限编辑 + 积分后风格化**：
   - **PBRToon 正背面法线压缩（`TransparentStyleCosine`）与独立散射轴（`_BodyNormalSlope`）**：沿用 `SlabStyleCosine` 公式（与独立 3D 矢量投影归一化最大差 `2.22e-16`），正面压缩严格限定于 `Internal` 体散射/内部回光，背面压缩限定于 `Internal` 与 `BackTrans` 背光透射包络；高光（`Refl`）与背景折射（`BgTrans`）严禁读取压缩法线（离线反例显示错误混用会使 +55° 主光下的 GGX 高光峰从 +27.5° 偏移至 −24.0° 并撕裂折射）。
   - **其余独立控制**：`Refl` 专属峰宽（含 L5 平方能量补偿）、各向异性切线旋转与反射色相偏移；`BgTrans` 专属折射倍率、色散火彩倍率与背景模糊倍率；积分后四分量独立 Gain / Tint 与可选透明轮廓光（`_RimIntensity`）。

### Unity GPU 正交隔离与几何零漂移验证（RTX 5070 / D3D12）

- **10 状态 × 3 材质（镀膜水晶、含棉冰晶、紫水晶）× 5 分量 = 150 组线性扫描**：全部 10 项编辑状态 **ALL PASS**，非目标分量最大串扰 **`0.00e+00`**，四分量之和相对合成帧最大误差 **`0.00e+00`**。
- **几何零漂移**：对比中性基准与全开 PBRToon 风格化组合，`DepthOnly` 最大漂移 **`0.00e+00`**，`DepthNormals` 最大漂移 **`0.00e+00`**。
- **Pass 编译**：`Forward`、`DepthOnly`、`DepthNormals` 在 `_T2_MOMENT_CACHE` 开关两种变体下全部同步编译，0 错误 / 0 警告。

---

## T2 · 统一透明神经 BSDF、单 Pass 背景折射与方向矩缓存

[交互对比页](../../../../.agents/memory/unity/2027-01-01-neural-transparent-t2.md) · [训练报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T2/fit.json) · [GPU 与计时报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T2/report.json) · [统一 Shader](Runtime/UnifiedTransparentT2.shader) · [核心库](Runtime/UnifiedTransparent.hlsl) · [预烘焙方向矩表](Runtime/T2PresetMoments.asset)

### 设计与合批突破

针对「单材质神经开销高于解析材质，需通过统一网络概括多类透明机制换取效果与合批优势」的目标，T2 在**同一套 12 维连续物理参数空间**内统一建模了 6 类透明原型（零材质类别分支）：**肥皂泡、水面油膜、磨砂玻璃、紫水晶、含棉冰晶、二向色镀膜水晶**。

- **离线多跳光谱参考（[t2_unified.py](Offline~/t2_unified.py)）**：41 波长 CIE 1931 + Heitz GGX VNDF + 6 跳内部折射/全内反射（TIR）/色散（Cauchy 曲线）/Beer–Lambert 吸收/体积多次散射准蒙特卡洛（训练 49,152 × 64，独立测试 4,096 × 512，MC 噪声 0.201%），严格满足 $\mathbf{E}_R + \mathbf{E}_T + \mathbf{E}_{\text{int}} \le 1$。
- **单一共享解码器（[T2Weights.hlsl](Runtime/T2Weights.hlsl)）**：20 维物理条件编码（OPD 相位 + 裸介电 Fresnel + 纯吸收透射 + TIR 逼近度）→ `20→48→48→12` SiLU（3,948 参数，7,896 B），输出 12 维显式透明瓣参数：表面反射 $\mathbf{E}_R$、透射模糊粗糙度 $r_T$、背景透射 $\mathbf{E}_T$、Snell 折射偏移尺度、内部多跳/体散射 $\mathbf{E}_{\text{int}}$、RGB 色散展宽。
- **单 Pass 背景折射 + 3-Tap RGB 色散 + Trilinear Mip 模糊**：[UnifiedTransparentT2.shader](Runtime/UnifiedTransparentT2.shader) 仅用单个 `UniversalForward` Pass 采样带 Mipmap 的背景快照（独立测试期走隔离背景 RT，后续可直接切 `_TransparentColorBeforeTexture`），6 种透明材质共用同一个 Shader 与渲染状态，天然支持合批。
- **L5 式 288 KiB 预设方向矩缓存（[T2PresetMoments.asset](Runtime/T2PresetMoments.asset)）**：将 6 预设 × 32 厚度缩放 × 64 视角余弦的 12 维输出按 3 块 `64×192 RGBAHalf` 连续排布，开启 `_T2_MOMENT_CACHE` 后仅需 **3 次硬件 2D 双线性采样** 即可跳过全部 MLP 运算。

### 12D 跨机制消融（4,096 独立点 × 512 MC）

| 模型 | 参数 / 载荷 | 全域 12 维 | 薄膜子域 | 玻璃/水晶子域 | 含棉冰晶子域 | 复合镀膜水晶 |
|---|---|---:|---:|---:|---:|---:|
| 消融：原始 12D 输入 MLP（12→32→32→12） | 1,868 / 3,736 B | 5.55% | 6.32% | 5.25% | 3.42% | 6.76% |
| 物理条件共享解码器（20→24→24→12） | 1,404 / 2,808 B | 6.50% | 6.53% | 7.29% | 4.62% | 7.51% |
| 物理条件共享解码器（20→32→32→12） | 2,124 / 4,248 B | 5.23% | 4.64% | 5.76% | 4.12% | 6.45% |
| **物理条件共享解码器（20→48→48→12，已部署）** | **3,948 / 7,896 B** | **4.58%** | **4.30%** | **4.76%** | **3.44%** | **5.79%** |

### Unity GPU 一致性与 2048² 同步耗时对照（RTX 5070 / D3D12）

- **一致性与缓存精度**：6 预设 × 128×64 × 12 通道，GPU 实时推理与独立 HLSL 解析最大绝对差 **`1.49e-6`**；288 KiB 方向矩缓存相对实时网络最差扫描 NRMSE **0.289%**，同场 6 材质单 Shader 画面 NRMSE **0.337%**。
- **2048² 同步墙钟耗时**（6 轮轮换反转共 72 样本/组，ARGBHalf，含提交至 1×1 ReadPixels 等待）：
  - `T1 3-Wav 解析薄膜（双 Pass，无折射/色散/体散射）`：中位 **0.776 ms**（P95 0.912 ms）
  - `T2 统一透明单 Pass · 实时 48 宽网络（镀膜水晶全机制）`：中位 **1.602 ms**（P95 1.972 ms）
  - **`T2 统一透明单 Pass · 288 KiB 方向矩缓存`**：中位 **0.799 ms**（P95 0.998 ms）——相对实时提速 **50.1%**，与简单 3 波长解析薄膜耗时基本持平（+3.0%），同时统一支持 6 类透明材质单 Shader 合批！

---

## 先试材质（T1 专项薄膜）

- 给任意带法线的网格赋 [ThinFilmIBL_T12.mat](Runtime/ThinFilmIBL_T12.mat)（Shader：`Lab/Neural Transparent/Thin Film BSDF`），开启主方向光即可观察彩色干涉反射、背光粗糙前向透射以及背后场景的每通道 RGB 互补色透射。
- **Cull Mode**：`Off` 表示双壁封闭透明壳（如肥皂泡、二向色玻璃球，前后壁自动叠乘互补透射）；`Back` 表示单面薄膜（如水面油膜）。
- **Use Neural Rough IBL (T1.2)**：开启 `_THINFILM_NEURAL_IBL` 后，环境反射与背景透射由 7D 粗糙薄膜环境积分网络计算，在高粗糙度（`0.25–0.85`）与掠射角消除平滑 Airy 造成的过亮光晕与色相失真。

---

## T1.0 · 81 波长全光谱薄膜干涉神经核与消融

[交互对比页](../../../../.agents/memory/unity/2026-12-31-neural-transparent-t1.md) · [训练与消融数据](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T10/fit.json) · [GPU 读回报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T10/gpu.json) · [核心实现](Runtime/ThinFilmSpectral.hlsl)

### 物理参考与设计

离线参考 [t10_spectral.py](Offline~/t10_spectral.py) 在可见光 380–780 nm（81 波长，CIE 1931 2° 色彩匹配函数，等能白归一至线性 sRGB）求解 $s/p$ 偏振 Airy 多次内反射，并对亚像素膜厚方差 $\sigma_{\text{eff}} = \min(\sigma_d, 0.45 d)$ 做 9 节点 Gauss–Hermite 相干平均，同时纳入单程 Beer–Lambert 薄膜吸收 $a = \exp(-k d / \cos\theta_t)$。零吸收极限下 $R + T \equiv 1$ 严格守恒。

为消除神经网络的频谱偏置与掠射 Fresnel 陡变误差，[ThinFilmSpectral.hlsl](Runtime/ThinFilmSpectral.hlsl) 先解析计算几何光学非相干基线 $(R_{\text{base}}, T_{\text{base}})$ 与 16 维物理光程差（OPD）多频相干衰减相位特征，再由轻量 `16→24→24→6` SiLU MLP（1,158 参数，2,316 B FP16 量化常量，FP32 展开运算）预测残差 $(\Delta R, \Delta T)$，并强制 $R + T \le 1$。

### 6D 连续空间消融（32,768 独立测试点）

| 方法 | 参数 / 载荷 | 全域联合 | 反射 R | 透射 T | 厚膜 ≥800nm | 留出 900–1100nm | 掠射 cos<0.15 |
|---|---|---:|---:|---:|---:|---:|---:|
| 3-Wavelength Airy（630/532/465 nm） | 解析 / 0 B | 6.60% | 9.88% | 4.72% | 7.21% | 7.37% | 5.16% |
| Belcour 2017 解析 CIE 近似（未含 σ_d） | 解析 / 0 B | 4.00% | 5.76% | 3.03% | 1.53% | 2.10% | 3.32% |
| 6D 线性插值 LUT（4×16×4×4×3×2） | 6,144×6 / 72 KiB | 19.67% | 25.19% | 17.00% | 23.59% | 17.81% | 21.16% |
| 消融：原始输入 MLP（6→32→32→6） | 1,478 / 2,956 B | 4.12% | 5.77% | 3.25% | 1.90% | 2.20% | 4.08% |
| 物理相位编码 MLP（16→16→16→6） | 646 / 1,292 B | 1.21% | 1.73% | 0.93% | 0.35% | 0.45% | 1.01% |
| **物理相位编码 MLP（16→24→24→6，已部署）** | **1,158 / 2,316 B** | **1.21%** | **1.73%** | **0.93%** | **0.35%** | **0.44%** | **1.02%** |

在 Unity 6000.7.1f1 / RTX 5070 / D3D12 上完成 5 组预设 × 256×128 扫描与 3D 球体读回：GPU 与独立 HLSL 解析推理最大绝对差 **`3.19e-6`**（油膜 / 厚油膜 `2.98e-7`），油膜反射 NRMSE **0.21%**（3-Wav 为 4.27%），厚油膜反射 **0.20%**（3-Wav 为 5.29%）。

---

## T1.1 · 粗糙薄膜透明 BSDF（反射 + 互补背景透射 + 背光粗糙透射）

[交互对比页](../../../../.agents/memory/unity/2026-12-31-neural-transparent-t1.md) · [定量报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T11/report.json) · [BSDF 库](Runtime/ThinFilmBSDF.hlsl) · [透明 Shader](Runtime/ThinFilmBSDF.shader)

- **双半球直射 BSDF**：采用 Smith 高度相关 GGX 微表面分布；正光（$N\cdot L > 0$）以半角余弦 $V\cdot H$ 查光谱反射率 $R$，背光（$N\cdot L < 0$）将光向沿切平面镜像后查互补透射率 $T$，支持 URP 主光与逐像素附加光。
- **纯 URP Forward 双 Pass 彩色透明混合（零 `PC_Renderer` 改动）**：
  - Pass 0 `TransmissionMultiply`（`LightMode="SRPDefaultUnlit"`，`Blend Zero SrcColor`，`ZWrite Off`）：按每通道 $T_{\text{RGB}}$ 精确衰减背后不透明场景；
  - Pass 1 `Forward`（`LightMode="UniversalForward"`，`Blend One One`，`ZWrite Off`）：叠加直射彩色反射、背光粗糙透射光晕与环境光反射。
- **Unity D3D12 验证结果**：5 组预设双半球 BSDF 扫描平均 NRMSE **0.28%**（3-Wav 对照 2.46%；油膜正光反射 1.33% vs 35.33%，厚油膜 0.57% vs 28.57%）；GPU 对 CPU 相对峰值最大差 **`5.36e-7`**；白底纯透射验证中心误差 **`3.6e-6`–`3.2e-5`**，证实双 Pass RGB 背景透射混合在 URP Transparent 队列下准确生效。

---

## T1.2 · 粗糙薄膜 IBL 神经积分、物理核查与隔离投影

[交互对比页](../../../../.agents/memory/unity/2026-12-31-neural-transparent-t1.md) · [训练报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T12/fit.json) · [物理与实测报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Transparent/T12/report.json) · [IBL 实现](Runtime/ThinFilmIBL.hlsl) · [隔离投影预览](Runtime/ThinFilmShadowGround.shader)

### 7D 粗糙 IBL 积分对照

离线通过 Heitz (2018) GGX VNDF 准蒙特卡洛（训练 49,152 × 64，独立测试 4,096 × 512，MC 噪声 0.051%）结合 Kulla–Conty 多跳微表面腔体能量补偿生成真值。直接用平滑 Airy 乘环境反射会在粗糙表面与掠射角导致严重色偏和亮边（全域误差 **31.97%**，粗糙域 **37.46%**）。T1.2 `16→24→24→6` 网络（1,158 参数，2,316 B）结合粗糙视角抬升与粗糙度退相干特征，将 7D 全域误差降至 **1.52%**（粗糙 `r ≥ 0.30` 为 **1.31%**，掠射 `cosV < 0.20` 为 **2.55%**），Unity GPU 扫描与 CPU 最大绝对差 **`2.44e-6`**。

### L5 级物理核查与 2048² 同步耗时

- **白炉能量守恒**：5 预设 × 3 档粗糙度（0.12 / 0.35 / 0.65）× 16 视角余弦，无吸收预设 `max(E_R + E_T) = 1.00000`（无能量超限），吸收油膜随光程合理衰减至 `0.58–0.93`。
- **Helmholtz 互易性**：32,768 对 Sobol 随机方向（去投影余弦交换 $L, V$），反射与透射相对 L2 偏差均在 **`1.27e-6`–`2.10e-6`**（FP32 舍入级）。
- **隔离互补色透明投影**：在独立 PreviewScene 中由 [ThinFilmShadowGround.shader](Runtime/ThinFilmShadowGround.shader) 解析计算球壳入/出射交点并调用同一 T1.2 透射网络，不改 `PC_Renderer` 即可验证与反射呈物理互补色且带掠射暗环的透明投影。
- **2048² 同步墙钟耗时**（RTX 5070 / D3D12 / `ToonOutlineDemoRenderer`，ARGBHalf，6 轮轮换反转共 72 样本/组，含提交至 1×1 ReadPixels 等待，不能拆成纯 GPU Pass 时间）：
  - `3-Wav 平滑透明 BSDF`：中位 **0.973 ms**（P95 1.430 ms）
  - `Neural T1.1（直射 + T1.0 环境）`：中位 **2.675 ms**（P95 4.204 ms）
  - `Neural T1.2（直射 + 粗糙 IBL 网络）`：中位 **2.665 ms**（P95 4.068 ms）——相对 T1.1 **零额外耗时**。

---

## 复跑指南

在 `Assets/Mine/Neural/Neural Transparent` 目录使用 Python 3.12（`Offline~/requirements.txt`）与 Unity 6000.7.1f1：

1. **T1.0**：`python -B Offline~/t10_spectral.py` → Unity 菜单 **Tools → Neural Transparent → Check T1.0**（或 `-executeMethod Lab.NeuralTransparent.ThinFilmT10Check.Run`）→ `python -B Offline~/compare_t10.py`
2. **T1.1**：Unity 菜单 **Tools → Neural Transparent → Check T1.1**（或 `Lab.NeuralTransparent.ThinFilmBSDFCheck.Run`）→ `python -B Offline~/compare_t11.py`
3. **T1.2**：`python -B Offline~/t12_ibl.py` → Unity 菜单 **Tools → Neural Transparent → Check T1.2**（或 `Lab.NeuralTransparent.ThinFilmT12Check.Run`）→ `python -B Offline~/compare_t12.py`
4. **T2**：`python -B Offline~/t2_unified.py` → Unity 菜单 **Tools → Neural Transparent → Bake T2 moments** + **Check T2**（批处理 `Lab.NeuralTransparent.UnifiedTransparentT2Check.BakeAndCheck`）→ `python -B Offline~/compare_t2.py`
5. **T3**：Unity 菜单 **Tools → Neural Transparent → Check T3**（批处理 `Lab.NeuralTransparent.TransparentStyleT3Check.Run`）→ `python -B Offline~/compare_t3.py`
6. **T4**：`python -B Offline~/t4_shadow.py` → Unity 菜单 **Tools → Neural Transparent → Check T4**（批处理 `Lab.NeuralTransparent.TransparentShadowT4Check.Run`）→ `python -B Offline~/compare_t4.py`
7. **T4.5**：`python -B Offline~/t45_shadow_full.py` → Unity 菜单 **Tools → Neural Transparent → Check T4.5**（批处理 `Lab.NeuralTransparent.TransparentShadowT45Check.Run`）→ `python -B Offline~/compare_t45.py`
8. **T4.6**：`python -B Offline~/t46_shadow_bench.py` → Unity 菜单 **Tools → Neural Transparent → Benchmark T4.6 (Analytic vs Neural)**（批处理 `Lab.NeuralTransparent.TransparentShadowBenchT46.Run`）→ `python -B Offline~/compare_t46.py` → `python -B Offline~/build_index.py`

## 边界与后续

- T1 → T4.5 已在完全隔离环境下跑通「全光谱薄膜 → 6 类统一透明单 Pass + 缓存降耗 → 三层正交艺术控制（PBRToon 法线压缩）→ 透明投影 2-RT 基线 → 三项管线缺口补齐（`RG16F` 厚度 + Compute 前向折射 Splat 神经滤波 + 光空间阴影剔除）」。后续即可评估正式接入 `PC_Renderer.asset` / `TransparentFeature`（以及将 T3 艺术控制层与 T4.5 投射 Pass 合并为生产级 Shader）和 macOS / Metal 端实测。
