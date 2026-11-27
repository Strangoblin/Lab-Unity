# 2026-11-24 Plant Billboard 受影与漫反射

- `Assets/Mine/Shaders/Render/Plant/Plant.shader` 将受影位置与可见位置分离。Forward 和 ShadowCaster 共用包含风与膨胀的球壳位置；Forward、DepthOnly、DepthNormals 再叠加相机平面偏移生成可见几何。
- URP 17.3 的屏幕阴影从相机可见深度求值，Plant 直接采样主光图集以获得球壳位置的深度比较。屏幕阴影关键字会覆盖 cascade 关键字，因此用第二个图集矩阵的 m33 区分单级占位矩阵和有效级联。
- Unity 6000.3.14f1 / URP 17.3 / Metal 隔离验证。固定光源、关闭风与阴影，输出纯 diffuse。相机 0° / 45° 和 Billboard Size 0 / 0.5 的四组单叶值均为 0.719642，等于 CPU 预期。整冠均值随像素覆盖与遮挡变化。固定相机 0° 时，Billboard Size 0 → 0.5 的可见叶像素均值为 0.460966 → 0.604951。
- 阴影复跑覆盖普通和屏幕空间 Renderer，各测 1、4 级。投影边缘的同一叶 UV 点在偏移前位置为亮（1），偏移后位置为暗（0），两侧控制点均符合预期。Plant 四 Pass 编译零消息。
- 临时 PNG 和线性回读在 `tmp/sessions/2026-11-24-plant-lighting/captures/`。隔离测试未覆盖用户当前 RenderScene 的 RendererFeature、后处理和风场组合。

## 后续替换为 TBN 旋转测试

- 用户要求原地替换 Plant，且默认只测试 quad 旋转。现有 Mesh GUID、prefab 引用和原顶点数据保留。用 Unity `Mesh.SetUVs` 烘焙 384 个四顶点中心到 UV1 的 Float32×3通道。中心随原网格四角写入，无额外缩放数据。
- `Plant.shader` 使用对象空间 TBN、世界空间旋转和相机上轴，支持透视逐片朝向及正交平行朝向。无光照材质显示完整 quad 与 UV 边线，Forward、DepthOnly、DepthNormals 共用几何。旧版受影和风逻辑作为历史记录，已从测试材质移除。
- Unity 6000.3.14f1 / URP 17.3 / Metal 隔离测试中，三 Pass 和额外八面体法线变体零编译消息。正视、斜视、跨俯视轴两侧及正交非均匀缩放均实际出图；CPU 按同一基变换复算全部边和对角线，最大差为 `5.96e-8` 世界单位。结果在 `tmp/sessions/2026-11-24-plant-lighting/tbn/`。

## 恢复 UV 屏幕拉伸供对照

- `Plant.mat` 的 Billboard Mode 在 TBN Rotation（默认）与 UV Screen Stretch 间切换，UV 路径恢复原角点归一化、最小轴缩放和 `_BillboardSize` 半径计算。默认材质的 UV 半径为 0.5。
- 隔离 URP 五组视角验证即时切换和半径 0 / 0.5，TBN 五张 PNG 与上版及切回后的 PNG 逐字节一致，三 Pass 编译零消息。结果在 `tmp/sessions/2026-11-24-plant-lighting/billboard-modes/`。

## 资产平滑法线

- Plant 用 UV2 存原始 quad 几何面法线，为 TBN 四角提供同一正交基。NORMAL 独立保存资产平滑法线，按对象逆转置变换、逐片元插值并归一化。现有球壳示例复用 NormalSmoother 面积加权生成 NORMAL，386 个位置组中重合顶点法线一致。其他网格保留已有平滑 NORMAL，并独立烘焙 UV1/UV2。
- 材质 Display Mode 默认 Quad Edges，可切换主方向光 Smooth Lighting。隔离 URP 验证两种 Billboard 的无光照边线与上版逐字节一致，三 Pass 零消息；非均匀椭球替换自定义 NORMAL，轮廓差 0 像素，光照改变 80,357 像素。
- 固定主光相机转 1° 后，在两帧均覆盖区域以绿色通道差超过 20/255 计数。TBN 从硬法线 5,012 降到平滑 166；UV 半径 0.5 从 11,950 到 13,494，表明大幅重叠依然由片元对应的原始表面和深度切换主导。验证结果在 `tmp/sessions/2026-11-24-plant-lighting/smooth-normals/`。

## 默认半兰伯特

- Display Mode 默认 Half Lambert，沿用资产平滑法线，以 `saturate(N·L * 0.5 + 0.5)` 计算漫反射。Quad Edges 保留供几何调试。隔离 URP 确认默认出图、三 Pass 零编译消息；证据在 `tmp/sessions/2026-11-24-plant-lighting/half-lambert/`。
