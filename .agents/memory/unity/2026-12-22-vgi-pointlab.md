# PointLab 静态表面点

- 运行时与烘焙器 d1193b8，演示与验证 efbe733。见 [SSVGI 说明](../../../Assets/Mine/Scripts/SSVGIManager/README.md)。本轮保留原有 BlockLab 和小屋。编辑器打开 PointLab，VGI 的 Vertex Distribution 为独立 GI 点。
- 静态可见几何按三角角点展开，TEXCOORD3 存重心坐标与局部分区寻址。每个平滑连通区域在稠密候选集上执行 FPS，包围盒保守登记紧支撑半径内的点。原型 Renderer 共用现有历史与 Gather，片元按分区取候选和 Wendland C2 权重。Unity 内置球、胶囊、柱的源网格尺寸要从 bounds 读取。
- Unity 6000.7.1f1、Metal，固定相机 1080×720，8 帧序列。18 / 32 cm 两次独立烘焙输入 PNG 一致，6386 / 2148 槽，648822 个可见接收像素均有几何覆盖，缺有效观测 756 / 763 个，灰度 MAE 0.001535 / 0.003294。原始输出保存在 tmp/sessions/2026-12-22-pointlab-0c363e9e6b3b43bd9dd01da464e8e167/output/index.html，WebKit 仅授权单页可解码全部 16 图。按 README 的 Compare 重新生成即可替换本次临时证据。原模式 Blocks 单批实例、逐个绘制和历史隔离回归通过。
- 凸面和规则平面内采用直线距离。未实现测地距离、相机间持久历史、动态 LOD、正式 Renderer 点解析或通用贴图网格转换。点模式仍按实例重绘，未测 GPU 耗时。
