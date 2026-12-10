# SSVGI 默认自动相机

- 小屋共用 `SSVGI_Pipeline` 和 `SSVGI_Renderer`。原差异来自 SSVGIFeature 只允许 Game Camera 及 Manager 必须绑定该相机。现在留空时，Base Game Camera 匹配本场景 Manager，Scene View 采用活动场景的 Manager。显式绑定优先，继续支持单相机范围。
- Manager 共享实例槽位和锚点，每台相机各自持有顶点记录、帧号和时间。接收时以实际相机层掩码检查共享锚点，接收面绘制也使用同一掩码。屏幕时域分别保留每台相机的历史，交替绘制无需互相失效。
- Unity 6000.3.14f1 / URP 17.3 的 Metal 验证中，真实 Editor Scene Camera 有 832 个顶点接收数据，连续提交五次 Game Camera 渲染后 Game 有 813 个顶点接收，Scene 的 1,416 个槽位逐项一致。取证位于 `tmp/sessions/2026-12-10-ssvgi-auto-camera-3cc2/output/verification.txt`。两个视角的采样覆盖随相机位置和视口变化。
