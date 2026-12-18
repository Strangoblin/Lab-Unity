# 表面探针接入 DiffuseGI

基准 e6983c0。原场景、Renderer 和 Quality 资产未改。[操作与验证](../../../Assets/Mine/Scripts/SSVGIManager/README.md#单方向表面探针)。采样点与探针一一对应，不聚类。Manager 的 Sampling 默认 MeshVertices，SurfaceProbes 复用静态几何快照、均布与三级 LOD。每相机全量历史，当前档前缀参与读写。换档提前观测，间距、实例变换或启用状态等变化整体重建。原型和正式 SSGI 共享 Gather 和接收重绘。没有引入 PCG 或第二个场景 Manager。

## 已验证

- Unity 6000.3.14f1、Metal、Edit Mode 预览副本。SurfaceProbeGI.cs 用原机位 960 × 640 的第 12 次真实观测和第 13 至 44 帧的屏幕均值对照。原场景五个接收器，间距 0.2。双三角形地面 B 的线性 RGB RMSE 从 0.019354 降到 0.004670，细分地面 A 从 0.004345 降到 0.004169，墙面 C 从 0.008861 升到 0.010899。间距 0.1 时 C 为 0.006764。墙面单独接收已知颜色与加入地面和石板后对比，差值超过 0.002 的像素为 0。地面 B 同类对比为 245 / 13302。
- 临时登记全屋 29 个实例。初版把无观测探针计入分母，地面出现周期性暗点。排除无观测点后 LOD 0 的 B 误差由 0.007618 降到 0.004658。有效性来自观测次数和历史年龄，射线未命中的零值仍可有效。LOD 0、1、2 观测数分别为 4246/19015、1115/4818、327/1245。已验证隔帧保持、换档前缀和非启用部分、两台相机 Auto 隔离、重建失效。
- SurfaceMeshCottage.cs 几何与 CPU 插值通过。SSGIUpdateRate.cs 使用 PC Renderer 内存副本，2 种采样 × 3 种输出 × 4 档更新通过，Motion 和合成输入通过。480 × 320 上有 6638 个亮像素与 Vertex 一致、26780 个回退像素与 Screen 一致，仅统计两路差异明显的位置。ProbeGI 和 ProbeDiffuse 编译零消息，Gather 改为累加有效观测后 ComputeShader 消息为零。
- 对照页与原始结果在 `tmp/sessions/2026-12-18-probegi-c0dd06ae/output/index.html`，从 SurfaceProbeGI.cs 可重建。WebKit 已检查切换和裁切。原型验证完成后活动场景 RenderScene，Quality 为 PC_RPAsset。

## 边界

几何门限不能验证局部遮挡，同向近邻会共享。LOD 2 下屋顶和细窄面有缺测。仍执行屏幕追踪，另有 CPU 建表、按档位展开的 27 格索引和逐像素查表开销。未评估 GPU 性能、动态场景和大场景容量。
