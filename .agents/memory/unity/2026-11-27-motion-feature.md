# 独立 MotionFeature

- 原 `ToonOutlineFeature.cs` 随 .meta 迁到 `Assets/Mine/Shaders/PostProcess/Motion/MotionFeature.cs`。两个现有 Renderer 保留原 Motion Feature 子资产 ID，并序列化绑定新 `Motion.shader`。
- MotionFeature 在 `BeforeRenderingTransparents` 前一个事件执行。它读取 URP 原生运动与深度，按相机保存双缓冲历史。当前有效运动原样通过，深度连续且上一帧有效时只填补一个零速帧。通过 `MotionFrameResources.StableMotion` 提供 RenderGraph 句柄，通过 `_StableMotionTexture` 提供 Shader 采样。RG 保留 UV 位移，B 为原生运动标志，A 为线性眼深度除以远裁剪距离。
- `ToonOutlineDrawFeature` 在透明前消费该帧资源，保留原轮廓 RendererList。ToonOutline 材质保留生成原生运动的 MotionVectors Pass，独立全屏稳定 Pass 归 Motion.shader。
- Unity 6000.3.14f1 / Metal，Motion 1 Pass、ToonOutline 4 Pass 零消息。PC_Renderer 和 ToonOutlineDemoRenderer 均在 640×360、1280×720 的隔离相机验证运动、保持一帧和清空。证据见 `tmp/sessions/2026-11-27-motion-feature/migrated/`。
