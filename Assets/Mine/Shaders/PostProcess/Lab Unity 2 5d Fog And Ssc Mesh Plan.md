# Lab-Unity 2.5D 互动雾场与 SSC 网格体积优化实施计划书

- **目标仓库**：`Strangoblin/Lab-Unity`（分支：`unity6`）
- **方案定位**：面向 Unity 6 URP RenderGraph，优先保障运行时性能与架构一致性；以 **2D/2.5D 增量雾场 + 正交交互相机扩展 + 高度细分网格光栅化步进** 替代全 3D 体积求解与全屏 3D Raymarching。
- **既有基础设施复用**：`FieldManager`（`FieldProvider` / `IFieldBindings` / `WindField.hlsl`）、`InteractionManager`（正交深度相机 / `SnappedCenter` 纹素吸附 / `_DeltaPixels` 整数重投影 / `InteractionDomainEdge.hlsl` 按位移吸收淡出）、`Weather`（`WeatherAtmosphere.hlsl` 远景解析高度雾）、`SSC`（现有 AABB 体积云后处理）。
- **核心参考来源**：
  - 架构契约与 HDR 管线原则：前期 3D 雾场方案评审中保留的“相对基础雾 Delta 增量存储”“HDR 阶段合成”“`LateUpdate` 快照对齐”。
  - 2D 流体与网格步进实战解法：YouTube `iYIrg6ML2a8`（*How I Made Ocarina of Time-ish Ground Fog in Godot*）中验证的 5 项关键技巧——IGN 抖动、2D 目标散度注入、压力 Warm-Start、16-tap Catmull-Rom + 涡度约束、双层不同速平流与网格表面 8 步起步。

## 1. 总体架构与核心设计决策

### 1.1 为什么采用“2.5D 增量场 + 网格包围体”

1. **性能瓶颈控制**：3D 体积场的核心开销不在 Compute，而在全屏/半分辨率 3D Raymarching 的高步数与 3D 纹理缓存未命中。将模拟降维至 `128²`（或 `256²`）2D 纹理（单张 `ARGBHalf` 仅 128 KB，常驻 GPU L2 Cache），配合细分网格光栅化替代 AABB 求交，可同时压低模拟与渲染开销。
2. **高度参考系统一（兼容沉积雾与贴地覆盖雾）**：使用单一基准高度公式统一两类雾效，避免拆分两套渲染管线：
   $$BaseY(x, z) = \text{lerp}(FixedWorldY,\ GroundY(x, z),\ TerrainFollow)$$
   - `TerrainFollow = 0`：水平沉积雾（山谷积雾，高处露出山头）。
   - `TerrainFollow = 1`：贴地覆盖雾（顺坡起伏，保持相对地表厚度）。
   - `0 < TerrainFollow < 1`：半沉积半贴地过渡态。
3. **增量表达（Delta Field）**：局部 2D 模拟场只存储相对全局解析雾的增量与局部扰动；新滚入域的像素清 0，边缘按位移吸收归 0，天然无缝衔接域外全局解析高度雾。
4. **两大几何边界约束（必须贯穿阶段一与阶段三）**：
   - **相机入内不消失**：网格包围体渲染需使用 `Cull Front` + 关闭硬件深度测试（Shader 内用 `_CameraDepthTexture` 截断终点），或双 Pass 深度边界，确保相机进入雾/云内部时无近平面裁剪闪烁。
   - **地形网格非凸掠射不穿帮**：贴地置换后的网格在山脊处为非凸几何体，射线可能跨越山谷空气再次进入后方山坡雾体。网格只负责收紧 `[t_start, t_end]` 区间，步进循环内必须保留相对地表高度 `h = p.y - GroundY(p.xz)` 的软裁剪，使山谷空气段密度归 0。

### 1.2 全局纹理与数据契约

| 资源名称 | 建议分辨率与格式 | 通道布局与用途 | 更新频率与重投影 |
| :--- | :--- | :--- | :--- |
| `GroundHeightRT` | `128²` / `256²` `RHalf` 或 `RFloat` | `R` = 世界空间地表高度（含 Terrain、Mesh 地形、岩石、桥面） | 仅当 `SnappedCenter` 发生 `_DeltaPixels != 0` 或场景显式标记脏时触发正交捕获 |
| `FogStateRT` (Ping-Pong) | `128²` / `256²` `ARGBHalf` | `R` = `DensityLow`（底层密度增量）；`G` = `DensityHigh`（上层密度增量）；`B` = `HeightOffset`（翻涌高度偏移）；`A` = `Turbulence`（局部扰动能量） | 30 Hz 固定步进；`_DeltaPixels` 整数平移 + 边缘按位移吸收归 0 |
| `FogVelRT` (Ping-Pong) | `128²` / `256²` `RGHalf` | `RG` = 局部水平扰动速度 `(vx, vz)`（m/s，不含全局风） | 30 Hz 固定步进；`_DeltaPixels` 整数平移 + 边缘按位移吸收归 0 |
| `PressureRT` (Ping-Pong) | `128²` / `256²` `RHalf` | `R` = 2D 不可压缩投影压力场（Warm-Start 跨帧保留） | 30 Hz 固定步进；随 `_DeltaPixels` 同步整数平移，外边界 Dirichlet `p = 0` |
| `FogInputRT` | `128²` `ARGBHalf` | `RG` = 世界水平速度 `(vx, vz)`（顶点级 Motion Vector）；`B` = 相对 `GroundHeightRT` 的高度重叠权重 `overlap`；`A` = 占用掩码 | 仅雾场激活且存在交互体时每模拟帧渲染 |

### 1.3 更新时序契约

`FieldManager` 默认执行顺序为 `-1000`（早于角色 `Update`）。雾场模拟、域中心 `SnappedCenter` 吸附、交互相机捕获与高速清雾必须对齐到 **`LateUpdate` 同一时间快照**（参考现有 `Wave` 处理方式），防止角色位移、交互纹理与模拟域中心错帧。

---

## 2. 阶段一：SSC 网格体积云优化实验

### 2.1 阶段目标

在不引入流体模拟复杂度的前提下，先在现有 `Assets/Mine/Shaders/PostProcess/SSC` 上验证“细分网格体替代 AABB 驱动 Raymarch”的 RenderGraph 实现路径，量化 GPU 耗时收益，并沉淀可复用的网格体积渲染模板。

### 2.2 实操前置勘察（执行设备第一步）

由于本计划书编写时未能直接读取 `Assets/Mine/Shaders/PostProcess/SSC` 子目录源码，实操前须先检查并记录以下现状：

1. 列出 `SSC` 目录下所有 C# `ScriptableRendererFeature` / `VolumeComponent` / Shader / HLSL 文件。
2. 定位当前 AABB 包围盒参数来源（中心、尺寸、旋转/世界变换）、射线-AABB 求交函数、步数配置、当前抖动方式（Blue Noise / Hash）及半分辨率上采样实现。
3. 在同一固定测试机位（分别覆盖：远景全览、斜穿边缘、相机位于云体内部）记录原 AABB 版的 Frame Debugger Pass 列表与 GPU 耗时作为基准线。

### 2.3 核心改动步骤

1. **构建可配置细分网格壳体（Subdivided Box Shell）**：
   - 生成一个顶面与底面按 `N×N`（建议从 `16×16`、`32×32` 对比测试）细分的封闭盒状 Mesh。
   - 在 Vertex Shader 中根据云层基准高度与包络曲线（或低频噪声/高度场）对顶底面顶点做 Y 轴位移，剔除明显无云的上下空腔。
2. **RenderGraph 改造（从全屏后处理改为网格绘制 Pass）**：
   - 保持渲染分辨率与原 SSC 一致（如半分辨率 RT），将全屏 Blit Pass 替换为 `DrawMesh` / `DrawRenderer` Pass 绘制细分壳体 Mesh。
   - 渲染状态设为 **`Cull Front` + `ZWrite Off` + `ZTest Always`**（背面驱动）：在片元着色器中用背面世界坐标与 `_CameraDepthTexture` 确定退出点 `t_end = min(backDist, sceneDepthDist)`，用正面深度（或预 Pass `FrontDepth` 与近平面 `NearPlane` 的最大值）确定起点 `t_start`，彻底消除相机进入云体时的裁剪闪断。
3. **IGN 抖动与低步数对比实验**：
   - 引入 **IGN（Interleaved Gradient Noise）** 单行数学抖动替代或对比现有噪声采样：
     `frac(52.9829189 * frac(dot(pixelCoord, float2(0.06711056, 0.00583715))))`
   - 对比 **4 / 8 / 12 步** 在网格表面起步下的切片伪影消除效果与帧耗。

### 2.4 阶段一验收标准

- **视觉一致**：远景、掠射边缘、相机穿入/穿出云体三种状态下无突然消失、无近平面截断、无明显深度边缘锯齿。
- **性能可量化**：在测试场景下，网格版有效着色片元数与 Raymarch Pass GPU 耗时均优于原 AABB 版，输出对比数据记录。
- **资产沉淀**：抽离出通用的 **Mesh Volume Raymarch RenderGraph Pass 与 Shader 骨架**，确保阶段三可直接替换密度函数接入雾场。

---

## 3. 阶段二：雾场 AABB 包围与互动基础搭建

本阶段将“雾场数据与模拟”和“网格化渲染优化”彻底解耦：渲染端先用稳定简单的 AABB 托底，集中攻克 **2A 雾场基础 → 2B 2D/2.5D 动态流体 → 2C 交互相机接入**。

### 3.1 建议目录结构（对齐 `Lab-Unity` 现有规范）

- `Assets/Mine/Scripts/FieldManager/Fog/`
  - `FogFieldProvider.cs`（继承 `FieldProvider`，管理 RT 生命周期、30 Hz 固定步进与 Compute 调度）
  - `FogFieldBindings.cs`（实现 `IFieldBindings`，声明全局 Shader 属性 ID 与未激活时的中性回退绑定）
  - `FogField.compute`（2D/2.5D 流体与雾场状态解算核）
  - `FogField.hlsl`（统一对外采样接口：`SampleFogStateWS`、`SampleGroundHeightWS`、`SampleFogVelocityWS`）
- `Assets/Mine/Scripts/InteractionManager/`
  - 新增雾交互输入扩展（复用正交相机域参数与 `SnappedCenter`，独立输出 `FogInputRT`，不破坏现有 Water/Grass/Snow/Sand 的 `originRT` 契约）
- `Assets/Mine/Shaders/PostProcess/Fog/`
  - `FogFeature.cs`（RenderGraph Feature，HDR 阶段合成）
  - `Fog.shader`、`FogIntegration.hlsl`、`FogLighting.hlsl`

### 3.2 子阶段 2A：雾场基础、地表高度捕获与 HDR 渲染

1. **`FieldManager` 注册与域对齐**：
   - 将 `FogFieldProvider` 接入 `FieldManager`，读取跟随目标并复用 `SnappedCenter` 纹素对齐逻辑，计算精确整数像素偏移 `_DeltaPixels`。
   - 提供有效性标记 `_FogFieldValid`，未启用时外部 Shader 自动回退为 0。
2. **地表高度捕获 `GroundHeightRT`**：
   - 复用 `InteractionManager` 的正交俯视深度捕获思路（覆盖 Layer 6 参照面及静态地形/地面层），将正交深度转换为世界空间 Y 坐标写入 `GroundHeightRT`。
   - 触发策略：仅在初始化、`_DeltaPixels != 0` 或手动触发脏标记时更新，静置场景下 0 渲染开销。
3. **2.5D 静态密度场与 HDR 渲染打通**：
   - 实现 `FogFeature` 注入到 **HDR 阶段（透明物体前或后处理前，严禁放在 `AfterRenderingPostProcessing`）**。
   - 在域内先用 AABB 求交 + 半分辨率步进（12～16 步 + IGN + 深度感知上采样），按 `h = p.y - lerp(FixedWorldY, GroundY(p.xz), TerrainFollow)` 计算垂直衰减，并叠加双层基础噪声与垂直明暗渐变（底暗顶亮）。
   - 在域边缘按距离平滑退出到全局解析高度雾，同时与现有 `Weather_HeightFog` 协调（由 `FogFeature` 接管或关闭重复的环境高度雾，避免双重消光）。
- **2A 验收**：关闭模拟时全局高度雾正常；开启局部场后调节 `TerrainFollow` 可在沉积雾与贴地雾间连续切换；角色移动时域边界无跳变或接缝。

### 3.3 子阶段 2B：2D/2.5D 动态流体解算与地形耦合

在 `FogField.compute` 中以 **30 Hz 固定步进**按以下顺序执行 Kernel（全部基于 `128²` 或 `256²` 2D 网格）：

1. **Kernel 1 — `ReprojectAndFade`（重投影与边缘吸收）**：
   - 按 `_DeltaPixels` 整数平移 `FogStateRT`、`FogVelRT`、`PressureRT`；越界新滚入像素全部清 0。
   - 对 `FogStateRT` 和 `FogVelRT` 套用 `InteractionDomainEdge.hlsl` 的按位移吸收淡出；`PressureRT` 外边界强制置 0（开放边界 Dirichlet `p = 0`）。
2. **Kernel 2 — `InjectTestOrInteraction`（外力与交互注入）**：
   - 2B 阶段先提供脚本可触发的测试脉冲/移动球体注入（写入 `FogVelRT`、压低 `DensityLow/High`、抬升 `HeightOffset` 与 `Turbulence`），2C 阶段无缝替换为 `FogInputRT` 注入。
   - 记录当前帧交互清除掩码到临时缓冲（供下一步散度补偿使用）。
3. **Kernel 3 — `ComputeDivergence`（散度计算 + 目标散度补偿）**：
   - 计算 `FogVelRT` 的中心差分散度 `div`。
   - **关键防坑**：在存在交互排开/清除的像素处，向散度项叠加正目标散度偏移 `div -= k_clearDiv * clearStrength`（允许局部净流出，模拟上方干净空气补入），彻底防止 2D 压力投影把排雾推力抵消。
4. **Kernel 4 — `JacobiPressure`（Warm-Start 压力迭代 + 地形墙体边界）**：
   - 以重投影后的上一帧 `PressureRT` 作为初值（Warm-Start），循环执行 **8～12 轮** 2D Jacobi 迭代（轮数暴露为 Inspector 参数）。
   - 对 `GroundHeightRT` 求中心差分梯度 $\nabla GroundY$：当坡度 $|\nabla GroundY|$ 超过陡崖/墙体阈值（如 `> 1.5`）时，将该像素标为固体障碍物（Neumann 压力边界：取邻近流体格压力，防止雾气穿墙）。
5. **Kernel 5 — `SubtractGradient`（压力梯度投影）**：
   - 用 `PressureRT` 梯度修正 `FogVelRT`，固体障碍物像素速度强制清 0，得到绕流与卷曲速度场。
6. **Kernel 6 — `VorticityConfinement`（涡度约束）**：
   - 计算 `FogVelRT` 旋度 $\omega = \partial v_z/\partial x - \partial v_x/\partial z$，沿旋度梯度方向施加微弱涡度约束力，补偿数值耗散并保留清晰的边缘卷曲。
7. **Kernel 7 — `AdvectAndRecover`（风场合成、双层平流与自然恢复）**：
   - 采样 `WindField.hlsl` 的 `SampleWindVelocityWS(posWS)`（乘以贴地高度衰减曲线），叠加地形顺坡下滑重力分量 `-k_slope * clamp_len(∇GroundY)`，合成总驱动速度：`V_total = k_wind * V_wind.xz + FogVelRT.xy + V_slope`。
   - 对 `FogVelRT` 做半拉格朗日平流 + 指数阻尼衰减。
   - 对 `FogStateRT` 采用 **16-tap Catmull-Rom 双三次插值 + 4 邻域 min/max Clamp** 进行平流（抗模糊且防过冲）：
     - `R (DensityLow)` 按 `1.0 × V_total` 回溯；
     - `G (DensityHigh)` 按 `1.3~1.5 × V_total` 回溯（产生上层领先的倾斜翻卷与悬垂立体感）；
     - `B (HeightOffset)`、`A (Turbulence)` 随流平流并按各自阻尼系数指数回落。
   - **差异化回填**：`DensityLow / DensityHigh` 按指数向 0 恢复，且负值（被挖开的通道）恢复速率略慢于正值（边缘堆积），使路径尾迹更清晰持久。
- **2B 验收**：注入测试脉冲后可见明显绕流卷曲、倾斜翻卷感、顺坡缓流、遇陡墙阻挡绕行；边缘保持清晰不迅速糊成一片；`128²` 全套模拟耗时控制在 **0.2 ms 以内**。

### 3.4 子阶段 2C：正交交互相机扩展与高速清雾

1. **轻量交互输入 Pass（`FogInputRT`）**：
   - 在现有正交交互相机体系下，为 Layer 7 交互物体新增专用于雾的渲染 Pass（或 Override Material），渲染至 `128²` `ARGBHalf` 的 `FogInputRT`：
     - `RG`：顶点着色器用当前帧与上一帧 `ObjectToWorld` 矩阵计算世界空间水平速度 `(vx, vz)`（稳定无空心圈）。
     - `B`：片元采样 `GroundHeightRT`，用相对地表高度 `posWS.y - GroundY(posWS.xz)` 与雾层局部厚度比对，输出垂直重叠系数 `overlap ∈ [0, 1]`（跳到雾顶之上自动归 0）。
     - `A`：占用掩码。
2. **三类响应注入与高速物体防漏清**：
   - **排开**：按 `overlap` 压低 `DensityLow / DensityHigh`，并向 `ComputeDivergence` 输出目标散度信号。
   - **拖拽**：将 `FogInputRT.rg` 速度按权重混入 `FogVelRT`。
   - **翻涌**：按 `length(velXZ) * overlap` 抬升 `HeightOffset` 与 `Turbulence`。
   - **高速清雾防漏（剑气/冲刺）**：当 `length(velXZ)` 超过阈值时提高单帧即时清除权重，避免留下洗不干净的薄底雾；若存在极高速武器挥砍导致单帧正交采样跳格，在 Compute 注入阶段预留一个小容量 `StructuredBuffer`（仅支持少量胶囊/线段扫掠体，如武器剑刃或技能冲击波），与 `FogInputRT` 叠加生效。
- **2C 验收**：角色跑动、急停、挥剑时能拉出带方向与卷曲的雾道，雾顶伴随局部翻涌；角色起跳越过雾顶后下方雾气不受误切；高速挥剑路径清理干净无残底。

---

## 4. 阶段三：雾场网格体积优化

### 4.1 阶段目标

将阶段一在 `SSC` 上验证通过的网格包围体 RenderGraph 管线迁移到阶段二的雾场，消除大地形落差（30～50 m）下 AABB 包围盒导致的空气空跑，在保证视觉质量的同时压低渲染步数与片元开销。

### 4.2 核心改造步骤

1. **动态贴地细分网格（Follow-Grid Shell）**：
   - 生成一张与局部雾场 XZ 尺寸匹配的细分壳体网格（如 `32×32` 或 `64×64`），每帧跟随 `SnappedCenter` 世界位置对齐（与 `GroundHeightRT` / `FogStateRT` 完全同网格对齐，无滑动抖动）。
   - **顶点置换逻辑**：
     - 顶面顶点 Y：`GroundY(uv) + LocalBaseThickness(DensityLow, DensityHigh) + max(0, HeightOffset) + SafetyMargin`（加微小余量防低分辨率网格截断雾顶）。
     - 底面顶点 Y：`GroundY(uv) - BottomMargin`（略嵌入地表防斜坡漏底）。
2. **替换 AABB 求交为网格表面步进**：
   - 直接套用阶段一沉淀的 RenderGraph 网格绘制 Pass（`Cull Front` + 关深度测试 + `_CameraDepthTexture` 截断终点 + 相机入内近平面兜底）。
   - 步进直接从网格表面深度开始，默认以 **8 步 + IGN 抖动** 作为性能/画质甜点档。
3. **非凸山脊兜底与自适应步数**：
   - 步进循环内保留 `h = p.y - GroundY(p.xz)` 的软裁剪，确保视线掠过山脊跨越山谷空气时不会产生假雾。
   - 按像素实际穿透雾厚 `rayLength` 动态缩放步数（薄覆盖雾区自动降至 4～6 步，厚谷雾区保持 8～12 步），搭配深度感知双边上采样输出至 HDR 场景颜色。

### 4.3 阶段三验收与性能回归标准

- **视觉验收**：在 30～50 m 落差的起伏地形上，低角度掠射山脊无假雾、相机进出贴地雾无缝、角色交互尾迹与双层翻卷感与阶段二一致或更锐利。
- **性能验收**：对比同场景同视角下的阶段二（AABB）与阶段三（Mesh Shell）Profiler 数据，确认 Raymarch Pass 耗时显著下降，且整体“2D 流体模拟 + 交互相机 + 网格雾渲染”总耗时满足项目帧预算。

---

## 5. 交接实操检查点（执行注意事项）

1. **严格按阶段隔离变更**：不要在阶段二尚未调稳流体手感与交互权重时就提前引入网格置换，否则很难区分穿帮来自“模拟发散”还是“网格裁剪”。
2. **先保基准数据**：阶段一改 `SSC` 前、阶段三改 `FogFeature` 前，务必在同一固定机位截取 Frame Debugger 与 GPU 耗时截图作为对照。
3. **调试可视化视图先行**：建议在 `FogFieldProvider` 与 `FogFeature` 中预留 Debug 模式开关（单独输出 `GroundHeightRT`、`FogInputRT`、`FogVelRT`、`DensityLow/High`、网格线框与步进热力图），可大幅缩短流体参数与非凸边界的排障时间。
