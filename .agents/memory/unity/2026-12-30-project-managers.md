# 项目数据管理面板

- Tools → Manager → [VGI Manager](../../../Assets/Mine/Scripts/SSVGIManager/Editor/VGIManagerWindow.cs) 按资产展开 VGIPointLayout 子资产。未打开的场景通过预览场景采集。模型与场景队列复用 StaticReceiverBake.FindExisting / Resolve。Update Receivers 仍按管理器收集全场景。Unbind 移除指定布局的所有接收者并重映射其余索引。Trash 对独立资产检查加载的管理器和 Assets 下场景、Prefab、.asset 直接依赖，需确认。打包数据只可解绑。[操作说明](../../../Assets/Mine/Scripts/SSVGIManager/README.md)
- Tools → Manager → [Renderer Manager](../../../Assets/Mine/Scripts/RendererManager/Editor/RendererManagerWindow.cs) 的 Apply to Active 忽略预设所存 Scene，不保存当前场景。沿用相机选择、Quality 和管线规则，缺少匹配配置时可能保存新增的档位或管线 Renderer。Renderer Profile 的 Set 沿用原指定场景和保存行为。RendererSetter 全系列已迁入 RendererManager，.meta 随迁，RendererManagerSettings 保留旧类型迁移信息。
- Unity 6000.7.1f1 编译、菜单和窗口截图通过。发送 DragPerform 实测两个包共 16 个布局，未加载 SSVGI 场景解析为 8 个唯一网格且全部复用。临时场景中 3 个物体去重为 2 份独立布局，复用、解绑重映射、重新绑定 GUID、在用拦截和关闭场景后的磁盘引用拦截通过。测试资产已清理。未执行真实删除确认，未验证自定义扩展名文件及间接字符串引用。
- PC 和 SSVGI 两组四项资产引用均可读。两组均在临时场景重复应用并回读相机 Renderer 和 Lighting，切换 SSVGI 后恢复原 Quality。原 MistDemo 未变脏，控制台无错误。未测试新增 Quality 档或修改存量管线。截图及单次验证脚本位于本机 tmp/sessions/2026-12-30-managers-e5d8/。
