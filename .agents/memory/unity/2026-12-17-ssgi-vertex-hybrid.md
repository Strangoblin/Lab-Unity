# SSGI 漫反射输出与 Motion

基准 `15680c8`。本轮在已有透明法线与面板改动上验证，保留工作区设置。用户要求调试选项与正式模式分开，后续新增顶点调试项优先放在 Manager，本轮未新增调试项。

- Screen = 0，Hybrid = 1 延续原 Vertex 加屏幕回退的语义，Vertex = 2 只输出顶点贡献。旧版序列化数值 1 的回读为 Hybrid。纯顶点不调用漫反射屏幕 Resolve 或重投影，仍在观测帧从 DiffuseGI 的屏幕追踪和空间重建结果采集。无接收器时跳过该路。Hybrid 仍按覆盖权重插值，未加入密度判断。
- 统一入口逐相机重设 ConfigureInput。独立三个 Feature 的 Motion 输入随时域 Shader 和权重开关。统一 AO / Specular 的时域请求与漫反射输出模式独立。Screen / Hybrid 使用屏幕历史混合或隔帧重投影时需要 Motion，即便隔帧的混合权重为零。纯 Vertex 的隔帧时钟属于 Manager，不依赖 Motion。详见 [SSGI](../../../Assets/Mine/Shaders/PostProcess/SSGI/SSGI.md#漫反射输出与运动矢量)。
- Unity 6000.3.14f1 / Metal，小屋预览与 PC Renderer 内存副本。[回归脚本](../../../Assets/Mine/Scripts/SSVGIManager/Validation~/SSGIUpdateRate.cs) 的 3 种模式 × 4 个档位通过。检查了同一 Pass 切换输出、强度、时域权重、接收列表和 Manager 后的 Motion 请求与合成纹理标志。独立三个 Feature 在权重从零逐一开启再归零时，只有对应入口申请 Motion。
- Play Mode 移动相机，Vertex、Hybrid 各运行 24 个独立帧，四帧档均追踪 12 次，跳过帧顶点历史保持，双相机隔离与重新启用通过。关闭另外两路后，纯 Vertex 无漫反射屏幕历史分配，Hybrid 有。
- 960×640，每帧档、DDA Medium、Opaque、漫反射强度 2.65、时域权重 0、其余两路关闭。12 次请求后每通道线性差超过 0.002 的像素数，相对底图为 Screen 177099、Vertex 42463、Hybrid 177136。两种顶点路径的 1416 个槽位样本数和均值匹配，821 个槽位收到观测。禁用 Manager 后 Vertex 与底图、Hybrid 与 Screen 差异均为 0 像素。
- 记录和图像在 `tmp/sessions/2026-12-17-ssgi-modes-01/output/`。测试验证了 Feature 的输入请求，其他相机和 Feature 仍可能让 URP 生成运动矢量。未测 GPU 耗时、透明运动物体或其他平台。
