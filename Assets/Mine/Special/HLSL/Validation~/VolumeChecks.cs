using System;
using Mine.Rendering;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using System.Collections.Generic;

public class Script
{
    public static object Main()
    {
        // Detail layers alternate directions. The base direction and SSC defaults stay unchanged.
        const double time = 12345.678;
        VolumeScroll.Compute(time,-.65f,25,.025f,out var a,out var b,out var c,15);
        VolumeScroll.Compute(time,-.65f,25,.025f,out var aligned,out _,out _);
        VolumeScroll.Compute(time,-.65f,40,.025f,out var plusA,out var plusB,out _);
        VolumeScroll.Compute(time,-.65f,10,.025f,out _,out var minusB,out var minusC);
        if (a != new Vector4(aligned.x,aligned.y,plusA.z,plusA.w) ||
            b != new Vector4(minusB.x,minusB.y,plusB.z,plusB.w) || c != minusC)
            throw new Exception("Incorrect wrapped detail directions.");
        // With equal world speeds, only the UV frequency ratios remain.
        VolumeScroll.Compute(1,1,0,.01f,out var stillA,out var stillB,out var stillC,speedOffset:0,densityOffset:1);
        VolumeScroll.Compute(1,1,0,.01f,out var fastA,out _,out var fastC,speedOffset:2,densityOffset:0);
        float finest = .01f * 2.02f * 2.23f * 2.41f * 2.62f;
        if (stillA != new Vector4(.01f,0,.0202f,0) || Mathf.Abs(stillB.x-.0202f*2.23f)>1e-6f ||
            Mathf.Abs(stillC.x-finest)>1e-6f || Mathf.Abs(fastC.x-finest*2.2f)>1e-6f ||
            fastA.x != stillA.x || stillC.z != -1 || fastC.z != 1 || c.z != 0)
            throw new Exception("Incorrect speed or density offset packing.");
        // Box / ground mapping, shape, scattering, then a white homogeneous slab at different budgets.
        int[] steps = {1,2,3,4,7,8,13,32,37,48,64,96,128,256};
        const int cases = 25;
        int width = cases + steps.Length;
        string source = @"Shader ""Hidden/SSC/VolumeContract"" {
SubShader { Pass {
ZTest Always Cull Off ZWrite Off
HLSLPROGRAM
#pragma target 3.5
#pragma vertex Vert
#pragma fragment Frag
#include ""Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl""
#include ""Assets/Mine/Special/HLSL/VolumeProcessor.hlsl""
TEXTURE2D(_ProbeTex);
SAMPLER(sampler_ProbeTex);
float4 Vert(uint index : SV_VertexID) : SV_POSITION { return GetFullScreenTriangleVertexPosition(index); }
float4 Frag(float4 px : SV_POSITION) : SV_Target
{
    VolumeSpace space = Volume_CreateSpace(float3(5,7,2), float3(8,4,16), float4(0,0.70710678,0,0.70710678));
    float3 local = Volume_ToLocal(space, float3(9,8,0));
    RayStepRay ray;
    if (!RayStep_CreateRay(float3(-5,7,2), float3(1,0,0), float2(0,25), ray)) return -1;
    ray = Volume_LocalRay(space, ray);
    float2 hit;
    if (!Volume_BoxInterval(ray, space.size, hit)) return -1;
    VolumeSamplingParams shape = (VolumeSamplingParams)0;
    shape.middle = 0.5;
    shape.tapCount = 5;
    if (px.x >= 3 && px.x < 4)
        return float4(Volume_TextureDensity(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),local.xz,shape,4),
            Volume_TextureDensity(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),local.xz,shape,1),
            Volume_TextureDensity(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),local.xz,shape,0),
            Volume_HeightProfile(.25,.5,0));
    if (px.x >= 2 && px.x < 3)
        return float4(Volume_EdgeWeight(float3(.875,.5,.5),VOLUME_EDGE_CIRCLE,.5),
            Volume_EdgeWeight(float3(.75,.5,.25),VOLUME_EDGE_RECTANGLE,.5),
            Volume_EdgeWeight(float3(.5,1,.5),VOLUME_EDGE_BOX,.5),
            Volume_EdgeWeight(float3(2,2,2),VOLUME_EDGE_NONE,.5));
    if (px.x >= 5 && px.x < 6)
    {
        VolumeResult output = Volume_Empty();
        Volume_IntegrateStep(output, float3(1,0,0), log(2.0));
        Volume_IntegrateStep(output, float3(0,0,1), log(2.0));
        return float4(output.radiance, output.transmittance);
    }
    if (px.x >= 4 && px.x < 5)
    {
        VolumeLightingParams lighting = (VolumeLightingParams)0;
        lighting.baseColorA = 1;
        lighting.ambientIntensity = 1;
        lighting.phaseG = 0.8;
        lighting.secondaryScattering = 0.5;
        VolumeLight source = Volume_PrepareLight(lighting,ray.direction,ray.direction,0.0,0.0,1.0);
        return float4(Volume_Radiance(lighting,source,0.5,0.5),Volume_DualScattering(1,0.8,0.5));
    }
    if (px.x >= 6 && px.x < 7)
    {
        float4 sums;
        for (int j = 0; j < 4; j++)
        {
            sums[j] = Volume_TextureDensity(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),local.xz,shape,j+.37);
        }
        return sums;
    }
    if (px.x >= 7 && px.x < 8)
    {
        // Black base, white detail. Fractional LOD must survive the path to the texture sampler.
        shape.scrollA = float4(.75,0,.25,0);
        float n = Volume_TextureDensity(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),local.xz,shape,2.5);
        float first = Volume_TextureDensity(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),local.xz,shape,.5);
        shape.tapCount = 2;
        float capped = Volume_TextureDensity(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),local.xz,shape,2.5);
        shape.tapCount = 1;
        return float4(n,first,capped,Volume_TextureDensity(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),local.xz,shape,4));
    }
    if (px.x >= 8 && px.x < 9)
    {
        // White base, black details. Verify both extremes, the neutral mix and one-tap fallback.
        shape.scrollA = float4(.25,0,.75,0);
        shape.scrollB = float4(.75,0,.75,0);
        shape.scrollC = float2(.75,0);
        float4 result;
        for (int k = 0; k < 4; k++)
        {
            shape.detailBias = min(1, k - 1);
            if (k == 3) shape.tapCount = 1;
            result[k] = Volume_TextureDensity(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),local.xz,shape,2.5);
        }
        return result;
    }
    if (px.x >= 9 && px.x < 10)
    {
        float profile = Volume_HeightDecay(2, log(2.0));
        return float4(Volume_ShapeSample(.5, profile, 0, .5, .1, .5).density,
            Volume_ShapeSample(.5, profile, 0, .5, .2, 1).density,
            Volume_ShapeSample(0, 1, .25, .5, .25, 1).density,
            Volume_ShapeSample(.25, 1, -.5, .5, 0, 1).density);
    }
    if (px.x >= 10 && px.x < 13)
    {
        VolumeLightingParams lighting = (VolumeLightingParams)0;
        lighting.baseColorA = float3(1,0,0);
        lighting.ambientIntensity = 1;
        lighting.softness = px.x < 11 ? 1 : 2;
        VolumeLight source = Volume_PrepareLight(lighting,ray.direction,ray.direction,0.0,1.0,1.0);
        VolumeSample value = Volume_ShapeSample(.5, 1, 0, .5, 0, 1);
        VolumeResult output = Volume_Empty();
        // Probe density 0.5 always leaves 1/8 red. The blue medium adds equal depth in the third case.
        Volume_IntegrateSample(output, lighting, source, value, .5, 4*log(2.0),
            float3(0,0,1), px.x >= 12 ? log(2.0) : 0);
        return float4(output.radiance, output.transmittance);
    }
    if (px.x >= 13 && px.x < 14)
        return float4(Volume_DistanceLOD(16,.025), Volume_DistanceLOD(16*sqrt(2.0),.025),
            Volume_DistanceLOD(32,.025), Volume_DistanceLOD(256,.025));
    if (px.x >= 14 && px.x < 15)
    {
        // Hash at zero is zero. A short stride converges to the midpoint.
        return float4(Volume_AdaptiveJitter(0,.1,21,1,.025), Volume_AdaptiveJitter(0,2,21,1,.025),
            Volume_AdaptiveJitter(0,.35,4,1,.025), Volume_AdaptiveJitter(0,.35,21,1,.025));
    }
    if (px.x >= 15 && px.x < 16)
    {
        VolumeMarch clipped;
        if (!Volume_BeginMarch(float2(0,8), float2(1,3.5), 4, .75, clipped)) return -1;
        float2 seg;
        float t;
        if (!Volume_TakeStep(clipped,1,1,0,seg,t)) return -1;
        float4 result = float4(seg, t, seg.y - seg.x);
        if (Volume_TakeStep(clipped,2,1,0,seg,t) || Volume_TakeStep(clipped,0,.01,.01,seg,t)) return -1;
        return result;
    }
    if (px.x >= 16 && px.x < 17)
    {
        VolumeMarch thin;
        if (Volume_BeginMarch(float2(0,8), float2(0,.125), 0, .9, thin)) return -1;
        if (!Volume_BeginAdaptiveMarch(float2(0,8), float2(0,.125), 1, 0, 10, 0, thin)) return -1;
        float2 seg;
        float t;
        if (!Volume_TakeStep(thin,0,1,0,seg,t)) return -1;
        return float4(seg, t, thin.jitter);
    }
    if (px.x >= 17 && px.x < 18)
    {
        shape.scrollA = float4(.25,0,.75,0);
        shape.scrollB = float4(.75,0,.75,0);
        shape.scrollC = float2(.75,0);
        VolumeSample value = Volume_Sample(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),0,.5,shape,2.5);
        return float4(value.density, value.height01, value.edgeFade, Volume_HeightDecay(10,0));
    }
    if (px.x >= 18 && px.x < 19)
    {
        if (Volume_PerspectiveRay(1, 1, ray)) return -1;
        if (!Volume_PerspectiveRay(float3(1,2,3),float3(4,6,3),ray)) return -1;
        return float4(ray.direction, ray.distanceRange.y);
    }
    if (px.x >= 19 && px.x < 20)
    {
        if (!Volume_PerspectiveRay(float3(10,2,3),float3(12,2,3),ray)) return -1;
        if (!Volume_BoxInterval(ray,float3(11,2,3),4,hit)) return -1;
        return float4(hit, Volume_Overlap(hit, ray.distanceRange));
    }
    if (px.x >= 20 && px.x < 21)
    {
        float3 faces = max(Volume_ShellFace(3,true),Volume_ShellFace(7,false));
        faces = max(faces,Volume_ShellFace(11,false));
        float2 outside = Volume_ShellInterval(faces);
        float2 inside = Volume_ShellInterval(max(faces,Volume_ShellFace(1,false)));
        return float4(outside,inside);
    }
    if (px.x >= 21 && px.x < 22)
    {
        // The ray spends four metres at one half the base density.
        if (!Volume_PerspectiveRay(float3(-4,1,0),float3(4,1,0),ray)) return -1;
        VolumeHeightLayer layer = Volume_HeightLayer(ray, float3(0,1,0),float3(4,2,4),.5,log(2.0));
        return float4(Volume_HeightOpticalDepth(ray,layer,ray.distanceRange),
            Volume_HeightOpticalDepth(ray,layer,float2(1,3)),
            Volume_HeightOpticalDepth(ray,layer,float2(3,8)),
            Volume_HeightOpticalDepth(ray,layer,float2(6,7)));
    }
    if (px.x >= 22 && px.x < 23)
    {
        float3 bottom = float3(0,-1,0), top = float3(0,3,0);
        if (!Volume_PerspectiveRay(bottom,top,ray)) return -1;
        VolumeHeightLayer up = Volume_HeightLayer(ray,float3(0,1,0),2,1,1);
        float full = Volume_HeightOpticalDepth(ray,up,ray.distanceRange);
        float split = Volume_HeightOpticalDepth(ray,up,float2(0,2)) + Volume_HeightOpticalDepth(ray,up,float2(2,4));
        if (!Volume_PerspectiveRay(top,bottom,ray)) return -1;
        VolumeHeightLayer down = Volume_HeightLayer(ray,float3(0,1,0),2,1,1);
        return float4(full, split, Volume_HeightOpticalDepth(ray,down,ray.distanceRange),
            Volume_HeightOpticalDepth(ray,down,float2(0,2)));
    }
    if (px.x >= 23 && px.x < 24)
    {
        if (!Volume_PerspectiveRay(0,float3(0,1,0),ray)) return -1;
        VolumeHeightLayer uniformLayer = Volume_HeightLayer(ray,0,4,.25,0);
        VolumeHeightLayer off = Volume_HeightLayer(ray,0,4,0,1);
        VolumeHeightLayer miss = Volume_HeightLayer(ray,10,4,1,1);
        return float4(Volume_HeightOpticalDepth(ray,uniformLayer,float2(0,10)),
            Volume_HeightOpticalDepth(ray,off,float2(0,10)),
            Volume_HeightOpticalDepth(ray,miss,float2(0,10)), Volume_ShellInterval(0).y);
    }
    if (px.x >= 24 && px.x < 25)
    {
        float4x4 identity = float4x4(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1);
        float farDepth = UNITY_RAW_FAR_CLIP_VALUE;
        float3 pointWS = Volume_WorldPosition(.5,farDepth,.25,identity);
        float expectedZ = lerp(farDepth, UNITY_NEAR_CLIP_VALUE, .25);
        return float4(pointWS.xy, pointWS.z - expectedZ,
            Volume_IsSkyDepth(farDepth,1e-6) && !Volume_IsSkyDepth(.5,1e-6) ? 1 : 0);
    }
    if (px.x >= " + cases + @")
    {
        static const int counts[" + steps.Length + @"] = {" + string.Join(",", steps) + @"};
        int count = counts[(int)px.x-" + cases + @"];
        VolumeMarch march;
        if (!Volume_BeginMarch(float2(0,1), float2(0,1), count, .875, march)) return -1;
        ray.origin = 0.0;
        ray.direction = float3(1,0,0);
        shape.tapCount = 1;
        VolumeLightingParams lighting = (VolumeLightingParams)0;
        lighting.baseColorB = 1.0;
        lighting.ambientIntensity = 1.0;
        lighting.softness = 1.0;
        VolumeLight source = Volume_PrepareLight(lighting,ray.direction,ray.direction,0.0,1.0,1.0);
        VolumeResult output = Volume_Empty();
        Volume_March(TEXTURE2D_ARGS(_ProbeTex,sampler_ProbeTex),ray,space.size,march,shape,lighting,source,0.0,output);
        float2 last;
        float t;
        if (!Volume_TakeStep(march,count-1,1,0,last,t)) return -1;
        return float4(output.radiance.r, output.transmittance, last.y, t);
    }
    if (px.x < 1) return float4(Volume_UVW(local,space.size), hit.x);
    return float4(Volume_GroundUVW(local,space.size,-1), hit.y);
}
ENDHLSL
} } }";
        Shader shader = ShaderUtil.CreateShaderAsset(source,true);
        RenderTexture rt = RenderTexture.GetTemporary(width,1,0,RenderTextureFormat.ARGBFloat);
        var old = RenderTexture.active;
        var tex = new Texture2D(width,1,TextureFormat.RGBAFloat,false,true);
        var mat = new Material(shader);
        var pattern = new Texture2D(2,1,TextureFormat.RGBA32,false,true)
            { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        pattern.SetPixels(new[] {Color.white,Color.black});
        pattern.Apply();
        mat.SetTexture("_ProbeTex",pattern);

        try
        {
            ShaderUtil.CompilePass(mat,0,true);
            foreach (var msg in ShaderUtil.GetShaderMessages(shader))
                if (msg.severity.ToString()=="Error") throw new Exception(msg.message+" line "+msg.line);
            RenderTexture.active=rt;
            if(!mat.SetPass(0)) throw new Exception("pass");
            Graphics.DrawProceduralNow(MeshTopology.Triangles,3);
            tex.ReadPixels(new Rect(0,0,width,1),0,0);
            Color[] actual=tex.GetPixels();
            var expected = new List<Color>
            {
                new Color(.75f,.75f,.75f,2), new Color(.75f,.5f,.75f,18),
                new Color(.5f,1,0,1), new Color(1,1,1,.5f),
                new Color(.0625f,.0625f,.0625f,1.5f), new Color(.5f,0,.25f,.25f), Color.white,
                new Color(13f/29f,.2f,1f/3f,0), new Color(1f,16f/29f,0f,1f),
                new Color(.0625f,0,.25f,0), new Color(.09375f,0,0,.25f),
                new Color(.0625f,0,0,.5f), new Color(.046875f,0,.375f,.25f),
                new Color(4,3.5f,3,1), new Color(.5f,0,.25f,.5f), new Color(3,3.5f,3.375f,.5f),
                new Color(0,.125f,.0625f,.5f), new Color(16f/29f,.5f,1,1),
                new Color(.6f,.8f,0,5), new Color(-1,3,0,2), new Color(3,11,0,11),
                new Color(1,.25f,.75f,0), new Color(1-Mathf.Exp(-2),1-Mathf.Exp(-2),
                    1-Mathf.Exp(-2),Mathf.Exp(-1)-Mathf.Exp(-2)),
                new Color(.25f,0,0,0), new Color(0,0,0,1)
            };
            float transmission = Mathf.Exp(-1f);
            foreach (int n in steps)
                expected.Add(new Color(1f - transmission, transmission, 1, 1f - .125f / n));
            for (int i=0;i<expected.Count;i++)
            {
                for (int j=0;j<4;j++)
                    if (!(Mathf.Abs(actual[i][j]-expected[i][j])<0.0001f)) throw new Exception(i+": "+actual[i]+" vs "+expected[i]);
            }
        }
        finally
        {
            RenderTexture.active=old;
            RenderTexture.ReleaseTemporary(rt);
            UnityEngine.Object.DestroyImmediate(mat);
            UnityEngine.Object.DestroyImmediate(pattern);
            UnityEngine.Object.DestroyImmediate(shader);
            UnityEngine.Object.DestroyImmediate(tex);
        }
        return new { passed = width, steps };
    }
}
