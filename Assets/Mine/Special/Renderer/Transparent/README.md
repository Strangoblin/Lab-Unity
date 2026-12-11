# TransparentFeature

`TransparentFeature` 为 `PC_Renderer` 的 Base Game 和 Scene View 相机采集透明阶段所需资源。普通透明物体的绘制继续由 URP 调度。

| 分区 | 固定 LightMode | 输出 | 时机 |
|---|---|---|---|
| HDR Color | `TransparentHDRColor` | 全分辨率 HDR 快照；可选相机空间玻璃透射色和眼空间深度 | `BeforeRenderingTransparents` |
| Depth | `TransparentDepth` | 材质主动声明的折射遮挡深度 | `BeforeRenderingTransparents` |
| Shadow Color | `TransparentShadowColor` | 主光空间 RGB 透射率 | 默认 `BeforeRenderingOpaques` |
| Shadow Depth | `TransparentShadowDepth` | 主光空间归一化深度 | 默认 `BeforeRenderingOpaques` |

四个分区可独立采集。Shadow Color 与 Shadow Depth 共用 Layer Mask、分辨率、包围盒留量、深度偏差和 Pass Event。LightMode 由 Shader 声明。

## 相机空间

- HDR 快照 `_TransparentColorBeforeTexture` 复制天空和不透明画面的 HDR 颜色，供 Water 和 MaskRBR 使用。相机空间玻璃分支在设定的透明层内收集 `TransparentHDRColor`，输出 `_TransparentViewTransmission`。其 RGB 为线性透射率，A 为正眼空间深度，A 为零表示该像素无可见玻璃。SSL 用这份数据过滤玻璃后的体积光。
- Depth 在 Renderer 的不透明层内收集 `TransparentDepth`，写入私有 `_TransparentOcclusionDepthTexture`。材质决定顶点位置、剔除、裁剪及深度状态，参与表面的颜色应已进入透明前快照。深度附件清为远平面并保留最近的已注册表面。Water 在折射回退时使用这份深度，水柱及焦散读取相机几何深度和法线。SSGI 可在同帧读取同一份深度作为额外遮挡输入。
- 全屏 HDR 快照通过 blit 获取，`TransparentHDRColor` 只供玻璃分支选择材质。两个主资源分别由 `_TransparentColorBeforeReady` 和 `_TransparentDepthReady` 标识当前相机可用，状态在相机结束时清零。

## 主光空间

`PC_Renderer` 的 Shared Shadow Settings 选中 `TransparentWithShadow`（Layer 8）。玻璃通过 `TransparentShadowColor` 和 `TransparentShadowDepth` 提供成对的数据。两项共用光空间投影及绘制顺序，单像素保留一层。当前接收函数在两项都可用时比较深度并返回彩色透射率，其他情况返回白光。

| 全局资源 | 含义 |
|---|---|
| `_TransparentShadowColorTexture` | RGB 透射率，清屏为白色 |
| `_TransparentShadowDepthTexture` | R 为归一化光空间深度，清屏为 1 |
| `_TransparentShadowWorldToLight` | 主光的 `worldToLocalMatrix` |
| `_TransparentShadowParams` | 光空间包围盒的中心 XY 和尺寸 ZW |
| `_TransparentShadowDepth` | 最小深度、最大深度、配对可用状态、深度偏差 |

RenderGraph 消费 Pass 通过 `TransparentFrameResources` 获取当前相机的 `OcclusionDepth`、`ColorBeforeTransparents`、`ViewTransmission`、`ShadowColor` 或 `ShadowDepth`，并用 `UseTexture` 声明读依赖。场景材质通过同名全局资源采样。

## IA Renderer 的深度合并

[TransparentDepthMergeFeature.cs](TransparentDepthMergeFeature.cs) 是 `IA_Renderer` 单独挂载的交互参照深度写入。它按指定层和 Shader Tag 重绘透明队列，将深度合入 `_CameraDepthTexture` 拷贝。执行时点需晚于 URP 生成深度并早于交互深度读者。`Debug` 可用 [TransparentDepthDebug.shader](TransparentDepthDebug.shader) 查看合并结果。交互相机会把参与合并的表面当作实体遮挡，软边也会形成硬边。
