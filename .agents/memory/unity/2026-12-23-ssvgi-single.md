# SSVGI 单场景固定点位

- e303694 合并 8 个网格、8 份固定布局和 3 个材质，原场景 GUID 沿用，RendererSetter 已接入 [SSVGI](../../../Assets/Mine/Scripts/SSVGIManager/Demo/SSVGI.unity)。91af38b 按授权删除各 Lab、模型资源和生成器，重写单场景检查，见 [README](../../../Assets/Mine/Scripts/SSVGIManager/README.md)。原资产在回收桶 20261223-184954-39c8c6，对应 meta 在 20261223-185032-268de9。前一项含原 BlockLab 本地改动，校验和一致。原 Display 工作区差异保留在改名后的场景，未纳入提交。
- SSVGI 缺布局即跳过该接收器。独立 SSGI Renderer 的 Vertex / Hybrid 仍需共享的原网格路径，未对其进行完整回归。测试在临时预览场景移除 Fold 绑定，确认活动点数减少 136。项目活动资源无已删 GUID 引用。
- [Metal 复测报告](../../../tmp/sessions/2026-12-23-ssvgi-e08b8381574a4d87b4fadea9523ba23e/output/index.html) 的 10 张图在 WebKit 均可见。固定相机 1080×720，迁移前后 7 份共有 PNG 逐字节相同。全场 648822 个接收像素，几何空洞 0，缺测 813。四块测试面无缺测，平均每片元候选 8.79，有观测 5.70，按权重折算有效贡献数 2.06。
- CPU 用实际表和 Wendland C2 核重建无噪声 0 到 1 横向线性渐变，平面 A/B 排除边缘一圈半径后的平均绝对误差为 0.013359 / 0.014580。当前点位和核已足以产生局部误差。未证明其为屏幕斑点的唯一来源，未修改插值结果。
