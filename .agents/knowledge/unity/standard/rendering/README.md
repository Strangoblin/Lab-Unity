# Standard Rendering References

- [render-graph.md](render-graph.md) — Unity 6 RenderGraph API
- [rthandle-api.md](rthandle-api.md) — RTHandle lifecycle and formats
- [camera-capture.md](camera-capture.md) — SingleCameraRequest / RT / ReadPixels / PNG 完整相机取像与恢复
- [render-benchmark.md](render-benchmark.md) — GPU同步墙钟A/B采集合同、交错重复与相对耗时判读；不是逐Pass GPU计时
- [neural-material.md](neural-material.md) — 神经材质归档：嵌入 MLP 权重与方向矩缓存约定、白炉/互易/正交验收与已验证结论

## 渲染对象选择

项目约定自 2026-12-28 起适用于新增和迁移的渲染功能。材质通过 Shader Pass 的 `LightMode` 声明参与的绘制或捕获。GameObject 的 Layer 和 Tag 暂留给游戏逻辑、物理碰撞和射线检测。ShaderLab 的 `Tags` 与 GameObject Tag 属于不同机制。保留 Unity 自身的相机可见性、灯光和引擎标签约定。

- 按输出语义命名 Pass。通用深度和法线可使用 URP 标准标签。地表、障碍、互动颜色和遮罩等专用数据用各自的 `LightMode`。未声明该能力的材质默认跳过。只有能提供相同数据的 Pass 才可以互为回退。
- RendererList 用 `ShaderTagId` 选择 Pass，按绘制阶段指定 `RenderQueueRange`。不要用场景 LayerMask、层的补集或 GameObject Tag 区分效果角色。专用捕获相机的剔除范围要覆盖所有候选物体。不同输出需要独立绘制，多标签匹配列表用于可替代的实现。
- 复用实际表面使用的顶点变形、裁剪和材质参数。一个 Shader 可提供多个功能 Pass。对互斥角色，确保当前材质只启用应参与的角色。依赖历史姿态或实例数据的动态对象可由处理器显式登记并绘制。
- 验证同一网格换 Layer 后结果稳定，换角色材质后输出随之切换，未接入材质不污染专用输出。迁移已有功能时对照旧捕获与最终合成，保留已确认的游戏逻辑设置。

示例见 [Mist 地表与障碍](../../../../../Assets/Mine/Scripts/FieldManager/Mist/README.md#单层障碍) 和 [InteractionFeature](../../../../../Assets/Mine/Special/Renderer/Interaction/InteractionFeature.cs)。
