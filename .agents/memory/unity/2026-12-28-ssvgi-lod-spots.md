# SSVGI 增点斑纹诊断

基于 0be1bdb 之上的未提交 LOD 现场。仅在独立预览场景使用布局副本，未修改实现、场景、烘焙资产。见 [对照图](../../../tmp/sessions/2026-12-28-ssvgi-lod-check/output/index.html)、[指标](../../../tmp/sessions/2026-12-28-ssvgi-lod-check/output/metrics.txt)、[复测脚本](../../../tmp/sessions/2026-12-28-ssvgi-lod-check/staging/)。依次用 unityctl script execute -t 240 -f 执行 Frozen.cs、More.cs、Cross.cs、Encode.cs，再用 python3 执行 metrics.py 和 report.py。实验只反映此机位与路径，运行时旁路数据回放仅用于预览。

- 1080×720 Metal，Progressive，Balanced，Low，间距 32，visibilityFactor 1.5，每 4 帧更新，τ=0.5，时间步长 1/60。沿相机前向推进 3.5 m 时 Wave #99 第 239 帧进入前缀，已更新 65 次，最后采样第 236 帧。固定相机、时钟、点历史，对比 99 和 100 点，投影处亮度 0.11936 → 0.13530。切回后亮度完全一致。
- 固定机位 128 次更新，Wave 104 个点的历史与投影处 Screen Input 同时域滤波亮度最大差 0.000046。固定 100 点的半径，只切换 #99，投影处增加 0.01516。仅 8 次时已增加 0.01512。附近邻点法线与信号差异大，首帧直接纳入完整权重，重建突变可独立于预热时间复现。建议试连续激活权重，同时用于颜色、分母和一阶矩，并连续缩放半径。另有时间波动，当前步进与逐帧更新相邻观测差 RMS 0.000870 / 0.000221，按观测序号比较，非等时长。
- Stage 的 lodPending.TryGetValue 缺键时返回默认值 0，与目标 0 相等会跳过登记，预热 64 次在 L2→L1 用 67 帧、L1→L0 用 256 帧。Progressive 全量 Gather 不走该状态机。固定 N、半径、历史与时钟，两种模式查询表在 Wave L1 的 284/1536 个单元中心过滤后集合仍不同，L2 一致。候选表构造使用不同的拓扑支持范围。未单独证明跨缝漏光。
