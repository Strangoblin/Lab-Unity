# TransparentFeature

`PC_Renderer` 的透明资源入口。`TransparentFeature` 为 Base Game 和 Scene View 相机调度捕获。相机侧的颜色和玻璃资源在同一阶段录制为独立的 RenderGraph Pass。正常的透明颜色绘制由 URP 完成。

| 开关 | 渲染时机 | `TransparentFrameResources` 属性 | 资源 |
|---|---|---|---|
| `Capture Color` | `BeforeRenderingTransparents` | `ColorBeforeTransparents` | 天空和不透明画面的 HDR 快照 |
| `Capture View` | `BeforeRenderingTransparents` | `ViewTransmission` | 最近可见玻璃的 RGB 透射率和正眼空间深度 |
| `Capture Shadow` | 默认 `BeforeRenderingOpaques` | `LightTransmission` | 主光空间的 RGB 透射率和归一化深度 |

消费 Pass 用 `TransparentFrameResources.Get(frameData)` 获取句柄，检查所需产物是否有效，并声明 `UseTexture(..., AccessFlags.Read)`。这些句柄只对本次相机 RenderGraph 有效。生产 Pass 写入私有纹理，场景颜色和深度由各自的管线阶段维护。

Inspector 将 `Layer Mask` 紧跟 `Capture View` 和 `Capture Shadow`。光空间的 `Pass Event` 单独放在 `Pass Timing`，HDR 快照覆盖整张相机颜色。

| 文件 | 职责 |
|---|---|
| `TransparentFeature.cs` | Renderer 入口、Inspector 配置和相机筛选 |
| `TransparentCameraPass.cs` | 透明绘制前的 HDR 快照与玻璃捕获 |
| `TransparentLightPass.cs` | 光空间透射的录制与相机结束时的全局状态清理 |
| `TransparentFrameResources.cs` | RenderGraph 帧资源接口 |

## 相机空间资源

- 颜色快照保留场景 HDR 格式、尺寸和 XR 布局，使用单采样纹理 `_TransparentColorBeforeTexture`。RBR 用它给天空和不透明源取色，用透明绘制后的相机颜色给选中的透明物体取色。Water 通过 `_TransparentColorBeforeReady` 判断当前相机快照是否就绪，状态在相机结束时清零。透明源覆盖由 [ScreenMaskRenderer](../Mask/README.md) 按 RBR 的选层规则绘制。
- `ViewTransmission` 发布 `_TransparentViewTransmission`。RGB 为线性透射率，A 为正眼空间深度，A 为零表示该像素无可见玻璃。`viewLayerMask` 与当前 Renderer 的透明层取交集。玻璃材质需提供 `LightMode = "TransparentView"` Pass，采样不透明深度排除遮挡，并用私有深度附件选出最近一层。SSL 用不透明深度结束步进，用玻璃深度划分需要透射过滤的散射段。

### 材质声明的折射遮挡深度

启用 `Capture Color` 的相机在 `BeforeRenderingTransparents` 同时生成 `_TransparentOcclusionDepthTexture`。接收 Pass 在 Renderer 的不透明层内按 `LightMode = "TransparentOcclusionDepth"` 收集材质，使用与颜色快照同尺寸的单采样深度附件。`_TransparentColorBeforeReady` 同时标识这两张纹理可用。深度附件清到远平面，同一像素由硬件深度测试保留最近的已注册表面。

材质通过专用 Pass 声明参与，Pass 自己控制顶点位置、剔除、裁剪和深度状态。参与表面应已经进入透明前颜色快照。PBRToon 的描边深度 Pass 共用可见描边的屏幕空间顶点和开关。Water 把该纹理与场景深度的最近值用于折射回退，水柱与焦散继续读取几何深度及法线。

## 光空间资源

`shadow.layerMask` 在 `PC_Renderer` 中选中 `TransparentWithShadow`（Layer 8）。相机剔除掩码应包含该层，可见窗面还受 Renderer 透明层掩码影响。玻璃材质需提供 `LightMode = "TransparentShadow"` Pass。`shadow` 同时配置 Shader Tag、分辨率、XY/Z 边界留量、深度偏差和 Pass 事件。该事件必须早于不透明接收端。

| 全局 | 含义 |
|---|---|
| `_TransparentShadowTex` | RGB 为透射率，A 为归一化光空间深度，背景为白色 |
| `_TransparentShadowWorldToLight` | 主光的 `worldToLocalMatrix` |
| `_TransparentShadowParams` | 光空间包围盒的中心 XY 和尺寸 ZW |
| `_TransparentShadowDepth` | 最小深度、最大深度、启用状态、深度偏差 |

[TransparentShadowFunction.hlsl](TransparentShadowFunction.hlsl) 把世界坐标投影到光空间，按平台调整 RT 采样的 Y 方向。玻璃后的点取透射色，玻璃前和无玻璃区域返回白色。光空间深度按包围盒归一化，墙体遮挡由 URP 主光阴影提供。光空间图使用主相机剔除结果，每帧计算玻璃包围盒；当前每个 texel 保存一层，重叠时以最后绘制的玻璃为准。

## IA Renderer 的深度合并

[TransparentDepthMergeFeature.cs](TransparentDepthMergeFeature.cs) 是 `IA_Renderer` 单独挂载的交互参照深度写入。它按指定层和 Shader Tag 重绘透明队列，将深度合入 `_CameraDepthTexture` 拷贝。执行时点需晚于 URP 生成深度并早于交互深度读者。`Debug` 可用 [TransparentDepthDebug.shader](TransparentDepthDebug.shader) 查看合并结果。交互相机会把参与合并的表面当作实体遮挡，软边也会形成硬边。
