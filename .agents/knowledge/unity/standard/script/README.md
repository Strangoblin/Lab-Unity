# Standard Script References

- [script-structure.md](script-structure.md) — MonoBehaviour, utility, naming, and file organization conventions
- [parameter-panel.md](parameter-panel.md) — Inspector parameter layering (Technical / Performance / Artistic / Debug) + tier tables

Code skeletons live under `templates/standard/script/`.

## 生产工具的输入与输出

- [窗口模板](../../../../skills/agent-workflow/templates/script/production-tool/README.md)承载通用生成、烘焙与保存流程。项目专属验证随功能放入 `Validation~/`。窗口只编排输入和输出，预览与保存共享同一算法。
- 区分参数预览与已载入资产。已有 Texture3D 时，按真实宽、高、深和像素生成切片。换源时释放缓存。不可读时明确提示，避免用参数合成的结果代替原资产。
- 迁移前按 GUID 核对来源与现有用途，同一标识可能已被后续实现沿用。原位更新先检查目标类型和外部引用。复制 Mesh 时核对索引宽度、蒙皮权重及绑定姿势。按三角形拐角加权时，对角线两端可能累计两次，验证应包含平面四边形。
- 采集和投影转换各自验证。先核对线性 HDR、全景比例、轴向与接缝，再检查转换和采样。详见 [HDR Map Baker](../../../../../Assets/Mine/Scripts/HDRMapBaker/HDRMapBaker.md) 与 [Converter](../../../../../Assets/Mine/Scripts/HDRMapConverter/HDRMapConverter.md)。
