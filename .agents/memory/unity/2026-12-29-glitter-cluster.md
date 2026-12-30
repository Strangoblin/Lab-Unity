# Glitter 分簇光照编译修复

Unity 6000.7.1f1、macOS Metal 的 RenderScene 与材质预览均报 `undeclared identifier 'inputData'`。URP 的 RealtimeLights.hlsl 在分簇模式中通过 `LIGHT_LOOP_BEGIN` 将 `inputData.normalizedScreenSpaceUV` 和 `inputData.positionWS` 传入 ClusterInit。在 `Assets/Mine/Shaders/Render/Glitter/Glitter.shader` 的 Frag 中仅为该分支初始化这两个字段。

## 实测

- 用 ShaderData.Pass.CompileVariant 指定 Metal、StandaloneOSX，复测 Forward 顶点和片元。以下两组在修复前均失败，修复后均成功且无消息。单独开启 `_ADDITIONAL_LIGHTS` 与空关键字对照组前后均成功。
  - `_ADDITIONAL_LIGHT_SHADOWS _CLUSTER_LIGHT_LOOP _LIGHT_LAYERS _MAIN_LIGHT_SHADOWS_CASCADE`
  - `_CLUSTER_LIGHT_LOOP _LIGHT_LAYERS _MAIN_LIGHT_SHADOWS`
- 用 Glitter_Default 材质副本同步编译 Forward、ShadowCaster、DepthOnly、DepthNormals，全部通过。材质预览 128×128 未检出错误洋红像素。重绘后 254 个已加载 Shader 均未报告错误，RenderScene 保持未标脏。
- 未进入播放模式，未穷举其他变体或其他平台。
