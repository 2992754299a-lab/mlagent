using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USV.Simulation.Editor
{
    public static class CurrentDynamicsVerification
    {
        private const string UsvPrefabPath = "Assets/Resources/Prefabs/Vessels/USV.prefab";
        private const float FixedDt = 0.02f;
        private const float WaterDensity = 1025f;

        private sealed class VerificationHarness : IDisposable
        {
            private readonly Scene tempScene;
            private readonly SimulationMode previousSimMode;
            public readonly MarineEnvironment Env;
            public readonly ProceduralCurrentField Field;
            public readonly GameObject VesselGo;
            public readonly Rigidbody Body;
            public readonly HullBuoyancy Hull;
            public readonly VesselDynamics Dynamics;

            private float[] flatHeights;
            private Vector3[] zeroWaveVelocities;

            public VerificationHarness()
            {
                previousSimMode = Physics.simulationMode;
                Physics.simulationMode = SimulationMode.Script;
                tempScene = EditorSceneManager.NewPreviewScene();

                var envGo = new GameObject("VerificationEnvironment");
                SceneManager.MoveGameObjectToScene(envGo, tempScene);
                Env = envGo.AddComponent<MarineEnvironment>();
                Field = envGo.AddComponent<ProceduralCurrentField>();
                Field.autoStepInFixedUpdate = false;
                Env.proceduralCurrent = Field;

                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(UsvPrefabPath);
                if (prefab == null)
                    throw new InvalidOperationException("Cannot load USV prefab at " + UsvPrefabPath);

                VesselGo = (GameObject)PrefabUtility.InstantiatePrefab(prefab, tempScene);
                VesselGo.transform.SetPositionAndRotation(new Vector3(0f, -0.14f, 0f), Quaternion.identity);

                Body = VesselGo.GetComponent<Rigidbody>();
                Hull = VesselGo.GetComponent<HullBuoyancy>();
                Dynamics = VesselGo.GetComponent<VesselDynamics>();

                CrestWaterSurface crest = VesselGo.GetComponent<CrestWaterSurface>();
                if (crest != null) crest.enabled = false;
                Dynamics.enabled = false;
                Dynamics.enableResistance = true;
                Dynamics.enablePropulsion = false;
                Dynamics.currentEnvironment = Env;

                Body.centerOfMass = Dynamics.localCenterOfMass;
                Body.automaticInertiaTensor = true;
                Body.ResetInertiaTensor();
                if (!Hull.RebuildSamples())
                    throw new InvalidOperationException("Failed to rebuild HullBuoyancy samples on USV prefab.");

                flatHeights = new float[Hull.SampleCount];
                zeroWaveVelocities = new Vector3[Hull.SampleCount];
            }

            public void ResetVessel(Vector3 position, float yawDegrees = 0f)
            {
                Quaternion rot = Quaternion.Euler(0f, yawDegrees, 0f);
                Body.linearVelocity = Vector3.zero;
                Body.angularVelocity = Vector3.zero;
                Body.position = position;
                Body.rotation = rot;
                VesselGo.transform.SetPositionAndRotation(position, rot);
                Physics.SyncTransforms();
            }

            public void DisableAllCurrentLayers()
            {
                Env.windSpeedMps = 0f;
                Env.enableWindDrift = false;
                Env.currentSpeedMps = 0f;
                Env.currentHeadingDegrees = 0f;
                Field.tidalCurrent.enabled = false;
                Field.ouDrift.enabled = false;
                Field.shearFlow.enabled = false;
                Field.vortices.Clear();
                Field.curlNoise.enabled = false;
                Field.ResetDynamicState(12345);
            }

            public (VesselLoad buoyancy, VesselLoad resistance) StepOnce(float simTime, bool applyToBody = true)
            {
                Env.StepDynamicState(FixedDt);
                var state = new VesselState(Body);
                Vector3[] positions = Hull.GetQueryPositions(state);
                VesselLoad buoyancy = Hull.CalculateBuoyancy(state, flatHeights, zeroWaveVelocities, WaterDensity);
                VesselLoad resistance = VesselDynamics.CalculateResistance(
                    state, Hull.WetSamples, Dynamics.linearResistance, Dynamics.quadraticResistance, Env, simTime);
                if (applyToBody)
                {
                    VesselLoad total = buoyancy;
                    total.Add(resistance);
                    Body.AddForce(total.Force, ForceMode.Force);
                    Body.AddTorque(total.Torque, ForceMode.Force);
                    tempScene.GetPhysicsScene().Simulate(FixedDt);
                }
                return (buoyancy, resistance);
            }

            public void Dispose()
            {
                Physics.simulationMode = previousSimMode;
                if (tempScene.IsValid())
                    EditorSceneManager.ClosePreviewScene(tempScene);
            }
        }

        [MenuItem("USV/Ocean Current/Run Dynamics Verification")]
        public static void RunMenu()
        {
            RunAll(false);
        }

        public static void RunBatch()
        {
            RunAll(true);
        }

        private static void RunAll(bool exitOnFinish)
        {
            var report = new StringBuilder();
            report.AppendLine("=== Ocean Current & USV Dynamics Verification ===");
            int failures = 0;

            using (var harness = new VerificationHarness())
            {
                failures += RunCheck("1. Zero-Current Flat-Water Baseline", report, () => VerifyZeroCurrentBaseline(harness));
                failures += RunCheck("2. L1 Uniform Current Drift Convergence", report, () => VerifyUniformDrift(harness));
                failures += RunCheck("3. L1 Tidal + OU Slow Drift", report, () => VerifyTidalAndOu(harness));
                failures += RunCheck("4. L2 Shear Flow Emergent Yaw Torque", report, () => VerifyShearEmergentYaw(harness));
                failures += RunCheck("5. L2 Lamb-Oseen Vortex Math & Yaw", report, () => VerifyLambOseenVortex(harness));
                failures += RunCheck("6. L2 Curl Noise & RL Randomization", report, () => VerifyCurlNoiseAndRandomization(harness));
                failures += RunCheck("7. Crest Wave & Wind Drift Boundary", report, () => VerifyWaveAndWindBoundary(harness));
            }

            report.AppendLine(failures == 0
                ? "RESULT: ALL 7 CHECKS PASSED."
                : "RESULT: FAILED (" + failures + " check(s) failed).");
            Debug.Log(report.ToString());

            if (exitOnFinish)
                EditorApplication.Exit(failures == 0 ? 0 : 1);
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

        private static string VerifyZeroCurrentBaseline(VerificationHarness h)
        {
            h.DisableAllCurrentLayers();
            h.ResetVessel(new Vector3(0f, -0.14f, 0f));

            VesselLoad lastBuoyancy = default;
            for (int i = 0; i < 250; i++)
                (lastBuoyancy, _) = h.StepOnce(i * FixedDt);

            Vector3 v = h.Body.linearVelocity;
            float horizSpeed = new Vector2(v.x, v.z).magnitude;
            float yawRate = Mathf.Abs(h.Body.angularVelocity.y);
            float expectedWeight = h.Body.mass * Mathf.Abs(Physics.gravity.y);
            Assert(horizSpeed < 0.02f, "Expected horizSpeed < 0.02, got " + horizSpeed);
            Assert(yawRate < 0.02f, "Expected yawRate < 0.02, got " + yawRate);
            Assert(Mathf.Abs(lastBuoyancy.Force.y - expectedWeight) < 10f,
                "Expected buoyancy near " + expectedWeight + " N, got " + lastBuoyancy.Force.y);

            return $"samples={h.Hull.SampleCount}, buoyancyY={lastBuoyancy.Force.y:F2}N (mg={expectedWeight:F2}N), horizSpeed={horizSpeed:F5}m/s";
        }

        private static string VerifyUniformDrift(VerificationHarness h)
        {
            h.DisableAllCurrentLayers();
            h.ResetVessel(new Vector3(0f, -0.14f, 0f));
            // 先让垂向吃水稳定
            for (int i = 0; i < 100; i++) h.StepOnce(i * FixedDt);
            h.Body.linearVelocity = Vector3.zero;
            h.Body.angularVelocity = Vector3.zero;

            h.Env.currentSpeedMps = 0.8f;
            h.Env.currentHeadingDegrees = 90f;
            (_, VesselLoad res90) = h.StepOnce(0f, false);

            h.Env.currentHeadingDegrees = 270f;
            (_, VesselLoad res270) = h.StepOnce(0f, false);
            Assert(res90.Force.x > 5f && res270.Force.x < -5f,
                $"Expected opposite X forces, got {res90.Force.x} vs {res270.Force.x}");
            Assert(Mathf.Abs(res90.Force.x + res270.Force.x) < 1e-3f,
                $"Expected symmetric X forces, diff={res90.Force.x + res270.Force.x}");

            h.Env.currentHeadingDegrees = 90f;
            float initialHorizDrag = new Vector2(res90.Force.x, res90.Force.z).magnitude;
            VesselLoad finalRes = default;
            for (int i = 0; i < 750; i++)
                (_, finalRes) = h.StepOnce(i * FixedDt);

            Vector3 v = h.Body.linearVelocity;
            float finalHorizDrag = new Vector2(finalRes.Force.x, finalRes.Force.z).magnitude;
            Assert(Mathf.Abs(v.x - 0.8f) < 0.05f, "Expected v.x near 0.8, got " + v.x);
            Assert(Mathf.Abs(v.z) < 0.05f, "Expected |v.z| < 0.05, got " + v.z);
            Assert(finalHorizDrag < initialHorizDrag * 0.05f,
                $"Expected drag decay < 5%, got {finalHorizDrag} vs initial {initialHorizDrag}");

            return $"F90.x={res90.Force.x:F2}N, F270.x={res270.Force.x:F2}N, vFinal=({v.x:F3}, {v.z:F3})m/s, dragRatio={finalHorizDrag / initialHorizDrag:P2}";
        }

        private static string VerifyTidalAndOu(VerificationHarness h)
        {
            h.DisableAllCurrentLayers();
            h.Field.tidalCurrent = new ProceduralCurrentField.TidalCurrentConfig
            {
                enabled = true,
                amplitudeMps = 0.4f,
                headingDegrees = 0f,
                periodSeconds = 16f,
                phaseRadians = 0f
            };
            Vector3 quarter = h.Env.SampleCurrent(Vector3.zero, 4f);
            Vector3 threeQuarter = h.Env.SampleCurrent(Vector3.zero, 12f);
            Assert(Mathf.Abs(quarter.z - 0.4f) < 1e-4f, "Expected tidal peak +0.4, got " + quarter.z);
            Assert(Mathf.Abs(threeQuarter.z + 0.4f) < 1e-4f, "Expected tidal trough -0.4, got " + threeQuarter.z);

            h.Field.ouDrift = new ProceduralCurrentField.OuDriftConfig
            {
                enabled = true,
                speedTauSeconds = 5f,
                speedSigmaMps = 0.2f,
                maxSpeedDeltaMps = 0.4f,
                headingTauSeconds = 5f,
                headingSigmaDegrees = 20f,
                maxHeadingDeltaDegrees = 35f
            };
            h.Field.ResetDynamicState(777);
            var seqA = new List<float>();
            for (int i = 0; i < 100; i++)
            {
                h.Env.StepDynamicState(FixedDt);
                seqA.Add(h.Field.CurrentOuSpeedDeltaMps);
                Assert(Mathf.Abs(h.Field.CurrentOuSpeedDeltaMps) <= 0.4001f, "OU speed exceeded bound.");
                Assert(Mathf.Abs(h.Field.CurrentOuHeadingDeltaDegrees) <= 35.001f, "OU heading exceeded bound.");
            }
            h.Field.ResetDynamicState(777);
            for (int i = 0; i < 100; i++)
            {
                h.Env.StepDynamicState(FixedDt);
                Assert(Mathf.Abs(seqA[i] - h.Field.CurrentOuSpeedDeltaMps) < 1e-6f, "OU same seed not reproducible.");
            }
            h.Field.ResetDynamicState(888);
            for (int i = 0; i < 20; i++) h.Env.StepDynamicState(FixedDt);
            Assert(Mathf.Abs(seqA[19] - h.Field.CurrentOuSpeedDeltaMps) > 1e-4f, "OU different seed matched unexpectedly.");

            h.Env.currentSpeedMps = 0.3f;
            h.ResetVessel(new Vector3(0f, -0.14f, 0f));
            for (int i = 0; i < 400; i++) h.StepOnce(i * FixedDt);
            Vector3 v = h.Body.linearVelocity;
            float horizSpeed = new Vector2(v.x, v.z).magnitude;
            Assert(!float.IsNaN(horizSpeed) && horizSpeed > 0.05f, "Expected smooth response under tidal+OU, got " + horizSpeed);

            return $"tidal=(+{quarter.z:F2}, {threeQuarter.z:F2})m/s, ouSpeed={h.Field.CurrentOuSpeedDeltaMps:F3}m/s, vMag={horizSpeed:F3}m/s";
        }

        private static string VerifyShearEmergentYaw(VerificationHarness h)
        {
            h.DisableAllCurrentLayers();
            h.ResetVessel(new Vector3(0f, -0.14f, 0f), 0f);
            for (int i = 0; i < 100; i++) h.StepOnce(i * FixedDt);
            h.Body.linearVelocity = Vector3.zero;
            h.Body.angularVelocity = Vector3.zero;

            h.Field.shearFlow = new ProceduralCurrentField.ShearFlowConfig
            {
                enabled = true,
                profile = ProceduralCurrentField.ShearFlowConfig.Profile.Tanh,
                peakSpeedMps = 1.0f,
                headingDegrees = 90f,
                widthMeters = 1.0f,
                originOffsetXZ = Vector2.zero,
                lateralDriftSpeedMps = 0f
            };
            Vector3 centerFlow = h.Env.SampleCurrent(Vector3.zero, 0f);
            Assert(centerFlow.magnitude < 1e-5f, "Expected zero center current at shear axis, got " + centerFlow);

            (_, VesselLoad resPos) = h.StepOnce(0f, false);
            h.Field.shearFlow.peakSpeedMps = -1.0f;
            (_, VesselLoad resNeg) = h.StepOnce(0f, false);

            Assert(resPos.Torque.y < -1.0f, "Expected negative emergent yaw torque < -1.0 N*m, got " + resPos.Torque.y);
            Assert(resNeg.Torque.y > 1.0f, "Expected positive emergent yaw torque > +1.0 N*m, got " + resNeg.Torque.y);

            h.Field.shearFlow.peakSpeedMps = 1.0f;
            for (int i = 0; i < 200; i++) h.StepOnce(i * FixedDt);

            float deltaYaw = Mathf.DeltaAngle(0f, h.Body.rotation.eulerAngles.y);
            float omegaY = h.Body.angularVelocity.y;
            Assert(deltaYaw < -10f, "Expected real CCW yaw < -10 deg, got " + deltaYaw);
            Assert(omegaY < 0f, "Expected negative yaw angular velocity, got " + omegaY);

            return $"centerFlow={centerFlow.magnitude:F4}, torqueY=(posShear={resPos.Torque.y:F2} / negShear={resNeg.Torque.y:F2})N*m, yaw4s={deltaYaw:F2}deg";
        }

        private static string VerifyLambOseenVortex(VerificationHarness h)
        {
            h.DisableAllCurrentLayers();
            const float radius = 2.0f;
            h.Field.vortices.Add(new ProceduralCurrentField.VortexSpec
            {
                enabled = true,
                centerXZ = Vector2.zero,
                coreRadiusMeters = radius,
                peakSpeedMps = 1.0f,
                driftVelocityXZ = Vector2.zero
            });

            Vector3 atCenter = h.Env.SampleCurrent(Vector3.zero, 0f);
            Vector3 atRadius = h.Env.SampleCurrent(new Vector3(radius, 0f, 0f), 0f);
            Assert(atCenter.magnitude < 1e-6f, "Expected zero speed at vortex center, got " + atCenter.magnitude);
            Assert(Mathf.Abs(atRadius.magnitude - 1.0f) < 1e-4f, "Expected speed 1.0 at R, got " + atRadius.magnitude);
            float maxDiv = MaxNumericalDivergence(h.Env, 5, 1.5f);
            Assert(maxDiv < 1e-3f, "Vortex divergence too high: " + maxDiv);

            h.ResetVessel(new Vector3(0f, -0.14f, 0f), 0f);
            for (int i = 0; i < 100; i++) h.StepOnce(i * FixedDt);
            h.Body.linearVelocity = Vector3.zero;
            h.Body.angularVelocity = Vector3.zero;

            (_, VesselLoad initialRes) = h.StepOnce(0f, false);
            Assert(initialRes.Torque.y > 0.5f, "Expected positive CW yaw torque > 0.5 N*m, got " + initialRes.Torque.y);

            for (int i = 0; i < 200; i++) h.StepOnce(i * FixedDt);
            float deltaYaw = Mathf.DeltaAngle(0f, h.Body.rotation.eulerAngles.y);
            float omegaY = h.Body.angularVelocity.y;
            Assert(deltaYaw > 10f, "Expected CW yaw > 10 deg, got " + deltaYaw);
            Assert(omegaY > 0f, "Expected positive yaw rate, got " + omegaY);

            return $"|v(R)|={atRadius.magnitude:F5}, maxDiv={maxDiv:E2}, torqueY={initialRes.Torque.y:F2}N*m, yaw4s={deltaYaw:F2}deg";
        }

        private static string VerifyCurlNoiseAndRandomization(VerificationHarness h)
        {
            h.DisableAllCurrentLayers();
            h.Field.curlNoise = new ProceduralCurrentField.CurlNoiseConfig
            {
                enabled = true,
                amplitudeMps = 0.6f,
                spatialScaleMeters = 10f,
                octaves = 2,
                timeScale = 0.08f,
                seedOffset = 42
            };

            float maxDiv = MaxNumericalDivergence(h.Env, 7, 2.2f);
            Assert(maxDiv < 1e-3f, "Curl noise divergence too high: " + maxDiv);

            var profile = ProceduralCurrentField.CurrentRandomizationProfile.Default;
            h.Env.RandomizeCurrent(2026, profile);
            Vector3 pA = h.Env.SampleCurrent(new Vector3(3.5f, 0f, -4.2f), 1.5f);
            float speedA = h.Env.currentSpeedMps;

            h.Env.RandomizeCurrent(2026, profile);
            Vector3 pB = h.Env.SampleCurrent(new Vector3(3.5f, 0f, -4.2f), 1.5f);
            Assert((pA - pB).magnitude < 1e-6f && Mathf.Abs(speedA - h.Env.currentSpeedMps) < 1e-6f,
                "RandomizeCurrent with same seed was not deterministic.");

            h.Env.RandomizeCurrent(9999, profile);
            Vector3 pC = h.Env.SampleCurrent(new Vector3(3.5f, 0f, -4.2f), 1.5f);
            Assert((pA - pC).magnitude > 1e-3f, "RandomizeCurrent with different seed produced identical flow.");

            // Arena 局部坐标隔离检验：平移环境节点后，相对局部坐标的流场完全一致
            h.Field.useLocalCoordinates = true;
            h.Env.transform.position = Vector3.zero;
            Vector3 localOriginFlow = h.Env.SampleCurrent(new Vector3(2f, 0f, -1f), 2.5f);
            Vector3 shift = new Vector3(100f, 0f, -50f);
            h.Env.transform.position = shift;
            Vector3 shiftedFlow = h.Env.SampleCurrent(shift + new Vector3(2f, 0f, -1f), 2.5f);
            h.Env.transform.position = Vector3.zero;
            Assert((localOriginFlow - shiftedFlow).magnitude < 1e-5f,
                "Arena local-coordinate shift altered local current.");

            return $"curlMaxDiv={maxDiv:E2}, deterministic=true, arenaShiftErr={(localOriginFlow - shiftedFlow).magnitude:E2}";
        }

        private static string VerifyWaveAndWindBoundary(VerificationHarness h)
        {
            h.DisableAllCurrentLayers();
            h.Env.windSpeedMps = 10f;
            h.Env.windHeadingDegrees = 0f;
            h.Env.enableWindDrift = false;
            Vector3 noWindDrift = h.Env.SampleCurrent(Vector3.zero, 0f);
            Assert(noWindDrift.magnitude < 1e-6f, "Wind drift leaked when disabled: " + noWindDrift);

            h.Env.enableWindDrift = true;
            h.Env.windDriftFactor = 0.03f;
            h.Env.windDriftAngleOffsetDegrees = 15f;
            Vector3 withWindDrift = h.Env.SampleCurrent(Vector3.zero, 0f);
            Vector3 expectedWindDrift = Quaternion.Euler(0f, 15f, 0f) * new Vector3(0f, 0f, 0.3f);
            Assert((withWindDrift - expectedWindDrift).magnitude < 1e-5f,
                $"Wind drift mismatch: expected {expectedWindDrift}, got {withWindDrift}");

            // 验证 ICurrentField 与 Crest 波浪速度线性叠加边界
            h.Env.enableWindDrift = false;
            h.Env.currentSpeedMps = 0.5f;
            h.Env.currentHeadingDegrees = 90f;
            var samples = new List<HullBuoyancy.WetSample>
            {
                new HullBuoyancy.WetSample(new Vector3(0f, -0.05f, 1f), new Vector3(0f, 0f, 0.2f), 10f)
            };
            var state = new VesselState(h.Body);
            h.ResetVessel(Vector3.zero, 0f);
            state = new VesselState(h.Body);
            VesselLoad splitLoad = VesselDynamics.CalculateResistance(
                state, samples, h.Dynamics.linearResistance, h.Dynamics.quadraticResistance, h.Env, 0f);
            var combinedSamples = new List<HullBuoyancy.WetSample>
            {
                new HullBuoyancy.WetSample(new Vector3(0f, -0.05f, 1f), new Vector3(0.5f, 0f, 0.2f), 10f)
            };
            VesselLoad mergedLoad = VesselDynamics.CalculateResistance(
                state, combinedSamples, h.Dynamics.linearResistance, h.Dynamics.quadraticResistance, Vector3.zero);
            Assert((splitLoad.Force - mergedLoad.Force).magnitude < 1e-4f
                && (splitLoad.Torque - mergedLoad.Torque).magnitude < 1e-4f,
                "ICurrentField + WaveVelocity linear sum mismatch.");

            return $"windOff={noWindDrift.magnitude:F4}, windOn={withWindDrift}, waveSumDiff={(splitLoad.Force - mergedLoad.Force).magnitude:E2}";
        }

        private static float MaxNumericalDivergence(ICurrentField field, int gridHalfCount, float step)
        {
            const float eps = 0.01f;
            float maxDiv = 0f;
            for (int ix = -gridHalfCount; ix <= gridHalfCount; ix++)
            {
                for (int iz = -gridHalfCount; iz <= gridHalfCount; iz++)
                {
                    float x = ix * step + 0.37f;
                    float z = iz * step - 0.21f;
                    Vector3 vx1 = field.SampleCurrent(new Vector3(x + eps, 0f, z), 1.25f);
                    Vector3 vx0 = field.SampleCurrent(new Vector3(x - eps, 0f, z), 1.25f);
                    Vector3 vz1 = field.SampleCurrent(new Vector3(x, 0f, z + eps), 1.25f);
                    Vector3 vz0 = field.SampleCurrent(new Vector3(x, 0f, z - eps), 1.25f);
                    float dudx = (vx1.x - vx0.x) / (2f * eps);
                    float dwdz = (vz1.z - vz0.z) / (2f * eps);
                    maxDiv = Mathf.Max(maxDiv, Mathf.Abs(dudx + dwdz));
                }
            }
            return maxDiv;
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
