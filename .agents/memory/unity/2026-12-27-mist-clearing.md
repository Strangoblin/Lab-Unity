# Mist 互动排雾与筛选方式

`8900949` 见 [排雾与回填](../../../Assets/Mine/Scripts/FieldManager/Mist/README.md#排雾与回填)。阶段 B 的占用变化进入压力求解，渲染只挪动纹理 UV，等密度区几乎无变化。现在有互动输入时，投影后每个固定步增加一次 AdvectWake，复用状态 RG 保存上下层相对密度偏差。占用率限制密度，开放面上的速度带动尾迹，世界距离控制扩展，外围局部堆积，上层恢复较快。观察与光照同样应用偏差。只用现有 Interaction，归零、处理器失效或关闭流场时清 RG，保留 BA。局部视觉近似，不保证质量守恒，Global Fog 独立。

## 按 Layer 还是按 Pass

[12 月 15 日的管线改造](2026-12-15-interaction-normal-capture.md#其余管线-feature-改为基于-passcustomfeature-除外) 以 LightMode 与渲染队列筛选。MistDemo 实测 Terrain、桥墩、岩壁、球体均使用 URP/Lit 并共享 DepthOnly。MistGroundHeightCapturePass 暂保留 Ground Layer Mask 与补集，以免桥面替代地表并改变坡度。若统一材质时有专用 MistGround 和 MistObstacle LightMode，可同时迁移捕获相机的剔除和两张高度图的 RendererList。动态物体已经按处理器列表或 Anchor 选择，使用显式当前与上一姿态绘制，不按 Layer 筛选。

## 回归

Unity 6 D3D12 编辑模式，128²、64 × 64 米、厚度 1 米。Interaction 1，纯色 Mesh，方块 3.75 m/s 扫过后方未占用格，低层相对偏差 −0.664、高层 −0.493，低层边缘峰值 +0.411。抬离 3 秒后低层最大绝对偏差 0.0678。AABB 静止无累积，强度 5 的实心墙阻断测试通过。临时跟踪球直径 1.4 米，使用原场景 Speed 0.65、Weight 1、Strength 1。对照左侧临时清零状态，保留同一帧的速度与 UV 位移。

- [对照回放](../../../tmp/sessions/2026-12-27-mist-clearing/output/compare.html) 与 [互动回读](../../../tmp/sessions/2026-12-27-mist-interaction-5ec6833b/output/result.txt)。
- 源汇、流场、壳体结果分别在 `tmp/sessions/2026-12-27-mist-source-881e1d48/output/`、`tmp/sessions/2026-12-27-mist-flow-010b760e/output/`、`tmp/sessions/2026-12-27-mist-panel/visual-20261227-141217/`。
- 编译通过，Mist 五个 Pass 保留已有的三条 Mist_TransportDensity / Mist_IntegrateRay 可能未初始化警告。未测 Play、Metal。未保存现场，原场景、预制体、两项设置的文件哈希不变。
