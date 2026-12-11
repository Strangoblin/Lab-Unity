# Renderer Setter 配置存取

- `Tools → Renderer Setter` 沿用 `NormalSmootherWindow` 的设置、路径浏览和同行按钮布局，按钮顺序为 `Set / Load / Save`。默认 `Path` 为 `Assets/Mine/Scripts/RendererSetter/RendererSettings.asset`。
- 配置是 Editor-only 的 `RendererSetterSettings` ScriptableObject，保存 Scene、Renderer、URP Pipeline 与 Lighting Settings 资产引用。Load 回填窗口。保存到已有同类型资产需确认，原位更新保留 GUID。路径冲突时拒绝覆盖其他类型的资产。
- Set 继续调用现有 `RendererSetter.Apply`，该方法及内部流程与本轮基线逐字节一致。
- 已在 Unity 6000.3.14f1 / URP 17.3.0 的独立项目编译并验证四项引用由磁盘往返，Load 保留场景 Lighting 与当前 Quality，Set 保存的相机 Renderer 和 Lighting 能在重开场景后读回。另验证新建父目录、路径规范化、非法路径、类型冲突、加载缺失文件，以及覆盖保存后的 GUID。批处理以代码验证覆写，窗口布局与覆盖确认框未做手动操作。
