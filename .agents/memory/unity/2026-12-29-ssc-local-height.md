# SSC 邻域高度和固定密度峰位

## Height Smoothing 滑杆

- Texture 下两层共用一个 0–1 滑杆，缩放两轴采样偏移。1 沿用 0770d6a，0 旁路邻域采样，保留高度映射与固定中线。当前 PC_Renderer 读到默认 1，未保存 Renderer 资产。
- D3D12 五 Pass 零消息，TierCheck 面板、参数钳制和恢复通过。SSCColumnCheck 在 0、0.5、1 的小块高度分别为 14.88、12.43、3.78 m，峰位均为 54 m。默认值对照 0770d6a 的 below 视角，原分辨率与 1/4 分辨率的显示和云缓冲四组逐像素一致。

## 局部高度初版

- 现场反馈指出随局部高度移动中线会让云底尖锐。最终采用每层固定峰位 `centerY + (middle - 0.5) * sizeY`，上下按 Middle 比例分配局部厚度，局部归一化高度供密度剖面和环境光使用。两层、光探针、Composite 重采样共用此规则。保留 AABB 的求交、最大厚度和垂直定位。未改 Mist 或场景。
- SSC.shader 的 Columns、Height X、Height Z 在每个相机的 RenderGraph 中生成共享 RGBA16F 场。保留原覆盖密度，对反解出的厚度权重做约 1.75 m 高斯平滑。实测后以凹曲线取代离线计划的线性 22 m 映射，满权重 15 m，边缘宽度 0.04。形状频段不随距离变化，内部密度保留连续 LOD。步进抖动参考高度限制到 1.75 m。详见 [验证入口](../../../Assets/Mine/Shaders/PostProcess/SSC/Validation~/README.md)。
- Unity 6000.7.1f1、D3D12、RTX 5070，编辑模式五个 Pass 无消息。SSCColumnCheck 同密度两块纹理的 GPU 读回高度为 3.78 m、14.88 m，峰位均为 54 m，第二层限高 6 m。TierCheck 通过并恢复配置，VolumeChecks 39 项通过。SSCDensityAB 与 877027b 的 below 视角合成和缓冲、原分辨率和 1/4 分辨率重复对照均零差，版本间有差异。
- 临时对照在 `tmp/sessions/2026-12-29-ssc-local-fac2/output/compare.html`。固定风相位，仰视和侧视可见云底尖角缓解。平视长步段仍可能出现抖动颗粒与条带。未量化 GPU 耗时，未验 XR、Metal 和长时间动态。
