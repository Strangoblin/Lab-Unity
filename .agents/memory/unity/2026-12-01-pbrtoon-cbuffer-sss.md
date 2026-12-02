# PBRToon 材质参数布局与 SSS

- `UnityPerMaterial` 按当前 shader 的九个 Properties 分组排序，贴图的 `_ST` 和 `_TexelSize` 紧随所属属性。移除未声明为材质属性且没有着色引用的 `_ShadowColor`。
- 用户已回退 Forward 的细粒度拆分。沿用现有 `Frag` 和 `PBRToonDiffuseRadiance` 的组织，在漫反射入口接回默认开启的 `_EnableSSS`。关闭时沿用 Toon 或普通漫反射响应，跳过曲率与 LUT。
- Metal 对照覆盖七 Pass、八组 Forward 关键字组合及 SRP Batcher 兼容码 0。SSS 开启与改前逐像素一致，关闭与权重为零逐像素一致。沿用现有材质的开关值。见 `tmp/sessions/2026-11-30-pbrtoon-sss-layout-01/output/comparison.txt`。
- 当前描边在顶点阶段以世界空间噪声调制宽度。描边片元目前只消费 UV 与雾因子；材质统一宽度可直接从 CBUFFER 获取，若片元需要顶点调制后的宽度，只需插值一个标量。该结论来自源码，最新描边改动的编译接口未读回。
