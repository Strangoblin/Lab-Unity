# Neural Transparent T3 三层正交艺术控制与 PBRToon 法线压缩

[实验说明](../../../Assets/Mine/Neural/Neural%20Transparent/README.md) · [网页总览](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/index.html) · [T3 交互对比页](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T3/compare.html) · [报告](../../../Assets/Mine/Neural/Neural%20Transparent/Offline~/results/T3/report.json)

对标隔壁 L4.7 在 `Assets/Mine/Neural/Neural Transparent/` 落地 T3 三层正交艺术控制层（`TransparentStyle.hlsl`、`UnifiedTransparentT3.shader`、`StyleTransparentT3.mat`），直接复用 T2 共享权重与 288 KiB 方向矩缓存表，不重训网络，不改 `PC_Renderer.asset` 或既有场景。

- **三层正交契约**：Layer 1 保留真实网格 `TBN`、法线、`N·V`、Snell 折射基准以及 `DepthOnly`/`DepthNormals`；Layer 2 仅用真实几何执行 T2 中性解码；Layer 3 在解码副本上实施分量隔离编辑——PBRToon 正背面法线压缩（`TransparentStyleCosine`，与独立 3D 矢量投影最大差 `2.22e-16`）与独立散射轴斜率严格作用于 `Internal`（及背面透射包络），高光峰宽（含 L5 平方补偿）/各向异性旋转/反射色相仅作用于 `Refl`，折射/色散/模糊倍率仅作用于 `BgTrans`。
- **Unity D3D12 实测（6000.7.1f1 / RTX 5070）**：`Forward`、`DepthOnly`、`DepthNormals` 在缓存开关两变体下编译 0 错误 / 0 警告。10 状态 × 3 材质（镀膜水晶、含棉冰晶、紫水晶）× 5 分量 = 150 组扫描全部 PASS：非目标串扰 **`0.00e+00`**、四分量之和相对合成帧误差 **`0.00e+00`**、`DepthOnly` 与 `DepthNormals` 漂移均为 **`0.00e+00`**。离线反例证实若将压缩法线错误传入几何法线，+55° 主光下 GGX 高光峰会从 +27.5° 偏至 −24.0°（偏移 −51.5°）。
- **未验证边界**：尚未实施 T4 透明投影/混合焦散、Metal 实测或接入 `PC_Renderer` 的 `TransparentFeature`。
