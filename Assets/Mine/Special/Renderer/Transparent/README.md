# TransparentFeature

`TransparentFeature` 为 `PC_Renderer` 的 Base Game 和 Scene View 相机采集透明阶段所需资源。普通透明物体的绘制继续由 URP 调度。

| 分区 | 固定 LightMode | 输出 | 时机 |
|---|---|---|---|
| HDR Color | `TransparentHDRColor` | 全分辨率 HDR 快照；可选相机空间玻璃透射色和眼空间深度 | 固定 `BeforeRenderingTransparents - 1` |
| Depth | `TransparentDepth` | 透明队列材质主动声明的相机空间遮挡深度 | `depthPassEvent`，默认 `AfterRenderingTransparents`（最小值） |
| Normal | `TransparentNormal` | 透明队列材质主动声明的世界空间法线（RGBA16F，A=1 有效） | `normalPassEvent`，默认 `AfterRenderingTransparents`（最小值） |
| Shadow | `TransparentShadowColor` / `TransparentShadowDepth` | 主光空间 RGB 透射率与归一化深度 | `shadow.passEvent`，默认 `BeforeRenderingOpaques` |

各分区可独立采集，全部以 Shader 声明的固定 LightMode 和透明队列选择对象，不使用 Layer Mask。Depth / Normal 各自的 Pass Event 低于 `AfterRenderingTransparents` 时会被钳制到该事件；HDR Color 快照需要位于透明绘制前，固定提前一个事件发布。Shadow 面板统一管理 Capture Color / Capture Depth、分辨率、包围盒留量、深度偏差和 Pass Event，两项透射图共用一次光空间绘制。

## 相机空间

- HDR 快照 `_TransparentColorBeforeTexture` 复制天空和不透明画面的 HDR 颜色，供 Water 和 MaskRBR 使用。相机空间玻璃分支在透明队列中收集 `TransparentHDRColor`，输出 `_TransparentViewTransmission`。其 RGB 为线性透射率，A 为正眼空间深度，A 为零表示该像素无可见玻璃。SSL 用这份数据过滤玻璃后的体积光。
- Depth 收集透明队列中声明 `LightMode="TransparentDepth"` 的可见材质。材质决定顶点位置、剔除、裁剪及深度状态。`Transparent.Depth` 在 `AfterRenderingTransparents` 清空私有深度附件并写入透明队列的遮挡面，保留每像素最近层，不写主相机深度。透明绘制期间 `_TransparentDepthReady` 为 0，Water 折射只使用 `_CameraDepthTexture` 回退前景；透明遮挡在透明绘制后供 SSGI 等消费者读取。
- Normal 采集把透明队列中 `LightMode="TransparentNormal"` 的表面世界空间法线采样到同尺寸私有 RGBA16F 附件，清屏为 (0,0,0,0)。采集列表强制 `ZWrite On` / `ZTest LEqual`，用私有深度保留每像素最近层；`Transparent.Normal` 在 `AfterRenderingTransparents` 执行。输出 `_TransparentOcclusionNormalTexture`，`_TransparentNormalReady` 标识就绪；消费 Pass 可从 `TransparentFrameResources.OcclusionNormal` 取句柄。
- 全屏 HDR 快照通过 blit 获取，`TransparentHDRColor` 只供玻璃分支选择材质。相机可用状态分别由 `_TransparentColorBeforeReady`、`_TransparentDepthReady` 和 `_TransparentNormalReady` 标识，状态在相机结束时清零。
- 相机空间 HDR Color 采集记录在 `BeforeRenderingTransparents - 1`，先于同事件的任何消费 Pass，不依赖 Feature 列表顺序。Depth / Normal 在 `AfterRenderingTransparents` 发布，读取它们的消费 Pass 需要排在更晚事件或同事件之后。

## 主光空间

`PC_Renderer` 的 Shared Shadow Settings 以透明队列中声明 `TransparentShadowColor` / `TransparentShadowDepth` 的材质为准；玻璃通过这两项即 Pass 提供成对的数据，包围盒只统计声明对应 Pass 的透明 Renderer，不使用 Layer Mask。两项共用光空间投影及绘制顺序，单像素保留一层。当前接收函数在两项都可用时比较深度并返回彩色透射率，其他情况返回白光。

| 全局资源 | 含义 |
|---|---|
| `_TransparentShadowColorTexture` | RGB 透射率，清屏为白色 |
| `_TransparentShadowDepthTexture` | R 为归一化光空间深度，清屏为 1 |
| `_TransparentShadowWorldToLight` | 主光的 `worldToLocalMatrix` |
| `_TransparentShadowParams` | 光空间包围盒的中心 XY 和尺寸 ZW |
| `_TransparentShadowDepth` | 最小深度、最大深度、配对可用状态、深度偏差 |

RenderGraph 消费 Pass 通过 `TransparentFrameResources` 获取当前相机的 `OcclusionDepth`、`OcclusionNormal`、`ColorBeforeTransparents`、`ViewTransmission`、`ShadowColor` 或 `ShadowDepth`，并用 `UseTexture` 声明读依赖。场景材质通过同名全局资源采样。

## IA Renderer 的深度合并

[TransparentDepthMergeFeature.cs](TransparentDepthMergeFeature.cs) 是 `IA_Renderer` 单独挂载的交互参照深度写入。它按 Shader Tag 重绘透明队列，将深度合入 `_CameraDepthTexture` 拷贝，不使用 Layer Mask。执行时点需晚于 URP 生成深度并早于交互深度读者。`Debug` 可用 [TransparentDepthDebug.shader](TransparentDepthDebug.shader) 查看合并结果。交互相机会把参与合并的表面当作实体遮挡，软边也会形成硬边。
