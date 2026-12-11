# 2026-12-11 SSGI 模块面板

- 统一 SSGI 的 Inspector 在 `Technical · Modules → Diffuse GI` 绘制 Depth Input、Color Output、Vertex Gather Shader 和 Vertex Receiver Shader，在 `Specular GI` 绘制自己的 Depth Input。控件继承原有 `Settings` 序列化路径和 Inspector 展开状态，Specular 使用固定 Screen 输出。
- Unity C# 编译通过。用 PC Renderer 的 Feature 副本验证五个字段仍能读回，并在实际 Inspector 展开两个模块确认控件位置。面板核对使用临时窗口，结束后恢复展开状态并关闭窗口。
