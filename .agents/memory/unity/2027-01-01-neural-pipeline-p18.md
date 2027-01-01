# Neural Pipeline P1.8 · 三维风格化教师

[实验记录](../../../Assets/Mine/Neural/Neural%20Pipeline/P18.md) · [交互对照](../../../Assets/Mine/Neural/Neural%20Pipeline/Offline~/results/P18/compare.html)

- 用户同意先以三维教师检验流程，再过渡到二维艺术教师。P1.8 制作晴日水粉整体画面，沿用 P1.3 场景、P1.6 受光分区、P1.7 金色断笔。七项可关，分项只描述这一画法。没有训练学生。
- 运行 `python -B Offline~/p18_views.py --export` 生成 20 帧 NPZ。源组为灯塔 00–08，09–19 保留换光、换角和灯塔留出机位。逐步增量 delta 可相加，effect 记录关闭该项后重算的成图差异。BaseColor 仅供核验。
- 绕拍 10° 同点笔触相关系数 0.935–0.943。高光平均影响约 1.5% 前景。与旧二维图的 MAE 在灯塔下降，在庭院和观星台上升，不能据此宣称已学会原画。后续先用固定三维教师比较成图、分项及联合监督，再控制可见标签和机位数量。
