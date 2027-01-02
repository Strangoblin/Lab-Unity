# Neural Transparent T4.6：简化透明阴影解析方程 vs 神经网络性能帕累托基准

## 目标与隔离边界

- 补齐项目此前缺失的标准非神经透明阴影解析对照，在严格隔离的 `Assets/Mine/Neural/Neural Transparent/` 沙箱内将 3 档标准解析透明阴影方程与 T4 / T4.5 神经网络做同口径精度与 GPU 性能基准。

## 对照方程与实测分层

- **3 档非神经解析方程**（[TransparentShadowAnalyticBench.hlsl](../../../Assets/Mine/Neural/Neural%20Transparent/Runtime/TransparentShadowAnalyticBench.hlsl) / [AnalyticShadowCasterT45.shader](../../../Assets/Mine/Neural/Neural%20Transparent/Runtime/AnalyticShadowCasterT45.shader)）：
  1. `Analytic T1`：Schlick Fresnel + Beer-Lambert 物理直透（1-Tap，无焦散）；
  2. `Analytic T2`：能量约束 Gullstrand 厚透镜折射雅可比 `1/|det J|` + R/G/B 色散（5-Tap `RG16F`，无 Splat/无网络）；
  3. `Analytic T3`：复用同一 `RG16F + 256²→128²` 前向折射 Compute Splat，接收端改用纯解析粗糙度自适应 3 尺度滤波（无网络）。
- **Unity 6 D3D12 三层计时**（[TransparentShadowBenchT46.cs](../../../Assets/Mine/Neural/Neural%20Transparent/Editor/TransparentShadowBenchT46.cs)，RTX 5070，72 样本轮换）：
  - **16× 批处理均摊投射端与 Splat**：`Analytic 512²` `0.0120 ms`、`T2 缓存 512²` `0.0152 ms`（仅 `+3.2 µs`）、`T2 实时 48 宽 512²` `0.0259 ms`、`Compute Splat 256²→128²` `0.0270 ms`。
  - **16× 批处理均摊 2048² 满屏接收端微基准**（摊薄单次提交与 ReadPixels 底噪）：
    - `Analytic T1`：`0.049 ms`（总 GPU `0.061 ms`，阴影 NRMSE `121.7%`）
    - `Analytic T2 雅可比`：`0.061 ms`（总 GPU `0.073 ms`，阴影 NRMSE `84.0%`）
    - `Analytic T3 Splat+解析滤波`：`0.120 ms`（总 GPU `0.159 ms`，阴影 NRMSE `36.5%`）
    - `Neural T4 局部 MLP`：`0.163 ms`（总 GPU `0.178 ms`，阴影 NRMSE `70.5%`）
    - `Neural T4.5 Splat+神经滤波`：`0.268 ms`（总 GPU `0.311 ms`，阴影 NRMSE `19.1%`）
  - **单帧端到端 URP 全链路（含相机早退与提交）**：`Analytic T1` `0.828 ms`、`Analytic T2` `0.794 ms`、`Neural T4` `0.837 ms`、`Analytic T3` `0.906 ms`、`Neural T4.5` `0.971 ms`（T4.5 相对解析档 3 实景增量仅 `+0.064 ms`）。

## 关键判断

1. **旧 T4（无 Splat 纯局部网络）被解析档 3（Splat + 解析滤波）严格帕累托支配**（`0.178 ms / 70.5%` 劣于 `0.159 ms / 36.5%`），证明透明焦散的非局部传输应交由极轻量的物理前向 Splat（`0.027 ms`）承担。
2. **神经网络在两端收益明确**：投射端借 T2 288 KiB 缓存仅多 `+3.2 µs` 即可统一覆盖 6 类复杂透明物理；接收端在 Splat 之上增加 `16→24→24→4` 神经焦散滤波（满屏 `+0.148 ms`、实景早退后 `+0.064 ms`）将阴影区误差从 `36.5%` 再压低近一半至 `19.1%`。
3. 同一 `RG16F + Splat` 管线天然支持 **低（解析 1/2，0.06–0.07 ms）/ 中（解析 3，0.16 ms）/ 高（神经 T4.5，0.31 ms）** 三档画质分级。

## 入库与归档收口

- **已收入项目共享 HLSL 库**：解析档 2（`TransparentShadow_AnalyticJacobian`）与解析档 3（`TransparentShadow_AnalyticSplatFilter`）连同光学打包解包、解析投射 Fresnel+Beer 辅助函数已写入 [TransparentShadowAnalyticFunction.hlsl](../../../Assets/Mine/Special/HLSL/RenderProcessor/TransparentShadowAnalyticFunction.hlsl) 并接入 [RenderProcessor.hlsl](../../../Assets/Mine/Special/HLSL/RenderProcessor.hlsl)（无状态、零 CBUFFER、零全局纹理冲突；Unity 6000.7.1f1 D3D12 实测复验 0 错误 / 0 警告）。
- **神经透明分支暂存归档**：`Assets/Mine/Neural/Neural Transparent/` 已补齐 `Offline~/.gitignore`、`README.md` T1→T4.6 阶段总览与 4 步合入蓝图及刷新后的 `index.html`，暂不改动 `PC_Renderer.asset` 与 `TransparentFeature`，待其它材质/管线分支完成后统一合入。

## 产物索引

- 帕累托对比页：[T46/compare.html](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T46/compare.html) · 总览页：[index.html](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/index.html) · 报告：[report.json](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T46/report.json)
