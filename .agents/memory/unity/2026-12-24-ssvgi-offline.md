# SSVGI 离线布局评估器

39ad36d 增加 [SurfaceEvaluator](../../../Assets/Mine/Scripts/SSVGIManager/Editor/SurfaceEvaluator.cs) 和 Tools → SSVGI → Evaluate Demo Surfaces。[使用说明及自检](../../../Assets/Mine/Scripts/SSVGIManager/README.md) 含 Generate 和 CheckEvaluator.cs 的 CLI。输入为已烘焙的 VGIPointLayout，沿用实际 TEXCOORD3 和候选表。生成新布局时需要同步构造正确的表，评估器不修复或更新表。本轮没有修改生成器、运行时、点位、管线或场景。Editor 中 VGI 更新频率为未保存的 Every4Frames，保留原状。

## 验证

Unity 6000.7.1f1 编辑模式编译通过。[离线报告](../../../tmp/sessions/2026-12-24-ssvgi-offline-4f96add0558c40b0a54b2f7eeeedf45b/output/index.html) 与 [CSV](../../../tmp/sessions/2026-12-24-ssvgi-offline-4f96add0558c40b0a54b2f7eeeedf45b/output/summary.csv) 共 8 份网格 × 2 个核 × 3 档停用率 × 16 个指标。每网格 8192 个表面样本、每点 256 条自身遮挡射线。串行与并行版本的 CSV 逐字节相同。检查全部热图数据均为有效数，WebKit 切换折面和波面、SH9 指标及 25% 缺测后两侧画布均非空。CheckEvaluator 检查两平面的稠密 XY 参考值、加权重心、常数、SH、单点和全缺测，并在临时副本上检测故意缩小半径及损坏索引。

## 结论与边界

- 全部观测时 65536 个位置没有采到空洞。Balanced 使折面平均偏移 40.69 → 25.85 mm，波面 47.83 → 30.28 mm。折面短波平均误差 0.1530 → 0.1808，SH9 向量平均误差 0.08273 → 0.09036。高频还原和权重集中有取舍。
- 停用四分之一点时两平面无缺测位置，折面和波面分别 53、28 处没有可用邻点。各档是单次确定性 ID 掩码，不代表真实遮挡概率。样本是按表面积统计，不能直接与屏幕像素平均值比较。有限采样不能证明完整连续覆盖。
- 分布阶段建议固定 Balanced、预算、尺度、测试信号，比较布局时先检查拓扑与缺测，再对照偏移、有效点数、SH 与短波等分项，不用一个总分替代。
