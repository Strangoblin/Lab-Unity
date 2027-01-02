# Neural Ambient A0–A2 轻量级环境神经光场与双材质接入归档

[主线 README](../../../Assets/Mine/Neural/Neural%20Ambient/README.md) · [交互对照页](../../../Assets/Mine/Neural/Neural%20Ambient/Offline~/results/A1/compare.html) · [完整报告](../../../Assets/Mine/Neural/Neural%20Ambient/Offline~/results/A1/report.json) · [统一契约库](../../../Assets/Mine/Neural/Neural%20Ambient/Runtime/NeuralAmbient.hlsl)

## 核心定位与设计

将场景环境光表示从 `Neural Opaque` 与 `Neural Transparent` 解耦，独立为隔离沙箱 `Assets/Mine/Neural/Neural Ambient`（未改 `PC_Renderer.asset`、`SSGIFeature.cs` 或已归档材质），验证「零纹理远场基底 + 复用 SSGI/SSVGI 近场观测 + 极轻空间神经光场」的性价比与双向接入能力：

- **统一契约**（[NeuralAmbient.hlsl](../../../Assets/Mine/Neural/Neural%20Ambient/Runtime/NeuralAmbient.hlsl)）：暴露 `AmbientQuery` / `AmbientFieldSample`、`NeuralAmbient_SampleLobe`、`NeuralAmbient_SampleDiffuse` 与 `NeuralAmbient_SampleAnisoReflection`，使 `Opaque L6` 与 `Transparent T3` 零修改共用同一套空间变化、方向性遮蔽与各向异性环境查询（补齐 Transparent 原 `EvalEnvT3` 缺少空间变化、分类亮源与各向异性环境反射的短板）。
- **轻量网络**（[A1AmbientWeights.hlsl](../../../Assets/Mine/Neural/Neural%20Ambient/Runtime/A1AmbientWeights.hlsl)）：`12→24→24→16` SiLU（1,312 参数 / 2.62 KiB FP16），引入方向性天空可见度向量 $\sigma(\text{visBias} + \boldsymbol{\omega}\cdot\mathbf{v}_{\text{open}}/(1+2.5 r^2))$ 与置信度门控 SSGI 动态残差，无需 Cubemap 或 25 系数 SH4。

## 关键实测证据（Unity 6000.7.1f1 / D3D12 / RTX 5070）

- **3D 多弹射 5 档帕累托消融**（512 留出点 × 16 方向 × 3 粗糙度 + 256 动态发光板）：
  - `GlobalSky (0 B)`：静态全域 `58.46%`（盲区 `56.57%`，壁龛 `66.64%`，动态 `58.87%`）
  - `A0_AnalyticSSGI (0 B)`：静态全域 `53.90%`（盲区 `56.57%`，动态 `54.48%`）
  - `A1_Spatial24 (2.24 KiB)`：静态全域 **`19.69%`**（中粗 `12.09%`，漫射 `14.90%`，盲区 `19.13%`），动态 `28.60%`
  - `A1_Hybrid24 (2.62 KiB)`：静态全域 **`21.12%`**（中粗 `13.76%`，漫射 `16.67%`，盲区 `20.08%`），动态全屏 **`27.87%`** / 动态可见区 **`28.16%`**（全部档位最优）
- **Unity GPU 与双材质验收**：`NeuralAmbientOpaque.shader`（4 URP Pass）与 `NeuralAmbientTransparent.shader`（Forward）均 0 错误 / 0 警告；GPU vs CPU 合并 NRMSE **`0.00093%`**（`max_abs = 1.15e-04`）；双材质壁龛（`0.090`）与庭院（`0.159`）空间区分清晰，动态绿色 SSGI 增益 **`+0.2134`**，默认 `PC_Renderer` 冒烟 `0 NaN`。
- **2048² 同步墙钟耗时**（6 轮 × 12 样本，ARGBHalf）：`Opaque_L6Direct 0.842 ms`、`Opaque_A0Analytic 1.011 ms`、`Opaque_L6ProbeCache 1.266 ms`、`Opaque_A1Spatial24 1.570 ms`、**`Opaque_A1Hybrid24 1.678 ms`**（较 `Opaque_L6SH4Cache 2.444 ms` 提速 **31.3%** 且升级为完整 3D 空间+SSGI 动态环境场）、**`Trans_A1Hybrid24 1.548 ms`**。后续统一接入时可下沉至 1/4 屏或 SSVGI 顶点/表面点级执行以进一步降耗。
