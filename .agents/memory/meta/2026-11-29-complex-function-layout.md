# 复杂函数内部编排

- [可持续开发能力](../../skills/agent-workflow/capabilities/sustainable-development.md#复杂函数内部编排)集中规定复杂函数的主路径、状态和变量命名、阶段内的短注释及辅助函数提取条件。它覆盖 Unity Shader、Compute 和 C#。
- Production 的完整性核验引用这节。Shader 与 C# 结构规范把原有的局部变量编排条目接到同一正文。已核对新增引用及两个生产示例的位置。
- 示例取自当日的 TransformFunction 和 ScreenSpaceTrace 重排。适用于有多阶段计算、回退或循环状态的改动，留给算法选择具体阶段和布局。
