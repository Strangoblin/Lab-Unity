# 2026-12-11 SSGI 共享 TransparentDepth

- `TransparentCameraPass` 将原有 `TransparentDepth` 的同相机 `TextureHandle` 发布到 `TransparentFrameResources.OcclusionDepth`。SSGI 直接声明该句柄的读依赖并绑定到追踪 Shader。原采集的材质标签、不透明队列和执行时机由 Transparent 管线管理。
- SSGI 取消私有透明深度和配对材质采集，删除面板及 PC 资产中的 `Transparent Layers` 字段。ColoredGlass 的专用 SSGI Pass 随私有取色路径退役。共享深度参与遮挡，Specular 的遮挡命中使用环境反射。RenderGraph 中未取得共享句柄时使用 Opaque，并按有效深度输入状态区分时域历史。
- 在 PC Forward+ Renderer 副本上运行 Unity 6000.3.14f1 / Metal，480 × 320。启用共享深度分别改动 18,596 个 Diffuse 像素和 20,206 个 Specular 像素。关闭 Transparent Depth 后，两路与 Opaque 逐像素一致。`AfterRenderingSkybox` 早于采集时也一致，`BeforeRenderingTransparents` 同事件由 Transparent 先记录时共享深度生效。三份相关 Shader 无编译错误。证据见 `tmp/sessions/2026-12-11-ssgi-shared-depth/output/`。
