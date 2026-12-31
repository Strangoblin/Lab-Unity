# CurveManager 与曲线场景

## 实时手绘与生成器分离（6318a68）

- 当前 CurveData 只存曲线快照。CurveInstanceManager 和 CurveMeshManager 在 CurveManager 目录，分别使用独立配置，通过 CurveOutput 订阅曲线源。默认规则用于新笔画，覆盖按稳定 ID 绑定。原 64 个层已迁至 Demo/Profiles。后续实例整合尚未动到 InstanceManager。
- CurveShowcase 增加 04 Live Draw。编辑器在未推进 LateUpdate 时拖动可能只有辅助线，EditorApplication.update 合并消费源变化后，SceneView 鼠标拖动实测实例 57 → 186，钢轨 2，临时数据不入库。Esc 归零，整笔提交后撤销和重做 186 → 0 → 186。保留一条 41 点笔画。
- CurveChecks 通过。Play 重载后 7 条路径、591 个实例、57 个扫掠层。移动南侧匝道控制点仅重建 8 个扫掠层，实例重建 0。主相机 1440×810 已检查，未测大规模性能和打包。当前笔画按整条低精度采样，尚未做尾段增量。原 MistDemo 与 PC_Renderer 两处已存在改动内容未变。

## 初版（生成层归属已由上文更新）

- [使用说明](../../../Assets/Mine/Scripts/CurveManager/CurveManager.md) 和 [CurveShowcase](../../../Assets/Mine/Scripts/CurveManager/Demo/CurveShowcase.unity)。CurveGenerator 退至兼容层，保留 CurveAsset 与旧窗口类型，共用 CurveBake。新 CurveData 存局部点和层配置，物体驱动保存后解除场景依赖。
- 经确认移除 RenderScene 的 FishTest、Fish_mat、Fish 实现和 GizmoRender 活跃验证引用。恢复场景 Assets/_Recovery 中三份历史快照未动，仍指向退役资源。提交 c3d5bd0、acf8ead、44fb67b。
- Unity 编译、CurveChecks、SceneView 两笔拖动与 Esc 通过。Play 主相机 1440×810 取图，6 条曲线、405 个实例、55 个扫掠层。前后台切换时帧号停在 1，Play 单帧推进后确认物体位置误差为零，Interchange.asset 还原四条路径并保留移动前的点。未验证打包或跨平台。桥墩属独立布景。
- 保存 RenderScene 时 Unity 一并写出现场 SSC 参数。恢复 PC_Renderer.asset 原磁盘版本并还原编辑器未保存的 SSCFeature，EditorJsonUtility 全量回读一致。验证后恢复原 MistDemo 与 Play 启动设置。
