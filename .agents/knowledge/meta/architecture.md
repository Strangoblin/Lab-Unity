# Agent 架构约定

本文件是目录职责、角色格式和引用约定的唯一事实来源；操作步骤由 agent-maintenance 持有。

## 四个落点

| 落点 | 内容 |
|---|---|
| `agents/` | 角色清单和 AGENT；定义范围、取用入口、记录职责 |
| `memory/` | 按域保存任务结果、仍需跟进的限制及证据入口。结论可跨任务使用后，索引指向知识正文。 |
| `knowledge/` | 事实、规范与合同；meta / unity 为领域，external 只登记来源 |
| `skills/` | 工作流、脚本、命令参考、模板与技能局部说明 |

平台只维护配置、权限和明文路由；`.mcp` 持有判定核与证据账本。Unity 运行时内容归功能，不依赖 agent 库。

## 单向取用

各平台入口 → `agents/README.md` 清单 → 角色及所需 memory / knowledge / SKILL。清单直接给入口，不强制逐层读取总 README，也不预加载三套库。
每个概念只写一处正文。索引向正文路由，正文不为“被索引”添加反向引用；相关资源确有依赖时才链接。
实体路径唯一；全部入口为普通文本，不使用软链、发现镜像或旧资源逐文件跳转壳。

Unity 任务首次分派收口到 agent-workflow 的 SKILL.md，再由内部节点选择开发模式或专门 skill；角色和总清单不直接路由到其 modes / capabilities / templates。模式持有阶段顺序，能力持有操作细节；已分派任务不因内部依赖反跳入口。知识与模板的契约引用、skill 间的真实执行依赖可直接连接，不把所有引用强制改成逐层跳转。

## 角色格式

AGENT 只含元数据 name / description（平台支持时可加 tools / model）以及“范围、取用、记录”三点，不再追加重复自描述/manifest。
取用字段直接提供 memory、knowledge、skill 的规范路径；角色不包含执行命令、实现代码或模式/编译/恢复流程。
记录区声明何时记、归哪一库、证据与未验证项；实际流水线由技能完成，角色消费结果回写。
完整角色模板由 agent-maintenance 的 assets 持有，不在知识库再保存一个模板壳。

## 路径与历史

活动链接按所属文件目录使用相对路径；工具知识 ID 以 [解析合同](interfaces/knowledge-paths.md) 为准。移动活动文件同步其读者，不写机器绝对路径。
历史 dated memory、证据与不可变基线保留原字节。历史路径表示当时位置，旧相对链接需结合迁移记录回放，不作为当前查找或写入配置；不恢复软链弥补历史点击路径。
入口保持短；细节按需读取。按内容独立性拆文档，不因行数硬拆成许多交叉引用小文件；完整实现放 skill 脚本/模板。

## 项目集成

资源位置按 [输入合同](interfaces/project-resources.md) 取得，与写入授权分离；取得位置不授权修改。实际权限和人工批准仍由平台机制与沙箱执行。

写入通道只有一条：平台原生 `Write` / `Edit`（以及 `mv` 这类原生命令），由 `.mcp/lib/hooks.py` 在 PreToolUse 按**分区**判定。
分区表（`.mcp/config/zones.json`）把路径分成 `asset` / `memory` / `system` / `scratch`，未命中即 `denied`：

- `asset`（`Assets/Mine/**`）受本次任务沙箱约束，且受内容规范与落点约束；沙箱管新建与未跟踪，已入库的靠 git 兜底。
- `memory`（`.agents/memory/**`）随时可写，既有记录也能原地改 —— 历史由 git 兜底。
- `system`（`agents/` `knowledge/` `skills/` `.mcp` 平台目录）可写，只记录。
- `scratch`（`tmp/`、`.mcp/trash/`）自由。
- `denied` 之外，**已入库的仓库文件**（`AGENTS.md`、`.mcp.json`、`.gitignore` 等）按体系区放行并记录；
  未入库（生成目录、仓库外、新建）仍需人工。

Git 兜底只影响写入许可。已入库的业务文件仍按 `asset` 核对规范、编译与验证。未跟踪文件的原生移动没有 Git 或垃圾桶副本，切勿当作可恢复删除。存量移动与删除按项目入口的精确清单确认，删除通过 `cli.py delete` 留底。
删除走 `cli.py delete`：内容进 `.mcp/trash/`，可 `restore`。于是「不可恢复」不再是拒绝删除的理由。
策略强度与判定实现分离，不用目录迁移改变 block/warn/off；交付合格与否由 `cli.py close` 按证据核对，不由申报。
资产 GUID、业务功能与专属验证器由项目功能管理。
临时与长期产物遵循 [生命周期合同](interfaces/task-artifacts.md)。
