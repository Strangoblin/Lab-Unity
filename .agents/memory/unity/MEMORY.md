# Unity 任务记忆

## 常用入口

- [Unity 知识库](../../knowledge/unity/README.md) · [渲染对象选择](../../knowledge/unity/standard/rendering/README.md#渲染对象选择) · [空间滤波](../../knowledge/unity/shader/postprocess/spatial-filter-budget.md) · [时域重建](../../knowledge/unity/shader/postprocess/temporal-reconstruction.md) · [体积采样](../../knowledge/unity/shader/postprocess/volume-sampling.md)
- [PCSS](../../../Assets/Mine/Shaders/PostProcess/PCSS/PCSS.md) · [POSS](../../../Assets/Mine/Shaders/PostProcess/POSS/POSS.md) · [交互系统](../../../Assets/Mine/Scripts/InteractionManager/README.md) · [状态场模拟](../../knowledge/unity/standard/compute/gpu-simulation.md)
- [归档时间线及验证证据](history.md)按原日期与文件名查找。日期记录反映当时版本，已撤回方案不作为当前实现依据。

## 当前上下文

- [Neural Pipeline 研究流程](2027-01-02-neural-pipeline-scope.md) 只研究风格化渲染。P2.0 逐级减少三维监督，P2.1 对照三条训练路线，P2.2 引入真实二维艺术教师。
- [Neural Pipeline P1.10](2027-01-02-neural-pipeline-p110.md) 冻结 M，额外学习艺术高光。对照两点、三点、七点监督和端点直混，复核笔形轨迹与第四景。
- [Neural Pipeline P1.9](2027-01-02-neural-pipeline-p19.md) 三维水粉教师与可复训学生。分开看网络调色和解析细节，复核换色、第四景与绕拍。
- [Neural Ambient A0–A2 轻量级环境神经光场与双材质接入归档](2027-01-02-neural-ambient.md) 解耦场景环境光场（2.62 KiB SSGI+空间先验，方向性天空可见度），实现 Opaque L6 与 Transparent T3 双向零耦合接入并阶段归档。
- [Neural Opaque L6 互易物理瓣、URP 全管线验收与阶段归档](2027-01-02-neural-opaque-l6.md) 完成视无关互易物理瓣（显式各向异性 Smith + 对称 Bernstein）、320 KiB 缓存与 URP 17 离线材质验收并归档；参数面板精简与统一接入延后至全部神经渲染研发完成后。
- [已归档 Neural 项目历史数据清理](2027-01-02-neural-archive-cleanup.md) Ambient / Opaque / Transparent 只留归档本体，历史结果数值摘要入 evidence，阶段结论与可复用约定分别留在记忆与知识。
- [Neural Pipeline P1.8.1](2027-01-01-neural-pipeline-p181.md) 以原画和视觉消融判断风格特征，改进三维教师，保留旧版与逆光、侧面对照。
- [Neural Pipeline P1.8](2027-01-01-neural-pipeline-p18.md) 三维教师与 20 组分层数据。空间检查通过，原画视觉复核未通过，优先修正明暗主次与材质表现。
- [Neural Pipeline P1.7](2027-01-01-neural-pipeline-p17.md) 三层教师职责与自由组合，分项及合并高光、笔形坐标与跨场景验证。
- [Neural Pipeline P1.6](2027-01-01-neural-pipeline-p16.md) 制作同像素光照教师，验证区域、强度、成图、艺术参数与灯塔校色。
- [Neural Pipeline P1.5](2027-01-01-neural-pipeline-p15.md) 比较调色、稳定外观、随光变化、细节的独立与联合学习，检查教师分解可靠性。
- [Neural Pipeline P1.4](2027-01-01-neural-pipeline-p14.md) 对照 RGB、表面与邻域到调色、残差和最终颜色，检查换色、换光与迁移。
- [Neural Pipeline 增强范围](2027-01-01-neural-pipeline-enhancement.md) 记录两轮架构讨论、前向 RGB 与底色边界、P1.4 对照设计。
- [Neural Pipeline P1.3](2027-01-01-neural-pipeline-p13.md) 部件与形体 ID、法线和几何消融，三光训练与顶光留出验证。
- [Neural Pipeline P1.2](2027-01-01-neural-pipeline-p12.md) 灯塔多视图生成教师、保留底色的多材质增强和两套迁移场景验证。
- [Neural Pipeline P1.1](2027-01-01-neural-pipeline-p11.md) 二维色球配对训练，单材质三维迁移、去视角对照和刻纹附着验证。
- [P1.0 多场景绕拍](2027-01-01-neural-pipeline-views.md) 冻结 48 组权重，测跨视角误差、线纹漂移与三种子分歧。
- [Neural Pipeline P1.0](2027-01-01-neural-pipeline-p10.md) 对比四种绘画风格与四种训练方法，记录排线静区漂移和硬朗分面的种子差异。
- [Neural Pipeline P0 历史调研](2027-01-01-neural-pipeline-p0.md) 保留 ANR 7.5 视频、前向读回与跨项目排序证据。旧候选路径不参与当前阶段编号。
- [Neural Opaque 目录与金属亮边](2027-01-01-neural-opaque.md) 记录不透明材质入口、迁移回归与 PBRToon 掠射差异。
- [Neural Opaque L5 掠射角对照](2027-01-01-neural-material-l5-ggx.md) 已分离视向、解码与遮蔽误差。新模型只验证了直接光，未替换运行时材质。
- [SSVGI](../../../Assets/Mine/Scripts/SSVGIManager/README.md) 的 Vertex 和 Hybrid 统一由 SSGIFeature 调度，独立入口已移除。PBRScene 已移除运行时烘焙漫射采样。
- SSC 的局部高度、侵蚀和遮光验证续记至 12 月 30 日。Mist 当前采用单层输运，双层堆积暂缓。两者的最新记录见表首。
- Unity 6 / URP 17+。核对实际 Editor、渲染后端与连接工程。Metal 与 D3D12 的证据分别判读。
- 回退使用 Git 精确路径，保留用户既有改动，不创建额外压缩备份。禁止 `git stash --all`。

## Memory 文件

同日记录按主题查阅。表中日期取自原文件名。

| 日期 | 任务与证据 |
|---|---|
| 2027-01-02 | [Neural Ambient A0–A2 轻量级环境神经光场与双材质接入归档](2027-01-02-neural-ambient.md) · [Neural Opaque L6 互易物理瓣、URP 全管线验收与阶段归档](2027-01-02-neural-opaque-l6.md) · [已归档 Neural 项目历史数据清理](2027-01-02-neural-archive-cleanup.md) |
| 2027-01-01 | [Neural Transparent T4.6 简化解析阴影方程 vs 神经性能帕累托基准](2027-01-01-neural-transparent-t46.md) · [Neural Transparent T4.5 三项投影管线缺口补齐对照](2027-01-01-neural-transparent-t45.md) · [Neural Transparent T4 透明投影与混合神经焦散](2027-01-01-neural-transparent-t4.md) · [Neural Transparent T3 三层正交艺术控制与 PBRToon 法线压缩](2027-01-01-neural-transparent-t3.md) · [Neural Transparent T2 统一透明 BSDF、单 Pass 折射与方向矩缓存](2027-01-01-neural-transparent-t2.md) |
| 2026-12-31 | [Neural Transparent T1 全光谱粗糙薄膜干涉透明 BSDF](2026-12-31-neural-transparent-t1.md) · [Neural Opaque L5 物理检查、同材质与方向矩缓存](2026-12-31-neural-material-l5.md) · [Neural Opaque L4.8 分量选源、高阶背景、动态与 PBRToon 彩色反射对照](2026-12-31-neural-material-l48.md) · [Neural Opaque L4.7 风格正交与散射法线](2026-12-31-neural-material-l47.md) · [Neural Opaque L4.6 环境光分类与积分器选择](2026-12-31-neural-material-l46.md) · [Neural Opaque L4.5 单层材质的环境积分](2026-12-31-neural-material-l45.md) · [Neural Opaque L4 共享方向分布和参数拼接](2026-12-31-neural-material-l4.md) · [Neural Opaque L3 单层通用散射、物性拟合与风格控制](2026-12-31-neural-material-l3.md) |
| 2026-12-30 | [Neural Opaque L2 椭球体积散射](2026-12-30-neural-material-l2.md) · [Neural Opaque L1.5 物性调节](2026-12-30-neural-material-l15.md) · [Neural Opaque L1 三层散射与 LUT 对照](2026-12-30-neural-material-l1.md) · [Neural Material 薄层 L0 拟合与 GPU 对照](2026-12-30-neural-material-l0.md) · [CurveManager 实时手绘、实例与扫掠分离、四组场景原型](2026-12-30-curve-manager.md) · [TerrainManager 沙漠与雪山实验及验证](2026-12-30-terrain-landform.md) · [Texture Manager 与烘焙窗口拖放修复](2026-12-30-texture-manager.md) · [VGI Manager 与 Renderer Manager](2026-12-30-project-managers.md) |
| 2026-12-29 | [SSC 局部高度、固定峰位、侵蚀与四点遮光](2026-12-29-ssc-local-height.md) · [PBRScene 接入 SSVGI，移除烘焙漫射采样](2026-12-29-pbrscene-ssvgi.md) · [Glitter 分簇光照的 Metal 修复](2026-12-29-glitter-cluster.md) |
| 2026-12-28 | [Mist 单层输运与清雾回填](2026-12-28-mist-single.md) · [地表与障碍的 LightMode 选择](2026-12-28-mist-height-passes.md) · [VGI 并入 SSGIFeature](2026-12-28-ssgi-vgi-integration.md) · [正式点烘焙器与测试入口清理](2026-12-28-ssvgi-production-baker.md) · [表面点 LOD 与双向缓冲](2026-12-28-ssvgi-spatial-buffer.md) · [增点斑纹诊断](2026-12-28-ssvgi-lod-spots.md) · [静态接收与自动绑定](2026-12-28-ssvgi-static-setup.md) · [分层静态缓存与 Hybrid](2026-12-28-ssvgi-static-gi.md) · [网格与包围盒失配](2026-12-28-ssvgi-visibility.md) |
| 2026-12-27 | [体积库与效果边界](2026-12-27-volume-geometry.md) · [双层纹理面板](2026-12-27-volume-controls.md) · [共享密度与步进](2026-12-27-volume-common.md) · [Mist 体积渲染对齐](2026-12-27-mist-volume.md) · [定向推雾实验](2026-12-27-mist-push.md) · [参数面板与全局层](2026-12-27-mist-panel.md) · [单层障碍](2026-12-27-mist-obstacle.md) · [运动捕获与占用](2026-12-27-mist-interaction.md) · [平面流场](2026-12-27-mist-flow.md) · [目标散度](2026-12-27-mist-divergence.md) · [排雾尾迹实验](2026-12-27-mist-clearing.md) · [动态与自适应抖动](2026-12-27-mist-adaptive.md) |
| 2026-12-26 | [SSC 体积公共库](2026-12-26-ssc-volume.md) · [Mist 2A 基础设施](2026-12-26-mist-phase2a-infrastructure.md) · [贴地网格](2026-12-26-mist-mesh.md) |
| 2026-12-25 | [SSC 旧云壳体实验](2026-12-25-ssc-mesh-shell-phase1.md) |
| 2026-12-24 | [SSVGI 离线评估（旧菜单已移除）](2026-12-24-ssvgi-offline.md) · [Balanced 权重](2026-12-24-ssvgi-balanced.md) · [纤维、闪粉与薄膜](2026-12-24-fiber-glitter-thinfilm.md) · [点烘焙流程](2026-12-24-ssvgi-bake-pipeline.md) · [LOD 原型](2026-12-24-ssvgi-lod.md) |
| 2026-12-23 | [拓扑生成](2026-12-23-vgi-topology.md) · [逐点生成](2026-12-23-vgi-direct.md) · [固定布局基准](2026-12-23-ssvgi-single.md) |
| 2026-12-22 | [表面点采样](2026-12-22-vgi-pointlab.md) · [VGI 单网格](2026-12-22-vgi-native.md) · [方块场景](2026-12-22-vgi-blocks.md) · [已退役的离线点位](2026-12-22-vgi-authored.md) |
| 2026-12-21 | [Scene 观察](2026-12-21-vgi-scene-view.md) |
| 2026-12-19 | [Unity 6000.7.1f1 升级](2026-12-19-unity-670-upgrade.md) |
| 2026-12-18 | [单方向探针](2026-12-18-surface-probes.md) · [均布与 LOD](2026-12-18-surface-lod.md) · [探针接入](2026-12-18-surface-gi.md) · [按面积驻留](2026-12-18-static-vgi.md) · [探针支持范围](2026-12-18-probe-support.md) · [静态小屋](2026-12-18-cottage-surface.md) |
| 2026-12-17 | [SSGI 顶点与混合输出](2026-12-17-ssgi-vertex-hybrid.md) · [漫反射隔帧更新](2026-12-17-ssgi-diffuse-cadence.md) · [PBRToon 正背光压缩](2026-12-17-pbrtoon-sharpness.md) · [点光补光与黑斑](2026-12-17-pbrtoon-fill-light.md) |
| 2026-12-16 | [Toon 合并与兼容性](2026-12-16-toon-merge.md) |
| 2026-12-15 | [Wave 焦散档位](2026-12-15-wave-quality.md) · [Water 共享深度](2026-12-15-water-transparent-depth.md) · [传播与消散速度](2026-12-15-water-propagation-dissipation.md) · [互动输入与法线捕获](2026-12-15-interaction-normal-capture.md) |
| 2026-12-14 | [Wave 互动焦散](2026-12-14-wave-interaction-caustics.md) · [水面焦散 A/C 对照](2026-12-14-water-caustics-ac.md) |
| 2026-12-11 | [水面高度焦散](2026-12-11-water-height-caustics.md) · [FFT 同源焦散](2026-12-11-water-caustics-wave.md) · [焦散贴图](2026-12-11-water-caustics-map.md) · [焦散预滤波与 RGB](2026-12-11-water-caustics-filter.md) · [SSGI 功能开关](2026-12-11-ssgi-switches.md) · [共享透明深度](2026-12-11-ssgi-shared-transparent-depth.md) · [还原与合成顺序](2026-12-11-ssgi-restore.md) · [模块面板](2026-12-11-ssgi-module-inspector.md) · [输入与顶点输出](2026-12-11-ssgi-input-output.md) |
| 2026-12-10 | [SSVGI 降频](2026-12-10-ssvgi-update-rate.md) · [纯漫反射对照](2026-12-10-ssvgi-diffuse-only.md) · [自动相机](2026-12-10-ssvgi-auto-camera.md) · [已退役的分拆实验](2026-12-10-ssgi-standalone.md) · [Renderer 配置存取](2026-12-10-renderer-setter-settings.md) |
| 2026-12-08 | [顶点接收原型](2026-12-08-ssvgi-prototype.md) · [双平面投影与视差](2026-12-08-pbrscene-projection-parallax.md) |
| 2026-12-07 | [Renderer 场景配置](2026-12-07-renderer-setter.md) · [小屋 BRDF](2026-12-07-pbrscene-cottage.md) · [小屋 APV 旧版烘焙](2026-12-07-pbrscene-apv.md) |
| 2026-12-05 | [ToonMotion 接触软度](2026-12-05-toon-contact-softness.md) |
| 2026-12-04 | [顶点动画](2026-12-04-toon-motion.md) · [双平面投影与 SSO](2026-12-04-biplanar-projection.md) |
| 2026-12-01 | [PBRToon 参数布局](2026-12-01-pbrtoon-cbuffer-sss.md) · [草片分段](2026-12-01-grass-segments.md) · [程序化草片](2026-12-01-grass-procedural-quad.md) · [草片弯曲](2026-12-01-grass-bending.md) |
| 2026-11-30 | [水面折射漏边](2026-11-30-water-refraction-edge.md) · [透明遮挡深度](2026-11-30-transparent-occlusion-depth.md) · [透明管线四分区](2026-11-30-transparent-four-stages.md) · [程序化纹理](2026-11-30-procedural-texture-hlsl.md) · [SSS 模块](2026-11-30-pbrtoon-sss-modules.md) · [屏幕描边](2026-11-30-pbrtoon-screen-outline.md) · [PBRToon 私有函数](2026-11-30-pbrtoon-private-hlsl.md) · [描边起伏](2026-11-30-pbrtoon-outline-bias.md) |
| 2026-11-29 | [空间变换与屏幕追踪](2026-11-29-transform-and-screen-trace.md) · [HLSL 分组](2026-11-29-shared-hlsl-layout.md) · [NPR 边缘光](2026-11-29-npr-rim-offset.md) · [Processor 重接](2026-11-29-hlsl-processor-reconnect.md) · [HLSL 调用入口](2026-11-29-hlsl-category-consumers.md) |
| 2026-11-27 | [MotionFeature](2026-11-27-motion-feature.md) |
| 2026-11-26 | [描边线纹对照](2026-11-26-toon-outline-speed-line.md) |
| 2026-11-25 | [运动图补帧](2026-11-25-toon-outline-stable-motion.md) · [LIC 实验](2026-11-25-toon-outline-lic.md) |
| 2026-11-24 | [描边原型](2026-11-24-toon-outline.md) · [原生运动贴图](2026-11-24-toon-outline-motion-texture.md) · [植物 Billboard 光照](2026-11-24-plant-billboard-lighting.md) |
| 2026-11-23 | [透明颜色输入](2026-11-23-transparent-color.md) |
| 2026-11-22 | [Wave 场说明](2026-11-22-wave-field-readme.md) · [FFT 频率与位移](2026-11-22-wave-fft-choppy-fix.md) · [水体调参](2026-11-22-water-tuning-params.md) · [泡沫重构](2026-11-22-water-foam-redesign.md) · [草 Billboard](2026-11-22-grass-billboard.md) |
| 2026-11-21 | [RampBaker](2026-11-21-rampbaker.md) · [球面色相插值](2026-11-21-colorfulsphere-spiral.md) · [地面接收材质](2026-11-21-coloredground-shader.md) |
| 2026-11-20 | [透明阴影迁移](2026-11-20-transparent-shadow-rename.md) · [MaskRBR 彩色来源](2026-11-20-maskrbr-camera-color.md) |
| 2026-11-19 | [Renderer 模块重排](2026-11-19-renderer-module-restructure.md) · [生产工具拖拽载入](2026-11-19-production-tool-asset-drag.md) · [彩窗 Metal 深度](2026-11-19-colorfulwindow-metal-depth.md) |
| 2026-11-17 | [仓库产物边界](2026-11-17-repo-artifact-hygiene.md) · [微法线](2026-11-17-pbrtoon-micro-height.md) |
| 2026-11-15 | [彩窗透射图](2026-11-15-colorfulwindow-cookie.md) |
| 2026-11-13 | [水体 BRDF](2026-11-13-water-brdf-refactor.md) · [云遮光](2026-11-13-ssc-cloud-occlusion.md) · [多层地面笔刷](2026-11-13-layered-ground-alpha-layers.md) · [互动接触深度](2026-11-13-interactor-contact-depth.md) |
| 2026-11-12 | [草投影撤回](2026-11-12-grass-shadow-casting-abandoned.md) |
| 2026-11-11 | [旧地形退役](2026-11-11-terrain-legacy-removal.md) · [SSGI 薄壳](2026-11-11-ssgi-thin-surface-flag.md) · [地形深度法线](2026-11-11-grass-terrain-depth-normals.md) · [草颜色图](2026-11-11-grass-terrain-colormap.md) |
| 2026-11-09 | [草地整合](2026-11-09-terrain-grass-integration.md) · [地形核心](2026-11-09-terrain-core-rebuild.md) · [IBL 解码](2026-11-09-env-ibl-hdr-decode.md) |
| 2026-11-06 | [交互多子集](2026-11-06-interaction-multisubset.md) |
| 2026-11-05 | [FieldManager 插件](2026-11-05-field-plugin-architecture.md) |
| 2026-11-04 | [水体互动 Demo](2026-11-04-water-interaction-demo.md) · [风场契约](2026-11-04-unified-wind-contract.md) · [编辑模式刷新](2026-11-04-fieldmanager-edit-mode-refresh.md) · [自录 Feature](2026-11-04-customrenderer-to-feature.md) |
| 2026-11-03 | [SSGI 历史生命周期](2026-11-03-ssgi-history-lifetime.md) · [草区块模板](2026-11-03-grass-manager-template.md) |
| 2026-11-02 | [事件面板](2026-11-02-postprocess-event.md) |
| 2026-11-01 | [天气层拆分](2026-11-01-weather-layer.md) · [透明深度合并](2026-11-01-transparent-depth-merge.md) · [渲染管线整合](2026-11-01-renderer-consolidation.md) |
| 2026-10-30 | [SSGI 统一追踪](2026-10-30-ssgi-shared-trace.md) · [PBR 模型拆分](2026-10-30-pbrfunction-models-split.md) · [HiZ 像素步幅](2026-10-30-hiz-pixel-stride.md) · [织物层](2026-10-30-fabric-km-sggx.md) |
| 2026-10-28 | [Diffuse HiZ 初版](2026-10-28-diffuse-hiz.md) |
| 2026-10-20 | [SSC 旧设计提案](2026-10-20-ssc-redesign-proposal.md) · [SSC 质量对照](2026-10-20-ssc-quality.md) · [SSC 性能基线](2026-10-20-ssc-performance.md) |
| 2026-10-19 | [ScreenWarp 初版](2026-10-19-screenwarp-v1.md) · [ScreenWarp 覆盖层](2026-10-19-screenwarp-overlay.md) |
| 2026-10-14 | [漫反射多尺度重建](2026-10-14-diffuse-multiscale-reconstruction.md) |
| 2026-10-12 | [专用调试退役](2026-10-12-interior-screen-debug-retired.md) |
| 2026-10-10 | [调试资源迁移](2026-10-10-debug-resource-migration.md) |
| 2026-10-09 | [MaskBlur 暗点](2026-10-09-maskblur-stratified-darkspots.md) |
| 2026-10-08 | [RimToon 退役](2026-10-08-rimtoon-maskblur-pbrtoon.md) |
| 2026-09-20 | [unityctl 历史问题](2026-09-20-unityctl-tool-pitfalls.md) · [RT 回读误判](2026-09-20-rt-readback-pitfalls.md) · [参数分层](2026-09-20-parameter-layering.md) |
| 2026-09-17 | [UV 比例](2026-09-17-uv-aspect-anisotropy.md) |
| 2026-09-03 | [窗口模板](2026-09-03-standard-code-window-family.md) · [材质模板](2026-09-03-render-hlsl-template-families.md) |
| 2026-08-04 | [屏幕无关焦散](2026-08-04-water-caustics-screen-independent.md) |
