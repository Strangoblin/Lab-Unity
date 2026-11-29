// ════════════════════════════════════════════════════════════
//  LightFunction — URP 主光、额外光与无阴影补光
//  依赖 URP Lighting.hlsl。额外光材质响应由 NPRFunction.hlsl 提供。
// ════════════════════════════════════════════════════════════
#ifndef LIGHTFUNCTION_HLSL_INCLUDED
#define LIGHTFUNCTION_HLSL_INCLUDED

Light Light_GetMainLight(float3 positionWS)
{
    Light light = GetMainLight();
    float4 shadowCoord = TransformWorldToShadowCoord(positionWS);

    // 使用中性的烘焙遮罩，让实时阴影在最大阴影距离处淡出到全亮。
    light.shadowAttenuation = MainLightShadow(shadowCoord, positionWS,
        half4(1, 1, 1, 1), half4(0, 0, 0, 0));
    return light;
}


// ════════════════════════════════════════════════════════════
//  Light_FillColor — 汇总无阴影补光颜色，输出贡献最强局部灯的方向与衰减
// ════════════════════════════════════════════════════════════
float3 Light_FillColor(float3 positionWS, float2 normalizedScreenSpaceUV,
    out float3 direction, out float distanceAtten)
{
    float3 fillColor = 0.0;
    float strongestContribution = 0.0;
    direction = 0.0;
    distanceAtten = 0.0;

    #if defined(_ADDITIONAL_LIGHTS)
        InputData inputData = (InputData)0;
        inputData.positionWS = positionWS;
        inputData.normalizedScreenSpaceUV = normalizedScreenSpaceUV;

        #if defined(_LIGHT_LAYERS)
            uint meshRenderingLayers = GetMeshRenderingLayer();
        #endif

        #if USE_CLUSTER_LIGHT_LOOP
            UNITY_LOOP
            for (uint lightIndex = 0;
                 lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS);
                 ++lightIndex)
            {
                CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                Light light = GetAdditionalLight(lightIndex, positionWS);
                #if defined(_LIGHT_LAYERS)
                    if (!IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
                        continue;
                #endif
                fillColor += light.color * light.distanceAttenuation;
            }
        #endif

        uint lightCount = GetAdditionalLightsCount();
        LIGHT_LOOP_BEGIN(lightCount)
            Light light = GetAdditionalLight(lightIndex, positionWS);
            #if defined(_LIGHT_LAYERS)
                if (!IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
                    continue;
            #endif
            float3 attenuatedColor = light.color * light.distanceAttenuation;
            fillColor += attenuatedColor;

            #if !USE_CLUSTER_LIGHT_LOOP
                int perObjectLightIndex = GetPerObjectLightIndex(lightIndex);
                #if USE_STRUCTURED_BUFFER_FOR_LIGHT_DATA
                    if (_AdditionalLightsBuffer[perObjectLightIndex].position.w == 0.0)
                        continue;
                #else
                    if (_AdditionalLightsPosition[perObjectLightIndex].w == 0.0)
                        continue;
                #endif
            #endif

            float contribution = dot(attenuatedColor, float3(0.2126, 0.7152, 0.0722));
            if (contribution > strongestContribution)
            {
                strongestContribution = contribution;
                direction = light.direction;
                distanceAtten = light.distanceAttenuation;
            }
        LIGHT_LOOP_END
    #endif

    return fillColor;
}

// 带阴影的额外光漫反射和 Blinn-Phong 高光。
float3 Light_AdditionalLights(float3 positionWS, float3 normalWS, float3 viewDirWS, float smoothness)
{
    float3 addColor = 0.0;
    #if defined(_ADDITIONAL_LIGHTS) || defined(_ADDITIONAL_LIGHTS_VERTEX)
        uint lightCount = GetAdditionalLightsCount();
        for (uint lightIndex = 0; lightIndex < lightCount; ++lightIndex)
        {
            Light light = GetAdditionalLight(lightIndex, positionWS, unity_ProbesOcclusion);
            float3 lightDir   = light.direction;
            float3 lightColor = light.color;
            float  lightAtten = light.distanceAttenuation * light.shadowAttenuation;

            float diffuse  = saturate(DiffuseLambert(normalWS, lightDir));
            float specular = SpecularBlinnPhong(normalWS, lightDir, viewDirWS, smoothness);

            addColor += lightAtten * (diffuse + specular) * lightColor;
        }
    #endif
    return addColor;
}

#endif
