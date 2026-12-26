# Mist 面板与独立全局层 · 2026-12-27

- 范围为 `Assets/Mine/Scripts/FieldManager/Mist/` 和同级 `FieldManager.prefab` 的 Mist 字段。面板入口与各项单位见 [Mist README](../../../Assets/Mine/Scripts/FieldManager/Mist/README.md)。沿用上一阶段 SSC 共用的 VolumeProcessor 和 RayStep。
- `MistFieldProviderEditor` 用 SerializedProperty 组织 Camera / Volume / Mesh / Local Fog / Global Fog，Debug 默认折叠。仅全局时隐藏局部依赖组。Anchor 沿用序列化键 `_followTarget`。无偏移量，Size.xyz 表示沿世界轴的完整尺寸，地表相机使用同一范围，横纵纹素分别计算。Resolution 枚举值 64/128/256/512。预制体为 64 × 44 × 64 米、128、Mesh 64 格。短边按比例，壳体余量自动计算。
- Local 默认开启，Global 默认关闭。Softness 为消光长度，值越大越淡。预制体由原 0.16 与 0.012 换算为 6.25 与 83.33333 米。Height Fade 在 Mesh 按离地米数计算，在 AABB 与全局盒按各自完整高度归一化。局部 Mesh 厚度用 Base Thickness，AABB 直接使用体积底面。原手动 Margin、Terrain Follow、Fixed World Y、独立捕获范围和若干次要散射项已移除。旧场景里移除的序列化字段不会自动推算成新设置。
- Global 为固定世界空间盒，默认中心原点、尺寸 520 × 80 × 520 米，无纹理。仅 Global 时走 MistGlobal 全屏解析合成。双开时在每个局部步段解析求全局相交光学厚度并相加。双关不入队。关闭 Local 后停止捕获和模拟，释放局部 RT 和壳体，专用捕获相机保持禁用并解除目标。
- Unity 6000.7.1f1，D3D12，RTX 5070，MistDemo 编辑模式。刷新编译通过。证据在 `tmp/sessions/2026-12-27-mist-panel/`。PanelCheck 验证自定义 Inspector、字段和分辨率映射，三个长宽比的三个地表采样点差异小于 0.07 米，静置无重捕获。MeshShellCheck 验证五个 Pass、开关、资源、回退和采样参数，`visual-20261226-165647/` 有三个机位的 24 张图与 metadata.txt。未跑 Play、Metal 或重建场景。
- 场景原本有未保存编辑，未重开或保存。验证后中心 (-11, 3, 0)、High、厚度 1 米保留。Mist 目录在本轮前未跟踪，预制体和索引已有改动。本轮代码回退点为该会话下的 `before/` 和 `mist-panel.patch`，不混入既有修改。流体交互留待后续。

## 实际 Inspector 窗口复查

同一布局有锁定 PC_Renderer 和显示 Mist 的两个 Inspector。新增 CustomEditor 后，Editor.CreateEditor 能正确创建面板，但打开的 Mist 窗口仍缓存 GenericInspector。通过该窗的 ActiveEditorTracker.ForceRebuild() 刷新后已切换 MistFieldProviderEditor，重新编译仍正确。默认序列化视图隐藏 _renderSettings，自定义面板直接读取子字段，五组独立分隔。当前窗口实拍见同一会话目录的 mist-top.png 和 mist-fog.png。验证前后设置一致。本次单独回退补丁为 mist-inspector.patch，完整回退时先回退本次。

- Local Fog 的 Base Color A、B 均改为普通 RGB 选择器，Global Fog 仍为 HDR。编译和场景数值对照通过，实际窗口见同目录 mist-colors.png，增量补丁为 mist-colors.patch。
