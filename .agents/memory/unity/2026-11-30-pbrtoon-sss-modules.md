# PBRToon SSS 开关和着色分工（2026-11-30）

`PBRToonForward.hlsl` 将表面采样、Toon 响应、SSS LUT、入射光、PBR 本体、Rim 和 Fabric 按数据依赖编排为具名函数。PBR 与 Fabric 复用环境光和漫反射入射量，织物反射率与本体辐亮度继续分别传入。通用计算沿用 `RenderProcessor`。

`[ToggleUI] _EnableSSS` 默认为 1，已有材质继承默认；按材质启停曲率估计与 LUT 采样。关闭时直接使用 Toon 或 Lambert 漫反射响应。开关只作用于 Forward，材质采用共享 `UnityPerMaterial` 布局。

Apple M2 / Metal 下七个 Pass 编译无消息，SRP Batcher 兼容码 0。以改动前工作区作为画面基线（含用户的粗糙度／Fresnel 改动）。512×512 离屏测试中，默认开启的八种 Cel Toon／微法线／织物组合、关闭描边和旧材质均逐像素一致。关闭 SSS 的八组与新版零权重逐像素一致；对旧版零权重仅「微法线＋织物」一组有 1 个像素、1 个 8 位通道级差异。报告在 `tmp/sessions/2026-11-30-pbrtoon-sss-modules-01/output/comparison.txt`。
