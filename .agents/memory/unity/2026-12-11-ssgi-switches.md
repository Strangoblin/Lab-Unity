# 2026-12-11 SSGI Switches 参数组

- `SSGIControls.cs` 中的 `SSGIBranchControls` 保存 Diffuse Depth Input、Specular Depth Input、Diffuse Color Output 和两份顶点资源。统一入口从 `settings.switches` 读取。默认 Inspector 提供一个 Switches 子面板。
- PC Renderer YAML 已迁移。旧资产由 `FormerlySerializedAs` 读取平铺字段，反序列化时迁入新组并清除旧值。只在发现旧版选项值时读取旧资源字段，避免空的旧资源字段盖掉已保存的新组引用。
- Unity 实际编译通过。使用 PC Renderer 和旧格式副本验证默认值、非默认分支、两份 Shader 资源及改动后保存和强制重导入。默认 Inspector 已生效。证据见 `tmp/sessions/2026-12-11-ssgi-switches/output/serialization.json`。
