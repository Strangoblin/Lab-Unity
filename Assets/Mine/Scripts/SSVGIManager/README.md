# SSVGI · 静态表面点与渲染顶点历史

## TopologyLab 网格驱动实验

打开 [TopologyLab](Demo/TopologyLab.unity)，场景使用加权版。两块 1.62 × 2 m 平面采用相反对角线，中间依次为 20 cm 狭缝折面与波面。四块测试面各用 64、136、104、64 个点。房间和灯板沿用 PointLab。切换 VGI 的 Display 查看光照与点分布，覆盖图见验证报告。

**Tools → SSVGI → Topology Inspector** 的 Sampling 可切换 Geodesic、Weighted、Direct。此窗口重新计算样例，不写入场景。横轴按截面弧长展开，仅供读图。

### Direct 逐点生成

**Tools → SSVGI → Create Direct Topology Lab** 可另建 Direct 场景与布局资产，原 TopologyLab 仍用 Weighted。运行时仍读同一格式的点位和查询表，点颜色由 SSGI 更新。Display 的 Vertex Distribution、Screen Input 和 Frag Output 可分别查看点位、输入与输出。

1. [物体空间自遮挡](Editor/SelfTransfer.cs) 只对输入网格建 BVH，在面内以面积积分估计可见性乘余弦的 9 项实球谐系数。用两组各 64 条方向射线检查一致性，差异大时改用两组各 256 条。Confidence 是数值稳定性指标，不能预测外部物体遮挡。这里只计算漫反射方向响应，未预计算多次反射。
2. [直接生成](Editor/DirectSampling.cs) 以相邻面局部留一插值的 SH9 误差估计初始权重。首点为加权面积中心投到表面的位置。每次用最近距离、初始权重、插值残差选择局部区域。最大距离超过半径的 80% 时先补最远区域。面内搜索局部峰值，再将邻域加权重心投回原三角面，退化时使用峰值。点写入后固定。
3. 每点只启动一次增量 Dijkstra。共享边上的离散位置用于跨面传播，面内走直线。传播到无法改善最近距离且已超出查询支持范围时截止。查询候选按物理路径筛选，误差按实际片元单元与 Wendland C2 更新。积分位置只供计算，GI 点不吸附到这些位置。测距、积分与极值搜索都有离散误差，结果仍可能受三角划分影响。
4. Order 展示写入顺序，Distance 展示最终最近距离，Importance 展示初始权重，Residual 展示最终 SH9 向量残差。Final Regions 按最近点着色。固定预算仅支持单个平滑连通片。每级可以按较小预算独立重烘焙查询表，过低的预算可能无法覆盖，尚未接入运行时 LOD 切换。

### Geodesic 与 Weighted 细分对照

| 图层 | 内容 |
|---|---|
| Mesh / Paths | 原始网格及 A、B、C 间的最短路径。A 青、B 橙、C 白，三条路径可重合 |
| Distance / Importance | 临时图节点到三个特征点的最小代价、局部密度系数 |
| Initial Regions / Final Regions | 最初三个区域与按点预算细分后的图分区，白点是区域代表 |
| Order / Points | 分区种子插入顺序与最终 GI 点位置 |

[烘焙器](Editor/TopologySampling.cs) 从源网格建立邻接图，用双次 Dijkstra 扫描取近似直径 AB，从整条 AB 路径多源传播选出最远的 C。这些顶点在任何 GI 点产生前确定。三条路径不保证围成简单三角形，故以最近特征点划区。原始网格边的方向会影响 AB，本例两个平面分别为 3.620 与 2.574 m。

只在编辑器内按最长边二分，直至边长不超过 7.2 cm。用多源 Dijkstra 更新距离场，逐次在未覆盖距离最大处细分。加权版以单位长度法线变化和向内弯曲程度提高路径代价，节点系数限制在 1–1.75。分区结束后才按面积与密度系数平方求中心，取该区最接近中心的图节点作为 GI 点。不存在预先给定的 GI 点集合。

普通图距离与加权版均使用未加权的局部路径筛选候选。影响半径 33.3 cm，路径搜索额外容许 12% 绕行与一个临时图步长，分区包围盒附近须存在可达节点。片元继续用空间直线距离和原有插值核。该算法近似表面距离，未生成独立 GI 三角网或运行时 LOD。固定预算入口仅支持一个平滑连通片，焊接键按位置取整，避免用于自交、重叠或非流形输入。

### 复现对照

运行下面的命令生成独立 HTML。验证时只有四块测试面消费 GI，房间继续提供光照输入。Chord 是固定预算的原版 FPS。四种方法都以独立表面位置、每位置 512 条射线检验查询表的面积加权 SH9 向量均方根误差，另核对 Direct 半预算点位和法线是否为完整序列前缀。三个机位分别重置历史，逐像素确认八帧平均 SSGI 输入相同，再比较第八帧片元输出。相机和光照不参与烘焙。跨缝计数统计指定壁面测试位置、候选点对中位于对岸且落入半径的数量，包含尚未观测的点。可见像素误差与其分开记录。Tools → SSVGI → Create Topology Lab 可另建原加权场景和资产。

```sh
unityctl script execute -t 150 -f Assets/Mine/Scripts/SSVGIManager/Validation~/SurfacePoints.cs --method Topology
```

## PointLab 静态表面实验

使用 [SSVGI_Pipeline](Demo/SSVGI_Pipeline.asset) 打开 [PointLab](Demo/PointLab.unity)。选中 **VGI**，切换 **Display**。默认 **Vertex Distribution** 显示独立 GI 点，青色有观测，橙色缺测或过期。可用 Vertex Radius 调整圆点大小。

| Display | 读图方式 |
|---|---|
| Vertex GI | 在原始场景上叠加 GI，强度为 2.35 |
| Base Only | 关闭 SSVGI 贡献，查看基础光照 |
| Vertex Distribution | 查看点位与观测状态，此时显示 Vertex Radius |
| Screen Input | 空间重建后的当前帧 DiffuseGI，直接取自 Gather 的输入纹理 |
| Frag Output | 每个片元查询表面点历史后的纯 GI，未乘场景强度 |

屏幕输入和片元输出应在固定机位比较，移动相机时历史会变化。验证脚本保留 Candidate Count（候选点）、Point Coverage（半径内）和 Observed Coverage（历史有效）。计数图的图例为红色 0、橙色 1–2、绿色 3–6、蓝色 7–12、紫色 13 以上。若加载时已有其他诊断模式，面板会保留当前值直至手动切换。

**烘焙**　Tools → SSVGI → Create Point Lab 会生成新的场景与布局资产，保留已存在的同名文件。[编辑器工具](Editor/SurfacePointBaker.cs) 按相连边与端点法线划分平滑区域，跨 UV 缝焊接，硬边隔离。在每个区域的稠密重心坐标候选集上执行最远点采样。尺寸已写进几何，默认目标间距 18 cm，影响半径为目标的 1.85 倍。该间距约束候选点到最近采样点的距离，连续表面的最大距离可能稍大。

**重建**　[布局资产](Demo/PointLab.asset) 保存局部位置、法线、半径和候选表。保留源三角形，按角拆点并用 TEXCOORD3 记录两个重心坐标、表偏移和分区数。分区包围盒与点的影响球相交时登记候选。[片元着色器](SSVGIPointQuery.hlsl) 查表、按距离剔除并以 Wendland C2 权重插值，排除缺测历史。点本身没有三角形。当前仅在原型 Renderer 上重绘，按实例各绘一次。同网格共享几何和查询表，观测与历史按实例及相机隔离。静态预计算只覆盖点位和候选关系，颜色仍由屏幕更新。

**限制**　该构建器用于单子网格、无贴图的静态测试物体，生成的位置和法线网格未复制原 UV 与切线。区域内使用空间直线距离，适用于本次的平面和凸曲面。折叠曲面、非流形网格、重新缩放及跨几何 LOD 映射未验证。Gather 沿用深度、切平面和法线筛选，没有新增物体 ID 缓冲。

**复现**　运行下列命令，在独立预览场景对比 18 cm 资产与临时重烘焙的 32 cm 布局。输出目录内的 index.html 内嵌全部图片。两次独立烘焙没有共享 LOD 序列。对比前 8 帧输入平均与第 8 帧片元结果，线性灰度误差使用半精度 HDR 目标回读。纯 GI 与差值 PNG 仅在显示时增加 3 倍增益。候选均值来自三角形上的测试网格，不能替代帧耗时。

```sh
unityctl script execute -t 150 -f Assets/Mine/Scripts/SSVGIManager/Validation~/SurfacePoints.cs --method Compare
```

## 原网格顶点回归

首选 [BlockLab](Demo/BlockLab.unity)。房间、隔板、方块和两块灯板共 11 个 MeshRenderer，全部引用同一份 [Block](Demo/Block.asset)。每面 32×32 个四边形，硬边分离，共 6,534 个实际顶点、12,288 个三角形。地板与小方块使用不同缩放，可直接观察相同拓扑在不同面积上的采样密度。两个彩色点光源配合发光面板，另有一盏带阴影的中性方向光。使用 URP Lit，灯板开启 RealtimeDirectEmission。

选中 **VGI**，把 **Display** 切到 **Vertex Distribution**。青色点有尚未过期的观测，橙色点缺测或已过期。Vertex Radius 控制像素半径。此模式压暗场景，按共享位置、实例变换和原始索引绘制圆点，剔除背面并测试深度。重合顶点和投影密集的点会覆盖彼此。切回 Vertex GI 看正常光照，默认强度 2.35，时间常数 0.28 秒。

### 单实例回归

[小屋场景](Demo/EmberfallCottage.unity) 中的 **SSVGI · Receiver history** 只绑定 **VGI · Courtyard** 的 MeshFilter。[Courtyard](Demo/Courtyard.asset) 是一件可见的静态石庭，地面、两侧石座、凹槽和曲面共用一个 MeshRenderer。其余模型提供遮挡、材质和屏幕光照输入。只有石庭接收顶点 GI。

每个导入后的渲染顶点对应每台相机的一个历史槽。小屋石庭含 1,464 个顶点、2,240 个三角形，顶点颜色通道为空。运行时不会改写 Mesh 或材质。四顶点平面只能表达四个位置的观测，增加反光细节需要在制作时调整布线。见 [Blender 制作工具设计](BlenderExport.md)。

## 在 Unity 中查看

1. 使用 [SSVGI_Pipeline](Demo/SSVGI_Pipeline.asset) 和 [SSVGI_Renderer](Demo/SSVGI_Renderer.asset) 打开 BlockLab 或小屋。Sampling Camera 留空时，同场景 Base Game 相机与当前场景的 Scene View 各自累积。
2. 小屋默认 VertexGI、DiffuseGI、每帧更新、强度 2.65、时间常数 0.5 秒。验证脚本可继续使用 ScreenCurrent、ScreenTemporal、Samples、Age 和 KnownColors。仅已启用测试输入时显示 Input，便于切回 DiffuseGI。
3. 更换接收面时，只需编辑 Receivers 数组或替换 sharedMesh。要求同场景、可读、具备法线、单个三角形子网格、baseVertex 为 0、可见的不透明 MeshRenderer。关闭静态合批，避免顶点变形、附加顶点流和改写索引的批处理。同网格同层的实例放在相邻位置，每组最多 250 个。重复引用同一 MeshFilter 只登记一次。当前不联动 LODGroup。
4. 移动、旋转或缩放时只清空变化实例的历史。排序、增删、启停、换层、网格替换及顶点或索引数量改变会重新分配几何和全部历史。原地改写相同数量的位置、法线或索引后调用 `RefreshGeometry()`。隐藏或解绑接收器释放历史。相机离屏或普通遮挡只暂停相应顶点写入。

## 原网格顶点的每帧数据流

- [VGIReceiverGeometry](VGIReceiverGeometry.cs) 每份网格只上传一次局部位置和法线，每顶点 32 B。每个实例上传世界变换及法线逆转置矩阵，共 128 B。[SSVGIManager](SSVGIManager.cs) 为每台参与相机按所有有效实例的顶点总数分配历史，每槽 32 B，记录线性 HDR 均值、次数、首次及末次帧、时刻和置信度。
- [Gather](SSVGIGather.compute) 在屏幕时域处理前读取 DiffuseGI 的空间重建结果。每批次横向派发顶点、纵向派发实例，一个线程处理一个实例顶点，先检查朝向和投影。边界处在 2×2 屏幕像素内取最近一个深度、切平面和法线匹配的样本。中心像素被明显更近的物体遮挡时直接跳过。有效黑色计入均值。前八次取算术均值，之后按更新间隔指数平滑。
- [SSGIVertexPass](SSGIVertexPass.cs) 在追踪之后以原网格、原变换、深度相等且不写深度的方式重绘。[共享顶点函数](SSVGIVertexHistory.hlsl) 按 `批次起点 + 实例编号 × 网格顶点数 + SV_VertexID` 读取历史。多实例重绘使用 DrawMeshInstanced，单实例或设备不支持时逐个绘制。硬件插值 `(RGB × w, w)`，片元按权重归一化，零权重输出零。权重由预热和年龄决定，默认保留 1.5 秒后用 1 秒淡出。相同位置的硬边和 UV 拆点各自有槽位。
- [正式 SSGI](../../Shaders/PostProcess/SSGI/SSGI.md) 的 Vertex 使用加权顶点贡献，Hybrid 按有效权重混合 Screen 和 Vertex。纯 Screen 不需要接收器。两个入口共用采集和插值。实验场景的预览 Renderer 与正式 SSGI Renderer 分开使用。

## 复现

Unity 6000.7.1f1、URP 17.7、Metal，编辑模式从仓库根执行。脚本在预览场景运行，结束后还原管线。只有验证脚本会临时构造对照网格并读回数据。

```sh
unityctl script execute -t 150 -f Assets/Mine/Scripts/SSVGIManager/Validation~/MeshVertexGI.cs --method Blocks
unityctl script execute -t 120 -f Assets/Mine/Scripts/SSVGIManager/Validation~/SSGIUpdateRate.cs --method Blocks
```

默认以上命令测试方块。去掉 `--method Blocks` 测试小屋。方块对照包含顶点 GI、顶点分布、屏幕时域、冷暖互换、关闭彩灯和已知颜色。仅间接光显示放大 2 倍，分布图保留底图。正式合成回退测试只在预览副本临时移出地板，场景仍保持全量接收。

第一项输出 `tmp/sessions/<日期>-meshgi-<编号>/output/index.html`。该文件内嵌全部图片及数值，可单独打开或转发。小屋默认显示完整画面，勾选“仅看间接光”可查看放大 6 倍的间接光。下拉框的“场景默认效果”对应 `courtyard.png`，取默认参数第 48 帧。

验收时将 `index.html` 单独放入空目录，确认左右图都可见，再检查网格选项、间接光、交换、分隔线和验证数值。`Validation~/MeshVertexGI.html` 是生成模板，仅分享生成后的文件。

### 小屋密度对照

密度对照采用 960×640、强度 1、固定 60 Hz、屏幕历史系数 0.85 和匹配的顶点时间常数 0.1026 秒。第 12 帧对照 ScreenCurrent 第 13–44 帧均值，后八次帧差测静止波动。参照图本身也有屏幕空间误差。

| 目标网格间距 | 已观测 / 全部槽位 | 接收面 RGB RMSE | 平地 | 凹槽区域 | 亮度帧差 RMS |
|---|---:|---:|---:|---:|---:|
| 0.15 m | 1,903 / 3,296 | 0.007096 | 0.006504 | 0.011013 | 0.001691 |
| 0.30 m | 818 / 1,464 | 0.007985 | 0.006554 | 0.013042 | 0.001604 |
| 0.50 m | 483 / 904 | 0.008528 | 0.007599 | 0.012997 | 0.001496 |
| 屏幕时域 | — | 0.006062 | 0.006024 | 0.007992 | 0.001869 |

默认采用 0.30 m，平地误差接近 0.15 m，槽位减少约 56%。曲面轮廓保留固定分段，局部间距随拓扑变化。凹槽误差高于平地，仍可见暗部偏亮。全部槽位包含背面和被遮挡的顶点，观测占比不能直接解释为画面覆盖率。第二项用正式 SSGI 的临时副本检查三种输出与四档更新策略、跳帧历史、Motion 输入及 Hybrid 回退。未测独立构建和 GPU 耗时。
