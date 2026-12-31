# Neural Opaque 目录与金属亮边

[材质主线](../../../Assets/Mine/Neural/Neural%20Opaque/README.md) · [L5 对照](../../../Assets/Mine/Neural/Neural%20Opaque/Offline~/results/L5/compare.html)

不透明神经材质主线更名为 Neural Opaque。L0–L5 连同原目录 GUID 719d74657afea97458e3db648ed19fa4 和子资产保留。Editor 菜单为 Tools → Neural Opaque，公开 Shader 名称前缀为 Lab/Neural Opaque，批处理类名未改。透明材质由 Neural Transparent 负责。

Unity 6000.7.1f1 / D3D12，JointCheck.Regression、ForwardComparison.CaptureAligned、MomentCheck.CheckPrototype 均通过。L4.8 aligned.bin、reflection.bin 和 L5 match.bin 摘要在迁移前后一致。

L5 的 145° 金属，PBRToon 已关闭专用轮廓光，Smith 参考也没有轮廓光。平坦法线对照与参考受光范围相同，边缘镜面项衰减不同。Spec_V 对 (L·H)² 有下限，高度相关 Smith 单独使用 N·V 与 N·L。定量取样和公式说明见主线 README。
