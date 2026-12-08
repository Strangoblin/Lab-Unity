# PBRScene

`Render/PBRScene` 是 Unity 6 / URP 17 的基础不透明场景材质。直接光复用 `RenderProcessor.hlsl` 中的 `BRDF_Classic`，每盏实时灯独立计算 Lambert 漫反射与 Cook–Torrance GGX 高光，再乘余弦、光色、距离与角度衰减以及实时阴影。烘焙漫射光支持 APV、静态 Lightmap 和传统 SH，并与 URP 的环境反射合成。

材质提供 Base Map、Base Color、Metallic、Roughness、可选切线空间法线贴图和 HDR 自发光。感知粗糙度在着色时限制到 `0.05–1`。法线贴图开启后需要网格切线，Forward 与 DepthNormals 共用采样和切线基。Meta Pass 向 Unity 光照烘焙器提供表面反射率及自发光。

Forward 和 Forward+ 在 URP 的 Additional Lights 设为 Per Pixel 时运行逐灯 BRDF。Forward+ 同时遍历附加方向光和分簇中的局部灯，Forward 使用每物体光源列表。Per Vertex 设置走顶点漫反射。实时阴影受当前 URP Asset 及 Light 组件的开关控制。当前烘焙路线使用 Baked 与 Realtime 灯，Mixed Shadowmask 留待后续扩展。

## 双平面映射和视差

- **Use Biplanar Mapping** 按几何法线择取两个世界空间投影轴。底色、法线与高度共用投影坐标和采样梯度，次轴权重为零时只采样主轴。`Projection Repeats per Meter` 控制整体密度，`Base Map` 的 Tiling / Offset 微调两轴纹理布局。
- **Use Parallax** 在每个参与采样的平面读取一次高度。`Height Map` 使用线性 R 通道，白色是表面，黑色是最大深度。`Parallax Depth` 在双平面模式下以世界米计，在网格 UV 模式下以原始 UV 单位计。极掠角逐渐淡出偏移。
- 双平面模式使用同一套贴图坐标，法线贴图由投影基投到几何切平面。网格 UV 模式沿用 Base Map 与 Normal Map 各自的 Tiling / Offset，开法线或视差时需要网格切线。
- Forward 和 DepthNormals 共用偏移后的表面采样。Meta 使用无视差的投影底色做烘焙，ShadowCaster 和 DepthOnly 使用网格轮廓。

## 月下小屋

打开 [MoonlitCottage.unity](Demo/MoonlitCottage.unity)，使用 `PBRScene APV` Quality 档，在 Game 视图查看主相机。新工作区可把 [CottageAPV_URP.asset](Demo/CottageAPV_URP.asset) 赋给专用 Quality 档。悬浮庭院使用不同粗糙度和金属度的 `PBRScene` 材质，月亮和远山使用独立背景贴图。

`05 · Lighting` 中的暮色补光、暖色廊灯和青色石灯烘入 [CottageProbeBakingSet.asset](Demo/CottageProbeBakingSet.asset)。月光和檐下聚光灯保留实时计算与阴影。静态网格开启 `Contribute GI` 并使用 `Light Probes` 接收烘焙光，场景使用零张 Lightmap。修改固定灯或建筑后，从 Lighting 窗口的 Adaptive Probe Volumes 页重新烘焙探针。

进入 Play，`08 · Moving probe receiver` 会在门廊和石径之间往返。也可在编辑模式拖动它，观察同一材质随位置从暖色转向青色。

蓝釉和青釉屋瓦，以及门廊的木板与木制收边，已经开启双平面、法线和单步视差。两组 512 × 512 的底色、法线和高度贴图位于 [SurfaceMaps](Demo/SurfaceMaps)。同一机位将 `Parallax Depth` 设为零，可以单独对照视差偏移。

## 验证

初版实时光在 macOS Metal 的 Forward 和 Forward+ 下通过逐灯对照。APV 版在 Metal Forward+ 下完成实际烘焙，关掉两盏实时灯后，门廊与石径仍保有暖光和青光，动态测试球在两个位置也分别受光。Lightmap 兼容路径本轮覆盖编译。

双平面和视差在同一套 APV 数据下完成屋瓦、木板近景对照。两者在固定机位改变视差深度时均产生可见差异。
