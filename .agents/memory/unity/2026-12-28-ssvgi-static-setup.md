# SSVGI 静态接收范围与面板整理

见[说明](../../../Assets/Mine/Scripts/SSVGIManager/README.md)、[独立补丁](../../../tmp/sessions/2026-12-28-ssvgi-static-setup/output/static-setup.patch)、[验证输出](../../../tmp/sessions/2026-12-28-ssvgi-static-setup/output/)。基于原有暂存、未暂存与未跟踪的 LOD 开发现场，未提交或保存用户场景。Demo 10 个物体未勾 Static，现场有未保存改动，原绑定和 120 帧不变。

## 历史与范围

查阅 Claude 项目 2026-12-24 的 Static GI 开发与回退记录。原型按实例持久化，后期曾使用观测 alpha × 法线朝向做置信度，达到采样次数后锁定，未覆盖点回退动态历史。用户纠正过物体判定应来自 Unity Static，管理器只选择输出。原型最终回退到 LOD，本轮没有恢复缓存、SSVGIType、静态捕获或输出开关。后续应验证多视角偏差、过早锁定、离屏重新进入与静态实例失效。FragOutput 仍保持强度 1。

## 已实现

- StaticReceiverBake.Apply 在编辑器按同场景 GameObject.isStatic 自动绑定。旧绑定迁移前兼容，迁移后由索引关联查询网格，静态合批后使用原始物体矩阵。新场景需点击更新静态表面。共用同源布局，普通模型自动生成 Chord 0.18、3 级、渐进候选表，以源 GUID、局部 ID、依赖哈希识别布局，不改原模型。无运行时资产库搜索。
- 主面板保留预览、强度、顶点颜色缓冲（τ、3τ 保持、2τ 淡出，仅滑动修改时联动）、顶点间距、顶点时空缓冲，微调项进高级设置。新组件默认 Progressive。
- 退役 Wendland C2，历史对照见 [Balanced](2026-12-23-ssvgi-balanced.md)。片元、离线评估、报告和回归统一 Balanced。Direct 的 SH 辅助径向权重改成反向 smoothstep，未重烘现有资产。

## 证据与限制

Metal 1080×720，CheckStaticSetup、CheckLodRuntime、CheckBakePipeline、CheckEvaluator、SurfacePoints 通过。10 接收物体复用 8 份布局，自动绑定和手动参考的第 8 帧逐字节相同。运行 StaticBatchingUtility.Combine 后 10 个合批，5928 槽、1820 观测，输出一致。11 张 Balanced PNG 与前轮完全一致。临时资产验证普通网格及关闭 Read/Write 的 OBJ 首次生成、二次复用，场景及样本已退至垃圾桶。离线报告 8 网格 × 3 缺测档。仅 Unity Editor 验证，未测 Player、大场景开销、多子网格及变形网格。
