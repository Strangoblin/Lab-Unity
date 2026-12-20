# SpecularGI — 屏幕空间镜面反射与环境回退

**路径:** `Assets/Mine/Shaders/PostProcess/SSGI/SpecularGI/`  
**类型:** FullScreenPass  
**目标管线:** Unity 6 / URP 17 / RenderGraph

统一运行由 [SSGIFeature](../SSGI.md) 在 `AfterRenderingSkybox` 调度；独立 Feature 同样通过共享的 `SSGITemporalFilter` 完成时域重投影，需绑定 `SSGITemporal.shader`。

## 功能概述

镜面或 GGX 射线先尝试 SSR 几何命中，再按屏幕命中的置信度与 Unity 默认环境反射混合。URP 每相机绑定 `ReflectionProbe.defaultTexture` 和 HDR 解码参数到 `_GlossyEnvironmentCubeMap` / `_GlossyEnvironmentCubeMap_HDR`，使用 URP 的 `DecodeHDREnvironment` 与粗糙度 mip 映射。无需给 SSGI 单独配置或生成 Cubemap。原 SSPR/SSPM 假平面候选已移除，效果不使用 `SampleSH`。

```text
镜面或 GGX 方向
  → SSR 深度采样穿越
  → Unity 默认环境反射图补足未命中与低置信度区域
  → Spatial Resolve
  → SSGITemporalFilter
  → Fresnel Composite
```

```text
screenWeight = screenConfidence
skyWeight    = 1 - screenConfidence
radiance     = screenRadiance × screenWeight + skyRadiance × skyWeight
```

Trace 的 Alpha 保存 `screenConfidence`，供 Screen/Sky Source 调试；时域阶段正常混合 Alpha，但合成只使用 RGB。未命中、边缘淡出或背面命中都会增加环境权重。默认环境反射图由 Unity 管理，跟随场景 Lighting 的环境反射源；它是缓存，Skybox Material 动态变化后不保证立即更新。自定义 Cubemap / Sky Max Mip 字段已移除，旧序列化值不会被使用。

## 参数

统一 SSGI 面板中，Shader、追踪几何和 Roughness 属于 SpecularGI Settings；Performance、Intensity、Temporal 位于统一顶层。Roughness 是尚无逐像素材质输入时的全局近似，不在独立 Controls 中重复配置。

| 分组 | 参数 | 默认值 | 说明 |
|---|---|---:|---|
| Resources | Shader | None | `PostProcess/SpecularGI` |
| Resources | Temporal Shader | None | 共享 `PostProcess/SSGITemporal`，独立 Feature 需绑定 |
| Trace | Mode | DDA | DDA / Ray / 实验性 HiZ；统一入口由两路共享 |
| Trace | Depth Pyramid Shader | None | HiZ 需要绑定共享的 `ScreenSpaceDepthPyramid.compute` |
| Technical | Max Distance | 50 | SSR 世界空间最大距离（Inspector 范围 1–2000，远景测试建议 500–1500） |
| Technical | Thickness | 0.05 | 深度命中厚度 |
| Technical | Normal Bias | 0.03 | 射线起点法线偏移 |
| Performance | Performance | Medium | Trace 分辨率与步数档位 |
| Technical · Material Approximation | Roughness | 0.1 | 全局粗糙度回退值（`Use Material Smoothness` 关闭时生效）；0 附近退化为确定性镜面射线 |
| Technical · Material Approximation | Use Material Smoothness | false | 开启后在 `DepthNormalOnlyPass` 前后开启全局 `_WRITE_SMOOTHNESS`，从 `_CameraNormalsTexture.a` 读取逐像素材质光滑度（与 `-1` 薄壳标记兼容）；粗糙度 `> 0.85` 跳过屏幕追踪，并在空间滤波与 4-tap 上采样启用粗糙度双边权重防跨材质渗色 |
| Technical · Environment | Screen Sky Reflection | true | 倒数第二兜底：画面内天空盒无穷远投影采样，被遮挡或出界时平滑回退默认环境图 |
| Technical · Environment | Screen Cloud Reflection | true | 联动 `SSCFeature`：无论距离均对穿过云盒的反射射线采样 `_SSCCloudTexture` 并按前后关系预乘合成 |
| Artistic | Intensity | 1 | 0–10 的最终 Fresnel 合成强度；混合权重仍饱和到 1 |
| Temporal | Temporal Blend | 0.95 | 有效历史的最大权重 |

| 档位 | Trace 分辨率 | RAY/DDA 样本数 |
|---|---:|---:|
| Low | 1/8 | 32 |
| Medium | 1/4 | 64 |
| High | 1/2 | 96 |

Trace 宽高按各档除数向上取整；High 的 Diffuse 使用 1/3，Specular 和 AO 使用 1/2。

几何复用 `Special/HLSL/RayProcessor/RayStepFunction.hlsl` / `ScreenSpaceTraceFunction.hlsl`，经 SST 壳调用。Specular 的 DDA 路径采用专属的近密远疏远景步进（`SpecularGI_TraceDDADistant`）：按投影长度自适应曲线 $f(u)=a\cdot u+(1-a)\cdot u^2$ 保持近处约 1.5–2 像素步幅并平滑延展至远距，配合随眼深缩放的自适应厚度 $\tau_{\text{eff}}(z)=\tau_{\text{base}}(1+0.4z)$、8 次二分与残差区间容差、允许天空建立前向括号以及穿透前景背面后继续步进（单射线最多 3 次二分）。`HiZ` 路径调用 `SST_TraceHiZExPrepared` → `ScreenTrace_TraceHiZEx`，使用 Cell-Boundary 保守单元格求交、深度平面前推、同款深度自适应厚度（`0.4` 系数）、跨天空前向括号、前景背面穿透继续步进与宽遮挡预算保护；`RAY` 保留原公共库基线路径。不同后端的采样位置不同；合同见 [统一说明](../SSGI.md#几何追踪后端)。

## 历史与调试

每台 Camera 有独立的颜色历史（统一与独立路径均优先使用 `B10G11R11_UFloatPack32` 以减半持久显存）；统一 SSGI 中与 AO、DiffuseGI 共用每相机眼深历史。分辨率变化、帧间断、相机矩阵突变或深度不匹配时拒绝历史。追踪与重建已拆分为独立 `AddRasterRenderPass`（`SpecularGI.Trace` → 可选 `SpecularGI.Spatial` → `SpecularGI.Upsample`），并采用 `_SSGIEnvFlags` 分支取代原天/云关键字（Pass 0 变体数 `48 → 12`）、新增保色 32.0 HDR 限幅与背向视锥衰减 `viewConeFade`。`roughness <= 0.02` 时完全跳过 `SpecularGI.Spatial` Pass 与 `SpecularGI.Filtered` 临时 RT；`roughness > 0.02` 时在 Trace 分辨率按粗糙度自适应半径执行 5×5 几何权重滤波（`[0.02, 0.08]` 平滑过渡到 `_SpatialRadius`、距离自适应眼深 $\sigma=\max(0.5, 0.12 z)$），再经四点切平面距离引导上采样（`planeSigma = max(0.25, 0.03 z)` + 有效接收面回退）输出至全分辨率。

空间循环提炼到家族私有 `../SSGISpatialFilter.hlsl`，DiffuseGI 也使用这一重建核心；`SSGISpatial_Resolve` 签名与公式保持不变，Specular 在 wrapper 层控制粗糙度半径与距离自适应 `inverseDepthSigma`，四点上采样在 `SpecularGIFilter.hlsl` 中独立升级为切平面距离引导。共享核心不包含 BRDF、Cubemap 或时域拒绝策略。验证使用另存的 `Validation~/BaselineSpecularFilter.hlsl` 对照提炼前真实滤波，而非让旧基线引用当前 helper 来自证等价。

## 远景反射开发规划与测试场景

测试场景：`Assets/Mine/Shaders/PostProcess/SSGI/Test/SSGIDistantReflectionTest.unity`（覆盖 6m–22m 近景与悬空前景遮挡、110m 落地拱门、350m–900m 远景网格与地平线天空间隙）。

- [x] **阶段 1 — DDA 近密远疏与掠射角上采样修复（已完成）**：`SpecularGITrace.hlsl` 实现 DDA 近密远疏变步长、深度自适应厚度、跨天空前向括号与前景背面不早退；`SpecularGIFeature.cs` 放宽 `maxDistance` 至 `1–2000`；`SpecularGIFilter.hlsl` 修复掠射地平线上采样深度权重塌陷、有效表面回退与镜面粗糙度自适应滤波。
- [x] **阶段 2 — HiZ 远景兼容与全链路优化（已完成）**：`ScreenSpaceTraceFunction.hlsl` 升级为保守 Cell-Boundary 精确求交与深度平面前推 Hi-Z（`ScreenTrace_TraceHiZEx`），直接读取金字塔 mip 0 省去重复解码与二分；`SpecularGITrace.hlsl` 接入深度自适应厚度（`0.4` 系数）、跨天空前向括号、前景背面穿透继续步进与宽遮挡预算保护，并复用同帧 `ScreenTraceContext`；`ScreenSpaceDepthPyramid` 升级为 LDS 多级合并降采样与 UAV-to-UAV 归约（全分辨率合并为 2 个 RenderGraph Compute Pass，保障 D3D12 逐级 UAV 同步）；`ScreenSpaceTrace.hlsl` 与 `SpecularGI.shader` 新增 `SST_SnapToDepthPixelCenter` 与 `SST_OffsetTraceOrigin`，根除低分辨率深度亚像素错位及仰视掠射下地平线横向缺失带。
- [x] **阶段 3 — 画面内天空盒与 SSC 体积云反射（已完成）**：`SpecularGIFeature.Settings` 提供 `Screen Sky Reflection` 与 `Screen Cloud Reflection` 两个独立开关（仅作用于 SpecularGI，不改 DiffuseGI）。`SSCFeature` 发布只读云层几何/尺寸与已合成标志 `CloudComposited`，避免重复叠加；体积云（`_SSGIEnvFlags.y`）对所有穿过云盒的反射射线无论距离均做有限高度 AABB 视差投影与深度遮挡校验，预乘叠加于天空及云后远景网格之前；画面内天空盒（`_SSGIEnvFlags.x`）作为倒数第二兜底，通过无穷远投影 + 2×2 纯净天空深度校验防止前景轮廓渗色，高粗糙度与屏幕边缘平滑回退倒数第一兜底 `_GlossyEnvironmentCubeMap`。
- [x] **阶段 4 — 管线减负、设备深度 Hi-Z 与逐像素 Smoothness（已完成）**：拆分 `AddRasterRenderPass`、消除 `UseAllGlobalTextures`、`roughness <= 0.02` 零开销跳过空间滤波 RT、变体 `48 → 12`、`B10G11R11` 历史格式、保色 HDR 限幅与视锥衰减；Hi-Z 升级为有符号设备深度线性遍历（循环内 0 深度除法，1080p Full Med Hi-Z 降至 `1.604 ms`，快于 DDA 17.7%）；新增可选 `Use Material Smoothness`（借 URP 17.7 `_WRITE_SMOOTHNESS` 读取逐像素材质光滑度，含 `r > 0.85` 哑光早退与 `exp2(-|Δr|·16)` 粗糙度双边滤波，经光滑/粗糙棋盘格实拍验收无跨格渗色）。已完成 Unity 6.7 SSR 风格“确定性单射线 + 高斯 Mip 模糊”原型 A/B 评估，决定保留现有 GGX VNDF + 空间/时域体系。

几何/质量、Roughness、默认环境纹理引用、`updateCount` 或 HDR 解码参数变化只失效 Specular 旧颜色资格，不清空/重新分配历史；最终强度与非零 Temporal Blend 不失效。统一 Trace 模式切换同时影响 Diffuse 与 Specular，各自拒绝旧历史。`updateCount` 只反映 Unity 暴露的更新计数，不能保证检测每一种原地 GPU 内容更新。逐帧签名与独立/统一调用路径相同。原 RAY 三档回归最大 RGB 差异为 0；当前增量与历史逐格的验证区别见 [统一说明](../SSGI.md)。

Debug 提供 Screen Source、Sky Source、Trace、Spatial 和 Temporal。Screen/Sky Source 显示两路权重。旧序列化枚举数值保持稳定，已移除的 Planar Source 数值 2 留空。

## 已知限制

- 使用 Feature 的全局 Roughness，尚无逐像素材质粗糙度输入。
- HiZ 为实验模式，可能改变屏幕反射命中；不支持的深度布局会回退 DDA，动态画质仍需人工观察。
- 使用 Unity 默认环境反射图，暂未读取局部 Reflection Probe Atlas；动态天空与默认图的更新时机由 Unity 管理，不保证逐帧一致。
- 历史 RT 为普通二维纹理，尚未验证 XR 与动态分辨率。
