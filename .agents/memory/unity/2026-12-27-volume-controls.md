# SSC 与 Mist 的 Texture 分组

- 公共库提交 `0d28796`。VolumeScroll 在 scrollC.z 传递 1 − 2 × Sparsity，Volume_TextureDensity 在原总权重内重新分配基础频率与细节权重，保留小数 LOD 淡出和单 tap 回退。Fluidity 按 0.15 × 层序号调节相对速度，Direction Angle 让细节层相对 Rotation 交替偏转。
- SSCFeature 的 Texture 分组共用 Texture Taps，其他控件按两层分列。Mist Field Provider 的 Local Fog → Texture 包含同一个采样上限及该雾层独立的参数。两边保留序列化键，既有设置读回的默认值分别为 0.5、1、0° 与 0.5、1、15°。全局雾不采纹理。
- Unity 6000.7.1f1 批处理模式，D3D12，未进 Play。公共库 23 项 GPU 检查、SSC 两个 Pass、Mist 五个 Pass 及 MeshShellCheck 通过。离屏 640 × 360 验证 SSC 第一层、第二层、Mesh、AABB 的三项控件都有响应，单 tap 下稀疏度两个极值的图像一致。验证已恢复临时设置，原场景的 21 步保留。面板字段由 SerializedObject 和自定义 Editor 校验，未在桌面观察布局。证据在 `tmp/sessions/2026-12-27-volume-controls/`。
