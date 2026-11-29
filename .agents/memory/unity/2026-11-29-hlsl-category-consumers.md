# 共享 HLSL 聚合入口的调用方迁移

- 项目内 52 份实际引用文件切换为根目录分类入口，包含 Shader、HLSL 和验证载体。Shader Graph 的 MainLight、VSUV 节点通过 GUID 引用 `ShaderGraph.hlsl`。归档快照的原文保留。
- PCSS 使用 `IMAGEPROCESSING_TEMPORAL_ONLY`，由聚合入口取用时域数学并继续自行绑定相机资源。屏幕追踪的独立 Compute 验证通过 `SCREENSPACE_TRACE_ONLY` 与深度宏进入同一聚合头。
- Direct3D 12 已验证 41 项现用 Shader、Compute 及子图导入，PCSS 四个 kernel 完成派发和回读，屏幕追踪 39 组通过。SSGI 的两份旧基线 Shader 在改前与改后都报告 `SST_HitSurfaceIsClosed` 缺失。Hash 的 19 项历史源码诊断前后一致，活跃 include 顺序通过。
- 报告位于 `tmp/sessions/2026-11-29-hlsl-entry-consumers/output/`。
