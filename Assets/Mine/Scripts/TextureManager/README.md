# Texture Manager

打开 **Tools → Manager → Texture Manager**。窗口只管理 `Assets/` 下独立的纹理主资产和 `ColorRampAsset` 色带源。不会扫描材质、场景或使用对象，也不为每份纹理另建登记文件。

## 查找与预览

- 按文件名或路径搜索，拖入 Project 里的纹理或文件夹可缩小范围，支持多选。**Clear scope** 回到整个项目。拖入不会移动文件。
- **LUT** 按文件名中的独立 LUT 字段、驼峰 Lut 后缀、.cube 扩展名或 Unity 的 LUT 标签识别。LUT 也计入它所属的 2D、3D 等分类。其他命名可用 **Add LUT label**，仅改该资产标签。移除标签不影响按文件名识别的结果。
- 单击卡片查看尺寸、格式、Mip、采样方式、文件大小及路径。双击或 **Inspect** 选中资产，**Ping** 在 Project 定位。显示的文件大小不代表 GPU 内存。
- 色带源使用 [RampBaker](../RampBaker/RampBaker.cs) 生成临时预览。3D 等纹理使用 Unity 原生预览。RenderTexture 仅预览已经创建的 2D 内容，浏览不会申请新的渲染目标。

## 创建与整理

- **Create** 打开项目现有的 FGD、SSS、Fabric、Color Ramp、Noise、HDR 烘焙或转换工具。在对应窗口生成并保存，新资产随项目变化显示。可以将卡片拖入接受该类型和文件格式的工具窗口，拖放由 [AssetPathDropTarget](../ProductionTools/Editor/AssetPathDropTarget.cs) 接收。
- **Duplicate** 在同目录复制，生成独立 GUID。**Rename** 输入不含扩展名的文件名，保持原 GUID。通过字符串或路径读取的资源需要自行核对。
- **Trash** 列出文件路径，确认后移到废纸篓。含子资产的文件不支持此操作。窗口不检查引用，删除仍在使用的资产会导致引用丢失。

[TextureCatalog](Editor/TextureCatalog.cs) 负责扫描、筛选和文件操作。[TextureManagerWindow](Editor/TextureManagerWindow.cs) 负责交互与预览。
