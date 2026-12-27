# VolumeProcessor 接入约定

先引入 URP Core，再引入 `Assets/Mine/Special/HLSL/VolumeProcessor.hlsl`。入口只依赖通用数学、Core VolumeRendering 和 RayStep 的几何运算。纹理、灯光、相机深度、层序和 RenderGraph 由调用方提供。

## 空间与射线

- `Volume_IsSkyDepth` 用调用方提供的容差判断远平面。`Volume_WorldPosition` 由屏幕 UV、设备深度、远平面内缩量和逆 VP 矩阵重建位置。深度由调用方采样，内缩量以设备深度计，传 0 保持原值。
- `Volume_PerspectiveRay` 从透视相机位置指向重建点。输出单位方向和以米计的 [0, 场景距离]。无效长度返回 false。正交相机需要另行构造逐像素起点。
- `Volume_CreateSpace` 接收世界空间中心、XYZ 完整尺寸（米）和局部到世界的单位四元数。中心对应 UVW 的 (0.5, 0.5, 0.5)。`Volume_LocalRay` 只对射线做刚性变换，方向应归一化。
- `Volume_BoxInterval` 返回原始近远距离。相机在盒内时保留负的近点。将原始区间与可见区间分别传给 `Volume_BeginMarch`，使场景深度只截断采样，不改变前方采样格。
- `Volume_BoxInterval` 的世界空间重载接收中心和完整尺寸。需要裁剪后的区间时用 `Volume_Overlap` 与射线的 distanceRange 求交。终点小于或等于起点时跳过积分。
- 封闭网格绘制双面，以 `Volume_ShellFace` 将米制距离写入零清屏的 RGB 浮点缓冲，逐通道 Max 混合。用 `Volume_ShellInterval` 解码。相机在壳内时入口为 0，非凸壳返回覆盖全部交点的单一区间，仍需在采样时判断内部密度。
- `Volume_UVW` 用于规则盒体。`Volume_GroundUVW` 将 Y 替换为离地高度除以层高。地面与采样点必须使用同一局部高度基准。贴地网格需要在观察点和光探针各自所在的地表位置查询地面，并使用雾场局部坐标采纹理。现有 `Volume_March` 专用于盒体，未绑定地表数据。

## 密度、光照与积分

1. `Volume_Sample` 使用局部 XZ 米制坐标和独立的 UVW，前者控制纹理频率，后者控制剖面与边缘。传入可循环的 2D 纹理，读取 R 通道。frequency 单位为周期/米。edgeFade 按半尺寸归一化，支持圆形、矩形、盒形和关闭。
2. scrollA.xy、scrollA.zw、scrollB.xy、scrollB.zw、scrollC 分别为五个频段的 UV 偏移。相邻频率倍率依次为 2.02、2.23、2.41、2.62。SSC 和 Mist 复用 `Mine.Rendering.VolumeScroll.Compute`，以双精度累计相位后取小数，默认速度倍率依次为 1、1.15、1.30、1.45、1.60。频段 i 的速度倍率为 1 + 0.15 × i × speedOffset，i 从 0 起算。可选的 `directionOffset` 默认为 0，非零时四个高频层在基础方向两侧交替偏转，先旋转速度再计算循环相位。
3. `Volume_ShapeSample` 先计算纹理值 × 高度剖面 + 状态增量，低于 Threshold 时归零，再限制到 [0,1] 并乘边缘权重。SSC 使用双侧 `Volume_HeightProfile`，Mist 使用指数 `Volume_HeightDecay` 和独立的地表裁剪。观察点和光探针都返回无量纲密度。
4. 每层预先调用 `Volume_PrepareLight`。主光与观察方向均用局部单位向量，颜色为线性值。lightDistance 和 softness 以米计，分别决定光探针偏移与消光长度。双色权重来自探针遮光，方向项叠加归一化 HG 与各向同性散射。
5. 每条射线以 `Volume_Empty()` 开始。按前后顺序调用各层 `Volume_March`，或在自定义循环中调用 `Volume_IntegrateSample`。光照探针的密度直接作为遮光输入。观察方向的光学厚度为 `density × stepLength / max(softness, 0.001)`。可同时传入另一层的颜色和本步光学厚度，两层颜色按光学厚度加权。纯解析段直接用 `Volume_IntegrateStep`。
6. `VolumeResult` 保存预乘散射 RGB 与透射率 T。最终颜色为 RGB + T × 背景。`_MistBufferTex.a` 保存 T，`_SSCCloudTexture.a` 保存覆盖率 1 − T。

## 步进与距离细节

- `Volume_BeginAdaptiveMarch` 接收正整数步数、屏幕 UV、层高和纹理频率。步长相对层高与纹理周期越短，采样越接近中点。步长大或步数少时增加 `Hash_Sine21` 抖动。显式指定偏移用 `Volume_BeginMarch`。
- 循环索引从 0 到 stepCount − 1。`Volume_TakeStep` 根据索引返回裁剪后的 `segment` 和段内采样距离。返回 false 时退出。积分一律使用 `segment.y - segment.x`，抖动不改变长度。SSC 保留原始包围盒步长，Mist 按裁剪后的可见区间分配全部步数。
- `Volume_DistanceLOD` 按相机到采样点的距离与纹理频率选取细节。0.4 个周期内保留四层细节，此后距离翻倍渐隐一层，至少保留首层细节。光探针沿用观察点的 LOD。
- `Volume_TextureDensity` 只对最高活动频段按 LOD 小数部分加权，受 tapCount 限制。结果已归一化。累加细节与基频的差值能使常量纹理在任意步数和 LOD 下保持原值。

## 纹理参数传递

`VolumeScroll.Compute` 将最后一层相位写入 scrollC.xy，将 1 − 2 × densityOffset 写入 scrollC.z。调用方分别赋给 `VolumeSamplingParams.scrollC` 和 `detailBias`。偏置为 0 时保留原频段权重。正值把基频权重转给高频，负值反向转移。首层细节未完整出现时按其有效权重渐变，只剩基频时仍能得到完整样本。相同 LOD 下，Density Offset不改变常量纹理的密度。

## 有限指数高度雾

`Volume_HeightLayer` 每条射线调用一次，输入世界空间射线、盒中心、正的完整尺寸、底部消光系数与垂直衰减系数。后两项单位均为每米。盒底以上 h 米处的消光系数为底部值乘以 exp(−h × 衰减系数)。消光系数为 0 时跳过求交。

`Volume_HeightOpticalDepth` 对同一射线的指定距离段与可见盒的交集做解析积分，返回无量纲光学厚度。可传入整条射线的 distanceRange 或单个步段。水平射线与零衰减使用均匀介质极限。

## Mist 接入

Mist 用 `Volume_LocalRay` 转到雾场的吸附中心。Mesh 在观察点和光照探针各自的位置采地表，再用 `Volume_GroundUVW` 计算离地高度。局部雾与全局雾重叠时，`Volume_HeightOpticalDepth` 计算全局盒和当前步段交集的光学厚度。全局独占区间继续整段解析积分。

运行 `unityctl script execute -f Assets/Mine/Special/HLSL/Validation~/VolumeChecks.cs` 可验证射线和壳体区间、指数高度雾、空间映射、纹理权重、阈值、遮光、Softness、双层叠加、Hash、连续 LOD、步段裁剪和均匀介质的 GPU 积分。
