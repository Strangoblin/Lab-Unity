# PBRScene 通过 SSGIFeature 接收 SSVGI

基准 `946102d1`。在 [PBRScene](../../../Assets/Mine/Shaders/Render/PBRScene/README.md) 移除 Forward 的 Lightmap、APV、SH 采样与对应变体，保留 URP 环境镜面反射及 Meta 材质导出。颜色和深度使用与 SSVGI 点重绘相同的 TransformObjectToHClip，DepthNormals 按 URP 约定输出法线与可选光滑度。SSVGI 依赖 Manager 的接收列表与点布局，SSGIFeature 在不透明物体之后合成，Forward 无需再次采样 GI。

## 实测

- Unity 6000.7.1f1、macOS Metal。5 个 Pass 同步编译成功。Forward 与 DepthNormals 各 8 组表面关键字，分别组合 4 组光照与 3 组法线输出，顶点和片元共 112 项成功。
- [复测脚本](../../../Assets/Mine/Shaders/Render/PBRScene/Validation~/CheckSSVGI.cs) 在 SSVGI.unity 预览副本使用原主相机及 Demo 管线。Vertex、Static、实时采集，两个自发光面板保留，Fold 采用双平面木材。900 × 600 线性半浮点，合成 40 帧。10 个接收者均有静态缓存，当前视角 1790/5928 槽有观测。合成相对 Base Only 的亮度增量超过 0.001 的像素有 429354 个，平均增量 0.03663。增量与两倍 GI Only 的绝对误差总和占总增量 0.10%。两次测试的 PNG 一致。
- 对照图在 `tmp/sessions/2026-12-29-pbrscene-28ded634e805412583da27c7bb1d314e/output/`。关闭预览副本后 RenderScene 未标脏，质量管线已恢复 PC_RPAsset。未保存原场景或材质。

## 边界

未迁移 MoonlitCottage，旧版 APV 补光不再生效。现有 SSVGI 合成按接收覆盖率加色，未额外乘接收面底色或金属度。验证范围为编辑模式下的 Metal，未测试独立播放器。
