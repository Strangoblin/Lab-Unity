# Neural Pipeline · 前向渲染之后，网络还应该做什么？

**[教师分层与职责](Teachers.md)** · 艺术教师负责整体风格，解析教师提供场景事实与对应关系，第三层按风格自由选择、拆分或合并具体教师。

**当前约定** · [两轮架构讨论、增强范围与对照设计](Enhancement.md)　保持材质 BaseColor 和零强度回退。允许读取前向 RGB、比较图像邻域与场景条件，也允许网络预测调色参数、残差或最终颜色候选。各阶段的输入和合成限制只在对应实验内有效。

**P1.10 艺术高光迁移** · [逐帧看亮笔、四景交互回放](Offline~/results/P110/compare.html) · [监督、反例与复训](P110.md) · [高光教师与原画](Offline~/results/P110/teacher.jpg) · [球面插值](Offline~/results/P110/globe.jpg) · [镜筒插值](Offline~/results/P110/steel.jpg)

**P1.9 可调三维水粉教师与学生** · [四景交互回放](Offline~/results/P19/compare.html) · [视觉记录、学习流程和复训](P19.md) · [原画对照](Offline~/results/P19/teacher.jpg) · [网络与解析分工](Offline~/results/P19/ablation.jpg) · [第四景迁移](Offline~/results/P19/bay_forward.jpg)

**P1.8.1 视觉复核与教师改进** · [旧版、新版与原画同机位对照](Offline~/results/P181/compare.html) · [分项观察与判断依据](P181.md) · [三景正面](Offline~/results/P181/overview.jpg) · [逆光和侧面](Offline~/results/P181/variation.jpg)

**P1.8 三维风格化教师** · [晴日水粉交互对照](Offline~/results/P18/compare.html) · [配对数据、分层定义和验证](P18.md) · [三景总览](Offline~/results/P18/overview.jpg) · [逐项关闭](Offline~/results/P18/layers.jpg)

**P1.7 按画法选择高光教师** · [主笔、碎光与弧光对照](Offline~/results/P17/compare.html) · [教师组合、坐标与迁移验证](P17.md) · [金色断笔](Offline~/results/P17/gold.jpg) · [冰蓝弧光](Offline~/results/P17/moon.jpg)

**P1.6 受控光照教师** · [调节明暗分界、高光偏向与范围](Offline~/results/P16/compare.html) · [制作、分量监督、校色与迁移结果](P16.md) · [受控教师和原画总览](Offline~/results/P16/overview.jpg)

**P1.5 分项学习与联合学习** · [开关调色、稳定外观、随光变化和高频细节](Offline~/results/P15/compare.html) · [分解依据、教师可靠性和迁移结果](P15.md) · [分项总览](Offline~/results/P15/overview.jpg)

**P1.4 前向增强的输入与输出** · [交互对照与换色验证](Offline~/results/P14/compare.html) · [12 种新组合与冻结基线](P14.md) · [迁移总览](Offline~/results/P14/overview.jpg)

**P1.3 几何特征与重打光** · [查看部件、法线、深度并切换主光](Offline~/results/P13/compare.html) · [特征组合与光照覆盖实验](P13.md)

**P1.2 多材质光照增强** · [原始前向、增强与生成参考](Offline~/results/P12/compare.html) · [底色、跨场景迁移和三维笔触验证](P12.md)

**P1.1 单材质三维风格化** · [青釉刻纹同步绕拍](Offline~/results/P11/compare.html) · [二维色稿训练和三维迁移](P11.md) · [P1.0 冻结权重绕拍基线](P10Views.md)

**P1.0 艺术控制实验** · [交互调参和四种画法](Offline~/results/P10/compare.html) · [分层学习与仅成图监督对照](P10.md)

[交互对比](Offline~/results/P0/compare.html) · [指标与输入摘要](Offline~/results/P0/report.json) · [复现实验](Offline~/p0.py) · [Neural Opaque](../Neural%20Opaque/README.md) · [Neural Transparent](../Neural%20Transparent/README.md)

**先按像素归属决定谁能改画面，再按信号来源决定在哪一步改。** 对明确标记的风格化表面，可以覆盖指定着色分量。对已经有低成本估计的空间光照，优先重建稀疏的差值。解析式或缓存已经能解决的部分继续留在材质端。只有当管线方案确实省掉了上游工作，才有机会改善整帧性价比。

本阶段完成了资料核对、现有管线检查和两组单帧离线实验。没有挂载 RendererFeature、改场景、训练通用美术模型或测量新路径的 Unity 耗时。这里的“分支”沿用同级功能目录约定。

## 1　两类参考解决不同的问题

### ANR 7.5 让指定表面重新着色

依据用户提供的无音轨录屏《技术美术的落日！ UE5 神经网络渲染管线_视频.mp4》（128.83 秒）。录屏标为 **ANR 7.5 / Character Shading**，没有确认缩写全称。下列内容来自画面中的技术页，未取得 UE 源码或独立复测。公开搜索中的 Apex Neural Rendering 与该录屏分开处理。

| 视频时间 | 画面可核对的内容 | 对 Lab 的启发 |
|---|---|---|
| 00:00–01:27 | 角色全身、局部、调光、分量和风格切换 | 同机位检查细节和覆盖边界，还要测光照与姿态变化 |
| 01:40–01:45、01:54.2 | 立绘提供颜色与局部监督，UV 定位材质和部位。几何、规则及多光向样本构成教师，分任务训练小网络 | 单张图没有提供全部光向与背面的真值。明确哪些是作者指定、哪些来自算法教师 |
| 01:55.45–01:56.5 | 场景保留 UE 光照。角色提供可见性与表面数据，ANR.Opaque 生成 SurfaceID，LuxLobeResolve / Relight7 写 ANR.HDR 后回到 SceneColor，再走常规后处理 | 这是光照后的局部重着色。选中角色可走简化前向路径，避免完整着色后再丢弃。投影、遮挡仍要保留 |
| 01:56.5–01:56.93 | 示意图把 8 位语义 ID 与 24 位几何法线装入 R32_UINT。另有相机深度、角色选择与深度、表面表、主光深度、引擎材质数据等。Motion 可选 | 语义与可见性不可从 RGB 唯一恢复。URP Forward 要显式生产所需字段，不能假定有整套 UE GBuffer |
| 01:56.93–01:57.33 | Response7 示例为 8→24→16→8，材质嵌入和表面条件产生分界与响应参数，Shader 负责分层、上色与描边。另列面部、发束、虹膜等专用模块 | 网络可输出少量语义明确的参数，保留可编辑的调色板、阴影可见性与轮廓。视频把 ID、Resolve、Copy、光深度和整帧差分开列，不能把开关差当纯 MLP 时间 |

录屏展示的关键是**在何处获得并使用表面信息**。屏幕空间调度可以执行逐像素小网络，只有邻域、跨层传播或历史重建确有需求时才引入空间或时域网络。UE 自身也区分模板选择和底色来源，见 [Epic 的 Custom Stencil 示例](https://dev.epicgames.com/community/learning/tutorials/LEKn/unreal-engine-using-custom-stencil-to-selectively-bypass-postprocessing)。该示例依赖 Deferred 的 Base Color，无法直接搬到本项目。

### DLSS 给低采样信号补信息

- [NVIDIA DLSS SR 集成指南](https://github.com/NVIDIA-RTX/Streamline/blob/main/docs/ProgrammingGuideDLSS.md) 将颜色、深度、运动矢量、抖动和历史管理放在一起。 [DLSS RR 指南 §4.1](https://github.com/NVIDIA-RTX/Streamline/blob/main/docs/ProgrammingGuideDLSS_RR.md) 还要求带噪光追颜色、漫反射与镜面反照率、法线和粗糙度等引导，镜面运动可用专门矢量或命中距与矩阵表达。这里借鉴输入设计，未调用 SDK。
- [AMD FSR2 的 reactive 与 transparency/composition 掩码](https://gpuopen.com/manuals/fidelityfx_sdk/techniques/super-resolution-temporal/) 可提示减少不可靠历史。透明前后差色只能反映发生了变化，无法给出背面、厚度或多层顺序。
- [Deep Shading](https://arxiv.org/abs/1603.06078) 研究由屏幕属性拟合效果。[KPCN](https://la.disneyresearch.com/publication/deep-learning-denoising/) 研究预测滤波核，[分量去噪](https://studios.disneyresearch.com/2021/07/30/deep-compositional-denoising-for-high-quality-monte-carlo-rendering/) 和 [表面与体积联合去噪](https://research.nvidia.com/publication/2023-03_joint-neural-denoising-surfaces-and-volumes) 支持分开重建不同信号的思路。它们没有验证本项目的透明材质。
- [G-buffer 引导的实时风格迁移研究](https://eprints.whiterose.ac.uk/id/eprint/209827/) 使用深度、法线和边缘帮助稳定风格。[实时神经外观模型](https://research.nvidia.com/publication/2023-05_real-time-neural-appearance-models) 也展示了专用硬件下在材质内执行解码的路线。哪种调度合算取决于覆盖率、硬件和可替代的工作量。

## 2　先查现有证据

RTX 5070、D3D12、Unity 6000.7.1f1 的历史 CSV，2048²，组内 6 轮 × 12 样本。下列是带同步读回的整次请求墙钟中位数，括号为 P95，单位 ms。对照场景与协议各异，只在行内比较。T2、T4 的 CSV 只保存总时长。

| 记录 | A | B | 可支持的判断 |
|---|---:|---:|---|
| [L4.8](../Neural%20Opaque/Offline~/results/L48/timing.csv) | PBRToon 0.905 (1.290) | Probe 2.727 (3.572) | 同轮比值 2.87–3.21，复杂探针路径值得拆。Direct 为 1.311，不能给所有网络套同一倍数 |
| [L5](../Neural%20Opaque/Offline~/results/L5/timing.csv) | Probe 2.716 (3.283) | ProbeCache 1.816 (2.315) | 缓存是实际竞争基线 |
| [T2](../Neural%20Transparent/Offline~/results/T2/timing.csv) | 实时 1.602 (1.972) | 缓存 0.799 (0.998) | 预设方向矩已经省掉约一半墙钟 |
| [T4](../Neural%20Transparent/Offline~/results/T4/timing.csv) | A 直透 0.772 (0.845) | B 焦散 0.813 (0.925) | 接收器同轮差方向不一致，未分辨稳定差异。不能给全屏推理预支这段时间 |

这些记录没有测大量物体时的 Draw Call、SRP Batcher 或透明排序成本。合批主要减少提交与状态切换，全屏化也不会自动消除片元计算。[L5 掠射对照](../Neural%20Opaque/README.md) 说明必须先对齐遮蔽模型与教师。[T4 fit.json](../Neural%20Transparent/Offline~/results/T4/fit.json) 的直透全域误差为 27.50%，与旧说明中的 35.1% 不一致，这里取机器报告。T4-B 对光子的全域 / 阴影区误差仍有 16.17% / 57.37%。

## 3　P0 实测

### 3.1 相同输入能否对应四种不同答案？

[光子参考的生成方法](../Neural%20Transparent/Offline~/t4_shadow.py) 固定一个水晶球、同一份光空间前深度与直透 RGB，在 0.35、0.80、1.35、2.10 m 四个接收距离输出 96² 光子图。对任意看不到距离及其替代信息的确定性函数，四次输入相同。每像素输出四张目标的算术均值已经最小化平方误差。

即使允许这个均值事先看完所有目标，误差仍有 **全域 10.83%，阴影区 71.42%**。仅对这四张等权、有有限采样噪声的图成立。它说明需要随接收面变化的信号，不能据此断言必须新增厚度 RT。T4 已经用接收点世界位置变换到光空间求距。完整相机画面也可能间接包含距离线索。

### 3.2 在保留的前向读回上测试覆盖与优化

- **风格目标**沿用 [L4.8 读回](../Neural%20Opaque/Offline~/compare_l48.py) 的 aligned.bin，384²，PBRToon 中性正面散射 → 压缩 0.8 的正面散射。15°、60° 训练，110°、155° 留出。单球、固定材质、关环境与高光。参数法由几何 N·L 预测压缩余弦 u，再查同一份 SSS LUT。解析对照用 u = μ / √(0.04 + 0.96μ²)，两者都按原实验名义曲率查表，网格导数仍有差异。
- **透明目标**沿用 [T4 读回](../Neural%20Transparent/Editor/TransparentShadowT4Check.cs)，256²，整张 T4-A → T4-B。泡膜、油膜、磨砂、紫晶四帧训练，冰晶、镀膜与换机位的四个紫晶高度留出。高度标签是物体世界 Y，区别于上节的接收距离。教师含透过球体看到的背景变化，不能将 A→B 的改善解释成物理精度提高。
- 两个任务独立训练。所有数字为留出帧合并后的线性 HDR NRMSE，即 ‖预测−目标‖₂ / ‖目标‖₂，再跨种子或采样相位取中位数。不同任务的分母不同。交互页同时给出原样误差占比、静区漂移、范围和第一轮逐帧图。

| 输入和输出 | 风格 | T4 焦散 |
|---|---:|---:|
| 保留前向 | 54.13% | 11.02% |
| RGB → 覆盖 RGB | 3.62% | 19.57% |
| RGB → 对数残差 | 1.89% | 33.00% |
| 加 3×3、9×9 RGB 均值 → 对数残差 | 2.98% | 13.73% |
| 加正背面光照及视向余弦 → 对数残差 | 7.10% | 无同帧引导 |
| N·L → 网络参数 → LUT | 2.04% | — |
| N·L → 解析参数 → LUT | **0.30%** | — |
| 1/16 点样本 → 双线性残差 | 7.44% | 10.87% |
| 1/4 点样本 → 双线性整图 | 10.63% | 22.75% |
| 1/4 点样本 → 双线性残差 | 5.14% | 9.26% |
| 同预算残差 + 线性细化 | 3.98% | 9.26% |
| 同预算残差 + 小网络细化 | 3.16% | **8.76%** |

**判断。** 简单风格公式继续解析求值。参数法的价值在限定影响范围，未知材质或多个风格还需实测。当前训练集很小，几何输入在逆光方向外推不稳。T4 中颜色网络在留出高亮区容易过修，单纯增大局部上下文没有超过原样保留。稀疏样本帮助更大，网络相对双线性再降低约 5.4% 的误差，但首轮 Y=0.65 的单帧出现退步。没有证据支持把整个画面交给一个网络。

**实验约束。** RGB 模型在 log1p 域学习，两个 16 宽 ReLU 隐层，Adam 1200 步，种子 17、31、53。稀疏实验从现成目标按步长 2 或 4 取单点，遍历所有格点相位，缺失点不参与采样。细化输入为前向 log RGB、插值差值、其 3×3 均值和局部绝对幅度，按幅度限制修正，锚点保持不变。线性对照使用同一输入和目标做最小二乘。**这些锚点需要额外着色**，这里只模拟可获得的信号。最终帧差值包含折射后的效果，运行时直接采样接收面并不等价。没有把教师全帧、误差掩码或留出帧用于训练。

## 4　Lab 中的资源与排序

按当前工作树 [PC_Renderer](../../../Settings/PC_Renderer.asset)、[TransparentFeature](../../Special/Renderer/Transparent/README.md)、[相机 Pass](../../Special/Renderer/Transparent/TransparentCameraPass.cs)、[光空间 Pass](../../Special/Renderer/Transparent/TransparentLightPass.cs) 和 [SSGI](../../Shaders/PostProcess/SSGI/SSGIFeature.cs) 静态核对。实际读回用隔离 Renderer，未证明生产相机已绑定这些数据。

| 时机 | 能取什么 | 能做什么、有何缺口 |
|---|---|---|
| 250，不透明之前 | 主光 ShadowColor RGBA16F、ShadowDepth R16F、投影范围和矩阵 | 可服务接收面。配置 256²，T4 隔离测试 512²。相机剔除集可能漏掉离屏投射体 |
| 不透明之后、透明前快照之前 | 当前线性 HDR、按需申请的相机深度与法线、主光 | 在这里修正接收面或重着色，后续折射才能看到。Forward 不保证有反照率、材质 ID、镜面分量和粗糙度，需显式输出或按 ID 查表 |
| BeforeRenderingTransparents − 1 | ColorBeforeTransparents，按 TransparentHDRColor 写入的 ViewTransmission，RGB 透射率、A 正眼深 | 快照不承诺 mip 链。T4 独立测试用带 mip 的 _BackgroundTex，需要明确绑定与粗糙过滤成本 |
| 500，透明后 | 已混合 HDR，参与 TransparentDepth / TransparentNormal 的最近层私有深度与世界法线 | 同事件需排在生产者之后，先比较不透明深度与有效位。不能让本轮透明材质倒读，也不能从最近层推断完整背面 |
| 550，当前 SSGI 合成设置 | SSGI 可能复用透明前快照，依模块启用情况变化 | 确认要改哪一版底图。写回一次，避免重复加光或使透明前后版本不一致 |

[UnifiedTransparentT4](../Neural%20Transparent/Runtime/UnifiedTransparentT4.shader) 只有 Forward 与两个光空间标签，没有上述三个相机采集标签。仅开启 Feature 无法使它贡献这些像素。另有两个需要先排除的误差来源。

1. [T4 接收端](../Neural%20Transparent/Runtime/TransparentShadowT4.hlsl) 从双线性采样的 alpha 解包离散光学码。轮廓处插值可能生成不存在的码，Max 标签、乘积透射与 Min 深度也可能来自不同物体。应比较同层点读标签与连续 RGB 过滤。离线色散、外圈增益和运行时的 dispNorm、邻域覆盖调制也需对齐。
2. 前后表面厚度只在可配对的封闭物体上有明确意义。光空间厚度与相机射线厚度不同。仅把 R16F 改 RG16F 并沿用 Min 混合无法同时得到 minZ 和 maxZ。先验证配对与深度写入，再比较信息收益。

## 5　P0 时的候选设计（历史记录）

| 路径 | 必需信号与可选消融 | 教师与网络输出 | 合成与回退 |
|---|---|---|---|
| P1 风格覆盖，优先 | 深度可见性、表面/部位 ID、真实法线、基础色或可查的材质表、L/V、主光可见性、风格控制。另测去 ID、去局部坐标、去遮挡 | 同场景多光向的美术规则与局部手工标注。预测分界偏移、过渡宽度、高光形状和色板权重 | Shader 生成指定分量。若持有旧分量 B，可用 C′=C+w(B′−B)。全表面替换仅限能完整重建的标记对象。遮挡、无效 ID 或缺输入令 w=0，保留原 alpha |
| P2 物理增强 | 接收深度重建世界位置、光空间深度差、直透率、有效性、稀疏聚光样本。消融厚度、法线、光学标签与采样密度 | 离线高采样光子或路径参考，T4-B 仅做调通教师。预测局部重建核或有界的接收照度差 ΔE | 透明前以接收面响应计算 ΔL，仅替换直射透射项，保留环境与自发光。低置信回到直透。重折射或多层错配需另取有效路径 |
| P3 透明后修正与时域 | 前后 HDR、最近透明层、覆盖/反应掩码。时域再加运动、前帧深度、曝光、抖动、历史有效性 | 多帧高质量配对。预测局部残差、重建权重或历史接受度 | 仅修正最终可见信号。切镜、尺寸改变、反遮挡、速度缺失时清历史。不能补回从未采集的离屏内容 |

**建议先做 P1 的双材质反例。** 让两个表面拥有近似相同的前向颜色，分别要求不同的分界和高光。固定视角换光，再固定光旋转物体并制造遮挡。用规则/LUT、RGB 残差、带 ID 的参数网络、稀疏网络四组对照。按整件材质、镜头与光向留出，记录目标区误差、非目标漂移、边界泄漏和运动闪烁。缺少语义时不能区分的两个目标应能在加 ID 后分离。若规则已胜出，保留规则。

**性能验收。** 在隔离 Renderer 同场景比较普通前向、当前缓存材质、完整前向加修正、简化前向加局部重着色。测 1080p 与 1440p，覆盖率 5% / 25% / 75%，分别记录 ID 重绘或 MRT、特征准备、稀疏着色、推理、合成、整帧 GPU 和 CPU 提交、批次、峰值显存。预热后交错反序计时，报告中位数、P95 和块间波动。等质量总成本须低于缓存基线，或在相同预算下显著改善留出画面。

1080p 一张 R32_UINT 约 7.91 MiB，RGBA16F 约 15.82 MiB。只算一次 HDR 读写与一次 ID 写读已约 47.46 MiB/帧逻辑流量。P0 细化 10→16→16→3 每像素 464 MAC，全屏约 0.96 GMAC，未含准备与访存。1/4 是昂贵样本数，细化仍逐像素执行。先比较跳过空 tile、半分辨率和直接 LUT。使用 [TransparentFrameResources](../../Special/Renderer/Transparent/TransparentFrameResources.cs) 当前相机句柄声明读依赖，独立写目标，按 [Unity RenderGraph 文档](https://docs.unity3d.com/cn/current/Manual/urp/render-graph-blit.html) 评估切换 cameraColor 以省去拷回。

## 复现

在本目录用 Python 3.12 安装 [依赖](Offline~/requirements.txt)，运行 `python -B Offline~/p0.py`。输出固定在 `Offline~/results/P0/`。只读同级实验，输入摘要写在 report.json。若缺少未入库的读回，需在包含 T4 的工作树按各自 README 先运行 Unity 的 **Compare L4.8 aligned scatter** 和 **Check T4**，光子条带由 t4_shadow.py 生成。已有 HTML 内嵌所有预览，可直接打开。
