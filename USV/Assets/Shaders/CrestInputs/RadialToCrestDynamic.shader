Shader "Crest/Inputs/Dynamic Waves/USV Radial Source"
{
    SubShader
    {
        ZTest Always ZWrite Off Cull Off Blend One One
        Pass
        {
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "Packages/com.waveharmonic.crest/Runtime/Shaders/Library/Cascade.hlsl"
            #include "Packages/com.waveharmonic.crest/Runtime/Shaders/Library/Helpers.hlsl"
            Texture2D<float> _SourceMap;
            SamplerState sampler_SourceMap;
            float4 _WorldToSourceUV;
            float _Crest_SimDeltaTime, _Crest_Weight;
            struct Attributes { float3 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 worldXZ : TEXCOORD0; };
            Varyings Vert(Attributes input)
            {
                Varyings o;
                float4 world = mul(unity_ObjectToWorld, float4(input.positionOS, 1));
                o.positionCS = mul(UNITY_MATRIX_VP, world);
                o.worldXZ = world.xz;
                return o;
            }
            float4 Frag(Varyings input) : SV_Target
            {
                // Isolate one native cascade. Unlike Add Bump's all-LOD mode, do not divide
                // by LOD count: the source is injected into exactly one field in this test.
                if (_Crest_LodIndex != 0) return 0;
                float2 uv = input.worldXZ * _WorldToSourceUV.xy + _WorldToSourceUV.zw;
                float source = _SourceMap.SampleLevel(sampler_SourceMap, uv, 0);
                float feather = m_Crest::FeatherWeightFromUV(m_Crest::Cascade::MakeDynamicWaves(0).WorldToUV(input.worldXZ), 0.1);
                // Native RG layout: R = height (m), G = vertical velocity (m/s).
                // Apply acceleration once for one solver step. Never add source directly to height.
                return float4(0, source * _Crest_SimDeltaTime * _Crest_Weight * feather, 0, 0);
            }
            ENDCG
        }
    }
    FallBack Off
}
