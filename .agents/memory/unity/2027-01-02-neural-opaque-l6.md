# Neural Opaque L6 互易物理瓣、URP 全管线验收与阶段归档

[主线 README](../../../Assets/Mine/Neural/Neural%20Opaque/README.md) · [验证总览页](../../../Assets/Mine/Neural/Neural%20Opaque/Offline~/results/index.html) · [L6 交互对照](../../../Assets/Mine/Neural/Neural%20Opaque/Offline~/results/L6/compare.html) · [L6 报告](../../../Assets/Mine/Neural/Neural%20Opaque/Offline~/results/L6/report.json) · [L6 主线材质](../../../Assets/Mine/Neural/Neural%20Opaque/Runtime/OpaqueL6.mat)

## 核心改进与归档定位

本阶段将不透明神经材质（L0→L6）在隔离沙箱 `Assets/Mine/Neural/Neural Opaque` 内收口归档，不修改 `PC_Renderer.asset` 或既有场景，不接入 `Neural Pipeline`（特征级神经渲染另有用途）。**参数面板精简、可控性整理以及面向正式项目的统一管线接入已明确登记延后**，待全部神经类渲染研发完成后统一实施。

- **视无关互易物理瓣**（[L6Transport.hlsl](../../../Assets/Mine/Neural/Neural%20Opaque/Runtime/L6Transport.hlsl) / [L6Weights.hlsl](../../../Assets/Mine/Neural/Neural%20Opaque/Runtime/L6Weights.hlsl) / [L6Codes.hlsl](../../../Assets/Mine/Neural/Neural%20Opaque/Runtime/L6Codes.hlsl)）：
  - 解码器 `L6Decode(float4 z)` 彻底去除 `N·V` 输入（`4→20→20→20` ReLU，940 参数 / 1.88 KiB）；固定预设 0–5 直接走零 MLP 精确常量路径。
  - 散射主体升级为对称 3×3 Bernstein 平方核；高光升级为显式各向异性高度相关 Smith GGX（宽度 `0.3–2.5` 自动守恒，无需事后补偿）；绒面采用视无关互易微纤维可见性。
  - `OpaqueL6.shader` 改用 `SV_IsFrontFace`（`FRONT_FACE_SEMANTIC`）翻转真实背面法线，修复 `dot(n, view) < 0` 在 145° 球体轮廓处误翻正面法线导致亮边丢失的问题。
- **重对齐环境方向矩与独立缓存门控**（[L6Environment.hlsl](../../../Assets/Mine/Neural/Neural%20Opaque/Runtime/L6Environment.hlsl) / [PresetMomentsL6.asset](../../../Assets/Mine/Neural/Neural%20Opaque/Runtime/PresetMomentsL6.asset)）：
  - 以 L6 物理瓣重训 `EnvPeakL6`（5→32→32→12 SiLU）与 `EnvSheenL6`（2→12→12→4 SiLU），烘焙 320 KiB 缓存（覆盖至 `nv = 0.02`）。
  - Peak 与 Sheen 独立门控命中缓存，修改 `_PeakWidth` 不影响 Sheen 缓存，保持开启缓存下的 `0.00e+00` 正交零串扰。

## 关键实测证据（Unity 6000.7.1f1 / D3D12 / RTX 5070）

- **解码精度与物理守恒**：留出 NRMSE 为 Slab `1.81%`、GGX `0.001%`、Brushed `0.002%`、Sheen `0.036%`、Mix `1.57%`、Splice `0.98%`；6 预设及 `width = 0.3/1.6/2.5` 全方向白炉与方向能量均 `≤ 0.6843 < 1.0`（超限数 0），32,768 对 Sobol 方向互易偏差 `7.80e-08 – 2.40e-06`。
- **掠射角物理置信度**：同条件各向同性 GGX 金属（`r=0.55, F₀=0.45`）留出角（75°–145°）NRMSE 从 L5 的 `44.66%` 降至 **`1.58%`**（145° `2.02%`，PBRToon 为 `14.98%`）；各向异性拉丝金属（`r=0.615, aspect=0.57`）零拟合全角 NRMSE 为 `0.0018%`（0°）与 `0.0017%`（45°）。
- **环境积分与缓存**：Direct GPU vs CPU 最大绝对差 `1.67e-06`；白环境与直光白炉偏差 `0.15%–1.35%`；320 KiB 缓存汇总误差 `0.0202%`（256² 球体 `0.0063%`，回退差 `0.00e+00`）；9 张 Poly Haven HDRI（Adaptive + SH3–4 + 缓存）合并误差 **`4.32%`**（优于 L4.8 的 `4.93%`）。
- **URP 17 管线与正交验证**：4 个 Pass（`Forward` / `DepthOnly` / `DepthNormals` / `ShadowCaster`）全关键字变体 0 错误 / 0 警告；11 态风格非目标串扰 `0.00e+00`，`DepthOnly`/`DepthNormals` 漂移 `0.00e+00`；实测 URP 主光软阴影投射接收（最大差 `0.352`）、Forward+ 附加点光（`+0.0742`）、URP 原生反射探针、6 预设单 Shader 展示及默认 `PC_Renderer` 冒烟渲染全通过。
- **2048² 同步墙钟耗时**（6 轮交错反序 × 12 样本，ARGBHalf）：`PBRToon 0.799 ms`、`L6Direct 0.825 ms`、`L5ProbeCache 1.605 ms`、`L6ProbeLive 2.102 ms`、**`L6ProbeCache 1.257 ms`**（较 L6 实时降 `40.2%`，较 L5 缓存降 `21.7%`）、`L6SH2Cache 2.014 ms`、`L6SH4Cache 2.403 ms`（未测 Metal 与连续帧率）。
