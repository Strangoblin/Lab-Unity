# 2026-12-10 独立 SSGI

- **入口和时机**。`SSGI (Diffuse GI)` 在天空盒之后、URP 背景色拷贝之前调度漫反射，透明物体随后绘制。Renderer Feature 的两个独立选项是 Depth Input（Opaque / Include Transparent Depth）和 Output（Screen / Vertex）。
- **透明深度**。按选定层收集透明队列材质的 `DepthOnly`，每像素保存最近一层，只用于有限步进的分段遮挡测试。不透明表面仍提供接收几何、命中和辐亮度。该纹理独立于折射深度和 IA 相机的合并深度。测试中的 Water 使用其未位移的 DepthOnly 网格。
- **顶点**。复用 `SSVGIManager` 的接收器、相机历史和更新频率。Vertex 缺少可用资源、接收器或兼容相机布局时回退 Screen。小屋默认 Opaque + Vertex。
- **兼容**。原组合 Feature 保持 GUID 和序列化，从新增菜单隐藏。迁移工具写入独立 Feature，继承有效漫反射及启用参数，将原 DiffuseGI 强度清零。PC Renderer 已应用，工作树沿用用户设置的启用、Medium、DDA、Temporal 0.9 和原有 AO / Specular 设定。提交沿用版本库原有启用状态和参数。
- **Metal 验证**。Unity 6000.3.14f1，720×480 离屏，同事件下 Opaque + Screen 与旧路径仅启用 DiffuseGI 时像素完全相同。透明遮挡改变 Screen 23,964 像素、Vertex 14,378 像素。顶点两组均接收 813 个点，顶点信号总量 29.52 → 22.22。测试关闭了 Water 的颜色绘制，用以单独测量其 DepthOnly 遮挡。
- **拷贝与回退**。URP 实际背景色拷贝包含合成后的漫反射，屏幕 102,584 像素变化。未选透明层时等同 Opaque，无 Manager 时的 Vertex 等同 Screen。迁移副本回读确认旧 AO 和 Specular 参数保留，PC Renderer 实际资产的 Feature 列表和引用表回读通过。原始输出见 `tmp/sessions/2026-12-10-ssgi-standalone-s385/output/` 下的 `result-final.txt`、`migration.txt` 与 `pc-verified.txt`。
- **Inspector 布局**。独立入口沿用旧组合入口的各组，仅显示漫反射。Event 包含 Pass Event、Depth Input、Input Mask、Color Output。Pass Event 默认在天空盒之后，Opaque 模式禁用 Input Mask。切换 Vertex 时填充缺省资源引用，Distance Falloff 和 Receiver Albedo 隐藏，默认分别为 0 和白色。Unity 中核对了可见分组及 Event，PC 和小屋原有输出保留，临时 Feature 的 Event 序列化和 Vertex 路径创建通过。原始回读见 `tmp/sessions/2026-12-10-ssgi-panel/output/check.txt`。
