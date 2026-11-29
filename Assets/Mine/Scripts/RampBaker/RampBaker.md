# RampBaker — 色带烘焙工具

仿 Blender ColorRamp 节点的色带工具：任意数量的 stop（颜色 + 0–1 位置）烘焙为一张
一维色带纹理，shader 按 0–1 输入采样。

## 文件

| 文件 | 用途 |
|---|---|
| `ColorRampAsset.cs` | 源数据资产：stop 数组、插值方式、颜色模式、输出分辨率、Spiral 参数 |
| `RampBaker.cs` | 烘焙服务：静态 `Bake()` 把资产烘成 `Texture2D(width×1)`；`Evaluate()` 供 CPU 预览 / 测试 |
| `Editor/RampBakerWindow.cs` | 生产工具窗口：`Tools/Color Ramp Baker...`，编辑源资产 + Bake / Load / Save + 预览 |

## 数据模型

```csharp
[Serializable]
public struct RampStop
{
    [ColorUsage(true, true)] public Color color;   // RGBA，alpha 一起插值
    [Range(0f, 1f)] public float position;
}
```

- stop 数量不限；位置可任意，烘焙前会钳制到 0–1、稳定排序，并合并同位置 stop（后者生效）。
- 首个 stop 之前、末个 stop 之后按端点颜色延伸。
- 空数组回落到黑→白。

### 插值方式（`RampInterpolation`）

| 模式 | 段内位置曲线 |
|---|---|
| `Linear` | `u` |
| `Constant` | 左端常量，到下一个 stop 处跳变（双线性采样下为一个 texel 的过渡） |
| `Ease` | smoothstep `u²(3−2u)` |

### 颜色模式（`RampColorMode`）

| 模式 | 路径 |
|---|---|
| `LinearRGB` | 线性 RGB 直线插值（受光环境下的普通 lerp 基线） |
| `SrgbHSV` | 在 sRGB 编码空间转 HSV，色相取最短弧，S/V 线性 |
| `Spiral` | 同 HSV，但色相沿 `_arcDirection` 扫，并叠加 `_arcTurns` 整圈；色带默认 0 圈 |

- HSV / Spiral 的色相环与 Inspector 取色器一致：颜色先编码到 sRGB 再转 HSV，结果再转回线性。
- 近中性端（S < 1e-4）色相无意义，借用另一端色相，避免从随机色相起扫。
- alpha 在所有模式下都线性插值。
- `LinearRGB` 与 HSV 模式都以项目当前活动色彩空间为基准；Linear 项目下 HSV 使用 sRGB 编码值。

## 纹理契约

```text
Texture2D(width × 1, RGBAHalf, linear)
  filterMode = Bilinear
  wrapMode   = Clamp
  anisoLevel = 0，无 mip、无压缩
```

- 宽度是采样网格，不是 stop 数量：任意位置必须重采样到固定网格（默认 256）。
  stop 间距小于 `1/width` 时细节会丢失。
- 所有插值与颜色空间数学都在烘焙时写进 texel，shader 端只有一次采样：

```hlsl
TEXTURE2D(_RampMap);
SAMPLER(sampler_RampMap);

half4 ramp = SAMPLE_TEXTURE2D_LOD(_RampMap, sampler_RampMap, float2(saturate(t), 0.5), 0);
```

- 存 `.asset` 而不是 PNG，避免导入器的 sRGB / 压缩 / mip 设置介入；RGBAHalf 约 2 KB（256 宽）。
- 输出是线性颜色；若 HDR stop 参与 `LinearRGB`，half 浮点可以承载；HSV / Spiral 的 HDR 色相语义不保证感知均匀。

## 工作流

1. `Create > Mine > Color Ramp` 新建源资产，或直接打开 `Tools/Color Ramp Baker...` 点 **New**。
2. 在窗口或资产的 Inspector 里编辑 stop、插值 / 颜色模式、分辨率。
3. **Bake** 生成内存纹理并预览；**Save** 写入窗口的 Asset Path（默认 `Assets/Textures/ColorRamp.asset`），已存在且尺寸一致时原位更新、保留 GUID。
4. 把保存的纹理资产赋给材质的 `_RampMap`，按 0–1 参数采样。
5. **Load** 回看已保存的纹理；拖入 `ColorRampAsset` 设为源，拖入 `Texture2D` 作为回看目标。

## Shader 接入

`Assets/Mine/Special/HLSL/UniversalRendering/RampFunction.hlsl`（C 档，自带 `_RampMap` 声明）：

```hlsl
// 调用方需在 Properties 声明 [NoScaleOffset] _RampMap ("Ramp Map", 2D)
half4 Ramp_Sample(float t);  // t ∈ [0,1]，按 v = 0.5 采样
```

- 调用方先 include URP Core.hlsl（提供 TEXTURE2D / SAMPLER 宏），再 include RampFunction.hlsl。
- `Render/ColorfulSphere` 已接入：`Use Ramp Map` 开时直接输出 `Ramp_Sample(halfLambert)`；
  关时回退到函数路径（`Use Spiral` 控制螺旋 / 普通 lerp）。优先级：Ramp Map > Spiral > Lerp。
- 色带纹理是线性 RGBAHalf，采样值可直接进入光照；LDR sRGB 纹理由硬件解码，也可直接使用。

## 边界

- `Constant` 用双线性采样会在跳变处产生约 1 texel 的过渡；需要硬边可把纹理 Filter 改为 Point（但会让所有模式阶梯化）。
- 输出纹理保存为 `.asset` 后是普通 Texture2D；不要给它设置压缩或 mip。
- 源资产与输出纹理是两个资产：源是唯一真相，纹理是派生数据；改 stop 后需要重新 Bake / Save。
- `Ramp_Sample` 固定 `v = 0.5`；如果换成多行纹理，需要保证色带在中间行。
