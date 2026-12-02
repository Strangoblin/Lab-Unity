# MathProcessor 程序化纹理

- [ProceduralTextureFunction.hlsl](../../../Assets/Mine/Special/HLSL/MathProcessor/ProceduralTextureFunction.hlsl) 可独立引入，也由 `MathProcessor.hlsl` 聚合。一维接口采用 Blender 1D Noise 的单层 Fac 和 Voronoi 的 F1 Distance 语义。调用方先按所需频率缩放坐标。`Noise_Sine3D` 用三轴嵌套正弦输出 `[-1,1]`，可乘幅度和同空间法线做轮廓位移。
- 一维接口使用 `Hash_FracGrid11`。小整数与二进制缩放让相邻格读取同一格点时得到一致结果。初版浮点正弦与 frac/dot 哈希在 Metal 上的跨格最大差超过采样间隔。
- 用户收窄范围，NoiseGenerator 已有的 C# 三维 Perlin 和 Voronoi 由原烘焙器提供。
- Unity Metal 验证独立入口 target 2.0 和聚合入口 target 3.5，各读取 4096 个样本。一维输入覆盖负坐标、零和格点块边界，两种入口读回逐值一致。一维结果与 CPU 参考逐值一致。嵌套正弦覆盖顶点及片元路径。ScreenWarp、Plant、MaskRBR 共 7 个 Pass 编译通过。
- 临时探针和读回汇总在 `tmp/sessions/2026-11-30-procedural-texture-math/`。
