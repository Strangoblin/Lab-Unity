# L4.6 环境光分类与积分器选择

[复跑说明](../../../Assets/Mine/Neural/Neural%20Material/README.md) · [九张 HDR 环境对照](../../../Assets/Mine/Neural/Neural%20Material/Offline~/results/L46/compare.html)

沿用 L4 材质与 L4.5 环境网络。离线按立体角与亮度分离亮源，保留背景二阶 SH，窄光源求一次直射响应，宽光源最多四个聚类方向。自定义 .l46sky 导入器生成浮点数据纹理。无 SSGI 或 Renderer 配置变更。

Apple M2 Metal 实测九张 Poly Haven HDRI、五种材质、四种策略。与原图逐像素积分比较，整图 SH、中心、自动、四点的合并 NRMSE 为 22.49%、6.57%、6.25%、6.26%。显式方向总数 0、20、62、80。追加验证三张图自动和四点都用 36 个方向。工业区夕阳的拉丝仍有 17.44% 误差。仅验证静态分类，未测 GPU 时间、动态探针与局部遮挡。

同进程多次预览时临时 RT 可能保留深度，导致带 ZTest 的 Blit 首帧未写入。L4 系列扫描共用清屏后，三阶段连续回归通过。L4 报告一致，L4.5 各测试 NRMSE 绝对变化小于 2.5e−8。WebKit 验证 9×5 组切换。
