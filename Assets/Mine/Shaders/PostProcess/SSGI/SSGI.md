# SSGI — AO、DiffuseGI 与 SpecularGI 统一管线

入口为 `SSGIFeature.cs`，Renderer 中只需启用一个 SSGI Feature。现有 AO、DiffuseGI、SpecularGI Feature 保留独立运行能力，供对照和回退；同一 Renderer 不应同时启用独立 Feature 与统一 Feature，否则效果会重复合成。

## 输入、输出与帧内顺序

在统一 SSGI 的 `Switches` 参数组中配置 Diffuse 和 Specular 的 `Depth Input`。Diffuse GI 默认 **Opaque**，Specular GI 默认 **Opaque + Transparent**。**Opaque + Transparent** 读取 `TransparentFeature` 发布的 `TransparentDepth` 与 `TransparentNormal`。接收几何在没有透明法线时使用 URP 相机深度与法线；透明表面更近时改用透明接收面，滤波 guide 与 Composite 同步使用该接收面。统一入口在 `BeforeRenderingTransparents`（`TransparentCameraPass` 之后）直接复用 `TransparentFrameResources.ColorBeforeTransparents` 不透明 HDR 快照，仅在共享快照无效时回退自行 Blit；若合成也在 `AfterRenderingSkybox` 执行，直接读取当时的相机色。较晚的合成会读取同帧快照追踪，最终合成底图仍来自所选事件。

| 选项 | 追踪行为 |
|---|---|
| Diffuse · Opaque | 只使用不透明命中面及其颜色 |
| Diffuse · Opaque + Transparent | 接收面优先使用更近的透明深度/法线，并沿射线检查共享遮挡深度，命中遮挡时贡献为零 |
| Specular · Opaque | 从不透明颜色快照取色，未命中按原有置信度回退环境反射 |
| Specular · Opaque + Transparent | 接收面优先使用更近的透明深度/法线，沿不透明命中之前的射线检查共享遮挡深度，命中遮挡时回退环境反射 |

`Opaque + Transparent` 通过 `SSGI_SelectReceiver` 在 Trace、Spatial Resolve / Upsample、Diffuse Resolve 与统一 Composite 中选择透明接收面；`SSGI_TRANSPARENT_DEPTH` 控制深度遮挡，`SSGI_TRANSPARENT_NORMAL` 控制透明接收面，两者独立绑定。

Transparent 管线按 `TransparentDepth` LightMode 收集所有队列的遮挡面。`Transparent.Depth` 在透明绘制前写入不透明队列，`Transparent.Depth.Surfaces` 在 `AfterRenderingTransparents` 将 Water 等透明队列的深度写入同一附件，保留每像素最近层。SSGI 默认在两次写入后直接读取该附件。若提前到透明绘制前，只能使用当时已写入的深度。水面仅参与射线遮挡，追踪取色仍来自不透明快照。见 [TransparentFeature](../../../Special/Renderer/Transparent/README.md#相机空间)。

### 漫反射输出与运动矢量

在 `Switches → Diffuse Color Output` 选择输出。三种模式都从屏幕空间追踪漫反射。更新帧共用一次 Trace 和空间重建。Specular GI 继续使用屏幕路径。

| 模式 | 漫反射输出 | 没有有效接收器时 | 漫反射何时申请 Motion |
|---|---|---|---|
| Screen | 屏幕结果 | 照常输出 | 屏幕时域权重大于零或使用隔帧更新 |
| Vertex | 只重绘注册网格，按有效权重淡入淡出 | 漫反射贡献为零，保留场景与其他分量 | 不申请 |
| Hybrid | 按顶点有效权重从 Screen 插值到 Vertex | 使用 Screen | 与 Screen 相同 |

Vertex 和 Hybrid 使用 [SSVGIManager](../../../Scripts/SSVGIManager/README.md)、`SSVGIGather.compute` 和 `Hidden/SSGI/VertexDiffuse`。Demo 的 Renderer 只启用 SSGIFeature，输出为 Vertex。新建 Renderer 默认 Screen。序列化值保持 Screen = 0、Hybrid = 1、Vertex = 2。

- 在管理器中使用 **Update Receivers** 生成物体空间点布局。**GI Mode** 选择静态实例缓存、相机动态历史或两者共存。它和控制未覆盖像素回退的 **Diffuse Color Output** 各自独立。
- 有布局时，Gather 将本帧空间重建结果采集到实例的 GI 点。静态缓存由多相机共享，每台相机独立推进 LOD 和观测历史。Stage 升档可额外触发采集。未迁移且无布局的旧场景继续用原网格顶点插值。
- 按不透明深度匹配的接收器写入 RGBA16F。RGB 为预乘的漫反射，A 为有效覆盖。Stage 各档的颜色与覆盖按相同权重相加。统一合成使用 `vertex.rgb + screen.rgb * (1 - saturate(vertex.a))`，有效黑色也可覆盖屏幕信号。管理器强度缩放表面点贡献，SSGI 的 Diffuse GI 强度再缩放整路漫反射。
- **Preview** 中的 GI Only、Screen Input、Vertex Distribution 及权重等诊断绕过统一照明合成。Screen Temporal 对照视图使用屏幕时域滤波，可在 Vertex 下申请 Motion。

统一入口在相机入队前重新设置输入。已启用的 AO 或 Specular GI 开启时域滤波时，会独立触发 Motion。缺少时域 Shader 时不为其请求运动矢量。独立 AO、Diffuse GI 和 Specular GI 的请求取决于各自的时域 Shader 与混合权重。其他 Feature 或相机设置仍可能触发 URP 生成运动矢量。

### 漫反射隔帧更新

`Performance → Diffuse Update Rate` 控制 DiffuseGI 追踪、空间重建和顶点采集。默认 `Auto` 在 Vertex 或 Hybrid 存在有效接收器时跟随 `SSVGIManager.vertexUpdateRate`，Screen 与 Hybrid 的无接收器回退逐帧更新。显式选择 `Every Frame`、`Every 2 Frames` 或 `Every 4 Frames` 可覆盖三种模式的频率。AO、Specular GI 和合成保持逐帧。

每台相机独立计数。隔帧档前八次逐帧预热，随后每两帧档在第 10、12 帧更新，每四帧档在第 12、16 帧更新。重置顶点历史、接收器变换或重新启用时，下一次渲染立即观测。纯 Vertex 跳帧时直接按当前几何重绘历史，无需漫反射屏幕重投影。

Screen 与 Hybrid 跳过追踪时，由 `SSGI.DiffuseGI.Reproject` 复用上一帧漫反射。相机跳切、缺少运动矢量或历史不可用时立即重新追踪。重投影越界或深度不匹配的像素在下一次追踪前可能缺少屏幕漫反射。为避免用黑色污染下一帧，这些像素在漫反射历史中以负 alpha 标记。快速运动或透明表面占比高时建议选择每帧更新，现有重投影仍使用相机深度与运动矢量。

```text
Opaque + Skybox → 不透明取色输入（优先复用 TransparentFrameResources.ColorBeforeTransparents）
  ├─ AO → 屏幕时域 ────────────────────────────────────┐
  ├─ DiffuseGI（Screen）→ 3×3 两级 A-Trous → 低分时域 → Resolve ┤
  ├─ DiffuseGI（Vertex/Hybrid）→ 3×3 两级 → Resolve → Vertex/全分时域 ┤
  └─ SpecularGI（RasterPass）→ 屏幕时域（B10G11R11）────┘
                    ↓
            SSGI.Composite → cameraColor
```

`Event → passEvent` 仍由统一入口控制，默认 `BeforeRenderingPostProcessing`。需要让透明折射的背景看到统一 GI 时可选择 `AfterRenderingSkybox`，该事件早于 URP 的 `_CameraOpaqueTexture` 拷贝，也早于共享深度在 `BeforeRenderingTransparents` 的采集。共享深度尚未记录、关闭或布局不兼容时使用 Opaque。同事件下需让 TransparentFeature 先记录。两条追踪均从本帧基础取色输入开始。全屏时域、相机历史和最终合成由统一入口持有，`SSGITemporalFilter` 每相机只保留一对眼深度历史，每个启用的模块各保留一对颜色历史；三路复用同一个 Shader 的运动向量重投影、深度拒绝与失效判定；每路使用独立 Material，避免 RenderGraph 中不同 Blend 参数串用。Specular 默认采样 Unity 环境反射图并按 URP 解码 HDR，不再配置自定义 Cubemap，也不使用 `SampleSH`。

DiffuseGI / SpecularGI 的低分辨率空间阶段共用家族私有 `SSGISpatialFilter.hlsl`：Specular 沿用 5×5 重尾核 `SSGISpatial_Resolve`（并在 `roughness <= 0.02` 时完全跳过空间滤波 Pass 与中间 RT），Diffuse 使用 3×3 重尾核 `SSGISpatial_Resolve3x3`（固定眼深尺度 0.5、法线幂 32，Fine 步幅 1 → Coarse 步幅 2，两级合计 18 tap 且由独立 Material 绑定，避免 stride 覆盖）。Specular 在 wrapper 层按粗糙度自适应半径与距离自适应眼深尺度，并将四点上采样升级为切平面距离引导与有效表面回退（详见 [SpecularGI](SpecularGI/SpecularGI.md#远景反射开发规划与测试场景)）。DiffuseGI 历史签名版本为 `w=4`；纯 Screen 模式与独立 DiffuseGI 的时域滤波前移至低分辨率（Trace 网格）再做全分辨率 4-tap 双边 Resolve，VGI（Vertex/Hybrid）路径维持全分辨率 Resolve 后再供顶点采集。

Diffuse 保留法线有效性/归一化和加权 confidence，Specular 保留原始法线权重/中心 fallback/中心 alpha；各自四点上采样不变，Diffuse 原 `depthSigma` 仍作严格上采样 guide。不共享方向、BRDF、环境回退或合成语义。多尺度可能平滑真实间接光细节，几何边缘和运动画质仍需人工确认，细节见 [DiffuseGI](DiffuseGI/DiffuseGI.md#共享空间重建)。

2026-10-14 两级版本：66 组相机/空间/消费者/历史验收与四个负控制通过；固定当前复制视角、640×360、Medium/DDA、时缓 0.5 的生产 history 帧差 RMS 下降约 22.6%，平均亮度约 +0.29%。该结果仅描述这次静态对照，不是 GPU 提速、运动画质或噪声完全消除的结论。入口与冻结单遍基线说明见 [Validation README](Validation~/README.md)。

DiffuseGI 同日后续采样试验保持两级核与预算，采用块级平移数字网和每条射线自身区间内的径向抖动；只将 Diffuse 历史实现版本升为 `w=3`。固定静止视角、Medium/DDA、时缓 0.5 的采样 A/B/A 中，原始 Trace 帧差 RMS 另降约 14.2%，持久 history 帧差 RMS 另降约 15.4%、时间方差降约 31.9%、均值约 +0.10%；重复基线统计漂移受 0.2% 界限检查。不是 STBN、冻结方向或缩窄半球，也不是已消除抖动或 GPU 提速，不能直接相加前次降幅。详见 [采样说明](DiffuseGI/DiffuseGI.md) 和 [专属验证](Validation~/README.md#sequence-comparison)。

## 时域历史

统一入口对各路空间结果分别调用 `SSGITemporalFilter.Resolve`，将结果直接写入各自历史纹理的另一侧，再写一次全分辨率深度历史。当前档位使用 AO 0.85、DiffuseGI 0.9、SpecularGI 0.5 的最大历史权重；各值可单独调节至 0（关闭历史混合）。相机断帧、尺寸变化、明显矩阵跳变、运动向量缺失或前帧深度不匹配时，本帧直接采用空间结果。模块关闭再开启时也会检查其颜色历史是否仍在正确的双缓冲侧。

采样帧计数与历史双缓冲计数分离；公共时域 Shader 可用且产生信号时，即使权重为 0 或运动向量不可用也推进采样序列。独立 Feature 需要指定 `SSGITemporal.shader` 才启用公共时域阶段。逐帧模式下某路权重为 0 时直接使用空间结果，跳过该路历史写入并使旧历史失效；若所有路均为 0，也跳过共享深度历史写入。Screen 和 Hybrid 隔帧模式下 DiffuseGI 即使权重为 0 也保留颜色与深度供跳帧重投影，更新帧仍直接采用空间结果。已有纹理不会因零权重释放，重新启用首帧拒绝历史，次帧在条件满足时恢复。三路强度均为 0 时统一 Pass 不入队，并使该相机历史失效；不改变其他 Feature 的输入请求。历史颜色按通道独立分配尺寸与格式：AO 为全分辨率 `R16_SFloat`，DiffuseGI 在纯 Screen / 独立模式下为低分辨率（Trace 尺寸）`R16G16B16A16_SFloat`（VGI 路径维持全分辨率），SpecularGI 为全分辨率 `B10G11R11_UFloatPack32`（不支持时回退 `R16G16B16A16_SFloat`），共享深度历史为全分辨率 `R16_SFloat`。1080p 下持久历史总显存约 `35.3 MB`（原 `83.0 MB`）。有效透明深度的启用状态参与对应颜色信号的历史失效；当运动向量不可用或处于 Edit Mode / 同帧多渲染时，自动通过 `_SSGIPreviousViewProjection` 相机矩阵重投影，且采样深度对齐像素中心以保证低分时域静止零漂移。

各路历史按实际参数和深度布局比较配置签名。AO 包含模式、有效半径、偏移、角度、深度滤波、采样档位和独立模式的距离衰减；GI 包含后端、几何参数、采样档位和空间滤波。SpecularGI 包含 Roughness、画面内天空盒/体积云开关状态、默认环境纹理身份、更新计数和 HDR 解码参数，独立 DiffuseGI 包含 Distance Falloff。签名变化只拒绝受影响通道本帧的旧颜色，不清空或重新分配历史，也不改变共享深度双缓冲。Unity 纹理更新计数不保证覆盖所有原地 GPU 更新。深度描述符与 RTHandle/动态比例变化逐通道检查；只改最终合成强度、接收反照率或非零 Temporal Blend 不失效。

## 几何追踪后端

统一 SSGI 面板的 `Trace` 提供 `DDA`、`Ray`、`HiZ` 三种模式，同时控制 DiffuseGI 与 SpecularGI；默认 DDA。独立 DiffuseGI / SpecularGI Feature 在各自顶层提供同样的 Trace 设置。射线长度、厚度与偏移仍由各分量分别配置。后端为 Trace Pass 局部关键字变体，参数与关键字先存入 PassData，再在执行阶段绑定。

旧统一配置首次初始化时以 Diffuse 的旧后端、HiZ 开关和金字塔资源为准，合并为新的统一 Trace；若旧的 Diffuse 与 Specular 选择不同，Specular 会同步到 Diffuse 的旧选择。独立 Feature 分别迁移各自的旧设置，初始化后的新选择不再被旧字段覆盖。

`ScreenSpaceTrace.hlsl` 保留 `SST_Trace` 调用签名，适配 [通用步进库](../../../Special/Renderer/ScreenSpaceTrace/README.md) 的 `ScreenTrace_TraceDDA/TraceRay`；追踪 shader 显式 include RayStep → ScreenTrace 后再 include SST。Diffuse 在多射线循环外准备共享追踪上下文和配置，单射线入口仍兼容 `SST_Trace`；公共库仍逐射线验证输入。AO、Temporal、Composite 仍只使用原 SST 深度辅助，不新增追踪依赖。Trace Pass 需 shader target 4.5，本轮只在 Metal 验证，不作为低规格平台回退保证。

| 档位 | Diffuse Trace 宽高比例 | Specular Trace 宽高比例 | Diffuse 射线数 | Diffuse RAY/DDA 样本 | Specular RAY/DDA 样本 |
|---|---:|---:|---:|---:|---:|
| Low | 1/8 | 1/8 | 4 | 24 | 32 |
| Medium | 1/4 | 1/4 | 6 | 48 | 64 |
| High | 1/3 | 1/2 | 8 | 64 | 96 |

2026-10-15 仅再平衡 Diffuse High 的工作网格，以少量细节取舍减少追踪工作量；AO/Specular High 保持 1/2。Diffuse 的射线/步进预算和两级重建不变，不缩小半球或提高时缓；旧 1/2 High 历史通过已有分辨率签名只拒绝 Diffuse。实际耗时与质量代价见 [Timing](Timing.md#diffuse-high-性能再平衡2026-10-15)。

DDA 按旧 SSR 框架预计算屏幕位置、`1/w` 与 `eyeDepth/w` 增量，循环累加，按固定投影样本检测穿越并二分；采样真实有效相机深度，不逐格，也不做解析 slab 求交。近平面/视口裁切后距离仍相对原世界起点，基础采样覆盖完整可见片段，不恢复旧 StepSize 缩短覆盖。厚度为线性眼深单位。RAY 保留原等世界距离样本和 6 次二分。预算数值统一，但位置分布及薄前景漏追风险不同，不保证等画质。

RAY/DDA 完成固定采样无命中返回 `MISS` 或 `LEFT_VIEW`，不再将未覆盖的像素解释为 `BUDGET`；HiZ 的回退/细查仍可能耗尽预算并返回 `BUDGET`。效果层的 Diffuse 零贡献、Specular 环境反射回退不变，不自动重跑 RAY。诊断字段只供按需使用，不新增调试 RT。DDA 不调用深度金字塔服务；HiZ 为实验性模式。退役论文版仅保留 [文档参考](../../../Special/Renderer/ScreenSpaceTrace/README.md#退役方案仅文档参考)，不留并行源码。

使用 `HiZ` 时，需在同一个 Trace 面板将 `Assets/Mine/Special/Renderer/ScreenSpaceTrace/ScreenSpaceDepthPyramid.compute` 指定到 `Depth Pyramid Shader`。统一入口的两路同帧共享一份设备深度金字塔（Reversed-Z 存 `-raw`，保留远景 1000m+ 完整 float32 精度、无分支 `min` 归约且建 Mip 0 免 `LinearEyeDepth` 除法）；独立 Specular 在透明物之后执行，使用单独的深度阶段标识。缺资源、部分视口、动态尺寸、XR 数组或未 resolve 的 MSAA 等不支持条件在 CPU 侧回退 DDA，并发出一次警告；Shader 另外核对实际深度尺寸和 UV 比例，不匹配时直接返回 `UNAVAILABLE`（不再将整套 DDA 编入 HiZ 变体，降低寄存器压力）。统一模式切换会分别失效受影响的 Diffuse 与 Specular 历史，不影响 AO。HiZ 采用保守 Cell-Boundary 精确求交与有符号设备深度空间无除法线性前推（先跳过起点像素防斜地面自命中，循环内 `dEnter`/`dExit`/`sPlane` 全部为纯乘加，仅在 `mip == 0` 命中判定时解眼深；SpecularGI 额外启用深度自适应厚度与前景背面继续步进），金字塔构建采用 LDS 多级合并降采样并将全部归约合并为单个 RenderGraph Compute Pass（全分辨率仅需 2 个 Pass，保证 D3D12 逐级 UAV 同步），且 DiffuseGI 仅在 Trace Pass 绑定金字塔，不再延长其在 Spatial/Resolve/Composite 的生命周期。时域阶段（`SSGITemporal`）在 Edit Mode / 同帧多次渲染时自动使用 `_SSGIPreviousViewProjection` 相机矩阵重投影（避免 SceneView 中 `_MotionVectorTexture` 为零造成拖影）。迭代预算上限仍为 `2 × maxSteps`。

## 命中面朝向判定与薄壳

Diffuse 每条射线命中后过一道背面剔除（`dot(hitNormal, -ray) <= 0` 判为假命中），Specular 用同一个朝向做 `smoothstep(0, 0.1, facing)` 置信度衰减。这条判据合法，前提是 `_CameraNormalsTexture` 存的是**几何朝向**——也就是只在**不透明闭合物**上合法。

草叶是薄壳：`GrassWind.shader` 的 DepthNormals Pass 写入的是贴合地形的**着色法线**，竖直叶片也报告自己是地面，于是背向判定把整片草地判成假命中，地面 DiffuseGI 全黑。这条前提也无法从深度缓冲反推：草冠的深度场本身就是一张准地形高度场，由它重建的几何法线同样接近 ±up（实测草 70.0 % 判闭合、地表 69.9 % 判闭合，等于抛硬币）。

所以改由**生产者自己声明**：`_CameraNormalsTexture.a` 写 `-1`（`SSGI_THIN_SURFACE_FLAG`）表示薄壳/双面；URP 现状下其余不透明几何该通道为 `+1`、天空为 `0`，两者都按闭合面处理。`SST_HitSurfaceIsClosed(uv)` 为假时：Diffuse 退回纯深度判据（只保留 `depth < normalBias` 的拒绝），Specular 令 `facing = 1`、只保留屏幕边缘衰减。生产者见 `GrassWind.shader` 的 `FragNormals`。

> `ScreenSpaceTrace.hlsl` 现在会采样 `_CameraNormalsTexture`，include 它的 shader 必须同时声明 `DeclareDepthTexture.hlsl` 与 `DeclareNormalsTexture.hlsl`。少一条声明在 Metal 上只报 `undeclared identifier '_CameraNormalsTexture_TexelSize'`，整个 shader 退化成 error shader——现场表现是「改了 Diffuse 却一点反应都没有」。排查时先跑 `ShaderUtil.GetShaderMessages`，不要先怀疑着色器缓存。

## 合成语义

AO 输出可见度 `V`，DiffuseGI 输出尚未乘接收反照率和强度的间接辐亮度近似，SpecularGI 输出空间与时间滤波后的反射辐亮度；屏幕反射低置信度时回退到 Unity 默认环境反射图，不再计算假平面反射。统一 Shader 按以下顺序合成：

```text
AOFactor = 1 - saturate((1 - V) × AOIntensity)
Color    = Scene × AOFactor
Color   += DiffuseGI × DiffuseIntensity × AOFactor
Color    = lerp(Color, SpecularGI, saturate(SpecularIntensity × Fresnel))
```

AO 固定乘到原场景色和新增 DiffuseGI。Forward 后处理无法拆出场景色中的直接光与环境光，因此这里不是严格的“仅遮蔽间接光”。DiffuseGI 使用白色接收反照率近似；不能把已经受光的场景色当作材质反照率，否则会重复计入光照。相较旧版 0.8 的全局颜色，DiffuseGI 可能变亮，可用统一强度调节。SpecularGI 沿用原有 Fresnel 混合，不把反射辐亮度当成无条件加法项。

统一和独立入口的 AO、Diffuse、Specular 强度范围均为 0–10，运行时也按该范围钳制。AO 遮蔽量和 Specular 的 `Intensity × Fresnel` 混合权重仍饱和到 1；Diffuse 保持线性加法。强度 1 的既有合成公式不变。

## Renderer 配置与调试

初次集成曾在 `Assets/Settings/PC_Renderer.asset` 启用统一 SSGI。2026-10-12 接线核对时 PC Renderer 未包含 SSGI；2026-10-13 性能排查时已配置并启用统一 Feature。两轮验证均未保存或改写场景 / Renderer 配置。使用时在实际相机使用的 Renderer 上绑定统一 Feature，勿与独立 GI Feature 同开。统一 Debug 提供 AO、DiffuseGI、SpecularGI 分量视图，各子模块原有 Debug 只在独立 Feature 使用。

统一 Inspector 的「Technical · Modules」只保留各模块的 Shader、追踪几何与滤波参数；Specular 天空使用 Unity 默认环境反射图。三个模块的性能档位集中在 Performance，强度集中在 Intensity，历史权重集中在 Temporal。三路 Trace 工作尺寸在 Low 为宽高各 1/8、Medium 各 1/4；High 的 Diffuse 为各 1/3，AO/Specular 仍为各 1/2，非整除尺寸统一向上取整；各路的射线或步进预算仍独立。统一面板不再暴露 Artistic 组：AO/DiffuseGI 的距离衰减固定为 0，Scene AO 固定为 1，接收反照率固定为白色；全局 Specular Roughness 是缺少逐像素材质数据时的近似值，保留在 SpecularGI 技术设置中。每路 Intensity = 0 即跳过该路追踪和历史解析，无额外启用开关。Debug 是统一合成的分量视图。独立 AO、DiffuseGI、SpecularGI Feature 各自保留 Settings（技术参数）和 Controls（性能、强度、时缓、艺术与独立调试），供单模块对照。\n\n性能档位决定固定采样预算和工作分辨率；AO 世界半径只控制遮蔽覆盖，不改变循环次数。

## 验证与限制

2026-09-28 初次集成在 SampleScene 的 Main Camera 上，以同一个 256×144 离屏目标逐项切换模块，较全关基线的采样像素差异为 AO 1208、DiffuseGI 146、SpecularGI 1778、全开 1808；四个 Shader 强制导入均为 0 消息，Play Mode 运行无错误日志。该测试证明三路已接入真实管线，不代替 Game View 的主观画质检查。

公共时域重构后四个 Shader 强制导入均为 0 消息，Play Mode 连续运行时相机历史推进到第 3 帧，三路颜色历史均已写入，且无错误日志。此检查不代替 Game View 的闪烁、拖影和快速镜头运动观测。SpecularGI 的追踪/空间阶段仍使用 Unsafe Pass；后续先用 Profiler 衡量中间 RT 与该 Pass 的开销。该次历史验收使用不透明几何和旧版统一输入。

### 2026-10-12 DDA 接线验证

以下为退役逐格实现的历史验收记录，不代表当前增量 DDA 的完整几何覆盖合同；当前验证入口已改为固定样本/穿越与历史接线验证。

Unity 6000.3.14f1 / URP 17.3.0 / Metal，实际 Game camera 的 `SingleCameraRequest` 与 RenderGraph：**39 组 / 1,152,437 断言通过**。覆盖 189×101、321×179、97×61 的透视/正交深度网格、首命中 UV/世界距离、near/离屏起点裁切、薄前景与稀疏 RAY 控制、显式 BUDGET；统一/独立入口 × 两后端 × 三档与有效 uniform/关键字；逐 GI 历史失效、无关参数不失效、无重分配、双相机与尺寸失效；验证恢复原 Renderer 实例、Feature 引用与 Active。

冻结的接线前 RAY shader/追踪源码作基线：Diffuse 三档最大 RGB 差异不超过 `3.05175781e-5`，Specular 为 0；统一/独立信号及 AO 后端隔离差异均为 0。两个负控制分别给 GPU 距离加 0.5、伪造旧历史签名允许错误后端历史，检查均确实失败并被 runner 识别。640×360 两路/两后端 PNG 是空间信号显示对照，不是 GPU 性能或运动稳定性证据。

在项目根、Editor/bridge 连接、SSGI 工作区已授权时复跑：

```bash
bash Assets/Mine/Shaders/PostProcess/SSGI/Validation~/run.sh
```

源码归 `Validation~/`，runner 临时导入并经门禁清理自己创建的 `RuntimeFixture` 和 metas。Unity CLI 的成功退出码不足以判定脚本成功，runner 另检查 JSON 响应与实际 `results.json`，拒绝空/不完整矩阵。运行输出在 `tmp/sessions/`。

未验证：动态分辨率下非单位有效区、局部 camera.rect、XR/其他图形 API、连续运动/快速镜头的闪烁拖影、代表真实场景画质及 GPU 中位数/P95。本轮不宣称 DDA 比 RAY 更快，不改采样、BRDF、朝向/边缘置信度、空域与最终合成算法。

### 2026-10-13 DDA 卡顿与同步计时

历史逐格实现：SampleScene / Main Camera / PC_Renderer，Medium AO + 双 GI，在 M2 / Metal 上重现整次渲染延迟增加。两次复跑，最终 36 块 / 432 样本：642×366 双 RAY 3.644 ms、双 DDA256 6.395 ms；1920×1080 为 9.358 / 22.273 ms，主要增量来自 DiffuseGI。该版本已退役，以下数字不作为当前增量 DDA 性能结论。

这些是包含 CPU/驱动/等待/管线/回读的 GPU 同步墙钟，不是纯 GPU 或 Trace Pass 时间；预算敏感性控制不代表等画质优化完成。本轮生产算法和预算保持，原 39 组与两个负控制复跑通过。全部对照、中位数/P95、限制和可复现命令见 [Timing.md](Timing.md)。

### 2026-10-13 旧 SSR 框架重构验收

按用户决定原地替换公共 DDA / HiZ：预计算齐次增量、循环累加、穿越后二分与 mip 步幅回退；不再保留逐格/slab 源码与几何全覆盖 oracle，仅留文档参考。保留 RAY 基线、安全裁切、世界距离及着色分离。DDA / RAY 档位预算统一为 Diffuse 24/48/64、Specular 32/64/96；DDA 完整采样片段后无命中返回 MISS/LEFT_VIEW，薄前景可漏追。SSGI 仍默认 DDA，不接生产 HiZ，也不改 AO、方向采样、BRDF、空间/时域滤波和合成。

Metal 实际验证：公共库 **39 组 / 89,095 断言**、SSGI 相机/入口/历史 **39 组 / 1,152,441 断言**通过；库距离、SSGI 距离与错误后端历史三个负控制确实被识别。冻结 RAY 生产回归：Diffuse 三档最大 RGB 差异分别为 0、`1.52587891e-5`、`3.05175781e-5`，Specular 三档为 0；统一/独立信号及 AO 后端隔离差异均为 0。这是当前验证场景与容差内的回归，不是 XR/动态有效区位精确保证。编译无错误；冻结基线与其它已有代码仍有警告，不宣称全项目零消息。

原 Renderer 此时内存状态是 MaskRBR 开启、SSGI 关闭。用户批准只用一次性 SSGI-only 克隆计时，原场景、Renderer、Feature Active 保持；24 块 / 288 样本，1920×1080 双 RAY 中位数 **9.290 ms**、双 DDA **9.190 ms**，波动重叠，不宣称显著提速。它不是当前 Game View 配置的性能，也不是退役算法的同配置等画质对比；方法、完整表格和显式入口见 [Timing.md](Timing.md)。连续运动/薄几何画质仍待人工确认。

### 2026-10-30 HiZ 像素步幅

旧 HiZ 把 DDA 单位（`L/maxSteps` 像素）当作 1 像素，再乘以 `2^mip`，实际每步只覆盖 `maxSteps/L` 的路径，mip 越大漏得越多。本轮按用户要求直接把步幅改为屏幕像素：mip `m` 前进 `2^m` 像素，粗层命中时记录 `parentEnd` 细分到 mip 0，预算改为 `2 × maxSteps`，零投影回退 DDA。公共库 README 与三个模块文档同步；采样、BRDF、空间/时域滤波和默认 DDA 不变。

Unity 6000.3.14f1 / Metal：公共库 **39 组 / 88,826 断言**通过，GPU DDA 距离注入 0.5 的负控制被识别；SSGI 相机/入口/历史 **92 组 / 1,153,512 断言**通过，5 个负控制（DDA 距离、错误后端历史、空间参考、多尺度参考、默认环境 HDR）均被识别。CPU 参考模型同步为「弦像素路径 + `parentEnd` 细分」，因此这组结果证明 GPU 与新参考一致、预算有界，不证明画面漏打减少；画质与薄几何覆盖仍需在 Game View 人工确认。

### 2026-11-11 命中面朝向判定的薄壳豁免

同机位 A/B（640×360，`GrassManagerDemo`，Debug 视图读回相机目标；`ab/` 下含成对证据图）。A 组让 `SST_IsThinSurface` 恒返回 false，等价于改动前的行为：

| 视图 | 薄壳豁免（现状） | 恒闭合（改动前） |
|---|---|---|
| Debug Off | 169.6 / 153.1 / 138.9 | 167.8 / 151.3 / 139.3 |
| Debug DiffuseGI | nearBlack **1.8 %**，均值 116.8 / 100.3 / 105.9 | nearBlack **49.3 %**，均值 101.2 / 84.7 / 101.2 |
| Debug SpecularGI | 171.8 / 148.8 / 171.6 | 176.9 / 147.2 / 176.9 |
| poseB-specular（俯视，roughness 0.05） | 127.6 / 103.1 / 124.4 | 131.8 / 96.5 / 131.8 |
| poseB-color | 133.5 / 133.5 / 64.6 | 128.0 / 128.0 / 63.1 |

DiffuseGI 分量图从「地面整片黑」变成「地面收到草的反照绿」，是本轮要的效果；最终色只亮约 4 %，因为合成里还要乘强度与接收反照率。镜面侧的地面反射由均匀天空蓝变成带草团块的绿色。闭合面走的分支与改动前逐字相同，因此非薄壳几何不受影响。

本轮未跑 `Validation~/run.sh`（会在 `Assets/Mine/Shaders/PostProcess/SSGI/RuntimeFixture` 新建文件，需要用户追加沙箱授权），也未做长时间运动镜头复核。
