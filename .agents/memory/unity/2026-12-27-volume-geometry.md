# 体积渲染的公共函数与专用实现

用户偏好是将通用体积计算放入 VolumeProcessor。依赖某个效果的缓冲格式、采样策略或场景数据的实现保留在原处，在记忆中记录用途与位置。

## 公共库

`73eb44e` 在 [VolumeProcessor](../../../Assets/Mine/Special/HLSL/Validation~/VolumeProcessor.md) 中增加世界位置与透视射线重建、天空深度判定、区间交集、世界 AABB、封闭壳体 Max 混合编解码和有限指数高度雾积分。SSC 需要原始盒出口，Mist 步进使用可见区间。Mist 的天空容差与远面内缩均为 1e−6，SSC 的天空容差为 1e−5，重建保留设备深度。

## 效果专用实现索引

- [Mist.shader](../../../Assets/Mine/Scripts/FieldManager/Mist/Mist.shader) 的 `Frag_MistComposite` 做深度双边上采样。Mesh 取 3×3 空间高斯权重，AABB 取 2×2 双线性权重，均乘相对眼空间深度权重。雾缓冲 A 为透射率。调近景噪点或遮挡边缘时先看这里。
- [SSC.shader](../../../Assets/Mine/Shaders/PostProcess/SSC/SSC.shader) 的 `ReconstructCloud`、`CloudDepthWeight`、`SSCReadSkyMask`、`SSCSampleSkyBicubic` 处理云层双三次重建、天空掩码和深度不相容时的重采样。云缓冲 A 为覆盖率。`CloudRayBounds` 读取与 SSGI 共用的云层并集，双层排序留在 `IntegrateCloud`。
- [MistIntegration.hlsl](../../../Assets/Mine/Scripts/FieldManager/Mist/MistIntegration.hlsl) 的 `Mist_SampleLocalDensity` 负责地表、状态增量、雾顶起伏和贴地裁剪，`Mist_StepCount` 保留质量档的薄层预算策略。`Mist_IntegrateRay` 安排局部和全局雾的前、中、后段。`Mist_GlobalLayer` 只绑定全局层参数。
- [MistShellHeight.compute](../../../Assets/Mine/Scripts/FieldManager/Mist/MistShellHeight.compute) 与 `Vert_MistShell` 负责地表壳体的保守高度和顶点定位。地表捕获、场纹理与调试显示继续由 Mist 管理。

## 实测

Unity 6000.7.1f1、D3D12、编辑模式。固定纹理时间与机位，SSC 两层分别测试，Mist 覆盖 Mesh、AABB、全局和重叠。24 组 640×360 PNG 改前改后逐字节一致，记录见 `tmp/sessions/2026-12-27-volume-geometry/matches.csv`。公共 GPU 检查 39 项通过，SSC 两个 Pass 无消息，TierCheck 和 Mist 五个 Pass 的 MeshShellCheck 通过。保留场景自动步数、Softness 5，未保存场景。未验证其他图形后端。
