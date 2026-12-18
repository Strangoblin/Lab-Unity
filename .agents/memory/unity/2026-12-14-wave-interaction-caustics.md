# Wave 交互焦散

## Wave 参数面板

当前面板顺序为 Resources、Technical、Performance、Artistic。沿用整理前工作区的 Wave Enabled 和 Caustics Rebuilt，交互强度已固定为 1。旧实验脚本引用的字段名属于当时版本。整理后通过 Unity 编译，使用 SerializedObject 核对四组顺序与 20 项字段，RenderScene 的当前值和资源引用保持不变。

## 交互焦散初版

采用 [水体实验方案 C](2026-12-14-water-caustics-ac.md)。WaveFieldProvider 新增 Interaction Caustics 和 FFT Enabled。交互处理器只提供高度，管理器提供已发布的中心与预览更新通知。运行时 LateUpdate 统一绘制。编辑模式热重载可能只触发 PublishField，故在此保证首次发布，并在交互预览补步结束后刷新局部图。

WaterCausticsMap 复用材质、命令缓冲及相同密度的网格。全局图 Repeat，局部图 Clamp，边界内侧 8% 混合，水面材质入口不变。局部图固定在预滤波所用的最粗 mip 网格上，独立偏移交互采样位置，避免移动一像素改变预滤波取样相位。只用 FFT 周期换算聚焦距离，使用各自的世界纹素密度换算色散、滤波与接收 mip。

Apple M2 Metal 上用 WaterInteractionDemo 预览场景、正式 Wave 和水交互处理器对受控球形深度脉冲验证。生成器与两个水材质各两 Pass，无 Shader 编译消息。23 项检查通过，包括 FFT 单独运行、交互单独运行、停用与重建以及 25 米周期搭配 10 米交互域。相同世界高度输入平移 1 至 5 个纹素，局部图内部焦线均方根误差 0 至 0.00349。正式 RenderScene 原本关闭 InteractionManager，验证后保持该状态，场景未保存。

测试在编辑模式直接调用时序入口，未实测 Play 模式整帧 GPU 时间。交互提供者启用时仍持续生成局部图，不做波幅回读。测试脚本 `tmp/sessions/2026-12-14-wave-interaction-c/staging/Check.cs`，同级任务的 `output/` 保留报告与对照图。
