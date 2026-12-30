# VGI 接入统一 SSGI

- 入口为 `Assets/Mine/Shaders/PostProcess/SSGI/SSGIFeature.cs`。SSVGI Demo Renderer 仅挂载 SSGIFeature，启用 Vertex，AfterRenderingSkybox、Low、Auto、Diffuse GI 1、AO 与 Specular 0。PC Renderer 保持 Screen。旧独立 Feature 已从 Demo 移除，源码及 meta 经用户确认移入项目废纸篓。
- Vertex 和 Hybrid 共用一次漫反射追踪，烘焙布局使用点查询、相机历史、每实例静态缓存与逐帧 LOD。SSGI Hybrid 处理像素回退，Manager 的 GI Mode Hybrid 处理静态缓存与动态历史的归属。旧场景无布局仍支持原顶点。接收纹理改为预乘 RGB 和有效覆盖率 A，Stage 加权叠加后统一合成。管理器 Intensity 缩放点贡献，SSGI Diffuse GI 强度控制整路。
- 管理器面板改英文。Update Receivers 在 Actions 中，Advanced & Debug 收纳技术项。未改场景文件。现场管理器为 Static，Scene View 正常，10 个接收者的 Renderer 包围盒均与 Mesh 匹配。
- Unity 6000.7.1f1 Metal 编辑器验证通过。运行 `Assets/Mine/Scripts/SSVGIManager/Validation~/` 的 CheckSSGIIntegration、CheckStaticGI、CheckStaticSetup、CheckLodRuntime 和 SurfacePoints。覆盖处 Vertex 与 Hybrid 亮度均为 0.14001，未覆盖测试像素从 0.16444 到 0.19810。1080×720 基准对比 10 张图 RGB 完全相同，Composite 2547 像素变化，最大差 1/255。全场 648822 像素内缺测 695，与基准相同。四块测试面无缺测。Shader 无报错，未验证 Player 构建及非 Metal 后端。
- 本轮证据及可逆差异在 `tmp/sessions/2026-12-28-ssgi-integration/output/`，项目已有跨轮暂存、未暂存与未跟踪内容，未混入提交。

## 退役清理

- `SSVGIFeature.cs` 与对应 meta 的废纸篓 ID 为 `20261228-162153-368f4c`。项目资产无残余类型和 GUID 引用。独立入口的变更须和 Renderer 迁移一起入库，当前 HEAD 仍引用旧脚本。
- 移除逐点历史中只写未读的 firstFrame、lastFrame 及其 Compute 参数。CPU / GPU 同步使用 24 字节步长，观测年龄继续取 lastTime。RenderGraph 标记统一为 DiffuseGI.VertexGather、VertexResolve 和 VertexDebug。
- 在 Metal 编辑器复跑五项回归，清理前后 11 张 PNG 逐字节相同，10 个网格包围盒匹配，未测其他图形后端。证据与回退补丁在 `tmp/sessions/2026-12-28-ssvgi-cleanup/output/`。

## 使用说明

[README](../../../Assets/Mine/Scripts/SSVGIManager/README.md) 保留表面点 LOD 使用大纲与 Static GI 策略。算法、逐网格表格与实验条件已归入 [LOD 记忆](2026-12-28-ssvgi-spatial-buffer.md)，独立文档及其 Unity 元数据已移除。新建管理器默认 Progressive、16 帧，当前 Demo 为 Static、Stage、120 帧。本次仅整理文档，未更改运行时或场景。
