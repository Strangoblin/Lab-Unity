# 独立 MotionFeature

- 原 `ToonOutlineFeature.cs` 随 .meta 迁到 `Assets/Mine/Shaders/PostProcess/Motion/MotionFeature.cs`。两个现有 Renderer 保留原 Motion Feature 子资产 ID，并序列化绑定新 `Motion.shader`。
- MotionFeature 在 `BeforeRenderingTransparents` 前一个事件执行。它读取 URP 原生运动与深度，按相机保存双缓冲历史。当前有效运动原样通过，深度连续且上一帧有效时只填补一个零速帧。通过 `MotionFrameResources.StableMotion` 提供 RenderGraph 句柄，通过 `_StableMotionTexture` 提供 Shader 采样。RG 保留 UV 位移，B 为原生运动标志，A 为线性眼深度除以远裁剪距离。
- `ToonOutlineDrawFeature` 在透明前消费该帧资源，保留原轮廓 RendererList。ToonOutline 材质保留生成原生运动的 MotionVectors Pass，独立全屏稳定 Pass 归 Motion.shader。
- Unity 6000.3.14f1 / Metal，Motion 1 Pass、ToonOutline 4 Pass 零消息。PC_Renderer 和 ToonOutlineDemoRenderer 均在 640×360、1280×720 的隔离相机验证运动、保持一帧和清空。证据见 `tmp/sessions/2026-11-27-motion-feature/migrated/`。

## 稳定设置

`MotionFeature` Inspector 提供 Hold Frames（0–16，默认 1）与 Relative Depth Tolerance（默认 0.01）。0 帧时跳过历史缓冲访问。B 改为历史年龄加一，原生运动为 1，零为无历史。补帧期间 A 保存最近一次原生运动的深度，用于阻止逐帧深度漂移。

Metal Play Mode 实测 0、1、3、16 对应准确的补帧数量。正交相机下深度约变化 2% 时，1% 容差剔除历史，3% 容差保留设定的 3 帧。两个 Renderer 的序列化实例均读取默认值 1 和 0.01。逐帧结果在 `tmp/sessions/2026-11-27-motion-hold-settings/{output,depth}/coverage.csv`。
