# Neural Pipeline P0 · 单帧输入、输出与排序

[历史研究与来源](../../../Assets/Mine/Neural/Neural%20Pipeline/P0.md) · [对比页](../../../Assets/Mine/Neural/Neural%20Pipeline/Offline~/results/P0/compare.html) · [报告](../../../Assets/Mine/Neural/Neural%20Pipeline/Offline~/results/P0/report.json)

跨项目候选路径已归档。阶段编号以[风格化研究流程](../../../Assets/Mine/Neural/Neural%20Pipeline/README.md#研究流程)为准。

- 用户视频 01:55–01:57 的 ANR 7.5 Character Shading 在光照后识别表面，预测响应参数，经 Shader 合成角色 HDR。未证实缩写全称。不要与 Apex 同名产品或 DLSS RR 混在一起。
- 离线复用 L4.8 和 T4 的隔离 GPU 读回。单球法线压缩留出整图 NRMSE，解析 LUT 0.30%，RGB 残差 1.89%，预测余弦再查表 2.04%。T4-A 到 T4-B 以原样为 11.02%，1/4 目标格点残差双线性 9.26%，小网络细化 8.76%。教师采样有成本，T4-B 不是光子真值。单水晶球四距离光子图在无距离线索时的共同预测阴影区下界为 71.42%。
- 当前 T4 没有相机侧三个 Transparent 标签，光空间打包码双线性混合、训练与运行时边界调制差异需验证。建议 P1 比较同色异材的语义 ID 与参数重着色，测全链路开销。
- P0 只写 Offline~ 与说明，未接 Editor、未改生产 Renderer、未测整帧收益。重跑依赖本地未跟踪的 Neural Transparent 和既有 GPU 缓存。
