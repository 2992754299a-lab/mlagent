// Receives exactly the texture and metadata used by FFTOcean_Script's physical snapshot.
Shader "Crest/Inputs/Animated Waves/USV Phillips FFT"
{
    SubShader
    {
        Blend One One
        ZTest Always
        ZWrite Off
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"

            Texture2DArray<float4> _DisplacementTexture;
            SamplerState sampler_DisplacementTexture;
            float4 _LayerScaleWeight[4];
            int _LayerCount;
            float _WaveStrength, _GridTexelSize, _Crest_Weight;

            struct Attributes { float3 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 worldXZ : TEXCOORD0; };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                float4 world = mul(unity_ObjectToWorld, float4(input.positionOS, 1));
                output.worldXZ = world.xz;
                output.positionCS = mul(UNITY_MATRIX_VP, world);
                return output;
            }
            float4 Frag(Varyings input) : SV_Target
            {
                float3 displacement = 0;
                for (int layer = 0; layer < _LayerCount; layer++)
                {
                    // World-anchored periodic sampling, matching the physical bilinear grid.
                    float2 uv = input.worldXZ * _LayerScaleWeight[layer].x + 0.5 * _GridTexelSize;
                    displacement += _DisplacementTexture.SampleLevel(sampler_DisplacementTexture,
                        float3(uv, layer), 0).xyz * _LayerScaleWeight[layer].y;
                }
                return float4(displacement * _WaveStrength * _Crest_Weight, 0);
            }
            ENDCG
        }
    }
    FallBack Off
}
