# NPR 深度偏移边缘光

- `RimOffset` 位于 `Assets/Mine/Special/HLSL/NPRFunction.hlsl`。调用方先引入 URP 的 `Core.hlsl` 与 `DeclareDepthTexture.hlsl`。深度声明的 include guard 控制这个入口的可见性，其他 NPR 函数可独立使用。
- PBRToon 继续传入世界空间法线、屏幕 UV 与 `_RimRange * 10`。以旧源码展开取深度的辅助函数后，计算与新入口一致。原 HLSL 与 meta 已移入项目垃圾桶 `20261129-204427-8eaf9c`。
- Direct3D 12 下验证了 PBRToon 的两组关键字以及 GrassWind、BoidInstance、RainDrops、Water 的默认变体，共 21 次 Pass 编译零错误。证据见 `tmp/sessions/2026-11-29-npr-rim-offset/output/shader-compile.json`。场景画面尚未对照。
