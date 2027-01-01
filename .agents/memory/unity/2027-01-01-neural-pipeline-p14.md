# Neural Pipeline · P1.4 前向增强

[设计边界](../../../Assets/Mine/Neural/Neural%20Pipeline/Enhancement.md) · [报告](../../../Assets/Mine/Neural/Neural%20Pipeline/P14.md) · [交互页](../../../Assets/Mine/Neural/Neural%20Pipeline/Offline~/results/P14/compare.html)

P1.3 九帧抽样保持逐值一致。线性 RGB Huber 下训练 12 组 × 3 种子。冻结 H 换光 MAE 24.91，原前向 28.01，新组中 C 27.57，H 的训练目标与合成不同。所有模型亮区 MAE 高于前向，H 同部件邻接亮度差 4.01，教师 9.21。纯表面成图 J 在全强度时对换色无响应，精简表面残差 L 响应 0.95。加入局部均值仅改善 9/18 对。不同材质、光照和场景需要分开看。

复用 P1.2 表面条件与 P1.3 的采样、教师、对应及冻结权重。重跑与 Edge 抽样通过。尚无足够依据选择统一输出方式，未实现多模型联合推理、Unity 接入或 GPU 测量。
