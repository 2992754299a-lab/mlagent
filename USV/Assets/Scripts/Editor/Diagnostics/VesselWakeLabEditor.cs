using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    public static class VesselWakeLabEditor
    {
        private const string SceneGuid = "bb666ae12b85fa54ba76757e0fbb6cbc";
        private const string MainGuid = "99c9720ab356a0642a771bea13969a05";

        [MenuItem("USV/船水交互 Water Interaction/4 整艇尾波 Configure Vessel Wake")]
        public static void Setup()
        {
            RequireStoppedAndSaved();
            var scene = EditorSceneManager.OpenScene(AssetDatabase.GUIDToAssetPath(SceneGuid));
            var legacy = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<CrestWakeLab>(true)).Single();
            var fixture = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<VesselWakeLab>(true)).SingleOrDefault();
            if (fixture == null)
            {
                var main = EditorSceneManager.OpenScene(AssetDatabase.GUIDToAssetPath(MainGuid), OpenSceneMode.Additive);
                var original = main.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<HullBuoyancy>(true)).Single();
                float density = original.waterSurface.density;
                var boat = UnityEngine.Object.Instantiate(original.gameObject);
                boat.name = "Wake_Test_USV";
                SceneManager.MoveGameObjectToScene(boat, scene);
                EditorSceneManager.CloseScene(main, true);
                SceneManager.SetActiveScene(scene);
                var hull = boat.GetComponent<HullBuoyancy>();
                var body = boat.GetComponent<Rigidbody>();
                boat.transform.rotation = Quaternion.identity;
                var vertices = hull.hullMesh.sharedMesh.vertices.Select(p => boat.transform.InverseTransformPoint(hull.hullMesh.transform.TransformPoint(p))).ToArray();
                var bounds = new Bounds(vertices[0], Vector3.zero);
                foreach (var p in vertices) bounds.Encapsulate(p);
                boat.transform.position = new Vector3(0, 0.02f - bounds.min.y, 0);
                body.interpolation = RigidbodyInterpolation.None;
                var background = new GameObject("Wake_Still_Water").AddComponent<StillWaterSurface>();
                background.density = density;
                hull.waterSurface = background;
                var dynamics = boat.GetComponent<VesselDynamics>();
                dynamics.inputSource = VesselDynamics.InputSource.Script;
                dynamics.ClearCommand();
                var rig = new GameObject("Vessel_Wake_Rig").AddComponent<VesselWakeRig>();
                rig.transform.SetParent(boat.transform, false);
                rig.body = body; rig.background = background; rig.water = legacy.water;
                rig.points = new VesselWakeRig.Point[3];
                for (int i = 0; i < 3; i++)
                {
                    float z = Mathf.Lerp(bounds.min.z, bounds.max.z, 0.2f + i * 0.3f);
                    var slice = vertices.Where(p => Mathf.Abs(p.z - z) < bounds.size.z * 0.06f).ToArray();
                    if (slice.Length == 0) throw new InvalidOperationException("船壳横截面为空 / Empty hull section");
                    float minX = slice.Min(p => p.x), maxX = slice.Max(p => p.x), bottom = slice.Min(p => p.y);
                    float radius = Mathf.Max(0.025f, (maxX - minX) * 0.5f);
                    var point = new GameObject(new[] { "Stern", "Midship", "Bow" }[i]);
                    point.SetActive(false);
                    point.transform.SetParent(rig.transform, false);
                    point.transform.localPosition = new Vector3((minX + maxX) * 0.5f, bottom + radius, z);
                    var sphere = point.AddComponent<SphereWaterInteraction>();
                    sphere.Radius = radius; sphere.Weight = 1f / 3;
                    sphere.CompensateForWaveMotion = 0; sphere.BoostLargeWaves = false;
                    var input = point.AddComponent<VesselCrestWakeInput>();
                    input.rig = rig; input.pointIndex = i;
                    rig.points[i] = new VesselWakeRig.Point { sphere = sphere, weight = 1 };
                    sphere.enabled = false; // Editor scene never emits; adapter enables at runtime.
                    point.SetActive(true);
                }
                var root = new GameObject("Vessel_Wake_Lab");
                var stepper = root.AddComponent<CrestWakeStepper>();
                stepper.water = legacy.water; stepper.rig = rig; stepper.viewpoint = legacy.water.Viewpoint;
                stepper.captureShader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shaders/Diagnostics/CrestWakeSnapshot.compute");
                fixture = root.AddComponent<VesselWakeLab>();
                fixture.stepper = stepper; fixture.rig = rig; fixture.dynamics = dynamics;
                fixture.view = legacy.water.Viewer; fixture.previewShader = legacy.previewShader;
                fixture.view.transform.position = body.position + new Vector3(4, 3, -5);
                fixture.view.transform.LookAt(body.position);
            }
            UseVesselMode(fixture, legacy);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Selection.activeGameObject = fixture.gameObject;
            Verify();
        }

        private static void UseVesselMode(VesselWakeLab fixture, CrestWakeLab legacy)
        {
            legacy.enabled = false;
            legacy.sphere.gameObject.SetActive(false);
            legacy.bump.gameObject.SetActive(false);
            fixture.gameObject.SetActive(true);
            fixture.rig.body.gameObject.SetActive(true);
            fixture.rig.background.gameObject.SetActive(true);
            fixture.stepper.water.DynamicWavesLod.SimulationFrequency = 50;
            fixture.stepper.water.DynamicWavesLod.ResetSimulation();
        }

        public static void UseLegacyMode(CrestWakeLab legacy)
        {
            var fixture = legacy.gameObject.scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<VesselWakeLab>(true)).SingleOrDefault();
            if (fixture != null)
            {
                fixture.gameObject.SetActive(false);
                fixture.rig.body.gameObject.SetActive(false);
                fixture.rig.background.gameObject.SetActive(false);
            }
            legacy.enabled = true;
            legacy.sphere.gameObject.SetActive(true);
            legacy.water.DynamicWavesLod.SimulationFrequency = 60;
        }

        [MenuItem("USV/船水交互 Water Interaction/验证整艇实验 Verify Vessel Wake")]
        public static void Verify()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Editor-only checks; no Play.");
            var fixture = UnityEngine.Object.FindFirstObjectByType<VesselWakeLab>();
            if (fixture == null) throw new InvalidOperationException("请先配置整艇实验 / Configure vessel lab first");
            int checks = 0;
            void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException("Vessel wake check: " + label); checks++; }
            Check(fixture.rig.points.Length == 3, "three proxies");
            Check(fixture.rig.body.mass == 80 && fixture.dynamics.GetComponent<HullBuoyancy>().waterSurface == fixture.rig.background,
                "existing vessel and isolated still-water physics");
            Check(fixture.dynamics.inputSource == VesselDynamics.InputSource.Script, "no autopilot tuning dependency");
            Check(fixture.stepper.water.DynamicWavesLod.SimulationFrequency == 50 && Mathf.Abs(Time.fixedDeltaTime - 0.02f) < 0.000001f,
                "physics and native solver frequencies agree");
            Check(fixture.stepper.water.DynamicWavesLod.Settings.HorizontalDisplace == 0, "no horizontal displacement inversion needed");
            Check(UnityEngine.Object.FindObjectsByType<FFTOcean_Script>().Length == 0, "FFT/main scene isolated");
            Check(fixture.stepper.captureShader != null && fixture.previewShader != null && !ShaderUtil.ShaderHasError(fixture.previewShader), "GPU assets imported");
            foreach (var point in fixture.rig.points)
            {
                Check(point.sphere.Radius > 0 && point.sphere.GetComponent<Collider>() == null && point.sphere.GetComponent<Rigidbody>() == null,
                    "proxy is not a physical collider/body");
                Check(!point.sphere.enabled && point.sphere.GetComponent<VesselCrestWakeInput>().rig == fixture.rig, "saved sources inactive, external frame adapter bound");
            }
            // Real Rigidbody + native external callback: test angular contribution, normalization and stale gating.
            float time = Time.fixedTime;
            fixture.rig.body.linearVelocity = new Vector3(1, 0, 0);
            fixture.rig.body.angularVelocity = new Vector3(0, 1, 0);
            Check(fixture.rig.Prepare(time), "independent pre-force frame");
            foreach (var point in fixture.rig.points)
            {
                var expected = fixture.rig.body.linearVelocity + Vector3.Cross(fixture.rig.body.angularVelocity, point.sample.Position - fixture.rig.body.worldCenterOfMass);
                Check((point.sample.BodyVelocity - expected).sqrMagnitude < 0.000001f, "rotation changes each point velocity");
            }
            Check(Mathf.Abs(fixture.rig.points.Sum(p => p.sphere.Weight) - fixture.rig.strength) < 0.00001f, "total strength normalized");
            fixture.rig.Invalidate();
            Check(!fixture.rig.TryGetInput(0, out _), "invalid/stale input rejected");
            fixture.rig.body.linearVelocity = fixture.rig.body.angularVelocity = Vector3.zero;
            fixture.dynamics.SetCommand(0.4f, 0.2f);
            fixture.TogglePause();
            Check(fixture.rig.body.isKinematic && fixture.dynamics.enabled && fixture.dynamics.Throttle == 0.4f,
                "fixture pause holds body without clearing actuator command");
            fixture.TogglePause();
            Check(!fixture.rig.body.isKinematic && fixture.dynamics.Throttle == 0.4f && !fixture.stepper.paused,
                "fixture resume preserves command and releases native driver");
            fixture.dynamics.ClearCommand();
            VerifyNativeDriverAndSnapshot(fixture, Check);
            Directory.CreateDirectory("Logs");
            File.WriteAllText("Logs/VesselWakeVerification.txt", $"PASSED {checks} Editor checks; no Play run.\n" +
                "Three hull-fitted proxies; real rigid-body point velocities; fixed-step native driver; combined GPU snapshot and mapping.\n" +
                string.Join("\n", fixture.rig.points.Select(p => $"{p.sphere.name}: local={p.sphere.transform.localPosition:F4}, radius={p.sphere.Radius:F4}m, weight={p.sphere.Weight:F4}")) + "\n");
            Debug.Log($"整艇尾波 Editor 检查通过：{checks} 项；Play 验收由用户执行。", fixture);
        }

        private static void VerifyNativeDriverAndSnapshot(VesselWakeLab fixture, Action<bool, string> check)
        {
            // Filled by the GPU verification routine below; never enters Play or advances PhysX.
            VesselWakeGpuChecks.Run(fixture, check);
            VesselWakeGpuChecks.VerifyLifecycle(fixture, check);
        }

        private static void RequireStoppedAndSaved()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("请先退出 Play。");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("请先保存已修改的场景。");
        }

        // Batch-mode entry point: actual Unity Editor import/configuration/GPU checks; never Play.
        public static void ConfigureAndVerifyBatch()
        {
            try
            {
                Setup();
                var fixture = UnityEngine.Object.FindFirstObjectByType<VesselWakeLab>();
                var legacy = UnityEngine.Object.FindFirstObjectByType<CrestWakeLab>();
                UseLegacyMode(legacy);
                CrestWakeLabEditor.Verify();
                UseVesselMode(fixture, legacy);
                EditorSceneManager.SaveScene(fixture.gameObject.scene);
                AssetDatabase.SaveAssets();
                Selection.activeGameObject = fixture.gameObject;
                EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
    }
}
