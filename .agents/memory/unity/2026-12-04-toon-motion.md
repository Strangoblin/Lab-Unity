# ToonMotion 顶点动画

[Hankz 的《Shader 解析 15｜迪士尼动画法则》](https://www.bilibili.com/video/BV16hkWztEy7/)把时间缓动和空间映射拆开。视频约 3:06 讲二维面积守恒，4:53 讲底部剪切，5:22 演示急停的惯性前甩。

- `MotionController` 复用现有刚体或采样 Transform 的速度，估算起停时的速度滞后，按渲染帧写入剪切量与当前/上一帧形状。碰撞用法线方向的冲击速度驱动立方缓动压缩与弹性回弹，`PlayImpact` 提供同一个手动入口。
- `ToonMotion.shader` 各 Pass 共用局部底面锚定的形变。纵轴伸缩 `s` 时横截面两轴乘 `1/sqrt(s)`，行列式为 1。剪切沿高度线性变化，法线用形变矩阵的逆转置。原视频的 SDF 描边距离补偿只服务于隐式表面的距离值，顶点网格直接变换实际表面与法线。
- 原 `CamController` 目录改名为 `MotionController`。目录和既有文件的 `.meta` 原样移动，`CamController`、`RigidbodyMover` 的类型与源码保持不变。新组件与相机控制独立绑定，原场景资产未改。
- Unity 6000.3.14f1 / Metal 隔离副本完成 C# 编译与五 Pass 共 15 次 Shader 编译，无 Shader 消息。320×320 URP 捕获中，原形为 188×188，压缩为 246×110，回弹为 174×219，底边偏差最大 1 像素。急停剪切和上一帧参数通过断言。真实刚体落地在 Play Mode 中压缩至 0.5803、回弹至 1.1596 并回到 1.0000。运动矢量 Pass 已编译，时域抗锯齿画面与性能尚未测量。

手操测试场景位于 `Assets/Mine/Scripts/MotionController/ToonMotionTest.unity`。胶囊复用 `RigidbodyMover` 与 `CamController`，初始静置在 1.1 m 平台上，场景内无轨迹或演示脚本。用项目默认 `PC_Renderer` 的 Forward+ 取像发现 Toon 主光此前走 Forward 的 `unity_LightData.z` 路径，给 Forward Pass 补 `_CLUSTER_LIGHT_LOOP` 变体后明暗分界恢复。Metal Play Mode 用外部探针向实际输入系统送键，验证无输入静止、起步剪切 -0.306、松键剪切 +0.270，走下平台落地时缩放到 0.621、回弹至 1.144。

`RigidbodyMover` 的空格跳跃在 Update 记录按键边沿，FixedUpdate 消费一次。向上的碰撞法线记录支撑，覆盖刚体休眠。默认目标高度 1.25 m，起跳速度按 0.65 倍上升重力求出，过顶后切到 2.4 倍重力。实际场景的 Metal Play Mode 验证上升 0.600 s、下降 0.333 s、峰值 1.210 m，落地形变 0.580 → 1.160。长按仅起跳一次，空中再按维持同一峰值高度，落地后可再次起跳。

形变过渡改为分通道处理。`RigidbodyMover` 发布物理步移动意图和实际起跳事件。水平剪切只取沿移动方向的加速量，松键从当前剪切单调回零。纵向落地从当前缩放进入压缩，再次起跳从可见缩放接回纵向拉伸。共用 0.08 s 指数平滑时间常数，Shader 继续使用当前和上一帧最终形状。`ToonMotionTest` 在 Metal/Play Mode 的 60 Hz 按键验证中，松键前甩峰值 0.0000，切换 W→S 最大单帧剪切变化 0.039，二次起跳从缩放 0.580 接到 0.686，完整落地仍由 0.580 回弹到 1.160。
