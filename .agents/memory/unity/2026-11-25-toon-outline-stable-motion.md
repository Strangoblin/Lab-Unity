---
name: 2026-11-25-toon-outline-stable-motion
description: ToonOutline LIC 速度图补一帧与屏幕高度归一化
date: 2026-11-25
---

# ToonOutline 速度图补一帧

- `ToonOutlineFeature` 在轮廓几何前从 URP 运动矢量和深度生成 `_ToonStableMotion`。RG 存 UV 位移，B 标记本帧原生有效运动，A 存线性深度除以远裁剪距离。当前有效速度直接输出，低于阈值时，仅在同 UV 的上一帧是原生有效运动且深度接近时保留一帧。补出的速度不再作为历史候选。
- 通过 URP 相机历史持有双缓冲。只接受相邻帧且布局、动态分辨率比例和视投影连续的历史。同深度表面交替出现时有可能误保留一帧。无历史的相机使用本帧速度。
- LIC 的种子和每次步进均读稳定速度图。沿用 `Blur_GetUVStep` 的屏幕高度比例，复用 `TRS.hlsl` 的等比 UV 转换。速度门槛为每帧屏高的 1/6000，步距和噪声格均为屏高的 1/240。宽高只用于算宽高比。
- Unity 6000.3.14f1 / Metal，C# 编译成功，Shader 五 Pass 零消息。普通 Play 相机、60 Hz、640×360 和 1280×720 的交替位移试验均通过。同姿势的运动帧和补帧截图逐字节一致。真停后的首帧仍可见，次帧起覆盖为零。旋转复测保留弧纹。XR、动态分辨率切换和相机切换未实拍。
- 证据位于 `tmp/sessions/2026-11-25-toon-outline-stable-motion/output/`，含 `coverage.csv`、停顿对照 PNG 和旋转复测 PNG。
