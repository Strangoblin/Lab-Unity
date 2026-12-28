# SSVGI GI 点烘焙流程与基础生成恢复

从提交 `91af38b^` 恢复历史 Editor 生成器：[SurfacePointBaker.cs](../../../Assets/Mine/Scripts/SSVGIManager/Editor/SurfacePointBaker.cs)、[DirectSampling.cs](../../../Assets/Mine/Scripts/SSVGIManager/Editor/DirectSampling.cs)、[TopologySampling.cs](../../../Assets/Mine/Scripts/SSVGIManager/Editor/TopologySampling.cs)、[SelfTransfer.cs](../../../Assets/Mine/Scripts/SSVGIManager/Editor/SelfTransfer.cs)。当前 Demo 资产、场景和运行时未改。

新增 [SurfacePointBakerFields.cs](../../../Assets/Mine/Scripts/SSVGIManager/Editor/SurfacePointBakerFields.cs)（Chord 多片基础生成、候选场、加权 FPS、拓扑候选表、网格重建）、[SurfaceBakePipeline.cs](../../../Assets/Mine/Scripts/SSVGIManager/Editor/SurfaceBakePipeline.cs)（Bake / Evaluate / Save / RefreshSceneManagers / Describe）、[SurfaceBakeWindow.cs](../../../Assets/Mine/Scripts/SSVGIManager/Editor/SurfaceBakeWindow.cs)（Tools → SSVGI → Bake Point Layout...）和 [README](../../../Assets/Mine/Scripts/SSVGIManager/README.md) 流程说明。`SurfacePointBaker.Face` 增加源三角形索引。

- **基础生成**：Chord 支持多平滑片固定预算（按面积分配）和候选表沿边图 `Support.Route` 可达性过滤，`budget=0` 按 spacing 停止；Geodesic / Weighted / Direct 保留历史实现与单平滑片固定预算限制。
- **场处理**：保持总点数和每片点数，几何变化场（面法线角 / 质心距）、SH9 自遮挡变化场（相邻面质心传输差）与评估器场（SurfaceEvaluator 逐样本误差、offset、peak、effective 汇总到源三角形）归一化并以 0..4 均值倍率限幅；加权 FPS 重采样，`passes` 可配。评估器仍只读布局，默认 Balanced。
- **网格烘焙**：重建单 triangle 子网格、位置/法线/TEXCOORD3 与候选表；Save 新建资产或按同名布局/同 Mesh 原地替换（保留场景引用），原地更新后需 RefreshGeometry，不保存场景。仍只保留位置、法线、UV3，不复制 UV0/切线/顶点色。

## 验证

Unity 6000.7.1f1 编译通过；`Validation~/CheckBakePipeline.cs` 通过：Plane A 关闭全部场时与基础布局逐点一致、Fold 136 点场处理改变点位且无空洞、Left 多片 938 点与 6 patches 覆盖。临时资产保存/重新加载 `isReadable` 且可重新评估，`replaceExisting` 原地替换保持主对象，测试资产已删除。旧 Geodesic / Weighted / Direct 在 Fold 64 点运行通过。未运行 GPU 画面回归。

## 边界

场是离线先验，不保证未知真实光照下改善；固定测试信号与低采样率会使每面指标有方差。加权 FPS 在片内仍使用弦距离；Direct 旧残差仍按 Wendland C2；评估器场 `evaluationMean` 为归一化均值。旧网格、多子网格、UV0/切线复制和运行时 LOD 未扩展。

## SSVGI 场景整场烘焙对比

按当前场景 8 个网格（10 个接收实例）烘焙，Chord spacing 0.18、radius 0.333，单平滑片沿用既有 64/136/104/64 预算，多平滑片用 spacing 模式；场处理默认权重 0.35/0.25/0.4、passes 1、评估器 2048/64。输出 `Demo/SSVGI_Baked.asset`（未改现有 Demo 资产与场景）；逐网格对比见 `tmp/sessions/2026-12-24-ssvgi-bake-pipeline/output/comparison.txt`，报告见 `tmp/sessions/2026-12-24-ssvgi-offline-bc69b43e6c484ef79301eca102abd444/output/index.html`，现有布局报告 `...-4b54f7509d394a8399104e022bdf0003/...`。

- Amber/Back/Floor/Left 的 Chord 基础生成与现有固定布局在 8192×256 Balanced 下指标逐项一致（点数与 spacing 结果 140/1328/2076/938 也一致）。
- Fold/Wave/Plane A/B 的新基础 Chord 已优于现有布局：如 Fold 偏移 25.85→21.27 mm、dominant 2.12%→1.14%，Wave 30.28→23.93 mm、5.47%→1.42%，Plane A/B 16.0→11.0/10.5 mm。25% 缺测下 Fold/Wave 无有效点从 53/28 降至 1/0。
- 默认场处理后 8 网格均值（0%）：ramp 0.00564→0.00550 略好，offset 12.89→13.11 mm、peak 0.4692→0.4710、dominant 1.82%→2.36%、sh 0.0274→0.0293 略差；Fold/Wave/Floor 的 ramp 改善，其余多面略退化。25% 缺测下无有效点总数 22→67，场加权使分布更集中、随机缺测鲁棒性下降。默认权重仍是实验初值，下一步需降低评估器权重/平滑评估场并加入覆盖约束。

## 写回 Demo 资产

用户确认“直接全部替换”后，将 `SSVGI_Baked.asset` 的 8 份布局数组与 8 个 Mesh 数据原地复制到 `Demo/SSVGI.asset`，保留原对象引用、GUID、材质与场景引用；未调用 SaveScene，调用 `RefreshSceneManagers` 后 10 个 receiver 全部匹配。重新加载校验 8/8 布局与 Mesh 一致，Plane A/Fold 评估值与 `SSVGI_Baked.asset` 对应结果一致。`CheckEvaluator.cs` 中 Plane A/B 的旧期望常数同步为当前布局值并重新通过，`CheckBakePipeline.cs` 通过。`SSVGI_Baked.asset` 保留作备份；恢复原固定布局可用 `git checkout -- Assets/Mine/Scripts/SSVGIManager/Demo/SSVGI.asset`。
