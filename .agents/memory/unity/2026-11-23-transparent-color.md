# TransparentColor 相机空间透明输入

`Assets/Mine/Special/Renderer/TransparentColor` 接管 MaskRBR 原有的透明前 HDR 快照与透明覆盖列表准备。`ContextItem` 为同一相机的 RenderGraph 缓存快照，消费者按需入队，通过 `TextureHandle` 声明读取，仅一次实际记录。共享 Shader 绑定为 `_TransparentColorBeforeTexture`。RBR 仍请求透明前的不透明深度，`ScreenMaskRenderer` 仍把透明和不透明覆盖画入原有通道。透明混合后的取色和光束算法由 RBR 管理。新模块通过 RBR 自身入队，现有 Renderer 与 Shader 资产引用沿用。

本阶段为相机空间颜色和覆盖的公共化。后续若 SSL 要求透窗视角，可在同一模块新增独立玻璃深度和 RGB 透射率。光空间透射仍由 `TransparentShadow` 生产。

## 验证

Unity 6000.3.14f1、Apple M2 / Metal。资产刷新编译通过。`PipelineChecks` 在改动前后均通过 45 项，44 次请求，完整数值报告相同，四张 PNG 逐字节相同。Shader 通过 47 项，SSC 云遮光通过 10 项。证据在 `tmp/sessions/2026-11-23-transparent-color-ASsH7X/output/`。验证覆盖 RBR 的隔离 URP 管线和 SSC 联动，未测 Windows、XR 或 GPU 耗时。

## PC_Renderer 实景接入

`TransparentColorFeature` 已启用并放在 `MaskRBRFeature` 之前，覆盖默认 PC Renderer 的 Base Game 和 Scene View 相机。RBR 自己入队的快照仍服务未挂载新 Feature 的 Renderer，同一相机的 RenderGraph 复用首份。资产写入仅增加新 Feature 的子资产、列表引用和映射，Editor 内原有未保存的 RBR 启用状态已保留。

`RenderScene` 上用临时相机拍摄 `Plane (8)` 的侧视和沿太阳方向的透窗视角，使用真实 `PC_Renderer` 和现有 Feature 参数。RBR 单开、SSL 单开和同开均产生可见贡献。六组对应画面在新 Feature 开关之间逐像素且 PNG 文件逐字节一致。探针确认独立挂载、RBR 回退、两者同开均有同帧快照，两者关闭时没有快照。Unity 编译通过，实景捕获无渲染错误，场景保持未修改。透窗视角仍可见 SSL 原有偏白光。

证据在 `tmp/sessions/2026-11-23-transparent-color-render-scene-KsmkB0/output/`，包含 640×360 完整画面、像素差统计和独立生产者探针。实景测试覆盖 Metal 离屏请求。

## 统一透明资源入口与 SSL 相机侧透射

`PC_Renderer` 的独立 Color 与 Shadow 调度合并为 `TransparentFeature`。RBR 改为显式读取统一生产者的 HDR 快照，旧 Renderer 若也启用 RBR，需配置 `Capture Color`。第一阶段编译通过，8 张实景图逐字节一致，关闭 HDR 后 RBR 单开与无 RBR 图相同；45 项 URP RBR 控制通过。

`Capture View` 读取场景深度做不透明遮挡，将最近玻璃的线性透射放在 RGB，正眼空间深度放在 A。私有深度附件与相机深度分离。SSL 一次采样得到玻璃信息，只过滤视线穿过玻璃后的散射。覆盖单个最近玻璃层，太阳盘的材质／背景合成保持正常 URP 路径。IA Renderer 的旧合并配置独立保留。

Metal 实景侧视与沿太阳方向透窗均通过。RBR 单开在玻璃资源开关前后逐像素相同。透窗 SSL Debug 从偏白变成按窗格染色。RGBAFloat 探针对照的 230,400 个场景深度像素全部相同；玻璃中心约 1.498 m，两层测试取近红色层约 0.749 m，不透明遮挡返回 RGBA 全零，渲染无报错。证据在 `tmp/sessions/2026-11-23-unified-transparent-GZbRsX/output/`。

## 单管线重构与目录归并

生产代码平铺到 `Assets/Mine/Special/Renderer/Transparent`。`TransparentFeature` 自己管理相机阶段和光空间阶段，透明前 HDR 和相机玻璃资源的录制共享相机阶段。三份输出归一个 `FrameResources`，RBR 和 SSL 调用 `TransparentFeature.GetResources(frameData)`。覆盖列表回到 `ScreenMaskRenderer`，按调用方的选层和覆盖材质绘制。旧 Color 与 Shadow 的独立 Feature 入口退出，`PC_Renderer` 清理未挂载的 Shadow 子资产。IA 的交互深度合并仍独立挂载，脚本、调试 Shader 和 HLSL 移动时保留 GUID。

Apple M2 / Metal 上重构前后 18 张实景图逐字节相同，45 项 RBR URP 回归通过。场景深度、最近玻璃和不透明遮挡的 GPU 回读通过。Editor 确认 PC 和 IA Renderer 的 Feature 引用均有效。验证产物在 `tmp/sessions/2026-11-23-transparent-single-pipeline-Xl4O28/output/`，旧文件和重复文档归档在 `20261123-153721-ee7b8f`，旧目录元数据归档在 `20261123-153944-5bdc8c`。

## 按职责平铺

拆除 `partial`，`TransparentFeature.cs` 集中配置、相机筛选与调度。`TransparentCameraPass` 录制透明前快照与玻璃数据，`TransparentLightPass` 管理光空间产出与全局清理，消费端统一改用 `TransparentFrameResources.Get(frameData)`。Inspector 按 HDR 快照、相机玻璃和主光透射分组，序列化字段名及 Renderer 资产沿用。

Unity 编译通过。Apple M2 / Metal 上将上一提交的生产 Pass 放到同一 Editor 会话，以逐字段匹配的设置对照新实现，18 张 PNG 逐字节相同且渲染无报错。45 项 RBR URP 回归通过，230,400 个场景深度像素未改变，最近玻璃及不透明遮挡的回读通过。证据在 `tmp/sessions/2026-11-23-transparent-flat-7OXtbV/output/` 的 `matched-ab.log`、`depth.log` 和 `rbr.json`。

Transparent Inspector 将相机玻璃和主光透射的 `Layer Mask` 各放在对应的 Capture 开关后面，主光 `Pass Event` 独立归入 `Pass Timing`。HDR 快照复制整张相机颜色。显示位置由编辑器脚本控制，序列化属性路径沿用。Unity 编译通过，Editor 确认实际加载自定义 Inspector，两张掩码均为 Layer 8，事件仍为 `BeforeRenderingOpaques`。记录在 `tmp/sessions/2026-11-23-transparent-inspector-Rl8Gdh/inspector.log`。
