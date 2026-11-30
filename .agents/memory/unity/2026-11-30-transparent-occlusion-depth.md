# 透明前材质遮挡深度（2026-11-30）

基线 `f221a8a`。`TransparentFeature` 在已有 `BeforeRenderingTransparents` 阶段按 `LightMode = TransparentOcclusionDepth` 记录不透明队列内主动声明的 Pass。目标 `_TransparentOcclusionDepthTexture` 为同颜色快照尺寸的单采样私有深度附件，空捕获清为远平面，随相机的 `_TransparentColorBeforeReady` 一起发布。

PBRToon 的专用 Pass 复用屏幕描边顶点与开关，宽度为零时裁掉。材质可通过 `SetShaderPassEnabled("TransparentOcclusionDepth", false)` 关闭贡献。Water 用场景与材质的较近深度决定折射 UV 是否回退，之后仍取对应的场景几何深度和法线计算水柱与焦散。IA 的 `TransparentDepthMergeFeature` 继续独立工作。

Metal 离屏对照：640×480 红色描边球体，偏移折射从 1,271 个漏色像素降为 0；仅禁用注册时整张折射图逐字节恢复基线。隐藏水面、零偏移和无前景三组输出逐字节一致。512×512 深度诊断中，专用深度超出主体 5,150 像素；注册开关下 `_CameraDepthTexture` 的前景掩码完全一致。禁用注册、关闭描边或宽度为零时专用覆盖均为 0。PBRToon 七个 Pass 和 Water 两个 Pass 在 Metal 编译无 Shader 消息。验证文件位于 `tmp/sessions/2026-11-30-transparent-occlusion-01/`，尚未覆盖 XR、动态分辨率和其他图形 API。
