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
| Technical · Material Approximation | Roughness | 0.1 | 0 附近退化为确定性镜面射线；独立 Feature 当前资产为 0.1 |
| Artistic | Intensity | 1 | 0–10 的最终 Fresnel 合成强度；混合权重仍饱和到 1 |
| Temporal | Temporal Blend | 0.95 | 有效历史的最大权重 |

| 档位 | Trace 分辨率 | RAY/DDA 样本数 |
|---|---:|---:|
| Low | 1/8 | 32 |
| Medium | 1/4 | 64 |
| High | 1/2 | 96 |

Trace 宽高按各档除数向上取整；High 的 Diffuse 使用 1/3，Specular 和 AO 使用 1/2。

几何复用 `Special/HLSL/RayProcessor/RayStepFunction.hlsl` / `ScreenSpaceTraceFunction.hlsl`，经 SST 壳调用。Specular 的 DDA 路径采用专属的近密远疏远景步进（`SpecularGI_TraceDDADistant`）：按投影长度自适应曲线 $f(u)=a\cdot u+(1-a)\cdot u^2$ 保持近处约 1.5–2 像素步幅并平滑延展至远距，配合随眼深缩放的自适应厚度 $\tau_{\text{eff}}(z)=\tau_{\text{base}}(1+0.4z)$、8 次二分与残差区间容差、允许天空建立前向括号以及穿透前景背面后继续步进（单射线最多 3 次二分）。`RAY` 与实验性 `HiZ` 暂保留原公共库路径，后续分阶段扩展远景兼容。不同后端的采样位置不同，均可能漏掉薄前景；合同见 [统一说明](../SSGI.md#几何追踪后端)。

## 历史与调试

每台 Camera 有独立的颜色历史；统一 SSGI 中与 AO、DiffuseGI 共用每相机眼深历史。分辨率变化、帧间断、相机矩阵突变或深度不匹配时拒绝历史。空间阶段在 Trace 分辨率按粗糙度自适应半径进行 5×5 几何权重滤波（`roughness <= 0.02` 的确定性镜面射线跳过 stride-2 模糊以避免轮廓单像素 miss 产生周期白点，`roughness > 0.02` 在 `[0.02, 0.08]` 内平滑过渡到 `_SpatialRadius` 并使用距离自适应眼深 $\sigma=\max(0.5, 0.12 z)$），再以四点切平面距离引导上采样（`planeSigma = max(0.25, 0.03 z)` + 有效接收面回退，避免掠射地平线深度权重塌陷与黑天空渗色）到全分辨率供时间累积。

空间循环提炼到家族私有 `../SSGISpatialFilter.hlsl`，DiffuseGI 也使用这一重建核心；`SSGISpatial_Resolve` 签名与公式保持不变，Specular 在 wrapper 层控制粗糙度半径与距离自适应 `inverseDepthSigma`，四点上采样在 `SpecularGIFilter.hlsl` 中独立升级为切平面距离引导。共享核心不包含 BRDF、Cubemap 或时域拒绝策略。验证使用另存的 `Validation~/BaselineSpecularFilter.hlsl` 对照提炼前真实滤波，而非让旧基线引用当前 helper 来自证等价。

## 远景反射开发规划与测试场景

测试场景：`Assets/Mine/Shaders/PostProcess/SSGI/Test/SSGIDistantReflectionTest.unity`（覆盖 6m–22m 近景与悬空前景遮挡、110m 落地拱门、350m–900m 远景网格与地平线天空间隙）。

- [x] **阶段 1 — DDA 近密远疏与掠射角上采样修复（已完成）**：`SpecularGITrace.hlsl` 实现 DDA 近密远疏变步长、深度自适应厚度、跨天空前向括号与前景背面不早退；`SpecularGIFeature.cs` 放宽 `maxDistance` 至 `1–2000`；`SpecularGIFilter.hlsl` 修复掠射地平线上采样深度权重塌陷、有效表面回退与镜面粗糙度自适应滤波。
- [ ] **阶段 2 — HiZ 远景兼容优化（下一步）**：为 SpecularGI 的 HiZ 追踪接入深度自适应厚度、跨天空前向括号、前景背面穿透继续步进及预算保护，并在测试场景与既有 HiZ 回归中验证。
- [ ] **阶段 3 — 画面内天空盒与体积云反射（规划中）**：在屏幕网格追踪未命中后，对反射方向做无穷远消逝点投影（或可选低空云层高度平面求交），校验屏幕内纯净天空像素与边缘淡出后采样画面内天空/体积云颜色，屏幕外或被遮挡区域平滑回退默认环境图 `_GlossyEnvironmentCubeMap`。

几何/质量、Roughness、默认环境纹理引用、`updateCount` 或 HDR 解码参数变化只失效 Specular 旧颜色资格，不清空/重新分配历史；最终强度与非零 Temporal Blend 不失效。统一 Trace 模式切换同时影响 Diffuse 与 Specular，各自拒绝旧历史。`updateCount` 只反映 Unity 暴露的更新计数，不能保证检测每一种原地 GPU 内容更新。逐帧签名与独立/统一调用路径相同。原 RAY 三档回归最大 RGB 差异为 0；当前增量与历史逐格的验证区别见 [统一说明](../SSGI.md)。

Debug 提供 Screen Source、Sky Source、Trace、Spatial 和 Temporal。Screen/Sky Source 显示两路权重。旧序列化枚举数值保持稳定，已移除的 Planar Source 数值 2 留空。

## 已知限制

- 使用 Feature 的全局 Roughness，尚无逐像素材质粗糙度输入。
- HiZ 为实验模式，可能改变屏幕反射命中；不支持的深度布局会回退 DDA，动态画质仍需人工观察。
- 使用 Unity 默认环境反射图，暂未读取局部 Reflection Probe Atlas；动态天空与默认图的更新时机由 Unity 管理，不保证逐帧一致。
- 历史 RT 为普通二维纹理，尚未验证 XR 与动态分辨率。
