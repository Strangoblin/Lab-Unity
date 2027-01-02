# Neural Transparent T4：透明投影与混合神经焦散（同步 TransparentFeature 契约）

## 目标与隔离边界

- 在 `Assets/Mine/Neural/Neural Transparent/` 内完全隔离验证透明材质的投影与折射焦散（不改动 `PC_Renderer.asset`、`Assets/Mine/Special/**`、`Assets/Mine/Neural/Neural Material/**` 或项目既有场景）。
- 阴影输入契约临时与项目既有 `TransparentLightPass.cs` 严格同步（`_TransparentShadowColorTexture` `RGBA16F`、`_TransparentShadowDepthTexture` `R16F`、`_TransparentShadowWorldToLight`、`_TransparentShadowParams`、`_TransparentShadowDepth`），并记录与评估额外管线信息需求。

## 方案与实现

1. **投射端（[UnifiedTransparentT4.shader](../../../Assets/Mine/Neural/Neural%20Transparent/Runtime/UnifiedTransparentT4.shader)）**：
   - 在 T2 单 Pass Forward 基础上追加 `LightMode="TransparentShadowColor"`（`BlendOp Add, Max`、`Blend Zero SrcColor, One One`）与 `LightMode="TransparentShadowDepth"`（`BlendOp Min`、`Blend One One`），与 `TransparentLightPass.cs` 1:1 对齐。
   - `TransparentShadowColor` 的 RGB 写入视角相关神经网络透射率 $T_{\text{RGB}}(N\cdot L)$；**复用原管线未消费的 `.a` 通道**，以 `2.0 + packed(lensPower, dispNorm, roughNorm)` 编码光学透镜标签，同时保证传统 `ColoredGlass`（`a ≤ 1.0`）自动无损回退。
2. **接收端（[TransparentShadowT4.hlsl](../../../Assets/Mine/Neural/Neural%20Transparent/Runtime/TransparentShadowT4.hlsl) / [T4CausticWeights.hlsl](../../../Assets/Mine/Neural/Neural%20Transparent/Runtime/T4CausticWeights.hlsl)）**：
   - **T4-A（`TransparentShadowT4_DirectTransmission`）**：1-Tap 查 T2 神经透射彩色阴影（零额外参数）。
   - **T4-B（`TransparentShadowT4_NeuralCaustic`）**：仅凭现有 2 张 RT 做光空间 5-Tap 深度差分估算局部斜率与曲率，拼接接收距高 `dz` 与 `.a` 解包光学标签，由 `12→24→24→4` SiLU MLP（1,012 参数，2,024 B）预测 HDR 焦散增益与 RGB 色散彩边。
3. **离线 3D 光子真值与验证（[t4_shadow.py](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/t4_shadow.py) / [TransparentShadowT4Check.cs](../../../Assets/Mine/Neural/Neural%20Transparent/Editor/TransparentShadowT4Check.cs)）**：
   - 离线追踪 3D 色散折射光子（8 训练椭球 × 5 高度 = 163,840 px；3 留出验证椭球 × 4 高度 = 49,152 px，HDR 封顶 6.0）。
   - Unity 端在隔离 PreviewScene 完整复现 `TransparentLightPass` 的两张 RT 与投影矩阵，采集 6 材质 × 3 模式、4 档距高动态聚焦扫测、3 种未见非球形（圆柱 / 胶囊 / 立方体）以及 2048² 接收器同步墙钟计时。

## 关键证据（Unity 6000.7.1f1 / Direct3D12 / NVIDIA GeForce RTX 5070）

- **离线留出 3D 光子消融**：
  - Legacy 固定透射：全域 NRMSE `32.1%`，阴影区 NRMSE `97.4%`
  - T4-A 神经直透（1-Tap）：全域 `35.1%`，阴影区 `121.7%`（无聚光峰）
  - 解析薄透镜近轴近似（5-Tap）：全域 `34.4%`，阴影区 `118.0%`
  - **T4-B 混合神经焦散（5-Tap + 24 宽 MLP）**：全域 **`16.2%`**，阴影区 **`57.4%`**
- **Unity GPU 验证与编译**：
  - 全部 Shader 与 C# **0 错误 / 0 警告**（初版 `DecodeT4` 早退曾触发 FXC `use of potentially uninitialized variable` 警告，已改为单出口结构消除）。
  - 6 材质、4 高度与 3 非球形全部无 NaN；零透镜力油膜 `max|B−A| = 0.002`（无伪焦散），紫水晶与镀膜水晶随距高动态聚焦出现 `2.6×–3.2×` HDR 焦散峰。
- **2048² 接收器同步墙钟耗时**（6 轮轮换反转共 72 样本/组，ARGBHalf，含提交至 1×1 ReadPixels 等待）：
  - `Legacy 1-Tap`：中位 **0.759 ms**（P95 0.839 ms）
  - `T4-A 神经直透（1-Tap）`：中位 **0.772 ms**（P95 0.845 ms）
  - `T4-B 混合神经焦散（5-Tap + 24 宽 MLP）`：中位 **0.813 ms**（P95 0.925 ms，仅比旧版 +0.054 ms）

## 管线信息缺口评估（供后续接入 `TransparentFeature` 决策）

1. **最优性价比扩展 — 光学厚度 `RG16F`（零新增 RT）**：现行 `R16F` 仅保留前表面 `minZ`，无法区分空心薄壳与实心厚晶，是阴影区 ~57% 残差的主因；将 `_TransparentShadowDepthTexture` 扩为 `RG16F`（`R=minZ, G=maxZ`）可在不增 RT 数量下补齐厚度。
2. **重型可选扩展 — 稀疏前向折射 Compute Splat + 神经滤波**：阴影贴图局部 5-Tap 无法跨远距搬运大偏折光子；若追求高精度离焦/大偏折焦散，需在 `TransparentLightPass` 后追加稀疏前向折射 Splat Pass。
3. **既有剔除限制**：`TransparentLightPass` 复用主相机 `cullResults`，离屏透明体不投射阴影。

## 产物索引

- 交互对比页：[T4/compare.html](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T4/compare.html) · 总览页：[index.html](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/index.html) · 模块说明：[README.md](../../../Assets/Mine/Neural/Neural%20Transparent/README.md)
