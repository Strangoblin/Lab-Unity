# Water 泡沫 / 焦散参数化（2026-11-22）

## 改动（最终状态，已验证）

- `Assets/Mine/Shaders/Render/Water/Water.shader`
  - 最终暴露 `_FoamScale`（Range 0–8，默认 2）与 `_CausticsScale`（Range 0–0.01，默认 0.001），
    并加入 `UnityPerMaterial` cbuffer。
  - 过程中曾加 `_EdgeFoamFalloff` / `_EdgeFoamScale`；用户随后改为复用已有的 `_FoamScale`
    并去掉单独的 falloff，EdgeFoam 的指数衰减直接使用 `_FoamIntensity`。
- `Assets/Mine/Shaders/Render/Water/WaterFunction.hlsl`
  - `ComputeEdgeFoam`：`edge = saturate(exp(-edge * _FoamIntensity))`；
    多层坐标 `(edge + offset) * _FoamScale`。
  - `ComputeCaustics`：`eps = max(_CausticsScale, 1e-4) * (1 + sceneDepDf)`；
    `_CausticsScale <= 0` 时 early return（0 = 关闭）。
  - 0.75 噪声权重、0.15 / 0.16 阈值仍是固定值；`ComputeWaveFoam` 仍未在 Water.shader 调用。
- 调参内容位置：最初新增 `WaterTuning.md`，按用户要求删除；调参 / 管线 / 参数说明现位于
  `Assets/Mine/Scripts/FieldManager/Wave/README.md`，`Water.md` 改链到该文件。
- `Water.md`：修正 FFT Wave / Foam / Caustics / Refraction 参数表的旧名
  （`_DisplacementScale`→`_HeightIntensity`、`_TessellationFactor`→`_Tessellation`、
  `_FoamColor`/`_Distortion`/`_MaxThickness` 移除），同步 `_FoamScale` 与焦散 early return。

## 验证（已验证）

- ForceUpdate 重导入后，`ShaderUtil.CompilePass` 对 `Water.mat` 与 `InteractionWater.mat`
  各 2 个 Pass：msgCount 全 0；控制台无 error（用户最终 shader 版本）。
- 参数绑定：`_FoamIntensity=1`；`_FoamScale` 在 `Water.mat` 磁盘序列化为 0.5、
  `InteractionWater.mat` 使用默认 2；`_CausticsScale=0.002`（材质旧值）。
  旧硬编码 eps 为 0.001，需旧观感请把材质值改回。
- GameView 截图为 “No cameras rendering”，视觉验证留给用户；截图存
  `tmp/sessions/2026-11-22-water-tuning/gameview-no-camera.png`。

## 注意

- 改 `_cascadeScales`（Wave patch）后必须回头调 `_FoamScale`：边缘泡沫采样 UV 会除以 patch。
- `_FoamIntensity` 同时是边缘带衰减率与波峰泡沫阈值（后者当前未调用）；
  `_FoamIntensity=0` 不是关闭泡沫而是最大边缘泡沫。
- Wave 场的量化基线见 [2026-11-22-wave-fft-choppy-fix.md](2026-11-22-wave-fft-choppy-fix.md)。
