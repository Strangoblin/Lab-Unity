# Neural Material L1.5 物性调节

[交互实验台](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L15/compare.html) · [模型与复跑](../../../Assets/Mine/Neural/Neural%20Material/README.md)

实验目录内的九个物性滑杆通过光程与系数分解为五个网络输入，双 16 宽网络同时返回反射与透射。GGX 高光为公共解析项。用边界样本补训，透射按表皮厚度排序避免翻面差异。网络独立介质误差 1.42%，分解 LUT 0.26%。D3D12 实测 21 组参数，两朝向、含高光与去高光、三变体。去高光扫描误差分别为 1.59% 和 0.28%，未比较 L1.5 性能或 Metal。L0 结果与 L1 主误差复核不变。Chrome 验证九项控制和预设，浏览器与离线介质响应 4096 点最大绝对差 2.39e-7 以内。
