# 单网格 VGI · 小屋石庭

用户更正的[设计来源](https://share.gemini.google/6T9GSugGi8A7)要求用最终渲染顶点承载间接光。此前的[离线点位](2026-12-22-vgi-authored.md)仅供追溯。Git 迁移前 ec83fab，单网格与场景 8e1c03a，Shader 结构 5d281d8。用户逐项确认移除点位资产、导入器、空间查询、旧校验名和第二块露台，并保存场景。原小屋环境模型包与材质未动。

- [说明](../../../Assets/Mine/Scripts/SSVGIManager/README.md) · [Blender 工具设计](../../../Assets/Mine/Scripts/SSVGIManager/BlenderExport.md)。仅在 Unity 侧手作 Courtyard，默认 0.30 m，1,464 顶点、2,240 三角形、一个子网格。单 MeshFilter，可读，不合批。位置与法线每顶点 32 B，每相机再用 32 B 历史。共享 Mesh.colors 长度为 0。原地编辑等长数据后手动 RefreshGeometry。Lab-B 未操作。
- Metal / Unity 6000.7.1f1 / URP 17.7。验证页 `tmp/sessions/2026-12-22-meshgi-2034ff9e/output/index.html` 可由 Validation~/MeshVertexGI.cs 重建。固定 960×640 时单像素采集观测 671/1464，最近匹配的 2×2 屏幕像素采集观测 818/1464。RGB RMSE 从 0.012054 降到 0.007985。凹槽暗部相对参考的正亮度差均值由 0.000304 升至 0.000346。遮挡边界受深度容差影响，未验证极薄重叠壳。
- 双三角形 4 槽，插值 RGB 向量最大误差 0.000641。22 组已观测 UV 接缝历史一致，68 组硬边两侧可见性不同。离屏、遮挡保持和返回、淡出、有效黑色、层筛选、变换、移除法线和解绑通过。关掉五个发光材质后，原最亮 25 顶点平均 RGB 模长在 36 帧内从 0.14614 降至 0.12676，场景仍有基础照明。
- 正式 SSGIUpdateRate 用克隆 Renderer 检查三输出 × 四更新策略。Hybrid 匹配 4007 个 Vertex 亮像素、29605 个 Screen 回退像素。Play 648×384 第 3176 相机帧观测 779/1464。Scene View 读回独立历史。场景无缺脚本、缺 Mesh，退出编辑器前 clean。Compute Gather 零编译消息，原型 4 Pass、正式顶点 1 Pass 无 Shader 错误。项目其他脚本仍有既存弃用警告。
- 5d281d8 整理前后两次冷暖启动的数值表一致，纯顶点间接光图逐像素相同。合成图在右侧环境 (788,396) 有 1 像素变化，最大通道差 9/255，原因未定。未验证独立构建、GPU 耗时、多实例和原生 LOD。

## 单文件预览修复

旧脚本直接复制 HTML 模板，预览器仅加载页面时，两个相对路径 PNG 均无法读取。此前仅为某次产物内嵌图片，后续生成器仍会复发。MeshVertexGI.cs 已改为在写出 index.html 时嵌入 12 张 PNG 和报告，初始左右图可静态显示。仅分享生成产物，勿直接分享模板。

- 重打包原页，并在 Unity 重跑生成器得到 `tmp/sessions/2026-12-22-meshgi-a2d7b856/output/index.html`。将原页的单文件副本放入空目录 `tmp/sessions/2026-12-22-vgi-preview-2ae441d8/output/VGI-Preview.html`。
- macOS WebKit 只读单个 HTML，旧页解码 0/2，新页与重打包页各 12/12。六种视图左右组合 × 两种显示模式均通过，交换、滑块、报告折叠可用，禁用脚本仍显示默认两图。仅在同目录查看 PNG 无法发现这类回归。
