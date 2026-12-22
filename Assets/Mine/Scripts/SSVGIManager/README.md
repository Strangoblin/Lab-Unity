# Screen Space Vertex GI

VGI 只从 `.vgi` 资产读取接收顶点。每个顶点带局部位置、单位法线和最高保留 LOD。Unity 将顶点变换到世界空间，从当前帧屏幕空间漫反射信号采集光照，每台相机独立累积历史。可见模型提供表面和深度，关闭 Mesh Read/Write 也能使用。

## 资产绑定

打开 [EmberfallCottage](Demo/EmberfallCottage.unity)，选择 `SSVGI_Pipeline` Quality 档。若本机尚未配置，使用 **Tools → Renderer Setter**，选中该场景、[Renderer](Demo/SSVGI_Renderer.asset)、[Pipeline](Demo/SSVGI_Pipeline.asset) 和 [Lighting](Demo/SSVGI_Lighting.lighting)，点击 **Set Scene Renderer**。

选中场景的 **SSVGI · Receiver history**。在 **VGI Assets → Probe Bindings** 中每个实例填一行。Filter 引用场景 MeshFilter，Layout 引用导入的 `.vgi`。资产可以复用，光照历史按实例分开。

| 手作资产 | 实例 | 每份顶点数 | 实例数 |
|---|---|---:|---:|
| [Terrace](Demo/Terrace.vgi) | A 细分地面、B 双三角形地面 | 525 | 2 |
| [Plaster](Demo/Plaster.vgi) | C 立面 | 528 | 1 |
| [Slab](Demo/Slab.vgi) | 西、东石板 | 9 | 2 |

- **Probe Lod** 选择文件已定义的顶点子集。0、1、2 档分别激活 1596、432、108 个顶点。切换档位保留完整历史并在下一帧观测。
- **Sampling Camera** 留空时，同场景的 Base Game 相机和活动场景的 Scene View 各自观测。编辑态需要视图实际重绘。
- **Display** 使用 Vertex GI 查看间接光。Samples 和 Age 查看样本数和年龄。Known Colors 以世界 X 轴分色检查实例。Base Only、Screen Current 和 Screen Temporal 用于对照基础色与屏幕信号。
- **Vertex Update Rate** 控制光照观测频率。前八次逐帧预热，此后可每帧、每两帧或每四帧更新。小屋使用每四帧，跳过期间按已有历史显示。

## 数据流

[导入器](Editor/VGIProbeImporter.cs) 校验显式顶点并序列化为 [VGIProbeAsset](VGIProbeAsset.cs)。资产间距决定插值范围，调整顶点或间距需要更新文件。格式与手作样本见 [Blender 导出工具设计](BlenderExport.md)。

[VGIReceiverGeometry](VGIReceiverGeometry.cs) 只接收显式绑定的同场景单子网格三角面 MeshRenderer。每个实例允许一次绑定，重复、缺失、禁用、静态合批、包围盒不匹配、非等比缩放或剪切会使该实例不参与。其他有效实例继续工作。清空绑定时释放顶点与历史缓冲。资产内容、绑定、变换或可用性变化会重建整批空间数据，并清空各相机的历史。

[SSVGIProbeGeometry](SSVGIProbeGeometry.cs) 按粗档优先排列世界顶点并创建邻域索引。每个 GPU 顶点 32 B，每相机历史另占 32 B。每档索引按需分配，共用最大世界支持半径划格，片元按各自的间距、方向、双侧切平面及观测有效性插值。有效黑色参与计算，缺测点不参与。

[Gather](SSVGIGather.compute) 每个线程观测一个资产顶点，按层、视锥、深度和法线拒绝不可见样本。[正式 SSGI](../../Shaders/PostProcess/SSGI/SSGI.md#漫反射输出与运动矢量) 与小屋共用顶点采集和插值。Vertex 仅输出有效接收面贡献，缺少资产时贡献为零。Hybrid 对缺失信号使用 Screen 回退。屏幕追踪和全分辨率 Resolve 仍然存在，无法恢复离屏光源，极近的平行表面仍可能串色。

## 验证

在 Edit Mode 执行以下命令。第一项输出交互对照页，第二项使用正式 Renderer 的内存副本。

```sh
unityctl script execute -t 100 -f Assets/Mine/Scripts/SSVGIManager/Validation~/SurfaceProbeGI.cs
unityctl script execute -t 100 -f Assets/Mine/Scripts/SSVGIManager/Validation~/SSGIUpdateRate.cs
```

Unity 6000.7.1f1、URP 17.7、Metal，960 × 640。第 12 次观测与同机位第 13 至 44 帧屏幕信号均值比较，表中为线性 RGB RMSE，衡量屏幕重建误差。

| 资产 LOD | 已观测 / 激活 | 地面 A | 地面 B | 立面 C |
|---|---:|---:|---:|---:|
| 0 | 968 / 1596 | 0.004526 | 0.006521 | 0.008279 |
| 1 | 248 / 432 | 0.004796 | 0.006524 | 0.016600 |
| 2 | 64 / 108 | 0.004773 | 0.006709 | 0.013198 |

用例覆盖单顶点替换、缺少及重复绑定、不可读 Mesh、换档、相机隔离、实例移动、非法文件和共享资产。正式 SSGI 验证 Screen、Vertex、Hybrid 各四个频率设置及 Motion 请求、跳帧、合成与空绑定回退。
