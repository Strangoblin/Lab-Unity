# PBRScene 双平面与单步视差

- `PBRSceneSurface.hlsl` 负责网格 UV 和双平面采样。几何法线选轴后各自计算单步高度偏移，底色和法线以原始 UV 梯度采样偏移坐标。投影法线切向梯度混合后重建，并供 Forward、DepthNormals 共用。Meta 使用无视差投影底色。
- `ProjectionFunction.hlsl` 提炼原有选轴与权重，`ParallaxFunction.hlsl` 增加显式梯度采样入口。原投影包装函数及 SimpleParallax 的偏移方向保留。
- 小屋的两种釉瓦、Cedar 和 Sandalwood trim 使用匹配的底色、法线、高度图。纹理颜色和位移由同一高度模式生成，贴图使用 Repeat。木板 X 方向按现有板宽对齐。场景已有用户 Camera Renderer 槽位改动，配置通过原材质引用生效。
- macOS Metal、Forward+、现有 APV 下取得全景和屋面、木板固定机位对照。仅把视差深度改为零时，两个近景均出现可见差异。图在 `tmp/sessions/2026-12-07-pbrscene-parallax-4c72/output/`。未做 GPU 产品性能分析或移动端实机验证。
