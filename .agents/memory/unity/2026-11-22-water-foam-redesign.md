# Water ComputeFoam 重做：波场驱动分层边缘泡沫（2026-11-22）

## 结论

旧的 `ComputeFoam` 把 `positionWS.y`（米）、`normalDiff`（无量纲）、`edge`（米）混进一个 fake
`coord` 再除以 cascade patch，尺度不可独立控制；最后一行 `sin(edge*3.14*10 + _Time.y*10)*edge`
还覆盖了前面所有采样，完全变成时间动画。

新构造以物理水深为唯一基准：

- 边界：`d = max(sceneDepth - warp, 0)`，`warp = (waveHeight*0.5 + (slope-0.5)*0.2)*_FoamScale`，
  波峰把泡沫边界推向更深处；不读 `_Time`。
- 层次：三层显式深度带 `0 / gap / 2gap`，`band = exp(-abs(d-k*gap)*10)`；
  `gap = max(0.04, _FoamScale*lerp(0.08,0.18,hNorm))`，随波高变化。
- 幅值：外层 `amp1/amp2` 由 `waveFoam` 与坡度插值；`waveFoam` 同时做破碎因子；
  接触线 `band0` 保持较实。
- 参数语义：`_FoamScale` = 空间尺度（warp + 层距），`_FoamIntensity` = 总强度（0 = 关闭）。
- 成本：`SampleWaveDisplacementWS` + `SampleWaveFoam` 共 6 次采样，与旧实现相同；3 次 `exp`。

## 改动（已验证）

- `Assets/Mine/Shaders/Render/Water/WaterFunction.hlsl`：重写 `ComputeFoam`，参数名
  `edge` → `sceneDepth`；移除 fake `coord` 与 `_Time` 项。
- `Water.md`：Foam 表改为 `_FoamIntensity`（0–2，默认 1，0 = 关闭）与
  `_FoamScale`（0–2，默认 1，空间尺度）；补充波场驱动与三层的说明。
- 未改 `Water.shader`（frag 里的 `return foam;` 调试返回保留）。

## 验证（已验证）

- ForceUpdate 重导入后，`Water.mat` 与 `InteractionWater.mat` 各 2 个 Pass `CompilePass`：
  msgCount 全 0，控制台无 error。
- 两材质 `_FoamIntensity=1`、`_FoamScale=1`、`_CausticsScale=0.002`。
- 视觉未验（GameView “No cameras rendering”）；层距/波幅系数是首版，需要画面微调。

## 注意

- `warp` 里的 0.5 系数会部分抵消 `sceneDepDf` 已包含的垂直波高；这是有意的边界波幅旋钮，
  调大更随波、调小更贴几何边缘。
- 层距过小（`_FoamScale` 低）时三层会并成一条宽带；需要更分明的层次时提高 `_FoamScale`。
- 旧 fake coord 不再受 cascade patch 影响；`_FoamScale` 现在是唯一的世界尺度旋钮。
