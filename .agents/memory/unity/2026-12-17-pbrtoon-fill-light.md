# PBRToon 点光补光引出的背面自阴影与局部黑斑

2026-12-17 · [PBRToonForward.hlsl](../../../Assets/Mine/Shaders/Render/PBRToon/PBRToonForward.hlsl) 的 `Frag` 和 `PBRToonDiffuseRadiance`。

## 开点光后，球体背面显出带锯齿的主光阴影

`Light_FillColor` 提供贡献最强的局部灯方向。混合方向朝向点光时，主光背面的混合点积也可能为正。若用这个值控制 `lerp(1, mainLight.shadowAttenuation, NdotL)`，原先被隐藏的主光自阴影就会重新显现。

保留混合方向计算的 `signedNdotL` 供 Toon 和 SSS 使用。主光阴影权重单独取 `max(0, dot(normalWS, mainLight.direction))`。调试时可单独输出 `mainShadow`，固定主光和视角，切换点光，检查遮挡是否随补光变化。

## 恢复主光方向后仍有局部黑斑

第一次调整时，`halfVec` 在恢复主光方向前已经算好，导致 `LdotH` 使用主光方向和混合光半角向量。用户确认调整计算顺序后黑斑消失。修复后的关键顺序如下。

```hlsl
float signedNdotL = dot(normalWS, lightDirWS); // 此处仍是混合方向
lightDirWS = mainLight.direction;
float3 halfVec = normalize(lightDirWS + viewDirWS);
float NdotL = max(0.0, dot(normalWS, lightDirWS));
```

排查时也要检查漫反射。`VdotH` 进入 `F_Fast`，而 `1 - F` 乘在包含补光的整份漫反射上。若混合光方向接近视线反方向，`VdotH` 会趋近 0，`F` 趋近 1，可能造成局部压暗。这条路径是公式推断，未单独取像验证。

## 证据范围

已核对用户修改后的源码顺序。黑斑修复由用户实测确认，本次未独立复现或重新渲染。
