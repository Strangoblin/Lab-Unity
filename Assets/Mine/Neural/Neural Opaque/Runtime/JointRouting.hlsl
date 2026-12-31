#ifndef NEURAL_JOINT_ROUTING_INCLUDED
#define NEURAL_JOINT_ROUTING_INCLUDED

// ════════════════════════════════════════════════════════════
//  SourcePriority — energy times angular variance is a light-only estimate
//  of midpoint error. Modulate it separately for each styled response.
// ════════════════════════════════════════════════════════════
float3 SourcePriority(LobeParams p, float3 l, float3 v, float radius, float3 flux)
{
    float variance = max(1e-6,radius*radius);
    float cost = dot(flux,float3(.2126,.7152,.0722))*variance;
    float3 priority = cost.xxx;
    UNITY_BRANCH if (_Integrator > 4.5)
    {
        float mu = dot(BodyAxisTS(),l);
        float side = smoothstep(-radius,radius,mu);
        float compression = lerp(_BackSharpness,_FrontSharpness,side);
        float k = max(.02,1-compression);
        float strength = lerp(dot(p.back,p.back),dot(p.front,p.front),side);
        // The compressed body varies fastest near its own terminator.
        float body = (.01+strength)/(mu*mu+variance+.12*k*k);

        float3 h = SafeNormalize(v+l);
        float s,c;
        sincos(radians(_PeakRotation),s,c);
        float2 slope = float2(c*h.x+s*h.y,c*h.y-s*h.x)*p.shape.xy;
        float d = dot(slope,slope)+h.z*h.z;
        float visible = smoothstep(-radius,radius,l.z);
        float u = saturate(l.z);
        float peak = visible/((u+(1-u)*p.shape.z)*max(.001,d*d*d));
        float sheen = visible*pow(max(1-h.z*h.z,1.0/128.0),p.shape.w)/(u+v.z-u*v.z);
        priority *= float3(body,.001+peak,.001+sheen);
    }
    return priority;
}

// ════════════════════════════════════════════════════════════
//  BudgetSources — evaluate each center once. Each component can replace
//  one center with its four clusters. Scores never depend on other lobes.
//  At a tie the correction fades to zero, keeping the center estimate.
// ════════════════════════════════════════════════════════════
float3 BudgetSources(LobeParams p, float3x3 frame, float3 v, out float3 selected)
{
    float3 best = -1, second = 0, sum = 0;
    int3 start = 0;
    float3 oldBody = 0, oldPeak = 0, oldSheen = 0;
    selected = 0;
    int count = clamp((int)LightRow(1,0).w,0,4);
    UNITY_LOOP for (int i=0; i<count; ++i)
    {
        float4 source = LightRow(1,9+2*i);
        float4 energy = LightRow(1,10+2*i);
        float3 l = mul(frame,source.xyz);
        float3 parts = LobeResponse(p,l,v);
        sum += energy.rgb*(parts.x+parts.y+parts.z);
        if (energy.w < .5) continue;
        float3 score = SourcePriority(p,l,v,max(source.w,.001),energy.rgb);
        second = max(second,min(score,best));
        if (score.x > best.x)
        {
            oldBody = energy.rgb*parts.x;
            selected.x = i+1;
            start.x = (int)energy.w-1;
        }
        if (score.y > best.y)
        {
            oldPeak = energy.rgb*parts.y;
            selected.y = i+1;
            start.y = (int)energy.w-1;
        }
        if (score.z > best.z)
        {
            oldSheen = energy.rgb*parts.z;
            selected.z = i+1;
            start.z = (int)energy.w-1;
        }
        best = max(score,best);
    }
    float3 body = 0, peak = 0, sheen = 0;
    UNITY_LOOP for (int j=0; j<4; ++j)
    {
        int3 col = 9+2*(start+j);
        float3 lb = mul(frame,LightRow(2,col.x).xyz);
        float3 lp = mul(frame,LightRow(2,col.y).xyz);
        float3 ls = mul(frame,LightRow(2,col.z).xyz);
        body += LightRow(2,col.x+1).rgb*LobeResponse(p,lb,v).x;
        peak += LightRow(2,col.y+1).rgb*LobeResponse(p,lp,v).y;
        sheen += LightRow(2,col.z+1).rgb*LobeResponse(p,ls,v).z;
    }
    float3 weight = smoothstep(0.0,.12,(best-second)/max(best,1e-12));
    return max(0,sum+weight.x*(body-oldBody)+weight.y*(peak-oldPeak)+weight.z*(sheen-oldSheen));
}

// ════════════════════════════════════════════════════════════
//  RoutedSources — no competition means the original adaptive path is exact
//  for this budget. The diagnostic output is zero in that case.
// ════════════════════════════════════════════════════════════
float3 RoutedSources(LobeParams p, float3x3 frame, float3 v)
{
    float3 selected = 0, result = 0;
    UNITY_BRANCH if (_Integrator > 3.5 && LightRow(1,1).w > 1.5)
        result = BudgetSources(p,frame,v,selected);
    else
        result = ExplicitSources(p,frame,v);
    return _Sweep > 3.5 ? selected : result;
}
#endif
