# Mist 单层障碍与局部高度

`401a15d` 将 Base Thickness 移到 Volume。Mesh 沿用地面与基础厚度，AABB 以 Anchor 为中心，完整高度取 Base Thickness 与 Size.y 的较小值。调试、步进、光照探针和 Mesh 缺失时的 AABB 回退使用对应高度。Size.y 保留为捕获与裁剪跨度。

[MistGroundHeightCapturePass](../../../Assets/Mine/Scripts/FieldManager/Mist/MistGroundHeightCapturePass.cs) 用同一次正交相机剔除，按 Ground Layer Mask 和补集分开渲染地面与障碍顶高，各自有独立深度。`_MistObstacleHeightTex` 是世界 Y 的 RFloat。当前场景地面层为 3，实测石墙顶 10 m，桥面 7.5 m，桥下地面 2.89 m。按用户要求将桥下视为实心，未引入障碍专用层或净空捕获。不写深度的材质可能缺失。移动域、改变地面图层或 `MarkGroundDirty()` 时更新，厚度变化无需重拍。域内移动物体需主动标脏。

`e34fd53` 在 `MistField.compute` 中用高度超出雾底的比例计算通行率。散度图扩为 ARGBHalf，R 存含基础风的通量散度，GB 存东、北面开度，A 存当前列开度。压力迭代将被挡邻居的压力向本格压力插值，投影封闭面归零。渲染按障碍高度截去局部雾，达到一个有效厚度完全封闭。Global Fog 独立。Debug → Obstacle 橙色表示阻挡。

Unity 编辑模式 D3D12，`PlanarFlowCheck.cs` 验证 Mesh 的 1824 个与 AABB 的 1048 个封闭面法向速度为零，侧向速度非零，半高列保留上部雾，全阻挡列无局部雾。`MeshShellCheck.cs` 验证两种厚度响应、回退、矩形范围和释放。记录在 `tmp/sessions/2026-12-27-mist-obstacle/output/compare.html`、`tmp/sessions/2026-12-27-mist-flow-69efad77/output/result.txt` 和 `tmp/sessions/2026-12-27-mist-panel/visual-20261227-110834/metadata.txt`。未改场景、预制体与渲染配置。

## Planar Flow 下的 Obstacle

`75687f4` 将障碍图交给 `MistFieldProvider.Flow.cs` 管理。仅当 Local Fog 与 Planar Flow 开启且 Obstacle 大于 0 时分配。滑块范围 0–1，默认 1。流场阻挡率乘 Obstacle，障碍内的局部雾密度乘 `1 − Obstacle`。归零时只捕获地面，释放障碍图，跳过障碍采样、通量加权与裁剪，保留流场历史。再次启用时补采一次，非零值之间调整无需重拍。关闭 Planar Flow 同时关闭障碍。

Unity 编译和 D3D12 编辑模式测试通过。Mesh、AABB 在 0 下与无障碍基准逐像素一致，0.5 下验证每列通行率，1 下验证高障碍全封闭。验证了单独捕获地面、再次启用、坡度驱动、关流场释放和五个渲染 Pass。输出见 `tmp/sessions/2026-12-27-mist-obstacle-control/output/compare.html`、`tmp/sessions/2026-12-27-mist-flow-806ad956/output/result.txt`、`tmp/sessions/2026-12-27-mist-panel/visual-20261227-112545/metadata.txt`。测试后设置恢复，既有四个用户改动文件哈希不变。
