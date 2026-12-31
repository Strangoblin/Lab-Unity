# URP HLSL Include 速查

> Unity 6 URP 17+ 常用 include。写 shader 时对照此表，不凭记忆。

---

## 必装

### Core.hlsl
`#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"`

| 函数 | 签名 | 用途 |
|------|------|------|
| `TransformObjectToHClip` | `float4(float3 positionOS)` | OS → HCS |
| `TransformObjectToWorld` | `float3(float3 positionOS)` | OS → WS |
| `TransformObjectToWorldNormal` | `float3(float3 normalOS)` | OS 法线 → WS |
| `TransformWorldToHClip` | `float4(float3 positionWS)` | WS → HCS |
| `GetVertexPositionInputs` | `VertexPositionInputs(float3 OS)` | 一次获取全空间位置 |

| 宏 | 示例 | 用途 |
|----|------|------|
| `CBUFFER_START` / `CBUFFER_END` | `CBUFFER_START(UnityPerMaterial)` | 常量缓冲区 |
| `TEXTURE2D_X` | `TEXTURE2D_X(_BlitTexture);` | 后处理纹理声明 |
| `SAMPLE_TEXTURE2D_X` | `SAMPLE_TEXTURE2D_X(tex, sampler, uv)` | 后处理纹理采样 |

> ❌ 后处理不要用 `TEXTURE2D` 不带 `_X`。

### Blit.hlsl
`#include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"`

提供 `Vert()` / `Varyings` / `_BlitTexture` / `sampler_LinearClamp` — 不需要手写。
**Unity 2022 → 6**：`_MainTex` → `_BlitTexture`，`_MainTex_ST` 不再需要。

### 自定义 include 的展开顺序

自定义库是**文本线性展开**，不共享声明作用域：include 内引用的全局（配置宏如
`SDF_POINT_COUNT`、`_Points`、CBUFFER 参数）必须在该 `#include` **之前**声明，
否则报 `undeclared identifier`。

所以「调用方先定义配置宏与参数 → 再 include 库」是接口约定，不是代码风格；
库的可复用性也依赖它 —— 库只声明依赖，不替调用方定义。

### CBUFFER 约定

```hlsl
CBUFFER_START(UnityPerMaterial)  // 材质属性（Material.SetXXX）
    float4 _Color;    // ← Color → float4
    float  _Size;     // ← Float → float
CBUFFER_END
TEXTURE2D(_Tex);       // ← 纹理在 CBUFFER 外
SAMPLER(sampler_Tex);  // ← 采样器也在外
```

可用块：`UnityPerMaterial`（每材质）、`UnityPerDraw`（每物体）、`UnityPerFrame`（每帧）。

---

## 可选

### Lighting.hlsl
`#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"`

`GetMainLight()` / `GetAdditionalLight(uint, float3)` / `InitializeInputData(...)`

### Shadows.hlsl
`#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"`

`TransformWorldToShadowCoord` / `MainLightRealtimeShadow` / `AdditionalLightRealtimeShadow`

---

## Metal 平台

详见 [platform/metal-notes.md](../../platform/metal-notes.md)。速记：
- Compute: `[numthreads(8,8,1)]`，不用 `(16,16,1)`
- 按各 Pass 需要显式声明目标级别。基础全屏示例采用 2.0，网格材质参考[模板契约](../../../../skills/agent-workflow/templates/standard/shader/README.md)。结构迁移时核对 `SHADER_TARGET` 条件分支。
- vertex output 全部字段必须显式初始化
- 避免 frag 中大量 `clip()`
