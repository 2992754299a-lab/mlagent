// Boat Attack appearance port. Original algorithms: Unity Technologies, Unity Companion License.
// Pinned upstream and modifications are recorded in Assets/Art/BoatAttack/ORIGIN.txt.
// Geometry is the accepted Crest vertex path with the combined FFT + native dynamic wake.
#ifndef USV_BOAT_ATTACK_CREST_INCLUDED
#define USV_BOAT_ATTACK_CREST_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
// Crest provides planar reflections. Keep URP probe/sky fallback without its SSR path.
#define _SCREENSPACEREFLECTIONS_OFF 1
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Editor/ShaderGraph/Includes/ShaderPass.hlsl"
#define SHADERPASS SHADERPASS_FORWARD
#include "Packages/com.waveharmonic.crest/Runtime/Shaders/Surface/Vertex.hlsl"

TEXTURE2D(_AbsorptionScatteringRamp); SAMPLER(sampler_AbsorptionScatteringRamp);
TEXTURE2D(_SurfaceMap); SAMPLER(sampler_SurfaceMap);
Texture2DArray _Crest_ReflectionTexture;
SamplerState sampler_Crest_ReflectionTexture;

CBUFFER_START(UnityPerMaterial)
float _Visibility, _DetailStrength, _DetailScale, _DetailSpeed;
float _RefractionStrength, _Smoothness, _FresnelBase, _ReflectionDistortion;
float _Crest_PlanarReflectionsEnabled, _SSSStrength, _GeometryOnly;
float4 _Crest_Absorption;
float _WakeFlowStrength;
CBUFFER_END

// Bound by FFTToCrestDisplay. No second wave clock or amplitude is introduced here.
float _USVWaveTime, _USVWaveBound, _USVSeaLevel, _USVReflectionAvailable;
struct USVWaterAttributes
{
    float3 positionOS : POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};
struct USVWaterVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float2 undisplacedXZ : TEXCOORD1;
    float lodAlpha : TEXCOORD2;
    float fog : TEXCOORD3;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

USVWaterVaryings USVWaterVertex(USVWaterAttributes input)
{
    USVWaterVaryings output = (USVWaterVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    float levelOffset;
    float2 levelDerivatives, flow;
    // This call owns snapping, LOD stitching and the ONLY displacement application.
    Vertex_float(TransformObjectToWorld(input.positionOS), GetObjectToWorldMatrix()._m03_m13_m23,
        _WorldSpaceCameraPos, _Time.y, output.positionWS, output.undisplacedXZ,
        output.lodAlpha, levelOffset, levelDerivatives, flow);
    output.positionCS = TransformWorldToHClip(output.positionWS);
    output.fog = ComputeFogFactor(output.positionCS.z);
    return output;
}

float3 USVBaseNormal(float2 worldXZ, float lodAlpha)
{
    half2 normalXZ = 0;
    half determinant = 0;
    const uint slice0 = _Crest_LodIndex;
    // Match Crest's vertex weights, including its extra zero-weight terminal cascade.
    const uint slice1 = slice0 + 1;
    const WaveHarmonic::Crest::Cascade cascade0 = WaveHarmonic::Crest::Cascade::Make(slice0);
    const WaveHarmonic::Crest::Cascade cascade1 = WaveHarmonic::Crest::Cascade::Make(slice1);
    const float weight0 = (1 - lodAlpha) * cascade0._Weight;
    const float weight1 = (1 - weight0) * cascade1._Weight;
    if (weight0 > m_CrestSampleLodThreshold)
        WaveHarmonic::Crest::Cascade::MakeAnimatedWaves(slice0).SampleNormals(worldXZ, weight0, normalXZ, determinant);
    if (weight1 > m_CrestSampleLodThreshold)
        WaveHarmonic::Crest::Cascade::MakeAnimatedWaves(slice1).SampleNormals(worldXZ, weight1, normalXZ, determinant);
    return normalize(float3(normalXZ.x, 1, normalXZ.y));
}

bool USVIsSky(float depth)
{
#if UNITY_REVERSED_Z
    return depth < 0.00001;
#else
    return depth > 0.99999;
#endif
}

float3 USVScenePosition(float2 uv, float depth)
{
#if !UNITY_REVERSED_Z
    depth = lerp(UNITY_NEAR_CLIP_VALUE, 1, depth);
#endif
    return ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);
}

float USVThickness(float2 uv, float3 waterPosition, out float verticalDepth)
{
    float raw = SampleSceneDepth(uv);
    if (USVIsSky(raw)) { verticalDepth = _Visibility; return _Visibility; }
    float3 scene = USVScenePosition(uv, raw);
    verticalDepth = max(waterPosition.y - scene.y, 0);
    // Signed eye-depth difference also supports orthographic cameras.
    return -TransformWorldToView(scene).z + TransformWorldToView(waterPosition).z;
}

half3 USVRamp(float depth01, float row)
{
    return SAMPLE_TEXTURE2D(_AbsorptionScatteringRamp, sampler_AbsorptionScatteringRamp,
        float2(saturate(depth01), row)).rgb;
}

#include "VesselWakeFlow.hlsl"

half4 USVWaterFragment(USVWaterVaryings input, bool frontFace : SV_IsFrontFace) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    float3 baseNormal = USVBaseNormal(input.undisplacedXZ, input.lodAlpha);
    if (_GeometryOnly > 0.5)
    {
        // Preserve the observation base and the actual combined displacement.
        // Visual flow remains independent of geometry; foam is pending redesign.
        float3 v = SafeNormalize(_WorldSpaceCameraPos - input.positionWS);
        float3 l = normalize(float3(-0.5, 0.3, 0.8));
        float3 observedNormal = USVVisualWakeNormal(baseNormal, input.undisplacedXZ);
        float diffuse = 0.3 + 0.7 * saturate(dot(observedNormal, l));
        float highlight = pow(saturate(dot(observedNormal, SafeNormalize(l + v))), 160);
        half3 observed = half3(0.09, 0.38, 0.52) * diffuse + highlight * 0.8;
        return half4(MixFog(observed, input.fog), 1);
    }

    float2 uv = GetNormalizedScreenSpaceUV(input.positionCS);
    float verticalDepth;
    float thickness = max(USVThickness(uv, input.positionWS, verticalDepth), 0);
    float2 detailUV = input.undisplacedXZ * _DetailScale;
    float time = _USVWaveTime * _DetailSpeed;
    // Original Boat Attack packed RG surface detail, sampled at two scales/directions.
    half2 detail0 = SAMPLE_TEXTURE2D(_SurfaceMap, sampler_SurfaceMap, detailUV + time * 0.05).rg * 2 - 1;
    half2 detail1 = SAMPLE_TEXTURE2D(_SurfaceMap, sampler_SurfaceMap, detailUV * 4 - time * 0.1).rg * 2 - 1;
    half2 detail = (detail0 + detail1 * 0.5) * _DetailStrength * saturate(thickness * 0.25 + 0.25);
    float3 normal = normalize(baseNormal + float3(detail.x, 0, detail.y));
    normal = USVVisualWakeNormal(normal, input.undisplacedXZ);
    float3 view = SafeNormalize(_WorldSpaceCameraPos - input.positionWS);
    if (dot(normal, view) < 0) normal = -normal;

    // Reject refraction that samples foreground geometry (eg the above-water hull).
    float2 refractedUV = clamp(uv + normal.xz * _RefractionStrength * saturate(thickness), 0.001, 0.999);
    float ignored;
    float refractedDepth = USVThickness(refractedUV, input.positionWS, ignored);
    if (refractedDepth <= 0) { refractedUV = uv; refractedDepth = thickness; }
    float depth01 = saturate(refractedDepth / max(_Visibility, 0.01));
    half3 absorption = USVRamp(depth01, 0.0);
    half3 scattering = USVRamp(depth01, 0.375);
    half3 refraction = SampleSceneColor(refractedUV) * absorption;

    Light light = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
    half shadow = light.shadowAttenuation * light.distanceAttenuation;
    half3 gi = max(SampleSH(normal), 0.03);
    half relativeHeight = saturate((input.positionWS.y - _USVSeaLevel) / max(_USVWaveBound, 0.05) * 0.5 + 0.5);
    half backLight = pow(saturate(dot(view, -light.direction) * relativeHeight), 3) * 5 * _SSSStrength;
    half3 sss = (saturate(light.direction.y) * light.color * shadow + backLight * light.color * shadow + gi) * scattering;

    half roughness = max(1 - _Smoothness, 0.02);
    // The position/UV overload supports Forward+ reflection-probe atlas and sky fallback.
    // The legacy cubemap-only overload reads per-object data that Forward+ can omit.
    half3 reflection = GlossyEnvironmentReflection(reflect(-view, normal), input.positionWS,
        roughness, 1.0, uv);
    if (_Crest_PlanarReflectionsEnabled > 0.5 && _USVReflectionAvailable > 0.5)
    {
        // Crest's above-water slice. Distortion follows Boat Attack's screen-space method.
        float2 reflectionUV = clamp(uv + normal.zx * _ReflectionDistortion * float2(0.25, 1), 0.001, 0.999);
        half4 planar = _Crest_ReflectionTexture.SampleLevel(sampler_Crest_ReflectionTexture,
            float3(reflectionUV, 0), roughness * 5);
        reflection = lerp(reflection, planar.rgb, saturate(planar.a));
    }
    half fresnel = _FresnelBase + (1 - _FresnelBase) * pow(1 - saturate(dot(normal, view)), 5);
    BRDFData brdf;
    half alpha = 1;
    InitializeBRDFData(half3(0,0,0), 0, half3(1,1,1), _Smoothness, alpha, brdf);
    half3 specular = DirectBRDFSpecular(brdf, normal, light.direction, view) * light.color * shadow;
    half3 color = lerp(refraction, reflection, fresnel) + sss + specular;

    return half4(MixFog(max(color, 0), input.fog), 1);
}
#endif
