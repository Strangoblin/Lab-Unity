# HLSL Library Templates

Cross-effect **shared function libraries** — the templates target the configured `library.hlsl.shared` resource after authorization. The source entries below are representative; inspect live files for current contracts. This directory keeps only `README.md` as markdown; everything else is a compilable code template body.

Consumers `#include` the category entry point by full project asset path. Shared files hold **no CBUFFER**. Directory entry points collect the functions of one domain and load prerequisite headers in order.

| Template | Actual role |
|---|---|
| [function-lib.hlsl](function-lib.hlsl) | 共享函数库(纯函数零依赖基线;A 档拷贝即用,B/C 档按决策表扩展) |

## 公共函数归属

| 归属 | 裁决 | 形态模板 |
|---|---|---|
| 单效果私有数学 / 专属 SDF | 与其 shader 同目录 | [render/](../render/README.md) 的 effect-function.hlsl |
| **项目公共函数**：项目/功能族共用流程，仍携带业务上下文、预设或表现策略 | 留项目/功能族目录，即使被多个变体调用 | 项目公共 `.hlsl` / struct / 参数；如 Weather 粒子上下文 |
| **通用公共函数**：脱离业务语义的数学/图形算法，输入输出、单位与依赖可独立说明 | 只有此类可入 `library.hlsl.shared` 解析的目录 | 本族 function-lib.hlsl；如 TRS、采样核、显式尺寸换算 |

入库前问：离开原项目/功能族、只提供合同规定的输入，算法是否仍成立？业务 Profile/枚举、项目专属资源名、表现调参和生命周期约定属于项目层。管线/XR 依赖须明确，但不要求通用函数脱离 Unity/URP；多处调用或改成纯函数均不足以证明通用。存量库不因此自动迁移。

Blur/SNN/Kuwahara 等空间滤波先使用 [后处理采样预算模板](../postprocess/spatial-filter-budget.hlsl)
建立“质量档定成本、半径定范围”的调用契约；满足通用公共函数判据才可入库，实际复用需求用于判断是否值得提炼。

standard-shader.shader 的 HLSLINCLUDE 内已留 ⚠️ include 行等待调用方填写已解析的共享库路径 —— 新共享库抽好后从那里链入。

## 依赖三档决策表(本家族核心规范)

共享库按**依赖深度**切档,模板基线 = A 档;升级依赖前先问「能不能参数化」。

| 档 | 形态 | 写法 | 实源例 |
|---|---|---|---|
| **A 纯函数** | 零 URP 依赖、零全局声明,输入输出参数化 | 拷贝 function-lib.hlsl 即用,只写函数 | HashFunction / HSV / SDF / NormalFunction / BlendFunction / PBRFunction / ProjectionFunction / TransformFunction |
| **B 依赖调用方上下文** | 函数体调 `GetMainLight()` / `TransformWorldToObject` 等管线函数 | 调用方先引入头部注明的 Core、Lighting 或 DeclareDepthTexture | LightFunction / DepthDiffFunction / NPRFunction 的 RimOffset / CustomLighting / VSUV |
| **C 自带依赖/自声明** | 自带 URP include,或自声明全局贴图 + 与 Properties/C# 的全局命名契约 | 文件内 include Declare* 等;全局资源名 = 契约(`_FGDLut` 由 FGDLutManager C# 注入) | BlurFunction / ENVFunction / ParallaxFunction / DeclareCustomTexture(5) |

**选档裁决**：纯数学能参数化 → A。由调用方提供管线函数或场景纹理声明 → B，在头部写明依赖及 include 顺序。由库引入管线声明或声明全局资源 → C。主光和阴影变体由使用它们的 Shader Pass 声明。

手写 Shader 通过 `Light_GetMainLight(positionWS)` 获取带距离淡出的主光。Shader Graph 的主光节点通过 `CustomLighting.hlsl` 使用同一实现。

## 家族标准契约

- **include guard 统一**采用 `#ifndef <文件名去连字符全大写>_HLSL_INCLUDED`。文件改名时同步 guard。
- **文件头必须 ═ 横幅**(中文职责 + ⚠️ 用法 + 依赖说明)—— 实源 13/18 缺横幅是 2026-05-29 外部导入旧账,存量不改,新库一律按模板
- **函数前缀语义模块化**(`BlendNormal_` / `SDF_` / `BRDF_` / `Diff_Lambert` 先例);避免无前缀通用名(`MainLight` / `GetHeight` / `TBN` 冲突史)
- **叶子库保持独立、共享库零 CBUFFER**。根目录聚合入口按依赖顺序纳入成员。Shader Graph 的适配文件直接引入它所转发的公共实现。通用 PBR 散射函数与 Fiber（Fabric / Hair / Sheen）、Glitter、ThinFilm 等材质模型都是 RenderProcessor 的成员。
- **依赖前置 / 调用先于定义**(rules/shader-development.md 铁律;Hash 等工具置文件顶部)
- **SG Custom Function 形态**(`Xxx_float`/`_half` 双包装 + `SHADERGRAPH_PREVIEW` 保护,实源 CustomLighting/VSUV)→ 不落模板,照实源改
- 私有库允许自持 CBUFFER/static const,共享库不允许 —— 边界即本 README 分工表

## 代表实源（由 library.hlsl.shared 解析，契约以当前实源为准）

| 根目录入口 | 功能目录 |
|---|---|
| `RenderProcessor.hlsl` | 灯光、风格化光照、描边、通用散射和材质模型 |
| `ImageProcessor.hlsl` | 滤波、HDR 方向采样、时域与覆盖度 |
| `RayProcessor.hlsl` | 射线投影、步进与屏幕空间追踪 |
| `MathProcessor.hlsl` | 坐标变换、形状覆盖度及 Hash |
| `CustomProcessor.hlsl` | 自定义屏幕采样、深度差、色彩、法线、视差、投影和色带 |
| `ShaderGraph.hlsl` | Shader Graph 自定义函数适配 |

每个入口默认引入同名目录内的全部 HLSL。添加成员时同步入口。具体 target、变体和纹理绑定遵循实际调用的函数契约。独立 Compute 按入口注明的宏使用时域或自定义深度追踪，保留自己的资源声明。

- A 档:HashFunction(按用途与输入域选用浮点或整数 Hash)/ HSVFunction(色彩互转)/ SDFFunction(球盒与平滑布尔)/ NormalFunction(压缩量化)/ PBRFunction(通用漫射、微表面反射、透射与可见性)/ FiberFunction(纤维族入口：FabricFunction 织物 KM + SGGX / HairFunction 毛发 R/TRT / SheenFunction Charlie 与 Neubelt 绒面瓣)/ GlitterFunction(离散微片闪粉：cell 法线、窄瓣响应与足迹淡回)/ ThinFilmFunction(薄膜干涉：Airy 三波长与二束近似)/ ProjectionFunction(三平面)/ TransformFunction(朝向基、UV 与 3D TRS)
- B 档:LightFunction(带距离淡出的主光及额外光补光)/ DepthDiffFunction / NPRFunction(纯光照函数可直接用，RimOffset 需要先引入 Core 和 DeclareDepthTexture)/ CustomLighting、VSUV(SG Custom Function)
- C 档:BlurFunction(高斯+双边,自带 Declare*；调用方先 include Core → HashFunction → BlurFunction，库内不 include 兄弟库)/ ENVFunction(FGD LUT 路径)/ ParallaxFunction(自带 `_HeightMap` 声明)/ DeclareCustomTexture
- 代表消费方:Water.shader(6 库)、PBRToon.shader(5)、GrassInstance.shader(4)、RimToon/RimToonScreen、SSL/DDOF/SSSM/SSR/Kuwahara、BoidInstance.shader、SSC/SSO

> ⚠️ 本族用法 = 拷到 `library.hlsl.shared` 解析且已授权的目录后改名(文件名 = guard = 语义域),调用方用全路径 include。`.hlsl` 本层不做真编译(需 Unity 导入),改动后跑 `python3 .agents/skills/agent-maintenance/scripts/check_api_refs.py <本目录>` 核词法与过时 API。
