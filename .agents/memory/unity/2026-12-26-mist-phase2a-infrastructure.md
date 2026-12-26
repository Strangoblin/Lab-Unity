# Mist 2.5D 雾场阶段 2A 基础设施与测试场景（2026-12-26）

按 `Lab Unity 2 5d Fog And Ssc Mesh Plan.md` 完成阶段 2A 落地，全部文件收口于 `Assets/Mine/Scripts/FieldManager/Mist/`，零修改 `PC_Renderer.asset` / `IA_Renderer.asset` / `PC_RPAsset.asset`。

## 实现

- **数据层与注册契约**：
  - `MistFieldBindings.cs`：键 `"Mist"`，发布 `_MistGroundHeightTex`（`RFloat`）、`_MistStateTex`（`ARGBHalf`）、`_MistVelocityTex`（`RGHalf`）、`_MistPressureTex`（`RHalf`）及 `_MistFieldWorldToUV / DomainParams / TexelParams / HeightParams / VerticalBounds / Valid / Time / Version`；禁用或注销时回退中性黑纹理与 `_MistFieldValid = 0`。
  - `MistFieldProvider.cs`（`FieldOrder = 0`，晚于 `Wind = -200` 与 `Wave = -100`）：`SnappedCenter` 纹素网格吸附（精确整数 `_DeltaPixels`）、Play Mode 首帧初始化后延后至 `LateUpdate` 对齐角色/交互快照、30 Hz 固定步进累加器、Edit Mode 预览同步、Ping-Pong 状态 RT 生命周期与 `GizmoCanvas.WireBox` 包围盒显示。
  - `MistField.compute`：`[numthreads(8,8,1)]` `ClearMistBuffers` 与 `ReprojectAndFade`（整数重投影、越界清 0、复用 `InteractionDomainEdge.hlsl` 按位移吸收淡出、外圈压力 Dirichlet `p = 0`）。
  - `MistField.hlsl`：统一采样入口（`SampleMistGroundHeightWS`、`MistBaseHeightWS`、`SampleMistStateWS`、`SampleMistVelocityWS`、`SampleMistPressureWS`）。
- **零资产改动正交地表高度捕获**：
  - `MistGroundHeightCapturePass.cs` + `MistGroundHeightCapture.shader`（`Mist/GroundHeightCapture`）：通过 `RenderPipelineManager.beginCameraRendering` 仅在 `MistFieldProvider` 的禁用正交相机提交 `SingleCameraRequest` 时注入，复用 `IA_Renderer`（index 1），事件排在 `BeforeRenderingPostProcessing`（晚于 `InteractionFeature`）。
  - 关键坑点：`IA_Renderer` 挂载了 `TransparentDepthMergeFeature`（要求 `ForcePrepass` 真实深度附件），捕获相机的 `UniversalAdditionalCameraData.requiresDepthOption` 必须设为 `CameraOverrideOption.On`（设为 `Off` 会触发 `SetRenderAttachmentDepth is called on a texture that has a color format R32_SFloat`）。
  - 触发策略：仅初始化、`_DeltaPixels != 0` 或 `MarkGroundDirty()` 时捕获；静置 0 渲染开销。Pass 1 用 `DepthOnly`（`RenderQueueRange.all`，`Layer 0 | Layer 6`）写私有 `D32_SFloat`，Pass 2 按正交 `near > 0` 线性解码为世界空间 Y 写入 `RFloat` `GroundHeightRT`。
- **HDR 阶段 AABB 体积雾与 Debug 视图**：
  - `MistRenderSettings.cs`（`Resources / Technical / Performance / Artistic / Event / Debug` 分层，三档纯函数 `Low: 1/4 res 12 步` / `Medium: 1/2 res 16 步` / `High: 1/2 res 24 步`，双精度噪声滚动相位避 `_Time` float32 抖动）。
  - `MistRenderPass.cs`（RenderGraph，默认 `BeforeRenderingPostProcessing`，强制禁止 `AfterRenderingPostProcessing`）+ `MistFeature.cs`（可后续挂入 `PC_Renderer`）+ `MistRenderController.cs`（场景级 `beginCameraRendering` 注入，免改 `PC_Renderer.asset`）。
  - `Mist.shader`（`Mist/Mist`）+ `MistIntegration.hlsl` + `MistLighting.hlsl`：统一高度公式 `BaseY = lerp(FixedWorldY, GroundY, TerrainFollow)`、IGN 抖动、双层程序化噪声、HG 前向散射与底暗顶亮着色、三段式无缝积分（域前全局解析 → 域内按 `MistDomainEdgeFade` 平滑过渡 → 域后全局解析，无双重消光）、4-tap 深度感知双边上采样（`bilateralDepthWeight = 28`）及 5 种 Debug 可视化模式（`GroundHeight / MistState / MistVelocity / MistBuffer / DomainMask`）。颜色属性声明于 `Properties` 块确保线性色彩空间正确转换。
- **测试场景**：`MistDemo.unity`（由 `Validation~/BuildMistDemo.cs` 幂等生成），含 `160×160 m` 山谷/不对称山脊地形、陡石墙（顶 10.0 m）、高架石桥（面 7.5 m）、Layer 6 参照面（顶 3.0 m）、域外远景石柱、`MistFollowTarget`、`FieldManager + Wind + Mist`、`MistRenderController` 及 `Global Volume`。

## 验证（Unity 6000.7.1f1 / URP 17.7.0 / D3D12）

- 编译：`unityctl asset refresh` 编译通过，0 error；`Mist/Mist`、`Mist/GroundHeightCapture` `ShaderUtil.GetShaderMessages` 0 error，`MistField.compute` 双核存在。
- 回归：`Assets/Mine/Scripts/FieldManager/Validation~/FieldChecks.cs` 9 passed / 0 failed / 1 skipped（`RenderScene` 持有 Wave，与既有基线一致）。
- 阶段 2A 自动化校验（`Validation~/MistPhase2AChecks.cs`，5/5 passed / 0 failed，0 error）：
  - 注册表顺序：`Wind (-200) < Wave (-100) < Mist (0)`，中性回退正确。
  - `GroundHeightRT` 精度与朝向（无 Y 翻转）：`valley=1.45`、`ridgeX=17.96`、`ridgeZ=21.43`、`wall=10.00`、`bridge=7.50`、`layer6=3.00`（几何体实测误差 0.00 m）。
  - 静置零开销与吸附重投影：静置 10 步 `GroundCaptureCount` 不增加；亚半纹素微移（0.12 m）不移动 `SnappedCenter`、不重捕；移动 +4.0 m（+8 纹素）精确平移 4.0 m 并仅重捕 1 次。
  - 视觉与离屏取像（960×540，`tmp/sessions/2026-12-26-mist-phase2a/`）：`00_no_mist_baseline`、`01_follow0_valley`、`02_follow05_hybrid`、`03_follow1_blanket`、`04_provider_disabled_global`、`05_debug_ground_height`、`06_debug_domain_mask`、`07_camera_inside_volume` 均经视觉检视通过（`clean_vs_follow0 RMS=0.1824`、`follow0_vs_follow1=0.0855`、`clean_vs_global=0.0638`、`clean_vs_debugGround=0.3896`、`insideLuma=0.6018`）。

## 未验证与待办

- 尚未实测：Metal / macOS 平台、Play Mode 长时间角色连续奔跑跟随、XR / 正交主相机、阶段 2B（7 Kernel 流体模拟）与阶段 2C（正交交互 `FogInputRT`）。
- 离线补充说明：用户提供的 `https://share.gemini.google/oa4pjEtbxmas` 未能通过内置浏览器加载，当前方案以本地 `Lab Unity 2 5d Fog And Ssc Mesh Plan.md` 与用户确认边界为准。

## 迭代补充（2026-12-26 晚：FieldManager 预制体挂载与雾体造型强化）

- **FieldManager.prefab 挂载 `Mist`**：通过 `Validation~/UpdateFieldManagerPrefab.cs` 在 `Assets/Mine/Scripts/FieldManager/FieldManager.prefab` 下挂载 `Mist` 子物体（`MistFieldProvider` + 禁用正交子相机 `Mist Ground Camera`），`MistDemo.unity` 改为直接实例化该预制体（仅在干旱山谷演示中临时关闭实例的 `Wave` 子节点）。
- **修复 Prefab Stage / OnEnable 重入 URP `Blitter` 报错与重复键自禁用**：
  - `MistFieldProvider.OnEnable()` 与 `CaptureGroundHeight()` 跳过 Prefab Asset / Prefab Stage（避免双击预制体编辑时与活跃场景冲突自禁用 `m_Enabled: 0`）。
  - `SimulateField()` 不再同步调用 `SubmitRenderRequest()`（改为标脏并由 Play Mode `LateUpdate` / Edit Mode `EditorTick` 安全提交），彻底消除场景加载/预制体实例化重入 `UniversalRenderPipeline` 导致的 `Blitter is already initialized`。
  - `BuildMistDemo.cs` 补齐「目标场景为唯一已打开场景时先建垫片场景再关闭」的就地重建流程。
- **强化雾体造型**：`MistIntegration.hlsl` 引入域扭曲 3 倍频旋转 FBM 并展开动态范围、雾顶高度起伏（`billowAmplitude`）、随高度增强的阈值侵蚀、低 `TerrainFollow` 下按雾顶包络收紧 AABB 上界（`Medium` 步数 16→20）；`MistLighting.hlsl` 加入沿主光方向 1-tap 自阴影探针（`lightShadowDistance`）。
- **复测**：`MistPhase2AChecks` 5/5（`clean_vs_follow0 RMS=0.1980`、`follow0_vs_follow1=0.1521`）、`FieldChecks` 10/10，零报错，离屏视觉检视确认雾团轮廓与受光/背光层次明显。
