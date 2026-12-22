# VGI 离线探针布局

> 历史记录。用户更正设计来源后，该路径已移除。当前实现见 [单网格 VGI](2026-12-22-vgi-native.md)。

## 历史版本 · 9085c90

用户确认移除旧实现。只使用显式 .vgi 顶点，单一 Probe Bindings 列表逐实例配对 MeshFilter 和资产，LOD 来自文件。无绑定无顶点。删除清单含 SurfaceMesh、静态驻留及对应验证，撤回点 aecb148。小屋可见模型和材质保持原样。Blender 设计已同步，Lab-B 未操作。

- Unity 6000.7.1f1、URP 17.7、Metal，验证页 tmp/sessions/2026-12-22-probegi-fb61d460/output/index.html。LOD 0/1/2 激活 1596/432/108，分别观测到 968/248/64。单顶点换入后为 1 槽，无绑定为 0，双石板共用模板的已知颜色独立。关闭 Read/Write、错绑、跳帧和多相机通过。
- Compute 只保留 Gather，零编译消息。正式接收 Shader 1 Pass，小屋 4 Pass，均无错误。正式 SSGI 三种输出、四种更新档共 12 组通过。Play 648×384 第 22 个相机帧读回 1596 槽、973 个已观测。未测独立构建及 GPU 耗时。
- [当前网格说明](../../../Assets/Mine/Scripts/SSVGIManager/README.md) · [当前网格制作设计](../../../Assets/Mine/Scripts/SSVGIManager/BlenderExport.md)。

## 历史阶段 · 已被上述实现取代

GitHub unity6 基准 7ef3dfc，本地起点 0837d4c。几何拆分 add7317，资产导入 09cb958，接入与回归 bc84546。[入口](../../../Assets/Mine/Scripts/SSVGIManager/README.md) · [Blender 设计](../../../Assets/Mine/Scripts/SSVGIManager/BlenderExport.md)。

- 小屋切换为 AuthoredProbes。四个源 Mesh 绑定三份手写 .vgi，五个实例共 1596 点。旧枚举值不变。VGIReceiverGeometry 管登记与 GPU 几何，SSVGIManager 管相机历史。局部模板以 Mesh 引用绑定，导入内容变化和接收配置变化触发重建。Lab-B 未操作。
- Unity 6000.7.1f1，URP 17.7，Metal。几何抽取前后 SurfaceProbeGI 原有 16 张 PNG 相同。最终以 tmp/sessions/2026-12-22-probegi-790643e0/output/index.html 对照 d791a007 基线，旧输出每图最多一个像素不同（左下原点 113,247，合成最大通道差 34/255，含屏幕参考，成因未定）。960×640 双三角形地面 RGB RMSE 原顶点 0.020583，均布和手作均 0.006521。非法输入、绑定清空恢复、重复绑定、关闭可读、实例隔离与 LOD 1596/432/108 通过。移除绑定的负例有预期警告。
- 正式 SSGIUpdateRate 48 组通过，手作 Hybrid 匹配 7121 个 Vertex 亮像素及 26206 个 Screen 回退像素。StaticVGI 在 tmp/sessions/2026-12-22-static-vgi-31fca4b1/output/ 验证驻留、回收和跳帧，两组极远正交亮区分母为零，不能证明该视角画质。SurfaceMeshCottage 回归通过。
- Play 里 Game 视图未激活时曾无主相机历史。激活后 648×384，第 77 帧读回 1596 槽位、973 个已观测、最大 25 次。退出 Play 后场景 clean。未验证独立构建、GPU 耗时和真实 Blender 导出。保留原有未提交的两个 Pipeline 变更、macOS 升级记录与 error.log。
