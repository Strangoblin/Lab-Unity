# ToonOutline 原生 Motion Vectors 与 Alpha Clip

2026-11-24，Unity 6000.3.14f1，URP 17，Apple M2 / Metal。

- `ToonOutline.shader` 仍绘制主体和单层外扩轮廓。轮廓 Pass 用 `Cull Back`、`ZWrite Off` 和 Alpha Clip。Fresnel 作为贴图 U，URP 屏幕运动方向的垂直像素投影作为 V。源纹理是黑色 RGB、二值 Alpha。片元通过剪裁后输出黑色且 Alpha 为 1。
- 轮廓向原网格位置回采 `_MotionVectorTexture`，在采样处轻微内缩以回避剪影外侧的背景。`DepthOnly` 和 URP 自带 `ObjectMotionVectors.hlsl` 对原网格提供深度和运动。运动纹理采用 URP 相机和物体的合成位移。
- `ToonOutlineFeature` 只请求深度和运动纹理，并在透明前绘制 `ToonOutline` 几何 Pass。`ToonOutlineDemoRenderer.asset` 在 PC RP Asset 的独立 Renderer 槽位，默认场景 Renderer 配置仍由原槽位提供。按授权删除旧 `ToonOutlineMotion.cs`、`ToonOutlineDemoMotion.anim` 及对应的 `.meta`，演示场景移除组件，进入 Play 后可以通过移动 `ToonOutline Sphere` 测试。
- Metal 四 Pass 编译零消息。正常 Play 帧 852×480 回读横移黑色像素 970、竖移 869，输出 Alpha 均为 255。轮廓掩码的像素边缘统计确认横移与竖移对应的方向变化，静止、再次停下、全透明贴图时黑色像素均为 0。实际验证为正交相机和平滑球形网格，其他网格和骨骼变形未实拍。
- 原生物体运动的对照通过正常相机帧写入 RenderTexture。该次 `SingleCameraRequest` 离屏探针的帧间结果与正常 Play 不一致，未用作运动验证证据。输出在 `tmp/sessions/2026-11-24-toon-outline-motion-texture/output/`。
