// Retained visual-only direction history. No foam generation or shading.
#ifndef USV_WAKE_FLOW_INCLUDED
#define USV_WAKE_FLOW_INCLUDED
TEXTURE2D(_USVWakeFlowTexture); SAMPLER(sampler_USVWakeFlowTexture);
float4 _USVWakeFlowRegion;
float _USVWakeVisualTime, _USVWakeVisualEnabled, _USVWakeFlowVisible;

float4 USVVisualFlow(float2 worldXZ)
{
    if (_USVWakeVisualEnabled < 0.5 || _USVWakeFlowVisible < 0.5) return 0;
    float2 uv=(worldXZ-_USVWakeFlowRegion.xy)*_USVWakeFlowRegion.z+0.5;
    if(any(uv<0) || any(uv>1)) return 0;
    float4 data=SAMPLE_TEXTURE2D_LOD(_USVWakeFlowTexture,sampler_USVWakeFlowTexture,uv,0);
    return float4(data.xy/max(data.z,0.001),saturate(data.z*2),0);
}
float3 USVVisualWakeNormal(float3 normal, float2 worldXZ)
{
    float4 flow=USVVisualFlow(worldXZ);
    if(flow.z<0.001 || _WakeFlowStrength<=0) return normal;
    // Two staggered phases avoid a visible jump when UV advection wraps.
    float phase=frac(_USVWakeVisualTime*0.3);
    float2 uv0=(worldXZ-flow.xy*phase/0.3)*1.8;
    float2 uv1=(worldXZ-flow.xy*frac(phase+0.5)/0.3)*1.8;
    half2 n0=SAMPLE_TEXTURE2D(_SurfaceMap,sampler_SurfaceMap,uv0).rg*2-1;
    half2 n1=SAMPLE_TEXTURE2D(_SurfaceMap,sampler_SurfaceMap,uv1).rg*2-1;
    half2 detail=lerp(n0,n1,abs(2*phase-1))*flow.z*_WakeFlowStrength;
    return normalize(normal+float3(detail.x,0,detail.y));
}
#endif
