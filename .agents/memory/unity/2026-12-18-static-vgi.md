# 静态 VGI 可见表面缓存

从 5e6cd5f 开始，框架 b6b807b。[实现与复测](../../../Assets/Mine/Scripts/SSVGIManager/README.md#静态-vgi--按可见面积管理)。StaticVGI 按可见表面的投影生成单方向世界点，沿用 DiffuseGI、时域累积和 Vertex / Hybrid 合成。原顶点、SurfaceMesh 均布模式独立保留。未改场景和 Renderer 资产。

- Unity 6000.3.14f1 / Metal，原型与正式 StaticOwner、StaticResolve 编译通过，Compute 零消息。小屋预览副本 960 × 640，八组对照页在 `tmp/sessions/2026-12-18-static-vgi-a60cead1/output/index.html`，由 Validation~/StaticVGI.cs 生成。已验证 WebKit 视角和图层切换。
- 原机位 29 个实例驻留 3417 点，平移 0.18 后 3286 点保留原坐标和观测次数。关闭外墙后 3052 点继续积累。缩到原投影线性尺寸的 1/32 时仅调度 16 格、驻留 6 点，拉近后 3409 点。每次追踪更新上限 512 时实测峰值 232，20 次后无待更新点。隔帧、相机隔离、重新登记、变换排除、空视锥释放通过。
- 极远镜头纯 VGI 容易漏光。SSGIUpdateRate.cs 在 480 × 320 另测，稀疏邻域原先让单个有效黑色覆盖屏幕信号。Hybrid 增加邻域支持度后，10 个纯 Vertex 低于 0.001 且 Screen 超过 0.005 的像素都恢复至 0.002 以上。36 组更新序列、Motion 与合成输入、SurfaceMeshCottage.cs、SurfaceProbeGI.cs 回归通过。
- 首轮暂不保留遮挡或离屏点。配额按相机计算。还有全尺寸 ID 图和接收器重绘，CPU 发现与遍历未按大世界分区，未做 GPU 性能或超大场景实测。
