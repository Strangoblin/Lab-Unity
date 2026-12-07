# PBRScene 多光源 BRDF 与月下小屋

- 任务在 `Assets/Mine/Shaders/Render/PBRScene` 增加基础不透明场景材质及 `Demo/MoonlitCottage.unity`。项目基准为 `34cabf1`。开工时 `Custom_PBRToon.mat` 已有用户改动。
- PBRToon 的附加光是角色补光合成。PBRScene 复用 `RenderProcessor.hlsl` 中 `BRDF_Classic`，并按 URP `RealtimeLights.hlsl` 逐灯计算。Forward+ 遍历附加方向光与分簇灯，Forward 走每物体列表，间接光走 URP SH 与环境反射。主、附加光均使用 URP 阴影采样。
- 四个 Pass 在 Metal 上同步编译 11 组代表性变体，Shader 消息为 0，SRP Batcher 兼容码为 0。关键组覆盖级联和屏幕主光阴影、附加光阴影、灯光层、顶点附加光、法线贴图与实例化。
- 固定 1440 × 960 相机，比较仅主光与主光加单盏附加灯。Forward+ 的第二方向光、暖点光、青点光、聚光变化像素分别为 156995、50358、56838、10945，Forward 对应为 155691、96150、56705、20169。判定为最大 RGB 通道差超过 3/255。PC 全灯开启时，阴影开关改变 126195 个像素。
- 验证配置为 macOS Metal 上的 `PC_RPAsset` 及 `Mobile_RPAsset`。截图和脚本位于 `tmp/sessions/2026-12-07-pbrscene-a8b3/`。法线贴图、实例化、灯光层等在本轮覆盖代表性编译，实机、XR、烘焙光照未验证。
