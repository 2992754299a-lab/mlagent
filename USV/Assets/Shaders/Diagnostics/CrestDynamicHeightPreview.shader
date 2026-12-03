Shader "Hidden/USV/Crest Dynamic Height Preview"
{
    SubShader
    {
        ZTest Always ZWrite Off Cull Off
        Pass
        {
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "Packages/com.waveharmonic.crest/Runtime/Shaders/Library/Cascade.hlsl"
            float _HeightRange, _MapSize, _Combined;
            float4 _CenterXZ;
            float4 Frag(v2f_img input) : SV_Target
            {
                float2 position = _CenterXZ.xy + (input.uv - 0.5) * _MapSize;
                float height = m_Crest::Cascade::MakeDynamicWaves(0).SampleDynamicWaves(position).x;
                if (_Combined > 0.5) height = m_Crest::Cascade::MakeAnimatedWaves(0).SampleDisplacement(position).y;
                float brightness = saturate(abs(height) / max(_HeightRange, 0.000001));
                float3 color = height >= 0 ? float3(0, 1, 1) : float3(1, 0.5, 0);
                return float4(color * brightness, 1);
            }
            ENDCG
        }
    }
    FallBack Off
}
