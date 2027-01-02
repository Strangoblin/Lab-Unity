# Neural Transparent T2 统一透明 BSDF、单 Pass 折射与方向矩缓存

[实验说明](../../../Assets/Mine/Neural/Neural%20Transparent/README.md) · [网页总览](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/index.html) · [T2 交互对比页](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T2/compare.html) · [报告](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T2/report.json)

在完全隔离的 `Assets/Mine/Neural/Neural Transparent/` 内落地 T2 统一透明架构：单一 Shader（`UnifiedTransparentT2.shader`）+ 单一共享解码器（`20→48→48→12` SiLU，3,948 参数 / 7,896 B）统一概括**肥皂泡、水面油膜、磨砂玻璃、紫水晶、含棉冰晶、二向色镀膜水晶** 6 类透明材质，不改 `PC_Renderer.asset`、`Neural Material` 主线或既有场景。

- **离线多跳参考与消融**：41 波长 CIE × Heitz GGX VNDF × 6 跳内部折射/全内反射/Cauchy 色散/Beer–Lambert 吸收/体积散射 MC（验证 4,096 × 512，MC 噪声 0.201%，能量严格 $\le 1$）。物理条件编码 `unified_mlp_48` 12D 全域 NRMSE **4.58%**（薄膜 4.30%、玻璃/水晶 4.76%、含棉冰晶 3.44%、复合镀膜水晶 5.79%），优于无物理先验的 `raw_unified_32`（5.55%，薄膜 6.32%）。注：开发期发现 Sobol 序列按 `idx % 4` 切分子域会触发位奇偶象限偏移，改用 4 路独立 Sobol 采样后消除。
- **单 Pass 折射 + 288 KiB 预设方向矩缓存**：背景采样升级为单 Pass（3-Tap RGB 色散 + Trilinear Mip 粗糙模糊），6 材质同场共用 1 个 Shader 与渲染状态。将 6 预设 × 32 厚度缩放 × 64 视角余弦打包为 3 块连续 `64×192 RGBAHalf`（`T2PresetMoments.asset`，288 KiB），运行时 3 次硬件 2D 双线性采样即可绕过 MLP。
- **Unity D3D12 实测（6000.7.1f1 / RTX 5070）**：GPU 实时对 CPU 最大绝对差 `1.49e-6`；缓存对实时最差扫描 NRMSE **0.289%**，6 材质同场画面 NRMSE **0.337%**。2048² 同步中位耗时（72 样本/组）：`T1 3-Wav 双 Pass` **0.776 ms**、`T2 单 Pass 实时` **1.602 ms**、`T2 单 Pass 缓存` **0.799 ms**（较实时降耗 **50.1%**，与简单 3 波长解析薄膜基本持平的同时支持 6 类透明材质单 Shader 合批）。
- **未验证边界**：尚未实施 T3 三层正交艺术控制层、T4 通用透明投影/混合焦散、Metal 实测或接入 `PC_Renderer` 的 `TransparentFeature`。
