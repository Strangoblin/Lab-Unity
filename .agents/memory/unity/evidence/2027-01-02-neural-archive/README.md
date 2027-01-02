# Neural 归档项目历史数值证据（2027-01-02）

三个已归档神经渲染项目清理历史数据前，从各自 `Offline~/results/` 取出的 JSON / CSV / TXT 数值摘要（90 个文件，约 910 KB），目录结构沿用原 `results/` 相对路径。

| 项目 | 保留的数值摘要 |
|---|---|
| Neural Ambient | `A1/`：`report.json`、`fit.json`、`scene_summary.json`、`timing.csv`、`gpu/device.txt`、`gpu/timing.csv` |
| Neural Opaque | 根目录（L0）与 `L1`–`L6`：`fit.json` / `report.json` / `physics.json` / `env.json` / `validation.json` / `inverse.json` / `gpu.json`、`timing*.csv`、`gpu/device.txt` 等 |
| Neural Transparent | `T10`–`T46`：`fit.json` / `report.json` / `quality.json` / `physics.json` / `gpu.json`、`timing*.csv`、`gpu/device.txt`、`gpu/culling.json` 等 |

- 归档本体（`Runtime/`、`Editor/`、`Offline~` 可复跑脚本与 `README.md`）留在 `Assets/Mine/Neural/Neural Ambient`、`Assets/Mine/Neural/Neural Opaque`、`Assets/Mine/Neural/Neural Transparent`；各阶段结论见 `.agents/memory/unity/` 的同名日期记录，清理说明见 [2027-01-02-neural-archive-cleanup.md](../../2027-01-02-neural-archive-cleanup.md)，可复用约定见 [neural-material.md](../../../../knowledge/unity/standard/rendering/neural-material.md)。
- 未保留的运行产物：`compare.html` 交互页、`gpu/` 原始二进制读回、`L2/cache/`、数据集（`dataset.pt`、`*.npz`）、权重快照二进制与 `__pycache__/`。它们可由各项目 `Offline~/` 脚本重新生成（结果目录已被 `Offline~/.gitignore` 忽略）；清理内容暂存本机 `.mcp/trash/20270102-195745-e35db5/`（不入库，可用 `python .mcp/bin/cli.py restore 20270102-195745-e35db5` 恢复）。
