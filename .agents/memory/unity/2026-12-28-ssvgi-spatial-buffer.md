# SSVGI 表面点 LOD 与双向空间缓冲

在 0be1bdb 的未提交 LOD 工作区实施，保留用户暂存内容、场景和烘焙资产。见 [使用大纲](../../../Assets/Mine/Scripts/SSVGIManager/README.md#表面点-lod)、[本轮独立补丁](../../../tmp/sessions/2026-12-28-ssvgi-spatial-buffer/output/spatial-buffer.patch)。

## 当前实现与参数

- 面板名称为 `Vertex Blend Frames`，序列化字段沿用 `lodWarmupUpdates`。范围 0–120。新建组件默认 Progressive、16 帧，当前 Demo 保存为 Static GI、Stage、120 帧。下方实验使用的 64 帧是测试值。按各相机实际绘制 GI 的帧数推进，0 立即。初次初始化、重置和模式切换直接落到目标。每点线性推进再 smoothstep，可反向折返。光照历史独立，前 8 次均值，之后按时间常数更新。
- Progressive 仍完整 Gather。半径按激活权重和计算，激活进入分子、分母和 Balanced 矩。Stage 移除 pending，按各档末点激活权重的相邻差混合各烘焙表的归一化结果。升档渐入逐帧 Gather，退场点保持采样到权重归零。切换期间额外绘制非零档。未测 GPU 时间。

## 布局与烘焙

- [布局](../../../Assets/Mine/Scripts/SSVGIManager/VGIPointLayout.cs) 只保存一份 L0 的 `positions / normals`。各平滑片用最远点采样排序，先放粗档，再逐档追加。第 k 档使用前 `levelCounts[k]` 个点，ID 和位置跨档固定。切档无需更换网格、映射父点或转移光照历史。
- 各档共用 TEXCOORD3 的单元网格，按 `levelTableOffsets` 从 `levelTables` 取各自的候选表。L0 的 `table` 也供离线评估。每档半径为 `r0 × √(N0 / Nk)`。渐进表 `progressiveTable` 以最粗半径收集全部点，运行时按活跃前缀和距离筛选。缺少此表时回退 Stage。
- [SurfaceLODBake.BakeFromLayout](../../../Assets/Mine/Scripts/SSVGIManager/Editor/SurfaceLODBake.cs) 默认生成 3 档，间距倍率 1.5，附加渐进表。[正式烘焙器](2026-12-28-ssvgi-production-baker.md) 与自动绑定共用生成过程。旧版逐档报告与 Demo 写回入口已退出生产流程。

### Demo 各档点数与半径（物体空间）

| Mesh | L0 点数 / 半径 | L1 点数 / 半径 | L2 点数 / 半径 |
|---|---:|---:|---:|
| Wave | 104 / 0.333 | 46 / 0.501 | 21 / 0.741 |
| Plane A | 64 / 0.333 | 28 / 0.503 | 13 / 0.739 |
| Plane B | 64 / 0.333 | 28 / 0.503 | 13 / 0.739 |
| Fold | 136 / 0.333 | 60 / 0.501 | 27 / 0.747 |
| Left | 938 / 0.333 | 417 / 0.499 | 185 / 0.750 |
| Back | 1328 / 0.333 | 590 / 0.500 | 262 / 0.750 |
| Amber panel | 140 / 0.333 | 62 / 0.500 | 28 / 0.745 |
| Floor | 2076 / 0.333 | 923 / 0.499 | 410 / 0.749 |

原离线评估的各档 `holes / noLive / emptyCells` 均为 0。Fold 的 L0/L1/L2 渐变误差约为 0.0070 / 0.0183 / 0.0293，加权中心偏移约为 21.2 / 51.1 / 80.2 mm。粗档适合远景，近景即使无空洞也可能损失细节。

## 运行时选档与混合

1. [SSVGIManager.UpdatePointLod](../../../Assets/Mine/Scripts/SSVGIManager/SSVGIManager.cs) 按相机和实例独立计算。每米像素数为 `p = 0.5 × 目标高度 × |P[1,1]|`，透视相机再除以包围盒中心视深（至少为近平面距离）。所需点数 `needed = Visibility Factor × surfaceArea × (p / Vertex Spacing)²`。组件默认间距 32 px、可见系数 0.5，Demo 可见系数为 1.5。自动模式下投影半径小于 2 px 使用最粗档，已初始化且完全位于近平面后方的物体保留上次目标。
2. 每点进度 t 每个相机绘制帧最多变化 `1 / Vertex Blend Frames`，活跃权重 `a = t²(3 − 2t)`。跳过 Gather 也推进，折返从当前权重继续。Vertex Distribution 用同一权重绘制。关闭 Distance LOD 立即使用 L0。
3. Stage 的 `LOD Override` 默认 −1 自动，0/1/2 强制档位。自动切换在点数阈值两侧使用默认 0.15 的回差。由细到粗取各档末点的 a，减前一档末点的 a（首档减 0）。混合系数非负且和为 1。每个非零档按各自半径和表归一化后相加。
4. Progressive 的目标点数为 `clamp(round(needed), N最粗, N0)`。有效点数为 Σa，半径为 `r0 × √(N0 / Σa)`。活跃权重同时参与颜色、分母、一阶矩和权重诊断。`ReadLodProgressiveCount` 读目标数，`ReadLodEffectiveCount` 读有效数，`ReadLodDisplayLevel` 读 Stage 已完成过渡的档位。
5. 点、历史槽与静态缓存按完整点数保留，每台相机每个历史槽另需 CPU 和 GPU 各 4 字节的进度。表面积估算无法精确处理遮挡、朝向和局部出屏。非均匀缩放、动态改表及 GPU 耗时未验证。缓冲能平滑点数变化，邻域缺测与单点主导仍可能产生斑纹。

## 验证记录

- [CheckLodRuntime](../../../Assets/Mine/Scripts/SSVGIManager/Validation~/CheckLodRuntime.cs) 在 Metal、1080×720 的 8 帧基准中，强制 L0、L1、L2 分别观测到 1,820、794、351 个点，非活跃点无观测。L1 升到 L0 后保留全部 794 个已有槽的计数。Progressive 下 Floor 后退 8 m 时目标数从 1,801 降至 626。覆盖双向过渡、折返、每四帧采样和零帧缓冲。固定回归 [SurfacePoints](../../../Assets/Mine/Scripts/SSVGIManager/Validation~/SurfacePoints.cs) 使用 Stage、LOD Override 0。
- [Metal 复测](../../../tmp/sessions/2026-12-28-ssvgi-spatial-buffer/output/) 使用 [脚本](../../../tmp/sessions/2026-12-28-ssvgi-spatial-buffer/staging/) Blend.cs 和 Pixels.cs，从预览场景沿原路径前进。第 239 帧 Wave 目标 100，64 帧缓冲下有效点数 85.56，#99 已观测 65 次。停稳并冻结相机、时钟和历史后只切换 Wave 99 ↔ 100 个点，测量投影像素 (730, 316)。0/8/16/64 帧投影像素最大相邻亮度差为 0.015943/0.003311/0.001691/0.000461。相邻帧全图差 >0.005 的像素数峰值 1213/0/0/0，首末帧对比各为 1213。Stage L0→L2 中点像素与端点均值差 0.000045。结论仅限此例，不代表移动时所有斑点消失。
- CheckLodRuntime、SurfacePoints、CheckEvaluator、CheckBakePipeline 通过。Metal PrototypeSurface 编译 0 消息。未改烘焙点或候选表。
