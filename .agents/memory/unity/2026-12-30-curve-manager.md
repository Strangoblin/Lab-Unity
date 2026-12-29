# CurveManager 与曲线场景

- [使用说明](../../../Assets/Mine/Scripts/CurveManager/CurveManager.md) 和 [CurveShowcase](../../../Assets/Mine/Scripts/CurveManager/Demo/CurveShowcase.unity)。CurveGenerator 退至兼容层，保留 CurveAsset 与旧窗口类型，共用 CurveBake。新 CurveData 存局部点和层配置，物体驱动保存后解除场景依赖。
- 经确认移除 RenderScene 的 FishTest、Fish_mat、Fish 实现和 GizmoRender 活跃验证引用。恢复场景 Assets/_Recovery 中三份历史快照未动，仍指向退役资源。提交 c3d5bd0、acf8ead、44fb67b。
- Unity 编译、CurveChecks、SceneView 两笔拖动与 Esc 通过。Play 主相机 1440×810 取图，6 条曲线、405 个实例、55 个扫掠层。前后台切换时帧号停在 1，Play 单帧推进后确认物体位置误差为零，Interchange.asset 还原四条路径并保留移动前的点。未验证打包或跨平台。桥墩属独立布景。
- 保存 RenderScene 时 Unity 一并写出现场 SSC 参数。恢复 PC_Renderer.asset 原磁盘版本并还原编辑器未保存的 SSCFeature，EditorJsonUtility 全量回读一致。验证后恢复原 MistDemo 与 Play 启动设置。
