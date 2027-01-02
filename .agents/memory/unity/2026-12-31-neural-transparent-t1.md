# Neural Transparent T1 全光谱粗糙薄膜干涉透明 BSDF

[实验说明](../../../Assets/Mine/Neural/Neural%20Transparent/README.md) · [网页总览](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/index.html) · [T1.0](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T10/compare.html) · [T1.1](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T11/compare.html) · [T1.2](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T12/compare.html)

新建完全隔离支路 `Assets/Mine/Neural/Neural Transparent/`（不改 `Neural Material` 主线、`Assets/Mine/Special`、`PC_Renderer.asset` 与任何现有场景），研发单一透明材质族——通用全光谱粗糙薄膜干涉介电 BSDF（油膜、肥皂泡、二向色膜、厚油膜、半相干膜），在 Unity 6000.7.1f1 / D3D12 / RTX 5070 完成 T1.0 → T1.1 → T1.2 实测闭环。

- **T1.0 光谱核与消融**：81 波长 CIE 1931 × 9 节点 Gauss–Hermite 膜厚相干积分 + 单程吸收参考（零吸收 $R+T \equiv 1$）。显式非相干基线 + 16 维 OPD 相位编码 `16→24→24→6` SiLU MLP（1,158 参数，2,316 B）6D 全域 NRMSE **1.21%**（厚膜 ≥800 nm **0.35%**，留出 900–1100 nm **0.44%**，掠射 **1.02%**）；对比 3-Wav Airy 6.60%、Belcour 2017 解析近似 4.00%、原始输入 MLP 4.12%、72 KiB 6D LUT 19.67%。GPU 对 CPU 最大差 `3.19e-6`。
- **T1.1 粗糙透明 BSDF**：Smith 高度相关 GGX 正光反射 + 背光薄壳粗糙前向透射 + 纯 URP Forward 双 Pass 每通道 RGB 背景互补透射（`SRPDefaultUnlit` `Blend Zero SrcColor` + `UniversalForward` `Blend One One`）。5 预设 BSDF 扫描均值 NRMSE **0.28%**（3-Wav 2.46%；油膜正光反射 1.33% vs 35.33%），GPU 相对峰值差 `5.36e-7`，白底双 Pass 透射验证误差 `3.6e-6`–`3.2e-5`。
- **T1.2 粗糙 IBL、物理核查与隔离投影**：Heitz GGX VNDF QMC + Kulla–Conty 多跳能量补偿 7D 参考下，平滑 Airy × IBL 误差达 31.97%（粗糙域 37.46%），T1.2 `16→24→24→6`（2,316 B）降至 **1.52%**（粗糙域 **1.31%**），GPU 误差 `2.44e-6`。白炉检查无能量超限（无吸收 max 1.00000），32,768 对方向 Helmholtz 互易偏差 `1.27e-6`–`2.10e-6`。隔离场景以 `ThinFilmShadowGround.shader` 验证互补色透明投影。2048² 同步中位耗时：3-Wav 0.973 ms，T1.1 2.675 ms，T1.2 2.665 ms（相对 T1.1 零增量，含提交与读回等待）。
- **未验证边界**：未测 Metal、未接入 `PC_Renderer` 的 `TransparentFeature` 与光空间 `TransparentShadow`、未覆盖厚体折射/TIR/色散焦散。
