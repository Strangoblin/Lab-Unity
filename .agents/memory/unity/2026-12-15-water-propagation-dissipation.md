# 水面交互波的传播与消散

WaterInteractionProcessor 在 Water Look 下保留两个 0 到 1 滑条，默认值均为 0.5。Wave Propagation Speed 控制波动系数和目标步频，Wave Dissipation Speed 控制每秒衰减率与速度阻尼。旧场景用 FormerlySerializedAs 接收旧字段，在反序列化回调中一次性映射为原值与 1 减原值，不覆盖之后的独立设置。

Unity 重载后，WaterInteractionDemo 原 0.6 映射为传播 0.6、消散 0.4，未保存场景。Apple M2 Metal 隔离测试在 10 m、256²、30 Hz 下运行 1 秒。保持消散 0.5，传播从 0 到 1 时高度平方加权平均半径由 0.186 m 增至 1.907 m。保持传播 0.5，消散从 0 到 1 时剩余波幅 RMS 由 0.00148 降至 0.000000777。结果是单一冲量下的对照，不代表滑条与实际速度线性对应。

验证脚本 `tmp/sessions/2026-12-15-water-propagation-dissipation/staging/Check.cs`，同任务 `output/results.txt` 留存测量。
