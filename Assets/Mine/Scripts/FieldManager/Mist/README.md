# Mist 贴地雾与全局雾

在 `FieldManager → Mist → Mist Field Provider` 调整雾。保持组件启用，用面板上的两个复选框选择雾层。场景的 `Mist Render Controller` 和可选的 `MistFeature` 负责注入渲染 Pass，同一相机图只记录一次。

| Local Fog | Global Fog | 渲染与资源 |
|---|---|---|
| 开 | 关 | 默认。局部 Mesh 或 AABB 步进 |
| 关 | 开 | 只用一次全屏解析合成。释放局部场贴图和网格，停止地表捕获和模拟 |
| 开 | 开 | 两层各自限制范围，重叠部分累加消光，散射按各层消光加权 |
| 关 | 关 | 跳过 Mist 渲染，释放局部场资源 |

## 面板

关闭 Local Fog 时隐藏前三组和 Debug。AABB 下隐藏 Mesh。Debug 默认折叠。

| 分组 | 调整方法 |
|---|---|
| Camera | Ground Layer Mask 选择地表层。Resolution 为每轴 64、128、256 或 512 个纹素。范围直接沿用 Volume |
| Volume | Mode 选择 Mesh 或 AABB。Anchor 指向体积中心，留空时取自身位置。Size 是沿世界 X、Y、Z 的完整尺寸，单位为米。预制体为 64 × 44 × 64 |
| Mesh | Mesh Segments 控制水平长边格数，上限为 Resolution，短边按比例取整。Base Thickness 为离地基础厚度，单位为米。密度剖面与纹理共同决定可见雾顶，Volume 的上下界负责裁剪 |
| Local Fog · Marching | Quality 选择渲染分辨率和步数预算。Step Count 为 0 时自动，正整数指定步数，保留低透射率早停 |
| Local Fog · Texture | Texture Taps 限制单次密度采样为 1–5 层。Density Texture 读取循环纹理的 R 通道，留空时使用白色。Scale 为每 256 米的重复次数，Speed 为米/秒，Rotation 为水平角度，Threshold 在高度衰减和状态增量之后截去低密度，也参与 Mesh 雾顶起伏。三个细节参数见下表 |
| Local Fog · Shape | Edge Fade 以水平半尺寸为单位。Height Fade 控制垂直衰减 |
| Local Fog · Scattering | Base Color A/B 对应受光与遮光色。Phase G 控制 HG 方向性，Secondary Scattering 控制各向同性二次散射，Ambient Intensity 控制环境光。Light Distance 是朝主光方向的探针距离，单位为米 |
| Global Fog | Center 和 Size 定义固定世界空间盒，独立于局部 Anchor。只有 Color、Softness 和 Height Fade 三个外观参数，无纹理 |
| Debug | View 可查看地表高度、状态、速度、雾缓冲、范围和步数。Step Count 展示分配的预算，不计提前退出 |

**Softness** 是消光长度，单位为米。数值越大，雾越淡。局部雾与 SSC 只在观察方向积分时除以 Softness。调小后薄雾会更显眼，采样范围、密度阈值与单点探针遮光保持不变。**Height Fade** 越大，雾向上衰减越快。Mesh 按离地米数计算，AABB 和全局雾按各自盒底到盒顶的归一化高度计算，0 表示无额外高度衰减。

| Quality | 各轴渲染尺寸 | AABB 自动步数 | Mesh 目标 / 上限 |
|---|---|---|---|
| Low | 1/4 | 12 | 6 / 16 |
| Medium | 1/2 | 20 | 8 / 40 |
| High | 1/2 | 28 | 12 / 64 |

## 局部雾运动与近景采样

| Texture 参数 | 默认值 | 调整方法 |
|---|---|---|
| Density Offset 密度偏移 | 0.5 | 0 偏向高频，0.5 保留原混合，1 只用低频。权重总和保持不变 |
| Speed Offset 速度偏移 | 1 | 范围 0–2。0 时各层同速，1 时四个细节层分别比主体快 15%、30%、45%、60% |
| Direction Offset 方向偏移 | 15° | 范围 0–180°。四个细节层在 Rotation 两侧交替偏转，0° 时各层同向 |

- Texture Taps 为 1 时只采基础层，三个细节参数均不影响画面。Speed 为 0 时各层静止。
- Mesh 和 AABB 使用相机到采样点的距离选取细节。Scale 为 6.4 时，16 米内可用全部五层，之后每增加一倍距离渐隐一层，远处保留两层，实际层数始终受 Texture Taps 限制。光照探针沿用观察点的细节层数。
- 步长相对层高和纹理周期较小时采样点靠近步段中心。长步或步数过低时增加 Hash 抖动，以减轻条带。近景建议使用自动步数，强制少量步数仍可能看到颗粒。

## 空间与合成

1. `MistFieldProvider` 分别按 X、Z 方向的纹素大小吸附中心。正交相机宽高比为 Size.x / Size.z，垂直裁剪跨度为 Size.y。地表随范围、图层、吸附中心或显式 `MarkGroundDirty()` 更新。空白区域使用体积底面。
2. Mesh 使用 `MeshVolumeShell.Create(nx, 1, nz)`。由 `MistShellHeight.compute` 从地表和状态求保守上下界，自动留出边距。双面绘制得到射线入口和出口。观察点与光照探针分别查询地表，以雾场局部水平坐标和离地高度采样。桥梁等重叠面只保留最高一层。无法生成壳体时回退 AABB。
3. AABB 从体积底面起算高度，射线与轴对齐盒求交。两条路径复用 SSC 的 [VolumeProcessor](../../../Special/HLSL/Validation~/VolumeProcessor.md)、Hash 抖动、双色光照和步进。雾缓冲 RGB 存散射光，A 存透射率。
4. `MistIntegration.hlsl` 将世界空间全局盒裁剪到场景深度。在局部区间外解析积分，在局部每步内仅积分与全局盒相交的部分。`Mist.shader` 的五个 Pass 为 MistShellBounds、MistRayMarch、MistComposite、MistDebug 和 MistGlobal。

## 全局纹理与数据契约

| 资源 / 全局量 | 格式 / 维度 | 通道与语义 | 更新时机 |
|---|---|---|---|
| `_MistGroundHeightTex` | `64² / 128² / 256² / 512²` `RFloat`（带 24-bit Depth） | `R` = 世界空间地表高度（m） | 按需捕获，条件见上文 |
| `_MistStateTex` (Ping-Pong) | `64² / 128² / 256² / 512²` `ARGBHalf` | `R` = `DensityLow` 增量、`G` = `DensityHigh` 增量、`B` = `HeightOffset`、`A` = `Turbulence` | 30 Hz 固定步进；`_DeltaPixels` 整数平移 + 按位移边缘吸收 |
| `_MistVelocityTex` (Ping-Pong) | `64² / 128² / 256² / 512²` `RGHalf` | `RG` = 局部水平扰动速度 `(vx, vz)`（m/s，不含全局风） | 30 Hz 固定步进；`_DeltaPixels` 整数平移 + 按位移边缘吸收 |
| `_MistPressureTex` (Ping-Pong) | `64² / 128² / 256² / 512²` `RHalf` | `R` = 2D 不可压缩压力场（阶段 2B Warm-Start） | 30 Hz 固定步进；同步整数平移，外圈强制 `p = 0` |
| `_MistFieldWorldToUV` | `float4` | `(minX, minZ, 1/sizeX, 1/sizeZ)` | 随 `SnappedCenter` 发布 |
| `_MistFieldDomainParams` | `float4` | `(snappedCenter.xyz, sizeX)` | 随 `SnappedCenter` 发布 |
| `_MistFieldTexelParams` | `float4` | `(resolution, 1/resolution, sizeX/resolution, 0.08)` | 随 `SnappedCenter` 发布 |
| `_MistFieldHeightParams` | `float4` | `(sizeZ, sizeZ/resolution, baseThickness, heightFade)` | 随 `PublishField` 发布 |
| `_MistFieldVerticalBounds` | `float4` | `(minY, maxY, minY, 0)` | 随 `PublishField` 发布 |
| `_MistFieldValid` | `float` | `1` = 有效，`0` = 未激活/中性回退 | 禁用或注销时立即清 0 |

---

## 验证

在已打开且开启 Local Fog 的 `MistDemo.unity` 中运行。visual 检查两种局部模式、四种开关组合、非正方形范围、回退路径和实际参数响应，输出三个机位的 PNG 并恢复临时设置。benchmark 记录完整渲染请求与单像素同步回读的耗时。

```powershell
unityctl script execute -t 180 -f "Assets/Mine/Scripts/FieldManager/Mist/Validation~/MeshShellCheck.cs" -- visual
unityctl script execute -t 180 -f "Assets/Mine/Scripts/FieldManager/Mist/Validation~/MeshShellCheck.cs" -- benchmark
```

`Validation~/UpdateFieldManagerPrefab.cs` 写入预制体，`BuildMistDemo.cs` 重建并保存场景，`MistPhase2AChecks.cs` 会重新打开场景。有未保存工作时跳过这三项。

## 参考与后续工作

[OnlyJasonCanDo 视频的 Mesh 章节](https://www.youtube.com/watch?v=iYIrg6ML2a8&t=1216s) 在 21:14 将单元雾量转为表面高度，21:49 从表面开始步进，22:18–22:32 对比两步的块状伪影和八步效果。当前阶段只有地表、状态增量与多频纹理，尚无完整流体解算。

## 阶段 2B / 2C 扩展挂点

- **阶段 2B（2D/2.5D 动态流体）**：在 `MistField.compute` 中沿用已建好的 `_StateA/B`、`_VelA/B`、`_PressureA/B` 与 `_MistGroundHeightTex`，在 `ReprojectAndFade` 后依次接入外力/脉冲注入、目标散度补偿、Warm-Start Jacobi 压力（含陡崖梯度 Neumann 障碍）、梯度投影、涡度约束与双层 Catmull-Rom 平流 + `WindField.hlsl` 耦合。
- **阶段 2C（交互输入）**：在 `MistFieldProvider.LateUpdate` 同一快照中接入正交交互输入 `FogInputRT` / `MistInputRT` 及高速扫掠胶囊缓冲。
