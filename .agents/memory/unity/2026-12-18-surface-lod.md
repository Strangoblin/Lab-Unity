# 静态小屋均布预处理与嵌套 LOD

基准 f085c3b，先提交均布 1a217e6，再接入分级预览。[实现与用法](../../../Assets/Mine/Scripts/SSVGIManager/SurfaceMesh/README.md)。仅静态小屋原型，不改 SSGI、场景和现有 Renderer 配置。用户暂不要求薄面透光或正反面配对。

- Unity 6000.3.14f1，Metal，Edit Mode。SurfaceMeshCottage.cs 验证预处理重现性、非均匀缩放、点的面归属、三级数量与两块同尺寸地面位置一致、迟滞与绘制。世界间距 0.2 时，A/B 各 525、143、42 点。Deep slate 293、76、21 点。整屋 19,015、4,818、1,245 点。0.2 是预览参数，不是性能最优结论。原有 SSGIUpdateRate.cs 12 组与 Motion 回归通过。
- `tmp/sessions/2026-12-18-surface-37a6925a/output/` 为固定 1200×800 对照。窗口自动缩放从 LOD 0 到 2 再回到 0，起止截图字节相同，见 `tmp/sessions/2026-12-18-surface-01/output/lod-*.png`。
- 探针设想仅做几何估算。用 `tmp/sessions/2026-12-18-surface-01/staging/ProbeCoverage.cs` 统计无点面片内每张三角形的重心，以面积加权。LOD 0 无点面片面积 14.72，半径 0.2 有邻点 14.58，要求面法线点积至少 0.8 后为 6.66，进一步要求双方沿法线方向的距离均低于 0.04 后为 4.70。0.2 边长的世界格有 13,572 个非空格。没有检查遮挡或误差，不能据此认定可以共享。下一步可比较方向性探针与表面点，区分观测位置和缓存位置，保留可见性约束。
