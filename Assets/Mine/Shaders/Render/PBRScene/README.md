# PBRScene

`Render/PBRScene` 是 Unity 6 / URP 17 的基础不透明场景材质。直接光复用 `RenderProcessor.hlsl` 中的 `BRDF_Classic`，每盏实时灯独立计算 Lambert 漫反射与 Cook–Torrance GGX 高光，再乘余弦、光色、距离与角度衰减以及实时阴影。烘焙漫射光支持 APV、静态 Lightmap 和传统 SH，并与 URP 的环境反射合成。

材质提供 Base Map、Base Color、Metallic、Roughness、可选切线空间法线贴图和 HDR 自发光。感知粗糙度在着色时限制到 `0.05–1`。法线贴图开启后需要网格切线，Forward 与 DepthNormals 共用采样和切线基。Meta Pass 向 Unity 光照烘焙器提供表面反射率及自发光。

Forward 和 Forward+ 在 URP 的 Additional Lights 设为 Per Pixel 时运行逐灯 BRDF。Forward+ 同时遍历附加方向光和分簇中的局部灯，Forward 使用每物体光源列表。Per Vertex 设置走顶点漫反射。实时阴影受当前 URP Asset 及 Light 组件的开关控制。当前烘焙路线使用 Baked 与 Realtime 灯，Mixed Shadowmask 留待后续扩展。

## 月下小屋

打开 [MoonlitCottage.unity](Demo/MoonlitCottage.unity)，使用 `PBRScene APV` Quality 档，在 Game 视图查看主相机。新工作区可把 [CottageAPV_URP.asset](Demo/CottageAPV_URP.asset) 赋给专用 Quality 档。悬浮庭院使用不同粗糙度和金属度的 `PBRScene` 材质，月亮和远山使用独立背景贴图。

`05 · Lighting` 中的暮色补光、暖色廊灯和青色石灯烘入 [CottageProbeBakingSet.asset](Demo/CottageProbeBakingSet.asset)。月光和檐下聚光灯保留实时计算与阴影。静态网格开启 `Contribute GI` 并使用 `Light Probes` 接收烘焙光，场景使用零张 Lightmap。修改固定灯或建筑后，从 Lighting 窗口的 Adaptive Probe Volumes 页重新烘焙探针。

进入 Play，`08 · Moving probe receiver` 会在门廊和石径之间往返。也可在编辑模式拖动它，观察同一材质随位置从暖色转向青色。

## 验证

初版实时光在 macOS Metal 的 Forward 和 Forward+ 下通过逐灯对照。APV 版在 Metal Forward+ 下完成实际烘焙，关掉两盏实时灯后，门廊与石径仍保有暖光和青光，动态测试球在两个位置也分别受光。Lightmap 兼容路径本轮覆盖编译。
