# Wave — 3-cascade Phillips FFT 波浪场

> FieldKey `Wave`，FieldOrder `-100`。世界空间、单位为米的**周期性**位移场。
> 通道架构与注册 / 调度见 [FieldManager/README.md](../README.md)；Water 材质消费见
> [Water.md](../../../Shaders/Render/Water/Water.md)。

## 1. 输出契约

每一帧发布三组全局量：

| 全局 | 内容 |
|---|---|
| `_WaveDisplacement0..2` | RGBA：RGB = 世界空间 XYZ 位移（米），A = foam |
| `_WaveNormal0..2` | RGB = 世界空间法线，编码为 `normal * 0.5 + 0.5` |
| `_WavePatchSize0..2` | 每级 patch 的世界尺寸（米） |
| `_WaveFieldValid` / `_WaveFieldTime` / `_WaveFieldVersion` | 有效性 / 快照时间 / 版本（诊断） |

采样入口在 [WaveField.hlsl](WaveField.hlsl)：

```hlsl
SampleWaveDisplacementWS(positionWS)   // 世界位移（米）
SampleWaveNormalWS(positionWS)         // 单位法线
SampleWaveNormalBlendWS(positionWS)    // 原始 0.6/0.3/0.1 未归一化混合（Water 用）
SampleWaveFoam(positionWS)             // 原始 0.5/0.3/0.2 泡沫混合
```

- 纹理在 XZ 平面按 `positionWS.xz / _WavePatchSize` 采样，**无限重复**；与 Wind 的有限矩形不同。
- 水面焦散在每次 FFT 更新后对细级位移纹理生成 mip，并读取 G 通道的低通高度。水面原有位移读取仍使用 mip 0。
- 没有 producer 时绑定中性纹理并令 `_WaveFieldValid = 0`；消费者应乘该标记。
- Compute 侧用 `FieldManager.BindCompute(WaveFieldBindings.Instance, shader, kernel)`。

## 2. 文件

| 文件 | 职责 |
|---|---|
| `WaveFieldProvider.cs` | 资源所有权、三级 cascade 调度、全局发布、Compute 绑定 |
| `WaveField.compute` | 5 个 kernel：频谱初始化 / 时间演化 / choppy 谱 / 2D IFFT / 输出合并 |
| `WaveFieldBindings.cs` | FieldKey、GPU 属性 ID、中性回退 |
| `WaveField.hlsl` | 材质与 Compute 共用的采样契约 |

## 3. 每帧管线

```text
for cascade c in 0..2:
    InitSpectrum（仅 dirty 时）→ H0[c]
    TimeEvolve: H0 → Ht

    Height:  Copy Ht → pingA → IFFT2D（行 + 列）→ heightRaw
    ChoppyX: PrepareChoppy(axis=0) → pingA → IFFT2D → choppyXRaw
    ChoppyY: PrepareChoppy(axis=1) → pingA → IFFT2D → choppyYRaw
    MergeOutput: heightRaw + choppyXRaw + choppyYRaw → displacementTex + normalTex
```

- 每级 256×256，ARGBFloat，`enableRandomWrite`，Repeat + Bilinear。
- `IFFT2D` 每次只做一行/一列：水平 dispatch `(1, 256, 1)`，垂直 `(256, 1, 1)`。
- `PrepareChoppy` 只在频域写谱；**它后面的 `RunIFFT()` 不能省**，否则 `MergeOutput` 会把频域谱当空间位移读。
- `InitSpectrum` 只在参数变化后的第一次 `Advance` 运行，其余帧从 `H0` 开始。

## 4. 数学与实现要点

### 4.1 Phillips 频谱

```text
L   = _windSpeed² / _gravity
P(k)= _Amplitude · norm · exp(-1 / (k² L²)) / k⁴ · max(0, k̂·ŵ)^power
H0  = sqrt(P/2) · (εr + i εi)            // ε 为高斯噪声
```

- `k = (id - N/2) · 2π / _LengthScale`：中心化波数，`_LengthScale` 即该级 patch。
- 方向瓣 `cos^power`；`norm` 在 CPU 按 downwind 半球积分均值归一化，power=3 时为 1。
- 谱峰波长 `λ_peak ≈ 2π√2 · L = 0.906 · U²`（U 为 m/s）。

### 4.2 时间演化与色散

```text
ω = sqrt(_gravity · |k|)
Ht(k,t) = H0(k) e^{iωt} + conj(H0(k)) e^{-iωt}
```

当前实现中 `Ht` 是实数（`Ht.g = 0`）；后续 IFFT 取实部得到高度场。

### 4.3 Choppy / Gerstner 水平位移

```text
C(k) = -i · (k_axis / |k|) · Ht(k)
```

- 乘以 `-i` 是 90° 相位移动；IFFT 后水平位移与高度场构成 Hilbert 对，产生波峰聚拢。
- 符号已用 Jacobian 数值验证：正波峰处压缩（J 下降），不应翻转。
- `MergeOutput` 把 X/Z 分量乘 `_choppyScale`；高度乘 `_heightScale`。

### 4.4 IFFT2D

- 8-bit radix-2 DIT 蝶形；**输入按 bit-reversal 采样**，输出为自然序。
- 频谱是中心化的 `k = (index - N/2)·dk`，输出按轴乘 `(-1)^index` 完成空间域 fftshift。
- 变换本身不归一化；`MergeOutput` 统一乘 `invN = 1/256`。
- 改动这里必须同时跑「脉冲测试」：中心 bin (129,129)（k=+1）应得到平滑 `cos`；
  bin (1,1)（k=-127）应得到 `(-1)^(x+y)·cos`；若得到 ±1 棋盘说明位反转或 fftshift 丢了。

### 4.5 MergeOutput

```text
displacement = (choppyX · _choppyScale, height · _heightScale, choppyY · _choppyScale)
normal       = normalize(cross(tangentZ, tangentX))    // 位移场有限差分
foam         = max(crestFoam, jacobianFoam)
               crestFoam    = saturate(-laplacian · 0.05)
               jacobianFoam = 1 - saturate(J · 4)
```

- 法线来自位移场（含水平位移）的空间差分，不是解析法线。
- Jacobian 同时是折返指标；`J < 0.25` 开始出泡沫。

## 5. 参数

`WaveFieldProvider` 的序列化字段（Inspector）：

| 字段 | 代码默认 | 单位 | 作用 |
|---|---:|---|---|
| `_fftCS` | — | — | `WaveField.compute` 引用 |
| `_cascadeScales` | 40 / 8 / 1.6 | m | 三级 patch 尺寸；同时决定纹理世界周期与每波长采样数 |
| `_cascadeAmplitudes` | 0.3 / 0.15 / 0.05 | — | 每级谱能量倍率；`RMS ∝ √A` |
| `_cascadeDirectionality` | 3 / 1.6 / 0.7 | — | 每级 `cos^p` 方向瓣；3 ≈ 原 Phillips |
| `_windSpeed` | 10 | m/s | 决定谱峰波长与总能量 |
| `_windDirection` | (1, 0.3) | XZ | 风向 |
| `_choppyScale` | 0.3 | — | 水平位移倍率 |
| `_heightScale` | 0.5 | — | 垂直位移倍率 |
| `_gravity` | 9.81 | m/s² | 深水色散 |

> 场景会覆盖代码默认：RenderScene 使用 `200/100/50`、`1/0.5/0.25`、`height 0.2`、`choppy 0.1`；
> WaterInteractionDemo 使用 `200/100/50`、`0.3/0.15/0.05`、`height 0.5`、`choppy 0.3`。

### Caustics

Wave Provider 的 **Caustics** 组控制共享离屏图。运行时 FFT 在 Update 更新，
Wave 在 LateUpdate 读取同帧交互高度并发布焦散。编辑模式在波场发布和交互预览补步结束时更新。

| 设置 | 默认 | 作用 |
|---|---:|---|
| Caustics Enabled | On | 启停生成，关闭时释放离屏资源 |
| Caustics Resolution | 512 × 512 | 单通道能量图与 RGB 输出分辨率，低带宽可选 256 × 256 |
| Caustics Grid | 128 × 128 | 较低档可选 64 × 64，近景可选 256 × 256 |
| Caustics Cubic Height | On | B 样条重建连续坡度，关时使用较便宜的中心差分 |
| Caustics Focus Depth In Tiles | 0.65 | 虚拟参考深度，以细级 Wave 世界周期计 |
| Caustics Filter | 0.75 | RGB 打包前使用的能量图 mip，越高越柔和 |
| Caustics Dispersion | 0.65 | RGB 偏移的纹素距离，0 输出灰度 |

### Interaction Caustics

| 设置 | 默认 | 作用 |
|---|---|---|
| Interaction Caustics Enabled | On | 交互域内将涟漪与 FFT 高度、坡度合并后重新折射 |
| Interaction Caustics Resolution | 256 × 256 | 局部能量和 RGB 图分辨率 |
| Interaction Caustics Grid | 128 × 128 | 局部折射网格密度，支持 64、128、256 |
| Interaction Caustics Strength | 1 | 交互高度与坡度倍率，0 释放局部图 |

启用场景中的 UniversalInteractionManager 和 WaterInteractionProcessor 后自动读取高度。
全局图使用 FFT 细级周期循环，局部图跟随交互域。两者共享参考深度，滤波和色散按世界纹素尺寸换算。
关闭 **FFT Enabled** 可以单独保留交互波和局部焦散。关闭 Wave 组件或 Caustics Enabled 停止两种焦散。
Water 的 Intensity 和 Scale 分别控制单个材质的最终亮度和额外 mip 偏移。交互域边界内侧 8% 混合两张 RGB 图，其他位置至多读取一张。

### 5.1 波长：`_windSpeed`

| U (m/s) | λ_peak (m) | 实测平均过零波长* | 观感 |
|---:|---:|---:|---|
| 10 | 90.6 | ~28 | 洋面涌浪 |
| 5 | 22.6 | — | 大湖 / 近海 |
| 3 | 8.2 | ~3.6 | 湖面 |
| 2.5 | 5.7 | ~2.8 | 小湖细浪 |
| 2.2 | 4.4 | ~2.4 | 池塘 |

\* 过零波长是场统计，通常是谱峰的 0.3–0.5 倍；同一指标跨参数比较。

### 5.2 尺度与分辨率：`_cascadeScales`

- 纹理世界周期 = patch；patch 应 ≥ 水面尺寸，避免可见重复。
- `texels/λ = 256 · λ / patch`。低于约 8 时法线开始锯齿，低于约 5 不可用。
  例：λ = 3 m 时，patch 200 / 100 / 50 / 25 → 3.8 / 7.7 / 15 / 31 texels。
- 固定 amplitude 时 `RMS ∝ patch`；缩 patch 会同时降幅度。

### 5.3 幅度：`_cascadeAmplitudes` / `_heightScale` / `_choppyScale`

- `RMS ∝ heightScale · patch · U² · √amplitude`（固定分辨率）。
- 尖锐度 `Q = _choppyScale / _heightScale`；保持 `Q ≲ 0.5`，否则正波峰 Jacobian 会翻折。
- 快速换算：patch 减半 → `_heightScale` ×2；wind 减半 → ×4；amplitude ×4 → 幅度 ×2。
- 最终世界位移由消费者再乘自己的响应系数（Water 用 `_HeightIntensity`）；法线在发布时已烘焙。

### 5.4 方向与色散

- `_cascadeDirectionality`：3 = 窄方向涌浪；1.6 / 0.7 = 交叉风浪。大级保持 3。
- `_windDirection` 只影响方向瓣；`_gravity` 一般不动。

## 6. 验证

- **IFFT 脉冲**（隔离 dispatch 当前 kernel）：见 4.4。
- **场回读**：`rmsH`、`rmsX/Z`、相邻相关、过零波长、16×16 低频方差占比、
  `corr(choppyX, -∂h/∂x)` 与 `corr(choppyZ, -∂h/∂z)`。
- 修复后基线（RenderScene，2026-11-22，一次快照）：`rmsH=0.262`、`rmsX/Z=0.108/0.074`、
  相邻相关 `0.982`、过零波长 `28.5 texel`、低频占比 `0.667`、相干性 `0.746/0.738`。
- 修复前基线（同一场景）：`rmsX/Z≈7e-12`、相邻相关 `0.015`、过零波长 `3.8 texel`、
  低频占比 `0.0003`。
- 完整数据与探针：[2026-11-22-wave-fft-choppy-fix.md](../../../../../.agents/memory/unity/2026-11-22-wave-fft-choppy-fix.md)。

## 7. 约束与已知问题

- 分辨率固定 256（`IFFT_N` 硬编码）；三级 cascade；深水重力波，无毛细波 / 流场 / 尾迹。
- 法线来自空间有限差分，不是解析法线；折返时法线会失真。
- 泡沫 alpha 由 Laplacian 与 Jacobian 合成；消费者是否渲染由材质决定。
- Edit mode 下 `[ExecuteAlways]` 的 Update 只在场景重绘时触发；`OnValidate` 会重新 dispatch。
  没有 FieldManager 时 provider 仍可独立运行。
- 2026-11-22 修复：`RunPrepareChoppy` 补 IFFT；`IFFT2D` 补位反转输入与中心频谱 fftshift。
  在此之前水平位移恒为 0，高度场频率 bin 被置换。
