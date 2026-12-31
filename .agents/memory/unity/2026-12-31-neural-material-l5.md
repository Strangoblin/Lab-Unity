# L5 中性物理检查、同材质留出对照与方向矩缓存

[实验说明](../../../Assets/Mine/Neural/Neural%20Material/README.md) · [交互页](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L5/compare.html) · [报告](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L5/report.json)

L4 至 L4.8 保持原行为。六个中性预设在每组 24 个方向未见能量超限，互易偏差 0.99%–8.27%。峰宽 2.5 时 GGX 最大方向能量 2.789，L5 可选双轴幅度补偿后为 0.446。没有对自由增益或任意参数组合做守恒保证。

匹配 Smith 高度相关 GGX 金属，用 15°、45° 拟合固定宽度和增益。75°、110°、145° 三个留出方向 NRMSE 为 PBRToon 14.98%、Neural 44.66%。训练目标与独立参考的遮蔽模型不同。后续分离掠射角模型、网络拟合与法线边界误差。

新材质 MomentsL5 默认启用 320 KiB 方向矩表。自定义编码、峰宽或绒面指数改变、缺表时回到实时网络。最差扫描组相对网络 NRMSE 0.125%。RTX 5070 D3D12 原生探针、Adaptive 二阶和高阶整次同步请求中位耗时复测分别降低 33%、29%、23%。两次各 432 个样本，未测纯 GPU 或 Metal。

复跑 l5.py → MomentCheck.BakeAndCheck → compare_l5.py。L4.8 动态与静态误差未变。未改训练权重、SSGI、场景和 Renderer。
