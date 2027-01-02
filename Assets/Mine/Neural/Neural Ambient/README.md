# Neural Ambient · 轻量级环境神经光场（A0 → A2 阶段归档）

[阶段记忆](../../../../.agents/memory/unity/2027-01-02-neural-ambient.md) · [完整报告](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Ambient/A1/report.json) · [5 档消融数据](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Ambient/A1/fit.json) · [2048² 计时样本](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/Neural%20Ambient/A1/timing.csv) · [统一契约库](Runtime/NeuralAmbient.hlsl) · [Opaque 示例材质](Runtime/NeuralAmbientOpaque.mat) · [Transparent 示例材质](Runtime/NeuralAmbientTransparent.mat)

> **当前状态（阶段归档，待联合入库）**：本分支在隔离目录 `Assets/Mine/Neural/Neural Ambient` 内完成「跨材质环境光契约解耦 + 复用 SSGI/SSVGI 的轻量神经环境场消融 + `Neural Opaque L6` / `Neural Transparent T3` 双向接入与 URP 17 实测」（未修改 `PC_Renderer.asset`、`SSGIFeature.cs` 或已归档的 `Neural Opaque` / `Neural Transparent` 资产）。后续待全部神经渲染分支完成后统一合入管线并按需移至 1/4 分辨率或 VGI 表面点级执行以进一步压低开销。

> **历史数据清理（2027-01-02）**：`Offline~/results/` 下的交互页、GPU 读回与数据集已移出仓库；数值摘要存入 [证据归档](../../../../.agents/memory/unity/evidence/2027-01-02-neural-archive/README.md)，可用本目录 `Offline~` 脚本重新生成（输出目录已被 `.gitignore` 忽略）。

## 核心架构：分离「材质方向矩」与「场景环境光场」

1. **零纹理远场基底（48 B 常量）**：天空 L1 偶极（`SKY_L0` / `SKY_L1`）+ 1 个主导高频太阳/天窗亮源，按查询粗糙度做解析球面高斯（SG）卷积，兜底 SSGI 离屏与背面盲区。
2. **SSGI + 空间神经环境场（`A1HybridNetwork`，`12→24→24→16` SiLU，1,312 参数 / 2.62 KiB FP16）**：
   - 输入：归一化世界坐标 `posWS`、表面法线 `normalWS`、上一帧或低分 SSGI/SSVGI 的 `ssgiAO`、`log1p(ssgiDiffuse.rgb)` 与 `ssgiConf`（离屏失配时为 `0`）。
   - 输出 `AmbientFieldSample`（16 浮点）：近场局部反弹基底 `nearIso`、**方向性天空可见度** $\sigma(\text{visBias} + \boldsymbol{\omega}\cdot\mathbf{v}_{\text{open}} / (1 + 2.5 r^2))$（低粗糙度锐利切分窗外与墙面、漫射平滑过渡）、主导近场反弹方向/颜色/锐度 `(domDirWS, domColor, domSharpness)`，以及置信度门控动态残差权重 `dynTrust`（实时追踪未见过的动态彩色发光体）。
3. **跨材质统一查询接口（[NeuralAmbient.hlsl](Runtime/NeuralAmbient.hlsl)）**：
   - `NeuralAmbient_SampleLobe(sample, dirWS, roughness)`：任意材质按方向与粗糙度查询环境辐亮度；
   - `NeuralAmbient_SampleDiffuse(sample, bodyAxisWS, compressionSharpness)`：直接支持 `Opaque L6` 的 PBRToon 压缩散射轴与 `Transparent T3` 的内部体散射；
   - `NeuralAmbient_SampleAnisoReflection(...)`：2-Tap 各向异性切线展宽查询，让 `Opaque L6`（拉丝金属）与 `Transparent T3`（各向异性镀膜水晶）共用同一套空间变化各向异性环境反射。

## 5 档精度–载荷帕累托消融（3D 两弹射真值：512 留出点 × 16 方向 × 3 粗糙度 + 256 动态发光板）

测试场景为含暖红陶墙、青蓝壁龛、顶棚遮挡、中心柱与开阔日光庭院的 3D 空间（天空可见度 `5.5%–80.9%`），SSGI 模拟 35% 离屏/反遮挡盲区与 5% 噪声；动态集在未见位置加入绿色发光板（仅 SSGI 可观测，静态空间网络不可见）：

| 方案 | 参数 / FP16 载荷 | 静态全域 | 离屏盲区 | 壁龛暗区 | 高光 `r=0.15` | 中粗 `r=0.45` | 漫射 `r=1.0` | 动态全屏 | 动态可见区 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `GlobalSky`（全局静态远场） | 0 / 0 B | 58.46% | 56.57% | 66.64% | 66.13% | 54.41% | 52.29% | 58.87% | 58.71% |
| `A0_AnalyticSSGI`（纯解析 SSGI 融合） | 0 / 0 B | 53.90% | 56.57% | 60.63% | 61.30% | 49.44% | 48.48% | 54.48% | 53.52% |
| `A1_Spatial24`（纯空间 `4→24→24→16`） | 1,120 / 2.24 KiB | **19.69%** | **19.13%** | **22.66%** | **27.00%** | **12.09%** | **14.90%** | 28.60% | 29.10% |
| `A1_Hybrid16`（轻混 `12→16→16→16`） | 752 / 1.50 KiB | 22.33% | 21.07% | 25.88% | 29.49% | 15.19% | 17.98% | 28.64% | 28.85% |
| **`A1_Hybrid24`（主部署 `12→24→24→16`）** | **1,312 / 2.62 KiB** | **21.12%** | **20.08%** | **24.34%** | **28.31%** | **13.76%** | **16.67%** | **27.87%** | **28.16%** |

### 核心发现

- **方向性天空可见度是低成本高光质量的关键**：仅增加 3 维输出 `skyOpenVec`，便把全向误差从各向同性标量可见度的 `24.1%` 压到 `19.7%–21.1%`（相对全局天空降约 **3×**，中粗糙度降 **4×–4.5×**）。
- **纯解析 SSGI 融合（A0）无法替代空间先验**：离屏盲区（`56.57%`）与缺少方向性反弹使 A0 仅比全局天空改善 `4.6%`；加入 2.62 KiB 空间+SSGI 混合网络后，静态全向、盲区与暗壁龛误差均砍去超过一半，同时在未见动态发光板上保持全部档位最优。

## Unity 6 / URP 17 实测与 2048² 帕累托耗时（RTX 5070 / D3D12）

- **编译与 GPU 一致性**：[NeuralAmbientOpaque.shader](Runtime/NeuralAmbientOpaque.shader)（`Forward` / `DepthOnly` / `DepthNormals` / `ShadowCaster`）与 [NeuralAmbientTransparent.shader](Runtime/NeuralAmbientTransparent.shader)（`Forward`）均 **0 错误 / 0 警告**；4 模式 × 2 SSGI 状态 × 2 粗糙度扫描相对 CPU 独立推理合并 NRMSE **`0.00093%`**（最大绝对差 `1.15e-04`）。
- **双材质同场与管线冒烟**：同一套 `NeuralAmbient.hlsl` 同时驱动 `Opaque L6`（拼接拉丝）与 `Transparent T3`（各向异性镀膜水晶），壁龛区（均亮 `0.090`）与日光庭院（均亮 `0.159`）空间明暗与冷暖色溢清晰区分；开启实时绿色 SSGI 观测后获得 **`+0.2134`** 绿通道净响应；默认 `PC_Renderer` 冒烟渲染 `0 NaN`。
- **2048² 同步墙钟耗时**（`ToonOutlineDemoRenderer`，ARGBHalf，6 轮交错反序 × 12 样本，SubmitRenderRequest 至 1×1 ReadPixels；非纯 GPU 时间，未测 Metal 或连续帧率）：

| 配置 | 中位耗时 (ms) | P95 (ms) | 相对 `L6Direct` 增量 | 说明 |
|---|---:|---:|---:|---|
| `Opaque_L6Direct` | 0.842 | 1.172 | 基线 | 仅直接光 |
| `Opaque_A0Analytic` | 1.011 | 1.171 | `+0.169 ms` | 0 B 纯解析 SSGI + 远场 |
| `Opaque_L6ProbeCache` | 1.266 | 1.899 | `+0.424 ms` | 单一全局静态 URP 探针 + 320 KiB 缓存 |
| `Opaque_A1Spatial24` | 1.570 | 1.892 | `+0.728 ms` | 2.24 KiB 3D 空间光场（零探针/零 SH） |
| **`Opaque_A1Hybrid24`** | **1.678** | **2.110** | **`+0.836 ms`** | **2.62 KiB SSGI+空间融合，较 `L6SH4Cache` 提速 31.3%** |
| `Opaque_L6SH4Cache` | 2.444 | 2.786 | `+1.602 ms` | 静态单一全局天空 SH4 + 缓存 |
| **`Trans_A1Hybrid24`** | **1.548** | **1.913** | — | **Transparent T3 缓存 + 同一套 A1 Hybrid24 环境场** |

## 未来正式合入蓝图与性能演进空间

1. **低频解耦提速（后续合入阶段）**：当前基准为**逐像素满 2048²** 执行 `A1Hybrid24` MLP（增量 `+0.836 ms`）。由于 `AmbientFieldSample` 本质上是空间低频信号，未来统一接入时可将其前移至 **1/4 分辨率屏幕 Pass 或 `SSVGI` 表面点/顶点阶段**（仅产出 16 浮点场，再由 `Opaque`/`Transparent` 逐像素执行极轻的 `NeuralAmbient_SampleLobe` 解析查询），预计可将环境网络开销再压低一个数量级（至 `~0.1 ms` 级）。
2. **与 `SSGIFeature` 协同**：统一接入时开启 `_UseSSGITextures = 1` 直接读取上一帧 `_SSGIAOTexture` / `_SSGIDiffuseTexture`（及 SSVGI 表面点），并在 `SSGIComposite` 中跳过已消费 `Neural Ambient` 的神经材质像素，避免后处理 0.04 塑料 Fresnel 与重复加光。
3. **动态场景在线更新**：当前静态空间分支为单场景离线权重；后续大场景可结合 `SSVGI` 表面点或轻量在线微调（NRC-lite）做区域分块权重切换。

## 复跑指南

1. 生成 3D 多弹射数据集：`python -B Offline~/a0_scene.py`
2. 5 档帕累托训练与 HLSL 权重导出：`python -B Offline~/a1_train.py`
3. Unity GPU 校验与 2048² 基准：菜单 **Tools → Neural Ambient → Check A1-A2**（批处理 `-executeMethod Lab.NeuralAmbient.NeuralAmbientCheck.Run`）
4. 核验报告与交互页打包：`python -B Offline~/compare_a1.py`
