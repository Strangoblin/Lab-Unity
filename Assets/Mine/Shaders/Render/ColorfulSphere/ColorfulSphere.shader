// ════════════════════════════════════════════════════════════
//  ColorfulSphere — 色盘螺旋渐变球体
//
//  半兰伯特（受光面 1 → 背光面 0）作为 t 输入颜色混合：
//  Use Ramp Map 开 = 采样 RampBaker 生成的线性色带纹理（优先）；
//  关 = 函数路径：Use Spiral 开走色相螺旋，关走普通线性 lerp。
//  螺旋路径在 sRGB 编码空间计算，与 Inspector 取色器一致。
// ════════════════════════════════════════════════════════════
Shader "Render/ColorfulSphere"
{
    Properties
    {
        [Header(Mode)]
        [Toggle(_RAMP_MAP_ON)] _UseRampMap ("Use Ramp Map", Float) = 0
        [Toggle(_SPIRAL_ON)] _UseSpiral ("Use Spiral (off = Lerp)", Float) = 1

        [Header(Ramp Map)]
        [NoScaleOffset] _RampMap ("Ramp Map", 2D) = "white" { }

        [Header(Colors)]
        _Color1 ("Color 1", Color) = (1, 0.1, 0.1, 1)
        _Color2 ("Color 2", Color) = (0.1, 0.2, 1, 1)

        [Header(Arc)]
        [Space]
        _ArcDirection ("Direction (>0 Hue+, <0 Hue-)", Range(-1, 1)) = 1
        _ArcTurns ("Turns", Range(0, 4)) = 1
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
    #include "Assets/Mine/Special/HLSL/ImageProcessing/HSV.hlsl"
    #include "Assets/Mine/Special/HLSL/UniversalRendering/RampFunction.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float4 _Color1;
        float4 _Color2;
        float  _ArcDirection;
        float  _ArcTurns;
        float  _UseRampMap;
        float  _UseSpiral;
    CBUFFER_END

    struct Attributes
    {
        float4 positionOS : POSITION;
        float3 normalOS   : NORMAL;
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float3 normalWS   : TEXCOORD0;
    };

    // ════════════════════════════════════════════════════════════
    //  Vert — 位置与法线变换
    // ════════════════════════════════════════════════════════════
    Varyings Vert(Attributes input)
    {
        Varyings output;
        output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
        output.normalWS   = TransformObjectToWorldNormal(input.normalOS);
        return output;
    }

    // ════════════════════════════════════════════════════════════
    //  Frag — 半兰伯特驱动；_SPIRAL_ON 选择螺旋或普通 lerp
    // ════════════════════════════════════════════════════════════
    half4 Frag(Varyings input) : SV_Target
    {
        float3 normalWS  = normalize(input.normalWS);
        Light  mainLight = GetMainLight();

        // 受光面 1 → 背光面 0
        float halfLambert = dot(normalWS, mainLight.direction) * 0.5 + 0.5;

        float3 color;

#ifdef _RAMP_MAP_ON
        color = Ramp_Sample(halfLambert).rgb;   // 线性色带，直接输出
#elif defined(_SPIRAL_ON)
        color = SRGBToLinear(HSVSpiralLerp(
            LinearToSRGB(_Color1.rgb),
            LinearToSRGB(_Color2.rgb),
            halfLambert,
            _ArcDirection,
            _ArcTurns));
#else
        color = lerp(_Color1.rgb, _Color2.rgb, halfLambert);
#endif

        return half4(color, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma shader_feature_local_fragment _SPIRAL_ON
            #pragma shader_feature_local_fragment _RAMP_MAP_ON
            ENDHLSL
        }
    }
}
