# SSVGI · 固定表面点验证

用 [SSVGI 场景](Demo/SSVGI.unity) 观察物体空间 GI 点如何接收屏幕漫反射信号，以及片元如何重建光照。通过 RendererSetter 的 SSVGI 配置选择 [Pipeline](Demo/SSVGI_Pipeline.asset)、[Renderer](Demo/SSVGI_Renderer.asset) 和 [Lighting](Demo/SSVGI_Lighting.lighting)。

房间、两块发光面板和四块测试面都接收 GI。相机从左至右看到平面 A、带 20 cm 狭缝的折面、波面、平面 B。两个平面尺寸相同、三角划分不同。测试面分别有 64、136、104、64 个独立 GI 点。墙和灯板复用资产，每个实例维护自己的历史。

## 查看效果

选中 VGI，在 Display 中切换视图。Sampling Camera 留空时，当前场景的 Scene View 和 Base Game 相机分别累积历史。

| Display | 观察内容 |
|---|---|
| Vertex GI | 在基础光照上叠加重建的漫反射，强度由 Intensity 控制 |
| Base Only | 关闭 SSVGI 贡献 |
| Vertex Distribution | 青色为有观测的 GI 点，橙色为缺测或过期的点。可调整 Vertex Radius |
| Screen Input | 当前帧进入 Gather 的屏幕漫反射信号 |
| Frag Output | 未乘场景强度的重建结果 |

在 **Frag Output** 下切换 **Diffuse GI → Point Kernel**。默认 Balanced 优先平滑连续光照，原 Wendland C2 保留更窄的明暗过渡。两者均可在 Vertex GI 下检查最终合成。切换核不更换点位、不重置 GI 历史。需要排除帧间变化时用下方复测脚本。

## 固定数据与运行时

- [SSVGI.asset](Demo/SSVGI.asset) 合并了 8 个带查询坐标的 Mesh、8 份 [VGIPointLayout](VGIPointLayout.cs) 和 3 个材质。位置、法线、半径与候选表固定，场景不生成点。10 个 MeshFilter 共用 4,850 个局部点，每台相机为各实例分配共 5,928 个历史槽。
- [几何上传](VGIReceiverGeometry.cs) 按 Mesh 关联点位布局。SSVGI 跳过无布局的接收器。独立的 SSGI Vertex / Hybrid Renderer 仍使用共享的原网格接口。更换 Mesh 会自动刷新，原地修改资产后调用 RefreshGeometry。
- [Gather](SSVGIGather.compute) 按相机投影、深度、切平面与法线匹配采样位置，保留离屏或遮挡点的历史。前 8 次有效观测求均值，随后指数平滑。过期点按 Hold Seconds、Stale Fade Seconds 衰减。
- [表面重绘](SSVGISurface.shader) 深度相等时执行 [片元查询](SSVGIPointQuery.hlsl)。TEXCOORD3 记录原三角形重心坐标、表偏移与单元划分数。查表后按局部距离剔除半径 0.333 m 外的点。归一化排除缺测点，保留有效黑色、预热与过期衰减。静态布局按原始尺寸使用，未验证非均匀缩放。
- 保持网格、点位、相机和光源不变，便于单独研究查询效率、插值误差与斑纹。当前目录只维护固定基准和运行时，未提供重新烘焙点位的入口。

## 片元如何平滑邻点

令 d 为从片元到探针的局部位移除以半径，q = |d|。原核 (1−q)⁴(4q+1) 在半径一半处只剩中心权重的 18.75%。不均匀点集上，归一化后最强点容易主导一片区域。即使每个点都是准确的线性渐变样本，重建误差也正比于加权中心沿梯度的偏移。

Balanced 分两步计算，正常绘制只遍历一次候选表。

1. 取反向 smoothstep 核 k = (1−q)²(1+2q)，在半径一半处保留 50% 权重。累加有效点的 k、k 乘颜色，以及二者分别乘 d 的一阶矩。
2. 计算邻点加权中心 b = Σ(k d) / Σk，令 c = b / √(|b|² + (5/42)²)。每点的等效权重为 k(1−d·c)。用一阶矩对颜色和分母一起修正，降低偏密一侧的影响。5/42 是该核在均匀圆盘上沿单轴的二阶矩，为小偏移提供修正尺度。由于 |c| < 1 且 q < 1，修正保持非负。单点独占时仍只能依赖该点。

这种局部修正不保证精确还原线性函数，也不判断点间遮挡。锐利光照边界可能变宽，不能用更大的有效点数单独评判画质。

## 离线评估点布局

在 Unity Editor 选择 **Tools → SSVGI → Evaluate Demo Surfaces**。生成后会定位到本次的 `index.html`，同目录的 `summary.csv` 汇总各网格、核、缺测比例和指标。报告可直接离线打开，选择网格、点击指标、拖动旋转两幅热图、叠加探针或导出当前条件的逐样本 CSV。命令行入口如下。

```sh
unityctl script eval -t 120 'Mine.SSVGI.Editor.SurfaceEvaluationReport.Generate()'
unityctl script execute -t 120 -f Assets/Mine/Scripts/SSVGIManager/Validation~/CheckEvaluator.cs
```

[评估器](Editor/SurfaceEvaluator.cs) 直接读布局和可读网格，不打开场景、查找光源或提交绘制。[报告入口](Editor/SurfaceEvaluationReport.cs) 默认按 Mesh 评估 Demo 资产内所有布局，每种网格只算一次。传入其他资产路径即可评估其中的 VGIPointLayout。要求一个三角形子网格、法线、与运行时一致的 TEXCOORD3 和候选表。单位按物体空间 1 单位为 1 m。位置、点数或半径变化时应同步重建查询表。此工具只读表，不生成或修补布局。

在 Editor 代码里可以单独评估一份布局，返回每个位置的 Measurement。改变观测掩码时复用同一个评估器，改变布局后重新构造。

```csharp
var evaluator = new Mine.SSVGI.Editor.SurfaceEvaluator(layout, sampleCount: 8192, rays: 256);
var missing = new bool[layout.positions.Length]; // true 表示该 ID 缺测
var samples = evaluator.Evaluate(Mine.SSVGI.SSVGIManager.PointKernel.Balanced, missing);
```

### 评估条件

- **采样位置**　按三角形累计面积等距分层，面内使用二、三进制 Halton 序列折回三角形。每个网格默认 8,192 个等权样本，独立于 GI 点位置。两核、各缺测比例使用相同位置。比较不同布局时固定查询网格、三角形顺序、物体尺度、样本数与射线数。抽样无空洞不能保证连续表面无空洞。
- **可用性**　有效点均视为预热完成，缺测点完全剔除。种子 35719 将探针 ID 洗牌，取前 0%、25%、50% 停用，各组嵌套。每档是一次固定故障模拟，不等价于相机遮挡或时间衰减。几何空洞指范围内无点，无有效点包含几何空洞。单点占比超过 75% 的分母为有观测样本数。
- **权重**　按片元公式逐个计算修正后的显式权重。中心偏移为重建点重心到样本的距离，单位 m。中心偏移、最大占比、有效点数只统计有观测位置，无定义值在 CSV 中记为 -1。其他指标包含所有位置，无观测时返回黑色并照常计误差。分开阅读均值、RMS 和 P95，不合并不同量纲的指标。
- **[合成信号](Editor/SurfaceSignals.cs)**　常数 1、包围盒归一化 XYZ 渐变（平坦轴取 0.5）、三轴平方均值、X 中线阶跃、8 个固定表面中心的高斯最大值（σ = 0.22 m），以及沿三轴和三个面对角线的正弦（周期 1.2 / 0.45 m）。正弦先取六方向绝对误差均值。SH9 用 256 条余弦加权半球射线估算自身可见性乘余弦的传输系数，取重建向量与参考向量的距离。射线只检测该网格，三角形双面遮挡，结果受积分精度影响。
- **[自检](Validation~/CheckEvaluator.cs)**　用旧版独立稠密平面测试交叉检查两核渐变和阶跃，检查重心与线性误差的恒等关系、常数和无遮挡 SH。额外模拟全缺测、单点、缩小半径、损坏候选表。后两项在内存副本上执行。

## 相机复测

```sh
unityctl script execute -t 120 -f Assets/Mine/Scripts/SSVGIManager/Validation~/SurfacePoints.cs
```

[验证脚本](Validation~/SurfacePoints.cs) 在独立预览场景中以 1080 × 720 渲染，输出带滑块的离线 HTML。输入取前八帧均值。两核的片元、合成和权重图均从头回放到第八帧，脚本逐槽比对历史。误差由线性 HDR 回读计算。输入和片元 PNG 显示增益为 3 倍，差值为 6 倍。另检查移除一项布局后是否只减少对应点数。

- 几何空洞表示半径内没有点。观测缺失表示半径内没有有效历史。候选数为片元查询表长度。
- 有效贡献点数为 (Σw)² / Σ(w²)，最大单点占比为 max(w) / Σw，w 包括修正后的几何权重和历史有效度。仅权重诊断额外遍历候选表。75% 只用于统计，不裁剪权重。
- 两平面内部用中心亮度与上下左右各 6 px 处平均亮度之差的 RMS 评估起伏。五个位置都须落在测试平面内。该指标也会响应真实细节，需结合亮度误差和阶跃测试。屏幕输入是对照信号，不能视为物理真值。
- 无噪声测试在 CPU 读取两个平面的原始候选表，以两种核重建横向 0 到 1 渐变和中线处的 0/1 阶跃。所有点均有效。渐变误差图红色偏高，蓝色偏低，另统计距边界超过一个半径的内部误差。阶跃平均绝对误差反映边界模糊与偏移。

## 相关研究

- [EA GIBS，SIGGRAPH 2021](https://advances.realtimerendering.com/s2021/SIGGRAPH%20Advances%202021%20-%20Surfel%20GI.pdf) 从 GBuffer 找覆盖薄弱的位置补点，持久化表面点并跟踪时间方差。可借鉴其覆盖反馈，当前布局仍固定在物体空间。
- [Surface Splatting，Zwicker 等](https://vcg.seas.harvard.edu/content/3-publications/20010101-surface-splatting/p371-zwicker.pdf) 讨论不规则点集的重建、有限支撑和归一化。[Irradiance Gradients，Ward 与 Heckbert](https://radsite.lbl.gov/radiance/papers/erw92/paper.html) 利用辐照度梯度改善插值。这里的 Balanced 是针对固定邻域设计的几何修正，不存辐照度梯度。
- [Adaptive Caching and Neighbor Clamping，Křivánek 等](https://diglib.eg.org/items/2219dc83-5346-4f54-a4e1-3b721e0a8995) 根据间接光变化调整记录密度，并处理小光源与多边形间隙漏光。后续分布实验可在固定预算下把覆盖不足、加权中心偏移和稳定的光照变化分开评估，避免用单帧噪声引导加密。
