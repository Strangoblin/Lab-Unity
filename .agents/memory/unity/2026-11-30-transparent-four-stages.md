# 透明总管线四分区（2026-11-30）

基线 `64ee97e`。`TransparentFeature` 的 Inspector 与 RenderGraph 按 HDR Color、Depth、Shadow Color、Shadow Depth 组织。固定 LightMode 依次为 `TransparentHDRColor`、`TransparentDepth`、`TransparentShadowColor`、`TransparentShadowDepth`。玻璃相机透射仍为 HDR Color 下的独立子项，场景 HDR 快照以全屏拷贝生成。Water 的相机遮挡深度与 HDR 快照各自持有就绪状态，相机结束后清理。

光空间两个采集共用原 `shadow` 设置、范围、绘制顺序和双线性采样。HDR 透射色和归一化深度分别写 RGBA16F / R16F，接收函数在两项都就绪时使用配对结果。SSL 为两份纹理声明独立读依赖，`PC_Renderer` 原采集全部由新字段启用，移除可编辑 Shadow Tag。IA 交互深度合并沿用自身配置。

Metal 上 512×512 的相机玻璃透射、主光色深重组和接收端 A/B 三份 RGBAFloat 数据逐字节相同。全开、四项各自单开和全关的资源状态通过。实际 SSL 配对输入有可见贡献，两种单项回退输出相同。Water 的 `TransparentDepth` 对照开启为 0 漏色，禁用注册为 1,271 像素。MaskRBR 的 45 项离屏回归通过。证据在 `tmp/sessions/2026-11-30-transparent-four-stages-01/output/`，覆盖 Apple M2 / Metal。
