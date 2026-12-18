# PBRToon 正光面与背光面的 Toon Sharpness

2026-12-17 · [Forward](../../../Assets/Mine/Shaders/Render/PBRToon/PBRToonForward.hlsl) · [前次主光方向排查](2026-12-17-pbrtoon-fill-light.md)

启用 CelToon 后，按压缩前的混合光 `signedNdotL >= 0` 选择 `_ToonSharpnessFront`，负值选择 `_ToonSharpnessBack`。保留沿主光方向的投影、平方半兰伯特和 SSS 混合。阴影和高光仍使用主光方向。两个参数范围均为 0 到 1，默认 1。六份显式保存旧属性的材质各自复制旧值到两侧，材质变体继续继承。

原先 CelToon 开启而 Micro 关闭时，Metal 编译找不到 `NormalBlend_Linear`。改用 `SafeNormalize(lerp(...))` 避免对 Micro 的依赖并处理满压缩的零向量。SSS 的点积输入改为标量，消除隐式截断警告。

Unity 6 Metal 同步编译 Forward 的 CelToon、Micro、Fabric 八种组合和其余六个 Pass，Shader 消息为零。Edit Mode 隔离场景使用侧向平行光、正交相机、球体和 256×256 线性半浮点目标。SSS 开关两种情况下，双侧 0.5 与旧版 0.5 最大绝对差为零。单侧从 0.5 升至 0.9，正光面变亮或背光面变暗，对侧最大差 0.00049，位于轮廓与分界相交处。双侧 1 读回有限。未覆盖混合点光实景。

临时复测脚本和读回位于 `tmp/sessions/2026-12-17-pbrtoon-sharpness-01/`。
