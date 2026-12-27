# Mist 目标散度与 Interaction 接入依据

## 阶段 A 已验证

`0c8de3f` 在 [MistFieldProvider.Flow.cs](../../../Assets/Mine/Scripts/FieldManager/Mist/MistFieldProvider.Flow.cs) 提供 `SetTargetDivergence(rates, centerXZ, sizeXZ)`，每个 30 Hz 步读取世界 XZ 矩形的有符号 R（s⁻¹），裁到 ±30。正值排出，负值吸入。传 null 停止，重建流场后重新绑定，纹理由调用方持有。投影前减去开度乘目标。仅当有目标且 Obstacle 为 1 时，以 GPU 并查集合并相通格，通往外圈的区域允许净交换，各封闭区独立减去方程右端均值。四次额外调度，结构缓冲每格 16 字节。未实现雾量输运。

Unity 6 D3D12 编辑模式，MistDemo 128²、64 × 64 米，连续单格 ±1 s⁻¹。15 次 Jacobi 不变，RHalf 压力图 8 秒边界净流量约为目标 78.8%，换成 RFloat 后 2 秒约 86.8%，8 秒 99.97%。成对源汇净流量约零，空输入与零图的脉冲逐值相同。测试覆盖偏移矩形、障碍半阻挡、两个封闭室、孤立格无压力积累。其他分辨率收敛时间及 Metal 尚未验证。记录在 `tmp/sessions/2026-12-27-mist-source-a46174f5/output/compare.html`、`tmp/sessions/2026-12-27-mist-flow-4ad3790a/output/result.txt`、`tmp/sessions/2026-12-27-mist-panel/visual-20261227-115641/metadata.txt`。

## 后续候选，仅核对了源码

IA_Renderer 的 TransparentDepthMerge 选择透明队列 DepthOnly 参照面。InteractorObject.shader 读取 _CameraDepthTexture，含虚拟下沉、强度及饱和处理。雾可按地表 + Base Thickness 或 AABB 顶高自定义参照面。共用水、草等子集时建议雾独立计算以免替换其他参照。只读背面得到自雾顶向下的近似穿入，短物体完整占比需上下表面相交。

MotionController.cs 在 LateUpdate 写入上一帧矩阵和形变，ToonMotion.hlsl 的 Vert_WorldMotion 已有 currentWS、previousWS。建议复用投影前世界差值，按真实采样时间转 XZ m/s。MotionFeature 的 StableMotion 是带历史补帧的屏幕 UV 位移，直接驱动会产生滞后。InteractionManager 在 Update 采集，后续需处理时序并防止移动域重投影被误作物体运动。
