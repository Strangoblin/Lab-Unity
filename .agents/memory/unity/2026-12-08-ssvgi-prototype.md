# Screen Space Vertex GI 原型

- `SSVGIManager` 为每个网格实例管理连续顶点槽位，至多两个三角形内部锚点经同帧深度、法线校验后合并成一次观测。前八次有效观测递推均值，后续按 0.5 秒时间常数更新。可见的零贡献入历史，遮挡时保留历史，重新可见后继续积累。`SSVGIFeature` 在 `AfterRenderingSkybox` 复用 `DiffuseGI.Resolved`，之后用深度相等的接收 Pass 显示间接光。专用场景、材质与配置入口见 [SSVGIManager](../../../Assets/Mine/Scripts/SSVGIManager/README.md)。
- Unity 6 / URP 17.3 的 RenderGraph 记录期，`UniversalCameraData.GetGPUProjectionMatrix()` 在本实验的 `SingleCameraRequest` 路径中访问尚未可用的目标状态。验证配置强制使用中间纹理，沿用 SSGI 时域的 `GL.GetGPUProjectionMatrix(cameraData.GetProjectionMatrix(), true)` 来建立投影矩阵。Metal 读回验证了投影、像素采样与遮挡判断。
- 已知颜色回读覆盖 821 / 1,416 个顶点。遮挡时西侧 36 个槽位保持，东侧共享同一 Mesh 的实例仍有 29 个槽位更新，移开遮挡后西侧 34 个槽位恢复接收。真实 DiffuseGI 有 818 个顶点收到非零值。
- Play Mode 在 544 个独立 Unity 帧上采集四组，每组 136 帧，固定 600 × 400、Medium DDA 6 条射线和 9 个地面采样点。相对按 60 Hz 对齐 0.5 秒的像素历史，顶点历史的静止亮度 RMS 低约 36%，转动时相邻帧 RMS 低约 31%。关火后两种历史均滞后。双三角形地面会丢失局部冷光；拖影范围、光源出屏行为、GPU 耗时与其他平台未量化。
- 本机取像与原始数据位于 `tmp/sessions/2026-12-08-ssvgi-cottage-631e/output/`，交付画面为 `delivery-*.png`，真实帧数据为 `sequence-play.csv`。编辑模式连续离屏请求会停留在同一 `Time.frameCount`，运动对照须在 Play Mode 的独立时间步采集。

## 三路适配

- `SSVGIFeature` 的独立小屋 Renderer 复用现有 AO、DiffuseGI 和 Specular GI 的 `RecordIntegrated`，同图读取合成前的不透明源。DiffuseGI 可切换顶点或屏幕历史；AO 和 Specular GI 沿用各自屏幕时域与 `SSGIComposite`。顶点模式先绘制深度相等的 GI 加色，同一合成使用 AO 调制基础颜色和漫反射，再混合镜面反射。生产 SSGI 的全局粗糙度近似也用于此对照。
- Metal 下 960 × 640 逐路开关均改变画面。三路强度设零与 `Base Only` 一致；AO 和 Specular GI 同时开启时，1,416 个顶点的均值与样本数和纯顶点 DiffuseGI 逐项一致。结果见 `tmp/sessions/2026-12-08-ssvgi-contributions-c19a/output/verification.txt`。
- 下一阶段只先降频顶点 DiffuseGI 的追踪和顶点接收，继续每帧显示缓存、更新 AO 和 Specular GI。顶点方向性与多次反弹待降频阶段后分别实验。
