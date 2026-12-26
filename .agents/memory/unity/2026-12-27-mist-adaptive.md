# Mist 动态细节与自适应抖动

- 基准 `58152de`。公共库阶段 `7319974` 为 VolumeScroll 增加可选高频角度，Volume_TextureDensity 的 weightSum 重载支持小数层级。SSC 继续使用默认 0° 与整数层级。
- Mist 的 Mesh 与 AABB 开启 ±15° 交替方向。相机距离乘以基频，0.4 周期以内保留最多五层，此后距离翻倍渐隐一层，最低两层，仍受 Texture Taps 上限约束。照明探针与当前步共用层级。步长相对高度和纹理周期较小时取中点，随采样变稀恢复 Hash。无新增 Inspector 参数、RT 或历史帧。
- Unity 6000.7.1f1，D3D12，MistDemo 编辑模式，High 自动步数，贴地厚度 1 m。四机位依次为近景、斜视、主相机、固定 Scene View。960 × 540 离屏，局部雾不透明度对比各自 192 步中点参考，沿用旧参考 2%–98% 覆盖区域。高频误差为减去 σ=1.75 像素高斯平滑误差后的 RMS。旧/新依次为 0.1071/0.0559、0.2377/0.0583、0.1509/0.0325、0.1399/0.0459 个百分点。近景 1 秒后与同速平移的 RMS 差为 0.4755/0.8743 个百分点。6 步仍有颗粒，近景高频误差 0.4023/0.4262，整体 RMS 0.9683/0.8154。
- `tmp/sessions/2026-12-27-mist-effects/` 内 paired 与 adaptive 为同一机位重测。adaptive/compare.html 提供图像和误差图。VolumeChecks 22 项、SSC 两 Pass、MeshShellCheck 五 Pass 通过。未测 Play、Metal 或 GPU 耗时。动态对照使用固定时钟相位，实际项目未修改相机和场景设置。
