# SSC 与 Mist 共用密度和步进

- `d3b6a2d` 统一采样密度、光探针的遮光输入和单步积分。Softness 仅在沿观察方向换算光学厚度时使用。Mist 仍负责贴地剖面、状态场和全局盒交集。状态场 R/G 按无量纲密度增量解释，后续加入交互时沿用。
- `bb537ee` 把 Hash 抖动、连续距离 LOD 和裁剪步段放入 VolumeProcessor。两边都累加各细节频段与基频的差值，得到归一化纹理。旧的 weightSum 重载、四段整数 LOD 和步进游标已移除。接入见 [公共库约定](../../../Assets/Mine/Special/HLSL/Validation~/VolumeProcessor.md)。
- Unity 6000.7.1f1，D3D12，现有 MistDemo 编辑模式。VolumeChecks 32 项通过，含 1–256 范围内 14 种步数、短区间、非零抖动、探针遮光、两层光学厚度。SSC 双 Pass 无消息，TierCheck 通过。Mist 两种变体五个 Pass 通过，MeshShellCheck 三机位 24 张图，1 tap 与 5 tap 白色回退逐像素一致。四条路径复测纹理参数均有响应。
- 固定速度为 0 对比 Softness 1、5、10。相同参数下局部雾变淡，云覆盖有增加。长步穿过薄雾仍可能有颗粒。保持原场景 21 步、Softness 5、Base Thickness 1，未保存场景或修改预制体。现场记录在 `tmp/sessions/2026-12-27-volume-common/`。
