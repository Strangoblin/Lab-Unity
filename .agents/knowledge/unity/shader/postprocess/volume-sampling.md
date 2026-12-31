# 体积采样与合成

## 边界与高度

[项目 SDF 库](../../../../../Assets/Mine/Special/HLSL/MathProcessor/SDFFunction.hlsl)的图元函数输出覆盖度。中心为 1，边界与外部为 0。射线求交和步长计算需要几何距离，不能直接使用这个值。

- 位置与半尺寸使用相同单位。盒体取 `q = abs(p) / max(abs(halfSize), 1e-6)`，覆盖度为 `saturate(1 - max(q.x, max(q.y, q.z)))`。矩形取两个轴。非均匀盒沿任一轴走到半程都应得到 0.5。用最短半轴统一归一化会使长轴内部出现平台。
- 水平边缘与垂直剖面分开控制。只想羽化 XZ 时选圆或矩形，三维盒还会衰减上下表面。覆盖度平滑宽度随半尺寸缩放。
- [高度剖面](../../../../../Assets/Mine/Special/HLSL/VolumeProcessor/VolumeSamplingFunction.hlsl)先按峰值位置生成分段线性权重 `r`，再取 `pow(max(r, 0), max(1e-5, 1-thickness))` 并饱和。厚度 0.5 对应平方根。例如距峰值半程时输出约 0.707，单位半圆同一位置约 0.866。调厚度改变剖面形状，并不直接移动几何边界。

## 光照与合成

[双瓣散射](../../../../../Assets/Mine/Special/HLSL/VolumeProcessor/VolumeLightingFunction.hlsl)先把 HG 相位除以正向取值，再加非负的各向同性项。正向值为 `1 + secondary`。若改为归一化混合，峰值及外圈亮度都会改变。向光、侧光和背光应分别比较。密度剖面、沿光线的探针遮挡和最终透明度应单独观察。

[SSC](../../../../../Assets/Mine/Shaders/PostProcess/SSC/SSC.shader)按射线进入盒体的先后处理云层，输出预乘颜色与覆盖率。合成为 `scene * (1 - a) + cloud.rgb`。若再给云色乘一次 alpha，薄云和上采样边缘会偏暗。检查低分辨率输出时要区分天空、近景遮挡轮廓和无有效邻居的回退。

[质量档](../../../../../Assets/Mine/Shaders/PostProcess/SSC/SSCFeature.cs)的默认每层步数和降采样除数依次为 32/3、64/2、128/1。实际测试要记录自定义覆盖、启用层数和输出尺寸。比较提前退出时同时检查空域、满密度和边缘，不能用一张低覆盖画面推断最坏成本。

## 版本边界

当前 SSC 在每层盒体中固定密度峰位 `centerY + (middle - 0.5) * sizeY`，邻域平滑只调局部厚度。先按峰位上下的有效厚度归一化，再处理边缘侵蚀。四点遮光只改变传给光照积分的密度。验证时固定机位和风相位，单独切换遮光，检查覆盖率是否变化。两层共用着色参数，各自保留体积和纹理设置。这些局部处理留在 SSC 内，见[验证说明](../../../../../Assets/Mine/Shaders/PostProcess/SSC/Validation~/README.md)。

2026 年 10 月的整体列密度重构已撤回，当时单独保留的自适应高度也属于旧版记录。后续 SSC 和 Mist 共用体积采样库。当前 SSC 从 AABB 求交，旧云壳体的验证数据不代表现行路径。Mist 的地表、状态场和壳体高度由[自身实现](../../../../../Assets/Mine/Scripts/FieldManager/Mist/README.md)管理。
