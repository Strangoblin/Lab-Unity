# L5 掠射角与固定材质形状

[交互页](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L5/compare.html) · [实验说明](../../../Assets/Mine/Neural/Neural%20Material/README.md) · [首轮](2026-12-31-neural-material-l5.md)

- 继续用首轮的 Smith GGX 球和 15°、45° 拟合，保留 75°、110°、145° 测试。原 Neural 留出 NRMSE 44.66%，对齐几何和真实视向后仍有 43.95%。锁定解码斜率、Schlick 组的宽度与增益，只换高度相关 Smith，误差从 43.14% 降到 7.17%。
- 重新拟合后，单视向、双向对称、固定解码的 Smith 分别为 4.99%、4.63%、2.63%，纯解析 Smith 1.58%。对称与固定的交换方向偏差低于 7e−7。这个均匀金属适合固定形状。尚无复合材质、环境或性能证据。材质作者的操作便捷性待原型验证后再评估，保留现有面板。
- Unity 6000.7.1f1 / RTX 5070 / D3D12，MomentCheck.CheckPrototype 后运行 compare_l5.py --reuse-timing。原 match.bin 摘要一致，原版拟合、宽度补偿及缓存报告不变。未覆盖历史计时，未改训练权重、运行时或管线。
