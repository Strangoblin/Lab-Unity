# GrassManager shader 侧轴向 billboard（2026-11-22）

## 改动

- 新增 `Assets/Mine/Special/HLSL/TBN.hlsl` 的 `BillboardBasisWS`：世界空间轴向 billboard 基，
  `upWS` 由调用方传入，`weight` 0 = 世界 +Z 投影到垂直 up 的固定朝向、1 = 相机方向压平到该平面；
  相机落在 up 轴上（正俯视）时退回固定参考。返回 `tangent / bitangent / normal` 对应局部 +X/+Y/+Z。
  函数不持有相机全局，`_WorldSpaceCameraPos` 由调用方显式传入。
- `Assets/Mine/Scripts/GrassManager/Runtime/GrassChunkManager.cs`：
  - 实例矩阵不再烘焙 `FromToRotation(up, normal)`，只保留位置、缩放与 `Mesh Rotation`。
  - 新增 `_billboard`（0–1）与 `Billboard` 属性；值在区块创建时写进 MaterialPropertyBlock，属性改动通过
    `_paintDataInvalidated` 触发重建。
  - 逐实例包围盒从「烘焙矩阵 AABB」改为「网格包围球半径 × 最大轴缩放的立方体」，覆盖 billboard 任意朝向；
    否则屏幕边缘会提前剔除。
- `Assets/Mine/Scripts/GrassManager/Grass/GrassWind.shader`：
  - 顶点阶段用 `mul((float3x3)meshProp, v.positionOS.xyz)` 得到缩放后的局部位置，再用
    `BillboardBasisWS(instancePos, grassProp.normal, _WorldSpaceCameraPos, _Billboard, ...)` 组装世界位置。
  - 光照法线仍是地形法线；风、踩踏、地表色、手绘高度、`height` 的语义不变。
  - 新增 `_Billboard` 属性与 `UnityPerMaterial` 字段。
- `Assets/Mine/Scripts/GrassManager/README.md`：补充 Billboard 契约、参数与包围盒说明。

## 场景重配（2026-11-22）

- 运行 `GrassManagerDemoSetup.Rebuild()` 重新配置并保存 `GrassManagerDemo.unity`；保存后的差异只有新增的
  `_billboard: 1`，说明场景引用和参数本来就与当前 demo 默认一致。
- 发现并修复真正的显示缺口：`Assets/Settings/PC_Renderer.asset` 的 `m_RendererFeatures` 里没有
  `GrassRenderFeature`（HEAD 版本同样没有）。草块生成 35,865 株、可见约 3,959 株、登记 6 个 draw request，
  但管线从不消费，密度 0/10 的 A/B 渲染差异为 0。用 Editor 脚本创建 `Grass` 子资产、加入 feature 列表并调用
  `ScriptableRendererData.ValidateRendererFeatures()` 更新 feature map；必须再调 `SetDirty()` 让 URP 重建
  缓存 renderer，之后 A/B 差异 489,461 像素。
- `GrassManagerDemoValidation.CheckMeshRotation` 更新为新契约：CPU 矩阵只含 `Mesh Rotation`，shader 侧的 up
  由 `_GrassProperties.normal` 提供；验证同时读取 `_grass` 缓冲核对实例法线等于地形采样法线。

## 验证

- `unityctl asset refresh`：C# `compilation succeeded`。
- `ShaderUtil.CompilePass` 对 `GrassWind` 全部 4 个 Pass（Forward / DepthOnly / DepthNormals / ShadowCaster）
  编译通过；`GetShaderMessages` 只有原有的 implicit truncation 与 multi_compile pragma 警告，无 error。
- `GrassManagerDemoValidation.RunSavedSceneInEditor`：`GRASS_SAVED_SCENE_VALIDATION_PASS`，
  terrain=100x100、chunkSize=20、instances=35865、visible=3796。
- demo 场景 A/B（密度 0 → 10）：补回 `GrassRenderFeature` 并 `SetDirty()` 后 489,461 像素变化；
  截图 `tmp/sessions/2026-11-22-grass-billboard/with_grass3.png`，可见密集草叶，billboard 生效。
- 测试后已恢复 `RenderScene` 为活动场景；demo 场景未保存运行期测试状态。

## 未做 / 决策

- FBX 暂保留十字面片（8 顶点 / 4 三角，两张交叉面片），整簇会一起转向相机；用户选择先观察效果，
  单面片改动后续处理。FBX 是二进制，本机无源 .blend，未走 Blender 脚本链路。
- 随机偏航抖动、旋转钳制、俯视适配未实现；`BillboardBasisWS` 已把 up 与 weight 参数化，后续可直接扩展。
- A/B 只证明草已经绘制、billboard 朝向生效；画面观感（整簇旋转感、十字面片侧边）仍需人工判断。
- `BillboardBasisWS` 尚未用于阴影投射；将来恢复草的 ShadowCaster 时需决定朝相机还是朝光源。
