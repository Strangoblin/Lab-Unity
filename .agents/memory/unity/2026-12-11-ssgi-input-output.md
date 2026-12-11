# 2026-12-11 SSGI 深度输入与顶点输出

- 统一 `SSGIFeature` 增加逐分量的深度输入。Diffuse 默认 `Opaque`，Specular 默认 `Opaque + Transparent`。透明追踪读私有深度，配对的 `SSGITransparentSurface` 提供命中法线和颜色，`DepthOnly` 提供遮挡。`ColoredGlass` 接入了配对表面数据，Water 保持现有参考面深度。合成事件晚于天空盒时，追踪仍使用透明绘制前记录的不透明 HDR 快照。
- Diffuse 增加 Screen 和 Vertex 输出。Vertex 与小屋原型共享 `SSGIVertexPass` 的接收、历史绑定和重绘，正式入口使用 `Hidden/SSGI/VertexDiffuse` 写独立纹理。合成按有效权重与屏幕信号插值。PC 已绑定相关资源，默认保持 Screen。现有强度和 Pass Event 沿用工作区设置。多次反弹另行验证。
- Unity 6000.3.14f1 / Metal、PC Forward+ Renderer 副本、480×320，对照读回 809 个顶点获得观测，10 帧后的 Screen 与 Vertex 相差 10,424 像素，移除 Manager 的 Vertex 与 Screen 一致。玻璃改变 134 个 Specular 像素，其中 58 个红色分量相对绿色增加。DepthOnly 在同一位置使用环境回退。透明遮挡改变合成场景中的 18,596 个 Diffuse 像素，14,831 个像素减弱红色漫反射。空透明层与 Opaque 一致。DDA、Ray、HiZ 的联合输出均为有限 HDR，涉及的六个 Shader 无编译错误。PC 的较晚合成事件仍能隔离透明绘制对 Opaque 取色的影响。
- Diffuse 的透明变体应由 Trace 阶段切换。后续空间 Pass 用同一个 Material，逐 Pass 清掉透明关键字会使 Metal 实际追踪回到 Opaque。验证时同一玻璃必须在 A/B 中都走正常颜色绘制。比较带颜色材质与 DepthOnly 时要排除没有接收面的背景像素，否则最终调试画面保留的底图会被统计为 GI 差异。
- 生产接收端继续沿用原型的相机和网格限制。透明捕获按每像素最近层处理，反射取色覆盖率为近似。验证未覆盖多层透射、XR、性能和水面折射的主观画质。实现契约见 [SSGI](../../../Assets/Mine/Shaders/PostProcess/SSGI/SSGI.md)，证据见 `tmp/sessions/2026-12-11-ssgi-input-output/output/`。
