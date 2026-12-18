# Interaction/Transparent 主动输入与透明法线接入 SSGI

## 恢复的非 SSGI 修改

- `InteractionCapture` 系列更名回 `Interaction`：目录、`InteractionFeature`、`InteractionFrameResources`、Validation 文件、Shader `LightMode`/Pass 名 `Interaction`、`IA_Renderer.asset` 显示名与 `m_EditorClassIdentifier`，`.meta` GUID 随移动保留；文档同步。
- `TransparentCameraPass` 发布事件改回 `BeforeRenderingTransparents - 1`，相机空间资源先于同事件消费 Pass，不依赖 Feature 顺序。
- `InteractionFeature` 的 Depth/Normal 句柄发布到 `InteractionFrameResources`；颜色捕获 `ConfigureInput(Depth)` 并用 `UniversalResourceData.cameraDepthTexture` 句柄 `UseTexture` 后在执行阶段绑定 `_CameraDepthTexture`。

## Transparent Normal Capture

- 新增 `captureNormal`（默认 true，PC_Renderer 资产 `captureNormal: 1`，Inspector 增加 Normal 分组）。
- 固定 `LightMode="TransparentNormal"`；`Transparent.Normal` 在 `BeforeRenderingTransparents - 1` 采集不透明队列，`Transparent.Normal.Surfaces` 在 `AfterRenderingTransparents` 采集透明队列。输出 `R16G16B16A16_SFloat` 世界空间法线（A=1），私有 D32 深度缓冲经 `RenderStateBlock` 强制 `ZWrite On` / `ZTest LEqual` 保留最近层，清屏 (0,0,0,0)。全局 `_TransparentOcclusionNormalTexture`、`_TransparentNormalReady`；`TransparentFrameResources.OcclusionNormal`（`NormalDepthBuffer` internal）。
- `Water.shader` 增加 `TransparentNormal` Pass：与 `TransparentDepth` 一致，使用未细分的原始平面网格与原始网格法线（不做 FFT / 交互位移或法线扰动）。

## 接入 SSGI

- `SSGITransparentDepth` 增加 `GetNormal`（目标尺寸/全屏校验）、`DeclareRead`/`Bind` 同时处理法线全局 `_SSGITransparentNormal`。
- `SSGITransparentTrace.hlsl` 新增 `SSGI_SelectReceiver`：透明深度/法线有效且比不透明深度更近时，接收面改用透明深度与法线。透明深度仍由 `SSGI_TraceTransparent` 做遮挡。
- 接收面接入：`SpecularGI` Trace / SpatialResolve / Upsample / Composite，`DiffuseGI` Gather / GuideWeight / SpatialResolve / Resolve 与共用 `SSGISpatialFilter` 邻居采样，统一 `SSGIComposite`。关键字 `SSGI_TRANSPARENT_DEPTH` 与 `SSGI_TRANSPARENT_NORMAL` 独立；Diffuse 多 Pass 均绑定并声明读依赖；HistoryKey 增加 `usesTransparentNormal`。

## 验证

Unity 6000.3.14f1 / Metal 隔离副本 `tmp/sessions/2026-12-15-interaction-normal/output/probe.txt`：
- 法线采集覆盖 130,505 像素，平均法线 (-0.024, 0.947, 0.075)。
- SSGI SharedVsOpaque（roughness 1）>1/255 116,365 像素，Debug 112,752；关闭 captureNormal 的深度-only 对照 12,197 像素；Diffuse 66,790 像素。
- 主工程 C# 编译通过；Water、DiffuseGI、SpecularGI、Composite Shader 强制 Reimport 无 error（仅既有 infinity 警告）。IA_Renderer 解析为 `Mine.Rendering.InteractionFeature`。
- 探针侧视水面的 Specular 反射缓冲仍有深色块（水波法线反射方向/环境回退与屏幕追踪的观感问题），未在本轮调整，待实景确认。

## Transparent 管线限制为透明对象与去 Layer Mask

- `TransparentFeature` 只采集透明队列对象：Depth/Normal 不再在透明绘制前采不透明队列，改由 `SurfaceDepthPass` / `SurfaceNormalPass` 在 `AfterRenderingTransparents` 各一次采集 `RenderQueueRange.transparent` + 固定 LightMode，移除不透明 `Transparent.Depth` 预采集；透明绘制期间 `_TransparentDepthReady` 为 0，Water 折射只使用 `_CameraDepthTexture` 回退，遮挡深度在透明绘制后发布给 SSGI。两个 surface pass 各自 `ConfigureInput(Depth)` 并负责就绪标记清零。
- 移除全部 Layer Mask：`TransparentFeature.viewLayerMask`、`ShadowSettings.layerMask`、`TransparentDepthMergeFeature.layerMask` 连同 Inspector、PC_Renderer/IA_Renderer 资产序列化字段一起删除；相机空间玻璃按 `TransparentHDRColor`、主光透射按 `TransparentShadowColor/Depth` 在透明队列内选择，Depth/Normal 同样按 Pass 选择。
- `TransparentLightPass` 包围盒改用 `Shader.FindPassTagValue(pass, "LightMode")` 扫描透明队列 Renderer（material.renderQueue 2501–5000 且含当前采集的 pass tag），不再按层统计。
- 验证：隔离 Metal 探针 `tmp/sessions/2026-12-15-interaction-normal/output/resources.txt` 六个资源（Depth/Normal/Color/View/ShadowColor/ShadowDepth）全部 valid；`probe.txt` 平面法线仍覆盖 130,505 像素且平均 (0,1,0)，SSGI SharedVsOpaque roughness1 85,328 像素 >1/255、depth-only 对照 16,698；Unity 编译通过。

## 其余管线 Feature 改为基于 Pass（CustomFeature 除外）

- `ScreenMaskRenderer.RecordObjects` 移除 `layerMask` 参数，opaque/transparent 列表均不再与层取交集；新增可选 `transparentOccluderTags`，MaskRBR 的天空遮挡透明轮廓继续使用标准 URP Forward/ForwardOnly/Unlit/GBuffer Pass，物体选择改用 `MaskRBR` LightMode Pass。
- `MaskRBRFeature` 删除 `layerMask` 字段/空层警告；`ObjectShaderTags = { "MaskRBR" }`，天空遮挡使用 `SkyOccluderShaderTags` 标准列表；`ColoredGlass.shader` 新增 `MaskRBR` Pass；PC_Renderer 资产删除 MaskRBR layerMask。
- `MaskBlurFeature` 删除 `layerMask` 字段与空层警告，只按 `MaskBlur` Pass 选择；PC_Renderer 资产删除 MaskBlur layerMask。
- `InteractionFeature` 删除 `depthLayerMask/colorLayerMask/normalLayerMask` 与层过滤：颜色只匹配 `Interaction`，深度匹配 `DepthOnly`，法线匹配 `DepthNormals`/`DepthNormalsOnly`，列表层掩码为 -1；IA_Renderer 资产删除三个 layer 字段。README（Interaction/Mask/MaskRBR/MaskBlur）同步。
- 验证：隔离 Metal 探针 `tmp/sessions/2026-12-15-interaction-normal/output/passbased.txt`：Interaction 颜色捕获 maxR=0.1100（无 layer 配置）；MaskRBR SkyAndObjects Mask 调试开启/关闭 ColoredGlass 的 `MaskRBR` Pass 差异 500 像素、sum 7691→7191。Unity 编译通过，ColoredGlass 强制重导入无 error。
- 未迁移：MaskRBR / MaskBlur / Interaction 的 `Validation~` 脚本仍引用旧 layer 字段，运行前需按 Pass 版本更新。

## Transparent Pass Event

- `ShadowSettings.passEvent` 属于 Shared Shadow Settings，控制同一次光空间 Pass 的 Shadow Color + Shadow Depth 两个资源；不是单资源事件，两者配对消费，无需拆分。
- 新增 `TransparentFeature.depthPassEvent` / `normalPassEvent`（默认 `AfterRenderingTransparents`），分别控制 `SurfaceDepthPass` / `SurfaceNormalPass` 的 `renderPassEvent`，低于 `AfterRenderingTransparents` 时钳制；Inspector 分别在 Depth / Normal 分组显示 `Pass Event`，PC_Renderer 序列化 500。HDR Color 快照与玻璃透射仍需在透明绘制前，固定 `BeforeRenderingTransparents - 1`。

## Shadow 面板合并

- `ShadowSettings` 内部新增 `captureColor` / `captureDepth`，移除 `TransparentFeature` 上的 `captureShadowColor` / `captureShadowDepth`；`addRenderPasses` 改用 `shadow.captureColor || shadow.captureDepth` 入队。
- Inspector 将原 Shadow Color、Shadow Depth 与 Shared Shadow Settings foldout 合并为单个 `Shadow` 面板：Capture Color、Capture Depth、resolution、padding、depthPadding、depthBias、passEvent 平铺展示，不再有 Shared Shadow Settings 子目录。PC_Renderer 资产字段迁入 `shadow:` 块。
