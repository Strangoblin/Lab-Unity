# SSVGI · 固定表面点验证

用 [SSVGI 场景](Demo/SSVGI.unity) 观察物体空间 GI 点如何接收屏幕漫反射信号，以及片元如何重建光照。通过 RendererSetter 的 SSVGI 配置选择 [Pipeline](Demo/SSVGI_Pipeline.asset)、[Renderer](Demo/SSVGI_Renderer.asset) 和 [Lighting](Demo/SSVGI_Lighting.lighting)。

房间、两块发光面板和四块测试面都接收 GI。相机从左至右看到平面 A、带 20 cm 狭缝的折面、波面、平面 B。两个平面尺寸相同、三角划分不同。测试面分别有 64、136、104、64 个独立 GI 点。墙和灯板复用资产，每个实例维护自己的历史。

## 查看效果

选中 VGI，在 Display 中切换视图。Sampling Camera 留空时，当前场景的 Scene View 和 Base Game 相机分别累积历史。

| Display | 观察内容 |
|---|---|
| Vertex GI | 在基础光照上叠加重建的漫反射，强度由 Intensity 控制 |
| Base Only | 关闭 SSVGI 贡献 |
| Vertex Distribution | 青色为有观测的 GI 点，橙色为缺测或过期的点。可调整 Vertex Radius |
| Screen Input | 当前帧进入 Gather 的屏幕漫反射信号 |
| Frag Output | 未乘场景强度的重建结果 |

## 固定数据与运行时

- [SSVGI.asset](Demo/SSVGI.asset) 合并了 8 个带查询坐标的 Mesh、8 份 [VGIPointLayout](VGIPointLayout.cs) 和 3 个材质。位置、法线、半径与候选表固定，场景不生成点。10 个 MeshFilter 共用 4,850 个局部点，每台相机为各实例分配共 5,928 个历史槽。
- [几何上传](VGIReceiverGeometry.cs) 按 Mesh 关联点位布局。SSVGI 跳过无布局的接收器。独立的 SSGI Vertex / Hybrid Renderer 仍使用共享的原网格接口。更换 Mesh 会自动刷新，原地修改资产后调用 RefreshGeometry。
- [Gather](SSVGIGather.compute) 按相机投影、深度、切平面与法线匹配采样位置，保留离屏或遮挡点的历史。前 8 次有效观测求均值，随后指数平滑。过期点按 Hold Seconds、Stale Fade Seconds 衰减。
- [表面重绘](SSVGISurface.shader) 深度相等时执行 [片元查询](SSVGIPointQuery.hlsl)。TEXCOORD3 记录原三角形重心坐标、表偏移与单元划分数。查表后按局部距离剔除半径外的点。半径为 0.333 m，令 q 为距离除以半径，Wendland C2 权重为 (1−q)⁴(4q+1)。归一化排除缺测点，保留预热与过期衰减。静态布局按原始尺寸使用，未验证非均匀缩放。
- 保持网格、点位、相机和光源不变，便于单独研究查询效率、插值误差与斑纹。当前目录只维护固定基准和运行时，未提供重新烘焙点位的入口。

## 复测

```sh
unityctl script execute -t 120 -f Assets/Mine/Scripts/SSVGIManager/Validation~/SurfacePoints.cs
```

[验证脚本](Validation~/SurfacePoints.cs) 在独立预览场景中以 1080 × 720 渲染，输出带内嵌图片的 HTML。输入取前八帧均值，片元取第八帧历史，误差由线性 HDR 回读计算。输入和输出 PNG 显示增益为 3 倍，差值为 6 倍。另检查移除一项布局后是否只减少对应点数。

- 几何空洞表示半径内没有点。观测缺失表示半径内没有有效历史。候选数为片元查询表长度。
- 有效贡献点数为 (Σw)² / Σ(w²)，w 包括几何权重和历史有效度。该值衡量权重是否集中，不能直接判断视觉质量或 GPU 耗时。报告分别统计全场和四块测试面。
- 无噪声测试在 CPU 读取两个平面的原始候选表，给每个点赋予从左至右 0 到 1 的线性值，以片元同款核重建。所有点均有效。误差图红色偏高，蓝色偏低，另统计距离边界超过一个支持半径的内部误差。此测试独立于相机、光照、屏幕噪声和历史。
