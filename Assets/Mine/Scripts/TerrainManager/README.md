# TerrainManager 地形核心

地形统一管理数据层与渲染层，向上输出两种产物：给草系统的 `GrassTerrainSource`（`GrassManager/Runtime/TerrainGrassSource.cs`）和后续的交互参考层。当前只实现单块默认网格，不包含分块、LOD 与旧的内容生成系统。

| 目录 | 职责 |
|---|---|
| `Data/` | 数据层：`TerrainGrid`（顶点高度 + 逐格地表层）、`TerrainSample`、`TerrainSettings`、`TerrainSnapshot`、`TerrainSurfaceLayer` |
| `TerrainGenerator/` | 工厂将 Flat / Noise 交给 CPU 提供者，将 Desert / SnowMountain 交给 Compute 生成器 |
| `Demo/` | [LandformLab](Demo/LandformLab.unity) 沙脊与雪山实验，包含独立预览材质 |
| `TerrainRenderer/` | 渲染层：`TerrainMeshBuilder`、`TerrainColorMapBuilder`、`TerrainSurfaceRenderer`、`TerrainSurfaceInstance` 与 `TerrainSurface/` Shader |
| `Editor/` | `TerrainManagerInspector`：数据参数、生成/释放按钮与当前快照状态 |
| `Validation~/` | 不参与编译；`TerrainCoreChecks` 覆盖数据、采样、网格与渲染资源，`TerrainVisualSmoke` 用于 Play Mode 截图 |

## 数据契约

- 高度存在**顶点**，尺寸 `(WidthCells+1) × (HeightCells+1)`；地表层存在**格**。
- 每格沿 `(0,0) → (1,1)` 对角线切两个三角形：`u >= v` 用 `(00,11,10)`，否则 `(00,01,11)`。
- `TerrainGrid.TrySample(worldX, worldZ, out TerrainSample)` 与 `TerrainMeshBuilder` 共用同一剖分，返回世界位置、三角面法线、地表层与局部高度；剖分不一致会让草与交互落在错误的面上。
- `TerrainSnapshot.Version` 每次成功生成递增，消费者以版本变化作为重建信号。

## 渲染契约

- 单块 Mesh，UV 覆盖整图；颜色图尺寸等于格数，按 `TerrainSurfacePalette` 烘焙地表层颜色。
- 颜色图通过 `TerrainManager.SurfaceColorMap` 对外暴露；草系统经 `GrassTerrainSource.TryGetGroundColor` 复用这张图作为 basecolor，与地形网格共用同一套世界 XZ → UV 映射。
- 材质始终创建实例，不修改传入的 `_surfaceMaterial`；Mesh / Material / Texture 均由渲染层释放。
- `TerrainSurface.shader` 有 `Forward` / `DepthOnly` / `DepthNormals` 三个 Pass：本项目 `PC_Renderer` 的 Copy Depth 是 ForcePrepass，`_CameraDepthTexture` 只由 prepass 产生，缺 `DepthOnly` 的地表不会出现在深度与法线缓冲里，SSGI / AO 之类会把它当成空面。`DepthNormals` 用 `TerrainMeshBuilder` 写入的平滑顶点法线，`_GBUFFER_NORMALS_OCT` 分支与 URP 一致。
- 生成物挂 `HideFlags.DontSave` 并带 `TerrainSurfaceInstance` 标记，域重载后 `TerrainManager` 靠标记回收残留；生成流程是「先建后换」，新地表成功才释放旧的。
- `TerrainManager` 为 `[ExecuteAlways]`，编辑模式下同样生成与释放。

## 地貌实验

打开 `Demo/LandformLab.unity`，选中 Desert 或 SnowMountain。修改参数后点 **Generate**。用 **Combined / Geometry / Landform** 在合成、灰模和单通道数据之间切换。切换仅影响实例预览，重新生成会重置。场景以 X=1000 为中心，避开 PC Renderer 的局部云层。位置由 Settings.Origin 决定，地形形状使用块内米制坐标。

| 实例 | 网格 | 地貌图 | 主要参数 |
|---|---|---|---|
| Desert | 384×224 格，1m 格距 | 769×449，沙浪相对高度，0.5 为中性 | Ridge Spacing 调沙脊间距，Ripple Spacing 调沙浪波长 |
| SnowMountain | 320×160 格，2m 格距 | 641×321，覆雪率 0 到 1 | Ridge Spacing 调分形尺度，Erosion 调伪侵蚀，Snow Line 调相对雪线 |

- `Landform.compute` 沿用 Wave 的按需调度和项目 MathProcessor 的整数 Hash。沙脊使用非对称剖面，雪山使用三峰包络、反馈式脊线分形及逐层更新坡向的冲沟。两块边界高度均衰减至零，属于有限场景布局，不支持任意拼块。
- 首次 dispatch 写单通道地貌图，并在与顶点重合的采样点写出高度和覆盖值。图宽高各为格数乘 Texels Per Cell 再加一。采样 UV 需要按半纹素校正。Metal 上优先 R8_UNorm，缺少写入支持时用 R16_SFloat。
- `WriteGeometry` 直接写 Mesh 的 32 字节顶点流，沿用 TerrainMeshBuilder 的三角剖分和网格法线。无常驻几何高度图，不在顶点着色器中重算。为保留同步 Generate / TrySample 的契约，生成时用一次 GetData 回读顶点样本，可能阻塞 CPU。本实验不做连续流式生成。
- 访问 `TerrainManager.LandformMap` 或材质 `_Landform` 读取单通道数据，在 Rebuilt 之后重新取引用。SurfaceColorMap 仍服务于原有草系统。预览仅使用网格照明和遮罩，无细节法线、视差或 MicroTex。

在实验场景执行 `unityctl script execute -f Assets/Mine/Scripts/TerrainManager/Validation~/LandformChecks.cs`。检查会临时改变沙浪间距和雪线并恢复重建，核对 GPU 顶点、UV、地貌响应、确定性及接缝。原 CPU 回归使用同目录的 `TerrainCoreChecks.cs`。

## 扩展点

- 新 CPU 数据来源实现 `ITerrainProvider` 写入 `TerrainGrid`，并在 `TerrainProviderFactory.Create` 注册。包含 GPU 资源的路径通过 `TerrainProviderFactory.Generate` 交给渲染层持有和释放。
- 分块 / LOD / 深度代理：从 `TerrainMeshBuilder` 与 `TerrainSurfaceRenderer` 扩展，不改数据网格契约。
- 草与交互：继续通过 `TrySample` 与 `Snapshot.Version` 消费，无需持有渲染资源。
