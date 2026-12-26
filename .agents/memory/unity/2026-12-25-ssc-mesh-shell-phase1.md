# SSC 网格壳体阶段一（2026-12-25）

在现有 SSC 上新增 `VolumeMode`（AABB / Mesh）：Mesh 模式用**云高度场驱动的细分盒壳网格**替代全屏 AABB Raymarch——顶面按云高度场采样下落"盖住"云顶、底面不变，压缩步进空间；密度场、光照、颜色、阈值、Composite 重建与抖动/步数档位均未改动。

## 实现

- 设置：`volumeMode`（Technical，`AABB` / `Mesh`，默认 Mesh）、`shellTopMargin`（Technical，默认 1 m，仅 Mesh）、`meshSpacing`（Performance，Inspector 显示 Mesh Spacing / 说明 Shell Point Spacing，米/点，默认 1 m，仅 Mesh 生效）、`quality`（原有三档步数/降采样）。**没有**新增 jitter 模式或步数模式；抖动仍是 `Hash_Sine21(uv)`，步数仍为 Low 32 / Medium 64 / High 128。
- `MeshVolumeShell.Create(worldSize, worldSpacing)`：世界空间均布网格，各轴段数 = `ceil(size / spacing)`（1 m 时 500×20×500 云约 544k 顶点 / 1.08M 三角形；2 m 约 140k / 280k）。单位盒封闭壳正向绕序，无法线、bounds 单位盒。
- `SSCFeature` Mesh 模式录制 3 个 RasterPass（Shader 缺 Pass 或 `volumeMode = AABB` 时回退全屏路径）：
  1. `SSC Shell Front Depth`（Cull Back / LEqual / ZWrite On，私有 D32）→ R32F `_SSCFrontDepth` 最近进入距离。
  2. `SSC Shell Back Max`（Cull Front / ZTest Always / Blend One One + BlendOp Max）→ R32F `_SSCShellBackDepth` 最远退出距离（高度场顶面使壳体非凸）。
  3. `SSC Shell Ray March`（Cull Front / ZTest Always）：距离等于 Back Max 的片元才步进（其余 `discard`），云缓冲 `clear=true`；`_SSCCloudTexture` 与静态云字段契约不变。
- `SSC.shader` 顶点 `SSCShellVertexWS`：`heightT = saturate(positionOS.y + 0.5)`，`y = lerp(cloudBottom, SSCShellTopY(xz), heightT)`。`SSCShellTopY` 用与密度同源的 `DensityLOD(..., 4)`（LOD4 是各步进 LOD 上界）与 `DensityH` 剖面反解 `noise * heightDensity = threshold` 的最高点，加 `_SSCShellTopMargin` 夹到原云顶；低于阈值的列取连续极限 `ratio=1 → tTop=middle`（消除空列 40↔44 断崖，1 m 网格最大插值低估由 5.6 m 降到 2.5 m）。当前云（500×20×500, threshold 0.2, middle 0.2, thickness 0.5, scale 2）云列顶面 44–57 m、均值约 48 m（AABB 顶 60 m）。
- 步进格 `IntegrateCloud(cameraPos, dir, tNear, tFar, tScene, tStart, tStop, jitter)`：步长与 4 段 LOD 仍锚定 AABB 解析区间 `[near, far]`（`tNear/tFar`）；网格只裁剪求值范围 `[tStart, tStop]`（`tStart` = 正面深度，相机在云 AABB 内取 0；`tStop` = min(背面距离, 场景距离)）。`if (tCurrent >= tStart)` 守卫跳过前导采样，`tFar = min(tStop, tFar)` 提前 break 跳过顶部零密度采样，步长钳制仍用 AABB far（`tSpanEnd`，避免裁剪后末步变短导致顶部变淡）。AABB 路径传 tStart=0 / tStop=far。网格与 AABB 采样位置与 LOD 分段逐点一致，只少算顶部空采样。
- `Frag_ShellRayMarch` 用 `CloudRayBounds` 取解析 `[near,far]/方向/场景距离` 作步进格锚点，网格正面/背面距离只作裁剪；相机在云 AABB 内起点取 0。`_SSCFrontDepth` / `_SSCShellBackDepth` 用 `SetGlobalTextureAfterPass` + `UseGlobalTexture` 绑定。
- `ShellMeshCache`（Feature 持有）：按 (size, spacing) 缓存；编辑模式用 `EditorApplication.delayCall` 延迟 `DestroyImmediate`，运行时 `Object.Destroy`。修复 Inspector 任意改动触发 `OnValidate → Create` 时旧实现 `DestroyImmediate(Mesh)` 报 "Destroying Mesh assets immediately is not permitted during physics trigger/contact, animation event callbacks, rendering callbacks or OnValidate" 的问题（现在 Create 不销毁网格，仅尺寸/间距变化重建并延迟销毁）。
- 旧验证脚本 `OptimizationCheck` / `HDRBoundaryCheck` / `SSCDensityAB` 的 `Select` 固定 `volumeMode = VolumeMode.Aabb`；`SSCCompileCheck` 回到 4 个 ray count 关键字；`Fixtures/SSC-before-mesh-shell-2026-12-25.shader.txt` 为改前快照。

## 验证（RTX 5070 / D3D12 / Unity 6000.7.1f1，场景 SSGIDistantReflectionTest）

- 编译：`unityctl asset refresh` 通过；`SSCCompileCheck` 5 Pass × 4 关键字无 error（仅旧 `pow` 负底数警告 ×1）。
- 视觉（960×540 ARGB32，speed=0，jitter=1，Medium；`mesh-visual-20261225-102301-3f50dbf6`）：
  - `aabb` 与改前基线：far 逐像素 0 差异；grazing / inside RMS 0.33 / 0.23（场景非确定性）。
  - `aabb -> mesh`（1 m spacing / 1 m margin）：far RMS 1.60 max 111，grazing 1.22 max 88，inside 2.70 max 158（8-bit，mean 0.20 / 0.10 / 0.28）。残差来自 `Hash_Sine21(uv)` 对 uv 末位精度敏感（网格 uv 来自 `SV_Position / 纹理尺寸`，与 Blit 插值 uv 差 1 ulp 即换 dither 图案），非形态变化；移除 IGN 前的等价对照中 AABB vs Mesh RMS 仅 0.10 / 0.08 / 0.16。
  - `mesh -> mesh-2m`（spacing 2 m / margin 2 m）：RMS 0.18 / 0.07 / 0.05。
  - 余量探针：0.5 m 局部裁云（far RMS 0.38、inside max 163）；1 m 与"平顶不裁剪"同一水平（flat RMS 0.10 / 0.06 / 0.16，当时 IGN 抖动）。
- 计时（GPU 空闲，`mesh-benchmark-20261225-102314-eed8e1b1`，1920×1080，SubmitRenderRequest + 1×1 ReadPixels，36 样本中位数）：Medium far / grazing / inside：AABB 2.32 / 2.21 / 2.28 ms；Mesh 1 m 2.67 / 2.80 / 2.90 ms；Mesh 2 m 2.51 / 2.42 / 2.66 ms；High far：AABB 3.53 vs Mesh 1 m 4.12 / 2 m 3.93 ms。**当前 500×500 大云上 Mesh 版比 AABB 慢**：3 个网格 Pass（1 m 间距约 1.08M 三角形）几何与顶点噪声采样成本大于顶部裁剪节省的采样；步进循环仍按原 Count 迭代（只跳过密度/光照求值）。净收益需更粗间距、减少 Pass 或减少顶点采样；阶段三小体积/大落差雾场再评估。
- 覆盖（`coverage.csv`，AABB ray-box 命中上界）：far 72.1%（Low 71.8%、High 72.1%），grazing 99.95%，inside 100%。
- 状态恢复：所有运行 `settingsRestored=true`、`activeRestored=true`、场景未脏；切换 volumeMode/间距/参数无 Mesh DestroyImmediate 报错。

## 限制与待办

- 顶点噪声采样在 3 个 Pass 的顶点阶段重复执行（1 m 间距约 300k 顶点/Pass），未做 Compute 预生成高度图。
- `shellTopMargin` 依赖网格插值误差，间距变化需同比放大；`SSCShellTopY` 用 LOD4 列噪声作上界，密度/octave 结构变更时需同步。
- 最远背面依赖 `BlendOp Max`（D3D12 验证；Metal/GLES 未测）。
- XR / 动态分辨率 / 正交相机未验证；Hash 抖动使网格与 AABB 的逐像素 dither 图案不同（形态一致）。

## 产物

- 代码：`Assets/Mine/Shaders/PostProcess/SSC/{MeshVolumeShell.cs,SSC.shader,SSCFeature.cs}`、`Validation~/MeshShellCheck.cs`、README、fixtures。
- 证据：`tmp/sessions/2026-12-25-ssc-mesh-phase1/` 下 `baseline-20261225-073247`（改前）、`mesh-visual-20261225-102301-3f50dbf6`（最终视觉）、`mesh-benchmark-20261225-102314-eed8e1b1`（GPU 空闲计时）。更早的 visual/benchmark/probe 目录为迭代中间态，仅作历史。



## 节点式重做（2026-12-25 晚）

- 回退第二版（双层云/候选纹理/上下双面/高度图），删除 CloudNoiseSet.cs 与旧 CloudHeightField.compute（进 `.mcp/trash/20261225-221028-3c3be6`）；恢复到 VolumeMode(AABB/Mesh)+meshSpacing+Hash+三档步数+单层顶面位移状态。
- 节点 1（高度图预制）：新增单层 `CloudHeightField.compute`（复现 `DensityLOD(...,4)` + 剖面反解底/顶写 RGBAHalf，512²，`heightFieldResolution`/`heightFieldCompute`/`showHeightMap` 设置）；`SSCShellVertexWS` 改采 `_SSCHeightMap.g`；Compute Pass 用原生 CommandBuffer 绑定，注意 compute uniform 名 `_HeightDomain`（别误绑材质 `_SSCHeightDomain`，写错曾导致高度全取 xz=0 列、云被大量裁切）。验证：visual `mesh-visual-20261225-142342-97341342` 与节点前数值一致（aabb->mesh RMS 1.60/1.22/2.70）；Debug `showHeightMap` 可预览高度图（R 底/G 顶/B 厚度）。待用户确认后进入节点 2（上下双面 Mesh）。

- 节点 2（上下双面 Mesh）：去掉 `showHeightMap` 调试开关（设置/uniform/Composite 分支/heightMapReady）；新增 `shellBottomMargin`（默认 1 m）；`SSCShellVertexWS` 对所有顶点采样一次高度图 .rg，同时位移顶面与底面（底面 = max(slabBottom, height.r − bottomMargin)），侧壁按 heightT 插值；BackMax/FrontDepth 非凸逻辑沿用。visual `mesh-visual-20261225-143253-17878fa6` 与节点 1/回退态数值一致（aabb->mesh RMS 1.60/1.22/2.70，无报错）。待用户确认后进入节点 3（双层体积云）。

- 节点 3（双层云，共用纹理）：Artistic 参数改名 `layer1*`（`FormerlySerializedAs` 旧名迁移），新增 `Layer 2` 同套参数（默认高层 height68/size600×10×600/scale1.4/speed1.8/rot35/thickness0.3/middle0.5/threshold0.28，`layer2Enabled`）；shader 两层独立密度/散射按密度加权合成，`SSCUnionSlab` 并集 AABB，Compute 高度图改 4 通道 (b1,t1,b2,t2)，空层 b==t 被顶点忽略并取并集；`SSCShellVertexWS` 并集顶/底双面形变；`MeshShellCheck` 更新 `layer1Speed/layer1Height/layer1Size`。visual `mesh-visual-20261225-145527-ec1071b7`：aabb->mesh RMS 3.03/2.25/1.90，无报错。旧 Validation~ 脚本中旧 Artistic 字段名已失效。待用户确认后进入节点 4（自定义纹理）。

- 修复 Layer2 必青、Layer1 必蓝：`_BaseColor2A/B` 等 Layer2 参数未写进 ShaderLab Properties block，Color 属性没走与 Layer1 相同的色彩空间转换（线性项目下 Layer1 被转线性、Layer2 传原始 sRGB，偏亮偏青）。已在 Properties 补齐 `_BaseColor2A/B`、`_Cloud2ParamA/B/Middle/Threshold/PhaseG/SecondaryScattering/AmbientIntensity/Enabled`；隔离同参数渲染 Layer1/Layer2 平均色一致（122.21,151.64,188.15 vs 122.21,151.62,188.13）。另注意两层同参数重叠时密度相加会使消光翻倍、颜色更亮更白；光照探针目前只算本层密度。

- 步进改为方案 A（分层顺序双循环）：`IntegrateCloud` 按每层 AABB 解析近点 `LayerEntryDistance` 决定前后顺序（近者先），每层 `IntegrateLayer` 各用完整 quality Count 步（总=quality×层数），步长按本层 AABB 区间；层间直接跳到下一层区间跳过空心段；Mesh 模式 `_SSCHeightClip=1` 时每步采样 `_SSCHeightMap` 本层底/顶裁剪样本；前层透射率 `Density` 传入后层，每层独立 4 段 LOD 与光照、前向累积；`Frag_ShellRayMarch` 不再用正面临界（`_SSCFrontDepth` 暂保留未用）。visual `mesh-visual-20261225-154642-1c939db5`：aabb->mesh RMS 5.96/1.02/1.01，无报错。

- 低密度小云团闪烁：方案 A 逐样本高度图裁剪余量 1 m；Layer2 随机化后（threshold 0.26/middle 0.38/thickness 0.42/scale 2.7，12 m 薄层）高度场阈值边更陡，512² 高度图双线性插值低估超过 1 m，边界采样被硬切随时序滚动闪动。修复：裁剪余量改为 max(slabSpan, shellMargins)（一层厚度），保留空列整列跳过，仅防止插值误裁。

- 闪烁真正原因（低密度小云团）：`DensityLOD`/`ColumnNoise` 用 `speed * _Time.y * scale` 计算滚动偏移，编辑模式下 `_Time.y` ≈ 47000 s（realtime，已用 compute 输出实测），float32 时间分辨率 0.004 s × 最细倍频世界速度（speed×layerSpeed×scale×mulcum）→ 相位每帧跳约半纹素，低密度小阈值云团表现为闪烁；调大裁剪余量无效。修复：移除逐样本高度图裁剪（也是插值硬切风险），改为 C# 用 `Time.realtimeSinceStartupAsDouble` 以 double 预计算每层 5 个采样层的滚动相位（`_Scroll1A/B/C`、`_Scroll2A/B/C` 6 个 float4）传给像素/Compute，shader 仅做 `pos/256 + phase`；mesh 高度图同步用同一相位。注意因子：倍频相位 = speed*t*scale*(∏mul[0..i])*layerSpeed_i/256（不能把前一层 layerSpeed 累乘）。aabb->mesh RMS 降到 0.93/0.83。

- 结论与收口：云层 AABB 与 Mesh 视觉差异小、Mesh 性能更重（Medium 双层 64 步：AABB 2.4–2.9 ms，Mesh 1m 3.4–4.2 ms / 2m 3.0–3.7 ms），SSC 移除 `VolumeMode` 与 Mesh 分支，固定全屏 AABB；保留 `MeshVolumeShell.cs`、`CloudHeightField.compute`、Feature 的 HeightFieldCache/ShellMeshCache/AddHeightField/AddShell*Pass 与 Shader Shell Pass/顶点位移代码及 HideInInspector 的 mesh 参数作雾层参考。另修复：SSCFeature 缺 `using System;` 导致 Math CS0103 编译错误；`_Scroll*` 补入 Properties 恢复滚动。
