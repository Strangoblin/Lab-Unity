# Neural Material 薄层 L0

[实验入口与复跑](../../../Assets/Mine/Neural/Neural%20Material/README.md) · [对照页](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/compare.html)

独立薄层材质只依赖 URP。五维输入，网络只拟合归一化响应，外部乘光色及衰减一次。解析合成目标含 Lambert 和 Beer–Lambert 项。模型使用半精度可表示的常量，以 float 计算。不要将结果外推到真实介质或 FP16 运算。

Unity 6000.7.1f1、Windows D3D12、RTX 5070，默认 Forward Pass 同步编译并读回。16 宽模型的全域 NRMSE 1.39%，厚度留段 2.25%，掠射 3.06%。98,304 点 UV 扫描 NRMSE 2.00%，对离线网络最大绝对差 2.24e-7。临时预览场景球体 NRMSE 2.25%。两次球体与扫描复跑生成同一对照页。未测性能、Metal 或真实叶片散射。
