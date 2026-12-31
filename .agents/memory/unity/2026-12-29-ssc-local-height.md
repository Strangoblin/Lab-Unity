# SSC 邻域高度和固定密度峰位

- 现场反馈指出随局部高度移动中线会让云底尖锐。最终采用每层固定峰位 `centerY + (middle - 0.5) * sizeY`，上下按 Middle 比例分配局部厚度，局部归一化高度供密度剖面和环境光使用。两层、光探针、Composite 重采样共用此规则。保留 AABB 的求交、最大厚度和垂直定位。未改 Mist 或场景。
- SSC.shader 的 Columns、Height X、Height Z 在每个相机的 RenderGraph 中生成共享 RGBA16F 场。保留原覆盖密度，对反解出的厚度权重做约 1.75 m 高斯平滑。实测后以凹曲线取代离线计划的线性 22 m 映射，满权重 15 m，边缘宽度 0.04。形状频段不随距离变化，内部密度保留连续 LOD。步进抖动参考高度限制到 1.75 m。详见 [验证入口](../../../Assets/Mine/Shaders/PostProcess/SSC/Validation~/README.md)。
- Unity 6000.7.1f1、D3D12、RTX 5070，编辑模式五个 Pass 无消息。SSCColumnCheck 同密度两块纹理的 GPU 读回高度为 3.78 m、14.88 m，峰位均为 54 m，第二层限高 6 m。TierCheck 通过并恢复配置，VolumeChecks 39 项通过。SSCDensityAB 与 877027b 的 below 视角合成和缓冲、原分辨率和 1/4 分辨率重复对照均零差，版本间有差异。
- 临时对照在 `tmp/sessions/2026-12-29-ssc-local-fac2/output/compare.html`。固定风相位，仰视和侧视可见云底尖角缓解。平视长步段仍可能出现抖动颗粒与条带。未量化 GPU 耗时，未验 XR、Metal 和长时间动态。

## 2026-12-30 实景筛选

- Artistic 的 9 项参数统一作用于双层。通过 FormerlySerializedAs 沿用原第一层着色值，取消第二套材质属性。两层轴对齐，主光相位和探针偏移每条射线只算一次。Texture 管各自密度纹理与运动，Volume 管两层体积参数及第二层开关。Unity 热重载后 50 个保留字段与预期一致，TierCheck 通过临时 Unity 资产验证旧字段迁移。同体积、同机位分别只显示第一层或第二层，两组着色的 8 位输出最大差均为 1 色阶。

- 按实景反馈移除坐标扭曲和分频，仅保留双层共用的 Edge Erosion 和 Four Point Shadow。两项强度各自归零可关闭。默认值为 0.55 和 1，现场值 0.7 和 1。未保存 Renderer 和场景。采样坐标、体积步进、密度权重沿用原版。两项实现都在 SSC.shader，未向 Mist 或共用 VolumeProcessor 注入任何逻辑。
- SSC_ErosionMask 用独立 RG16F 记录两层细节，SSC_ErodeProfile 在固定中线和局部高度归一化之后削减剖面。SSC_ShadowDensity 仅替换传给积分器的遮光密度，非零权重时最多增加三个沿光探针。详见 [验证入口](../../../Assets/Mine/Shaders/PostProcess/SSC/Validation~/README.md)。
- 五个 Pass 编译无消息，SSCColumnCheck、TierCheck、公共库 39 项通过。固定相机和风相位，1024×576 双层覆盖率以 0.5 二值化，侵蚀 0.7 时开关四点均覆盖 184224 像素，逐像素一致。两项全关与改前 8 位显示图的最大差为 1 色阶。实景对照在 `tmp/sessions/2026-12-29-ssc-controls-a1bd/output/two/compare.html`。
