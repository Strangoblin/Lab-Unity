# AO — 屏幕空间环境光遮蔽（SSAO / HBAO）

独立入口为 `AOFeature.cs`，Shader 为 `PostProcess/AO`；统一运行由 [SSGIFeature](../SSGI.md) 调度，合成语义见统一运行说明。几何工具复用家族共享的 `ScreenSpaceTrace.hlsl`。

## 使用

1. 在实际相机使用的 Universal Renderer Data 上添加 **AO Feature**。
2. 将本目录 `AO.shader` 拖入 `settings.shader`，将共享 `SSGITemporal.shader` 拖入 `settings.temporalShader`；后者未指定时保留空间滤波结果。
3. 从 Medium 档、`Mode = HBAO`、`Radius = 1`、`Falloff = 0`、`Intensity = 1` 开始，在接触面（墙角、地面与道具）观察遮蔽。
4. Debug 依次检查 AO / Depth / Normal；Off 显示遮蔽乘到场景色上的结果。
5. `Intensity = 0` 且 `Debug = Off` 时完全跳过本效果。Debug 可独立查看未乘强度的遮蔽。

Feature 在 `AfterRenderingSkybox` 执行，要求 RenderGraph 开启。输入为深度、法线与当前场景色；使用 `ConfigureInput` 请求并在各 Pass 声明读依赖。普通 Game/SceneView 基础相机参与，Overlay、Preview 和 Reflection 相机跳过。

> **事件选择（与 DiffuseGI 同源）**：遮挡只需要"不透明 + 天空盒"的深度与法线，且合成必须落在 URP 拷贝 `_CameraOpaqueTexture`（`AfterRenderingSkybox` 处的颜色拷贝）**之前**。URP 17 RenderGraph 中同事件下自定义 Feature 先于内置 Pass 执行（`UniversalRendererRenderGraph.cs:1275/1283/1287/1303`），因此该事件同时满足两条约束；晚于颜色拷贝时透明物体折射到的拷贝不含 AO。

## 管线与资源

```text
本帧深度 + 法线
  → Trace（低分辨率，SSAO 半球核 / HBAO 水平线积分，输出可见度 r）
  → BlurHorizontal → BlurVertical（深度/法线双边权重）
  → Resolve（全分辨率，深度/法线引导四点升采样）
  → SSGITemporalFilter（可选，运动重投影与历史拒绝）
  → Composite（将全分辨率可见度乘到场景色）
```

| 文件 | 职责 |
|---|---|
| `AOFeature.cs` | 档位、资源依赖、空间与时域编排、相机筛选 |
| `AO.shader` | uniforms、五个 Pass、全屏入口 |
| `AOFunction.hlsl` | 遮蔽估计、双边滤波、保边升采样与合成 |
| `ScreenSpaceTrace.hlsl` | 复用：深度采样、眼深/世界重建与投影（几何层，无 BRDF 权重） |

AO RT 使用线性 `R8_UNorm`（单通道可见度），非 MSAA，无 mip。低分辨率档位在宽高上各除 1/2、1/4 或 1/8。临时纹理由 RenderGraph 管理；合成读原场景色和全分辨率可见度、写独立目标，最后更新 `resources.cameraColor`。滤波后 `_AOTexture` 供 Resolve 使用；独立合成显式读取 Resolve 或时域纹理。材质在 Create/Dispose 中释放，参数保存到 PassData 并在执行阶段绑定。

## 算法

### 可见度约定

Trace 输出**可见度** `V ∈ [0,1]`：1 = 完全无遮挡，0 = 完全遮蔽。天空与无效引导（无法线、法线退化）返回 1。滤波与合成都按可见度处理，合成时才乘 `Intensity`：

```text
occlusionApplied = saturate((1 - V) × Intensity)
Final.rgb        = Scene.rgb × (1 - occlusionApplied)
```

`Intensity = 1` 为全量遮蔽，`> 1` 为夸张（超过 1 后受 saturate 限制），`0` 为关闭。

### SSAO（半球核）

视图无关的世界空间实现，天然支持正交投影：

```text
P = WorldPosition(uv)
for i in N:  S = P + cosineHemisphere(xi_i, N) × radius
             S 投影回屏幕 → 比较 S 的眼深与该像素几何眼深
             命中条件：sampleEyeDepth - occluderEyeDepth > bias
                       且 centerEyeDepth - occluderEyeDepth < radius（距离门限）
             计入 atten_i（见"距离衰减"）
V = 1 - Σ atten_i / N
```

`bias` 防止共面自遮蔽；距离门限丢弃半径外的遮挡物。半球方向用与 DiffuseGI 相同的 cosine 采样与像素旋转；公共时域阶段可用且产生信号时按帧推进，即使时缓权重为零；未指定公共时域 Shader 时保持静态。

### HBAO（水平线积分）

沿旋转后的屏幕方向做切线平面上的仰角追踪：

```text
每个方向 θ：axis = (cosθ, sinθ) 的视空间水平向量
            up   = normalize(N - axis × dot(N, axis))   —— 切线平面在该竖直面内的"上"
            sineBias = sin(angleBias)
每个步进：S 采样深度 → 视空间位置，δ = S - P
          horizon = dot(δ, up) / |δ|                    —— 相对切线平面的仰角正弦
          tangentDist = |δ - up × dot(δ, up)|           —— 切线平面内距离，用于衰减
          occluded = max(occluded, saturate(horizon - sineBias)
                                 × saturate(1 - tangentDist / radius)
                                 × atten)               —— atten 见"距离衰减"
V = 1 - Σ occluded / 方向数
```

### 距离衰减（`falloff`）

两条分支共用同一个因子，对单次遮挡贡献加权：

```text
d     = 遮挡点到着色点的距离
atten = 1 / (1 + d² × falloff)
```

`falloff > 0` 时远处遮挡物的贡献迅速下降，接触阴影收紧到贴近的几何；`falloff = 0` 时 `atten ≡ 1.0`（`d² × 0 = 0`、`rcp(1) = 1`），逐位回到无衰减行为。默认 0。

**采样距离不是这里的距离**：SSAO 的半球核方向是单位向量，每个样本点都落在世界距离恰为 `radius` 处，逐样本距离恒定、没有区分度。有意义的是**着色点到实际遮挡几何**的距离——HBAO 分支早已在用同一量（`|δ|` 即 `lengthVS`），SSAO 分支改为重投影后取 `distance(P, WorldPosition(sampleUV, rawDepth))`。两分支分别用世界空间与视空间量距离，二者差一个刚体变换，数值等价。

**与 Bavoil 2008 的差异（有意简化，勿当作等价实现）**：

- 仰角相对**切线平面**测量（`up` 取自 `N`），不是原文的"视线向量 → 水平线"完整切线框架；等价效果是平面对相机时遮蔽为 0，掠射面允许累积。
- `angleBias` 以弧度正弦形式进入，补偿低模几何的过度自遮蔽；原文还包含按方向的地平线权重与 30° 固定偏移。
- **不做 16 层 de-interleaved 纹理**：方向与步进都在同一像素内完成，缓存局部性低于原文；`High` 档 8 方向 × 12 步是当前上限。
- 步长按眼深折算到 AO 工作纹理像素（`0.5 × aoHeight × P[1][1] / eyeDepth`），并夹在 `[1, 64]` 像素内；正交投影用 `P[1][1]` 的线性解释。使用工作纹理高度可保证切换 1/2、1/4、1/8 分辨率时，世界空间 `radius` 的 UV 覆盖语义保持一致。视空间坐标重建使用单次右手系 `UNITY_MATRIX_I_P` 求解（避免先转世界再转视空间的双矩阵乘法），且 `AO_Trace` 起点对齐深度像素中心。

### 双边模糊与上采样

滤波是 5 点双边核，权重 = 高斯空间权 × 眼深指数权 × 法线幂权。合成阶段以目标像素的全分辨率深度和法线为引导，对低分辨率 AO 邻域执行固定四点 Resolve；双线性权重与几何相容权重共同归一化。没有相容样本时返回可见度 1，避免把无效遮蔽扩散到轮廓另一侧。

## 参数

统一 SSGI 面板中，AO Settings 只包含 Technical；Performance、Intensity、Temporal 位于统一顶层，Falloff 固定为 0。下表的 Falloff 仅在独立 AO Feature 的 Controls 中开放。

| 分组 | 参数 | 默认值 | 含义 |
|---|---|---|---|
| Technical | mode | HBAO | SSAO（半球核）或 HBAO（水平线积分） |
| Technical | radius | 1 | 世界空间采样半径，决定遮蔽的作用范围 |
| Technical | bias | 0.02 | SSAO 眼深偏移，抑制共面自遮蔽（HBAO 不使用） |
| Technical | angleBias | 10 | HBAO 切线角偏移（度），抑制低模表面的过度自遮蔽（SSAO 不使用） |
| Technical | depthSigma | 0.15 | 滤波几何深度阈值，单位同线性视深度 |
| Performance | performance | Medium | 见档位表 |
| Artistic | intensity | 1 | 遮蔽强度 0–10；0 且 Debug=Off 时整体跳过，遮蔽结果饱和到 1 |
| Artistic | falloff | 0 | 距离衰减系数；0 = 关闭（因子逐位为 1），越大接触阴影越紧 |
| Debug | debug | Off | Off / AO / Depth / Normal |

| 性能档 | 宽高除数 | SSAO 样本数 = HBAO 方向数 | 步进/方向 |
|---|---|---|---|
| Low | 8 | 4 | 6 |
| Medium | 4 | 6 | 8 |
| High | 2 | 8 | 12 |

## 已知限制与开放项

- **合成是场景色整体相乘**：Forward 后处理拿不到逐像素"环境光 / 间接光"分量，因此 AO 也会压暗直接光照。这是 URP 自带 SSAO 的 `AfterOpaque` 路径同样的近似（`ShaderLibrary/SSAO.hlsl` + `SSAO_*_AfterOpaque` 变体）。真正"只乘到间接光"需要逐像素材质光照数据或 Deferred。
- **低分辨率信息上限**：固定四点几何引导 Resolve 可抑制轮廓渗漏，但无法恢复 Trace 阶段未采集的薄小几何与高频细节。
- HBAO 的 de-interleaved 分组、按方向权重、30° 固定偏移未实现（见算法节的差异列表）。
- 已接入公共时域重投影与逐帧采样旋转，但尚无方差钳制；遮挡边界与快速运动需要进一步画质验收。
- 屏幕外与遮挡背面无信息：大半径会因深度缓冲缺失而产生边缘变亮/变暗。
- 半透明物体不参与遮挡判定（深度只含不透明 + 天空盒），透明面之后的场景不产生 AO。
- AO 与 DiffuseGI 在统一 `SSGIFeature` 合成中联动；独立 Feature 仅供对照，不能与统一 Feature 同时启用。

## 已知陷阱

- **跨帧回读 `_AOTexture` 一定读到全 0**：`SetGlobalTextureAfterPass` 发布的是 RenderGraph 托管纹理，帧结束即归还池；下一帧 `Shader.GetGlobalTexture("_AOTexture")` 返回的是内置 `UnityBlack`（4×4、`R8G8B8A8_SRGB`），`_GITexture` 同理。2026-09-21 据此一度误判为「AO 输出全 0、分辨率只有 4×4」。要判定效果只能用同帧可读的调试视图（Debug=Depth / Normal）或离屏相机对照采集（见 §验收）。
- **Debug=AO 的灰度会被后处理改写**：它写在同一颜色目标上，随后经过 `Assets/Settings/DefaultVolumeProfile.asset` 的色彩分级（ColorAdjustments / SplitToning / ShadowsMidtonesHighlights / Tonemapping 等）。同一画面在后处理开启时灰度上限只有 209/255，关闭后才出现 255。**取原始可见度必须关掉探针相机的 `renderPostProcessing`**，并在结论里标注后处理状态。
- **`Intensity = 0` 是"整体跳过"的哨兵值**（`AddRenderPasses` 的短路条件），把它抬到 `0.0001` 会顺带改变相机管线路径（`ConfigureInput` 请求法线 → DepthNormals prepass；自写 `activeColorTexture` → 中间色 RT）。做减法对照时必须先确认两侧管线路径一致，否则测到的是路径差异而不是 AO 差异。这条教训来自 DiffuseGI 的一次错误归因，见 [DiffuseGI.md §事件排序](../DiffuseGI/DiffuseGI.md)。AO 的开/关对照因此固定用 `intensity 0.0001`（最小非零）而不是 0。
- Debug=Depth / Normal 直出，不参与合成；它们与 AO 共用同一次 Trace 后的资源，不建第二套管线。
- 天空像素在 AO / Depth 视图下会被显示为白（可见度 1）与远平面深度，属预期。

## 验收

> 下表读数采集于公共时域接入、`falloff`、HBAO 工作分辨率半径修正和几何引导 Resolve 实现**之前**。`falloff = 0` 仍保持原遮挡权重，但 HBAO 搜索覆盖与合成升采样已经改变，因此下表的编译、持久化和确定性结论仍可参考，HBAO/合成的数值读数需要重新采集。

读数来自 **2026-09-21 的 Play Mode 离屏相机对照采集**：把主相机（642×522）复制到一张 `ARGB32` RT、关闭该相机的后处理，逐配置渲染后回读，`Debug=AO` 直出可见度。原始 [verify3.cs 历史脚本](../../../../../../.agents/agents/unity-developer/memory/evidence/2026-09-21-diffusegi-ao-cleanup/historical-source/verify3.cs) 已从当时回退包恢复，仅供追溯旧读数；它没有适配后续 AO 改动，当前实现需重新采集。

| 项 | 方法 | 结果 |
|---|---|---|
| 编译 | `unityctl asset refresh` + `logs -l error`；`ShaderUtil.GetShaderMessages` | 通过，Shader 0 条消息 |
| 持久化 | 运行时读 `PC_Renderer.asset` 的 Feature 列表与反射读 Pass 事件 | 8 个 Feature，`AOFeature` 已注册、`m_Active=1`、事件 `AfterRenderingSkybox` |
| 可见度范围 | Debug=AO 原始读数（Medium 档） | HBAO 均值 0.983 / 最小 0.69 / 最大 1.00；SSAO 均值 0.984 / 最小 0.61 / 最大 1.00 |
| 天空不被遮蔽 | 图像顶部 5% 行（天空） | 100% 像素可见度 = 1.00（均值 0.9999） |
| 遮蔽分布 | 可见度 < 0.9 的像素占比 | HBAO 6.5% / SSAO 6.6%；无像素低于 0.5（未见"整屏变黑"） |
| 合成方向 | `intensity 0.0001 → 1`（两侧管线路径一致）的逐像素差 | 只变暗不变亮（正差值 0 px）：HBAO 21.6% 像素变暗、平均 −1.77/255；SSAO 5.8%、平均 −5.21/255 |
| 合成公式 | 逐像素校验 `lin(composite) / lin(base) == V` | 中位误差 0.0000（多数像素位精确相等）；残差为 `ARGB32` 回读的 8 bit 量化放大，集中在暗部，非公式偏差 |
| 确定性（旧版本） | `timeScale = 1` 与 `timeScale = 0` 两次采集 | 历史采集在时域接入前，六张图读数逐字节一致 |
| 档位接线 | 静态核对 `GetTier` → `PassData` → `SetInt`（**未做运行期 uniform 回读**） | 与档位表一致 |

**未测**（本轮按收尾策略留作开放项）：SSAO 与 HBAO 的目视质量对比、大半径下的屏幕边缘行为、运动稳定性、正交投影下的 `radius` 手感、档位的运行期 uniform 回读、`falloff > 0` 的观感与量级。逐像素读数与采集脚本见当日 memory（`.agents/agents/unity-developer/memory/2026-09-21-ssgi-phase4-ao.md`）。

## 与统一管线的对应

早期设计骨架 Phase 4 要求"SSAO 原型 → HBAO 方向切片 → 统一输出可见度 → 更新 Composite"。本文对应：SSAO / HBAO 两条分支在 `AOFunction.hlsl` 内完成并统一输出可见度。统一 Composite 已由 [SSGI.md](../SSGI.md) §合成语义落地：AO 系数固定乘到场景色与新增 DiffuseGI 上，且只乘一次；独立 AO Feature 的合成仍落在本 Feature 内（AO 自乘场景色），**不能**再把同一 AO 系数乘回本 Feature 已处理过的场景色。
