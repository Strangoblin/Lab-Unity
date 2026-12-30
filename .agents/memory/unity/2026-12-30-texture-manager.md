# Texture Manager

- [独立模块](../../../Assets/Mine/Scripts/TextureManager/README.md) 位于 Tools → Manager → Texture Manager。按 Assets 主资产扫描，无依赖图、无登记表。LUT 是标签或命名视图，与维度分类重叠。色带源只生成内存预览，RenderTexture 仅显示已创建的二维目标。删除列路径确认，不处理含子资产的文件，不检查使用对象。
- [共用落点](../../../Assets/Mine/Scripts/ProductionTools/Editor/AssetPathDropTarget.cs) 修正了 Use 之后判断 DragPerform 的问题。FGD 原测试为 false，修复后 FGD、SSS、Fabric、Noise、Ramp 五窗 DragUpdated 不载入，DragPerform 均载入目标资产。
- Unity 6000.7.1f1 编译通过，控制台无错误。Project 52 份 2D、2 份 3D、1 份 RT、1 份色带源。三份 LUT 均命中。测试菜单、筛选、拖入文件夹和单资产、3D/色带/RT 预览，临时纹理验证 LUT 标签增删不丢其他标签、复制新 GUID、改名保持 GUID、拒绝非法或冲突名、多资产保护。夹具已清理。未执行删除确认。没有项目 Cube 或 Array 实例供验证。
- 初次 RT 原生预览后 VolumeCloud.renderTexture 出现重序列化差异，已恢复并改用 IsCreated 检查。复测未创建、未标脏、文件无差异。单次脚本和窗口截图在本机 tmp/sessions/2026-12-30-textures-5435/。
