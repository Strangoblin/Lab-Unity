# CurveManager 场景曲线

打开 [CurveShowcase](Demo/CurveShowcase.unity)，在 Hierarchy 选中 **04 Live Draw**。点 Curve Manager 的 **Draw freehand in Scene**，在 Scene 视图前景按住左键拖动。沿笔画出现的枕木、扣件和两条钢轨由同一份临时路径驱动。松开会增加一条独立曲线，Ctrl+Z 撤销整笔。Esc 放弃正在绘制的笔画并退出。已提交的笔画会保留。

## 组件与资产

| 模块 | 数据与职责 |
|---|---|
| [CurveManager](CurveManager.cs) | 管理多条曲线、控制物体、手绘预览、弧长表和局部坐标系。通过 ICurveSource 发布 Paths、Preview、LocalToWorld、Version 和 Changed。 |
| [CurveData](CurveData.cs) | 保存局部控制点、稳定 ID、插值、闭合、倾斜和半径等属性。物体控制点保存为快照，生成配置独立存放。 |
| [CurveInstanceManager](CurveInstanceManager.cs) | 一个组件引用一个 Curve Source。读取 [CurveInstanceProfile](CurveInstanceProfile.cs)，计算实例变换。暂放在本目录，后续与 InstanceManager 整合。 |
| [CurveMeshManager](CurveMeshManager.cs) | 读取 [CurveMeshProfile](CurveMeshProfile.cs)，生成连续矩形截面，按需复用和释放生成的 Mesh。 |
| [CurveOutput](CurveOutput.cs) | 两种输出共用绑定、事件订阅、按曲线和层缓存及 URP 绘制。把生成组件挂在其他物体时，空间变换仍以 Curve Source 为准，绘制层取生成组件所在物体。 |

多个生成器可引用同一个 Curve Manager，各自启停。禁用其中一个不影响其余输出。当前未改动 UniversalInstanceManager、Compute 模拟或 Indirect Draw 接口。

## 从空场景搭建

1. 通过 **GameObject → Curve → Curve Manager** 新建曲线源。点 **Add Instance Manager**，需要连续表面时再点 **Add Mesh Manager**。同物体自动关联，跨物体在生成器的 Curve Source 中拖入源组件。
2. 在两个生成器的 **Default profile** 分别指定 [TrackInstances](Demo/Profiles/TrackInstances.asset) 和 [TrackMesh](Demo/Profiles/TrackMesh.asset)，可直接手绘轨道。也可在 Project 中用 **Create → Mine → Curve** 创建配置，向 Instances 或 Sections 添加层并指定材质。实例层还要指定 Mesh。编辑共享资产会影响所有引用它的物体。
3. 新笔画使用默认配置。用 **Spline overrides** 给特定曲线指定专用配置，清空覆盖后回到默认值。绑定使用曲线 ID，改名和重新排序保留对应关系。未配置生成器的路径仍能在选中曲线源时查看辅助线。
4. 手绘平面 XYZ 与当前视图平行，XY、XZ、YZ 对齐物体局部平面，均经过源物体原点。视线要与平面相交。Point spacing 默认 0.15 世界单位，控制手绘采点密度。Alt 保留视角操作。
5. **Add spline** 新建两点路径。退出手绘后在 **Edit spline** 选择路径，拖动黄色点或在 Knots 编辑。支持 CatmullRom、自动手柄 Bezier、Polyline。Loop 至少三个点。Dimension 可投影到局部平均深度平面。
6. 指定 Control Parent 后，直系子物体按层级顺序提供控制点。要批量建立，将“总根 → 路径父物体 → 控制点”的总根拖给 Object group，点 **Add one spline per child group**。每个含至少两个控制点的子组新增一条。组内增删、排序、移动自动更新。
7. **Save all as Curve Data…** 只保存已提交的曲线。**Append from asset** 追加独立副本，ID 冲突时给追加项分配新 ID。旧 CurveAsset 按原世界坐标导入，缺少控制点时按采样点转成折线。

## 生成参数

| 参数 | 用途 |
|---|---|
| Frame | Transport 平行移动局部坐标轴并修正闭环朝向误差。Upright 使用源物体局部上方，适合道路。 |
| Tilt / Radius | 点间插值的滚转与尺寸倍率，默认 0° 和 1。物体控制点取局部 Z 角和 X 缩放绝对值。 |
| Twist | 沿弧长累计的附加滚转。带偏心截面的闭环需保证首尾截面匹配。 |
| Alignment | Follow 跟随切线与滚转，Level 保持水平航向，Fixed 使用源物体局部轴。 |
| Offset / Rotation / Scale | 局部偏移、附加欧拉角和缩放。+Z 为前方，+Y 为上方。扫掠截面宽高用 X/Y。 |
| Trim Start / End | 两端裁去的长度比例，合计至少 1 则跳过该层。 |
| Distribution | Spacing 从裁剪后的起点按局部弧长间距放置。Count 按数量均分，开放路径在数量大于 1 时包含两端。Control Points 在保留的控制点放置。完整闭环均不重复终点。Count 和 Spacing 上限 65535 个。 |

## 示例和数据迁移

- **01 Möbius** 的 Twist 为 180°，改为 0° 可比较普通闭环。金边与横向装饰分属连续表面和离散实例。
- **02 Spiral stair** 使用 StairInstances 的 49 个水平扇形踏板。扶手等连续部分使用 StairMesh。
- **03 Interchange** 的四组控制物体分别驱动四条道路。桥墩是独立布景。原先内嵌的层已迁移至 [Profiles](Demo/Profiles/)，[Interchange.asset](Demo/Interchange.asset) 只含曲线。若在空场景复用，按 Lower expressway、Overpass、South loop、North loop 分别覆盖 LowerRoadMesh、UpperRoadMesh、SouthRampMesh、NorthRampMesh，前两条的实例覆盖选 LaneMarkings。
- **04 Live Draw** 保留一条已提交的手绘轨道。可以继续绘制独立笔画，或关闭任一输出单独查看钢轨与枕木。

## 更新与验证

脚本修改 Splines 后调用 Rebuild()。非零长度路径用 Sample(t) 或 SampleByDistance(d) 读取局部 Position、Rotation、Tangent、Normal、Radius、Tilt、Curvature、Distance 和 Factor。修改配置资产的层后调用 Invalidate()。改变绑定可用 Bind(source, profile) 和 SetOverride(id, profile)。默认下一次更新消费变更，同步查询前可显式调用输出的 Refresh()。

曲线源复用 [CurveBake](../CurveGenerator/CurveBake.cs)。临时笔画每段 6 步，提交后每段 24 步。拖动期间重新采样当前笔画，最终位置可能轻微调整。改倾斜和半径复用弧长表，未变曲线复用路径对象。生成器按更新合并变化，模型或材质替换复用矩阵，移动源物体仅更新世界变换。实例绘制第一个子网格，材质启用 GPU Instancing 时分批绘制，其余逐个绘制。未生成碰撞体。

在项目根目录执行 `unityctl script execute -f Assets/Mine/Scripts/CurveManager/Validation~/CurveChecks.cs`。检查三种分布、属性、闭环、快照、预览取消、单条路径更新和多个输出的独立生命周期。
