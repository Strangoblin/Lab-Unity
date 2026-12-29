# CurveManager 场景曲线

打开 [Demo/CurveShowcase.unity](Demo/CurveShowcase.unity)，选中 01、02、03 中的任一根物体，在 Inspector 的 **Edit spline** 中切换曲线。编辑模式和播放模式共用同一套生成逻辑。

| 示例 | 可以尝试的改动 |
|---|---|
| 01 Möbius | 将 Twist 从 180 改成 0，比较半扭带与普通闭环。两侧金边成对交换，闭环不重复放置首个实例。 |
| 02 Spiral stair | 调节踏板层 Count（默认 49）。Level 使踏板水平，Follow 使其随螺旋坡度倾斜。扶手、立杆、踏板分别配置。 |
| 03 Interchange | 移动 North loop 或 South loop 下的 Knot，查看匝道随之更新。桥墩是独立布景，改线后需另行对齐。将 [Interchange.asset](Demo/Interchange.asset) 追加到空管理器可得到四条独立曲线及道路几何层，不含底座和桥墩。 |

## 从空场景开始

1. 通过 **GameObject → Curve → Curve Manager** 创建管理器，或将 CurveManager 组件加到已有物体。
2. **Draw freehand in Scene** 开始手绘。左键按住拖动，松开完成一条，继续绘制可增加多条。Alt 保留视角操作，Esc 结束。XYZ 在经过管理器原点的视图平面上绘制，XY、XZ、YZ 使用对象局部平面。视线要与绘制平面相交。Point spacing 默认 0.15 个世界单位。
3. **Add spline** 创建两点路径。选中曲线后拖动黄色点，或在 Knots 编辑位置、Tilt 和 Radius。Type 支持 CatmullRom、自动手柄 Bezier 和 Polyline。Loop 闭合时至少需要三个点。Dimension 约束在局部平均深度平面，切到 XYZ 可自由调整高度。
4. 物体驱动可直接给曲线指定 Control Parent，直系子物体按层级顺序提供控制点。批量建立时，把“总根 → 多条路径父物体 → 各自控制点”的总根拖给 Object group，点 **Add one spline per child group**。每个含至少两个控制点的子组新增一条。现有组内可增删、排序、移动控制点。组的增删需在管理器中增删对应曲线。
5. 无几何层时，选中管理器可看 Scene 辅助线。点 **Add geometry layer** 并指定材质。勾选 Sweep 扫掠矩形截面，或指定 Mesh 和 Count 生成等距实例。可叠加多层。生成结果由 URP 相机绘制，不在层级中创建大量子物体，也不生成碰撞体。
6. **Save all as Curve Data…** 保存可继续编辑的曲线与几何层，更新同类型资产保留 GUID。场景 Transform 会在保存时转为相对管理器的控制点快照。网格与材质请使用持久资产。**Append from asset** 追加副本，后续编辑独立。旧 CurveAsset 按原世界坐标导入，缺少控制点时按采样点转成折线。

## 属性与取样

| 参数 | 默认值 | 作用 |
|---|---|---|
| Frame | Transport | 平行移动局部坐标轴并修正闭环朝向误差。Upright 使用管理器局部上方，适合道路和螺旋。 |
| Tilt / Radius | 0° / 1 | 点间插值的滚转与尺寸倍率。物体控制点取局部 Z 角和 X 缩放绝对值。长距离整圈旋转使用 Twist。 |
| Twist | 0° | 按弧长累计的附加滚转。带偏心截面的闭环需自行保证首尾截面匹配。 |
| Alignment | Follow | Follow 沿切线和滚转，Level 仅保留水平航向，Fixed 使用管理器局部轴。 |
| Offset / Rotation / Scale | 零 / 零 / 一 | 局部偏移、附加欧拉角和缩放。+Z 为前方，+Y 为上方，扫掠截面宽高用 X/Y。 |
| Trim Start / End | 0 / 0 | 两端各裁去的长度比例，合计至少 1 则该层不绘制。 |
| Count | 16 | 实例数限制在 1–65535。开放段包含首尾，单实例放在起点。完整闭环不重复终点。 |

`CurveManager.Splines` 是编辑源，`Rebuild()` 重建 `Paths` 和绘制缓存。脚本改设置或层后主动调用，Inspector 和物体控制点更新自动处理。非零长度路径用 `Paths[i].Sample(t)` 获取局部 Position、Rotation 和 Radius，t 为 0 到 1 的弧长比例。先检查 Valid。分段数学复用 [CurveBake](../CurveGenerator/CurveBake.cs)，每段 24 步近似弧长。几何层共享同一路径。实例使用网格第一个子网格，材质开启 GPU Instancing 时分批绘制，其余逐个绘制。

`CurveData` 存储可编辑输入。运行时可以通过 `manager.Append(data)` 复用。旧 [CurveGenerator](../CurveGenerator/CurveGenerator.md) 仅保留兼容接口。后续新增曲线类型应接入 CurveBake，新增截面形状可扩展 CurveSweep。

## 验证

在项目根目录运行 `unityctl script execute -f Assets/Mine/Scripts/CurveManager/Validation~/CurveChecks.cs`，使用临时预览场景检查弧长、倾斜、半径、闭合、裁剪、竖直切线、零长度、物体驱动、快照和旧资产导入。示例场景另以主相机在 Play 模式检查。
