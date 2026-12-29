# Agent 清单

各平台入口先读本清单，再直接取用匹配角色和需要的库。Unity 首次分派直接读取 [agent-workflow](../skills/agent-workflow/SKILL.md)。旧称指向同一职责，按本表解析即可。日期记录与证据中的历史路径仅供追溯。

| 任务 | Agent | 记忆库 | 知识库 | 技能入口 |
|---|---|---|---|---|
| 体系、索引、角色 / 技能、平台接口 | [meta-developer](meta-developer/AGENT.md) | [meta memory](../memory/meta/memory.md) | [meta knowledge](../knowledge/meta/README.md) | [agent-maintenance](../skills/agent-maintenance/SKILL.md)、[structure-selfcheck](../skills/structure-selfcheck/SKILL.md) |
| Unity 渲染、Shader / Compute / RenderGraph、C# | [unity-developer](unity-developer/AGENT.md) | [unity memory](../memory/unity/MEMORY.md) | [unity knowledge](../knowledge/unity/README.md) | [agent-workflow](../skills/agent-workflow/SKILL.md) |
| Editor 操作、渲染取像、耗时对照、同类复用 | 使用 unity-developer | 只读相关上下文 | 只读所需事实 | 先到 [agent-workflow](../skills/agent-workflow/SKILL.md)，由其分流开发流程或专门操作 |

写入通道只有一条：平台 `Write` / `Edit`（移动等用原生命令），由 `.mcp` hook 按分区判定。`Assets/Mine/**` 的新建与未跟踪文件受本次任务沙箱约束，已入库的靠 git 兜底；
`agents/` `memory/` `knowledge/` `skills/` 随时可写，分区表之外的已入库文件同样放行（见 [架构约定](../knowledge/meta/architecture.md) §项目集成）。

外部资料见[来源清单](../knowledge/external/README.md)。只读咨询可只取知识。角色负责索引、取用与记录，具体操作归 skill。
