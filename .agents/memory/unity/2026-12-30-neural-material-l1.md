# Neural Material L1 三层双通量

[复跑与边界](../../../Assets/Mine/Neural/Neural%20Material/README.md) · [对比页](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L1/compare.html)

L0 复跑结果保持不变。L1 固定五维输入与双 16 宽网络，三层双通量叠加，仍以经验方向项调制。独立测试 NRMSE 为网络 1.61%、768 B 非均匀分解表 1.32%。相同大小的均匀 LUT 误差 3.92%，测试表应控制参数化。Windows RTX 5070 D3D12 球体为 1.86% 与 1.31%。1080p 约 25% 覆盖，六种顺序的同步请求墙钟差异不稳定。未测 Metal 或纯 GPU 时间。下一步优先验证增加独立材料维度后是否仍可有效降维。
