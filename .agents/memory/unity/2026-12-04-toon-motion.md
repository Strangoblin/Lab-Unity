# ToonMotion 顶点动画

[Hankz 的《Shader 解析 15｜迪士尼动画法则》](https://www.bilibili.com/video/BV16hkWztEy7/)把时间缓动和空间映射拆开。视频约 3:06 讲二维面积守恒，4:53 讲底部剪切，5:22 演示急停的惯性前甩。

- `MotionController` 复用现有刚体或采样 Transform 的速度，估算起停时的速度滞后，按渲染帧写入剪切量与当前/上一帧形状。碰撞用法线方向的冲击速度驱动立方缓动压缩与弹性回弹，`PlayImpact` 提供同一个手动入口。
- `ToonMotion.shader` 各 Pass 共用局部底面锚定的形变。纵轴伸缩 `s` 时横截面两轴乘 `1/sqrt(s)`，行列式为 1。剪切沿高度线性变化，法线用形变矩阵的逆转置。原视频的 SDF 描边距离补偿只服务于隐式表面的距离值，顶点网格直接变换实际表面与法线。
- 原 `CamController` 目录改名为 `MotionController`。目录和既有文件的 `.meta` 原样移动，`CamController`、`RigidbodyMover` 的类型与源码保持不变。新组件与相机控制独立绑定，原场景资产未改。
- Unity 6000.3.14f1 / Metal 隔离副本完成 C# 编译与五 Pass 共 15 次 Shader 编译，无 Shader 消息。320×320 URP 捕获中，原形为 188×188，压缩为 246×110，回弹为 174×219，底边偏差最大 1 像素。急停剪切和上一帧参数通过断言。真实刚体落地在 Play Mode 中压缩至 0.5803、回弹至 1.1596 并回到 1.0000。运动矢量 Pass 已编译，时域抗锯齿画面与性能尚未测量。
