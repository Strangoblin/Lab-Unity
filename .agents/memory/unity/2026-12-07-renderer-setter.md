# Renderer Setter 场景配置

- `Tools → Rendering → Renderer Setter` 接收四项资产，在同一个按钮中完成场景、渲染器、管线和光照配置。源码为 `Assets/Mine/Scripts/RendererSetter/Editor/RendererSetter.cs`。
- URP Renderer Data 通过管线 Renderer List 的索引绑定给场景的唯一 Base Camera 或唯一 `MainCamera`。Renderer Data 缺失时追加到选定的管线列表末尾，其他索引保留。Lighting Settings 绑定到指定场景。
- URP Asset 通过当前或已匹配的 Quality 档生效。缺少匹配档时复制当前档并追加，保留已有的平台默认档索引。管线选择属于项目 Quality，Camera 与 Lighting Settings 属于场景。
- PC 的常用组合为 `Assets/Settings/PC_Renderer.asset`、`PC_RPAsset.asset` 和 `PCF.lighting`。月下小屋可选同一个 Renderer，配 `CottageAPV_URP.asset` 和 `CottageLightingSettings.lighting`。
- 已在 Unity 6000.3 中验证 PC 组合、追加 Renderer、创建和复用 Quality 档、关着的场景保存重开及辅助相机配置保留。用户已加载且有未保存编辑的场景在设置后保留待保存状态。工具直接指定 Lighting Settings，烘焙依旧从 Lighting 窗口发起。
