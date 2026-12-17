# 统一 SSGI 的漫反射更新频率

## 改动与边界

- 基准 `73dc4e1`，工作区已有透明法线接收、面板与场景改动。统一 SSGI 以前依照 Manager 频率跳过 Gather，DiffuseGI 的 Trace、两级 Spatial 和 Resolve 仍然逐帧执行。恢复 `f826be5` 的降频范围，保留 `391e8f6` 引入的屏幕回退。
- `SSGIPerformanceControls.diffuseUpdateRate` 支持 Auto 和每 1、2、4 帧。Auto 用有效 Vertex 接收器的 Manager 频率，其他情况每帧。频率覆盖不写回 Manager。每台相机的漫反射观测序号独立于 AO、Specular 和显示帧。接收几何改变会提前刷新，缺少可靠重投影时强制刷新 Screen。
- 使用现有时域颜色和深度双缓冲。跳帧重投影使用运动矢量与相机深度，不再重复混合同一次观测。无效区域 RGB 为零、alpha 为负，下一次有效观测替换它。隔帧时即使权重为零也保留屏幕缓存。没有新增场景对象或改动 Renderer 资产。

## 历史功能核对

| 历史来源 | 当前统一入口 |
|---|---|
| `3be1880`、`59b599a` 的实例寻址、遮挡保持、过期淡出、自动选相机、独立相机历史、重置 | 复用 Manager 和共享顶点 Pass，已具备。Known Colors、Samples、Age、Base Only 的专用显示仍限小屋原型。统一入口可将强度全部清零作底图对照 |
| `31983c0` 的 AO、Diffuse、Specular 同源对照和 `f826be5` 的降频 | 三分量保留。此次补齐隔帧追踪。Screen Current 和 Screen Temporal 可通过 Screen 输出及 Temporal 权重 0 或正值对照 |
| `1f4174c` 的独立入口 | 私有透明层选项已经由共享 TransparentFeature 取代。按需请求运动矢量未迁入统一入口，现有统一 Pass 总是请求 Motion。隔帧重投影需要它 |
| 原型和独立 Feature 的诊断 | 统一 Debug 只分 AO、Diffuse、Specular。Diffuse Trace、Confidence，AO Depth、Normal，Specular 来源和滤波阶段仍由独立入口提供 |
| `c589e4c`、`4e33a11` 等历史简化 | 统一入口曾主动移除接收反照率、Diffuse 距离衰减、AO 衰减及历史权重调试。独立 Feature 仍有部分调节。未自动恢复这些选项 |
| 密度 LOD、稀疏补点、从锚点直接追踪、方向性与多次反弹 | 计划或研究项目，未找到已接入统一入口后被删的实现 |

## 验证

Unity 6000.3.14f1 / Metal，EmberfallCottage 预览，PC Renderer 内存副本仅加载统一 SSGI，480 × 320、Opaque Diffuse。回归脚本在 [Validation~](../../../Assets/Mine/Scripts/SSVGIManager/Validation~/SSGIUpdateRate.cs)，运行方式见同目录上级 README。脚本用负哨兵检测材质是否真正执行，避免仅核对调度计数。

- Edit Mode 的 Screen 和 Vertex 各 16 次请求，1 / 2 / 4 帧档实际执行 16 / 12 / 10 次；Auto 分别 16 和 10 次。AO 和 Specular 每次执行。两帧档时域权重为 0，四帧档为 0.9。第八到第九帧静止跳帧的 RGB 差超过 0.002 的像素为 0。测试过移动接收面、参数变更、输出切换和无 Manager 回退。
- Play Mode 中四帧档 24 个独立帧，8 次预热后移动相机，追踪 12 次，跳过 12 次时顶点历史逐项保持。第二相机起始观测独立，关闭再开启 Diffuse 立即追踪。已恢复非播放状态和原管线。
- 证据见 `tmp/sessions/2026-12-17-ssgi-rate-01/output/`。未测 GPU 耗时、快速遮挡变化的主观画质、透明运动表面或其他平台。新露出的像素可能在下一次追踪前缺少间接光。
