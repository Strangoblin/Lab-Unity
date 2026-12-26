// ════════════════════════════════════════════════════════════
//  MistLighting — SSC volume lighting inputs
// ════════════════════════════════════════════════════════════
#ifndef MISTLIGHTING_HLSL_INCLUDED
#define MISTLIGHTING_HLSL_INCLUDED

// ════════════════════════════════════════════════════════════
//  Mist_Lighting — local light and extinction length
// ════════════════════════════════════════════════════════════
VolumeLightingParams Mist_Lighting()
{
    VolumeLightingParams lighting;
    lighting.baseColorA = _MistBaseColorA.rgb;
    lighting.baseColorB = _MistBaseColorB.rgb;
    lighting.phaseG = _MistLightParams.x;
    lighting.secondaryScattering = _MistDensityParams.w;
    lighting.ambientIntensity = _MistLightParams.z;
    lighting.lightDistance = _MistLightParams.w;
    lighting.softness = _MistDensityParams.x;
    return lighting;
}

#endif // MISTLIGHTING_HLSL_INCLUDED
