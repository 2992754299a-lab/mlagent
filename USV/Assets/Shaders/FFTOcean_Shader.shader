Shader "USV/FFT Ocean URP"
{
    Properties
    {
        _WaterColor("海水颜色 / Water Color", Color) = (0.035, 0.25, 0.32, 1)
        _CrestColor("浪峰颜色 / Crest Color", Color) = (0.12, 0.45, 0.48, 1)
        _WaveStrength("起伏强度 / Wave Strength", Range(0, 3)) = 0.6
        _Smoothness("光滑度 / Smoothness", Range(0, 1)) = 0.8
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        TEXTURE2D_ARRAY(_DisplacementTexture); SAMPLER(sampler_DisplacementTexture);
        TEXTURE2D_ARRAY(_SlopeTexture); SAMPLER(sampler_SlopeTexture);
        CBUFFER_START(UnityPerMaterial)
            float4 _WaterColor, _CrestColor;
            float4 _LayerScaleWeight[4];
            float _WaveStrength, _Smoothness, _GridTexelSize;
            int _LayerCount;
        CBUFFER_END

        void OceanData(float2 worldXZ, out float3 displacement, out float2 slope)
        {
            displacement = 0; slope = 0;
            for (int layer = 0; layer < _LayerCount; layer++)
            {
                float2 uv = worldXZ * _LayerScaleWeight[layer].x + 0.5 * _GridTexelSize;
                float weight = _LayerScaleWeight[layer].y;
                displacement += SAMPLE_TEXTURE2D_ARRAY_LOD(_DisplacementTexture, sampler_DisplacementTexture, uv, layer, 0).xyz * weight;
                slope += SAMPLE_TEXTURE2D_ARRAY_LOD(_SlopeTexture, sampler_SlopeTexture, uv, layer, 0).xy * weight;
            }
            displacement *= _WaveStrength;
            slope *= _WaveStrength;
        }
        struct Attributes { float4 positionOS : POSITION; };
        ENDHLSL

        Pass
        {
            Name "OceanForward"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Back ZWrite On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float height : TEXCOORD2; };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                float3 displacement; float2 slope;
                OceanData(world.xz, displacement, slope);
                output.positionWS = world + displacement;
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = normalize(float3(-slope.x, 1, -slope.y));
                output.height = displacement.y;
                return output;
            }
            half4 Frag(Varyings input) : SV_Target
            {
                float3 normal = normalize(input.normalWS);
                float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                Light sun = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                float diffuse = saturate(dot(normal, sun.direction));
                float fresnel = 0.02 + 0.98 * pow(1 - saturate(dot(normal, view)), 5);
                float3 baseColor = lerp(_WaterColor.rgb, _CrestColor.rgb, saturate(input.height * 1.5 + 0.2));
                float3 ambient = max(SampleSH(normal), float3(0.12, 0.12, 0.12));
                float3 color = baseColor * (ambient + sun.color * diffuse * sun.shadowAttenuation * 0.65);
                float3 halfDirection = SafeNormalize(sun.direction + view);
                float highlight = pow(saturate(dot(normal, halfDirection)), lerp(24.0, 256.0, _Smoothness));
                color += sun.color * highlight * sun.shadowAttenuation * lerp(0.2, 0.9, _Smoothness);
                float3 sky = max(SampleSH(reflect(-view, normal)), float3(0.16, 0.24, 0.32));
                color = lerp(color, sky, fresnel * 0.6);
                return half4(color, 1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "OceanDepth"
            Tags { "LightMode"="DepthOnly" }
            ColorMask R ZWrite On Cull Back
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            float4 DepthVert(Attributes input) : SV_POSITION
            {
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                float3 displacement; float2 slope;
                OceanData(world.xz, displacement, slope);
                return TransformWorldToHClip(world + displacement);
            }
            half DepthFrag() : SV_Target { return 0; }
            ENDHLSL
        }
    }
    FallBack Off
}
