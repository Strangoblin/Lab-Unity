# VGI 离线探针布局

GitHub unity6 基准 7ef3dfc，本地起点 0837d4c。几何拆分 add7317，资产导入 09cb958，接入与回归 bc84546。[入口](../../../Assets/Mine/Scripts/SSVGIManager/README.md) · [Blender 设计](../../../Assets/Mine/Scripts/SSVGIManager/BlenderExport.md)。

- 小屋切换为 AuthoredProbes。四个源 Mesh 绑定三份手写 .vgi，五个实例共 1596 点。旧枚举值不变。VGIReceiverGeometry 管登记与 GPU 几何，SSVGIManager 管相机历史。局部模板以 Mesh 引用绑定，导入内容变化和接收配置变化触发重建。Lab-B 未操作。
- Unity 6000.7.1f1，URP 17.7，Metal。几何抽取前后 SurfaceProbeGI 原有 16 张 PNG 相同。最终以 tmp/sessions/2026-12-22-probegi-790643e0/output/index.html 对照 d791a007 基线，旧输出每图最多一个像素不同（左下原点 113,247，合成最大通道差 34/255，含屏幕参考，成因未定）。960×640 双三角形地面 RGB RMSE 原顶点 0.020583，均布和手作均 0.006521。非法输入、绑定清空恢复、重复绑定、关闭可读、实例隔离与 LOD 1596/432/108 通过。移除绑定的负例有预期警告。
- 正式 SSGIUpdateRate 48 组通过，手作 Hybrid 匹配 7121 个 Vertex 亮像素及 26206 个 Screen 回退像素。StaticVGI 在 tmp/sessions/2026-12-22-static-vgi-31fca4b1/output/ 验证驻留、回收和跳帧，两组极远正交亮区分母为零，不能证明该视角画质。SurfaceMeshCottage 回归通过。
- Play 里 Game 视图未激活时曾无主相机历史。激活后 648×384，第 77 帧读回 1596 槽位、973 个已观测、最大 25 次。退出 Play 后场景 clean。未验证独立构建、GPU 耗时和真实 Blender 导出。保留原有未提交的两个 Pipeline 变更、macOS 升级记录与 error.log。
