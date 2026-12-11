# 2026-12-11 SSGI 还原与合成顺序

## 还原

- 以 `b3d3c7d` 为基线撤销 `1f4174c` 和 `dce1dc7` 的拆分。PC Renderer 使用统一 `SSGIFeature`。Emberfall Cottage 重新启用拆分前的 `SSVGIFeature`，分别提供顶点历史、屏幕时域和当前帧。拆分时接入的透明遮挡深度、独立 Vertex 输出和迁移面板可从历史提交查回。
- 回退提交中的 Renderer 资产与基线一致。工作区的 PC SSGI 保持启用，漫反射为 DDA、Medium、强度 1、时域 0.9，AO 和 Specular 强度沿用当前的 0。PC 统一事件恢复 `BeforeRenderingPostProcessing`。小屋工作区沿用 Low、追踪距离 5，顶点强度重新从场景 Manager 读取 2.65。拆分端单设的强度 2 与事件 400 保存在原差异中。三份重叠改动见 `tmp/sessions/2026-12-11-ssgi-restore/fixtures/pre-restore.patch`。

## 渲染依赖

- `SSGIFeature` 在当前注入点取得一个 `activeColorTexture`，三路共用该输入。合成先对场景和漫反射应用 AO，再以受 Fresnel 控制的权重混入镜面反射。Diffuse 和 Specular 的射线各自追踪，命中处都从同一输入取色。
- 拆分版让 Diffuse 先写相机色。后续 Specular 读取的是可能含漫反射和透明层的相机色，改变了反射命中取色。交换两个 Feature 的先后，又会让后加的 Diffuse 绕过镜面混合权重。两种顺序都需要新的取色和合成契约。
- PC 保留的 550 注入点在透明绘制之后，因此共享颜色可能含透明层，几何依据仍来自相机深度和法线。URP 17 在 `AfterRenderingSkybox` 的自定义 Pass 之后拷贝 `_CameraOpaqueTexture`，之后才绘制透明物。若希望水面折射看到完整 GI，需验证此处的统一合成及其深度、法线、运动矢量可用性。若仍需后期合成，须显式区分早期追踪输入和后期合成底图。
- 后续结构以 `SSGIFeature` 统一管理输入、依赖和合成，`Screen` 与 `Vertex` 作为同一个 Diffuse 信号的重建方式。`SSVGIManager` 管理接收网格和逐相机顶点历史。顶点路径可把有效覆盖的间接漫反射写到独立纹理，供统一合成消费，并明确未覆盖像素的屏幕回退规则。透明遮挡深度可单独影响可见性，颜色和命中几何仍沿用不透明输入。
- 若希望镜面反射看见漫反射反弹，显式用不透明背景色和漫反射结果构造 Specular GI 追踪的取色输入，并让合成仍持有原始场景色。应先以同一机位验证 Diffuse、Specular、双开及水面折射，再检验这条额外依赖及有无顶点接收器的覆盖行为。

## 验证

- Unity 6000.3.14f1 批处理完成 C# 编译和资产导入。首次启动继承了无法按 UTF-8 解码的环境值，过滤后重跑成功。
- 静态核对了 PC 和小屋的 Renderer Feature 列表、本地引用表、活动配置及拆分符号引用。暂未执行 Metal 画面对照。
