# Processor 目录重接与材质库拆分

- 按用户现有目录接回六个入口。四个改名入口沿用原 GUID，ShaderGraph 沿用原入口。新增 CustomProcessor 入口。调用方使用入口文件，Water 的深度差和 SSO 的屏幕采样、三平面投影改由 CustomProcessor 提供。
- `Light_AdditionalLights` 并入 LightFunction，沿用原阴影衰减与 NPR 漫反射、高光，返回与累加值一致的 RGB。RenderProcessor 和 Shader Graph 适配器在 LightFunction 前引入 NPR。旧额外光文件及 meta 按确认移入垃圾桶 `20261129-232248-afab02`。
- PBRFunction 只保留通用散射，并删除内部 include。Charlie、Neubelt 和 `BRDF_Sheen` 各函数原式迁入 SheenFunction。RenderProcessor 直接引入通用 PBR 及 Hair、Fabric、Sheen、SSS。
- Direct3D 12 验证 41 项资产和 5 个探针。PBR 与 Sheen 各自独立通过，六个入口一起使用通过，额外光两个变体通过。静态对照了 PBR 内 32 个函数与 Sheen 内 3 个函数的原式。追踪 39 组含故障注入控制、PCSS 四 kernel、ScreenWarp 752 组通过。
- 验证报告在 `tmp/sessions/2026-11-29-hlsl-processor-reconnect/output/`。Hash 的历史源码诊断与改前一致，已验证活动 include 顺序。目录接线、额外光合并和 Sheen 拆分各自提交。
