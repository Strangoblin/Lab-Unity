# 采样点即探针

基准 0316617。用户明确探针用途是改善稀疏采样时的效果，当前一点一探针，未来再做手动密度设置。取消跨点聚类和写入合并。沿用现有世界间距、嵌套 LOD 和单方向数据，查询时按距离、方向、切平面与置信度插值。见 [预览使用说明](../../../Assets/Mine/Scripts/SSVGIManager/SurfaceMesh/README.md)。

- Unity 6000.3.14f1、Metal，世界间距 0.2。SurfaceMeshCottage.cs 通过，探针数量 19015、4818、1245，等于启用点数。查询半径取当前档名义间距的 1.5 倍。LOD 1 省略位置 13138/14197 找到候选，LOD 2 为 14638/17770。覆盖只统计几何，不代表可见性或实际 GI。
- 仅隔离小屋 B 地面，以世界坐标正弦与余弦构造 RGB 测试信号，隐藏被降档省略的观测。LOD 1 的 382 个位置插值 RMSE 0.00400，最近邻 0.03801。LOD 2 的 483 个位置为 0.02266 与 0.05649。未评估真实 GI、突变和漏光。SSGIUpdateRate.cs 12 组及 Motion 回归通过。
- 输出在 `tmp/sessions/2026-12-18-surface-17633fb6/output/`，窗口图在 `tmp/sessions/2026-12-18-surface-01/output/omitted-lod1.png`。
