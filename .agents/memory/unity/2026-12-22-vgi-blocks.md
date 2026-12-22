# BlockLab 实例化和顶点分布

- 用户从小屋转为基础方块场景。运行时 e8a5d04，场景、诊断和回归 cd2712d。小屋只迁移序列化字段，保留单实例对照。当前 [BlockLab](../../../Assets/Mine/Scripts/SSVGIManager/Demo/BlockLab.unity) 的地面、墙、隔板、四方块和灯板全部接收。11 个 MeshFilter 共用一份 6,534 顶点的细分立方体。计算和绘制按同层同网格的连续区间组织。GPU Instancing 用在 VGI 重绘。移动单实例仅清零相应历史，布局改变会全部重建。
- Unity 6000.7.1f1 / Metal。960×640 预览中 11 个实例都有观测，一批 71,874 槽。已知色实例化和逐个绘制的两块主方块亮度误差小于 0.002 的像素为 45,127/45,127。色光和灯板交换后左右主方块红蓝主通道反转，关掉两组彩灯后受光下降。URP 17.7 Lit 面板必须使用 RealtimeDirectEmission，单设 _EMISSION 在材质验证后会被关闭。
- Display 中 Vertex Distribution 通过真实顶点索引绘制深度测试的点。青色有历史且未过期，橙色缺测或过期。Inspector 调 Vertex Radius。编辑器按要求保持打开，不覆盖现场未保存更改。
- 复现见 [README](../../../Assets/Mine/Scripts/SSVGIManager/README.md#复现)。`tmp/sessions/2026-12-22-meshgi-bfd0b10b/output/index.html` 已用 WebKit 仅访问单个 HTML 验证，12 图、72 种组合通过。两场景各 12 组正式更新组合通过。全绑定场景没有足够的天然回退像素，另在预览副本排除地板验证回退。全绑定 Hybrid 与 Vertex 匹配 60,162 个亮像素，排除地板后与 Screen 匹配 25,818 个回退像素。未测独立构建及 GPU 耗时。
