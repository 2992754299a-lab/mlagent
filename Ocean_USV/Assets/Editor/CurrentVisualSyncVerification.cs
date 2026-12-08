using System;
using System.Text;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    public static class CurrentVisualSyncVerification
    {
        [MenuItem("USV/Ocean Current/Run Visual Sync Verification")]
        public static void RunMenu()
        {
            var report = new StringBuilder();
            report.AppendLine("=== Ocean Current Visual Sync Verification ===");
            int failures = 0;

            Scene previewScene = EditorSceneManager.NewPreviewScene();
            try
            {
                var envGo = new GameObject("VisualSyncEnv");
                SceneManager.MoveGameObjectToScene(envGo, previewScene);
                var env = envGo.AddComponent<MarineEnvironment>();
                var field = envGo.AddComponent<ProceduralCurrentField>();
                field.autoStepInFixedUpdate = false;
                env.proceduralCurrent = field;

                failures += RunCheck("1. Signed Flow Buffer Sampling (L1 + L2)", report,
                    () => VerifyFlowBufferSampling(env, field));
                failures += RunCheck("2. Texel Snapping Determinism", report,
                    VerifyTexelSnapping);
                failures += RunCheck("3. RGFloat Texture & Safety Guards", report,
                    () => VerifyTextureAndGuards(previewScene, env));
            }
            finally
            {
                if (previewScene.IsValid())
                    EditorSceneManager.ClosePreviewScene(previewScene);
            }

            report.AppendLine(failures == 0
                ? "RESULT: ALL 3 VISUAL SYNC CHECKS PASSED."
                : "RESULT: FAILED (" + failures + " check(s) failed).");
            Debug.Log(report.ToString());
        }

        private static int RunCheck(string name, StringBuilder report, Func<string> body)
        {
            try
            {
                string detail = body();
                report.AppendLine("[PASS] " + name + " -> " + detail);
                return 0;
            }
            catch (Exception ex)
            {
                report.AppendLine("[FAIL] " + name + " -> " + ex.Message);
                return 1;
            }
        }

        private static string VerifyFlowBufferSampling(MarineEnvironment env, ProceduralCurrentField field)
        {
            env.currentSpeedMps = 0.6f;
            env.currentHeadingDegrees = 225f;
            field.shearFlow = new ProceduralCurrentField.ShearFlowConfig
            {
                enabled = true,
                profile = ProceduralCurrentField.ShearFlowConfig.Profile.Tanh,
                peakSpeedMps = 0.4f,
                headingDegrees = 90f,
                widthMeters = 8f,
                originOffsetXZ = Vector2.zero,
                lateralDriftSpeedMps = 0f
            };
            field.vortices.Clear();
            field.vortices.Add(new ProceduralCurrentField.VortexSpec
            {
                enabled = true,
                centerXZ = new Vector2(10f, -6f),
                coreRadiusMeters = 5f,
                peakSpeedMps = 0.5f,
                driftVelocityXZ = Vector2.zero
            });

            const int res = 32;
            const float coverage = 80f;
            const float seaLevel = 0f;
            const float simTime = 2.5f;
            Vector2 centerXZ = new Vector2(4f, -3f);
            Vector2 sizeXZ = new Vector2(coverage, coverage);

            var tex = new Texture2D(res, res, TextureFormat.RGFloat, false, true);
            try
            {
                NativeArray<Vector2> raw = tex.GetRawTextureData<Vector2>();
                CrestCurrentFlowInput.SampleCurrentToBuffer(
                    env, centerXZ, sizeXZ, res, seaLevel, simTime, raw, out float maxSpeed);
                tex.Apply(false, false);

                float maxErr = 0f;
                bool hasNegativeX = false;
                bool hasNegativeZ = false;
                for (int iy = 0; iy < res; iy++)
                {
                    float z = centerXZ.y + (((iy + 0.5f) / res) - 0.5f) * coverage;
                    for (int ix = 0; ix < res; ix++)
                    {
                        float x = centerXZ.x + (((ix + 0.5f) / res) - 0.5f) * coverage;
                        Vector3 expected = env.SampleCurrent(new Vector3(x, seaLevel, z), simTime);
                        Color pixel = tex.GetPixel(ix, iy);
                        float err = new Vector2(pixel.r - expected.x, pixel.g - expected.z).magnitude;
                        if (err > maxErr) maxErr = err;
                        if (pixel.r < -0.1f) hasNegativeX = true;
                        if (pixel.g < -0.1f) hasNegativeZ = true;
                    }
                }

                Assert(maxErr < 1e-5f, "RGFloat round-trip mismatch, maxErr=" + maxErr);
                Assert(hasNegativeX && hasNegativeZ, "Expected signed negative flow values in RGFloat texture.");
                Assert(maxSpeed > 0.5f, "Expected maxSpeed > 0.5, got " + maxSpeed);
                return $"res={res}x{res}, maxSpeed={maxSpeed:F3}m/s, roundTripMaxErr={maxErr:E2}";
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        private static string VerifyTexelSnapping()
        {
            const float coverage = 120f;
            const int res = 64;
            float texel = coverage / res;

            Vector3 baseSnap = CrestCurrentFlowInput.ComputeSnappedPosition(
                new Vector3(10f, 3f, -15f), 0.5f, coverage, res);
            Vector3 subTexel = CrestCurrentFlowInput.ComputeSnappedPosition(
                baseSnap + new Vector3(texel * 0.2f, 0f, -texel * 0.25f), 0.5f, coverage, res);
            Vector3 multiTexel = CrestCurrentFlowInput.ComputeSnappedPosition(
                baseSnap + new Vector3(texel * 3.1f, 0f, texel * 2.2f), 0.5f, coverage, res);

            Assert(Mathf.Abs(baseSnap.y - 0.5f) < 1e-5f, "Expected seaLevel Y=0.5, got " + baseSnap.y);
            Assert((subTexel - baseSnap).magnitude < 1e-5f, "Sub-texel move should keep snapped center fixed.");
            Vector3 expectedShift = baseSnap + new Vector3(texel * 3f, 0f, texel * 2f);
            Assert((multiTexel - expectedShift).magnitude < 1e-4f, "Multi-texel snap mismatch.");

            return $"texelSize={texel:F4}m, subTexelStable=true";
        }

        private static string VerifyTextureAndGuards(Scene scene, MarineEnvironment env)
        {
            var flowGo = new GameObject("TestFlowInput");
            SceneManager.MoveGameObjectToScene(flowGo, scene);
            var lodInput = flowGo.AddComponent<FlowLodInput>();
            var flowVisual = flowGo.AddComponent<CrestCurrentFlowInput>();
            flowVisual.environment = env;

            bool refreshedWithoutWater = flowVisual.ForceRefreshNow(0f);
            Assert(!refreshedWithoutWater, "Expected ForceRefreshNow to refuse when WaterRenderer/Texture mode missing.");
            Assert(Mathf.Abs(lodInput.Weight) < 1e-6f, "Expected Weight=0 when invalid.");

            var streamGo = new GameObject("TestStreamlineVisualizer");
            SceneManager.MoveGameObjectToScene(streamGo, scene);
            var streamVis = streamGo.AddComponent<CurrentStreamlineVisualizer>();
            streamVis.environment = env;
            Assert(streamGo.GetComponent<ParticleSystem>() != null, "ParticleSystem missing.");

            return $"guardStatus=\"{flowVisual.Status}\", streamlineReady=true";
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
