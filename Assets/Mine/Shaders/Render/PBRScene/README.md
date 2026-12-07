# PBRScene

`Render/PBRScene` 是 Unity 6 / URP 17 的基础不透明场景材质。直接光复用 `RenderProcessor.hlsl` 中的 `BRDF_Classic`，每盏灯独立计算 Lambert 漫反射与 Cook–Torrance GGX 高光，再乘余弦、光色、距离与角度衰减以及实时阴影。间接光使用 URP 的 SH 与环境反射。

材质提供 Base Map、Base Color、Metallic、Roughness、可选切线空间法线贴图和 HDR 自发光。感知粗糙度在着色时限制到 `0.05–1`。法线贴图开启后需要网格切线，Forward 与 DepthNormals 共用采样和切线基。材质的四个 Pass 为 Forward、ShadowCaster、DepthOnly、DepthNormals。

Forward 和 Forward+ 在 URP 的 Additional Lights 设为 Per Pixel 时运行逐灯 BRDF。Forward+ 同时遍历附加方向光和分簇中的局部灯，Forward 使用每物体光源列表。Per Vertex 设置走顶点漫反射。实时阴影受当前 URP Asset 及 Light 组件的开关控制。当前版本的间接光范围为 SH 和反射探针，烘焙光照贴图与混合光 Shadowmask 留待后续扩展。

## 月下小屋

打开 [MoonlitCottage.unity](Demo/MoonlitCottage.unity)，在 Game 视图查看主相机。悬浮庭院包含木构小屋、青釉瓦、纸灯、樱树、鸟居和石径。它们使用不同粗糙度和金属度的 `PBRScene` 材质。月亮和远山使用独立背景贴图。

在 `05 · Lighting` 中可单独切换主方向光、第二盏方向光、暖色廊灯、青色石灯和檐下聚光灯。灯笼和障子的自发光由材质提供，实际投到建筑与地面的光由 Light 组件提供。

## 验证

在 macOS Metal 上，以项目的 `PC_RPAsset`（Forward+）与 `Mobile_RPAsset`（Forward）分别渲染 1440 × 960 的固定机位图。以仅开主光为基线，逐一开启四盏附加灯，两套配置下均测得各自的像素变化。PC 配置关闭实时阴影的对照也产生了预期的变化。四个 Pass 的 11 组基础和代表性变体编译无消息，SRP Batcher 兼容检查通过。
