# Plant — 逐 Quad Billboard

URP 17 / Unity 6，Shader 菜单名称为 `Render/Plant`。

## 使用

将 `PlantQuadSphere.prefab` 拖入有主方向光的场景，绕植物移动相机观察 quad 朝向。材质的 Quad Color 控制测试颜色。

在 `Plant.mat` 的 **Billboard Mode** 中切换：

| 模式 | 效果 |
|---|---|
| TBN Rotation（默认） | 绕每个 quad 中心旋转，保持世界空间尺寸 |
| UV Screen Stretch | 按 UV0 将屏幕平面偏移叠加到原顶点。UV Stretch Radius 控制偏移半径，设为 0 回到原始网格 |

**Display Mode** 默认是 **Half Lambert**，用场景主方向光和资产平滑法线计算 `saturate(N·L × 0.5 + 0.5)`。切到 **Quad Edges** 可用无光照的 UV 边线观察完整 quad 的轮廓。

## 文件

| 文件 | 用途 |
|---|---|
| Plant.shader | Billboard 几何及平滑光照对照，提供 Forward、DepthOnly 和 DepthNormals |
| Plant.mat | 默认绿色测试材质，启用 GPU instancing |
| PlantQuadSphere.obj | 可供 DCC 编辑的全 quad 球体源模型 |
| PlantQuadSphere.asset | prefab 使用的 Unity Mesh，包围盒已扩展 |
| PlantQuadSphere.prefab | 可直接使用的球体实例 |

## 网格约定

- 半径 1；立方体每侧 8×8 细分后投影成球，共 384 个 quad，无退化极点。
- 1536 个独立顶点，组成 768 个三角形。每个 quad 的 UV0 覆盖四个角。
- UV1 为 Float32×3，存对象空间的 quad 中心。每片 quad 的四个顶点写同一个中心，原顶点到中心的偏移提供所有尺寸信息。
- UV2 为 Float32×3，存对象空间的 quad 面法线。每片的四个角共用该法线，供 TBN 几何旋转使用。已有硬法线的旧 Mesh 可以用 `NORMAL` 作几何法线。
- `NORMAL` 保留资产的平滑法线，用于光照。从 OBJ 生成测试 Mesh 时，把面法线写入 `Mesh.SetUVs(2, faceNormals)`，把中心写入 `Mesh.SetUVs(1, centers)`，将平滑法线写入 `Mesh.normals`。现有 Plant Mesh 的平滑法线由 `NormalSmoother` 按三角面面积加权生成；接入已有平滑法线的资产时直接保留该通道。
- 为旋转后的几何保留包围盒余量，避免屏幕边缘提前裁剪。
- 保留对象空间顶点和中心数据。测试 prefab 禁用静态批处理，Shader 禁用动态批处理。

## 实现

将原顶点相对 quad 中心的偏移变换到世界空间。原始基取自 `Assets/Mine/Special/HLSL/MathProcessor/TransformFunction.hlsl`，朝向基由视线与相机上轴决定。使用两套正交基旋转偏移的全部三个分量，保留四条边和两条对角线的世界空间长度。透视相机按各片中心取朝向，正交相机使用平行视线。

UV 模式先把 UV0 从 0–1 映射到 −1–1，将其转换成相机平面内的单位方向，再乘以偏移半径和物体最小轴缩放，叠加到原世界空间顶点。该模式只用 UV0。

颜色、深度和法线 Pass 共用所选模式的几何。平滑光照在顶点阶段把原始资产法线转到世界空间，在片元阶段归一化插值结果。相机只影响几何朝向，法线依然随对象的 Transform 变换。投影和受影保持关闭。

在原始表面上共边的顶点可以共享平滑法线。UV 大幅拉伸会让原始表面上相距较远的片元互相遮挡，切换可见片元时仍可能出现亮度跳变。
