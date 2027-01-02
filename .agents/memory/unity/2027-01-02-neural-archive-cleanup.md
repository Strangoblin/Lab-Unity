# 已归档 Neural 项目历史数据清理（Ambient / Opaque / Transparent）

[Neural Ambient README](../../../Assets/Mine/Neural/Neural%20Ambient/README.md) · [Neural Opaque README](../../../Assets/Mine/Neural/Neural%20Opaque/README.md) · [Neural Transparent README](../../../Assets/Mine/Neural/Neural%20Transparent/README.md) · [证据归档](evidence/2027-01-02-neural-archive/README.md) · [知识约定](../../knowledge/unity/standard/rendering/neural-material.md)

用户要求检查三个已归档神经渲染项目，整理/清理历史数据：项目目录只保留归档本体，其余存入记忆或知识，并上传仓库。

## 保留的归档本体

- **Neural Ambient**（223 KB）：`Runtime/`（`NeuralAmbient.hlsl` 统一契约、`A1AmbientWeights.hlsl`、`A1SpatialWeights.hlsl`、两个示例 Shader 与材质）、`Editor/NeuralAmbientCheck.cs`、`Offline~/` 三个脚本与 `viewer_a1.html`、`README.md`。
- **Neural Opaque**（2.7 MB）：`Runtime/`（L0–L6 权重/传输库、`OpaqueL6.shader`/`.mat`、`PresetMoments*.asset`、`LightRouting.l46sky` 等）、`Editor/`（各阶段 Check、参考 Shader、`VolumeReference.compute`）、`Offline~/` 全部训练/对照脚本与 viewer 模板、`README.md`。
- **Neural Transparent**（1.7 MB）：`Runtime/`（T1–T4.6 HLSL/Shader/Compute/权重/材质与 288 KiB 方向矩表）、`Editor/` 八个检查器、`Offline~/` 脚本、`README.md`。共享库 `Assets/Mine/Special/HLSL/RenderProcessor/TransparentShadowAnalyticFunction.hlsl` 与 `RenderProcessor.hlsl` 的 include 一并入库。

## 清理与迁移

- 删除三个目录下全部 `Offline~/results/` 与 `Offline~/__pycache__/`（约 2.4 GB：Ambient 21 MB、Opaque 2.1 GB、Transparent 276 MB），经 `cli.py delete` 入垃圾桶 `20270102-195745-e35db5`（可 restore，不入库）。
- 删除前把 90 个 JSON/CSV/TXT 数值摘要（约 910 KB）复制到 [evidence/2027-01-02-neural-archive](evidence/2027-01-02-neural-archive/README.md)，保留原 `results/` 相对路径。
- 交互页 `compare.html`、`gpu/` 原始读回、`L2/cache/`、`dataset.pt`、`*.npz` 等未保留，可由 `Offline~/` 脚本重跑重建。
- 各 `Offline~/.gitignore` 统一为忽略 `__pycache__/` 与 `results/`。
- 三个 `README.md` 的 `Offline~/results/...` 链接改指对应阶段记忆或 evidence 摘要，并在文首加清理说明；正文数值、复跑步骤与历史 dated 记忆保持原样。
- 可复用约定（嵌入 MLP、方向矩缓存、白炉/互易/正交验收与关键结论）提炼至 [neural-material.md](../../knowledge/unity/standard/rendering/neural-material.md)。
