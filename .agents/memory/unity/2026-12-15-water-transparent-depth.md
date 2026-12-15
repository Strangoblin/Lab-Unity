# Water 与 TransparentDepth

- 原采集只筛选不透明队列。TransparentFeature 现在先在 BeforeRenderingTransparents 采集不透明队列的 TransparentDepth，水面折射完成后再于 AfterRenderingTransparents 收集透明队列的同名 Pass，读写同一深度附件。沿用 Renderer 各队列层设置，SSGI 默认 BeforeRenderingPostProcessing 可读取两者最近层。
- Water 的 TransparentDepth 与交互相机 DepthOnly 共用原始网格，不做细分、FFT 或交互位移。Forward 保留波浪。玻璃 ColoredGlass 在透明队列，但没有 TransparentDepth。
- Unity 6000.3.14f1 Metal，PC Forward+ 隔离副本，480 × 320。切换水面遮挡后 Diffuse 与 Specular 分别有 21400、20905 像素变化，关闭采集时回退 Opaque。折射对照图一致，测试遮挡材质在 2500 和 2501 两个队列输出一致，两个队列同时参与时仍保留不透明遮挡。Water 三个 Pass 和 GI 相关 Shader 编译通过。见 `tmp/sessions/2026-12-15-water-depth-01/output/queues.log`。未在用户主场景运行验证。
