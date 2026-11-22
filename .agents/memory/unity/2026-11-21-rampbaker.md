# RampBaker 色带烘焙工具（2026-11-21）

## 改动

- 新增 `Assets/Mine/Scripts/RampBaker/ColorRampAsset.cs`（namespace `Mine.RampBaker`）：
  `RampStop { Color color; float position; }` 数组 + `RampInterpolation`（Linear / Constant / Ease）+
  `RampColorMode`（LinearRGB / SrgbHSV / Spiral）+ 输出分辨率 + Spiral 的 direction / turns。
  `[CreateAssetMenu]` 菜单 `Mine/Color Ramp`，源数据是唯一真相。
- 新增 `Assets/Mine/Scripts/RampBaker/RampBaker.cs`：静态 `Bake(ColorRampAsset)` /
  `Bake(stops, ...)` → `Texture2D(width×1, RGBAHalf, linear)`；`Evaluate(asset, t)` 供 CPU 求值。
  stop 先钳制、稳定排序、合并同位置（后者生效）；首尾之外按端点颜色延伸；空数组回落黑→白。
  `Constant` 为左端常量，`Ease` 为 smoothstep。
  `SrgbHSV` 在 sRGB 编码空间做最短弧色相插值；`Spiral` 沿 direction 扫并叠加 turns 圈；
  近中性端（S < 1e-4）借用另一端色相；alpha 始终线性；Linear 项目下用 `Color.gamma` / `.linear` 往返。
- 新增 `Assets/Mine/Scripts/RampBaker/Editor/RampBakerWindow.cs`：生产工具窗口
  `Tools/Color Ramp Baker...`，固定路径 `Assets/Textures/ColorRamp.asset`；源资产可在窗口内用
  `SerializedObject` 编辑；Bake / Load / Save + 色带预览（stop 刻度线）；拖入 ColorRampAsset 设为源、
  拖入 Texture2D 作为回看；Save 沿用 production-tool 模板的 `CopySerialized` 原位更新。
- 新增 `Assets/Mine/Scripts/RampBaker/RampBaker.md`。
- 2026-11-22 接入 shader：新增 `Assets/Mine/Special/HLSL/RampFunction.hlsl`（C 档，自声明
  `_RampMap`，`Ramp_Sample(t)` 按 v = 0.5 采样）；`ColorfulSphere.shader` 增加
  `Use Ramp Map`（`_RAMP_MAP_ON`）与 `_RampMap` 属性，优先级 Ramp Map > Spiral > Lerp；
  Ramp 路径直接输出线性色带，不再做 sRGB 往返。

## 验证（已验证）

- `unityctl asset refresh`：C# `compilation succeeded`。
- Editor eval 烘焙数值（全通过）：
  - 线性三段 红@0 / 绿@0.5 / 蓝@1：像素 0 = (1,0,0)、64 = (0.498,0.502,0)、
    128 = (0,0.996,0.004)、255 = (0,0,1)；格式 `RGBAHalf 256×1`。
  - Spiral 正向 红→蓝：中点 (0,1,0.001)（经过绿）；SrgbHSV 最短弧：中点 (0.991,0,1)（经过品红）。
  - Constant：t=0.251 仍为红，t=0.502 已为绿；Ease：t=0.125 为 (0.843,0.157,0)
    （u=0.25 → smoothstep 0.156）。
  - 空数组：中点 (0.503,0.503,0.503)；单 stop：全域该颜色。
- `EditorUtility.CopySerialized` 对 Texture2D 确实复制像素，且 4×1 → 8×1 尺寸变化也正确；
  `Object.Instantiate(Texture2D)` 正常；窗口引用的 `_stops` / `_interpolation` / `_colorMode` /
  `_resolution` / `_arcDirection` / `_arcTurns` 序列化属性全部存在。
- `ColorfulSphere` 的 `ramp / spiral / lerp / both` 四个关键字组合经
  `ShaderUtil.CompilePass` + `GetShaderMessages` 全部 0 消息。

## 未验证 / 边界

- 窗口未实际打开点击；Bake / Load / Save 的 GUI 流程未走一遍，落盘/覆盖对话框未实测。
- 未创建源资产或输出纹理资产；未把色带纹理实际赋给 `ColorfulSphere` 取像，采样画面未验。
- `Constant` + Bilinear 在跳变处约 1 texel 过渡；需要硬边改用 Point 会让所有模式阶梯化。
- HSV / Spiral 对 HDR 颜色只保证数学可算，不保证感知均匀。
- 输出纹理宽度是采样网格；stop 间距小于 1/width 会丢细节。

## 关联

- [[2026-11-21-colorfulsphere-spiral]]
