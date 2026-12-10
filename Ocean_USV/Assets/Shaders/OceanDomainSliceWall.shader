Shader "USV/Environment/DomainSliceWall"
{
    Properties
    {
        _TopColor ("Waterline Color", Color) = (0.12, 0.56, 0.68, 0.32)
        _BottomColor ("Deep Wall Color", Color) = (0.03, 0.14, 0.24, 0.58)
        _RimColor ("Waterline Edge Color", Color) = (0.65, 0.92, 1.0, 0.85)
        _RimThickness ("Waterline Edge UV Height", Range(0.001, 0.1)) = 0.015
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "SliceWall"
            Cull Off
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex WallVertex
            #pragma fragment WallFragment
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _TopColor;
                half4 _BottomColor;
                half4 _RimColor;
                float _RimThickness;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float heightUV : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings WallVertex(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output = (Varyings)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.heightUV = input.uv.y;
                return output;
            }

            half4 WallFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half4 color = lerp(_BottomColor, _TopColor, input.heightUV);
                float rim = smoothstep(1.0 - _RimThickness, 1.0 - 0.5 * _RimThickness, input.heightUV);
                color = lerp(color, _RimColor, rim);
                half fog = InitializeInputDataFog(float4(input.positionWS, 1.0), 0.0h);
                color.rgb = MixFog(color.rgb, fog);
                return color;
            }
            ENDHLSL
        }
    }
}
