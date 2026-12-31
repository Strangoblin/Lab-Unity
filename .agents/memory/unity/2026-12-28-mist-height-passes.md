# Mist 与项目的渲染对象选择

用户确认后续统一 Shader 时以 Pass 选择对象，GameObject Layer 和 Tag 暂留给游戏逻辑。项目方针见[渲染对象选择](../../knowledge/unity/standard/rendering/README.md#渲染对象选择)，Shader 结构与 RenderGraph 文档均指向该处。此次仅迁移 Mist，延续 [12 月 15 日的 Feature 改造](2026-12-15-interaction-normal-capture.md)。

## 实现

- `2cfea5f`。每次静态捕获共用一次正交剔除，`GroundHeight` 与 `ObstacleHeight` 由各自的 ShaderTagId 选择，分别写深度再解码为世界高度。删除面板、捕获相机和序列化中的地表层筛选，Obstacle 为零时跳过障碍。动态物体继续使用注册表或 Anchor 和两次姿态。
- [示例与接入](../../../Assets/Mine/Scripts/FieldManager/Mist/README.md#单层障碍)。地形、桥梁等沿用 URP Lit 常规 Pass 和深度函数。谷底平台原先实际位于 Layer 0，被掩码 8 的补集采集，迁移为障碍。普通 Lit 的跟踪球没有高度 Pass，关闭互动后也不再成为静态障碍。新场景需为材质声明相应高度角色。换材质后用 MarkGroundDirty 通知缓存。
- 迁移前在工作区已存在跟踪球与锚点位置变化，保留在本地工作区。场景仅提交两处旧掩码覆盖项的清理和平台更名。未更改项目 Layer、Tag 定义或其物理用途。

## 证据

- Unity 6000.7.1f1，D3D12，MistDemo 编辑模式。[对照](../../../tmp/sessions/2026-12-28-mist-pass/output/comparison.txt) 中 128² 的 64 米、128 米地表和障碍，以及仅地表，共五张图逐位相同。开启跟踪球互动。重载清零了初始水平网格偏移。对齐原偏移 (0.5, 3) 后 512² 画面去掉顶部 70 行，RGB 平均绝对差 0.0002 / 255。动态天空随时间变化。见[画面对比](../../../tmp/sessions/2026-12-28-mist-pass/output/material-comparison.txt)。
- `MistPhase2AChecks.cs -- heights` 在同一探针上切换 Layer 0 和 3 以及三种材质，检查角色、一次捕获、地形方向、桥面和关闭障碍。桥下 3.113 米、桥面 7.500 米。两款示例 Shader 各 10 个 Pass 编译无消息，Mist 原有两类未初始化警告仍在。生成脚本仅编译，未重建。未测 Play、Metal。
- 互动和 MeshShell 的 visual 验证通过。1 米厚度 PlanarFlow 参考锚点 (-26,4.76,7) 合成差异 0.220 → 0.672 通过。当前锚点 (-25.5,4.76,10) 的合成差异 0.212 → 0.505，未达到增量 0.35。固定高度和速度状态换回原版 Lit 也有低于阈值的情况，单看 MistBuffer 为 0.065 → 1.235，原阈值未改。结果见 `tmp/sessions/2026-12-28-mist-flow-61298853`、`2026-12-28-mist-flow-2a6ae8f2`、`2026-12-28-mist-flow-1b96f6d9`。
