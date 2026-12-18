# Interaction — 互动管线（正交交互相机捕获）

`InteractionFeature` 拥有 `InteractionCamera` 的 `targetTexture`：按固定 LightMode Pass 绘制互动几何的
`Interaction` Pass，把穿透深度写进颜色 RT（`_InteractionOriginTex`）。深度 / 法线通道可选，
用于需要参照面的处理器。

本模块是从 `Custom/` 拆出的专用管线；`Custom/` 保持通用能力，不再承载互动语义。

## 组成

| 文件 | 作用 |
|---|---|
| `InteractionFeature.cs` | `Mine.Rendering.InteractionFeature`：Depth / Normal / Color 三个捕获 Pass |
| `InteractionFrameResources.cs` | `Mine.Rendering.InteractionFrameResources`：同相机 Depth / Normals 的 RenderGraph 句柄 |
| `Validation~/InteractionSmokeTest.cs` | 64×64 RFloat 冒烟测试：Feature 必须拥有相机目标，关闭时目标保持空 |
| `Validation~/MigrateInteractionRenderer.cs` | 一次性迁移脚本：旧 `CustomRendererData` → `UniversalRendererData` + 本 Feature |

## 挂载与配置

挂在 `Assets/Settings/IA_Renderer.asset`（`PC_RPAsset` 的 Renderer List index 1），
显示名 `Interaction`。该 `UniversalRendererData` 的 `opaqueLayerMask` / `transparentLayerMask` /
`prepassLayerMask` 全部为 0，URP 自身不画任何 opaque / transparent / prepass。

| 设置 | 当前值 | 说明 |
|---|---|---|
| `copyDepth` | 0 | 开启时发布 `_InteractionDepthTexture`（采集 `DepthOnly` Pass）；Demo 关闭，参照面用 `_CameraDepthTexture` |
| `copyColor` | 1 | 采集 `Interaction` Pass 输出到相机目标 |
| `copyNormal` | 0 | 可选法线捕获（采集 `DepthNormals` / `DepthNormalsOnly`），发布 `_CameraNormalTexture` |
| `transparentMode` | 0 | 不透明队列；Color 在 `AfterRenderingTransparents`，Depth / Normal 在 `BeforeRenderingPrePasses` |

## 主动 Pass 输入

Depth / Normal 捕获除发布 `_InteractionDepthTexture` / `_CameraNormalTexture` 全局外，
还把同帧 `TextureHandle` 写入 `InteractionFrameResources`（`Depth` / `Normals`）。
后续 RenderGraph 消费 Pass 可在 `RecordRenderGraph` 中取句柄并调用 `builder.UseTexture(handle, AccessFlags.Read)`
声明输入；句柄无效（通道关闭）时消费方自行回退。生产者仍保留 `AllowPassCulling(false)` 以服务图外读者。

颜色捕获把 `_CameraDepthTexture` 当作显式 Pass 输入：构造时 `ConfigureInput(Depth)` 让 URP 自行生成深度，
录制时对 `UniversalResourceData.cameraDepthTexture` 取句柄 `UseTexture`，再在执行阶段绑定同名全局。
它不依赖其他 Feature 先注册 `_CameraDepthTexture` 全局。

## 与 TransparentDepth 的顺序依赖

`CustomFeature` 时代的顺序契约继续成立：`IA_Renderer` 同时挂 `TransparentDepthMergeFeature`，
它先把水面（透明队列、`DepthOnly`）的深度并进 `_CameraDepthTexture`，互动颜色 Pass 再把这张全局
当作参照面。`IA_Renderer` 的 `CopyDepthMode` 必须是 **ForcePrepass（2）**；`copyDepth` 关闭时
不能再把 `_CameraDepthTexture` 同时挂成颜色 Pass 的深度附件再采样。

## Pass 选择

不再使用 Layer Mask：颜色捕获只匹配 `Interaction` LightMode Pass，深度匹配 `DepthOnly`，法线匹配 `DepthNormals` / `DepthNormalsOnly`。互动物体提供 `Interaction` Pass 即可被捕获，不需要额外 Layer 配置。

## 边界

- Color Pass 清空相机目标为透明黑，Overlay 相机直接跳过。
- `Validation~` 目录以 `~` 结尾，Unity 不导入；脚本通过 Roslyn 入口执行。
- 本模块只负责捕获；穿透深度的语义（`_Intensity`、`_ContactDepth`、压满深度）在
  `Assets/Mine/Scripts/InteractionManager/` 的 Shader 与处理器里。
