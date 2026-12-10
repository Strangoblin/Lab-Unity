# SSVGI 纯 DiffuseGI 验证与正式路径设计

- `SSVGIFeature` 和小屋 Renderer 去掉 AO、Specular GI 调度、设置和合成绑定。顶点、屏幕当前帧和屏幕时域继续复用 DiffuseGI。像素时域开启时请求运动矢量。Unity 当时报告小屋场景有未保存状态，保留该状态。已移除 C# 字段的旧场景序列化值在正常保存时清理。
- Unity 6000.3.14f1 / Metal 下，960 × 640 纯顶点漫反射 PNG 与早期关闭 AO、Specular GI 时逐字节一致，两个屏幕对照都有有效输出。顶点模式接收 821 / 1,416 个顶点。隔帧缓存保持且继续出图。实验数据在 `tmp/sessions/2026-12-10-ssvgi-diffuse-only-f12a/output/`。
- 优先考虑直接在锚点处重建低分辨率 `DiffuseGI.Filtered`，随后比较仅从到期可见顶点追踪的性能。效果侧验证方向性和受控多次反弹。正式 `SSGIFeature` 可保留调度、共有输入和合成，把 Screen / Vertex 作为 DiffuseGI 输出选择。生产接入前要确定材质贡献、覆盖范围、没有顶点接收时的屏幕回退，以及色彩快照与透明处理的先后关系。确实需要独立事件的模块可使用现有独立入口。见 [原型说明](../../../Assets/Mine/Scripts/SSVGIManager/README.md)。
