# PBRToon 屏幕恒定描边（2026-11-30）

`PBRToonBuildVertex` 负责共用基础顶点。`Vert_Outline` 调用 `OutlineFunction.hlsl` 的 `ComputeOutlineCS`，偏移在裁剪空间生效，Z/W 和既有雾因子沿用基础几何。`_OutlineScale * 0.01` 将材质刻度 0～1 换算成渲染目标短边的 0～1%，现有材质可直接读取原值。

Metal 同步编译六个 Pass 和 Outline 开关两态，零 Shader 消息。透视球体离屏对照使用 2.6 m / 6.5 m，横幅 768×512 与竖幅 512×768，`_OutlineScale = 1`。旧版四个方向测得 2～5 像素，新版 5～6 像素，符合理论 5.12 像素加栅格离散误差。关闭描边的四组图改前改后逐字节一致，新版宽度 0 也与关闭完全一致。脚本和证据在 `tmp/sessions/2026-11-30-pbrtoon-screen-outline-01/`。

验证范围为 Metal / 隔离球体。真实角色、动态分辨率和 XR 未复测。
