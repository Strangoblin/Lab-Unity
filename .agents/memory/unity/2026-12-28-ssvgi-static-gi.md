# SSVGI 静态 GI 与 Hybrid

在现有未提交的 LOD 与静态收集改动上实施。见[使用说明](../../../Assets/Mine/Scripts/SSVGIManager/README.md)、[独立补丁](../../../tmp/sessions/2026-12-28-ssvgi-static-gi/output/static-gi.patch)、[复测输出](../../../tmp/sessions/2026-12-28-ssvgi-static-gi/output/)。实际 Demo 10 个接收物体均勾 Contribute GI，自动绑定 8 份原布局，保存为 Hybrid，更新静态光照打开，120 帧 LOD、每 4 帧采样。编辑前保存临时副本核对，现场与磁盘差异仅为上一轮的组件字段迁移。临时场景与 meta 已退至垃圾桶。

- 共享网格点位 → MeshFilter 实例静态颜色 → 每相机历史与 LOD。静态缓存为每点 float4，摄像机间共享，RGB 与有效权重独立于相机历史槽位。使用滤波后的 SSGI alpha 乘朝向余弦，低于 0.015 不写入，累计权重到 8 完全采用静态结果，权重上限 32，允许继续修正。混合时同时混合预乘 RGB 与支持权重。可暂停、清空。Static 只显示静态接收者，Dynamic 暂停缓存读写，Hybrid 的选定层动态刚性物体仅使用相机历史。移动实例清空对应历史，动态首样保持正常亮度。离屏且完全落在近平面后方时保留已有 LOD。
- Metal 1080×720。CheckStaticGI 以共用网格的 Left 动态、Right 静态验证隔离，9 静 1 动。Wave 104 个点有缓存。冻结且收敛权重设 1 后两相机 Wave 同点亮度均 0.132979，切 Dynamic 为 0.033897。验证置信度拒收、回退、离屏、第二视角更新、移动失效、动态层筛选和清空。默认 Demo 另外测试冻结后离屏 180 帧，Wave 从 0.132997 到回归首帧 0.133323，稳定后 0.132997。CheckStaticSetup、CheckLodRuntime、CheckBakePipeline、CheckEvaluator、SurfacePoints 均通过，Dynamic 的 11 张 PNG 与前轮一致，Shader 和 Compute 编译 0 消息。
- 当前缓存仅在管理器运行期存在。重载场景、禁用管理器和刷新几何会清空。屏幕输入未分离静态/动态光源和遮挡，动态贡献可能被静态接收者间接观测。未验证 Player 性能、SkinnedMesh 或跨会话持久化。
