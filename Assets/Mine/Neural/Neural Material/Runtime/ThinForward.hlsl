#ifndef NEURAL_THIN_FORWARD_INCLUDED
#define NEURAL_THIN_FORWARD_INCLUDED
CBUFFER_START(UnityPerMaterial)
    float _OpticalDepth;
    float _Pigment;
    float _Mode;
    #ifdef NEURAL_THIN_LAYER_INCLUDED
    float _ErrorGain;
    #endif
    float _Sweep;
    #ifdef NEURAL_VARIABLE_SHEET
    float _FrontSkin;
    float _BackSkin;
    float _Absorption;
    float _Scattering;
    float _Anisotropy;
    float _Roughness;
    float _Ior;
    float _Reverse;
    float _BodyOnly;
    #else
    float _ViewCos;
    #endif
    float _Azimuth;
CBUFFER_END

struct ThinAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float2 uv : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct ThinVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
    float2 uv : TEXCOORD2;
    UNITY_VERTEX_OUTPUT_STEREO
};

ThinVaryings Vert(ThinAttributes input)
{
    ThinVaryings output = (ThinVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
    output.positionCS = TransformWorldToHClip(output.positionWS);
    output.normalWS = TransformObjectToWorldNormal(input.normalOS);
    output.uv = input.uv;
    return output;
}

// ════════════════════════════════════════════════════════════
//  UV sweep and two-sided object shading share the same evaluation.
// ════════════════════════════════════════════════════════════
NeuralMaterialInput ThinInputs(ThinVaryings input, out float3 lightColor)
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    NeuralMaterialInput s;
    s.pigment = _Pigment;
    lightColor = 1.0;
    if (_Sweep > 0.5)
    {
        s.NdotL = 2.0 * input.uv.x - 1.0;
        #ifdef NEURAL_VARIABLE_SHEET
        s.NdotV = input.uv.y;
        s.opticalDepth = _OpticalDepth;
        #else
        s.NdotV = _ViewCos;
        s.opticalDepth = 2.0 * input.uv.y;
        #endif
        s.LdotV = s.NdotL * s.NdotV
                + sqrt(saturate((1.0 - s.NdotL*s.NdotL) * (1.0 - s.NdotV*s.NdotV))) * cos(_Azimuth);
    }
    else
    {
        Light sun = GetMainLight();
        float3 v = GetWorldSpaceNormalizeViewDir(input.positionWS);
        float3 n = normalize(input.normalWS);
        n = dot(n, v) < 0.0 ? -n : n;
        s.NdotL = clamp(dot(n, sun.direction), -1.0, 1.0);
        s.NdotV = saturate(dot(n, v));
        s.LdotV = clamp(dot(sun.direction, v), -1.0, 1.0);
        s.opticalDepth = _OpticalDepth;
        lightColor = sun.color * sun.distanceAttenuation;
    }
    return s;
}
#endif
