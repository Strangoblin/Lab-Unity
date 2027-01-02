# Unity 知识

| 任务类型 | 事实 / 规范入口 |
|---|---|
| 普通 Shader / 共享 HLSL | [Shader 标准](standard/shader/README.md)、[Shader 规则](../rules/shader-development.md) |
| C# / MonoBehaviour / 工具 | [Script 标准](standard/script/README.md)、[C# RenderPass 规则](../rules/csharp-renderpass.md) |
| Compute | [Compute 标准](standard/compute/README.md)、[Compute 规则](../rules/compute-shader.md) |
| URP / RenderGraph / RTHandle | [Rendering 标准](standard/rendering/README.md) |
| 神经材质（嵌入 MLP、方向矩缓存、物理验收） | [neural-material.md](standard/rendering/neural-material.md) |
| 全屏后处理 Feature / Pass / Volume | [Postprocess](shader/postprocess/README.md) |
| 抖动、重投影、深度拒绝和帧内合成 | [时域与空间重建](shader/postprocess/temporal-reconstruction.md) |
| 体积边界、剖面、光照和降采样 | [体积采样](shader/postprocess/volume-sampling.md) |
| Metal / 项目判定与证据事实 | [平台笔记](platform/metal-notes.md)、[MCP 使用事实](mcp-gate-usage.md) |

稳定 ID 保持 `unity/<相对本目录路径>`，如 `unity/standard/shader/shader-structure.md`。模板、Editor 命令和操作流程只在对应 skills；上下文只在 memory。
