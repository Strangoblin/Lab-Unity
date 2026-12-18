# SurfaceMesh 静态小屋 P0

新增原始顶点页签，按源索引显示橙色顶点，原采样点页签改为重建采样点，按表面角点显示青绿色点。两者保持同一视角。六视图回归通过，见 `tmp/sessions/2026-12-18-surface-167d97ab/output/`。

基准 fb8b270。独立 [SurfaceMesh](../../../Assets/Mine/Scripts/SSVGIManager/SurfaceMesh/README.md) 位于 SSVGIManager 授权目录，命名空间 Mine.Surfaces，无 Manager 或 PCG 依赖。Tools → Surface Mesh → Emberfall Cottage 只读取小屋快照。当前阶段不更换 GI 接收器，不做 LOD。

- Unity 6000.3.14f1，Metal，Edit Mode。[回归](../../../Assets/Mine/Scripts/SSVGIManager/Validation~/SurfaceMeshCottage.cs) 通过。29 个启用实例，28 份共享模板，9,790 张三角形没有丢失，按实例汇总的 23,064 个源顶点生成 17,088 个表面点。3,737 条内部边，2,988 条重连边。开放、硬边、子网格、歧义各为 1,496、13,968、0、456 条未接通的半边。歧义均来自 Blush petals 和 Fern，分别 88 和 64 张三角形，每张均有位置重合且绕序相反的面。未跨双面连接。
- 1200×800 固定视角与预览材质，原网格与重建表面均覆盖 332,026 像素，RGBA8 差异为 0。PNG 在 `tmp/sessions/2026-12-18-surface-437f3569/output/`，窗口图在 `tmp/sessions/2026-12-18-surface-01/output/window-final.png`。仅为几何对照，未测性能或 GI 收益。既有 SSGIUpdateRate.cs 三种模式及四档频率、Motion 输入回归通过。
- 检查了拆点、退化面、同点接触、非流形、重合双面、硬边、多子网格和非零 baseVertex。精确位置匹配可能漏接有误差的接缝。几何独立、位置完全接触且法线连续的面可能误连。未验证动态几何。
