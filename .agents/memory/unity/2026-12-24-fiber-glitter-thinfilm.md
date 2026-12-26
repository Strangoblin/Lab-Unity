# 纤维族整合与闪粉 / 薄膜干涉材质（2026-12-24）

## 变更

- 新增 `Assets/Mine/Special/HLSL/RenderProcessor/FiberFunction.hlsl`：纤维家族入口，按顺序 include `FabricFunction.hlsl`（KM 双流 + SGGX）、`HairFunction.hlsl`（Kajiya-Kay R/TRT）、`SheenFunction.hlsl`（Charlie + Neubelt）。三个叶子库保留原文件、guard 与函数签名，仍可独立 include；家族入口沿用「零兄弟 include」唯一例外。
- 新增 `GlitterFunction.hlsl`（A 档纯函数，零 CBUFFER）：`Glitter_Hash21` / `Glitter_ProjectCell` / `Glitter_Basis` / `Glitter_CellNormal`（圆盘斜率均匀分布的离散微片法线）/ `Glitter_Microfacet`（归一化 Blinn-Phong 窄瓣 × 朝向遮蔽 × Schlick）/ `Glitter_FootprintFade` / `Glitter_FadeToSmooth`（`fwidth` 足迹淡回平滑 GGX）。
- 新增 `ThinFilmFunction.hlsl`（A 档纯函数）：`ThinFilm_InterfaceS/P`、`ThinFilm_AiryReflectance`、`ThinFilm_AiryChannel`、`ThinFilm_Airy`（RGB 三代表波长 630/532/465 nm，Airy 多次内反射，s/p 平均）、`ThinFilm_TwoBeam`（二束干涉近似）。
- `Assets/Mine/Special/HLSL/RenderProcessor.hlsl` 把 Fabric/Hair/Sheen 三行换成 `FiberFunction.hlsl`，并追加 `GlitterFunction.hlsl`、`ThinFilmFunction.hlsl`。
- 新增 Shader 与材质：`Assets/Mine/Shaders/Render/Glitter/Glitter.shader`（`Render/Glitter`，Opaque、Forward + ShadowCaster + DepthOnly + DepthNormals，基于 `BRDF_Classic` + 离散微片闪烁）/ `Glitter_Default.mat`；`Assets/Mine/Shaders/Render/ThinFilm/ThinFilm.shader`（`Render/ThinFilm`，Transparent 预乘、Cull Off、重力排水厚度梯度 + 流动起伏、`_TWO_BEAM` 局部关键字）/ `ThinFilm_SoapBubble.mat`。
- `Assets/Scenes/RenderScene.unity` 新增根物体 `Glitter Sphere` (13.4, 3.03, -0.507) 与 `ThinFilm Sphere` (16.45, 3.03, -0.507)，与既有 `Sphere (4)` 同排；材质指向新建两个 .mat。保存时 Unity 仅顺带规范化了两处 `serializedVersion`/`m_ShadowRadius` 字段。

## 验证

- `unityctl asset refresh` 导入新 HLSL 与 Shader，自动生成 `.meta`。
- 对两个新材质用 `ShaderUtil.CompilePass` 编译全部 Pass（Glitter 4 个、ThinFilm 2 个并额外编译 `_TWO_BEAM` 变体），`ShaderUtil.GetShaderMessages` 均为 0；`Render/PBRToon`、`Render/Water` 消息数 0；Unity 错误日志无错误。
- 离线 Python 复算 `ThinFilm_Airy`：肥皂膜 d=0 nm 时 RGB 全 0（黑膜极限成立）；d=100/300/400 nm 呈不同彩色；掠射 60°（cosI=0.5）反射高于法向。
- 临时相机（Main Camera 配置复制、Renderer 0、Base，Additive 载入 RenderScene 后新建，用完销毁不保存）经 `SingleCameraRequest` 出图：
  `tmp/sessions/2026-12-24-glitter-thinfilm/output/render-scene-glitter-thinfilm.png`（1280×720）。图中 `ThinFilm Sphere` 呈半透明薄膜反射球，`Glitter Sphere` 黑底可见离散白色闪点，`Sphere (4)` 居中。
- 未验证：远景足迹淡出后的平滑回退观感、多光源/阴影下的闪粉稳定性、`_TWO_BEAM` 画面差异、金属 flakes 或水面油膜组合；未做 ShaderGraph 适配。

## 关键约定与陷阱

- **亮斑块状的真实成因**：旧实现每个 cell 整块共用一片法线，`Glitter_CellNormal` 的 hash 在该 cell 内恒定 → 对齐的 cell 整块一起亮，`floor(coord)` 边界就是方块边；与噪声函数本身无关（不是 hash 质量问题）。
- 修复（2026-12-24）：`GlitterFunction.hlsl` 新增 `Glitter_CellCenter` / `Glitter_CellMask` — cell 只作格点 ID，微片是 cell 内 `[r,1−r]` 随机圆心的圆盘，边缘按 `fwidth` 软化，亚像素时乘 `(r/footprint)²` 覆盖率并配合 `Glitter_FootprintFade` 淡回 `Spec_CK`；`Glitter.shader` 新增 `_FlakeSize`（默认 0.18 cell），`_FadeStart/_FadeEnd` 默认改 0.25/1.0；`Glitter_FadeToSmooth` 新增已算权重重载，fwidth 只在片元主流程算一次（不进逐灯循环）。`Glitter_Default.mat` 已同步 `_FlakeSize=0.18/_FadeStart=0.25/_FadeEnd=1.0`。
- 复验：ForceUpdate 导入后 Glitter 4 Pass + ThinFilm 继续 0 消息；近距离屏图 `tmp/sessions/2026-12-24-glitter-thinfilm/output/render-scene-glitter-fix-close.png` 中亮斑已变为分散小点。未做远距淡出与运动稳定性截图。
- `Glitter_ProjectCell` 返回值必须保持未 floor 的连续坐标传给 `Glitter_FootprintFade`/`Glitter_FadeToSmooth`/`Glitter_CellMask`；`fwidth` 要用在原始坐标上（传 floor 后的值在 cell 内恒 0）。
- 闪粉由 `Glitter_FadeToSmooth` 在像素足迹超过 `_FadeEnd` 个 cell 后淡回 `Spec_CK`（以 `_FlakeSpread` 作为平滑回退粗糙度）；闪烁强度由 `_GlitterStrength` 放大，未做严格能量守恒。
- 薄膜近似把三代表波长视为 RGB，膜厚单位为 nm；`ThinFilm` 用 `FRONT_FACE` 翻转背面法线并 `Cull Off`，单 Pass 前后膜同时叠加。
- `ShaderUtil.CompilePass` 在 Unity 6000.7 返回 void（赋值给 bool 会编译失败）。
- `SceneManager.GetSceneByPath` 判空用 `scene.IsValid() || scene.isLoaded`（小写 `isLoaded` 属性）。
- RenderScene 的 Main Camera 不是根物体（在子层级且 GameObject 未激活）；取相机需递归 `GetComponentsInChildren<Transform>(true)`；其 URP 数据 `m_RendererIndex = 0`，InteractionCamera 为 1。
