# SSVGI 正式烘焙器和 Editor 清理

## 烘焙流程

- [窗口](../../../Assets/Mine/Scripts/SSVGIManager/Editor/SurfaceBakeWindow.cs) 入口为 Tools → Baker → SSVGI Point Baker...。使用源 Mesh 的物体空间与名称。Bake 只生成临时布局，Load 读取独立布局并保留当前设置，Save 另存或确认后更新同源布局。覆盖用 CopySerialized 保留布局 GUID 与查询 Mesh fileID。窗口只释放自己拥有的临时对象。
- [BakeReceiver](../../../Assets/Mine/Scripts/SSVGIManager/Editor/SurfaceBakePipeline.cs) 支持未启用 Read/Write 的网格。手动默认启用场，自动绑定沿用无场 Chord、间距 0.18、三档和渐进表。共用 LOD 构建、查询网格与场景路径规则。
- Use Scene Path 按当前场景及源资产 GUID、局部 ID、依赖哈希生成路径。Update Receivers 优先复用对应独立布局，再查找与网格打包的布局，最后自动烘焙。已有绑定仅在引用该布局时由 Refresh Managers 刷新。详见 [README](../../../Assets/Mine/Scripts/SSVGIManager/README.md#gi-点烘焙流程)。

## Editor 范围

- 移除 Demo 专用烘焙、逐档写回和评估菜单。保留通用 SurfaceEvaluator、离线场生成、绘制诊断与 Unity 不导入的 Validation~ 脚本。IK 教程右键菜单与演示组件添加入口已清理。交互探针只在播放时移动。保留场景引用、运行时组件和生产地面笔刷。
- 经用户确认，已将 SurfaceEvaluationReport.cs、SurfaceReport.html、仅包含 SSCMountCheck.cs 和 ExteriorMappingValidator.cs 的两个 Editor 目录及对应 meta 移入项目废纸篓。恢复编号为 `20261228-185532-bfc5be`。Assets、Packages 和 ProjectSettings 中无旧类型、菜单或 GUID 引用。

## 验证

Unity 6000.7.1f1 Metal 编译通过。TypeCache 查得 6 个 Baker 菜单，旧菜单和三项测试类型均未加载。菜单打开和窗口截图正常。临时资产验证保存、加载、重导入后引用不变，场景路径优先复用、不可读源网格、错误路径、其他源和类型拒绝均通过。原生拖放和确认框未手动点击。临时资产已移入项目废纸篓。

同步远端 unity6 至 cf5644de 后重新编译并运行 CheckBakePipeline、CheckEvaluator、CheckStaticSetup、CheckStaticGI、CheckSSGIIntegration、CheckLodRuntime、SurfacePoints，均通过。11 张基准 PNG 与上一轮逐字节相同。10 个接收者包围盒匹配，场景未变脏，控制台无错误。VGI 集成与烘焙器见 20e6f58e，其他 Editor 清理见 1c6ed84f。验证证据保存在本机 `tmp/sessions/2026-12-28-ssvgi-baker/output/`。
