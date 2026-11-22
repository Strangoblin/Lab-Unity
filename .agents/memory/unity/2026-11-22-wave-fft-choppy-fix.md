# Wave FFT 频率映射与 choppy IFFT 修复（2026-11-22）

## 结论

`_choppyScale` 此前完全无效，不是观感问题：`RunPrepareChoppy` 只算频域谱，没有再做 IFFT；
且 `TimeEvolve` 输出的 `Ht` 为实数，choppy 谱 `-i·k̂·H` 为纯虚数，实部恒为 0，
而 `MergeOutput` 用 `Texture2D<float>` 只读 `.r`。因此位移 XYZ 的水平分量、法线切向与 Jacobian
拿到的都是 0。

同时 `IFFT2D` 的 DIT 蝶形要求输入位反转，谱却按自然序写入，频率 bin 被置换；
中心化频谱 `k = (id - N/2)·dk` 又缺少 fftshift（空间域 `(-1)^index`）调制。
修复前实测高度场相邻相关 0.0151、过零波长 3.81 texel、低频能量占比 0.0003。

## 改动（已验证）

- `Assets/Mine/Scripts/FieldManager/Wave/WaveField.compute`
  - `IFFT2D` 新增 8-bit `ReverseBits`，加载时 `srcCoord = bitrev(t)`，蝶形恢复为自然序 DFT。
  - 输出按轴乘 `(-1)^index`，抵消中心化频谱的频移。
- `Assets/Mine/Scripts/FieldManager/Wave/WaveFieldProvider.cs`
  - `RunPrepareChoppy` 在 `Dispatch(_kPrepareChoppy)` 后补 `RunIFFT()`，与高度路径一致；
    `_ChoppyXRaw/_ChoppyYRaw` 从频域谱变为空间位移。
- 未改 `PrepareChoppy` 的 `-i·k̂` 符号：数值验证该符号在正波峰压缩 Jacobian，方向正确；
  翻转符号会把压缩移到波谷。
- 按用户要求跳过第 3 步：未调 `_HeightIntensity`、未接 `ComputeWaveFoam`、未重标定场景。

## 验证（已验证）

- IFFT 脉冲：修复前 delta(1,1) 为 ±1 棋盘（corr((-1)^(x+y))=1.0000，corr(平滑 cos)=0.0000）；
  修复后中心 bin 129（k=+1）→ 平滑 cos corr=1.0000，bin 1（k=-127）→ `(-1)^(x+y)cos` corr=1.0000。
- RenderScene 回读 `_WaveDisplacement0`：choppy X/Z rms 0.1078/0.0743（修复前 ≈7e-12）；
  高度相邻相关 0.9824，过零波长 28.45 texel，低频方差占比 0.6666；
  `corr(chX,-dH/dx)=0.7456`、`corr(chZ,-dH/dz)=0.7377`（修复前 0.0045/-0.0010）。
- choppy A/B（0 / 0.1 / 0.4）：位移 R/B rms 0 / 0.147 / 0.589；法线贴图平均角变化
  0.42° / 1.10°；RT 法线与 MergeOutput 公式平均差 0.0047°。
- Unity 控制台无 error；C# 与 compute 均重导入成功。

## 注意

- 材质 `_HeightIntensity=0.1`，几何位移仍只有厘米量级；修复后是平滑长波，法线对 choppy 的
  响应很小。`ComputeWaveFoam`（Jacobian 波峰泡沫）仍未在 Water.shader 调用。
  若要明显的 Gerstner 观感，需要第 3 步：重标定 `_HeightScale/_ChoppyScale`、调
  `_HeightIntensity`、接入波峰泡沫。
- 修复前提交态的场统计与 [2026-11-05-field-plugin-architecture.md](2026-11-05-field-plugin-architecture.md)
  记录的方向集中度读数不一致；旧读数不能作为当前代码基线。
- 复现探针：`tmp/wave_ifft_probe2.cs`、`tmp/wave_field_stats.cs`、`tmp/wave_choppy_ab.cs`、
  `tmp/wave_normal_loop.cs`；验证报告 `tmp/sessions/2026-11-22-wave-fft-fix/verify.md`。
