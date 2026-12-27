# VolumeProcessor 接入约定

先引入 URP Core，再引入 `Assets/Mine/Special/HLSL/VolumeProcessor.hlsl`。入口只依赖通用数学、Core VolumeRendering 和 RayStep 的几何运算。纹理、灯光、相机深度、层序和 RenderGraph 由调用方提供。

## 空间与射线

- `Volume_CreateSpace` 接收世界空间中心、XYZ 完整尺寸（米）和局部到世界的单位四元数。中心对应 UVW 的 (0.5, 0.5, 0.5)。`Volume_LocalRay` 只对射线做刚性变换，方向应归一化。
- `Volume_BoxInterval` 返回原始近远距离。相机在盒内时保留负的近点。将原始区间与可见区间分别传给 `Volume_BeginMarch`，使场景深度只截断采样，不改变前方采样格。
- `Volume_UVW` 用于规则盒体。`Volume_GroundUVW` 将 Y 替换为离地高度除以层高。地面与采样点必须使用同一局部高度基准。贴地网格需要在观察点和光探针各自所在的地表位置查询地面，并使用雾场局部坐标采纹理。现有 `Volume_March` 专用于盒体，未绑定地表数据。

## 密度、光照与积分

1. `Volume_Sample` 使用局部 XZ 米制坐标和独立的 UVW，前者控制纹理频率，后者控制剖面与边缘。传入可循环的 2D 纹理，读取 R 通道。frequency 单位为周期/米。edgeFade 按半尺寸归一化，支持圆形、矩形、盒形和关闭。
2. scrollA.xy、scrollA.zw、scrollB.xy、scrollB.zw、scrollC 分别为五个频段的 UV 偏移。相邻频率倍率依次为 2.02、2.23、2.41、2.62。SSC 和 Mist 复用 `Mine.Rendering.VolumeScroll.Compute`，以双精度累计相位后取小数，默认速度倍率依次为 1、1.15、1.30、1.45、1.60。频段 i 的速度倍率为 1 + 0.15 × i × fluidity，i 从 0 起算。可选的 `detailSpreadDegrees` 默认为 0，非零时四个高频层在基础方向两侧交替偏转，先旋转速度再计算循环相位。
3. 每层预先调用 `Volume_PrepareLight`。主光与观察方向均用局部单位向量，颜色为线性值。lightDistance 和 softness 以米计，分别决定光探针偏移与消光长度。双色权重来自探针遮光，方向项叠加归一化 HG 与各向同性散射。
4. 每条射线以 `Volume_Empty()` 开始。将正整数步数和 [0,1) 抖动传给 `Volume_BeginMarch`。将步进状态、透射率早停阈值与累计结果按前后顺序传给各层 `Volume_March`。四段 LOD 的累计步数上界为 ceil(步数 × 段号 / 4)。自定义采样路径也可单独调用 `Volume_Radiance` 和 `Volume_IntegrateStep`。
5. `VolumeResult` 保存预乘散射 RGB 与透射率 T。最终颜色为 RGB + T × 背景。使用覆盖率的消费者在输出时转换为 1 − T。

## 纹理参数传递

`VolumeScroll.Compute` 将最后一层相位写入 scrollC.xy，将 1 − 2 × sparsity 写入 scrollC.z。调用方分别赋给 `VolumeSamplingParams.scrollC` 和 `detailBias`。偏置为 0 时保留原频段权重。正值把基频权重转给高频，负值反向转移。首层细节未完整出现时按其有效权重渐变，只剩基频时仍能得到完整样本。相同 LOD 下，稀疏度不改变常量纹理的密度。

## Mist 接入

Mist 用 `Volume_LocalRay` 转到雾场的吸附中心，观察点和光照探针分别调用 `Volume_GroundUVW`。两种模式先裁剪到相机可见区间，再用 `Volume_BeginMarch` 分配全部步数。`Volume_TakeStep` 返回当前距离与到网格末端裁剪过的步长，并推进一次。调用者将循环限制在 stepCount 内。SSC 采用裁剪步长，Mist 的随机采样点代表整个采样格，用完整 stride 积分。

`Volume_TextureDensity` 的额外输出 weightSum 为实际频段权重和。传入小数 LOD 时只对最高一层按小数部分加权，仍受 tapCount 限制。Mist 除以该值，避免均匀纹理随 LOD 改变亮度。SSC 沿用原权重。`_MistBufferTex.a` 保存透射率，`_SSCCloudTexture.a` 保存覆盖率。

运行 `unityctl script execute -f Assets/Mine/Special/HLSL/Validation~/VolumeChecks.cs` 可验证映射、边缘、散射和均匀介质的 GPU 积分。
