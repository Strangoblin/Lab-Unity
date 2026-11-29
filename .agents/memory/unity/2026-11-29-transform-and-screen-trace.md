# TransformFunction 整合与 ScreenSpaceTrace 可读性重排

- `Transform_BuildBasis` 的重载分别固定局部 +Z 或 +Y。调用方提供同一空间的目标方向，需要瞄准目标点时先计算 `target - center`。两种约束共用右手基组装。锁定 +Y 时沿用 Grass 的平面投影、参考方向及相消回退。Plant 使用相机上轴作为参考，Grass 自行选择瞄准对象。UV 与 3D TRS 函数体相同。
- 已迁移现用 Shader 和 Weather 的历史回归入口。用户确认的原始 HLSL 与各自 meta 可从 `.mcp/trash/` 的 `20261129-201852-615414`、`20261129-201900-edd45f` 还原。两个旧 GUID 在项目资产中无引用。
- 追踪结构沿用原 SSR 的步进、穿越、二分及 HiZ 回退顺序。RAY 将投影取深度与后续精炼移到具名函数。DDA 与 HiZ 共用起始深度校验和二分。HiZ 的步长单位、游标和细分范围在主循环就地可见。
- Unity 6.3 Direct3D 12 上，10 个 Shader 共 33 次 Pass 编译无错误，512 组朝向基最大轴向差为 `4.78e-7`。ScreenWarp 752 组通过。Weather 100 组报告与迁移前相同，其中 18 组与更早的历史参考仍有差异。尚未做 Plant 和 Grass 的场景画面对照或 Metal 回归。
- 现有追踪 GPU 套件通过 39 组。与改前实现并行对照的 11,859 条记录中，UV、距离、深度、命中标识、状态、步数和深度查询数逐值相同。故障注入被检出。有针对性的 Weather Hash 源码检查通过，整套历史快照在基线即因 SSC 源码漂移失败。
- 复核基线 `07a5c57`，GPU 报告见 `tmp/sessions/2026-11-29-transform-trace/output/`。一次性 GPU 验证载体已回收。
