# Wave 场说明与 Water 手册归位（2026-11-22）

## 改动（已验证）

- 新增 `Assets/Mine/Scripts/FieldManager/Wave/README.md`：
  - 输出契约（`_WaveDisplacement0..2` RGB=XYZ 米 / A=foam、`_WaveNormal0..2`、`_WavePatchSize0..2`、
    Valid/Time/Version）、`WaveField.hlsl` 四个采样入口、Compute 绑定。
  - 文件职责、每帧管线（InitSpectrum → TimeEvolve → 高度 IFFT / 两轴 choppy IFFT → MergeOutput）。
  - 数学要点：Phillips 谱、色散、choppy `-i·k̂·H`、IFFT 位反转 + 中心频谱 fftshift、
    MergeOutput 的位移/法线/Jacobian foam。
  - Provider 参数表（代码默认与场景覆盖）、调律（U→λ、texels/λ、RMS 缩放、`Q=choppy/height`）、
    验证基线、约束与 2026-11-22 修复记录。
- 删除 `Assets/Mine/Shaders/Render/Water/WaterTuning.md` 及其 `.meta`（trash
  `20261122-214458-072104` / `20261122-214505-83841b`）：用户要求调参内容归 Wave 场说明，
  不再保留 Water 专属手册。
- `FieldManager/README.md` 的 Wave contract 增加指向 `Wave/README.md` 的链接；
  `Water.md` 顶部链接从已删除的 WaterTuning.md 改为 Wave README。
- `Water.md` 的 Foam/Caustics 表按用户最终 shader 更新（见
  [2026-11-22-water-tuning-params.md](2026-11-22-water-tuning-params.md)）。

## 验证（已验证）

- 纯文档 + 文件删除；重导入 Water shader 后对两个材质各 2 个 Pass `CompilePass`，
  msgCount 全 0，控制台无 error。
- 视觉未验：GameView 仍为 “No cameras rendering”。

## 注意

- Wave README 是 Wave 场参数的权威说明；Water 材质侧参数仍在 `Water.md`。
- 调参内容刻意不写死预设，只给映射与症状表；量化基线见
  [2026-11-22-wave-fft-choppy-fix.md](2026-11-22-wave-fft-choppy-fix.md)。
