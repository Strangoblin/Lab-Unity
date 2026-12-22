# SSVGI · 渲染网格顶点历史

[小屋场景](Demo/EmberfallCottage.unity) 中的 **SSVGI · Receiver history** 只绑定 **VGI · Courtyard** 的 MeshFilter。[Courtyard](Demo/Courtyard.asset) 是一件可见的静态石庭，地面、两侧石座、凹槽和曲面共用一个 MeshRenderer。其余模型提供遮挡、材质和屏幕光照输入。只有石庭接收顶点 GI。

每个导入后的渲染顶点对应每台相机的一个历史槽。场景网格含 1,464 个顶点、2,240 个三角形，顶点颜色通道为空。运行时不会改写 Mesh 或材质。四顶点平面只能表达四个位置的观测，增加反光细节需要在制作时调整布线。见 [Blender 制作工具设计](BlenderExport.md)。

## 在 Unity 中查看

1. 使用 [SSVGI_Pipeline](Demo/SSVGI_Pipeline.asset) 和 [SSVGI_Renderer](Demo/SSVGI_Renderer.asset) 打开小屋。Sampling Camera 留空时，同场景 Base Game 相机与当前场景的 Scene View 各自累积。
2. 场景默认 VertexGI、DiffuseGI、每帧更新、强度 2.65、时间常数 0.5 秒。ScreenCurrent、ScreenTemporal 与 BaseOnly 提供对照。Samples 显示预热进度，Age 显示距离上次观测的时间。KnownColors 供顶点模式检查左右颜色和三角形插值。
3. 更换接收面时，只需替换 Receiver 或其 sharedMesh。要求同场景、可读、具备法线、单个三角形子网格、baseVertex 为 0、可见的不透明 MeshRenderer。关闭静态合批，避免顶点变形、附加顶点流和改写索引的批处理。当前限定单实例，不联动 LODGroup。
4. 网格引用、顶点或索引数量、世界变换改变时重建。原地改写相同数量的位置、法线或索引后调用 `RefreshGeometry()`。隐藏或解绑接收器释放历史。相机离屏或普通遮挡只暂停相应顶点写入。

## 每帧数据流

- [VGIReceiverGeometry](VGIReceiverGeometry.cs) 按原顺序上传世界位置和逆转置法线，每顶点 32 B。共享几何约 45.75 KiB。[SSVGIManager](SSVGIManager.cs) 为每台参与相机另分配等大的历史缓冲，记录线性 HDR 均值、次数、首次及末次帧、时刻和置信度。
- [Gather](SSVGIGather.compute) 在屏幕时域处理前读取 DiffuseGI 的空间重建结果。一个线程处理一个顶点，先检查朝向和投影。边界处在 2×2 屏幕像素内取最近一个深度、切平面和法线匹配的样本。中心像素被明显更近的物体遮挡时直接跳过。有效黑色计入均值。前八次取算术均值，之后按更新间隔指数平滑。
- [SSGIVertexPass](SSGIVertexPass.cs) 在追踪之后以原网格、原变换、深度相等且不写深度的方式重绘。[共享顶点函数](SSVGIVertexHistory.hlsl) 按 `SV_VertexID` 读取历史。硬件插值 `(RGB × w, w)`，片元按权重归一化，零权重输出零。权重由预热和年龄决定，默认保留 1.5 秒后用 1 秒淡出。相同位置的硬边和 UV 拆点各自有槽位。
- [正式 SSGI](../../Shaders/PostProcess/SSGI/SSGI.md) 的 Vertex 使用加权顶点贡献，Hybrid 按有效权重混合 Screen 和 Vertex。纯 Screen 不需要接收器。两个入口共用采集和插值。小屋的预览 Renderer 与正式 SSGI Renderer 分开使用。

## 复现

Unity 6000.7.1f1、URP 17.7、Metal，编辑模式从仓库根执行。脚本在预览场景运行，结束后还原管线。只有验证脚本会临时构造对照网格并读回数据。

```sh
unityctl script execute -t 150 -f Assets/Mine/Scripts/SSVGIManager/Validation~/MeshVertexGI.cs
unityctl script execute -t 120 -f Assets/Mine/Scripts/SSVGIManager/Validation~/SSGIUpdateRate.cs
```

第一项输出 `tmp/sessions/<日期>-meshgi-<编号>/output/index.html`。该文件内嵌全部图片及数值，可单独打开或转发。默认显示完整画面，勾选“仅看间接光”可查看放大 6 倍的间接光。下拉框的“场景默认效果”对应 `courtyard.png`，取默认参数第 48 帧。

验收时将 `index.html` 单独放入空目录，确认左右图都可见，再检查网格选项、间接光、交换、分隔线和验证数值。`Validation~/MeshVertexGI.html` 是生成模板，仅分享生成后的文件。

密度对照采用 960×640、强度 1、固定 60 Hz、屏幕历史系数 0.85 和匹配的顶点时间常数 0.1026 秒。第 12 帧对照 ScreenCurrent 第 13–44 帧均值，后八次帧差测静止波动。参照图本身也有屏幕空间误差。

| 目标网格间距 | 已观测 / 全部槽位 | 接收面 RGB RMSE | 平地 | 凹槽区域 | 亮度帧差 RMS |
|---|---:|---:|---:|---:|---:|
| 0.15 m | 1,903 / 3,296 | 0.007096 | 0.006504 | 0.011013 | 0.001691 |
| 0.30 m | 818 / 1,464 | 0.007985 | 0.006554 | 0.013042 | 0.001604 |
| 0.50 m | 483 / 904 | 0.008528 | 0.007599 | 0.012997 | 0.001496 |
| 屏幕时域 | — | 0.006062 | 0.006024 | 0.007992 | 0.001869 |

默认采用 0.30 m，平地误差接近 0.15 m，槽位减少约 56%。曲面轮廓保留固定分段，局部间距随拓扑变化。凹槽误差高于平地，仍可见暗部偏亮。全部槽位包含背面和被遮挡的顶点，观测占比不能直接解释为画面覆盖率。第二项用正式 SSGI 的临时副本检查三种输出与四档更新策略、跳帧历史、Motion 输入及 Hybrid 回退。未测独立构建和 GPU 耗时。
