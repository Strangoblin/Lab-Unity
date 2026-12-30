# VGI · SSGI 表面点漫反射

用 [SSVGI 场景](Demo/SSVGI.unity) 观察物体空间 GI 点如何接收屏幕漫反射信号，以及片元如何重建光照。打开 **Tools → Manager → Renderer Manager**，在 [SSVGI 配置](../RendererManager/SSVGI.asset) 上点击 **Apply to Active**，将 [Pipeline](Demo/SSVGI_Pipeline.asset)、[Renderer](Demo/SSVGI_Renderer.asset) 和 [Lighting](Demo/SSVGI_Lighting.lighting) 应用到当前场景。应用会切换项目 Quality，必要时保存新增的 Quality 档或管线 Renderer，不自动保存场景。**Edit…** 打开配置编辑器，其中 **Set** 仍针对配置所指场景，原先无未保存编辑时会自动保存。

房间、两块发光面板和四块测试面都接收 GI。相机从左至右看到平面 A、带 20 cm 狭缝的折面、波面、平面 B。两个平面尺寸相同、三角划分不同。测试面分别有 64、136、104、64 个独立 GI 点。墙和灯板复用资产，每个实例维护自己的历史。

## 项目布局管理

**Tools → Manager → VGI Manager** 按资产目录或打包文件列出模型、点数和 LOD。搜索框可按模型名、源路径或布局路径过滤。点模型名定位网格，点 **Asset** 或 **Bundle** 定位布局。一个文件可能包含多份布局，同名模型也可能有多个场景版本。

1. **Target** 默认使用打开窗口时的活动场景。**Active** 切回当前场景。拖入一个场景或点击 **Scan Scene** 会替换待处理列表。未打开的场景在预览环境读取，已打开的场景使用当前编辑状态。有管理器时按接收条件筛选，没有时列出符合几何和材质要求的候选。
2. 拖入 Mesh、模型、Prefab 或层级对象可追加网格，重复实例合并。**×** 和 **Clear** 只移出待处理列表。**Bake Missing** 复用 [StaticReceiverBake](Editor/StaticReceiverBake.cs) 的场景路径与自动烘焙设置，仅补齐缺失布局。修改独立布局的采样参数时用 **Edit…** 进入 Point Baker。
3. 目标场景已打开且只有一个管理器时，**Update Receivers** 收集并绑定整个场景中符合条件的接收物体，也会补烘其他缺失布局。**Unbind…** 解除目标场景里共享该布局的全部接收者，可撤销。再次更新接收者会重新绑定。场景需要自行保存。
4. **Trash…** 只处理独立布局及其查询网格。队列上的批量操作只处理与目标场景及源版本匹配的独立布局。移除前检查已加载的管理器和 Assets 内的场景、Prefab、.asset 直接引用，并列出路径供确认。先解绑并保存引用场景。打包布局允许解绑，禁止在面板中删除整个包。

## 接收物体与 GI 模式

Demo Renderer 只启用 [SSGIFeature](../../Shaders/PostProcess/SSGI/SSGIFeature.cs)。在 **Switches → Diffuse Color Output** 选择 **Vertex** 只显示接收表面的 GI，选择 **Hybrid** 在未覆盖处补充屏幕 GI。**Screen** 完全沿用屏幕路径，管理器的预览和采样设置仅对 Vertex 和 Hybrid 生效。资源为 [SSVGIGather.compute](SSVGIGather.compute) 和 [SSGIVertexDiffuse.shader](../../Shaders/PostProcess/SSGI/DiffuseGI/SSGIVertexDiffuse.shader)。

管理器的 **GI Mode** 独立控制实例缓存。Demo 的 10 个接收物体勾选了 Unity 的 Contribute GI，并复用原有 8 份布局。各实例共用网格数据，颜色分别存储。

| GI 模式 | Static 物体 | 动态接收层内的非静态物体 |
|---|---|---|
| Static | 共享静态光照，缺测时用当前相机历史 | 不参与 |
| Dynamic | 只用当前相机历史 | 只用当前相机历史 |
| Hybrid | 共享静态光照，缺测时用当前相机历史 | 只用当前相机历史，不分配静态颜色缓存 |

1. 物体静态性来自 `GameObject.isStatic`。当前 Unity 版本中只选 Contribute GI 也会被识别为静态。移动的刚性网格请取消 Static。
2. 在 `SSVGIManager` 中选择模式。用 **Dynamic Layers** 筛选允许使用 GI 点的非静态物体，静态物体不受这个掩码影响。
3. 在已保存场景中点击 **Update Receivers**，自动收集同场景 MeshFilter 和 MeshRenderer，烘焙缺失布局。新增接收物体、扩大图层范围或修改源网格后重新更新并保存场景。已绑定范围内切换模式无需重新烘焙。

[静态表面工具](Editor/StaticReceiverBake.cs) 先查找场景目录中与源网格版本匹配的布局，再查找与查询网格打包的布局。若都不存在，自动使用物体空间 Chord 间距 0.18、关闭场处理、生成三档 LOD 与渐进表，按源资产 GUID、局部 ID 和依赖哈希缓存在场景旁的 `<场景名>.SSVGI/`。原网格、材质、贴图坐标及 Read/Write 设置保持不变。更新后旧版本资产保留。运行时只读已生成的数据。接收者须为带法线、使用不透明材质的刚性网格，且只有一个三角形拓扑的子网格。暂不支持蒙皮、顶点形变和额外顶点流。静态批处理后仍以合批前的实例变换和查询网格重绘。

## Static GI 如何积累光照

**离线烘焙点布局，运行时从屏幕累积光照。** 烘焙时无需预先指定光源。共用网格的静态实例各自保存颜色，多个相机共享同一实例的结果。离屏或切换 LOD 都会保留已采集的颜色。

1. **采集**　开启 **Update Static GI** 后，[Gather](SSVGIGather.compute) 将滤波后的 SSGI 置信度乘以法线与视线夹角的余弦，降低掠射角观测的权重。权重低于 **Min Confidence**（默认 0.015）时，只更新相机历史。
2. **融合**　[静态缓存](StaticGICache.cs) 为每个点保存加权平均颜色和累计权重（共 16 字节）。缓存为空时使用当前相机历史，随后逐渐混入静态颜色。累计权重达到 **Static Weight**（默认 8）后完全采用缓存。例如每次权重为 0.5，就需要 16 次有效观测。累计权重上限为阈值的 4 倍，后续视角仍可修正颜色。
3. **冻结与重采**　关闭 **Update Static GI** 可冻结已有缓存，未收敛处仍会混入相机历史。切到 **Dynamic** 或 **Known Colors** 会暂停读写缓存。光照大幅改变时，点击 **Clear Static GI** 并确保 **Update Static GI** 已开启。

静态颜色只在管理器运行期间保留，不写入场景。移动实例或取消 Static 会使该实例的缓存失效。禁用管理器、重载场景或重新绑定接收者会清空缓存。动态物体自身只用相机历史，但它在屏幕中产生的反光和遮挡仍可能影响静态表面。

## 调整效果

| 主面板 | 作用 |
|---|---|
| Preview | 选 Composite 看合成，GI Only 看重建，Base Only 和 Screen Input 用于对照。Vertex Distribution 中紫色表示静态贡献，青色表示相机观测，橙色表示缺测或过期 |
| Intensity | 缩放表面点合成及屏幕对照预览。SSGI 的 Diffuse GI 强度统一缩放合成结果。GI Only 保持原始重建亮度 |
| Vertex Color Buffer (s) | 光照响应时间常数。修改时同步将离屏保持设为 3 倍、淡出设为 2 倍。默认 0.5 秒对应保持 1.5 秒、淡出 1 秒 |
| Vertex Spacing (px) | 目标屏幕间距，默认 32 px。间距加倍，估算点数降至四分之一，最低保留最粗档 |
| Vertex Blend Frames | 点加入、退出及查询范围过渡所需的相机渲染帧数。范围 0–120，0 立即切换 |

在 **Advanced & Debug** 中微调采样频率、最大深度误差、离屏保持与淡出、密度模式和诊断信号。相机留空时，当前场景的 Scene View 和 Base Game 相机各自累积历史。重建与离线评估统一为 Balanced。

## 表面点 LOD

在 **Advanced & Debug → LOD Mode** 选择过渡方式。各档共用一套 GI 点，切换时保留相机历史和静态颜色。

- **Stage** 按离散档位切换，过渡时混合各档结果。可用 **LOD Override** 固定档位，设回 `-1` 恢复自动选档。
- **Progressive** 逐点淡入淡出，连续调整查询半径。采集时仍更新全部点，缺少渐进表时回退 Stage。

用 **Vertex Spacing (px)** 调密度，**Vertex Blend Frames** 调过渡时长。在 **Vertex Distribution** 中观察点的增减，用 **GI Only** 检查亮度变化。关闭 **Distance LOD** 可对照完整点集。

## 固定数据与运行时

- [SSVGI.asset](Demo/SSVGI.asset) 合并了 8 个带查询坐标的 Mesh、8 份 [VGIPointLayout](VGIPointLayout.cs) 和 3 个材质。位置、法线、半径与候选表固定，场景不生成点。10 个 MeshFilter 共用 4,850 个局部点，每台相机为各实例分配共 5,928 个历史槽。每槽 24 字节，保存平均颜色、观测次数、最后观测时间和置信度。
- [几何上传](VGIReceiverGeometry.cs) 按 Mesh 关联点位布局。烘焙模式跳过缺失布局的接收器。未迁移且没有表面布局的旧场景沿用渲染顶点插值。更换 Mesh 会自动刷新，原地修改资产后调用 `RefreshGeometry()`，会同时清空静态缓存和相机历史。
- [Gather](SSVGIGather.compute) 按相机投影、深度、切平面与法线匹配采样位置，保留离屏或遮挡点的历史。前 8 次有效观测求均值，随后指数平滑。移动会重置对应实例的相机历史，动态接收者从首次有效观测起按完整亮度显示。过期点按 Offscreen Hold、Offscreen Fade 衰减。
- [表面重绘](SSVGISurface.shader) 深度相等时执行 [片元查询](SSVGIPointQuery.hlsl)。TEXCOORD3 记录原三角形重心坐标、表偏移与单元划分数。查表后按局部距离剔除当前查询半径外的点，Demo 的 LOD0 半径为 0.333 m。归一化排除缺测点，保留有效黑色、预热与过期衰减。静态布局按原始尺寸使用，未验证非均匀缩放。

## GI 点烘焙流程

日常绑定只需 **Update Receivers**。要单独调整某个网格的点密度、分布或 LOD，请打开 **Tools → Baker → SSVGI Point Baker...**。

1. 拖入 Mesh，或选中带 MeshFilter 的物体后点击 **Use Selected**。烘焙使用源网格的物体空间，不计入实例缩放，也不依赖场景光源。
2. 调整 **Base Generation** 和 **Field Processing**。在 **Distance LOD** 设置档数与间距倍率，默认生成三档并附加 **Progressive Table**。关掉渐进表后使用 Stage。
3. 点击 **Bake** 在内存生成布局，查看 GI 点数、各档点数和查询单元数。切换网格、修改烘焙参数或关闭窗口会释放未保存的结果。
4. **Use Scene Path** 根据当前已保存场景和源网格版本填写 **Asset Path**。点击 **Save** 后，在管理器执行 **Update Receivers** 并保存场景。源网格修改后，重新选择场景路径再烘焙。通过 **Browse** 另存到其他位置的布局不会被自动收集。
5. **Load** 或拖入独立的布局资产可查看结果和源网格，窗口保留当前烘焙参数。确认覆盖同一源网格的独立布局时，窗口保留布局 GUID 和查询网格引用。**Refresh Managers** 刷新已引用该布局的管理器，不会自动保存场景。

### 1. 基础生成

- **Chord**　[SurfacePointBaker.BakeChordLayout](Editor/SurfacePointBakerFields.cs) 在各平滑片连通区域上收集重心候选，执行最远点采样。`budget = 0` 时按 `spacing` 停止，`budget > 0` 时按片面积分配固定总预算，支持多平滑片。候选表按面片图可达性过滤，避免跨狭缝和跨薄层的候选点；半径仍为 `1.85 × spacing`。
- **Geodesic / Weighted / Direct**　从提交 `91af38b^` 恢复的历史生成器（`TopologySampling.cs`、`DirectSampling.cs`、`SelfTransfer.cs`），保留 Chord/图分区逐点生成、固定预算和单平滑连通片限制。Direct 的 SH9 残差计算使用与 Balanced 一致的径向权重。`spacing` 同时决定候选网格与查询半径。

### 2. 场处理

[ApplyFieldProcessing](Editor/SurfacePointBakerFields.cs) 在所有面片候选集上计算并组合先验与评估场，再在**保持总点数和每片点数不变**的前提下用加权 FPS 重新布点。

- **几何变化场**　相邻面的法线夹角除以质心距离并乘以 `spacing`，归一化后限幅到均值的 0..4 倍。
- **自遮挡变化场**　对每个面质心计算物体空间 SH9 自可见性传输，取相邻面传输向量差除以质心距离，再按同样的比例归一化与限幅。它衡量的是遮挡响应的空间变化，而不是遮挡强度本身。
- **评估器场**　调用现有 [SurfaceEvaluator](Editor/SurfaceEvaluator.cs)（默认 `Balanced`，采样数与射线数可配）取得逐样本误差、加权中心偏移、最大单点占比与有效贡献点数，汇总到源三角形并映射回候选点。评估器仍只读布局；场处理把其输出作为有界权重，而不是直接修改表。
- **加权 FPS**　权重为 `1 + geometryWeight·g + visibilityWeight·v + evaluationWeight·e`；每片点数沿用基础布局的分配。`passes` 可重复“评估 → 重采样”，默认 1。结果同时返回基础与处理后的 `Measurement[]`，便于分开检查覆盖、偏移、有效点数和短波/SH 指标。

### 3. 网格烘焙

[SurfaceBakePipeline.BakeReceiver](Editor/SurfaceBakePipeline.cs) 和 [SurfaceLODBake](Editor/SurfaceLODBake.cs) 为窗口和管理器生成同一种布局。独立的 `VGIPointLayout` 引用原网格，内含查询网格、GI 点和各档候选表。查询网格的 `TEXCOORD3` 保存重心坐标与表偏移。烘焙和保存都不会改写源网格或向源资产添加子对象。

```sh
unityctl script execute -t 180 -f Assets/Mine/Scripts/SSVGIManager/Validation~/CheckBakePipeline.cs
```

[CheckBakePipeline](Validation~/CheckBakePipeline.cs) 检查 Chord 预算与覆盖、关闭所有场时与基础布局逐点一致、Fold 场处理后无空洞且确实改变点位、以及 Left 多平滑片布局的点数与覆盖。

### 已记录的旧限制与当前处理

- **跨缝候选**：Chord 旧实现只用欧氏包围盒；新 Chord 与场处理重建候选表时使用沿网格边图的可达性路径限制，`Support` 记录可达路径和剩余半径。加权 FPS 的距离仍是片内直线距离，极端非凸表面仍可能低估绕行。
- **多平滑片固定预算**：新 Chord 已支持；Geodesic / Weighted / Direct 仍只支持单个平滑片，超出会拒绝。
- **三角划分与地标依赖**：Chord 与场处理不依赖 AB 地标；Geodesic / Weighted 保留历史分区路径，其 AB 长度受原始网格对角线方向影响，作为历史对照使用。
- **Direct 的 SH 先验收益有限**：此前实验显示其改善折面 SH9 重建，却未带来三机位整体 GI 误差下降。因此场处理中自遮挡只作为限幅辅助项，评估器指标分开阅读，不合并成单一总分，并保留 `CheckBakePipeline` 的恒等对照。
- **网格属性**　源网格须有法线和单个三角形子网格。未开启 Read/Write 时，烘焙器临时读取几何数据。查询网格只保留位置、法线与 `TEXCOORD3`，原渲染网格保留材质所需的全部属性。
- **评估器边界**：固定虚拟信号与每面汇总在低采样数下会有方差；评估器场只用于相对引导。评估器只测量布局，LOD 由烘焙工具另行生成。

## 片元如何平滑邻点

令 d 为从片元到探针的局部位移除以半径，q = |d|。不均匀点集上，归一化后最强点容易主导一片区域。即使每个点都是准确的线性渐变样本，重建误差也正比于加权中心沿梯度的偏移。

Balanced 分两步计算，正常绘制只遍历一次候选表。

1. 取反向 smoothstep 核 k = (1−q)²(1+2q)，在半径一半处保留 50% 权重。累加有效点的 k、k 乘颜色，以及二者分别乘 d 的一阶矩。
2. 计算邻点加权中心 b = Σ(k d) / Σk，令 c = b / √(|b|² + (5/42)²)。每点的等效权重为 k(1−d·c)。用一阶矩对颜色和分母一起修正，降低偏密一侧的影响。5/42 是该核在均匀圆盘上沿单轴的二阶矩，为小偏移提供修正尺度。由于 |c| < 1 且 q < 1，修正保持非负。单点独占时仍只能依赖该点。

这种局部修正不保证精确还原线性函数，也不判断点间遮挡。锐利光照边界可能变宽，不能用更大的有效点数单独评判画质。

## 离线评估点布局

[评估器](Editor/SurfaceEvaluator.cs) 只读布局与查询网格，使用合成信号衡量重建误差。窗口的 **Evaluation Field** 用这些误差调整点分布。修改点位、点数或半径后需重新烘焙查询表。

在 Editor 代码里可以单独评估一份布局，返回每个位置的 Measurement。改变观测掩码时复用同一个评估器，改变布局后重新构造。

```csharp
var evaluator = new Mine.SSVGI.Editor.SurfaceEvaluator(layout, sampleCount: 8192, rays: 256);
var missing = new bool[layout.positions.Length]; // true 表示该 ID 缺测
var samples = evaluator.Evaluate(missing);
```

评估器按表面积采样，计算覆盖、最大单点占比、有效贡献点数和加权中心偏移。用[合成信号](Editor/SurfaceSignals.cs)分别检查渐变、阶跃、不同频率的起伏和自身遮挡。比较布局时固定查询表面、尺度、样本数和射线数。缺测掩码可模拟观测缺失，无法模拟相机运动或时间衰减。

[独立自检](Validation~/CheckEvaluator.cs) 覆盖 Balanced 重建、全缺测、单点、缩小半径与损坏候选表。

```sh
unityctl script execute -t 120 -f Assets/Mine/Scripts/SSVGIManager/Validation~/CheckEvaluator.cs
```

## 相机复测

[接入检查](Validation~/CheckSSGIIntegration.cs) 覆盖三种输出及回退。[静态绑定](Validation~/CheckStaticSetup.cs) 和 [静态缓存](Validation~/CheckStaticGI.cs) 检查接收者、跨相机复用、冻结与移动失效。[LOD 检查](Validation~/CheckLodRuntime.cs) 覆盖升降档、折返、历史复用和渐进过渡。

```sh
unityctl script execute -t 180 -f Assets/Mine/Scripts/SSVGIManager/Validation~/CheckSSGIIntegration.cs
unityctl script execute -t 180 -f Assets/Mine/Scripts/SSVGIManager/Validation~/CheckStaticSetup.cs
unityctl script execute -t 180 -f Assets/Mine/Scripts/SSVGIManager/Validation~/CheckStaticGI.cs
unityctl script execute -t 180 -f Assets/Mine/Scripts/SSVGIManager/Validation~/CheckLodRuntime.cs
unityctl script execute -t 120 -f Assets/Mine/Scripts/SSVGIManager/Validation~/SurfacePoints.cs
```

[验证脚本](Validation~/SurfacePoints.cs) 在独立预览场景中以 1080 × 720 渲染，输出单核离线 HTML。输入取前八帧均值。片元、合成和权重图均从头回放到第八帧，脚本逐槽比对历史。误差由线性 HDR 回读计算。输入和片元 PNG 显示增益为 3 倍，差值为 6 倍。另检查移除一项布局后是否只减少对应点数。

- 几何空洞表示半径内没有点。观测缺失表示半径内没有有效历史。候选数为片元查询表长度。
- 有效贡献点数为 (Σw)² / Σ(w²)，最大单点占比为 max(w) / Σw，w 包括修正后的几何权重和历史有效度。仅权重诊断额外遍历候选表。75% 只用于统计，不裁剪权重。
- 两平面内部用中心亮度与上下左右各 6 px 处平均亮度之差的 RMS 评估起伏。五个位置都须落在测试平面内。该指标也会响应真实细节，需结合亮度误差和阶跃测试。屏幕输入是对照信号，不能视为物理真值。
- 无噪声测试在 CPU 读取两个平面的原始候选表，以 Balanced 重建横向 0 到 1 渐变和中线处的 0/1 阶跃。所有点均有效。渐变误差图红色偏高，蓝色偏低，另统计距边界超过一个半径的内部误差。阶跃平均绝对误差反映边界模糊与偏移。

## 相关研究

- [EA GIBS，SIGGRAPH 2021](https://advances.realtimerendering.com/s2021/SIGGRAPH%20Advances%202021%20-%20Surfel%20GI.pdf) 从 GBuffer 找覆盖薄弱的位置补点，持久化表面点并跟踪时间方差。可借鉴其覆盖反馈，当前布局仍固定在物体空间。
- [Surface Splatting，Zwicker 等](https://vcg.seas.harvard.edu/content/3-publications/20010101-surface-splatting/p371-zwicker.pdf) 讨论不规则点集的重建、有限支撑和归一化。[Irradiance Gradients，Ward 与 Heckbert](https://radsite.lbl.gov/radiance/papers/erw92/paper.html) 利用辐照度梯度改善插值。这里的 Balanced 是针对固定邻域设计的几何修正，不存辐照度梯度。
- [Adaptive Caching and Neighbor Clamping，Křivánek 等](https://diglib.eg.org/items/2219dc83-5346-4f54-a4e1-3b721e0a8995) 根据间接光变化调整记录密度，并处理小光源与多边形间隙漏光。后续分布实验可在固定预算下把覆盖不足、加权中心偏移和稳定的光照变化分开评估，避免用单帧噪声引导加密。
