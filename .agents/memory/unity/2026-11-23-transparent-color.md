# TransparentColor 相机空间透明输入

`Assets/Mine/Special/Renderer/TransparentColor` 接管 MaskRBR 原有的透明前 HDR 快照与透明覆盖列表准备。`ContextItem` 为同一相机的 RenderGraph 缓存快照，消费者按需入队，通过 `TextureHandle` 声明读取，仅一次实际记录。共享 Shader 绑定为 `_TransparentColorBeforeTexture`。RBR 仍请求透明前的不透明深度，`ScreenMaskRenderer` 仍把透明和不透明覆盖画入原有通道。透明混合后的取色和光束算法由 RBR 管理。新模块通过 RBR 自身入队，现有 Renderer 与 Shader 资产引用沿用。

本阶段为相机空间颜色和覆盖的公共化。后续若 SSL 要求透窗视角，可在同一模块新增独立玻璃深度和 RGB 透射率。光空间透射仍由 `TransparentShadow` 生产。

## 验证

Unity 6000.3.14f1、Apple M2 / Metal。资产刷新编译通过。`PipelineChecks` 在改动前后均通过 45 项，44 次请求，完整数值报告相同，四张 PNG 逐字节相同。Shader 通过 47 项，SSC 云遮光通过 10 项。证据在 `tmp/sessions/2026-11-23-transparent-color-ASsH7X/output/`。验证覆盖 RBR 的隔离 URP 管线和 SSC 联动，未测 Windows、XR 或 GPU 耗时。
