# TopologyLab 网格驱动分区

- 2c7c6a5 精简 SSVGI Inspector。Display 只列 Vertex GI、Base Only、Vertex Distribution、Screen Input、Frag Output。旧枚举保留供脚本调用，已有诊断只在主动切换后退出。Metal 编辑器内实际菜单与临时对象五项映射已核验，用户当前 TopologyLab 的 Samples 与未保存状态保留。

- 85a6c95 为编辑器烘焙器，9b9269b 为场景、拓扑窗口和验证。入口见 [README](../../../Assets/Mine/Scripts/SSVGIManager/README.md)。Unity 编辑器停在 TopologyLab 加权版的 Vertex Distribution。
- 在一个平滑连通片的原始顶点上双次扫描，再从 AB 路径多源传播选 C。先细分临时图并按距离场分区，最后选最接近区域加权中心的图节点作为 GI 点。两种图方法按物理路径长度限制分区候选，运行时沿用直线距离核。三条特征路径可重叠。仅反转平面对角线就使 AB 长度从 3.620 变为 2.574，沿边距离有方向偏差。
- 1080×720、Metal、8 帧、四面合计 368 点，屏幕输入 PNG 一致。Chord / Geodesic / Weighted 的 158548 个接收像素均无几何或观测空洞，线性灰度 MAE 0.002670 / 0.002472 / 0.002642。折面 736 个采样位置的跨缝候选点对 2861 / 0 / 0。只检查影响球穿过邻边曾剩 59 对。加权后弯底点数 20 → 39，固定视角误差增加。结论限当前测试面和机位，未测 GPU 耗时和运行时 LOD。
- 复跑 SurfacePoints.cs 的 Topology 可替换临时证据 tmp/sessions/2026-12-23-pointlab-768e4455424540319801cc25db6aed8b/output/index.html，单文件 WebKit 实测解码 24 图。Compare 复测也通过。旧粗网格二次归一化法线会让 2 个像素差 1 阶，验证中按相同顶点顺序复用源法线。用 EditorUtility.CopySerialized 原地刷新 Mesh 时，Metal 上旧 GPU UV 数据可能仍在，显式 SetUVs + UploadMeshData(false) 后复测，卸载新资产再加载也通过。
