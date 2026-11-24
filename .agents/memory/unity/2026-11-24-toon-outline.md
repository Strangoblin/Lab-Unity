# ToonOutline 根节点速度线原型

2026-11-24，Unity 6000.3.14f1，URP 17，Apple M2 / Metal。

- 原型在 `Assets/Mine/Shaders/Render/ToonOutline/`。打开 `ToonOutlineDemo.unity` 并播放，球体沿矩形循环移动，每次换向前停顿。
- 主体用原网格绘制。单层外扩轮廓沿用 PBRToon 的 `SRPDefaultUnlit` 和 `Cull Front`，通过 `OutlineFunction.hlsl` 的 `ComputeOutlineWS` 做世界空间法线外扩。轮廓片元用 Fresnel 调强度，用与屏幕速度垂直的像素投影生成重复条纹，让运动反方向的一侧更明显。
- `ToonOutlineMotion` 在 `LateUpdate` 用 MaterialPropertyBlock 写入上一帧的世界位置和帧时长倒数。Shader 用当前相机投影两帧的物体位置，速度来自根节点平移。模型外的轮廓像素直接使用顶点传来的速度。该原型覆盖平滑闭合网格和 `PC_Renderer`，尚未验证骨骼局部运动或启用 Depth Priming 的配置。
- 两个 Shader Pass 在 Metal 编译通过，零消息。852×480 实际 URP 相机对照覆盖静止、左移、右移、上移和关闭轮廓。三组运动分别改变 1900、1900、1898 个像素，全部在外扩轮廓内，背向运动一侧的条纹对比度约为迎向运动一侧的 2.15 倍。Play Mode 读回同时覆盖静止和四个方向，测试后恢复原场景。
- 取像和测试数据在 `tmp/sessions/2026-11-24-toon-outline-prototype/output/`，是可重建的本地验证证据。
