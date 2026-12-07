# PBRScene APV 烘焙分流

- PBRScene 保留逐灯 BRDF，烘焙漫射光优先读取静态 Lightmap 或 APV，旧管线回退到现有 SH。Meta Pass 沿用 URP Lit 的烘焙反射率和发光语义。双平面与视差仍待后续任务。
- 月下小屋使用专用 `CottageAPV_URP`，本机新增可选 `PBRScene APV` Quality 档。项目默认 PC 与 Mobile 保持原配置。小屋静态网格参加烘焙并以 Light Probes 收光，动态测试球按同一片探针空间取样。
- ARM Mac 的 Unity 6000.3.14f1 / Metal 隔离 Editor 运行 `AdaptiveProbeVolumes.BakeAsync()`。最终探针最小间距 0.42 m，场景为三盏 Baked 灯、两盏 Realtime 灯、零 Lightmap。关实时灯的相机对照里，测试球沿动画由暖色门廊移到青色石径。新 Meta、APV L1 Forward+、方向 Lightmap 变体编译通过。未测 GPU 耗时和移动硬件。
- 青色石灯首轮出光点被石灯顶部遮挡，移至外侧后重烘，青色照明覆盖相邻石板。验证图与烘焙日志位于 `tmp/sessions/2026-12-07-pbrscene-apv-c5d4/output/final/`。
