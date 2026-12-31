#ifndef NEURAL_LIGHT_ROUTING_INCLUDED
#define NEURAL_LIGHT_ROUTING_INCLUDED
TEXTURE2D(_LightTable);

// ════════════════════════════════════════════════════════════
//  LightRecord — four rows per panorama, nine SH vectors then up to 16
//  pairs of world direction and RGB flux divided by pi.
// ════════════════════════════════════════════════════════════
float4 LightRecord(int column)
{
    int last = max(0, (int)(_LightTable_TexelSize.w*.25)-1);
    int row = 4*clamp((int)_SkyIndex,0,last)+clamp((int)_Integrator,0,3);
    return LOAD_TEXTURE2D(_LightTable,int2(column,row));
}

// ════════════════════════════════════════════════════════════
//  BackgroundSH — RGB radiance through degree two. Lambert factors are
//  (1, 2/3, 1/4). For a spherical Gaussian, A2 = 1 - 3r/k.
// ════════════════════════════════════════════════════════════
float3 BackgroundSH(float3 axis, float r, float second)
{
    float x = axis.x, y = axis.y, z = axis.z;
    float3 l1 = x*LightRecord(1).rgb+y*LightRecord(2).rgb+z*LightRecord(3).rgb;
    float3 l2 = x*y*LightRecord(4).rgb+y*z*LightRecord(5).rgb+z*x*LightRecord(6).rgb
              + (x*x-y*y)*LightRecord(7).rgb+(3*z*z-1)*LightRecord(8).rgb;
    return max(0,LightRecord(0).rgb+r*l1+second*l2);
}

// ════════════════════════════════════════════════════════════
//  ExplicitSources — a narrow source contributes one direction, an
//  extended source up to four weighted clusters. K includes projection.
// ════════════════════════════════════════════════════════════
float3 ExplicitSources(LobeParams p, float3x3 frame, float3 v)
{
    float3 result = 0;
    int count = clamp((int)LightRecord(0).w,0,16);
    UNITY_LOOP for (int i=0; i<count; ++i)
    {
        float3 incoming = mul(frame,LightRecord(9+2*i).xyz);
        float3 parts = LobeResponse(p,incoming,v);
        result += LightRecord(10+2*i).rgb*(parts.x+parts.y+parts.z);
    }
    return result;
}
#endif
