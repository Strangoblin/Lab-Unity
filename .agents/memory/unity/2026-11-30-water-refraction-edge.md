# Water 折射前景漏边（2026-11-30）

`PC_RPAsset` 的 `_CameraOpaqueTexture` 保持 `2x Bilinear`。Water 跨越深度边界时，改用 `TransparentFeature` 在透明绘制前已生成的全分辨率 `_TransparentColorBeforeTexture`，通过点采样让颜色与前景深度覆盖对齐。快照的 Ready 标记在执行 blit 时设置，由 URP 的 `OnCameraCleanup` 在相机结束时清零。缺少快照的相机继续采样 URP Opaque Texture。折射候选 UV 比较 NDC 深度，命中前景时回退到原像素并复用已读取的原始深度。

Metal、`PC_Renderer`、640×480 隔离场景，红色立方体在水面上方，水下用异色色块校验折射。关闭偏移的红色泄漏从 229 像素降至 0，开启偏移时从 363 降至 0；无前景控制组为 0，开启偏移时水面仍有 15,016 个非红像素变化。无快照的 `ToonOutlineDemoRenderer` 对照可正常从 Opaque Texture 取色，并复现半分辨率旧漏边。两 Pass 在 Metal 编译无 Shader 消息，C# 编译成功。产物在 `tmp/sessions/2026-11-30-water-refraction-edge-01/`。未复测真实角色、动态分辨率、XR 或其他图形 API。

描边是裁剪空间外扩的着色覆盖。把覆盖写进全局 `_CameraDepthTexture` 会改变 Hi-Z/SSGI、深度边缘检测（PBRToon Rim）、透明遮挡及 Motion 深度历史。全局只写深度时，联合读取深度和法线的算法会把后方表面的法线配给描边深度。建议用透明绘制前的可见遮挡深度单独驱动 Water 的折射回退，同时继续用几何深度和法线计算水柱与焦散。描边法线和全局深度的注册尚未实施。
