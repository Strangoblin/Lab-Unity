# PBRToon 描边起伏

- PBRToon 用 `Noise_Sine3D(positionOS * 8)` 调制屏幕空间宽度和局部透明度。新增材质参数 `_OutlineBias` 范围 0～1，默认 0。用户要求只保留这一项新增参数。
- 局部透明度以固定屏幕空间阈值实现像素覆盖。Outline 和 TransparentDepth 共用顶点调制与裁剪，使外轮廓的颜色与折射遮挡深度覆盖一致。主体深度仍走基础几何。
- Unity Metal 编译七个 Pass，并覆盖描边开关两态。隔离球体默认 RGBA 与改前逐像素一致，宽度 0 与关闭描边一致。Bias 为 0、0.5、1 时颜色与折射深度 Pass 的像素掩码分别逐值一致。报告在 `tmp/sessions/2026-11-30-pbrtoon-outline-bias-01/output/metal-probe.log`。
