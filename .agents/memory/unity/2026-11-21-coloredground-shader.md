# ColoredGround 地面接收 Shader（2026-11-21）

## 改动

- 新增 `Assets/Mine/Shaders/Render/ColorfulWindow/ColoredGround.shader`（Shader `Render/ColoredGround`），
  以 `standard-shader.shader` 四 Pass 骨架实现：Forward / DepthOnly / DepthNormalsOnly / ShadowCaster。
- Forward：`_BaseMap × _BaseColor`，主光 `GetMainLight(shadowCoord)`（含 `_MAIN_LIGHT_SHADOWS_SCREEN` 分支），
  `mainLight.color *= TransparentShadow_Transmission(positionWS)`，再乘 `NdotL × shadowAttenuation`；
  环境光用 `SampleSH(normalWS) × _AmbientStrength`。只处理主光，无附加光。
- 同步更新 `ColorfulWindow.md` 的文件表与边界，以及 `TransparentShadow/README.md` 的接收端列表。

## 验证（已验证）

- `ShaderUtil.CompilePass` 4 个 Pass，以及 `_MAIN_LIGHT_SHADOWS` / `_MAIN_LIGHT_SHADOWS_CASCADE` /
  `_MAIN_LIGHT_SHADOWS_SCREEN` / `_SHADOWS_SOFT` / `_SHADOWS_SOFT_LOW` / `_SHADOWS_SOFT_MEDIUM` /
  `_SHADOWS_SOFT_HIGH` / `_GBUFFER_NORMALS_OCT` / `FOG_LINEAR` / `INSTANCING_ON` /
  `_CASTING_PUNCTUAL_LIGHT_SHADOW` 变体：0 messages / 0 errors。
- 真实 `PC_Renderer`（Forward+）+ `TransparentShadowFeature` 离屏捕获：
  `tmp/sessions/2026-11-21-coloredground/output/coloredground-feature.png`（640×360）。
  地面中央出现彩窗色块、四周为白色直射光；Feature 全局值
  `_TransparentShadowDepth = (-20.65, 4.35, 1, bias)`、`_TransparentShadowParams = (15, 4.71, 12.5, 10.83)`，
  说明透射图与深度比较实际生效。

## 关键诊断

- `Object.FindObjectsByType<Renderer>` **不枚举 `EditorSceneManager.NewPreviewScene()` 里的 Renderer**。
  `TransparentShadowFeature` 只用打开场景中的 Layer 8 `Plane (8)` 求包围盒；预览测试若把玻璃放在原点，
  它会落在包围盒 UV 之外，画面没有彩斑（第一张 `coloredground-preview.png` 即此现象）。
  把测试玻璃放到打开场景玻璃的位置 `(15, 9.41, 0)` 作为包围盒锚点后，Feature 生成的图才覆盖它。
- 该现象只影响隔离验证；真实场景中玻璃本来就在打开场景里，不受影响。

## 未验证 / 边界

- 未把 `Render/ColoredGround` 材质挂到 `RenderScene` 地面；场景集成与最终画面需另行授权。
- 仅主光；附加光、XR / DOTS / 移动端变体未逐一验证。
- `PC_Renderer` 当前透射图 `resolution: 256`（模块文档写 1024），地面光斑细节受此限制。
- 工作区观察到 `PC_Renderer.asset` 的 `MaskRBRFeature.m_Active` 1→0；非本次 shader 写入，
  与项目已知「`AssetDatabase.SaveAssets()` 回写会话内存态」的坑一致，未回滚。

## 关联

- [[2026-11-20-transparent-shadow-rename]]
- [[2026-11-15-colorfulwindow-cookie]]
