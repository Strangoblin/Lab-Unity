# PBRToon 私有 HLSL 整理（2026-11-30）

基线 `e2aaff4`。同目录 `PBRToonCommon.hlsl` 管理 `UnityPerMaterial`、底色与基础法线采样、全精度切线基、实例和立体顶点处理。Outline 在同一顶点入口投影前外扩。DepthNormals 使用相同基础法线，微法线接入点留在 Forward。`PBRToonForward.hlsl` 负责 Toon/SSS 漫反射入射光与现有着色组合，继续调用 `RenderProcessor`。

微法线白化直接复用 `NormalBlend_Whiteout(..., 1.0)`，在 `ENABLE_MICRO` 分支引入 `NormalFunction.hlsl`。聚合 `CustomProcessor` 会让 Forward 带入无关的 `ParallaxFunction.hlsl` 循环变量遮蔽警告。微高度三次梯度采样和 Toon/SSS 调度仍随材质维护。

Metal 下同步编译六个 Pass，覆盖 Forward 八组功能组合和 Outline 两态，Shader 消息数为 0。SRP Batcher 兼容码为 0。静态比对确认 Properties、Pass 状态与编译指令、材质常量缓冲字段、Shader GUID 一致。隔离场景固定 512×512、旋转和非均匀镜像缩放、既有 SSS/织物 LUT；上述 Forward 组合加上关闭描边的第九组 PNG 与基线逐字节一致，九组间输出各异。验证脚本和报告在 `tmp/sessions/2026-11-30-pbrtoon-refactor-01/`。

辅助 Pass 完成编译。画面证据覆盖受控场景的相机输出，真实角色、XR 和其他图形 API 未复测。
