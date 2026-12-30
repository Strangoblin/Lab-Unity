# Unity Developer — Memory Index

> 按日期命名的 memory 文件索引。新 memory 以 `YYYY-MM-DD-<slug>.md` 格式添加。

---

## 技术栈（不变式）

- Unity 6 + URP 17+，macOS Metal
- 自动化：unityctl（Editor 远程控制）、Roslyn（C# 运行时注入）
- 本机 python 入口受限：部分 python 用法（`.mcp/bin/cli.py`、Blender 脚本）不能通过 Claude harness；Unity 编译 / 日志 / 查询优先 unityctl，`cli.py open/close` 需先征得用户同意
- UnityCtl 宿主边界：bridge 与 Editor 必须处于同一执行环境；沙盒 bridge 与真实宿主 bridge/Editor 不互通，以 `Unity connected` + `unityctl wait` 为连接证据
- 清理/整理回退偏好：只使用 Git（精确 pathspec 的 stash/历史），不再生成压缩备份包；永久禁止 `git stash --all`

## 关键架构决策

- **TerrainManager（2026-12-30）** [沙漠与雪山实验及验证](2026-12-30-terrain-landform.md)。LandformLab 的 Compute 直接写 Mesh，R8 存沙浪或覆雪，生成时同步回读顶点数据维持 TerrainGrid 查询。

- **Texture Manager（2026-12-30）** [独立纹理资产管理与烘焙窗口拖放修复](2026-12-30-texture-manager.md)。Tools → Manager → Texture Manager 统一查看 LUT、纹理、RT 和色带源，仅管理资产。

- **项目管理面板（2026-12-30）** [VGI Manager 与 Renderer Manager](2026-12-30-project-managers.md)。Tools → Manager 下查看和管理逐网格布局，或把配置应用到当前场景。RendererSetter 已改名 RendererManager。

- **PBRScene 接入 SSVGI（2026-12-29）** [运行时移除烘焙漫射采样与实景验证](2026-12-29-pbrscene-ssvgi.md)。Vertex 模式使用 SSGIFeature 合成表面点漫反射。原小屋 APV 记录仅适用于旧版本。

- **Glitter 分簇光照（2026-12-29）** [Metal 变体修复与验证](2026-12-29-glitter-cluster.md)。URP 的 `LIGHT_LOOP_BEGIN` 在分簇分支依赖局部变量 `inputData` 中的世界坐标和归一化屏幕 UV。

- **SSVGI 正式烘焙器（2026-12-28）** [生产面板、场景复用与测试入口清理](2026-12-28-ssvgi-production-baker.md)。Tools → Baker → SSVGI Point Baker... 共用自动绑定的路径与烘焙代码。旧 Demo 菜单、报告工具和两项独立验证 Editor 已移除。

- **VGI 接入 SSGI（2026-12-28）** [统一入口和模式验证](2026-12-28-ssgi-vgi-integration.md)。Demo 只启用 SSGIFeature，Vertex / Hybrid 接入烘焙点、静态缓存和 LOD，独立入口已移除。相机历史槽精简为 24 字节，11 张基准图不变。Manager 面板参数保持英文。[README](../../../Assets/Mine/Scripts/SSVGIManager/README.md) 收录 LOD 和 Static GI 策略。

- **SSVGI 场景只见灯光图标（2026-12-28）** [网格与 Renderer 包围盒失配](2026-12-28-ssvgi-visibility.md)。现场 10 个接收者重绑原网格后恢复，编辑器刷新新增定向修复。

- **SSVGI 分层静态 GI（2026-12-28）** [运行期缓存、Hybrid 和多相机验证](2026-12-28-ssvgi-static-gi.md)。Demo 10 个物体已标 Static，开启 Hybrid。实例层共享静态颜色，指定层内的动态物体使用相机历史。此项取代前一轮的未启用状态。

- **SSVGI 静态接收与美术面板（2026-12-28）** [Static 自动绑定、查询网格、单核与历史](2026-12-28-ssvgi-static-setup.md)。场景内按 Static 更新，普通模型生成独立查询网格。只保留 Balanced。静态光照持久化未启用，Claude 原型已于 12 月 24 日回退。

- **SSVGI 表面点 LOD（2026-12-28）** [烘焙与逐网格数据、选档公式、双向缓冲和验证](2026-12-28-ssvgi-spatial-buffer.md)。Vertex Blend Frames 控制 Stage 和 Progressive 的渐入渐出。README 仅保留使用大纲，技术细节集中在此记忆。

- **Mist 定向推雾 A（2026-12-27）** [迎风面、堆积输运、停止惯性和薄雾验证](2026-12-27-mist-push.md)。保留 Interaction 单参数，未接入旋度约束和高阶平流。
- **Mist 排雾（2026-12-27）** [上下层密度尾迹、实心墙回归与 Pass 迁移判断](2026-12-27-mist-clearing.md)。静态地形与障碍共用 URP/Lit，暂保留地表层。动态互动按登记网格选择。
- **Mist 互动（2026-12-27）** [阶段 B 运动捕获、拖拽、占用率和源汇](2026-12-27-mist-interaction.md)。Interaction 默认关闭，支持无管理器时的 Anchor 和 MistInteractionProcessor。
- **Mist 目标散度（2026-12-27）** [源汇、封闭区域、RFloat 压力与 Motion 复用](2026-12-27-mist-divergence.md)。阶段 A 完成，后续互动实现见阶段 B。
- **Mist 单层障碍（2026-12-27）** [非地面顶高、Base Thickness 和流场阻挡](2026-12-27-mist-obstacle.md)。Mesh 与 AABB 共用厚度。Planar Flow 关闭或 Obstacle 归零时释放障碍图并跳过阻挡。
- **Mist 平面流场（2026-12-27）** [纹理 Offset 命名、双层形变、旋度、Strength、坡度 Weight 与稳态运动验证](2026-12-27-mist-flow.md)。整体纹理运动与局部形变独立，坡度和角色交互待接入。
- **体积库与效果专用实现（2026-12-27）** [射线、壳体、解析高度雾和专用函数位置](2026-12-27-volume-geometry.md)。深度双边上采样、云层重建与贴地采样保留在各自效果中。
- **SSC 与 Mist 共用密度和步进（2026-12-27）** [Softness、遮光、自适应 Hash 和连续 LOD](2026-12-27-volume-common.md)。两边均使用归一化纹理和按可见步段积分的 VolumeProcessor。
- **SSC 与 Mist 纹理面板（2026-12-27）** [采样上限、疏密、流速差与方向角](2026-12-27-volume-controls.md)。两层云与局部雾复用相同采样和运动计算。
- **Mist 动态与自适应抖动（2026-12-27）** [高频层偏转、距离渐隐和四机位复测](2026-12-27-mist-adaptive.md)。Mesh 与 AABB 共用，SSC 默认采样保持不变。
- **Mist 面板与独立全局层（2026-12-27）** [五组面板、三轴范围、四种开关组合与实际 Inspector 验证](2026-12-27-mist-panel.md)。局部使用 Mesh 或 AABB，双色为普通 RGB，全局采用独立世界空间盒。
- **Mist 体积渲染对齐（2026-12-27）** [SSC 共用模块、贴地采样与实际开销](2026-12-27-mist-volume.md)。Mesh 以地表为基准，两条路径使用相同的纹理、光照和步进。流体交互待做。
- **SSC 体积公共库（2026-12-26）** [空间、纹理、散射、任意步数与回归证据](2026-12-26-ssc-volume.md)。SSC 已接入 VolumeProcessor，复用 RayStep。
- **Mist 贴地网格与参数收口（2026-12-26）** [Mesh 迁移、地表 UV、Hash 抖动与渲染测试](2026-12-26-mist-mesh.md)。渲染设置只在 MistFieldProvider，预制体默认 Mesh。Mist 和 SSC 步进统一使用 Hash_Sine21。SSC 只保留双层 AABB。下方 2A 和 SSC Phase 1 记录描述的是此前版本。

- **Mist 2.5D 雾场阶段 2A 基础设施（2026-12-26）** [FieldManager/Mist 数据层、正交地表捕获、HDR AABB 渲染与 MistDemo](2026-12-26-mist-phase2a-infrastructure.md)。核心代码收口于 `Assets/Mine/Scripts/FieldManager/Mist/`，零改动 `PC_Renderer`/`IA_Renderer`/`PC_RPAsset`；`FieldManager.prefab` 已挂载 `Mist` 子物体（`MistFieldProvider` + `Mist Ground Camera`），`MistFieldProvider.OnEnable/SimulateField` 跳过 Prefab Stage 且绝不同步调 `SubmitRenderRequest`（避免 URP `Blitter` 重入报错，统一在 `LateUpdate`/`EditorTick` 提交）。`MistGroundHeightCapturePass` 复用 `IA_Renderer`（`requiresDepthOption=On`）按需捕获 `RFloat` 世界 Y（静置 0 开销，墙 10.00 m/桥 7.50 m/Layer6 3.00 m 零误差）；`MistRenderPass` + `MistRenderController` 在 HDR 阶段（`BeforeRenderingPostProcessing`）执行域扭曲 3 倍频 FBM 雾团造型 + 雾顶起伏 + 1-tap 主光自阴影 + 三段式无缝全局雾 + 双边上采样 + 5 种 Debug 视图。`MistPhase2AChecks` 5/5、`FieldChecks` 10/10 通过。

- **SSC 网格壳体阶段一（2026-12-25）** [云高度场顶面、世界均布网格与 VolumeMode](2026-12-25-ssc-mesh-shell-phase1.md)。新增 `volumeMode`（AABB / Mesh，默认 Mesh）与 `meshSpacing`（Mesh 模式的世界间距，默认 1 m/点；另 `shellTopMargin` 1 m）；**没有**新增 jitter 或步数模式（仍为 `Hash_Sine21` 与 Low/Medium/High 步数档）。Mesh 模式：`MeshVolumeShell` 世界均布盒壳，顶点着色器按 `DensityLOD` LOD4 + 剖面反解阈值交点（+margin）下落顶面盖住云顶、底面不变；RenderGraph 录制 Front Depth + Back Max（BlendOp Max 非凸最远退出）+ Shell Ray March 三 Pass；步进步长/LOD 分段仍锚定 AABB 解析区间，网格只裁剪 `[tStart,tStop]` 并跳过前导/顶部空采样（`tSpanEnd` 步长钳制保持采样逐点一致）。`ShellMeshCache` 延迟销毁修复切换参数触发 `OnValidate→Create` 的 Mesh DestroyImmediate 报错。当前 500×500 大云上三 Pass 网格版比 AABB 慢（1 m 间距 1.08M 三角形）；Geometry 成本 > 顶部裁剪收益，待更粗间距/减 Pass；Hash 下网格与 AABB 逐像素 dither 图案不同（RMS 1.2–2.7，形态一致）。

- **纤维族整合与闪粉/薄膜干涉（2026-12-24）** [FiberFunction、GlitterFunction、ThinFilmFunction 接入 RenderProcessor](2026-12-24-fiber-glitter-thinfilm.md)。`FiberFunction.hlsl` 聚合 Fabric/Hair/Sheen 叶子库；新增离散微片闪粉（`Glitter_*`，cell 内圆盘微片 + `fwidth` 抗锯齿/足迹淡回 `Spec_CK`）与薄膜干涉（`ThinFilm_Airy` 三波长 / `ThinFilm_TwoBeam`）；`Render/Glitter`、`Render/ThinFilm` 两个 Shader 与材质落在 `Shaders/Render/{Glitter,ThinFilm}`，RenderScene 新增 `Glitter Sphere` / `ThinFilm Sphere`。全 Pass 编译 0 消息，离屏截图见记录。**块状亮斑成因**：旧版整 cell 共用一片法线、整块同亮；改为 `Glitter_CellMask` 圆盘后修复。

- **SSVGI 增点斑纹（2026-12-28）** [冻结历史与同点数对照](2026-12-28-ssvgi-lod-spots.md)。Progressive 已预热的点直接接入仍有局部跳变。另确认 Stage 目标 0 未登记 pending 及两套候选表差异。仅诊断，未修复。
- **SSVGI 点 LOD 原型（2026-12-24）** [Stage/Progressive、共享 master 与运行时选档](2026-12-24-ssvgi-lod.md)。Stage 前缀 + pending/display 预热（默认 16）；Progressive 连续活跃数/半径。增点斑纹在两种模式下都存在，先记录待查。
- **SSVGI 点烘焙流程（2026-12-24）** [基础生成恢复、场处理与网格写回](2026-12-24-ssvgi-bake-pipeline.md)。Chord 支持多片固定预算与拓扑候选，场处理接评估器并保持预算。窗口和保存方式已更新，见正式烘焙器。
- **SSVGI 离线评估器（2026-12-24）** [离线重建与缺测压力测试](2026-12-24-ssvgi-offline.md)。历史实验记录。生产烘焙使用 Balanced 评估场，旧报告菜单已移除。
- **SSVGI 采样（2026-12-24）** [Balanced 权重修正与同历史对照](2026-12-24-ssvgi-balanced.md)。固定布局，四面单点占比超过 75% 的像素由 32.1% 降到 3.1%，硬边更软。后续分布实验保持核与点数预算一致。
- **SSVGI 固定布局基准（2026-12-23）** [单场景固定点位、有效贡献数与渐变误差](2026-12-23-ssvgi-single.md)。后续用 SSVGI.unity 和 SurfacePoints.cs，以下各 Lab 的入口、生成器和独立场景均已退役。

- **VGI 逐点生成（2026-12-23）** [Direct、SH9 自遮挡权重与三机位对照](2026-12-23-vgi-direct.md)。同预算下折面 SH9 误差下降，屏幕重建仍以普通细分较好。半预算位置与法线前缀已验证。

- **VGI 网格驱动生成（2026-12-23）** [TopologyLab 路径、分区、狭缝测试与五项 Display](2026-12-23-vgi-topology.md)。原始网格决定初始特征点，图距离限制可达候选，加权版待更多机位验证。

- **VGI 静态表面点（2026-12-22）** [PointLab 采样、分区和片元对照](2026-12-22-vgi-pointlab.md)。新实验用 PointLab，BlockLab 留作原始顶点回归。

- **VGI 方块场景（2026-12-22）** [BlockLab 实例与顶点分布](2026-12-22-vgi-blocks.md)。优先使用全量接收的 BlockLab，VGI 的 Vertex Distribution 显示真实顶点，单实例小屋留作回归。

- **VGI 单网格（2026-12-22）** [小屋石庭、顶点寻址与 Metal 回归](2026-12-22-vgi-native.md)。可读静态 Mesh 按实际顶点数分配独立相机历史，SV_VertexID 读取并由硬件插值。离线点位、均布探针与动态驻留均已退役。VGI 对照页由生成器内嵌图片和数值，交付前单独打开 HTML 验证。

- **小屋 Scene 实时观察（2026-12-21）** [临时设置与 macOS 取像风险](2026-12-21-vgi-scene-view.md)。编辑态建议逐帧观测。多屏 Retina 下避免直接调用 ReadScreenPixel 读取跨屏坐标。

- **编辑器升级到 Unity 6000.7.1f1（2026-12-19）** [安装、包升级与 EntityId 迁移](2026-12-19-unity-670-upgrade.md)。新编辑器装到 Hub 目录并登记；Lab 包自动升到 URP 17.7.0；`GetInstanceID()` 改为 `GetEntityId()`，历史字典与 `HistoryKey` 改用 `EntityId`。长路径安装会丢文件，需从短路径安装后移动。

- **静态 VGI 按投影面积驻留（2026-12-18）** [预算与极端视角实测](2026-12-18-static-vgi.md)。密度由像素间距决定，每相机格数和更新次数另设上限。世界坐标旧点优先复用，Hybrid 按几何支持度回退。

- **表面探针接入 DiffuseGI（2026-12-18）** [小屋实测与局限](2026-12-18-surface-gi.md)。SSVGIManager 可切换原顶点与均布表面探针，复用正式 Vertex 和 Hybrid。缺测点不占插值权重。地面适合较疏采样，细碎立面需单独评估。

- **采样点即探针（2026-12-18）** [稀疏接收验证](2026-12-18-probe-support.md)。保留每个启用点的独立光照，只在接收处插值，按降档缺口与重建误差评估密度。取代前一版探针聚类。

- **单方向表面探针（2026-12-18）** [静态小屋聚类和候选覆盖](2026-12-18-surface-probes.md)。每个探针只保留一份 RGB 与置信度。均布点按距离、法线和双侧平面距离共享，保留真实采集锚点及分级索引。

- **SurfaceMesh 均布与 LOD（2026-12-18）** [小屋回归与共享探针试算](2026-12-18-surface-lod.md)。先按世界间距均布，再从同一批点抽取嵌套三级，预览支持自动和手动模式。

- **SurfaceMesh 静态小屋 P0（2026-12-18）** [重建与预览验证](2026-12-18-cottage-surface.md)。29 个实例共享 28 个模板，重建 17,088 个表面点。独立窗口可比较原网格与表面、拓扑、原始顶点、重建采样点和法线。

- **SSGI 输出拆分与 Motion（2026-12-17）** [行为与 Metal 回归](2026-12-17-ssgi-vertex-hybrid.md)。旧 Vertex 数值 1 兼容为 Hybrid。纯 Vertex 数值 2，只应用顶点贡献，漫反射无需 Motion。Screen、Hybrid 仅在屏幕时域或隔帧重投影需要时请求 Motion。

- **SSGI 漫反射隔帧更新（2026-12-17）** [实现、历史功能核对与 Metal 验证](2026-12-17-ssgi-diffuse-cadence.md)。统一入口 Performance → Diffuse Update Rate 同时控制 Screen 和 Vertex 的漫反射追踪，Auto 仅在 Vertex 接收可用时跟随 Manager。跳帧用运动矢量重投影屏幕历史，顶点按当前几何重绘。

- **PBRToon 正背光独立压缩（2026-12-17）** [参数迁移与球体对照](2026-12-17-pbrtoon-sharpness.md)。按压缩前的混合光 `signedNdotL` 选 Front / Back，保留主光阴影和半角向量。双侧 0.5 与原单参数 0.5 的隔离球体读回一致。

- **PBRToon 点光补光与黑斑（2026-12-17）** [背面自阴影与半角向量排查](2026-12-17-pbrtoon-fill-light.md)。混合光方向只用于风格化 `signedNdotL`。恢复主光方向后再计算 `NdotL` 和 `halfVec`，让主光阴影、高光与菲涅耳使用同一光源方向。

- **Toon 单 Shader 合并与兼容性（2026-12-16）**：`Render/ToonMotion` 与 `Render/ToonOutline` 合并为 `Render/Toon`，形变与描边分别隔离在 `ToonMotion.hlsl` / `ToonOutline.hlsl`；Outline Pass 复用形变位置与法线。保留原 ToonMotion Shader GUID 与迁移资产 GUID，旧测试场景与 Renderer 引用保持。`ToonDemo.unity` 在 Play Mode 验证弯曲形变、Toon 光照与运动 LIC 描边共同显示；并改为由 `MotionFeature` 自绘 `ToonWorldMotion` 世界运动资源（不依赖相机运动矢量），静止无速度线、移动相机跟随时仍可见。见 [记录](2026-12-16-toon-merge.md)。

- **Water 共享深度（2026-12-15）** [队列顺序与 Metal 验证](2026-12-15-water-transparent-depth.md) 折射前收集不透明队列，折射后追加透明队列。Water 使用无波浪的原始网格。

- **Interaction 更名/主动输入与 Transparent Normal 接入 SSGI（2026-12-15）** [实现与验证](2026-12-15-interaction-normal-capture.md) 恢复 Interaction 更名与 InteractionFrameResources/ConfigureInput(Depth)，Transparent 相机 Pass 提前到 BeforeRenderingTransparents - 1；新增 TransparentNormal 采集（RGBA16F 世界法线 + 私有深度）与 Water 法线 Pass；SSGI 通过 SSGI_SelectReceiver 用透明深度/法线作为更近接收面，覆盖 Trace/Spatial/Composite 与 Diffuse Resolve。

- **水面交互双速度（2026-12-15）** [参数与迁移](2026-12-15-water-propagation-dissipation.md) 将 Clarity 拆为 Wave Propagation Speed 与 Wave Dissipation Speed，保留旧水波的系数和步频。

- **Wave 焦散质量档（2026-12-15）** [双档位配置](2026-12-15-wave-quality.md) 全局与交互分别调节 Low、Medium、High，默认均为 256² 图 / 128 格。

- **Wave 交互焦散（2026-12-14）** [四组参数面板、实现与验证](2026-12-14-wave-interaction-caustics.md) 采用 C，局部域重算 FFT 与涟漪的共同折射。Wave 负责调度，交互处理器发布高度。局部图默认 256² / 128 格。
- **Water 交互焦散 A/C 实验（2026-12-14）** [场景对照](2026-12-14-water-caustics-ac.md) 记录了交互坡度偏移与局部重算的差别，以及 256² 局部图的网格对照。仅在预览副本测试。
- **Wave 焦散预滤波及 RGB（2026-12-11）**：Wave Provider Inspector 管理离屏图的启用、分辨率、网格、三次重建、参考深度、滤波和色散。共享 RT 打包 RGB，Water 每片元只采一次焦散图。Metal 验证了生成器、低分辨率切换、网格收敛和材质接收。见 [记录](2026-12-11-water-caustics-filter.md)。

- **Water 焦散与 FFT 同源（2026-12-11）**：离屏生成直接读取同帧细级位移高度的 mip 2，使用与真实 FFT 相同的周期和世界坐标。Metal 上同帧直接输入逐像素相同，X/Z 平移一起移动，平场增量为零。见 [同源验证](2026-12-11-water-caustics-wave.md)、[离屏原型](2026-12-11-water-caustics-map.md) 和 [历史曲率方案](2026-12-11-water-height-caustics.md)。

- **Renderer Setter 配置存取（2026-12-10）**：`Tools → Renderer Setter` 使用同一个 `Path` 保存和加载 Scene、Renderer、Pipeline、Lighting 引用。Set 应用面板配置。Unity 隔离项目验证持久化与覆盖时保留 GUID。见 [记录](2026-12-10-renderer-setter-settings.md)。

- **SSGI Switches 参数组（2026-12-11）**：统一入口的两路 Depth Input、Diffuse Color Output 和 Vertex 资源集中序列化到 `SSGIBranchControls`。默认 Inspector 在 `Switches` 子面板显示。旧版平铺字段读取后迁入新组。见 [记录](2026-12-11-ssgi-switches.md)。原来的模块折叠栏布局见 [历史记录](2026-12-11-ssgi-module-inspector.md)。

- **SSGI 共享 TransparentDepth（2026-12-11）**：`Opaque + Transparent` 直接使用 `TransparentFeature` 当帧的遮挡深度。采集范围由 Transparent 管线管理，SSGI 面板移除了透明层掩码。早于采集或采集关闭时回退 Opaque。见 [实现与 Metal 对照](2026-12-11-ssgi-shared-transparent-depth.md)。

- **SSGI 顶点输出（2026-12-11）**：统一 `SSGIFeature` 的 Diffuse 可选 Vertex。专用 GI Shader 写独立漫反射纹理，统一合成按有效覆盖混入。见 [首次接入与 Metal 对照](2026-12-11-ssgi-input-output.md)。该阶段的 SSGI 私有透明深度后来收敛到 Transparent 管线。

- **SSGI 还原与合成顺序（2026-12-11）**：PC 恢复统一 `SSGIFeature`，小屋恢复 SSVGI 漫反射原型。Diffuse 和 Specular 读取同一份场景色并统一合成。PC 旧事件在透明绘制之后，后续接入顶点输出前先确定颜色、深度和法线的采集时点，以及反射是否采样已补入漫反射的命中颜色。见 [记录](2026-12-11-ssgi-restore.md)。拆分阶段的试验见 [历史记录](2026-12-10-ssgi-standalone.md)。

- **SSVGI 纯漫反射验证（2026-12-10）**：小屋只比较 DiffuseGI 的顶点和屏幕输出。Metal 顶点截图与此前关掉 AO、Specular GI 的对照逐字节一致。见 [记录](2026-12-10-ssvgi-diffuse-only.md)。

- **SSVGI 顶点 DiffuseGI 降频（2026-12-10）**：每帧、每两帧、每四帧可选，预热逐帧，按实际观测间隔更新顶点历史。Metal 小屋验证顶点写入频率、跳过帧缓存保持及移动失效。见 [记录](2026-12-10-ssvgi-update-rate.md)。

- **SSVGI 自动相机（2026-12-10）**：小屋 `Sampling Camera` 默认为空，Scene View 与同场景 Base Game Camera 共用接收几何并各自累积。Metal 验证两种视图与历史隔离。见 [记录](2026-12-10-ssvgi-auto-camera.md)。

- **SSVGI 顶点接收原型与三路对照（2026-12-08）**：小屋曾接通三路 SSGI。Metal 三路开关对照通过。固定预算下，顶点 DiffuseGI 的亮度 RMS 低于匹配时间常数的屏幕时域。见 [记录](2026-12-08-ssvgi-prototype.md)。

- **PBRScene 双平面与单步视差（2026-12-08）**：投影选轴与单步偏移复用共享 HLSL。月下小屋的釉瓦与木板共四种材质接入底色、法线与高度。见 [记录](2026-12-08-pbrscene-projection-parallax.md)。

- **Renderer Setter 场景配置（2026-12-07）**：`Tools → Rendering → Renderer Setter` 接收 Scene、Renderer Data、URP Asset 与 Lighting Settings，一次应用到场景。见 [记录](2026-12-07-renderer-setter.md)。

- **PBRScene APV 烘焙分流（2026-12-07）**：小屋使用 APV 烘焙三盏固定灯，月光与檐下聚光走实时 BRDF。动态测试球和静态建筑共用探针，零 Lightmap。见 [记录](2026-12-07-pbrscene-apv.md)。

- **PBRScene 多光源 BRDF（2026-12-07）**：独立不透明场景材质，复用 `BRDF_Classic` 并逐灯处理 Forward / Forward+ 实时光照。`MoonlitCottage` 在 Metal 下以方向光、点光、聚光逐盏对照。见 [记录](2026-12-07-pbrscene-cottage.md)。

- **ToonMotion 合冲量、软度与阻力项（2026-12-05）**：局部碰撞分量驱动压缩和侧弯，阻力项按水平速度保持后倾。测试胶囊 UV4 烘焙软度及梯度，中段新增七圈顶点。`ToonMotionSoftnessCompare` 可在 Edit Mode 对照开关。见 [记录](2026-12-05-toon-contact-softness.md)。

- **ToonMotion 顶点动画（2026-12-04）**：底面锚定，XY 和 YZ 使用共享高度的弯曲曲线。纵向由落地与蹬地冲量驱动阻尼弹簧，下落可额外拉长并增加体积。`ToonMotionTest` 已验证不同落地高度、不同帧率、连续起跳和下落拉伸。见 [记录](2026-12-04-toon-motion.md)。

- **双平面投影与 SSO 采样（2026-12-04）**：共享投影库新增带次轴淡出的双采样入口，三种贴图入口使用投影梯度。SSO 保留 `_BlitTexture` 梯度投影，XR 轮廓与合成按当前眼索引读取。双平面 Metal 数值回读和 SSO 的 Metal、GLES3 Multiview 编译通过。见 [记录](2026-12-04-biplanar-projection.md)。

- **PBRToon 参数布局与 SSS（2026-12-01）**：按 Properties 九组重排 CBUFFER，SSS 开关接回当前 Forward 的漫反射函数。Metal 对照中开启匹配旧输出、关闭匹配权重为零，SRP Batcher 兼容码 0。见 [记录](2026-12-01-pbrtoon-cbuffer-sss.md)。

- **PBRToon 描边起伏（2026-11-30）**：单一 `_OutlineBias` 调制宽度与抖动透明度。Metal 下默认画面与改前逐像素一致，颜色与折射深度覆盖通过三档对比。见 [记录](2026-11-30-pbrtoon-outline-bias.md)。

- **PBRToon SSS 开关与着色函数（2026-11-30）**：`_EnableSSS` 默认开启，以材质分支跳过曲率与 LUT；Forward 将表面、Toon／SSS、PBR、Rim、Fabric 拆成函数。Metal 默认八组与旧材质逐像素一致。见 [记录](2026-11-30-pbrtoon-sss-modules.md)。

- **程序化纹理 HLSL（2026-11-30）**：MathProcessor 提供一维 Perlin、Voronoi F1 和三维嵌套正弦轮廓起伏。Metal 下两个引入入口各 4096 组读回一致。见 [记录](2026-11-30-procedural-texture-hlsl.md)。

- **透明总管线四分区（2026-11-30）**：HDR Color、Depth、Shadow Color、Shadow Depth 使用固定 LightMode 和独立开关。Metal 下拆分前后三组玻璃数据逐值一致，Water 描边对照与 MaskRBR 45 项回归通过。见 [记录](2026-11-30-transparent-four-stages.md)。

- **透明前材质遮挡深度（2026-11-30）**：`TransparentFeature` 收集 `TransparentOcclusionDepth` Pass 到私有深度纹理，Water 只用它判定折射 UV 回退。Metal 下描边漏色 1,271→0，关闭注册重现原漏色，主相机深度掩码逐像素相同。见 [记录](2026-11-30-transparent-occlusion-depth.md)。

- **Water 折射前景漏边（2026-11-30）**：复用透明绘制前的全分辨率颜色快照并点采样，深度回退在投影空间比较。Metal 下普通前景零偏移 229→0、开启折射 363→0 像素泄漏。描边遮挡应作为折射专用深度契约，见 [记录](2026-11-30-water-refraction-edge.md)。

- **PBRToon 屏幕描边（2026-11-30）**：Outline Pass 复用 `ComputeOutlineCS`，材质 0～1 映射到屏幕短边 0～1%。512 像素短边的近远横竖画幅实测 5～6 像素。见 [记录](2026-11-30-pbrtoon-screen-outline.md)。

- **PBRToon 私有 HLSL（2026-11-30）**：`PBRToonCommon.hlsl` 共用材质布局、顶点和法线，`PBRToonForward.hlsl` 维护微法线与风格化光照。Metal 下六 Pass 编译无消息，9 组离屏 A/B 完全一致。见 [记录](2026-11-30-pbrtoon-private-hlsl.md)。

- **Processor 重接（2026-11-29）**：共享入口跟随用户的新目录布局。LightFunction 接收额外光，PBRFunction 保持通用公式并独立编译，Charlie / Neubelt 绒面瓣归 SheenFunction。见 [记录](2026-11-29-hlsl-processor-reconnect.md)。

- **HLSL 调用入口（2026-11-29）**：当前 Shader、Compute 和 Shader Graph 收口到五个目录聚合入口。独立 PCSS 与追踪验证经聚合入口启用相机资源独立模式。见 [记录](2026-11-29-hlsl-category-consumers.md)。

- **共享 HLSL 分组（2026-11-29）**：28 个成员分入五个目录，根目录同名 HLSL 聚合各组。28 个成员的 meta 保留原 GUID。组入口合用和既有调用方在 Direct3D 12 下通过编译检查，追踪与 ScreenWarp GPU 回归通过。见 [记录](2026-11-29-shared-hlsl-layout.md)。

- **NPR 边缘光（2026-11-29）**：深度偏移入口迁入 `NPRFunction.hlsl`，调用方先引入 URP 深度声明再使用 `RimOffset`。Direct3D 12 上五个 Shader 共 21 次 Pass 编译零错误。见 [记录](2026-11-29-npr-rim-offset.md)。

- **TransformFunction 与屏幕追踪重排（2026-11-29）**：朝向基与 TRS 共库。输入空间由调用方决定，两类约束分别固定 +Z / +Y。Direct3D 12 上 512 组朝向基对照通过，RAY / DDA / HiZ 共 11,859 条改前改后 GPU 记录逐值一致。见 [记录](2026-11-29-transform-and-screen-trace.md)。

- **Plant 逐 quad Billboard（2026-11-24）**：UV1 为中心、UV2 为几何面法线、NORMAL 为资产平滑受光法线。材质可切换 TBN 刚体旋转与原 UV 屏幕拉伸，默认 Half Lambert，可选 Quad Edges。平滑法线能降低 TBN 在相机移动时的亮度跳变，UV 大偏移下仍有跳变。见 [记录](2026-11-24-plant-billboard-lighting.md)。

- **TransparentFeature 单管线（2026-11-23）**：`Special/Renderer/Transparent` 平铺独立入口、相机 Pass、光空间 Pass 和 `TransparentFrameResources`。入口集中 Inspector 配置和调度，RBR 与 SSL 显式消费帧资源。IA 的交互深度合并是独立行为。同一 Metal 会话的旧新版 18 张实景图逐字节相同，230,400 个场景深度像素逐值相同。见 [记录](2026-11-23-transparent-color.md)。

- **TransparentColor 相机空间透明输入（2026-11-23）**：MaskRBR 的透明前 HDR 快照和透明覆盖 RendererList 由 `Special/Renderer/TransparentColor` 提供。以相机帧 `ContextItem` 复用快照，RBR 保留选层和取色策略。Apple M2 / Metal 的 45 项 URP 对照报告与四张 PNG 均逐字节一致，47 项 Shader、10 项 SSC 联动也均通过。`TransparentColorFeature` 已挂到 `PC_Renderer`，RenderScene 双视角的 RBR/SSL 单开和同开均有贡献，启停该公共 Feature 的 6 组画面逐像素一致。见 [记录](2026-11-23-transparent-color.md)。

- **草片非线性弯曲（2026-12-01）**：`Segments` 限制为 1–10。`GrassDisplace` 以缩放前的局部 Y 计算悬臂梁弯曲权重 `0.5*t*t*(3-t)`，风场、旧偏移与踩踏共用。GPU 验证了 11 排顶点的位移及对纹理 UV 的独立性。见 [记录](2026-12-01-grass-bending.md)。

- **草片分段与宽高（2026-12-01）**：`GrassChunkManager` 的 `Segments` 沿高度切分，默认 1 段，N 段由 `2(N+1)` 顶点和 `2N` 三角形组成。`Size` 按米设置宽高，高度笔刷只影响 Y 轴。两个 Demo 的 1 段及 4 段离屏绘制均通过，旧场景统一尺寸倍率迁移已验证。见 [记录](2026-12-01-grass-segments.md)。

- **程序化 Quad 草（2026-12-01）**：`GrassChunkManager` 在内存生成并复用一张直立的 0.2 × 0.2 m Quad，替换 FBX 十字网格及其 X 轴旋转修正。两个 Demo 和构建脚本均已迁移。Metal 离屏验证每株提交 6 个索引，剔除与高度笔刷回归通过。见 [记录](2026-12-01-grass-procedural-quad.md)。

- **草 billboard（2026-11-22）**：`GrassWind.shader` 在顶点阶段用 `BillboardBasisWS`（`Special/HLSL/TBN.hlsl`）按实例根部构建世界空间轴向 billboard，up 取地形法线，`_Billboard` 混合固定朝向与正对相机；实例矩阵不再烘焙地形对齐，逐实例包围盒改为旋转不变量。4 Pass 编译通过；demo 场景已重建并补回 `PC_Renderer` 丢失的 `GrassRenderFeature`，A/B 渲染 489,461 像素变化；FBX 暂保留十字面片，抖动 / 钳制 / 俯视适配未做。见 [记录](2026-11-22-grass-billboard.md)。

- **Water ComputeFoam 重做（2026-11-22）**：移除 fake `coord` 与 `_Time` 项，改为波场驱动的三层边缘泡沫：`waveHeight` 推动边界、`waveFoam`/坡度调外层强度与破碎、层距随波高变化；`_FoamScale` = 空间尺度，`_FoamIntensity` = 总强度（0 = 关闭）。两材质各 2 Pass 编译 0 消息；视觉未验。见 [记录](2026-11-22-water-foam-redesign.md)。

- **Wave 场说明（2026-11-22）**：新增 `Scripts/FieldManager/Wave/README.md`，覆盖输出契约、每帧管线、Phillips/色散/choppy/IFFT 数学、Provider 参数与调律、验证基线与约束；`FieldManager/README.md` 与 `Water.md` 增加链接。按用户要求删除 Water 专属 `WaterTuning.md`（trash 留底）。见 [记录](2026-11-22-wave-field-readme.md)。

- **Water 泡沫/焦散参数化（2026-11-22）**：`Water.shader` 最终暴露 `_FoamScale`（多层泡沫层频率）与 `_CausticsScale`（eps 基础值，0=关闭）；`ComputeEdgeFoam` 的衰减直接用 `_FoamIntensity`。两个材质各 2 Pass 编译 0 消息；材质旧值 `_CausticsScale=0.002` 会生效。见 [记录](2026-11-22-water-tuning-params.md)。

- **Wave FFT 频率映射与 choppy IFFT 修复（2026-11-22）**：`_choppyScale` 此前无效——`RunPrepareChoppy` 缺 IFFT，且 `Ht` 实数使 choppy 谱实部为 0，而 `MergeOutput` 只读 `.r`；同时 `IFFT2D` 的 DIT 蝶形缺位反转、中心频谱缺 fftshift。修复：加载按 bit-reverse 取谱、输出乘 `(-1)^index`、`RunPrepareChoppy` 补 `RunIFFT()`。回读 choppy X/Z rms 0.1078/0.0743（原 ≈0），高度相邻相关 0.0151→0.9824；脉冲与 A/B 均通过。第 3 步（重标定 / 波峰泡沫）未做。见 [记录](2026-11-22-wave-fft-choppy-fix.md)。

- **RampBaker 色带工具（2026-11-21）**：`Scripts/RampBaker/` 新增 `ColorRampAsset`（任意 stop + Linear/Constant/Ease + LinearRGB/SrgbHSV/Spiral）与静态 `RampBaker.Bake`，输出 `256×1 RGBAHalf linear` 色带纹理；`Tools/Color Ramp Baker...` 窗口负责编辑、Bake/Load/Save 与预览。烘焙数值（三段线性、Spiral 正向、HSV 最短弧、Constant/Ease、空/单 stop）与 `CopySerialized` 纹理复制均通过；2026-11-22 已接入 `ColorfulSphere`（`Use Ramp Map`，优先级 Ramp > Spiral > Lerp），四组合 0 消息；窗口 GUI 与采样画面未验。见 [记录](2026-11-21-rampbaker.md)。

- **ColorfulSphere 螺旋色相插值（2026-11-21）**：`Special/HLSL/HSV.hlsl` 新增 `HSVSpiralLerp`（有向弧 + 额外整圈，默认 turns=1，近中性端借用色相）；新增 `Render/ColorfulSphere` 单 Pass 演示，半兰伯特 1→0 驱动，颜色在 sRGB 编码空间做色盘插值后转回线性；`Use Spiral`（`_SPIRAL_ON`）可切换螺旋 / 普通 lerp；`Use Ramp Map`（`_RAMP_MAP_ON`）优先采样 RampBaker 色带。`CompilePass` Forward 四组合 0 消息，画面未验。另：本机 `python3` 是 Windows Store 占位符（exit 49），CLI 必须用 `python`；`.claude/settings.json` 已补 `Bash(python *)`。见 [记录](2026-11-21-colorfulsphere-spiral.md)。

- **ColoredGround 地面接收 Shader（2026-11-21）**：在 `ColorfulWindow/` 新增 `Render/ColoredGround`，四 Pass 标准骨架（Forward / DepthOnly / DepthNormalsOnly / ShadowCaster）；Forward 为主光阴影 × `TransparentShadow_Transmission(positionWS)`，环境光 `SampleSH`，仅主光。`ShaderUtil.CompilePass` 4 Pass + 关键变体 0 消息；`PC_Renderer` + `TransparentShadowFeature` 离屏实拍地面彩斑。诊断：`FindObjectsByType` 不枚举 `NewPreviewScene()` 的 Renderer，预览取像需借打开场景 Layer 8 玻璃作包围盒锚点。见 [记录](2026-11-21-coloredground-shader.md)。

- **MaskRBR 彩色透明来源（2026-11-20）**：`Sky` 只收露出的天空，扣除透明轮廓；`Objects` 只收 Layer Mask 选择的不透明和透明轮廓。天空和不透明源取透明前快照，透明源取混合后的相机色。最终合成最早在 AfterRenderingTransparents。Metal 的 Shader、实际 URP、SSC 遮光分别通过 47、45、10 项。见 [记录](2026-11-20-maskrbr-camera-color.md)。

- **ColorfulWindow 的 Metal 穿墙光（2026-11-19）**：SSL 用 `_CameraDepthTexture` 重建体积光步进终点，`ConfigureInput(Depth)` 请求 URP 生成深度。SSL Unsafe Pass 已补上 `UseTexture(cameraDepth, AccessFlags.Read)`，深度无效时跳过。Apple M2 实际项目编译通过，室外相机先渲染和室内切室外的两张 SSL 输出均与修复对照一致。原版结果随前序渲染变化。见 [记录](2026-11-19-colorfulwindow-metal-depth.md)。

- **TransparentShadow 改名与透明玻璃接入（2026-11-20）**：`Special/Renderer/ColoredShadow/` → `TransparentShadow/`，类 `TransparentShadowFeature`、函数 `TransparentShadow_Transmission`、全局 `_TransparentShadow*`、Shader Tag `TransparentShadow` 全量改名，`.meta` GUID 不变。玻璃层由 Feature 的 `layerMask` 按索引直接指定，使用者手动对齐到 `TransparentWithShadow`（当前 Layer 8），不做名字解析；`layerMask` 与 `passEvent` 同放 `Event` 组，掩码为 0 时 Warn 一次。`PC_Renderer` 的 Opaque/Transparent 掩码按要求保持默认 247 不动，该层要正常显示需按 URP 常规设置放行 Renderer 掩码与相机 Culling Mask。测试玻璃 `ColoredGlass.shader` 可见 Pass 改为普通透明队列（Blend + `ZWrite Off` + 正常排序），`TransparentShadow` Pass 仍输出 RGB 透射 + A 深度。普通玻璃必须带 `TransparentShadow` Pass 才能进透射图。`ProjectSettings/TagManager.asset` 的层名需手改（未入库、写保护）。演示已收敛到主管线：`RenderScene.unity` 的 Layer 8 `Plane (8)` + `PC_Renderer`（`TransparentShadowFeature` + `SSLFeature`），独立 `ColorfulWindowTest*` 场景与测试 Renderer 已删除。见 [记录](2026-11-20-transparent-shadow-rename.md)。

- **彩窗光空间彩色透射图（2026-11-15）**：主光 Cookie + 单窗平面 mask 退役，改为 `ColoredShadowFeature`：BeforeRenderingOpaques 收集 Layer 玻璃 Renderer，从主光视角渲染 RGB 透射 + 归一化深度到光空间 RT；地面/SSL 用 `ColoredShadow_Transmission(positionWS)` 做深度比较，玻璃前/无玻璃回白、玻璃后取玻璃色。玻璃材质提供 `LightMode="ColoredShadow"` Pass；测试 Renderer index 2 同时挂 ColoredShadow + SSL。SSL 保持单模式 HG Light、固定 `/32` 质量归一化、阴影为 0 跳过、相位每像素一次。彩色图是纯颜色 RT（`DepthBits.None`），A=原始光空间 z，没有光源相机，reversed-Z 不参与；自定义 clip 在 D3D 下需要接收端按 `UNITY_UV_STARTS_AT_TOP` 翻 Y，否则深度梯度上下翻（一半漏光/一半近处无光）。当前单层、相机 culling 与 1024² RT 限制；生产地面未接入；旧 Cookie 资产已于 2026-11-19 删除，彩色透射图 Feature 已提升到 `Special/Renderer/ColoredShadow/`。当时主干缺少 `InteractionProcessor.cs`，Sand/Snow 曾临时移到 `~` 目录绕过；2026-11-17 合并后已恢复活动目录。见 [记录](2026-11-15-colorfulwindow-cookie.md)。

- **TerrainManager 最小核心重建（2026-11-09）**：地形拆成数据层 + 渲染层，先只做默认单块网格。`TerrainGrid` 高度存顶点、地表层存格；每格沿 `(0,0)→(1,1)` 对角线剖分，`TrySample` 与 `TerrainMeshBuilder` 必须共用同一剖分。`TerrainSnapshot` 用递增 `Version` 发布，`TerrainManager` 事务式生成并释放；`Flat` / `Noise` 提供者只写数据。旧的 Voronoi/道路/内容分发体系与 `TerrainType/`、`Legacy~/` 已于 2026-11-11 整体删除，`AlgorithmScene`/`CityScene` 一并移除，现存结构只剩 `Data/` + `TerrainGenerator/` + `TerrainRenderer/`。验证：`Validation~/TerrainCoreChecks.cs` 全通过，Play Mode 截图可见 Grass/Sand/Rock 色块。截图前须 `Application.runInBackground = true`，否则编辑器失焦不跑帧、文件不写。见 [记录](2026-11-09-terrain-core-rebuild.md)。

- **交互系统多子集化（2026-11-06）**：`InteractionManager/` 改为按 `InteractionKey` 注册的插件结构（与 FieldManager 同构）：Manager 只提供共享 `_InteractionOriginTex` / 正交矩阵 / 交互域并按 `InteractionOrder` 驱动，各 Processor 自管输出 RT；重复键拒绝、单活动 Manager 保护。新增 `grass` / `snow` / `sand` 三个子集（压弯回弹 / 踩印回填 / 带符号高度侧向塌落），共用同一相机与跟随探针；`InteractionSurfacesDemo.unity` 用三块相邻 12×12 地面验证。`InteractionProcessor` 必须带 `[ExecuteAlways]`，否则编辑器加载场景不触发 `OnEnable`，预览为空。浮点纹理全部配 `_Interaction*Valid`。排查「捕获全 0」前先确认编辑器没卡死——卡死时连 `Graphics.Blit` 的读回都是 0。**域吸附 + 位姿时序（2026-11-06 修）**：痕迹抖动来自「整数重投影吃掉亚纹素位移」+「捕获位姿比 delta 位姿早一步」；域中心吸附到 `texel = areaSize/resolution` 网格后 delta 恒为整数纹素，`SyncMatrices() → RenderOrigin() → Tick()` 统一时序，交互相机组件的 `enabled` 关掉只走 `SubmitRenderRequest`（禁用相机照样出图）；水面 Demo 因 `_followTarget` 为空、域静态而看不出此病。**域边界淡出统一一条，且在数据里做**：`Shaders/InteractionDomainEdge.hlsl` 的 `INTERACTION_DOMAIN_FADE 0.08`（占 RT 边长），两个动作——①窗口乘在**输入**（接触深度/冲量）上，痕迹自带 20 纹素渐变；②`InteractionDomainAbsorb` 按**域位移**（不是时间）吸收已存的痕迹，域不动时恒为 1，穿过整条带约 e^-6。水面上再加按时间的海绵带 `exp(-_Sponge(1-w))`（波必须真耗能，否则撞 0 墙反射）。横向搬运（沙的休止角塌落、雪的蠕变）在带内关掉（速率 × window，扩散摊平会把边界抬起，实测沙 1.32% → 0.23%、雪漏乘时 1.11% → 0.11%）。**三条错路都实测过**：每步乘窗口 → 软边随时间变硬（雪静置 3 s 台阶 11%→48%）；「读时除、写时乘」往返 → 淡出只是显示遮罩，域扫回来露出 **97.5%** 硬断口；`pow(window, RATE*dt)` → 印记追不上，最外圈残留 28%。自查 `Validation~/CheckDomainFade.cs` / `CheckTraceSeam.cs`（域扫出再走回，找行内最大台阶与尾端渐变宽度）/ `CheckWaterFade.cs`。**改完 C# 必须 `unityctl asset refresh` 再测**：只 import `.compute` 时处理器还跑旧产物，新 uniform 恒为 0，淡出等于没开。**雪 / 沙材料动力学（2026-11-06）**：判据是材料能不能承载侧向位移 —— 沙不可压实，体积只能被挤到旁边，所以「挖坑 + 坑沿堆脊（`boxAvg5x5(press) − press`）+ 休止角塌落（`tanθ·texel/_surfaceScale`，纯 gather 对称交换）+ 乘性回平」；雪可压实，只「向下压实 + 蠕变摊圆坑壁 + 乘性沉降」，没有脊。痕迹消失一律用 `h *= exp(−k·dt)`（线性回填会把坑底磨平、形状失真）。**两个 `min/max` 守卫少一个就抹掉痕迹**：`if (press > 0) h = min(h, −press)`（抬离时 press==0，无条件 min 把坑沿正值全压成 0，脊 2 s 内消失）；`if (rim > 0 && h >= −press) h = max(h, rim)`（无条件 max 把负的坑 max 成 0；只加 `rim > 0` 也会把身后的旧沟换成一点正堆脊，−0.70 → −0.02）。抬离后坑沿掉到 0 以下（−0.05）是**物理正确**的坑壁内塌，量脊要取带符号最大值、不能取 `|v|`。自查 `Validation~/CheckSurfaceDynamics.cs`。**地面改为法线互动（2026-11-09）**：`SnowGround` / `SandGround` 的 Forward `Vert` 不再写 `positionWS`、不采样高度场，形状只由 `Frag` 的坡度法线（仍乘 `_DepthScale`，坡角不变）与明暗表达；`_DepthScale` 语义变成「假设真的位移了这么多米」，`_surfaceScale` 应与之一致。好处是痕迹解析度不再被网格细分绑死、可见面与 `DepthOnly` 参照面不再差一个位移；代价是正俯视 + 顶光几乎看不出（mean|Δ| 0.0012），要方向光和斜视角。自查 `Validation~/CheckNormalOnlyGround.cs`（编译 + 静态 Vert 检查 + 空场/踩一脚渲染差分；注意自拍图时藏探针会让捕获相机也拍不到它，`Step()` 期间必须可见）。**再叠视差遮蔽映射（2026-11-09）**：`Shaders/InteractionParallax.hlsl`，`_ParallaxSteps` 开关（0 = 关、默认 8）。平面表面 ⇒ TBN 就是世界 XZ；正交捕获的 `_InteractionOrthoP·_InteractionOrthoV` 对方向向量仿射 ⇒ 世界步长直接换 uv；12 m/256 纹素 + 0.22–0.32 m 深度 ⇒ 8 步收敛（8 vs 16 mean|Δ| 0.0001）。只做平面以下那一半（沙 `saturate(-h)`、雪 `saturate(h)`），坑沿的脊在平面之上表达不出来、仍归法线；不动顶点不动深度，轮廓不随视差移动。自查 `Validation~/CheckParallaxGround.cs`。**保存 `InteractionSurfacesDemo.unity` 会把运行时状态写死**（探针位置、正交相机位置/尺寸、`_areaSize`、内部 origin RT）：一次保存把 `_areaSize` 12→20 就让 `CheckTraceSeam` 在 uv≈0.600 稳定断成硬台阶、`CheckSurfaceDynamics` 一起变红；保存后先 `git diff`，只该有真想改的那一行。见 [记录](2026-11-06-interaction-multisubset.md)。

- **FieldManager 插件化与 Wave 归并（2026-11-05，2026-11-06 更新）**：Field 改为按 `FieldKey` 注册的插件结构（`FieldOrder` 排序、重复 Producer 拒绝并禁用），删除 `FieldKind` 枚举；`IFieldBindings` 统一键/属性 ID/中性回退，`BindCompute` 通用化。FFT 从 `Shaders/Render/Water/FFT` 迁入 `FieldManager/Wave/`，取消抽象基类后直接改名 `WaveFieldProvider`，compute 改名 `WaveField.compute`，GUID 全保留。三级 cascade 增加独立方向集中度（默认 3 / 1.6 / 0.7），中小尺度改为交叉风浪以打破平行波峰，并按方向积分能量归一化。新增 `Validation~/FieldChecks.cs`，Grass 场景 10/10、RenderScene 9 通过 + 1 跳过。见 [记录](2026-11-05-field-plugin-architecture.md)。

- **水体互动 Demo 与整链验证（2026-11-04，接 `Render/Water` 于 11-05）**：`InteractionManager/WaterInteractionDemo.unity` 落地「正交相机 + `IA_Renderer` + Manager + Compute」全链路，可叠加加载。**11-05 更新**：水面板换成真正的 `Render/Water`（`Shaders/InteractionField.hlsl` 供位移与法线，Domain/Frag 各一个挂点），FFT 波浪走 `FieldManager`；交互物体简化为「一个物体两个 Pass」（`LightMode=InteractionCapture` 只被 Feature 命中）。新增三个坑：`WaveFieldProvider` 初始化失败会自我 `enabled=false` 且**不报错**（看 `_WaveFieldValid`）、水面下没有几何体时焦散 `sceneDepDf` 飞掉整屏爆白（Demo 加 `SeaBed` + 四面墙）、`CreatePrimitive(Plane)` 只设 yaw 仍是躺平平板（立墙用 `FromToRotation(up, inward)`）。验证：探针移开后凹陷质心跟随 `(63.5,89.5)`，洋红背景测试 0.00% 说明四边遮挡成立；`BuildWaterInteractionDemo.cs` 现在能在场景已打开的情况下就地重建（`SaveScene` 不能覆盖已加载场景 / 唯一场景不能 `CloseScene` / 有未命名场景时不能 `NewScene(Additive)` 三条限制的规避顺序）。交互涟漪的可视信号主要来自 `_InteractionNormalStrength`（2.5），焦散降到 0.25。见 [记录](2026-11-04-water-interaction-demo.md)。**11-05 下午**：物体交互改为只认穿透深度的**帧间差值**（静止不扰动水面，输出钳位 ±1——捕获深度是二值盘，不钳位会累积到 ±6），新增 `_Viscosity`（速度阻尼，稠而不短）。**11-05 晚**：参数收敛到四个（`_WaveSpeed`/`_Damping`/`_ObjectForce`/`_Viscosity`，删掉 `_Smoothing`/`_StaticPress`）。修掉「静止物体水面抽搐」的两个真因：编辑模式 `[ExecuteAlways].Update` 与 `EditorTick` 双重驱动（不渲染就 Process → 正负冲量交替）、以及 `Initialize` 后首帧 `_InteractionOriginPrevTex` 为空导致 `delta=1` 的假凹陷（`_primed` 首帧只记录）；`Tick` 不再清空 originRT，`Process` 每帧重绑纹理（compute 重导入后绑定静默失效的老坑一并消失）。验证：静止/双驱动各 120 帧全零，拖动仍有 ±1，实机编辑模式 5 s 内单调衰减到 4e-5。**11-05 深夜「左右过冲、上下没反应」的根因链**：① `DrawingSettings` 的 `ForwardTags` 是**靠后的 Tag 优先**（与文档相反），`InteractionCapture` 排在最前时互动物体永远命中 `UniversalForward`，捕获 RT 存的是 `_BaseColor` 而非穿透深度 → 二值圆盘；② 正交相机（near = -10）用 `LinearEyeDepth` 会恒解到远裁剪面，须按 `_ProjectionParams.y/z` 线性换算；③ 水线在深度图上是硬边（0 → 0.5 m 一步跳），横向 0.03 m 就让 `delta` 到 0.7、与速度无关，纵向只有 0.03 量级 → Compute 里 `kMaxDelta = 0.03` 封顶后横纵拉平（横向 1.5 m/15 帧 1.00→0.36，纵向 0.7 m/15 帧 0.62→0.50）。另记三个诊断陷阱：shader 编译失败继续用旧二进制且不报错（改完先 `logs -l error`，读数反常地「好看」多半是旧版本）、`Shader.GetGlobalTexture` 重初始化后可能仍指向旧 RT（反射读 Processor 的 `_waterTex`）、`DepthReference` 在保存的场景里是 `m_IsActive: 0`（`GameObject.Find` 找不到未激活对象）。**11-05 深夜**：参照面改用水面自身的无位移 `DepthOnly` Pass（`TransparentDepthMergeFeature` 在 `AfterRenderingOpaques` 合进 `_CameraDepthTexture`；`IA_Renderer` 的 `CopyDepthMode` 必须从 1 改成 2 = ForcePrepass，否则是 `R32_SFloat` 颜色拷贝、挂深度附件直接抛错），`DepthReference` 已从场景和重建脚本删除，`WaterSurface` 移到 layer 6、主相机 `cullingMask = -1`；同轮把模块 `Renderer/InteractionCapture/` 改名 `Renderer/Custom/`、`InteractionCaptureFeature` → `CustomFeature`（类名必须和文件名一起改，`Validation~/` 没有 `.meta`）；**2026-11-19 已拆回**：互动实现迁回 `Renderer/InteractionCapture/`，`Custom/` 恢复通用能力。**11-06**：`_waveSpeed`/`_damping`/`_viscosity`/`_objectForce` 收敛成单个美术参数 `_clarity`（0 浑浊 → 1 清澈，0.5 = 原手调那组），衰减改成每秒速率 `pow(1−d, dt)`（旧实现按帧乘，帧率越高死得越快）；衰减/粘稠度用几何插值。检修时注意：`Sample()` 类读回很贵，脚本超时往往是「编辑器主线程被别处编译错误卡住」而不是帧数太多。**11-06 续**：`_clarity` 拉满仍觉得慢，根因是传播速度 `√c × (面积/分辨率) × 步进频率` 的天花板——`c` 受 CFL 限 0.25，清澈端 0.22 已用掉 88%，30 Hz 下只有 0.55 m/s（跨 10 m 要 18 s）。改成按 clarity 拆子步跑 30→120 步/s，实测 13→54 px/s（2.12 m/s），且与帧率无关；三个「每步」系数（`_Damping` / `_Viscosity` / 边界淡出）都必须按子步长折算，漏掉粘稠度会让波「一动就没了」。同时 `EditorTick` 从频率限流改成固定 1/30 s 累加器。**11-06 再续**：物体强弱与水体参数解耦——`_ObjectForce` 恒 1，改由物体材质 `InteractorObject._Intensity`（缩放捕获的穿透深度）控制，每个物体一份；实测有效区间只有 **0.05–0.45**（捕获 `saturate` 0..1 + 输出 `clamp ±1` + 横划边沿的 `kMaxDelta 0.03` 削顶），材质默认值已从 1 改成 0.4。**11-13 Water 材质本身改为界面 BSDF + 单步体积散射**：`L_out = F·L_reflection + (1-F)·L_water`，`L_water = L_bg·exp(-σ_t·pathLen) + L_inScatter`；删掉 `_Alpha` 与「用 `_baseColor` 假装深度」，深度感只由 `_Extinction`(m⁻¹) 与屏幕深度反推的 `pathLen` 产生，反射/透射共用同一个 Fresnel（水 F0 ≈ 0.0204）。水体用单步是刻意的：常系数均匀介质可解析积分，放弃的是光路遮挡与体积阴影（那才需要 SSC 式多步）。两个静默陷阱：`_CausticsScale = 0`（默认值）会让焦散 `confidence` 除零成褐色团块，已用 `max(scale, 1e-4)` 兜底；`_FoamIntensity = 0` 不是关泡沫而是开满（`exp(-edge·0·10)=1`），关它要设黑 `_FoamColor`。**第三个坑：环境反射钻到地平线以下**——镜面反射仰角 `R.y = sin(θ − 2α)`，掠射时波面倾角轻松吃掉视线仰角，浪背采到 cubemap 的地面半球（天空盒灰 / HDRI 沙土色）；`reflectDir.y = max(..., 0.05)` 夹到地平线上方即解，水平方位不变所以波峰仍打散天空渐变。另记：**改 `.hlsl` 不强制 `AssetDatabase.ImportAsset(..., ForceUpdate)` 时 Unity 继续用旧着色器二进制**，无编译信息、画面不变（改成纯洋红都不出现）。空场景判据全过（F 0.0203→0.115→0.347、1 m vs 5 m 水底色、红通道先衰减、前景不泄漏）。**11-16 薄水无色**：纯加性单步散射做不出浅水色——0.2 m 处单次散射只 2.6%，`T≈0.97`，在亮沙底上加这点量完全看不出；旧版有颜色是因为 `_Alpha=0.85` 与深度无关。改成覆盖率混合 `L = bg·T·(1-C) + body·C`、`C = 1 - exp(-pathLen·_ScatterDensity)`（默认 2，1 m 处 C≈0.86，对齐旧 `_Alpha=0.85`）后薄水才起色：0.2 m 从 (0.949,0.867,0.729) → (0.792,0.725,0.612)，5 m 从 (0.447,0.761,0.737) → (0.071,0.302,0.380)。代价是俯视时朝阳/背光变得一样（`refrDir` 接近竖直，HG 相函数方位角 ±180° 对称），方向感只剩掠射高光。`_baseColorA` 随之从“反照率”变成“浅水时看到的水体色”，默认深藏青会把薄水压暗，做明亮浅滩要提到 (0.15,0.50,0.55) 量级。另：0.1 m 读纯黑不是体积问题，是边缘泡沫 `exp(-d·_FoamIntensity·10)≈0.6` 叠加黑色 `_FoamColor` 盖住了画面。未解：`WaterInteractionDemo` 的 `_CameraDepthTexture` 读到水面自身（`sceneDepDf≈0`），已排除全部 Feature / 交互相机 / 相机设置 / LightMode 改名 / 跨相机泄漏，旧 shader 同样如此。见 [记录](2026-11-13-water-brdf-refactor.md)。

- **CustomRenderer → 自录 Feature（2026-11-04；2026-11-19 拆为 InteractionCapture）**：URP 17 只在 `Setup(ScriptableRenderContext, ref RenderingData)` 调自定义 Renderer 的记账逻辑，而该重写在 RenderGraph 路径下不执行、`OnRecordRenderGraph` 又是 `internal`；工程里兼容宏有定义但 `RenderGraphSettings` 开关为关，所以旧 Renderer 的深度全局从未产生。迁移为「URP 层掩码全空的专用 `UniversalRendererData` + 自录 Depth/Normal/Color 的 Feature」；不全局开兼容模式，否则只实现 RG 的十几个后处理 Feature 会静默失效。静默坑：Skybox 污染 RFloat RT、`AccessFlags.Write` 不等于清屏、全局纹理要 `SetGlobalTextureAfterPass` + `UseGlobalTexture` 成对、Overlay 相机不能接管。冒烟测试有/无 Feature 的 RT 最大 R 为 1.0 / 0.0。脚本现为 `InteractionCapture/Validation~/InteractionCaptureSmokeTest.cs`。见 [记录](2026-11-04-customrenderer-to-feature.md)。

- **Renderer 模块还原与拆分（2026-11-19）**：`Custom/` 恢复为通用可配置的 depth / normal / color 捕获基线（未挂 Renderer）；互动实现迁至 `InteractionCapture/`（`InteractionCaptureFeature`，GUID `481ca827…` 保留，`IA_Renderer` 仅改 `m_EditorClassIdentifier` 与显示名，互动深度全局改为 `_InteractionDepthTexture`）；`ColoredShadow/` 从 `TransparentDepth/` 提升为同级模块（GUID 与 `ColorfulWindowTestRenderer` 引用不变）。旧 Cookie 资产 `StainedGlassCookie.asset` / `ColorfulWindowLight.cs` 删除，进 `.mcp/trash` 可 restore。见 [记录](2026-11-19-renderer-module-restructure.md)。

- **SSGI 历史纹理生命周期（2026-11-03）**：历史 RT 采用 HideAndDontSave 与 RTHandle 所有权；双缓冲底层纹理失效时重建对应历史。Editor 可控纹理失效、通道隔离与 RenderGraph 导入探针通过；真实切场景复测待确认。见 [记录](2026-11-03-ssgi-history-lifetime.md)。

- **独立草区块模板（2026-11-04）**：`Assets/Mine/Scripts/GrassManager/` 使用单块 100×100 演示地形和可调逻辑地块，草缓存相机周围最多 3×3 块，按 Main Camera 视锥及一个地块边长的水平半径剔除；Demo 数据统一 Grass，支持网格基础旋转和 Scene 手绘草高。2026-11-09 起改为由 `TerrainManager` 供地形，见 [TerrainManager 接入](2026-11-09-terrain-grass-integration.md)。2026-11-04 起 Demo 接入 FieldManager 共享风场，使用 `Grass/GrassWind.shader` 取代旧草材质，草模型与贴图也已迁入 `Grass/`；2026-11-06 旧 `Shaders/Render/SimpleGrass/` 与 `Assets/Editor/GrassGeneratorEditor.cs` 经引用检查后整体退役（仅在 `.mcp/trash/` 留底）。**2026-11-11 草改由管线内绘制**：`GrassChunkManager` 每帧只填 `GrassDrawRequests`，`GrassRenderFeature`（必须挂在 `PC_Renderer.asset` 上，否则草完全不显示）在 `AfterRenderingPrePasses` / `AfterRenderingOpaques` 下发 `cmd.DrawMeshInstancedIndirect`，草因此进入深度 / 法线 prepass；见 [记录](2026-11-11-grass-terrain-depth-normals.md)。见 [记录](2026-11-03-grass-manager-template.md)。

- **FieldManager 编辑模式刷新（2026-11-04）**：`[ExecuteAlways]` 的 FieldManager/WindSource 在编辑器空闲时不跑 Update，Inspector 改 Velocity/Radius 不会重新分发风场纹理，表现为“面板参数无效”；已用 OnValidate 强制 UpdateFields + RepaintAllViews。另修 `WindField.compute` 用瞬时速度乘运行时间导致漂移随时间线性加速。见 [记录](2026-11-04-fieldmanager-edit-mode-refresh.md)。

- **统一风场契约（2026-11-04）**：风场只发布 m/s 速度，不做位移与幅度钳制；响应系数和上限属于消费者。已删除 README 的 Rain/Plant 专属契约，移除 `Plant.shader` 的预算限幅，并整体删除局部风源 `WindSource`。力/速拆分后阵风又改为空间行波（`_gustSpeed` + `_gustLength`，固定点频率 = 速度/波长），三层分别是均匀基础、行波阵风、滚动湍流；竖直风由水平散度导出（`_verticalScale`），只有阵风有散度，草叶随机升降。见 [记录](2026-11-04-unified-wind-contract.md)。

- **后处理 Event 面板（2026-11-02）**：所有后处理 Feature 的 `Settings` 在 `Debug` 前加 `[Header("Event")] passEvent`，默认值等于改造前硬编码事件，`AddRenderPasses` 每帧覆盖后再入队；PCSS/POSS 的投射 Pass 仍固定在 `AfterRenderingShadows`，SSGI 三模块共用一个事件（按模块拆分已因时域滤波与 HiZ 双双分裂回退）。**2026-11-20 补**：MaskBlur / MaskRBR 把 `layerMask` 并入 `Event` 组与 `passEvent` 并列（空间范围 × 帧内时机），`layerMask == 0` 时警告一次；MaskRBR 的 `source = Sky` 会强制置零层掩码但仍记录空对象遮罩 Pass。模板与 parameter-panel 规范已同步。见 [记录](2026-11-02-postprocess-event.md)。

- **透明深度合并（2026-11-01）**：`TransparentDepthMergeFeature` 在 `AfterRenderingOpaques` 把透明队列 depth-only 重绘进 URP 的 `_CameraDepthTexture` 拷贝（绑成深度附件 + 强制 ZWrite），相机深度附件不动、彩色输出逐像素不变；已挂 `PC_Renderer`。三个静默失败点：`RendererListParams` 必须 `isPassTagName = false`、Unlit 只匹配 `SRPDefaultUnlit`、`ConfigureInput(Depth)` 才能保证拷贝提前于本 pass。见 [记录](2026-11-01-transparent-depth-merge.md)。

- **渲染管线归并（2026-11-01）**：`Scripts/CustomRenderer`、`Special/Rendering/{Mask,ScreenSpaceTrace}` 合并为 `Special/Renderer/` 三子目录；`Special/UniversalFunction/PreparationRenderer` 删除（三个类自带 `[Obsolete]` 指向 CustomRenderer，且无 GUID 引用），`.meta` 成对搬移故 `IA_Renderer` / `PC_Renderer` 引用不变。命名空间不动。**移动后必须同步写死路径**：SSGI 三份 Validation、两份模块 Validation、`RayStepFunction.hlsl` 注释与相关 README。`cli.py move` 不支持目录（`[Errno 13]`），目录用 `mv` + `.meta`。见 [记录](2026-11-01-renderer-consolidation.md)。

- **SSGI 统一 Trace（2026-10-30）**：统一入口的 DDA / Ray / HiZ 与深度金字塔资源移至顶层并同步两路；同帧 HiZ 共用金字塔，旧值以 Diffuse 迁移。2026-10-28 在线试验与共享探针通过；2026-10-30 Editor 全量回归通过（92 组 / 1,153,512 断言 + 5 负控），动态画质待验。见 [记录](2026-10-30-ssgi-shared-trace.md)。

- **HiZ 像素步幅（2026-10-30）**：旧实现把 DDA 单位（屏幕 `L/maxSteps` 像素）当 1 像素再乘 `2^mip`，每步只覆盖 `maxSteps/L` 路径，是漏打的根因。改为按像素前进 `2^mip`、`parentEnd` 细分到 mip 0、预算 `2 × maxSteps`、零投影回退 DDA。GPU 与新参考模型一致（库 39 组 / 88,826；SSGI 92 组 / 1,153,512）；**不等于画面漏打减少**，仍需人工看。见 [记录](2026-10-30-hiz-pixel-stride.md)。

- **PBRFunction 拆分与代表模型（2026-10-30）**：毛发段拆为 `Special/HLSL/HairFunction.hlsl`，PBRFunction 升为 PBR 家族入口，聚合 HairFunction 与 FabricFunction（「零兄弟 include」的唯一例外，已同步知识库与技能模板）；同时补入 Oren-Nayar / Minnaert / Ashikhmin-Shirley / Wrap 漫射，Blinn-Phong / Beckmann / GTR1 / Charlie 分布，Smith 高度相关 / Kelemen / Neubelt 可见性，F90 菲涅耳与 Sheen 组合。Charlie 取感知粗糙度、其余 D 取 `roughness²`，是刻意保留的语义分叉。见 [记录](2026-10-30-pbrfunction-models-split.md)。

- **织物层（2026-10-30）**：织物 BSDF 已是 PBRToon 的 `ENABLE_FABRIC` 分支，独立 `Render/Fabric` 退役；Frag 切成「本体层 / 织物层 / 表面层」三段，合成在 `Special/HLSL/FabricFunction.hlsl`（`Fabric_ShadeLayer` 一次调用），只留织物色/覆盖度/绒面三个参数加 LUT。**Rg 只能是反射率 `baseColor·(1−metallic)`，不能是风格化后的最终色**（第一版拿着色结果当 Rg 被用户否掉）；rim/specular 被 `eff` 压住是按能量流的有意决定（本体层的光流进织物层），不是近似。Baker 已按生产工具标准规范化（固定路径 + Bake/Load/Save + 所有权 + 原位保存）。六条工具坑（shader 与 Editor 脚本外部写盘都要 ForceUpdate 重导入、`DisplayDialog` 原生模态顶死桥、`_CameraOpaqueTexture` 取不到、附加光为 PerVertex、close 的 verify 永远 MISS）与两条建模结论（SGGX 球面竖带、标量 K/S 需给透射补偏色）见 [记录](2026-10-30-fabric-km-sggx.md)。演示场景已删，只留 `Fabric.mat` 参考材质与 `FabricLut.asset`，验证图在 `Validation~/2026-10-30-pbrtoon-fabric/`。

- **Diffuse HiZ 实验（2026-10-28）**：默认 DDA，实验开关复用公共金字塔与追踪；不支持布局回退、切换只失效 Diffuse 历史。真实相机三档与粗层负控通过；M2 Metal 1080p High 隔离克隆三轮同步墙钟较低约 25–41%，其余尺寸波动大未分辨，画质仍需人工看运动场景。见 [记录](2026-10-28-diffuse-hiz.md)。

- **SSGI 快路径（2026-10-27）**：AO 历史按参数独立失效；零时缓不写历史但采样继续，三路全关不入队并使该相机历史失效；Diffuse 跨射线共享追踪准备。94 组及五个负控制通过，Metal A/B 波动大未分辨性能收益；见 [记录](2026-10-27-ssgi-fast-paths.md)。

- **SDF 逐轴归一化（2026-10-23 当前）**：Box / Square 先按每轴半尺寸归一化坐标，再取 `saturate(1-max(abs(q)))`；长短轴各自半程均为0.5，覆盖此前“除最短半尺寸”的约定。该阶段SSC用Box、Y置0只羽化XZ、fade=0.8，Metal 30项GPU读回及8个Pass/关键字组合通过；SSC后续已改为Circle、fade=0.5，见活跃上下文。见 [当前契约与验证](2026-10-23-sdf-axis-normalization.md)。

- **SDF 共享库归一化覆盖度（2026-10-22）**：`Special/HLSL/SDF.hlsl` 改为 `[0,1]` 覆盖度 SDF，中心 1、边界 0、外部 0；新增 `SDF_Circle` / `SDF_Square`，平滑运算同步改为覆盖度最大/最小/差集。规范检查、HLSL 语法编译与中心/边界/外部数值断言通过，Unity/Metal 变体未验。见 [记录](2026-10-22-sdf-normalization.md)。
| [2026-10-21-ssc-quality-tiers.md](2026-10-21-ssc-quality-tiers.md) | 2026-10-21 | SSC 三档面板（32/64/128 步，降 3/2/1）与 HG 外圈过暗修复；三档同步墙钟 3.44/9.19/40.24ms，6.2M 断言通过。HG 部分已由加性双 HG 取代。 |

- **SSC 三档与加性双 HG（2026-10-22）**：Low/Medium/High 保持32步降3、64步降2、128步降1；面板只显示三档，单一GetTier接线。着色改为峰值归一化 `HG(g=.8) + 1.0×HG(0)`；侧向相位0.0038→1.0038，暗部A/B均值约27.67x、亮部约3.29x，519k散射断言与三档623万断言通过，完整恢复。物理步长、太阳光学深度和云内多次散射仍待后续；变更未提交。见 [双HG实现](2026-10-22-ssc-dual-hg.md)。

- **SSC 性能落地（2026-10-20）**：精确Density=1早停、空高度/空密度跳采样、16位sky mask与4bilinear快速重建，HDR/几何保原精细路；target3.5，无新RT/Pass/面板。M2/1080p两场景432样本，当前64步降2普通视角同步墙钟约降25%，降1约29%；覆盖率四档差0、HDR四组及六变体通过。配置仍64/降2，未提交；见 [实现与正式证据](2026-10-20-ssc-performance.md)。

- **SSC 质量修复（2026-10-20）**：远端 SSC 已挂 PC_Renderer，双色权重改 stepShadow³ 增强阴影色；RGBA16F 保覆盖率，固定16tap深度引导B-spline与全分辨率遮挡，0档直通、边界中心积分回退。Metal六变体零消息、0..4档20张控制图/HDR正负控通过；低档变软，运动/XR/性能待验。已先保存并合并远端，修复未提交。见 [记录与对照](2026-10-20-ssc-quality.md)。

- **ScreenWarp（2026-10-19）**：独立屏幕重映射，Barrel/Pincushion/Fisheye/Panini；AfterPost 单 Raster Pass，不改相机、不请求深度法线。PC_Renderer 已接入，现支持可选固定输出 UV 的 RGBA 上层素材，与变形强度独立控制；无素材保持原行为，启用多一次贴图采样。Metal 752 组及真实 URP 52 请求/632 断言通过；Stack/XR/硬件动态分辨率/Picker 逆映射与性能待扩展。见 [遮盖扩展](2026-10-19-screenwarp-overlay.md)；[v1 历史](2026-10-19-screenwarp-v1.md)。

- **HDR Map 生产链（2026-10-19 收尾）**：HDRMapBaker 固定线性 HDR 全景图，Render Layers + Include Sky 决定内容；独立 HDRMapConverter 处理四种 2D 投影、分辨率及全景/室内覆盖。共享 HDRMapFunction 服务天空与室内命中方向；旧脚本保 GUID 归 Legacy，旧图材质 Legacy=4，新经纬图用 0。Metal 80 项功能检查和连续方向梯度通过；不含 FGD / GGX / 反射生产。见 [交付与验证](2026-10-19-hdr-map-pipeline.md)。

- **GizmoRender 统一 Gizmo 框架（2026-10-16 已归档）**：Source → 成员键/显隐分派 → Canvas/Tint，配置归成员集合，窗口只编辑与扫描；正式目录 `Assets/Mine/Scripts/GizmoRender`，菜单 `Tools/GizmoRender`。统一键校验/唯一性、清单失效清理、嵌套与异常状态恢复；六组件接入，GUID 保留，编译与 67 项 Editor 回归通过。GrassGenerator 与交互 Handles 未迁入。见 [归档](2026-10-16-gizmo-render-handover.md)。

- **生产类工具统一标准（2026-10-16 归属修正）**：通用完整窗口模板归 agent skill，五个 Generator / Baker 窗口独立继承 `EditorWindow`，在本工具内持有固定 Save=Load 路径、动作与所有权；项目 `ProductionTools` 目录已迁出。保留 `CopySerialized` 原位保存与 `SaveAssetIfDirty`，不依赖 agent 目录参与 Unity 编译。见 [当前裁决](../meta/2026-10-16-production-tools-agent-templates.md)。

- **SSGI 档位更新（2026-10-15）**：Diffuse High 的 Trace 宽高改为各 1/3，仍 8 射线/64 步；AO/Specular High 仍 1/2，三路 Low/Medium 仍 1/8、1/4。下方“统一 High 1/2”是集成时的历史状态，不再作为当前预算。Diffuse 采样历史实现签名现为 w=3。

- **空间滤波的质量档与半径正交**：Blur、SNN、Kuwahara、双边滤波和屏幕空间 Resolve 中，Quality 固定样本数/分布/下采样率，Radius 只缩放固定 offset、改变感受野，禁止进入循环边界。默认档必须复现重构前预算与画面；统一规范和模板见 [spatial-filter-budget.md](../../knowledge/unity/shader/postprocess/spatial-filter-budget.md)。

- **SSGI 家族统一入口（2026-09-28 落地）**：`SSGIFeature` 同帧调度 AO/DiffuseGI/SpecularGI，三路共用 `SSGITemporalFilter` 公共时域（每路独立 Material，避免 Blend 串用）与 `SSGIComposite` 单次合成；合成语义 `Scene×AOFactor + DiffuseGI×Intensity×AOFactor → lerp(SpecularGI, Fresnel)`，AO 只乘一次。三路 Trace 尺寸统一 Low 1/8、Medium 1/4、High 1/2；统一面板不暴露 Artistic 组；`Intensity=0` 即跳过该路。三个独立 Feature 保留供对照，不与统一 Feature 同开。**收档清理**：两份设计骨架已删（`SSGI_Content_Skeleton.md` / `Screen_Render_Architecture_Skeleton.md`），`PC_Renderer.asset` 只剩 `[DebugOutput, SSGI]` 两个 Feature（旧 SpecularGIFeature 子资产已移除）。见 [2026-09-28-ssgi-integration-and-archive.md](2026-09-28-ssgi-integration-and-archive.md)。

- SpecularGI 是分层回退链而非平级模式：镜面/GGX 采样 → SSR 几何首命中 → SSPR 远景候选 → Cubemap 环境回退 → 5×5 空间重建 → 时域累积。`SampleSH` 不作为镜面天空；Procedural Skybox 没有可直接提取的 Cubemap，必须显式绑定或另做捕获。单射线 SSSR 的稳定性依赖低分辨率 trace、足够空间样本和连续历史，不能按随机来源硬拒绝或对 1 spp 结果做紧邻域颜色钳制。见 [2026-09-21-speculargi-unified-fallback.md](2026-09-21-speculargi-unified-fallback.md)。

- Shader 参数端点策略：统一在参数入口钳制合法范围，避免逐计算追加冗余保护；尚未统一实施时明确记录待办。见 [2026-09-18-parameter-range-policy.md](2026-09-18-parameter-range-policy.md)。

- 效果参数分三层：**Technical**（几何/投影/深度偏移——为正确性而调，连续可调）、**Performance**（纯成本、不需要微调——**划档位**，枚举）、**Artistic**（一个参数对应一个观感维度，开关类参数一律「0 = 关闭」而非独立 bool + 强度）。第三层的判据是「成本占比 + 是否需要微调」两个正交问题，不是「属于技术还是美术」。实现细节内化为 shader 常量，不进任何一组。见 [2026-09-20-parameter-layering.md](2026-09-20-parameter-layering.md)。

- **半接线参数**（跨效果通用缺陷形态）：参数在一侧接线、另一侧是硬编码字面量。默认值下两侧数值恰好一致，故长期不可见；参数一旦升格为档位即变必现。**诊断要 grep 数值字面量，不要 grep 参数名**。见 [2026-09-20-parameter-layering.md](2026-09-20-parameter-layering.md)。

- **RenderPassEvent 与同事件内的先后**：`RenderPassEvent` 只分事件，**同事件内自定义 Feature 一定先于 URP 内置 Pass 执行**（插入点决定：`UniversalRendererRenderGraph.cs` 的 `RecordCustomRenderGraphPasses(renderGraph, event)` 调用在每个事件的内置 Pass 之前；自定义 Feature 之间按 `rendererFeatures` 数组顺序）。所以「同事件顺序不可控」的说法不成立，**要核对的是内置 Pass 与目标资源的先后**：例如想让结果进入 `_CameraOpaqueTexture`，必须选 `AfterRenderingSkybox`（早于 `m_CopyColorPass`）而不是 `BeforeRenderingTransparents`，否则透明物体折射到旧拷贝、把效果盖掉。**判读教训**：做「开/关」减法对照前先确认两侧的管线路径一致；把参数从 0 抬到 >0 往往同时把 Feature 从「整体跳过」切换为「启用」，测到的可能是 prepass / 中间色 RT 的路径差异，而不是效果本身。见 [2026-09-21-diffusegi-ssgi-phase3.md](2026-09-21-diffusegi-ssgi-phase3.md)。

- **全局纹理（`SetGlobalTexture*`）的生命周期与回读**：RenderGraph 下发布的是托管纹理，帧末归还池，**跨帧回读只能读到内置 `UnityBlack`（4×4、`R8G8B8A8_SRGB`、全 0）**——这不是「效果没有输出」的证据。判定效果只能在同帧内（Debug 视图）或走离屏相机对照。另有两条同源陷阱：**Debug 直出的灰度会经过场景 Volume 后处理被改写**（色彩分级把上限压到 209/255；`Tonemapping.mode = None` 也不算关，必须整项关闭探针相机的 `renderPostProcessing`）；**`AssetDatabase.SaveAssets()` 会把整个会话内存态写回 `RendererData` 资产**，除新增条目外既有 Feature 的 `m_Active` 也可能被顺带改写，收尾必须 `git diff Assets/Settings/` 核对。见 [2026-09-21-ssgi-phase4-ao.md](2026-09-21-ssgi-phase4-ao.md)。

- PCSS 阴影：PSSM split（级联数随性能档 2/3/4）→ tiled atlas → blocker search → penumbra → variable PCF。**阴影尚未接入光照合成**——只在特定物体 shader 里挂了 `CustomShadowCaster` 投射；`showShadowMap` 是调试直出。后续才用 PCSS 管线取代 Unity 阴影。见 [PCSS.md](../../../Assets/Mine/Shaders/PostProcess/PCSS/PCSS.md)
- POSS 逐物体软阴影：Shadow Atlas Tile Grid → Compute 屏幕空间解算 → PCF 软边缘，与 CSM 共存。见 [POSS.md](../../../Assets/Mine/Shaders/PostProcess/POSS/POSS.md)
- 交互系统：Manager/Processor 分离架构，RT 管理下放，正交相机 CustomRenderer 深度比较输入。见 [README](../../../Assets/Mine/Scripts/InteractionManager/README.md)；模拟侧通用坑见 [gpu-simulation.md](../../knowledge/unity/standard/compute/gpu-simulation.md)
- Shader 组织：`Assets/Mine/Shaders/` 按效果分层
- 后处理：Unity 6 Blitter API（`_BlitTexture`，非 `_MainTex`）
- 知识库分类：按实际职责区分 `standard/`、`script/`、`shader/postprocess/`、`shader/render/`、`shader/hlsl/`（`particle/` 占位）；特征族目录可混合 `.cs/.shader/.compute/.hlsl`，但只有 `README.md` 是 markdown；`shader/hlsl/` 对应 `Assets/Mine/Special/HLSL` 共享库，单效果私有库与其 shader 同目录

---

## 活跃上下文

- 多层地面（2026-11-13 当前）：`InteractionSurfacesDemo.unity` 里的 `LayeredPatch` 用单块网格混合任意层地形，层是组件上的可增删数组，笔刷列表与笔画数据都跟着走；混合语义只有 alpha（后刷的层压在上面），没有高度。层数上限 8，权重走 `Texture2DArray`，用户已刷数据在重构后原样保留。见 [记录](2026-11-13-layered-ground-alpha-layers.md)。

- 交互多子集（2026-11-06 当前）：`InteractionSurfacesDemo.unity` 三表面 Demo 已落地并验证；草地 / 雪地 / 沙地共用一套捕获与一个往返探针，雪走「压实 + 蠕变 + 沉降」、沙走「挖坑 + 堆脊 + 休止角 + 回平」，两种痕迹都会随时间消失。构建脚本会临时挂起其他场景的 Manager / Processor / Field，避免静态注册表冲突。见 [记录](2026-11-06-interaction-multisubset.md)。

- SSGI环境与强度（2026-10-27）：Specular改用URP默认环境Cubemap和HDR解码，移除自定义天空字段；三路统一/独立强度均0–10，Specular与AO合成权重仍饱和。71组/五负控通过，实景克隆的Specular 1→10可见变化；默认环境是Unity缓存，动态Skybox不保证实时同步。见 [记录](2026-10-27-ssgi-unity-environment-intensity.md)。

- SurfaceDither（2026-10-26）：在 `Render/SurfaceDither` 新增表面稳定分形 Bayer 抖动材质；8×8 基点的 128×128×64 3D 图案、UV0/Object Space 双坐标、四 Pass 与五变体零消息，近/远边缘密度比 0.996。主光/阴影仅编译，真实场景画面未独立验证。见 [记录](2026-10-26-surface-dither.md)。

- SurfaceLines（2026-10-27）：在 `Render/SurfaceLines` 新增纯解析线条材质；UV0/Object/World 三坐标、主轴投影、导数抗锯齿、最小屏幕线宽、可选交叉线与 `_MinShade` 风格化着色。四 Pass + alpha/shadow 变体零错误零消息；球体 Game View 冒烟后已恢复原位置与 SurfaceDither 材质。见 [记录](2026-10-27-surface-lines.md)。

- ExteriorMapping（2026-10-26）：在 `InteriorMapping/` 新增实体方块面片映射，逐像素取 ray-AABB 近交点并采样六面纹理；新增 `_CubeSpace`，默认 `Object Transform` 使 billboard 只转窗口、方块吃对象世界 TRS（位置、旋转、含非均匀缩放），`Quad Relative` 保留随面片转的旧行为。CPU 面 UV/旋转/内部远交点复算、规范检查、Unity 6000.3.14f1 Pass 0 编译零消息通过。`RenderScene` 已放置 `ExteriorMapping_NoiseQuad`（Scale 3×3×3），六面分别挂 Perlin/Noise/Noise1/NoiseWave/Noise2DRG/Voronoi；三姿态、对象旋转 180° 与 Z Scale 3→1 对照确认行为，场景已保存。见 [记录](2026-10-26-exterior-mapping.md)。

- SSC 固定自适应高度（2026-10-23 当前）：整体重构维持撤回，仅复用DensityLOD的low决定局部云顶；强度现固定.5，面板字段与接线已移除。用户暂停平方衰减改动，DensityH保留原pow(r,1-thickness)，thickness=.5为sqrt(r)，并非严格半球。Circle boundaryFade保留用户当前.5。Metal8组合消息0；见 [最新裁决](2026-10-23-ssc-fixed-adaptive-height.md)。[此前可调版验证](2026-10-23-ssc-adaptive-height.md)、[结构计划](2026-10-23-ssc-column-density-plan.md)、[逐轴归一化](2026-10-23-sdf-axis-normalization.md) 与 [首次接线](2026-10-23-ssc-sdf-boundary.md) 保留历史。

- SSC 后续重设计（2026-10-20）：性能部分已按用户授权落地，见 [正式结果](2026-10-20-ssc-performance.md)；云结构/积分/面板方案仍未实施。实时RenderScene为1/4宽高+64步，磁盘128步勿覆盖；XZ×高度剖面、无步长alpha、LOD均值与光照距离耦合仍待后续。拟Coverage/Cloud Size/Erosion/Density + 单Quality。前轮探针耗时与旧.995候选保留为历史，勿与正式适配器混算，见 [原诊断与方案](2026-10-20-ssc-redesign-proposal.md)。

- HDR Map 工具已完成拆分、采样接入和最终验证；正式入口 `Tools/HDR Map Baker...` / `Tools/HDR Map Converter...`，测试归 `HDRMapConverter/Validation~/`。见 [2026-10-19 收尾](2026-10-19-hdr-map-pipeline.md)。

- NormalSmoother Baker（2026-10-17）：窗口收敛为标准 Baker —— 输入固定单个 Mesh，固定资产路径 + Bake/Load/Save + 资产所有权，去掉多目标 / 子级 / 场景回写。编译、BakeCore、Save 新建与覆盖保 GUID 冒烟通过；GUI 画面未验收。见 [Baker 记录](2026-10-17-normal-smoother-baker.md)；[批量版记录](2026-10-17-normal-smoother-window.md) 为历史。
- NormalSmoother 搬运（2026-10-17）：CelToon 法线平滑工具按项目脚本规范落到 Assets/Mine/Scripts/NormalSmoother/，公开 API/参数名保持不变；以原文件作参考实现做 21 例逐通道等价比对全部一致，骨骼权重与 UInt32 索引分支另验；Editor 窗口未搬运、无画面验证。见 [记录](2026-10-17-normal-smoother.md)。

- CelToon 资源与 SSC 替换（2026-10-17 历史）：SSC 以 CelToon 单循环密度场与 HG/高度环境光散射替换旧路径，修正 rotation；当时仅 batchmode 编译，未挂 Renderer。现已拉取远端挂载版本、收敛为2D R噪声并完成颜色/重建验证，见 [当前记录](2026-10-20-ssc-quality.md)。来源保留于 [替换记录](2026-10-17-ssc-celtoon-scattering-merge.md)、[资源审计](2026-10-17-celtoon-asset-audit.md)。

- 生产工具归属（2026-10-16 当前）：通用框架已归 agent 完整模板，五窗口独立化并编译通过，42 项 Editor 回归及完整模板编译/Bake/释放验证通过。Noise 上轮修复保持；物理点击、不同资产覆盖确认与 GPU 画质仍待验。见 [迁移记录](../meta/2026-10-16-production-tools-agent-templates.md)；[前一轮接手](2026-10-16-production-tool-handover.md) 保持历史语义。

- DiffuseGI性能（2026-10-15）：仅High `(2,8,64)→(3,8,64)`，追踪像素约少55.6%，Low/Medium与AO/Specular不改。正式首轮计时嘈杂，有界复测1080p整次同步墙钟三轮下降约22–33%，非纯GPU/固定收益。静止0.5 history RMS约+7.1%/方差+12.8%，细节有取舍、地面抖动未解决；68组/四负控/旧HalfHigh历史拒绝通过，原配置保持，未提交推送。见 [记录](2026-10-15-diffuse-high-performance.md)。

- 三库收敛（2026-10-14）：记忆独立memory/unity，事实归knowledge/unity，流程/工具归skills；平台先读agents清单直接取用，84架构软链已全部移除。历史正文保留原字节，新路由见 [体系记录](../meta/2026-10-14-library-consolidation.md)。

- Agent / Skill 分工（2026-10-14）：角色只索引、取用与记录；模板/CLI/脚本/流程归 skill，51 个旧入口已移除；实际资产位置通过项目资源 ID 获取，授权独立。取像与测评流程归对应 skill，事实 references 继续保留，详见 [体系记录](../meta/2026-10-14-agent-skill-boundaries.md)。

- DiffuseGI序列（2026-10-14，补归档）：块级平移Sobol数字网、径向分层内抖动，完整cosine半球/预算保持，历史签名w=3。Metal 67组与四负控通过；固定Medium/DDA/0.5视角的Trace/history帧差RMS分别降14.2%/15.4%，不是全场景结论。人工观察墙壁良好、地面仍明显抖动；用户随后允许细节取舍优先性能。见 [记录](2026-10-14-diffuse-sampling-sequence.md)。
- DiffuseGI多尺度（2026-10-14历史）：三档固定Fine步幅1→Coarse步幅2，共用原25tap核心/Shader Pass1，新增一张低分辨率RT和一次Pass；该阶段采样、步进、时域及Specular不改，签名当时w=2（后续序列已为w=3）。66组/1,152,803断言、四个GPU/历史负控制通过；固定复制视角640×360、Medium/DDA、时缓0.5，真实history帧差RMS降22.6%、平均亮度+0.29%，不能与序列收益直接相加。Specular回归差0；不是GPU提速或全场景/运动画质结论。见 [记录](2026-10-14-diffuse-multiscale-reconstruction.md)。
- SSGI单遍空间重建（2026-10-13历史）：已按用户批准向Specular靠近，新增家族共享5x5核心，Diffuse单遍宽核替代H/V，少一张RT/一遍Pass；为避免奇偶子网格，Diffuse步幅1.5/1.5/1，Specular仍2/2/1且三档冻结RGB回归差0。49组/1,152,535断言、距离/历史/空间三个负控制通过，预算/估计量/时域不改；depthSigma只管原严格上采样。初版固定镜头降约15%不是最终候选数字，最终采集时用户已移动镜头并调到时缓0.5，保持这些改动；真实静止/运动画质待确认，不宣称完全去噪/GPU提速。见 [实施记录](2026-10-13-ssgi-shared-spatial-reconstruction.md)。
- DiffuseGI 弱时缓诊断阶段（2026-10-13历史）：静止镜头/时缓0.5也明显，8组回读中RAY/DDA帧差几乎相同、冻结采样降逾99.9%、共享时域有效；单调depthSigma仅改善9.3%，由此提出宽核候选。该候选已完成并升级为两级重建，当前状态见2026-10-14条目；见 [诊断记录](2026-10-13-diffuse-weak-temporal-diagnosis.md)。
- 共享屏幕遮罩（2026-10-13）：新增 Special/HLSL/MaskFunction 与 Special/Rendering/Mask/ScreenMaskRenderer；双策略共用 R8／RendererList 和 raw-depth 可见性。22 项旧新版全图对照最大误差 0，47 GPU／32 URP 回归通过；原参数／GUID／预算保持，Stencil／颜色来源待扩展。见 [记录](2026-10-13-shared-screen-mask.md)。
- 通用射线库 / SSGI 主线（2026-10-13）：用户批准按旧 SSR 增量框架重构 DDA/HiZ，论文逐格/slab 仅留文档；RAY 基线、安全裁切和几何/着色分离保留。默认 DDA，Diffuse 24/48/64、Specular 32/64/96 与 RAY 对齐；不保证薄前景/完整像素覆盖，SSGI 暂不接 HiZ。Metal 库 39 组 / 89,095 断言、相机 39 组 / 1,152,441 断言、三个 GPU/历史负控制及 21 个 report 检查控制通过。计时时Live为MaskRBR on / SSGI off，用户批准临时SSGI-only克隆；1080p双RAY/DDA中位9.290/9.190 ms，波动重叠、不宣称显著提速/等画质，非Game View性能。用户随后确认当前场景DDA目测无误，弱时缓Diffuse抖动另查；HiZ/SSSM、XR/动态有效区、运动及其它平台GPU收益仍待验。原场景/Renderer/采样/BRDF/滤波/合成未改，未提交推送。见 [重构记录](2026-10-13-ssr-framework-rebuild.md)。
- SSGI 前阶段（历史）：[2026-10-12 接线](2026-10-12-ssgi-dda-integration.md) 和 [库阶段](2026-10-12-screen-trace-library.md) 描述已退役逐格合同/预算；[2026-10-13 卡顿排查](2026-10-13-ssgi-dda-wall-timing.md) 的 1080p 9.358/22.273 ms 是当时 DDA256 配置历史证据，不作为当前算法的性能结论或同配置等画质对照。
- MaskRBR（2026-10-12）：v2 仅主方向光，取消 Manual／场景 HDR 提取；归一化径向遮罩 × 峰值归一 HG／角窗 × 主光颜色／光强 × intensity。默认半角 60°／g=0.7；角度响应在最终 Composite 执行，Low 窗外仍为零。主 Shader 三 Pass、Rays 单通道 R16；47/47 GPU、32/32 真实隔离 URP 通过。保留现有 Renderer 内存接入状态；透明源／裁剪材质／接收面遮挡待扩展。见 [当前记录](2026-10-12-maskrbr-mainlight-phase.md)，[v1 历史](2026-10-12-maskrbr-v1.md)。
- 通用 Debug 区（2026-10-12）：已按用户指示删除 InteriorMappingScreenDebug.shader / meta 专用验证；通用工具与相机 PNG 流程保持。见 [退役记录](2026-10-12-interior-screen-debug-retired.md)。
- 通用 Debug 资源（2026-10-10）：已确认迁入 `Assets/Mine/Special/Debug/`，保留 GUID 与 Renderer 绑定，活动入口已同步；Unity 编译和两个默认 Pass 0 的完整 640×360 PNG 验证通过，原场景 / Renderer 状态保持。见 [记录](2026-10-10-debug-resource-migration.md)。
- 后处理搬运包结构对齐（2026-10-10）：DDOF / Kuwahara / SNN / SSL / SSO 五个老搬运包按近期模板重排 feature / shader 结构（CBUFFER、分隔块、SubShader 状态、Settings 分层 Header、PropertyToID、sealed、Release/Dispose），清理死声明与 4 个备份目录；**渲染路径、算法、序列化字段名与 pragma 未动**。Editor 在运行但 bridge 挂死，改由 Editor.log 取得编译证据：changed=11、Assembly-CSharp 重编含本轮改动、无 error CS / Shader error；Metal 逐变体与画面对照待验证，见 [记录](2026-10-10-postprocess-port-structure-pass.md)。
- HashFunction（2026-10-10）：通用 Hash 已提炼，等价调用迁移，并按最终随机作用统一 RainDrop / SpecularGI、SSL radial / VanGogh 变体；Fin / SSO 与格键域因相关性证据分开。原式/新标准式 63,212 次同主机 CPU 逐位比较零差异，HLSL 语法与宏分支通过；部分序列有意改变，Unity / Metal / GPU 对照待验证，见 [记录](2026-10-10-hash-function-extraction.md)。
- BlurFunction（2026-10-10）：5 / 9 / 13 抖动核已统一核心，原接口为常量点数薄封装；CPU float32 对照通过。Editor 未运行，Metal 编译 / 实际采样预算 / 画面对照待验证，见 [记录](2026-10-10-blur-jittered-unification.md)。
- MaskBlur（2026-10-09）：Medium 已改为两轮 H/V，与 High 同配置；共享 HLSL 采样算法未变。暗点控制证据与后续方向见 [记录](2026-10-09-maskblur-stratified-darkspots.md)。优化尚未提交；Editor 未运行，本轮编译与截图待复检。

## Memory 文件

| 文件 | 日期 | 摘要 |
|------|------|------|
| [2026-11-27-motion-feature.md](2026-11-27-motion-feature.md) | 2026-11-27 | **独立 MotionFeature**：专用 Shader 统一稳定速度图，轮廓独立消费。Inspector 开放 0–16 帧与相对深度容差，Metal 验证补帧数及深度拒绝。 |
| [2026-11-26-toon-outline-speed-line.md](2026-11-26-toon-outline-speed-line.md) | 2026-11-26 | **ToonOutline 线纹对照**：Hash 噪点与 13 点 LIC 在旋转时呈弧纹，`SampleSpeedLine` 按局部速度滚动。轮廓 Pass 用 `coverage * saturate(speed)` 混合线色，Metal 两档验证。 |
| [2026-11-25-toon-outline-stable-motion.md](2026-11-25-toon-outline-stable-motion.md) | 2026-11-25 | **ToonOutline 速度图补一帧**：按相机保留深度连续的上一帧原生速度，LIC 步距与噪声用屏高比例。Metal 两档分辨率验证断一帧画面一致，连续零速第二帧清空，旋转保留弧纹。 |
| [2026-11-25-toon-outline-lic.md](2026-11-25-toon-outline-lic.md) | 2026-11-25 | **ToonOutline LIC 原型**：沿当帧屏幕速度场双向步进平均噪声。Metal 实拍确认横移成水平条纹、旋转成弧纹、静止无覆盖。 |
| [2026-11-24-toon-outline-motion-texture.md](2026-11-24-toon-outline-motion-texture.md) | 2026-11-24 | **ToonOutline 原生运动贴图**：背面剔除 + Alpha Clip，Fresnel 做 U，URP Motion Vector 给 V 定向。独立 Renderer 绘制轮廓几何，旧驱动和动画已移除。Metal 四 Pass 零消息，Play 验证黑色白 Alpha、横竖方向、静止和透明裁剪。 |
| [2026-11-24-toon-outline.md](2026-11-24-toon-outline.md) | 2026-11-24 | **ToonOutline 原型**：主体与单层外扩壳两个几何 Pass，根节点屏幕速度驱动程序化条纹。Metal 两 Pass 零消息，离屏对照确认条纹变化局限于轮廓，Play Mode 覆盖静止与四向运动。 |
| [2026-11-22-grass-billboard.md](2026-11-22-grass-billboard.md) | 2026-11-22 | **草 billboard + 场景重配**：`BillboardBasisWS` 世界空间轴向 billboard（up = 地形法线，`_Billboard` 混合固定/相机朝向）；实例矩阵去 alignment、逐实例包围盒改旋转不变量、`_Billboard` 经 MPB 下发。4 Pass 编译通过；demo 重建并补回 `PC_Renderer` 丢失的 `GrassRenderFeature`，A/B 489,461 像素变化；FBX 暂保留十字面片，抖动/钳制/俯视适配未做。 |
| [2026-11-22-water-foam-redesign.md](2026-11-22-water-foam-redesign.md) | 2026-11-22 | **Water ComputeFoam 重做**：去掉 fake coord 与 `_Time`，改为 waveHeight 推边界、waveFoam/坡度调层幅、gap 随波高的三层边缘泡沫；`_FoamScale`=空间尺度，`_FoamIntensity`=总强度（0=关闭）。两材质各 2 Pass 0 消息；视觉未验。 |
| [2026-11-22-wave-field-readme.md](2026-11-22-wave-field-readme.md) | 2026-11-22 | **Wave 场说明**：新增 `FieldManager/Wave/README.md`（契约、管线、Phillips/choppy/IFFT 数学、参数与调律、验证基线）；删除 Water 专属 `WaterTuning.md`，`Water.md` 改链到 Wave README。Water 两材质各 2 Pass 0 消息；视觉未验。 |
| [2026-11-22-water-tuning-params.md](2026-11-22-water-tuning-params.md) | 2026-11-22 | **Water 泡沫/焦散参数化**：最终 `_FoamScale`（多层泡沫层频率）+ `_CausticsScale`（eps，0=关闭），EdgeFoam 衰减用 `_FoamIntensity`；修正 `Water.md` 旧参数名。两材质各 2 Pass 0 消息；材质旧值 0.002 生效，视觉未验。 |
| [2026-11-22-wave-fft-choppy-fix.md](2026-11-22-wave-fft-choppy-fix.md) | 2026-11-22 | **Wave FFT / choppy 修复**：`RunPrepareChoppy` 缺 IFFT、`IFFT2D` 缺位反转与中心频谱 fftshift，导致 `_choppyScale` 恒乘 0 且高度场频率 bin 被置换。修复后 choppy rms 0→0.108/0.074，高度相邻相关 0.0151→0.9824，脉冲/相干性/A-B 回读通过；未做重标定与波峰泡沫接入。 |
| [2026-11-21-rampbaker.md](2026-11-21-rampbaker.md) | 2026-11-21 | **RampBaker 色带**：`ColorRampAsset` 源数据（任意 stop、Linear/Constant/Ease、LinearRGB/SrgbHSV/Spiral）+ `RampBaker.Bake` 输出 256×1 RGBAHalf 线性纹理；生产工具窗口 `Tools/Color Ramp Baker...`。数值、CopySerialized/Instantiate 通过；ColorfulSphere 已接 `Use Ramp Map`，四组合 0 消息；GUI 与采样画面未验。 |
| [2026-11-21-colorfulsphere-spiral.md](2026-11-21-colorfulsphere-spiral.md) | 2026-11-21 | **ColorfulSphere 螺旋色相插值**：`HSVSpiralLerp` 有向弧 + 整圈，`turns=1`；`Render/ColorfulSphere` 半兰伯特驱动、sRGB 色盘插值，`Use Spiral` 可切普通 lerp、`Use Ramp Map` 可采样色带；Forward 四组合 0 消息，画面未验。`python3` 是 Store 占位符，CLI 用 `python`。 |
| [2026-11-21-coloredground-shader.md](2026-11-21-coloredground-shader.md) | 2026-11-21 | **ColoredGround 地面接收 Shader**：四 Pass 标准骨架 + 主光阴影 × `TransparentShadow_Transmission`；4 Pass/关键变体 0 消息，PC_Renderer + Feature 实拍彩斑。预览场景 Renderer 不被 `FindObjectsByType` 枚举，需用打开场景 Layer 8 玻璃作包围盒锚点。 |
| [2026-11-20-transparent-shadow-rename.md](2026-11-20-transparent-shadow-rename.md) | 2026-11-20 | **ColoredShadow → TransparentShadow**：目录/类/函数/全局/Shader Tag 全量改名，GUID 不变；玻璃用 `layerMask` 手动对齐 `TransparentWithShadow`（Layer 8），与 `passEvent` 同放 `Event` 组，0 时 Warn 一次；PC_Renderer 掩码保持默认 247 不动；测试玻璃改普通透明队列 + 正常排序，透射 Pass 不变。静态 grep 通过，未跑 Editor 编译。 |
| [2026-11-19-production-tool-asset-drag.md](2026-11-19-production-tool-asset-drag.md) | 2026-11-19 | **生产工具 Asset Path 拖拽载入**：Load 只读路径框而默认 `Noise2D.asset` 不存在，失败仅写 Console，这就是「load Noise2DRG 无效」。新增共享 `AssetPathDropTarget`，8 个工具窗口改为拖进窗口即可载入（Noise 按类型切 2D/3D 模式）。三个坑：`DragAndDropVisualMode.Rejected`（无 `Reject`）；**真实拖拽不补 Layout**，row 级 `GetLastRect` 取到的是旧控件矩形 —— 第一版因此无效，改成 `OnGUI` 顶部的窗口级判定；`SendEvent` 能驱动 OnGUI 但会清空 `objectReferences`，accept 分支无法脚本验证。编译通过、46 项检查通过、8 窗口四类事件无异常。 |
| [2026-11-19-renderer-module-restructure.md](2026-11-19-renderer-module-restructure.md) | 2026-11-19 | **Renderer 模块还原与拆分**：`Custom/` 恢复为通用可配置捕获基线（新 GUID `105674f2…`）；互动迁至 `InteractionCapture/`（GUID `481ca827…` 保留，深度全局改名 `_InteractionDepthTexture`）；`ColoredShadow/` 从 `TransparentDepth/` 提升为同级（GUID 不变）；删除旧 Cookie 资产。编译成功、两份 Renderer 子资产无 null、两份 Shader `ShaderHasError=OK`。 |
| [2026-11-17-pbrtoon-micro-height.md](2026-11-17-pbrtoon-micro-height.md) | 2026-11-17 | **PBRToon 单通道高度微法线**：`_MicroTex`（R）+ `ENABLE_MICRO`，`SampleGrad` 3 tap 前向差分，硬件 mip 随足迹淡出；Forward / DepthNormals 变体 0 消息，隔离球体近/中/远 max|Δ| 0.257→0.195→0.129；cel 开启时微法线只在明暗交界可见，关 cel 后铺满受光面 → 法线分路待定。 |
| [2026-11-17-repo-artifact-hygiene.md](2026-11-17-repo-artifact-hygiene.md) | 2026-11-17 | **仓库产物边界**：`Validation~` 只保留可复跑源码/基线，批量 png/txt/log 不入库；evidence 图默认清掉，只留结论与 JSON/CSV；恢复忽略 `/.mcp/moves.jsonl` |
| [2026-11-13-ssc-cloud-occlusion.md](2026-11-13-ssc-cloud-occlusion.md) | 2026-11-13 | **云遮光**：SSC 拆成 Ray March(300) + Composite(500)，遮罩阶段扣覆盖率，RBR 不再把云后天空当光源。只改 passEvent 两条路都不通——300 被 skybox 覆盖，skybox 之后又必然晚于 RBR（光束叠在云上）。握手靠 `_SSCCloudTexture` + CPU 标志 `CloudOcclusionReady`（`UseGlobalTexture` 无生产者会抛异常），SSC 关时自动退化。云区被遮罩与 Composite 各乘一次 `(1-a)`，刻意双重扣减。实测 519901 像素：A 全 1、C 237247 压暗、B 再 162492，inverted=0。 |
| [2026-11-13-layered-ground-alpha-layers.md](2026-11-13-layered-ground-alpha-layers.md) | 2026-11-13 | 单网格多层地面改为**层数组 + 纯 alpha 叠层**：`List<LayeredGroundLayerSettings>`（名称/底色/阴影色/光滑度/金属度）是唯一真相，经 MPB 写 `_LayerBaseColor[8]` 等数组 + `Texture2DArray` 权重（需 `#pragma target 4.5`）；笔刷层列表直接读数组、笔画数据通道随层数扩缩（删层重归一化会把残余放大成 100%）。高度模型整体删除——加性高度偏置让零 splat 的层白拿权重，就是「沙地全 1 也盖不住雪」的真因。旧场景 223 个 tile 与 3 通道 stride 天然兼容，无需重建。实测 4 层 1.16 ms/笔（纹理数组无子矩形上传，只能整片传）。**笔刷静默失效**的根因是 `_layerPixels` 的创建被塞在「纹理要重建」分支里，纹理还在就永远不补 CPU 缓冲，`Paint`/`Rebuild` 双双提前返回；改成两个字段各自校验 + `Paint` 入口 `EnsureState()` 自愈，默认层也改为最后一层（第 0 层是底色，落笔必看不出变化）。 |
| [2026-11-13-interactor-contact-depth.md](2026-11-13-interactor-contact-depth.md) | 2026-11-13 | 贴地物体写不进交互场：捕获 Pass 的 `max(0, fragEye − sceneEye)` 要求真穿透，而真实网格从不互相插入。加 `_ContactDepth`（归一化 0..1，1 = 刚好压满）逐像素偏置 `fragEye`——等价于「物体沉 b 米」，取背面时压痕就是物体在 h=b 处的真实截面，软边免费；**不能**改成在 compute 里加常数（整片抬成同一值 → 平底硬边圆盘）。压满深度 = `1/(_Intensity × kContactGain=5)`，`_Intensity` 与子集增益跨文件耦合，故用归一化而非米。实测贴地球：0 → press 0.000、0.5 → 0.494、1.0 → 0.994。法线外扩被否（cos 因子 + 平滑法线是膨胀 + 硬边裂缝）；proxy mesh 留作逃生通道。 |
| [2026-11-09-terrain-grass-integration.md](2026-11-09-terrain-grass-integration.md) | 2026-11-09 | `TerrainGrassSource` 把 `TerrainManager` 适配成 `GrassTerrainSource`（位置/法线/地表层全部来自 `TerrainGrid`，版本号合并地形版本与地块边长）；`GrassTerrainLayer` 补 Rock/Sand/Snow 以无损映射五种地表；Demo 场景就地重写（`Rebuild Demo Scene`，不 `NewScene`）保住手调参数。顺带修掉 TerrainManager 的两个生命周期缺陷：缺 `[ExecuteAlways]` 导致域重载后 `DontSave` 子物体成孤儿（实测堆积 3 个），以及生成物无身份标记——加 `TerrainSurfaceInstance` + `DestroyInstancesExcept` 回收。验证 `terrain=100x100, chunkSize=20, instances=35865, visible=3424`。 |
| [2026-11-09-terrain-core-rebuild.md](2026-11-09-terrain-core-rebuild.md) | 2026-11-09 | 地形最小核心重建：数据层 `TerrainGrid`（高度存顶点、地表层存格，`TrySample` 与 `TerrainMeshBuilder` 共用 `(0,0)→(1,1)` 对角线）+ 渲染层 `TerrainSurfaceRenderer`；`TerrainSnapshot` 递增 `Version` 发布，`TerrainManager` 事务式生成。 |
| [2026-11-11-terrain-legacy-removal.md](2026-11-11-terrain-legacy-removal.md) | 2026-11-11 | 旧地形体系整体退役（Voronoi / 道路 / stuff / plant / mesh generator / `TerrainType/` / `Legacy~/` / 两个实验场景），`Providers`→`TerrainGenerator`、`Render`→`TerrainRenderer` 改名；`cli.py delete` 不自动带目录内 `.meta`，残留 `.meta` 会挡住同名目录迁移，须先单独删再 `mv`。 |
| [2026-11-11-grass-terrain-colormap.md](2026-11-11-grass-terrain-colormap.md) | 2026-11-11 | 草 basecolor 改为采样地形颜色图：`basecolor = 地表色 * (height+1) * 草纹理`，`height` 取**运动后**沿叶片朝向的高度（vert 里算、插值到 frag），删掉基础色/风色/屏幕空间地面色的多色混合；色图 UV 用实例根部反算，否则叶尖跨格串色。其中「草进不了 prepass」的缺口已于同日修复，见下一条。 |
| [2026-11-11-ssgi-thin-surface-flag.md](2026-11-11-ssgi-thin-surface-flag.md) | 2026-11-11 | SSGI 命中面朝向判定按「薄壳标记」豁免：草的 DepthNormals 写的是贴合地形的着色法线，背面剔除把整片草判成假命中、地面 DiffuseGI 全黑；深度场反推没有分辨力（草 70.0 % vs 地表 69.9 % 判闭合），改由生产者在 `_CameraNormalsTexture.a` 写 `-1` 声明薄壳（默认不透明几何是 `+1`，直接用 `1.0` 当标记会与默认值撞车）。**大坑**：把 `SST_IsThinSurface` 放进 `ScreenSpaceTrace.hlsl` 后 `SSGITemporal.shader` 因缺 `DeclareNormalsTexture.hlsl` 在 Metal 上编译失败，整个 shader 退化成 error shader，现象是「改 DiffuseGI 毫无反应」；`isSupported == true` 不代表编译通过，排查先跑 `ShaderUtil.GetShaderMessages`。A/B：DiffuseGI nearBlack 49.3 % → 1.8 %，最终色 +4 %。 |
| [2026-11-11-grass-terrain-depth-normals.md](2026-11-11-grass-terrain-depth-normals.md) | 2026-11-11 | 草与地形都写进 `_CameraDepthTexture` / `_CameraNormalsTexture`：ForcePrepass 下 `_CameraDepthTexture` 只由 prepass 产生，而 prepass 按 shader `LightMode` tag 选 pass——地形补 `DepthOnly`/`DepthNormals` 即可，草必须放弃 `context.Submit()` 里的 `Graphics.DrawMeshInstancedIndirect`，改成 `GrassDrawRequests` 请求表 + `GrassRenderFeature` 在 `AfterRenderingPrePasses`（避开 URP prepass 的 Clear）和 `AfterRenderingOpaques` 里 `cmd.DrawMeshInstancedIndirect`。`_CameraNormalsTexture` 只在有 pass 声明 `ConfigureInput(Normal)` 时生成，缺失时降级 `DepthOnly`。验证差分 6.42 % 像素变化、地面朝上法线 49.12 %；读回坑：URP 渲染后全局纹理还原成 `UnityBlack`（按名字找 RG RT）、SNORM 按有符号字节 /127 解码、`D32_SFloat_S8_UInt` 不支持 `AsyncGPUReadback`（深度无法数值读回）。 |
| [2026-11-09-env-ibl-hdr-decode.md](2026-11-09-env-ibl-hdr-decode.md) | 2026-11-09 | `BRDF_Env` 补齐 `DecodeHDREnvironment(..., unity_SpecCube0_HDR)` 与 `PerceptualRoughnessToMipmapLevel`；签名加 `specHDR`，四个调用点与 `RainEffect` 水珠裸采样同步。附 Unity 环境链路事实：环境 cubemap 只在场景加载/烘焙/`DynamicGI.UpdateEnvironment()`/换 skybox 引用时重渲染，程序化天空同样不逐帧更新；SH 每帧读 `ambientProbe`，cubemap 不会自己刷新。 |
| [2026-11-06-interaction-multisubset.md](2026-11-06-interaction-multisubset.md) | 2026-11-06 | 交互系统改为按 `InteractionKey` 注册的多子集插件结构（Grass / Snow / Sand），共用正交捕获与跟随探针；`InteractionProcessor` 必须 `[ExecuteAlways]`，全局纹理配 `_Valid`；雪 / 沙各有材料动力学（压实蠕变沉降 vs 挖坑堆脊休止角回平），两个 `min/max` 守卫和一个窗口化速率是防抹痕迹的关键；地面渲染 2026-11-09 改为「法线互动、顶点不动」并叠加视差遮蔽映射（`_ParallaxSteps`）；`InteractionSurfacesDemo` 验证 origin/三子集 RT 与画面。 |
| [2026-11-01-renderer-consolidation.md](2026-11-01-renderer-consolidation.md) | 2026-11-01 | 三条渲染管线归入 `Special/Renderer`（CustomRenderer / Mask / ScreenSpaceTrace），保留 Unity 6 版 CustomRenderer，删除自标 `[Obsolete]` 且无人引用的 `UniversalFunction/PreparationRenderer`。`.meta` 成对搬移 → GUID 与资产引用不变；命名空间不改。写死路径（SSGI 与模块 Validation、HLSL 注释、README）须同步。`cli.py move` 不支持目录。 |
| [2026-11-01-weather-layer.md](2026-11-01-weather-layer.md) | 2026-11-01 | 天气层从 PBRToon 分离并拆成 `RainEffect` / `SnowEffect`：水痕取噪声等值带、布料吸水按 Voronoi 遮罩衰减细节、积雪闪烁只乘稳定雪面。`Properties` 未声明的贴图会让 `SetTexture` 静默失效；外部改 shader 必须 ForceUpdate；切材质/光照后至少 5 张丢弃帧再取像；「参数对但图没变」先做同机位 A/B。 |
| [2026-10-30-fabric-km-sggx.md](2026-10-30-fabric-km-sggx.md) | 2026-10-30 | 织物层：KM 双流 + SGGX + R/T LUT；Rg 只能是反射率不能是风格化最终色；三段式合成在 `FabricFunction.hlsl`，重构后成图逐像素一致。外部改 shader 必须 ForceUpdate、`_CameraOpaqueTexture` 取不到、PC_RPAsset 附加光是 PerVertex、SGGX 球面竖带、标量 K/S 要补偏色。 |
| [2026-10-27-ssgi-unity-environment-intensity.md](2026-10-27-ssgi-unity-environment-intensity.md) | 2026-10-27 | Specular改接Unity默认环境/HDR，去掉自定义天空，三路强度0–10；71组/五负控及实景克隆对照通过。 |
| [2026-10-27-surface-lines.md](2026-10-27-surface-lines.md) | 2026-10-27 | 纯解析表面线条材质：UV0/Object/World、导数抗锯齿、最小线宽、交叉线；四 Pass/变体零消息，球体冒烟后恢复场景。 |
| [2026-10-26-surface-dither.md](2026-10-26-surface-dither.md) | 2026-10-26 | 表面稳定分形 Bayer 抖动材质、3D 图案生成器与隔离验证；四 Pass/五变体零消息，近远边缘密度比 0.996。 |
| [2026-10-26-exterior-mapping.md](2026-10-26-exterior-mapping.md) | 2026-10-26 | 实体方块面片映射、六面纹理与 billboard/fixed 双模式；CPU、规范与 Unity Pass 0 编译通过，画面未验。 |
| [2026-10-22-sdf-normalization.md](2026-10-22-sdf-normalization.md) | 2026-10-22 | SDF 库改为中心 1、边界/外部 0 的覆盖度图元，新增圆/方形；规范、HLSL 语法与数值断言通过。 |
| [2026-10-20-ssc-performance.md](2026-10-20-ssc-performance.md) | 2026-10-20 | SSC精确早停/空域跳采样/sky mask快速重建；432样本同步墙钟、覆盖率/HDR/薄前景与正式证据，性能已实施，形状/面板未改。 |
| [2026-10-20-ssc-redesign-proposal.md](2026-10-20-ssc-redesign-proposal.md) | 2026-10-20 | SSC黏连/积分与光照耦合根因、216样本成本对照、候选质量档和参数重设计；生产实现未改。 |
| [2026-10-20-ssc-quality.md](2026-10-20-ssc-quality.md) | 2026-10-20 | SSC 双色增强、RGBA16F、16tap深度重建及遮挡；Metal六变体/20张控制图/HDR正负控，附对照证据与低档柔化限制。 |
| [2026-10-19-screenwarp-overlay.md](2026-10-19-screenwarp-overlay.md) | 2026-10-19 | 固定输出 UV 的可选 RGBA 遮盖与独立不透明度；Metal 752 组/URP 52 请求通过，素材槽留空，原相机/场景配置保持。 |
| [2026-10-19-screenwarp-v1.md](2026-10-19-screenwarp-v1.md) | 2026-10-19 | 四种独立屏幕映射与PC_Renderer接入；Metal432组/URP30请求通过，相机保持，交互逆映射等边界留后续。 |
| [2026-10-19-hdr-map-pipeline.md](2026-10-19-hdr-map-pipeline.md) | 2026-10-19 | Baker/Converter 拆分、四投影统一方向采样、旧 GUID 迁移；Metal 80 项功能及连续梯度通过，验证源码归档；FGD/GGX/反射排除。 |
| [2026-10-17-normal-smoother-baker.md](2026-10-17-normal-smoother-baker.md) | 2026-10-17 | 窗口改为标准 Baker：只接受单个 Mesh、固定资产路径与 Bake/Load/Save/所有权；编译、BakeCore、新建与覆盖保 GUID 冒烟通过，GUI 未验收。 |
| [2026-10-17-normal-smoother-window.md](2026-10-17-normal-smoother-window.md) | 2026-10-17 | 搬运批量平滑法线窗口到 NormalSmoother/Editor/；原位覆盖保 GUID、场景回写用持久资产、预览按参数哈希重建；编译与落盘冒烟通过，GUI 未人工验收。 |
| [2026-10-17-normal-smoother.md](2026-10-17-normal-smoother.md) | 2026-10-17 | 搬运 CelToon NormalSmoother 到 Assets/Mine/Scripts/NormalSmoother/，按项目脚本规范重排；21 例原实现逐通道等价、骨骼权重与 UInt32 分支通过；Editor 窗口未搬运、无画面验证。 |
| [2026-10-17-ssc-celtoon-scattering-merge.md](2026-10-17-ssc-celtoon-scattering-merge.md) | 2026-10-17 | SSC 以 CelToon 单循环密度场 + HG/高度环境光替换旧路径，保留 URP 17 RenderGraph、三噪声模式与 ray count；静态检查与 Unity 编译通过，未接入 Renderer、无画面验证。 |
| [2026-10-17-celtoon-asset-audit.md](2026-10-17-celtoon-asset-audit.md) | 2026-10-17 | CelToon→Lab 资源审计：OutlineFunction 已迁入；SSC 同 GUID 为 Lab 后续版本未覆盖；RimToon/SSR/Portal/ASE 水体等按退役、第三方或脚本依赖跳过。 |
| [2026-10-16-gizmo-render-handover.md](2026-10-16-gizmo-render-handover.md) | 2026-10-16 | GizmoRender 更名与结构收敛完成；13 份 meta/GUID 保留、六组件接入、最终编译及 67 项 Editor 回归通过，源码/验证/证据归档。 |
| [2026-10-16-production-tool-handover.md](2026-10-16-production-tool-handover.md) | 2026-10-16 | 续接框架与模板收尾，修复 Noise 2D 载入被预览替换及 3D 假回看；同步五工具文档，新增功能侧验证入口，编译与 37 项 Editor 回归通过，场景/Renderer 指纹不变。 |
| [2026-10-15-production-tool-framework.md](2026-10-15-production-tool-framework.md) | 2026-10-15 | **生产类工具统一框架**：五个 Generator/Baker 窗口接入抽象骨架（固定路径 + Bake/Load/Save + 所有权），保存改原位更新保 GUID、不全局 SaveAssets；净减 636 行，编译与 eval 确认，按钮交互待验收。 |
| [2026-10-15-diffuse-high-performance.md](2026-10-15-diffuse-high-performance.md) | 2026-10-15 | Diffuse High 1/3网格，保留8射线64步；正式两轮原始墙钟与A/B/A画质归档，68组/四负控通过，低中档与地面残留未解决。 |
| [2026-10-14-diffuse-sampling-sequence.md](2026-10-14-diffuse-sampling-sequence.md) | 2026-10-14 | Diffuse块级数字网/径向区间抖动；固定Medium/0.5 Trace与history RMS降14.2%/15.4%，地面残留未解决。旧临时记忆按新路由补归档。 |
| [2026-10-14-diffuse-multiscale-reconstruction.md](2026-10-14-diffuse-multiscale-reconstruction.md) | 2026-10-14 | Diffuse两级1→2复用共享核心，66组/四个负控制通过；同视角弱时缓history RMS降22.6%，预算/时域/Specular保持，视觉与GPU成本待验。 |
| [2026-10-13-ssgi-shared-spatial-reconstruction.md](2026-10-13-ssgi-shared-spatial-reconstruction.md) | 2026-10-13 | Diffuse/Specular共享25tap几何核心、Diffuse移除H/V中间RT/Pass，1.5texel适配避免奇偶子网格；49组与三个负控制通过，Specular回归0、用户画质待确认。 |
| [2026-10-13-diffuse-weak-temporal-diagnosis.md](2026-10-13-diffuse-weak-temporal-diagnosis.md) | 2026-10-13 | 静态时缓0.5抖动：8组真实持久GI回读，RAY/DDA几乎相同、冻结采样降逾99.9%、共享时域有效；Sigma单改仅降9.3%，宽核重建候选待对照，生产源码/原配置不改。 |
| [2026-10-13-shared-screen-mask.md](2026-10-13-shared-screen-mask.md) | 2026-10-13 | 公共 R8／RendererList 与 raw-depth／标量算子，双消费者接入；22 全图对照零误差、47 GPU／32 URP 回归通过，源码／验证输入／证据归档。 |
| [2026-10-13-ssr-framework-rebuild.md](2026-10-13-ssr-framework-rebuild.md) | 2026-10-13 | 旧 SSR 增量 DDA/HiZ 原地替换逐格/slab、SSGI 预算与 RAY 对齐；39 库/39 相机正控、三个负控制与 isolated SSGI-only 24 块计时通过，原内存配置不改，运动/薄前景画质待验。 |
| [2026-10-13-ssgi-dda-wall-timing.md](2026-10-13-ssgi-dda-wall-timing.md) | 2026-10-13 | Medium 实际原场景 M2/Metal 同步墙钟重现 DDA 延迟增加、Diffuse 主导；36 块 / 432 样本与预算控制、严格报告验证归档，生产配置不改。 |
| [2026-10-12-ssgi-dda-integration.md](2026-10-12-ssgi-dda-integration.md) | 2026-10-12 | SST 适配公共库，默认 DDA/RAY 对照、128/256/512 单元与逐 GI 配置历史失效；39 相机组 / 1,152,437 断言、距离/历史错误控制通过，未测 GPU 收益或连续运动画质。 |
| [2026-10-12-screen-trace-library.md](2026-10-12-screen-trace-library.md) | 2026-10-12 | 通用 RAY/DDA/HiZ、按需帧内 RenderGraph 深度金字塔、独立 GPU 首命中与旧 RAY 回归；39 组 / 69,432 断言与负控制通过，真实 SSGI DDA 接线待下一阶段。 |
| [2026-10-12-maskrbr-mainlight-phase.md](2026-10-12-maskrbr-mainlight-phase.md) | 2026-10-12 | MaskRBR v2 主光／峰值归一 HG／角窗，移除 Manual 和 HDR 提取；最终像素角窗、三 Pass／R16，47 GPU／32 真实隔离 URP 控制通过，证据与 v1 输入归属登记。 |
| [2026-10-12-maskrbr-v1.md](2026-10-12-maskrbr-v1.md) | 2026-10-12 | 独立源遮罩径向光束：天空／Layer 物体、HDR 预乘与归一化核、三档预算与长度正交；56 GPU／20 真实隔离 URP 检查通过，源码、验证入口、精选 PNG／报告归档，现有场景与资产保持。 |
| [2026-10-12-interior-screen-debug-retired.md](2026-10-12-interior-screen-debug-retired.md) | 2026-10-12 | 删除无运行引用的 InteriorMapping 专用验证 Shader/meta，通用 Debug 工具保留；README 与布局状态同步，图像验证 skill/reference/helper 仍可复用。 |
| [2026-10-10-validation-artifact-archive.md](2026-10-10-validation-artifact-archive.md) | 2026-10-10 | Hash 复跑工具与历史验证证据归档入口；旧 source/目标/哈希按批准清单登记，活跃基线保留。 |
| [2026-10-10-debug-resource-migration.md](2026-10-10-debug-resource-migration.md) | 2026-10-10 | 通用 Debug Feature / Shader 集中到 Special/Debug，GUID 与 Renderer 绑定保持；旧目录清理、菜单及活动入口同步，Unity 编译与真实 PC Renderer 的两个完整 PNG 验证通过。 |
| [2026-10-10-postprocess-port-structure-pass.md](2026-10-10-postprocess-port-structure-pass.md) | 2026-10-10 | **5 个老搬运包结构对齐**：shader 侧 CBUFFER / include 归位 / 分隔块 / SubShader 状态，feature 侧 Settings 分层 + PropertyToID + sealed + Dispose；清死声明与 4 个备份目录，序列化名与渲染路径不变。Editor.log 证据编译通过；Metal 逐变体与画面未验证。 |
| [2026-10-10-hash-function-extraction.md](2026-10-10-hash-function-extraction.md) | 2026-10-10 | **通用 Hash 库**：五个入口按最终作用与输入域裁决，等价抽取与变体行为合并分别验证；原式/新标准式 CPU 对照、故障控制、HLSL 语法及宏分支通过。Unity / Metal / GPU 未验证。 |
| [2026-10-10-blur-jittered-unification.md](2026-10-10-blur-jittered-unification.md) | 2026-10-10 | **BlurFunction 统一抖动核**：5 / 9 / 13 共用一个固定展开循环与权重表；原接口薄封装，保留分布与归一化。规范及 CPU float32 对照通过；Editor 未运行，实际 Metal 编译 / 样本预算待验证。 |
| [2026-10-09-maskblur-stratified-darkspots.md](2026-10-09-maskblur-stratified-darkspots.md) | 2026-10-09 | **MaskBlur 暗点与两轮 H/V**：纯红 / 常量 GPU 控制证明小遮罩有限采样可产生起伏与漏采；记录等宽分层核及匹配参考。Low / Medium / High 统一两轮，Medium 当前与 High 同配置；本轮 Medium 仅静态检查，Editor 未运行，编译 / 截图待复检。 |
| [2026-11-12-grass-shadow-casting-abandoned.md](2026-11-12-grass-shadow-casting-abandoned.md) | 2026-11-12 | **草放弃投射阴影**：Game 视图「钉在相机上的暗区」= 草写入阴影图那段，摘掉投射后与「主光不投影」逐像素一致；级联数/阴影距离/投射偏移全试过只改形状不改错位 → 删除 `GrassShadowPass`，只保留接收且不做距离淡入淡出。附两个测量坑：窗口截图带缩放会给出假 0 差异；play mode 下风场动画让连续帧差 75%，像素 A/B 必须在编辑态做。 |
| [2026-10-08-rimtoon-maskblur-pbrtoon.md](2026-10-08-rimtoon-maskblur-pbrtoon.md) | 2026-10-08 | **RimToon 退役与 PBRToon 遮罩柔光**：独立 MaskBlur、专用 Mask Pass、PC_Renderer 接入；`1bfef8a` 功能 / `0011167` 删除 49 文件。遮罩、遮挡、参数端点、质量档与 Play 验证通过，用户确认功能无误。 |
| [2026-09-28-ssgi-integration-and-archive.md](2026-09-28-ssgi-integration-and-archive.md) | 2026-09-28 | **SSGI 统一整合与收档清理**：Codex 全天 13 提交完成统一入口（`SSGIFeature` 同帧三路 + 公共时域 + 单次合成），17:33 用量限额中断，收档清理由 Claude 接手——删两份设计骨架（4 文件 `delete_gated`）、移除 `PC_Renderer.asset` 旧 SpecularGIFeature 子资产（运行时探针 `features=2`）、修正 AO/DiffuseGI 文档引用。**可复用**：Codex 会话 jsonl 用户消息在 `response_item.role=user`（非 `user_message`）；中断点查 `thread_history_1.sqlite` 最后 failed turn；`m_RendererFeatureMap` 十六进制串是 List<long> 类型失配的死数据，手改 feature 列表无需维护；跨会话确认不被 auto 分类器承认，删除前需本会话点名确认；`unityctl script eval` 多语句须显式 `return` |
| [2026-09-21-ssgi-consolidation.md](2026-09-21-ssgi-consolidation.md) | 2026-09-21 | **SSGI 家族收敛、SSR 系列退役**：`PostProcess/{SSR,SSPR,StochasticSSR}/` 连目录全删（28 文件走 `delete_gated`）；`ScreenSpaceTrace.hlsl` 迁入 `SSGI/` 根，三处 include 同步改指新路径，消除 SSGI → 待删目录的反向依赖；两份进度骨架迁入 `SSGI/`，新增 Phase 6「统一 Composite 待实施」。**三条可复用经验**：`AssetDatabase.GetDependencies` **不跟踪 HLSL include**（别用它验证 include）；`GetShaderMessages` 的沉默要用**负控探针**先校准（故意 include 不存在路径 → 应报 `Couldn't open include file`），再删旧文件重导入取 0 msg 才算证据；`Assets/Mine/` 下 **Bash 删除被 Edit deny 级联挡住**（`rmdir` 与 `rm -d` 均拒，同命令在 /tmp 通过），而 `delete_gated` 只删文件不删目录 → 空壳目录无合法通道。附「家族私有共享库」第三档归属裁定（规范缺口待 meta-developer 补）与 `.backup_v*` 逐字节可恢复性核对法 |
| [2026-09-21-speculargi-unified-fallback.md](2026-09-21-speculargi-unified-fallback.md) | 2026-09-21 | **SpecularGI 统一反射链落地**：SSSR/GGX 使用 SSR 首命中，SSPR 与显式 Cubemap 依次回退；按 Camera 保存颜色/深度历史；闪烁根因是初版 1/2 分辨率+9 点、来源拒绝/硬钳制，以及空 Cubemap 下 hit/黑色 miss 高方差。最终改为 Medium 1/4、5×5 25 点、连续时域，并用 HistoryWeight 证实时域有效；用户确认效果正确。 |
| [2026-09-21-opencode-era-ledger.md](2026-09-21-opencode-era-ledger.md) | 2026-09-21 | **任务台账（2026-08-10 → 09-21）**：时间基点 = 首个 `opencode-go` 会话 08-10 08:06；按主题聚合已完成任务并指向权威记录；标注 **7 项无 memory 记录的任务**（09-11 水面、09-14/09-15 光照库、09-16 光照文件弃用、08-26 Van Gogh 移植等）；在飞项与 09-21 清理动作。**新会话冷启动入口** |
| [2026-09-21-diffusegi-ssgi-phase3.md](2026-09-21-diffusegi-ssgi-phase3.md) | 2026-09-21 | **DiffuseGI（SSGI Phase 3）落地、事件排序修复与验收**：Intensity=0 位精确、天空不参与 gather、正交可用、三档接线正确、滤波是保边弱平滑（≈4.47%）；**排序修复** = `BeforeRenderingTransparents` → `AfterRenderingSkybox`（让合成早于 `_CameraOpaqueTexture` 拷贝）；旧的「调试 RT 污染 / gather 命中透明几何」两条结论已撤回（截屏伪影）；残留水面变暗已定性为管线路径差异（197 px / −0.027，与 GI 和事件无关）。附离屏 RT 对照采集法与四条工具/API 陷阱 |
| [2026-09-21-ssgi-phase4-ao.md](2026-09-21-ssgi-phase4-ao.md) | 2026-09-21 | **AO（SSGI Phase 4）落地与验收**：SSAO 半球核 / HBAO 水平线积分双模式、四 Pass（Trace/BlurH/BlurV/Composite）、可见度约定 `V`、档位 (除数,方向,步进) = Low(4,4,6)/Medium(2,6,8)/High(2,8,12)；持久化进 `PC_Renderer.asset`（第 8 个 Feature）；离屏对照读数：`intensity 0.0001→1` 只变暗不变亮、天空 100% 可见、无像素 < 0.5、合成公式中位误差 0.0000、两次采集逐字节一致；**三个新陷阱** = 跨帧回读全局纹理必得 `UnityBlack` 4×4 / 后处理色彩分级改写 Debug 灰度 / `SaveAssets` 回写整个会话态（曾把 DiffuseGI 的 `m_Active` 写成 0，已修回）。HBAO 为有意简化版，不得当 Bavoil 2008 等价实现引用 |
| [2026-09-20-rt-readback-pitfalls.md](2026-09-20-rt-readback-pitfalls.md) | 2026-09-20 | **RT 回读与画面判读的四个陷阱**（一次误判复盘）：必须全图统计不能抽样；控制组通过 ≠ 结论成立；**「空」可能正是正确答案**（空与否是场景/档位状态的函数）；**目视判读的印象不是证据**（弱信号画面是歧义的，须先算期望→定阈值→再看图） |
| [2026-09-20-unityctl-tool-pitfalls.md](2026-09-20-unityctl-tool-pitfalls.md) | 2026-09-20 | **unityctl 工具四坑**：`screenshot capture` **不可靠**（5 次仅 1 次落盘、报出的分辨率与产物对不上、丢弃传入目录）→ 取像改用 `screenshot window GameView`；`editor run/stop` 是进程生命周期、**`editor stop` 会直接关掉 Editor**；`script eval` 编译错误不回显真错，且 `-u` 加的是 using 而非程序集引用；**本机 Unity 是非 Hub 布局**（`/Applications/Unity/Unity-6000.3.14f1/Unity.app`），`editor run` 必须带 `--unity-path` |
| [2026-09-20-parameter-layering.md](2026-09-20-parameter-layering.md) | 2026-09-20 | 参数分 Technical/Performance/Artistic 三层：判据是「成本占比 + 是否需要微调」；**半接线参数**（grep 数值字面量而非参数名）；位级等价的字面量参数化；档位表纯函数展开；开关类参数用「0=关闭」；softness 命名错位；blend=0 是 lerp 恒等故不必跳过 dispatch；uniform 绑定契约静态核对 |
| [2026-09-20-temporal-accum-pcss.md](2026-09-20-temporal-accum-pcss.md) | 2026-09-20 | 时域累积抽离为 TemporalFunction.hlsl 共享库 + PCSS 接入；SetComputeVectorParam 与 uniform 宽度必须匹配；Kernel invalid 的真错只在 Editor.log |
| [2026-09-20-snowy-wrapup.md](2026-09-20-snowy-wrapup.md) | 2026-09-20 | Snowy 双 Pass 原型收尾、材质旧参数清理、最终实现说明与旧贴图确认删除 |
| [2026-09-18-parameter-range-policy.md](2026-09-18-parameter-range-policy.md) | 2026-09-18 | 参数 0/1 端点风险统一入口钳制，原型阶段避免逐点冗余保护；Snowy 纹理风效 |
| [2026-09-17-pbrtoon-urp17.md](2026-09-17-pbrtoon-urp17.md) | 2026-09-17 | PBRToon 五 Pass 实例化/Stereo 与 URP 17 结构迁移，保留原材质算法 |
| [2026-08-04-water-caustics-screen-independent.md](2026-08-04-water-caustics-screen-independent.md) | 2026-08-04 | 水体焦散屏幕无关化：ddx/ddy 基底分析 + 常数 sceneDet + 世界空间 corrDet |
| [2026-09-02-starrynight-wheat-bands.md](2026-09-02-starrynight-wheat-bands.md) | 2026-09-02 | TheStarryNight 麦田前景收尾：多层横带 + 循环位移回卷 + SKY/MOUNT/WHEAT 三分类命名 |
| [2026-09-03-standard-code-window-family.md](2026-09-03-standard-code-window-family.md) | 2026-09-03 | standard 补代码框架(standard-shader.shader/standard-script.cs) + renderpass 双变体合并 + postprocess 文档并入 README + window 家族新开 |
| [2026-09-03-render-hlsl-template-families.md](2026-09-03-render-hlsl-template-families.md) | 2026-09-03 | render 家族落地(直写单 Pass + 复杂材质对) + hlsl 新家族：Special/HLSL 共享库三档依赖决策表 + 私有/共享拆库裁决 |
| [2026-09-17-uv-aspect-anisotropy.md](2026-09-17-uv-aspect-anisotropy.md) | 2026-09-17 | UV 空间各向异性：屏幕 UV 内做 R/S 必然剪切/拉伸 + 逆映射语义 + TRS2D_InverseTransformUV |
| [history.md](history.md) | — | 已归档记忆时间线，逐日一句 |
