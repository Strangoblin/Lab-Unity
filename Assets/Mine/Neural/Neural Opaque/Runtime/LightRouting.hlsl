#ifndef NEURAL_LIGHT_ROUTING_INCLUDED
#define NEURAL_LIGHT_ROUTING_INCLUDED
TEXTURE2D(_LightTable);

// ════════════════════════════════════════════════════════════
//  LightRecord — four rows per panorama, nine SH vectors then up to 16
//  pairs of world direction and RGB flux divided by pi.
// ════════════════════════════════════════════════════════════
float4 LightRow(int mode, int column)
{
    int last = max(0, (int)(_LightTable_TexelSize.w*.25)-1);
    int row = 4*clamp((int)_SkyIndex,0,last)+mode;
    return LOAD_TEXTURE2D(_LightTable,int2(column,row));
}

float4 LightRecord(int column)
{
    int mode = _Integrator > 3.5 ? 2 : clamp((int)_Integrator,0,3);
    return LightRow(mode,column);
}

// ════════════════════════════════════════════════════════════
//  BackgroundSH — optional degrees 3 and 4 are stored in spare columns
//  of row zero, for the residual sky only. Fade by filtered band RMS.
// ════════════════════════════════════════════════════════════
float3 BackgroundSH(float3 axis, float r, float second, float2 high)
{
    float x = axis.x, y = axis.y, z = axis.z;
    float3 l1 = x*LightRecord(1).rgb+y*LightRecord(2).rgb+z*LightRecord(3).rgb;
    float3 l2 = x*y*LightRecord(4).rgb+y*z*LightRecord(5).rgb+z*x*LightRecord(6).rgb
              + (x*x-y*y)*LightRecord(7).rgb+(3*z*z-1)*LightRecord(8).rgb;
    float3 result = LightRecord(0).rgb+r*l1+second*l2;
    UNITY_BRANCH if (_DetailSH > .5 && _Integrator > .5)
    {
        float2 signal = float2(LightRow(0,1).w,LightRow(0,2).w);
        high *= smoothstep(.005,.02,abs(high)*signal);
        float zz = z*z, a = x*x-y*y, b = 2*x*y, c = x*a-y*b, s = y*a+x*b;
        UNITY_BRANCH if (high.x != 0)
            result += high.x*(z*(5*zz-3)*LightRow(0,9).rgb
                      + (5*zz-1)*(x*LightRow(0,10).rgb+y*LightRow(0,11).rgb)
                      + z*(a*LightRow(0,12).rgb+b*LightRow(0,13).rgb)
                      + c*LightRow(0,14).rgb+s*LightRow(0,15).rgb);
        UNITY_BRANCH if (high.y != 0)
            result += high.y*((35*zz*zz-30*zz+3)*LightRow(0,16).rgb
                      + z*(7*zz-3)*(x*LightRow(0,17).rgb+y*LightRow(0,18).rgb)
                      + (7*zz-1)*(a*LightRow(0,19).rgb+b*LightRow(0,20).rgb)
                      + z*(c*LightRow(0,21).rgb+s*LightRow(0,22).rgb)
                      + (a*a-b*b)*LightRow(0,23).rgb+2*a*b*LightRow(0,24).rgb);
    }
    return max(0,result);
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
