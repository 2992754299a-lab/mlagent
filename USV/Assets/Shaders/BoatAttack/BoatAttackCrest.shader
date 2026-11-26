Shader "USV/Water/Boat Attack on Crest"
{
    Properties
    {
        [Header(Boat Attack Appearance)]
        [NoScaleOffset] _AbsorptionScatteringRamp("Absorption / Scattering / Foam Ramp", 2D) = "white" {}
        [NoScaleOffset] _SurfaceMap("Packed Surface Detail (RG)", 2D) = "gray" {}
        [NoScaleOffset] _FoamMap("Foam Texture", 2D) = "black" {}
        _Visibility("Water Visibility (m)", Range(1,100)) = 40
        _DetailStrength("Detail Normal Strength", Range(0,1)) = 0.15
        _DetailScale("Detail Tiling (1/m)", Range(0.01,1)) = 0.1
        _DetailSpeed("Detail Animation Speed", Range(0,2)) = 0.5
        _RefractionStrength("Refraction Strength", Range(0,0.1)) = 0.025
        _Smoothness("Smoothness", Range(0,1)) = 0.95
        _FresnelBase("Normal Incidence Reflectance", Range(0,0.15)) = 0.02
        _ReflectionDistortion("Planar Reflection Distortion", Range(0,0.1)) = 0.025
        [ToggleUI] _Crest_PlanarReflectionsEnabled("Crest Planar Reflections", Float) = 1
        _SSSStrength("Boat Attack Back Lighting", Range(0,5)) = 1
        _FoamStrength("Visual Foam Strength", Range(0,1)) = 0
        [ToggleUI] _GeometryOnly("Acceptance: Geometry Only", Float) = 0
        [HideInInspector] _Crest_Absorption("Crest Absorption Compatibility", Vector) = (0.2,0.08,0.04,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent-100" }
        Cull Off
        ZWrite On
        ZTest LEqual

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }
            // Refraction already includes the opaque scene color. Output it once.
            Blend One Zero
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex USVWaterVertex
            #pragma fragment USVWaterFragment
            #pragma multi_compile_instancing
            #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
            #pragma multi_compile_fog
            // Match the active URP Forward+ renderer and its reflection-probe bindings.
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "BoatAttackCrest.hlsl"
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex USVWaterVertex
            #pragma fragment USVWaterDepth
            #pragma multi_compile_instancing
            #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
            #include "BoatAttackCrest.hlsl"
            half4 USVWaterDepth(USVWaterVaryings input) : SV_Target { return 0; }
            ENDHLSL
        }
    }
    FallBack "Hidden/InternalErrorShader"
}
