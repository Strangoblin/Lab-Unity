# Neural Pipeline P1.7 · 三层教师与可选高光

[职责定义](../../../Assets/Mine/Neural/Neural%20Pipeline/Teachers.md) · [阶段报告](../../../Assets/Mine/Neural/Neural%20Pipeline/P17.md) · [交互页](../../../Assets/Mine/Neural/Neural%20Pipeline/Offline~/results/P17/compare.html)

- 用户确定艺术教师负责整体风格，解析教师负责空间、物体等逻辑，第三层教师的组成与职责自由，由风格决定。光照、材质、屏幕均为例子。分层不限定推理网络或执行顺序。
- P1.6 校色底图上叠加两套自定义高光笔形。金色主笔与碎光两个通道、冰蓝弧光单通道。27 个模型。金色完整画域分项高光 MAE 5.57，合并监督 13.70，合并区域 IoU 较高但不能单独调色。两种局部目标都未改善对原艺术图的整图 MAE。
- 复用原 P1.3 光栅与 P1.4 推理，增加原法线读回。重训、浏览器抽检与采集回归通过，未测 Unity GPU，权重表可直接查值。
