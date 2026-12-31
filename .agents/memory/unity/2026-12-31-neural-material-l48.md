# L4.8 分量选源与高阶背景

[实验说明](../../../Assets/Mine/Neural/Neural%20Material/README.md) · [Metal 报告](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L48/report.json)

复用 L4.7 材质和风格分层。散射、高光、绒面独立选择细化的亮源。四张多宽光源环境的亮源 NRMSE 从 2.78% 降到 2.26%，二阶背景下整图从 6.17% 到 6.20%。高阶背景独立开启后分别为 4.95% 和 4.93%。不要把背景收益归因于选源。五张无竞争图的预算模式与 Adaptive 一致。

Unity 6000.7.1f1 / Metal M2 批处理 JointCheck.Regression 完成，L4.8 数值检查通过。按用户要求先保存。待续工作包括旧版本离线复核、交互页、GPU 成本与动态稳定性。未改管线配置和 SSGI。
