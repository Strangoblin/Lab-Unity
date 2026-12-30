# PBRScene

`Render/PBRScene` 是 Unity 6 / URP 17 的不透明场景材质。直接光复用 `RenderProcessor.hlsl` 中的 `BRDF_Classic`，每盏实时灯独立计算 Lambert 漫反射与 Cook–Torrance GGX 高光，再乘余弦、光色、距离与角度衰减以及实时阴影。Forward 保留 URP 镜面环境反射，间接漫反射由 SSVGI 合成。未启用 GI 时只有基础渲染，不回退到 Lightmap、APV 或 SH。

材质提供 Base Map、Base Color、Metallic、Roughness、可选切线空间法线贴图和 HDR 自发光。感知粗糙度在着色时限制到 `0.05–1`。法线贴图开启后需要网格切线，Forward 与 DepthNormals 共用采样和切线基。Meta Pass 向 Unity 光照烘焙器提供表面反射率及自发光。

Forward 和 Forward+ 在 URP 的 Additional Lights 设为 Per Pixel 时运行逐灯 BRDF。Forward+ 同时遍历附加方向光和分簇中的局部灯，Forward 使用每物体光源列表。Per Vertex 设置走顶点漫反射。实时阴影受当前 URP Asset 及 Light 组件的开关控制。

## 接入 SSVGI

1. 使用 [SSVGI Demo](../../../Scripts/SSVGIManager/Demo/SSVGI.unity) 的管线与 Renderer 配置。启用 [SSGIFeature](../../PostProcess/SSGI/SSGIFeature.cs)，将 Diffuse Color Output 设为 Vertex 或 Hybrid。Vertex 只合成已登记表面的 GI，Hybrid 在未覆盖处补屏幕 GI。
2. 给刚性不透明网格使用 PBRScene 材质，在 [SSVGIManager](../../../Scripts/SSVGIManager/README.md) 中选择接收模式并执行 Update Receivers。点布局保存几何查询信息，光照在运行时采集。材质无需绑定 GI 纹理。
3. 使用 Base Only、GI Only 和 Composite 对照。Forward、DepthOnly 与 DepthNormals 使用和查询网格一致的裁剪空间变换，供 SSVGI 以等深测试重绘。DepthNormals 输出扰动后的世界法线，开启 `_WRITE_SMOOTHNESS` 时将光滑度写入 A 通道。

SSVGI 在不透明物体绘制后采集并合成点光照。当前合成直接叠加重建颜色，不再按接收材质的底色和金属度逐像素调制。镜面环境反射仍按 URP 设置使用反射探针。Meta 仅向 Unity 导出材质信息，实时着色不读取烘焙漫射光。

## 双平面映射和视差

- **Use Biplanar Mapping** 按几何法线择取两个世界空间投影轴。底色、法线与高度共用投影坐标和采样梯度，次轴权重为零时只采样主轴。`Projection Repeats per Meter` 控制整体密度，`Base Map` 的 Tiling / Offset 微调两轴纹理布局。
- **Use Parallax** 在每个参与采样的平面读取一次高度。`Height Map` 使用线性 R 通道，白色是表面，黑色是最大深度。`Parallax Depth` 在双平面模式下以世界米计，在网格 UV 模式下以原始 UV 单位计。极掠角逐渐淡出偏移。
- 双平面模式使用同一套贴图坐标，法线贴图由投影基投到几何切平面。网格 UV 模式沿用 Base Map 与 Normal Map 各自的 Tiling / Offset，开法线或视差时需要网格切线。
- Forward 和 DepthNormals 共用偏移后的表面采样。Meta 使用无视差的投影底色做烘焙，ShadowCaster 和 DepthOnly 使用网格轮廓。

## 月下小屋

[MoonlitCottage.unity](Demo/MoonlitCottage.unity) 保留原来的 APV 配置和烘焙资产。PBRScene 材质只接收实时灯和环境镜面反射，原来仅烘入 APV 的补光不再生效。场景未迁移到 SSVGI，需要按上面的步骤单独配置接收物体。

蓝釉和青釉屋瓦，以及门廊的木板与木制收边，已经开启双平面、法线和单步视差。两组 512 × 512 的底色、法线和高度贴图位于 [SurfaceMaps](Demo/SurfaceMaps)。同一机位将 `Parallax Depth` 设为零，可以单独对照视差偏移。

## 验证

在 Unity 编辑模式下运行 [CheckSSVGI.cs](Validation~/CheckSSVGI.cs)。使用 Demo 默认的 Vertex 漫反射、静态 GI 和关闭的 AO / Specular GI。

```sh
unityctl script execute -t 100 -f Assets/Mine/Shaders/Render/PBRScene/Validation~/CheckSSVGI.cs
```

脚本在 SSVGI 场景的预览副本中为全部 10 个接收物体使用 PBRScene。其中 Fold 使用小屋的 Sandalwood trim 材质，同时覆盖双平面、法线和视差。主相机以 900 × 600 读取线性 HDR，合成预热 40 帧后检查每个接收物体的静态缓存，并核对合成增量与按强度缩放的 GI Only。三张 PNG 存在返回的任务目录。测试结束恢复原管线并关闭副本，不保存场景。
