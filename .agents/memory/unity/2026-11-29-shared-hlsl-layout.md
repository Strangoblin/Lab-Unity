# 共享 HLSL 分组

- `Assets/Mine/Special/HLSL/` 的 28 个库按七批迁移到 `UniversalRendering`、`ImageProcessing`、`ScreenSpace`、`Math` 与 `ShaderGraph`。根目录同名 HLSL 直接引入同组所有成员。聚合头补齐所需的 URP 声明。ImageProcessing 先引入 Blur 依赖的 Hash。
- 主光统一为 `LightFunction_GetMainLight`，沿用 GrassWind、BoidInstance 和 TerrainSurface 的阴影距离淡出。PBRToon、Water 及共享 Shader Graph 主光节点统一采用该策略。Shader Graph 的 `MainLight_float` 和 `MainLight_half` 作为节点适配接口转发，移除了引用扫描中未使用的额外光和高光节点实现。NPRFunction 既有的排序修改随文件移动并保留在工作区。
- HLSL 的项目资源根继续指向 `Assets/Mine/Special/HLSL`。活跃调用、验证载体、计时输入和 Hash/Blur 资源路径已迁移。SSC 验证入口在编译历史素材的副本时映射 include。原始 SSC 及 Hash 快照保留。
- Direct3D 12 上 39 个 Shader 共 105 个不同 Pass、PCSS Compute 和 MainLight 子图完成导入与编译检查。五个聚合入口单独及一起编译通过，另检查了主光阴影变体、Shader Graph 预览宏和 GBuffer 八面体宏。屏幕追踪回归 39 组通过并检出故障注入。ScreenWarp 752 组通过。
- 屏幕空间阴影使用恒定 0.25 遮挡率，GPU 回读近、中、远三个距离分别为 0.25、0.625、1.0，与草原实现相同。旧实时查询的三个值均为 0.25。场景画面与 Metal 尚未比对。
- Hash include 顺序覆盖 18 个入口。19 个源码合同与迁移前结果一致，SSC、SSL 及 SpecularGI 的历史漂移仍会触发检查。Windows 未安装完整 Hash CPU/SPIR-V 验证的编译器依赖。本次 GPU 检查仅覆盖 Direct3D 12。报告位于 `tmp/sessions/2026-11-29-hlsl-library-layout/output/`。
