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
| Camera | 地表和障碍由材质的高度 Pass 指定。Resolution 为每轴 64、128、256 或 512 个纹素。范围直接沿用 Volume |
| Volume | Mode 选择 Mesh 或 AABB。Anchor 指向体积中心，留空时取自身位置。Size 是沿世界 X、Y、Z 的完整尺寸，单位为米。Base Thickness 设置 Mesh 离地基础厚度或 AABB 完整高度，单位为米。Size.y 保留为捕获与裁剪跨度 |
| Mesh | Mesh Segments 控制水平长边格数，上限为 Resolution，短边按比例取整。密度剖面与纹理共同决定可见雾顶，Volume 的上下界负责裁剪 |
| Local Fog · Marching | Quality 选择渲染分辨率和步数预算。Step Count 为 0 时自动，正整数指定步数，保留低透射率早停 |
| Local Fog · Texture | Texture Taps 限制单次密度采样为 1–5 层。Density Texture 读取循环纹理的 R 通道，留空时使用白色。Scale 为每 256 米的重复次数，Speed 为米/秒，Rotation 为水平角度，Threshold 在高度衰减和状态增量之后截去低密度，也参与 Mesh 雾顶起伏。三个细节参数见下表 |
| Local Fog · Planar Flow | 默认关闭。Flow Map 留空时由 Density Texture 驱动。Strength 控制纹理驱动的目标速度（米/秒），默认 1。Mesh 的 Weight 叠加下坡速度，默认 0。Obstacle 控制局部雾遮挡和流场阻挡，范围 0–1，默认 1。Interaction 控制运动拖拽与排挤强度，范围 0–5，默认 0 |
| Local Fog · Shape | Edge Fade 以水平半尺寸为单位。Height Fade 控制垂直衰减 |
| Local Fog · Scattering | Base Color A/B 对应受光与遮光色。Phase G 控制 HG 方向性，Secondary Scattering 控制各向同性二次散射，Ambient Intensity 控制环境光。Light Distance 是朝主光方向的探针距离，单位为米 |
| Global Fog | Center 和 Size 定义固定世界空间盒，独立于局部 Anchor。只有 Color、Softness 和 Height Fade 三个外观参数，无纹理 |
| Debug | View 可查看地表高度、障碍阻挡率、状态、速度、旋度、雾缓冲、范围和步数。Step Count 展示分配的预算，不计提前退出 |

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

- Texture Taps 为 1 时只采基础层，三个细节参数均不影响画面。Speed 为 0 时各层停止滚动，已开启的流场仍可使纹理变形。
- Mesh 和 AABB 使用相机到采样点的距离选取细节。Scale 为 6.4 时，16 米内可用全部五层，之后每增加一倍距离渐隐一层，远处保留两层，实际层数始终受 Texture Taps 限制。光照探针沿用观察点的细节层数。
- 步长相对层高和纹理周期较小时采样点靠近步段中心。长步或步数过低时增加 Hash 抖动，以减轻条带。近景建议使用自动步数，强制少量步数仍可能看到颗粒。

## 平面流场实验

1. 开启 **Local Fog → Planar Flow**，保留有明暗变化的 Density Texture。先将 Speed 设为 0、Strength 设为 1，观察原地卷动，再恢复 Speed 看整体漂移。Strength 归零后扰动逐渐衰减，关闭开关则立即清除形变。
2. Flow Map 留空时对密度图 R 通道错相采样、滤波，再将梯度旋转 90° 生成水平驱动力。也可以指定关闭 sRGB 的线性 RG 纹理，R 和 G 分别对应 X 和 Z，0.5 为零，0 和 1 分别表示负向和正向。两种输入都沿用基础层的 Scale 和滚动相位。仅灰度驱动额外沿垂直于 Rotation 的方向以 0.35 × Strength 米/秒移动采样位置，让静止底纹也能持续卷动。
3. Mesh 模式下，压力投影前的目标速度为 `纹理向量 × Strength − 地表高度梯度 × Weight`。Weight 为 0–5，单位为每单位坡度的米/秒。直接使用地表捕获的世界高度，按 X、Z 单元宽度分别求差分。平地与缺失地表的边界不产生下坡驱动。将 Speed 和 Strength 设为 0，再从 0 调到 3–5 可单看坡度。压力投影会削弱下坡分量，稳态速度也会让带阻尼的位移趋于固定。为保留持续运动，Mesh 在有坡度且 Weight 大于 0 时还沿相同梯度平移纹理。两组采样相差半个周期并交叉淡化，视线和光照一起更新。每组周期 4 秒，静止底纹下合成结果约每 2 秒重复。此路径多读两个高度并增加一组密度采样，不累计谷底雾量。
4. **Debug → View → Vorticity** 在有场景深度的表面显示旋度。点击 **Pulse at Anchor** 沿 +X 给中心一次脉冲，橙蓝分别标出正负旋度。切回 Off 看实际雾层。代码可用 `PushFlow(positionXZ, impulse, radius)`，位置与半径用米，速度增量用米/秒。每个固定步只消费最近一次脉冲。

`MistFieldProvider.Flow.cs` 在 30 Hz 快照中执行速度平流、施力、散度计算、15 次加权 Jacobi 压力迭代、投影、位移平流与单层雾量输运。`FluidProcessor.hlsl` 提供公共计算。基础速度参与通量和回溯，位移只累积局部扰动并补偿被挡住的基础运动。高低两组纹理位移共用一个 XZ 速度场，高处细节位移的局部速度乘 1.3。观察射线和光照探针分别在雾顶起伏计算前按几何高度混合位移，采样偏移软限制在 3 米以内。Mesh 使用离地高度，AABB 使用盒内高度。Global Fog 保持独立。

## 物体互动

1. 打开 **Local Fog → Planar Flow**，将 **Interaction** 调到 1。观察纯互动时可将 Speed、Strength、Weight 暂设为 0。Interaction 归零会停止互动捕获、释放相关 RT 并重置雾量到当前底纹，保留流场速度、位移和其他驱动。
2. 现有 InteractionManager 场景在管理器上添加 [MistInteractionProcessor](../../InteractionManager/Mist/MistInteractionProcessor.cs)，将闭合网格的 MeshRenderer 放进 Interactors 数组。交互局限在管理器的 Area Size 和 Mist 域重叠部分。管理器存在但未启用该处理器时不产生输入。无需改物体材质或水面、草地的参照深度。
3. 无管理器的 MistDemo 可直接拖动 Anchor 上的 MeshRenderer。当前地形可在世界坐标约 `(-18, 4.1, -2)` 附近沿 X 移动球体。Mesh 只对与地表至 Base Thickness 之间有重叠的部分做出响应，AABB 取实际盒底和盒高。**Debug → View → Interaction** 中绿色为占用，橙色为排出，蓝色为吸入。切换 Vorticity 可查看尾流涡对。
4. 本阶段处理闭合、绕序一致的静态网格及 ToonMotion 形变。未覆盖 SkinnedMeshRenderer 骨骼蒙皮、透明裁剪或任意自定义顶点动画。多物体在同一列的覆盖量相加后饱和，重叠体积按近似值处理。物体首次注册、列表变更时重设姿态历史，避免凭空出现速度。互动对象从静态高度捕获中排除，动态开口由当前步和上一步的网格覆盖率估计。

`MistFieldProvider` 在 MotionController 之后按 30 Hz 采样当步及上步的物体矩阵和 Toon 形变参数。两次姿态投影到同一世界 XZ 网格，以相同雾底和有效厚度裁切正反面高度，相减得到浸没比例。补步时在剩余步数内插值。以 4 × 4 子格采样（512² 档为 2 × 2）解析到 `InteractionRT`，RG 为世界 XZ 速度（m/s，限制到 20 m/s），B 为占用率，A 为占用率变化率（s⁻¹）。在交错面上按占用率加权拖拽，由 B、A 和步长还原前后可用体积，体积变化与外部源汇共同决定目标散度。共享的交互穿透图与屏幕运动矢量保持各自原有语义。

### 排雾与回填

- 开启 Planar Flow 即输运整个局部雾场。每格只有一个雾量，**Debug → View → Mist State** 用灰度显示，越亮代表雾越多。Global Fog 仍独立积分。双层雾量和层间流动留待后续评估。
- Interaction 为 1 时按实测占用排挤空气。前后两次可用比例分别为 `f = 1 − saturate(Interaction × 占用率)`。静态开口乘以 f 估计可用体积，重叠为近似值。压力和输运共用格面开口，取两格各自前后较大可用体积的较小值。这样正在闭合的格子还能向外排气，静止的实心列会封闭。物体速度只参与格面拖拽，停止后的运动由投影速度决定。
- 每次投影后，`ComputeDensityFlux` 将四面出流量限制在旧可用体积内。背景风只按开口加一次。邻格从同一份出流量和上游浓度取得雾量。`AdvectDensity` 用剩余和流入的空气体积加权混合，按实际空气量归一化，避免压力残差在均匀雾中生成亮纹。正源补入干净空气，负源带走混合空气。物体离开时按新增空隙比例交换干净空气，静止时没有这一项。
- 浓度按每秒 1 的指数速率回到背景。背景用公共采样器在形变后的底部坐标取前一至两档纹理。R 为浓度乘当前可用比例，G 只存同格背景。观察与光照都按两者差异修正多频纹理，清空时同步压低细节。无独立堆积速度、额外增亮或按层回填。
- 一阶迎风格式会抹平细小纹理，每步最多移动一格。有限压力迭代、按实际空气量归一化、覆盖估算、清洁空气交换、边缘和背景回填都会影响总雾量。此实现不保证严格质量守恒。静止均匀雾中没有向上堆高的机制。

## 目标散度与净流量

- 通过 `provider.SetTargetDivergence(rates, centerXZ, sizeXZ)` 绑定调用方持有的线性、有符号二维纹理（建议 RFloat）。按固定步持续读取 R，单位 s⁻¹，正值向外排，负值向内吸。世界 XZ 中心和完整宽深用米表示，在 Mist 单元中心双线性采样，域外和压力边界为零。纹理不会跟随雾的滚动。按 30 Hz 每步至多排入或排出一列，输入限于 ±30 s⁻¹。
- 调用 `SetTargetDivergence(null)` 解除绑定。关闭流场、重建模拟资源后需要重新绑定。输入方负责释放纹理。一次性事件应先按有效持续时间换算为速率，并在后续步解除或清零，避免重复注入。
- 压力方程右端为 `div(面通量) − 通行率 × 外部源汇 + (新可用体积 − 旧可用体积) / 步长`，体积以完整单格为单位。对于与外圈相连的区域，持续输入可通过外圈交换净流量。每个单元的二维流量为速率乘以实际网格面积（m²/s）。每步固定迭代 15 次，局部响应快于远处边界，瞬时流量可能与目标不同。正源只对实际排出的净流量补入干净空气。
- 有互动图，或有外部散度图且 Obstacle 为 1 时，才分配每格 16 字节的临时缓冲并增加四次 GPU 调度。通过开放的相邻面合并连通区域，标记通往外圈的格子，对每个封闭区域单独减去压力方程右端的均值。实心格不参与。以上条件均不满足时释放缓冲。

## 单层障碍

仅在 **Local Fog → Planar Flow** 开启且 **Obstacle** 大于 0 时计算障碍。关闭 Planar Flow 或将 Obstacle 归零都会释放障碍图，跳过障碍捕获、流场阻挡和局部雾裁剪。单独归零会保留流场历史，坡度和纹理驱动照常运行。重新启用时补采一次，调整非零强度无需重拍。

一次正交剔除后，两个 RendererList 按材质 Pass 的 `LightMode` 选择子网格。各自写独立深度，再解码为世界 Y。相机覆盖所有 GameObject Layer。普通 Lit 的 `DepthOnly`、前向或 GBuffer Pass 不会自动进入高度图。

| 材质能力 | MistDemo 实例 | 用途 |
|---|---|---|
| `GroundHeight` | [GroundLit](Demo/GroundLit.shader) 用于地形 | 地表高度、贴地雾底和坡度 |
| `ObstacleHeight` | [ObstacleLit](Demo/ObstacleLit.shader) 用于桥、桥墩、岩壁、石柱和谷底平台 | 静态阻挡顶高，保留其下方的地表高度 |
| 无高度 Pass | 跟踪球，普通 URP/Lit | 跳过静态高度捕获。注册到互动列表或指定为 Anchor 后可参与动态互动 |

- 两个示例 Shader 通过 `UsePass` 复用 URP Lit 的常规绘制，通过 `LitInput.hlsl` 和 `DepthOnlyPass.hlsl` 复用深度计算。接入其他 Shader 时按所需角色声明 `Tags { "LightMode" = "GroundHeight" }` 或 `ObstacleHeight`，深度写入开启，颜色写入关闭。保持实际顶点形变、裁剪和剔除规则。静态地表和障碍通常只选其一。
- 已登记的动态物体在静态捕获期间排除，互动仍由前后姿态显式绘制。关闭互动后，普通 Lit 跟踪球也不会成为静态障碍。更换静态材质或切换 Pass 后调用 `MarkGroundDirty()` 刷新缓存。
- 流场阻挡率为 `Obstacle × saturate((障碍顶高 − 雾底高度) / 有效厚度)`。Mesh 的雾底取捕获地面，有效厚度为 Base Thickness。AABB 的有效厚度为 `min(Base Thickness, Size.y)`，雾底为 Anchor.y 减去有效厚度的一半。障碍顶面以下的局部雾密度乘以 `1 − Obstacle`，障碍达到有效厚度时作用于整列。桥下也按实心处理。Global Fog 不参与。
- 开启 Planar Flow 时，以相邻两列较小的可通行比例确定共享面的通量。封闭面使用零法向压力梯度，投影后法向速度为零，实心列清除位移。雾量和两组纹理位移共用一个水平速度场。
- **Debug → View → Obstacle** 用橙色显示阻挡率。改变厚度直接复用原始高度图。静止域内移动或增删物体后调用 `MarkGroundDirty()` 刷新两张图。

## 空间与合成

1. `MistFieldProvider` 分别按 X、Z 方向的纹素大小吸附中心。正交相机宽高比为 Size.x / Size.z，垂直裁剪跨度为 Size.y。地表随范围、吸附中心或显式 `MarkGroundDirty()` 更新。空白区域使用体积底面。
2. Mesh 使用 `MeshVolumeShell.Create(nx, 1, nz)`。由 `MistShellHeight.compute` 从地表和状态求保守上下界，自动留出边距。双面绘制得到射线入口和出口。观察点与光照探针分别查询地表，以雾场局部水平坐标和离地高度采样。桥梁等重叠面只保留最高一层。无法生成壳体时回退 AABB。
3. AABB 从以锚点为中心的雾盒底面起算高度，射线与轴对齐盒求交。两条路径复用 SSC 的 [VolumeProcessor](../../../Special/HLSL/Validation~/VolumeProcessor.md)、Hash 抖动、双色光照和步进。雾缓冲 RGB 存散射光，A 存透射率。
4. `MistIntegration.hlsl` 将世界空间全局盒裁剪到场景深度。在局部区间外解析积分，在局部每步内仅积分与全局盒相交的部分。`Mist.shader` 的五个 Pass 为 MistShellBounds、MistRayMarch、MistComposite、MistDebug 和 MistGlobal。

## 全局纹理与数据契约

| 资源 / 全局量 | 格式 / 维度 | 通道与语义 | 更新时机 |
|---|---|---|---|
| `_MistGroundHeightTex` | `64² / 128² / 256² / 512²` `RFloat`（带 24-bit Depth） | `R` = 世界空间地表高度（m） | 按需捕获，条件见上文 |
| `_MistObstacleHeightTex` | 同域 `RFloat` | `R` = 障碍顶面世界 Y（m），空白取捕获底面 | 仅在 Planar Flow 开启且 Obstacle 大于 0 时与地表共用一次剔除 |
| 临时输运数据 | 同域 `RGHalf` 与 `ARGBHalf` | 上游浓度与背景值、向西南东北四面的空气出流体积 | 每步复用投影和位移交换后的旧缓冲 |
| `_MistStateTex` (Ping-Pong) | `64² / 128² / 256² / 512²` `ARGBHalf` | R 为单层雾量，G 为底纹参考值（0 表示未初始化，负值表示纯黑），B 为高度偏移，A 为扰动 | 30 Hz 固定步进，整数平移时边缘回到参考值 |
| `_MistVelocityTex` (Ping-Pong) | `64² / 128² / 256² / 512²` `RGHalf` | `RG` = 单元东面和北面的局部扰动速度 `(vx, vz)`（m/s，不含全局风） | 30 Hz 固定步进；`_DeltaPixels` 整数平移 + 按位移边缘吸收 |
| `_MistPressureTex` (Ping-Pong) | `64² / 128² / 256² / 512²` `RFloat` | `R` = 投影压力冲量，沿用上一步作为迭代初值 | 30 Hz 固定步进；同步整数平移，外圈强制 `p = 0` |
| `_MistDisplacement`（材质绑定，双缓冲） | 同域 `ARGBHalf` | RG 和 BA 分别存下层与上层 XZ 位移（米） | 仅开启流场时分配，另用一张 `ARGBHalf` 存压力方程右端、东面和北面通行率、当前列通行率 |
| `_MistFieldWorldToUV` | `float4` | `(minX, minZ, 1/sizeX, 1/sizeZ)` | 随 `SnappedCenter` 发布 |
| `_MistFieldDomainParams` | `float4` | `(snappedCenter.xyz, sizeX)` | 随 `SnappedCenter` 发布 |
| `_MistFieldTexelParams` | `float4` | `(resolution, 1/resolution, sizeX/resolution, 0.08)` | 随 `SnappedCenter` 发布 |
| `_MistFieldHeightParams` | `float4` | `(sizeZ, sizeZ/resolution, baseThickness, heightFade)` | 随 `PublishField` 发布 |
| `_MistFieldVerticalBounds` | `float4` | `(minY, maxY, minY, 0)` | 随 `PublishField` 发布 |
| `_MistFieldValid` | `float` | `1` = 有效，`0` = 未激活/中性回退 | 禁用或注销时立即清 0 |

---

## 验证

在已打开且开启 Local Fog 的 `MistDemo.unity` 中运行。`MistPhase2AChecks.cs -- heights` 在编辑模式下验证地形方向、桥面与桥下地表分离、普通 Lit 排除、同一物体交换材质和图层、关闭障碍后的地表捕获。visual 检查两种局部模式、四种开关组合、非正方形范围、回退路径和实际参数响应，输出三个机位的 PNG 并恢复临时设置。benchmark 记录完整渲染请求与单像素同步回读的耗时。PlanarFlowCheck 需要在编辑模式下关闭 Planar Flow，保留密度图。它先在实际地形与主相机机位上检查两种模式的 Obstacle 归零释放、半强度与重新捕获、封闭面、侧向流动及 Strength 0、1、5 的半秒响应、持续变化和归零衰减，再临时用等高平面覆盖地表 RT，检验低障碍与完整遮挡、双层位移、平移、压力投影、旋度、衰减与关闭后的画面，结束时恢复地表和设置。

`InteractionCheck.cs` 在无现有 InteractionManager 的 MistDemo 编辑模式下，临时注册管理器与测试物体，验证移动、垂直出入、补步、旋转、Toon 形变、域平移、双物体、外部源叠加、障碍排除、实心墙阻断、纯色雾尾迹、正反向推雾、停止后的惯性与消退、回填和关闭恢复。使用 128²、64 × 64 米，临时设定 1 米厚度和固定锚点。对黑色背景中的标记雾团检查正反向重心、横向分流、0.01 至 30 m/s 的转出比例及零步平移。脚本输出相同路径的开关对照和调试图。

`DivergenceCheck.cs` 在 MistDemo 的 128²、64 × 64 米局部域内检查源、汇、成对输入、矩形映射、两个封闭区域、单格压力和半强度障碍。测试重置临时流场历史，恢复原设置，输出数值与 XZ 面速度快照。

```powershell
unityctl script execute -t 120 -f "Assets/Mine/Scripts/FieldManager/Mist/Validation~/MistPhase2AChecks.cs" -- heights
unityctl script execute -t 120 -f "Assets/Mine/Scripts/FieldManager/Mist/Validation~/InteractionCheck.cs"
unityctl script execute -t 120 -f "Assets/Mine/Scripts/FieldManager/Mist/Validation~/DivergenceCheck.cs"
unityctl script execute -t 120 -f "Assets/Mine/Scripts/FieldManager/Mist/Validation~/PlanarFlowCheck.cs"
unityctl script execute -t 180 -f "Assets/Mine/Scripts/FieldManager/Mist/Validation~/MeshShellCheck.cs" -- visual
unityctl script execute -t 180 -f "Assets/Mine/Scripts/FieldManager/Mist/Validation~/MeshShellCheck.cs" -- benchmark
```

`Validation~/UpdateFieldManagerPrefab.cs` 写入预制体，`BuildMistDemo.cs` 重建并保存场景，`MistPhase2AChecks.cs` 不带参数时会重新打开场景。有未保存工作时跳过这三项。

## 参考与后续工作

[OnlyJasonCanDo 视频的 Mesh 章节](https://www.youtube.com/watch?v=iYIrg6ML2a8&t=1216s) 在 21:14 将单元雾量转为表面高度，21:49 从表面开始步进，22:18–22:32 对比两步的块状伪影和八步效果。

目前采用单层高度与水平速度，尚未实现竖直速度、桥下净空、动态硬障碍和密度守恒输运。
