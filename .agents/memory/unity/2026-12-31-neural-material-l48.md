# L4.8 分量选源与高阶背景

[实验说明](../../../Assets/Mine/Neural/Neural%20Material/README.md) · [Metal 报告](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L48/report.json)

复用 L4.7 材质和风格分层。散射、高光、绒面独立选择细化的亮源。四张多宽光源环境的亮源 NRMSE 从 2.78% 降到 2.26%，二阶背景下整图从 6.17% 到 6.20%。高阶背景独立开启后分别为 4.95% 和 4.93%。不要把背景收益归因于选源。五张无竞争图的预算模式与 Adaptive 一致。

Unity 6000.7.1f1 / Metal M2 批处理 JointCheck.Regression 完成，L4.8 数值检查通过。按用户要求先保存。待续工作包括旧版本离线复核、交互页、GPU 成本与动态稳定性。未改管线配置和 SSGI。

## D3D12 续验

[交互页](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L48/compare.html) · [数值、动态和同步计时](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L48/validation.json)

- RTX 5070 连续读回 L4.8 至 L4，五套离线检查通过。poly_haven_studio 的等距像素受点积舍入影响，按 12 位小数稳定聚类后，九张光照表共 5,904 个数与仓库完全一致。未改原始表、运行时材质、Renderer、场景和权重。
- 分量选源的整体相邻残差 P99 较低，切换点较差。拉丝峰换源 P99 为 0.02917，固定 LightBudget 同区间为 0.00357。动态材质优先 Adaptive。未测相机运动与动态探针重分类。
- 同场画面已改为共用白色主灯、几何与视角的正面散射对照。PBRToon SSS 权重 1 与 Neural 薄层正面关闭透射、高光、环境光和提亮。默认无风格化，可同步压缩正面 0.8。固定衰减使正入射半球反射率为 0.25，另保留原始白色响应。60° 中性匹配组平均 Y 为 0.0689 和 0.0810。关灯及 N·L ≤ 0 均为零。截断也限制了跨交界散射，只比较受光面。
- 只刷新画面可用 ForwardComparison.CaptureAligned 和 compare_l48.py --reuse-timing。历史完整材质的计时与散射对照分开，不能用下列数字给两个散射函数排名。
- 2048² 单相机请求同步墙钟，完整两批各 792 次。复测中位 PBRToon 0.905 ms，SSS 组 0.925 ms，Neural 原生探针 2.727 ms。高阶 JointBudget 和 Adaptive 快慢不稳定。首次完整采集波动更大，全部 CSV 在对照页保留。纯 GPU Pass、Metal 耗时仍未测。
- 复跑 JointCheck.Run、ForwardComparison.Run，再运行 l48.py、compare_l48.py。建议保持真实几何和中性解码，积分前只编辑指定分量，合成调色独立，另测能量。详见实验说明。
