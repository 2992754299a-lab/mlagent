using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    internal static class VesselWakeIntegrationChecks
    {
        private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        private static void Invoke(object o, string method, params object[] args) => o.GetType().GetMethod(method, Hidden).Invoke(o, args);
        private static void StartNative(UnityEngine.Object o) => typeof(WaveHarmonic.Crest.Internal.CustomBehaviour)
            .GetMethod("Start", Hidden | BindingFlags.DeclaredOnly).Invoke(o, null);
        private static void Subscribe(Component o, bool listen) => typeof(WaveHarmonic.Crest.Internal.ManagedBehaviour<WaterRenderer>)
            .GetMethod("UpdateSubscription", Hidden).Invoke(o, new object[] { listen });

        internal static void Run()
        {
            if (Application.isPlaying || AssetDatabase.IsAssetImportWorkerProcess())
                throw new InvalidOperationException("Main Editor process only; no Play or import worker.");
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var bridge = VesselWakeIntegrationEditor.FindInScene<FFTToCrestDisplay>(scene);
            var surface = VesselWakeIntegrationEditor.FindInScene<CrestWakeSurface>(scene);
            var stepper = surface.stepper; var rig = stepper.rig; var water = stepper.water; var fft = surface.background;
            var body = rig.body; var hull = body.GetComponent<HullBuoyancy>();
            var camera = water.Viewer;
            var report = new StringBuilder(); int checks = 0;
            void Check(bool ok, string label)
            { if (!ok) { File.WriteAllText("Logs/WakeIntegrationVerification.txt", "FAILED\n" + report + label); throw new InvalidOperationException("Integrated wake: " + label); } checks++; report.AppendLine("PASS " + label); }
            Check(hull.waterSurface == surface && rig.background == fft && stepper.fftDisplay == bridge, "one composite physics surface; raw FFT source avoids recursion");
            Check(bridge.enableDynamicWaves && water.DynamicWavesLod.SimulationFrequency == 50 && water.DynamicWavesLod.Settings.HorizontalDisplace == 0, "native dynamics enabled, no horizontal displacement");
            Check(water.DynamicWavesLod.Resolution == 256 && water.GeometryDownSampleFactor == 1, "accepted solver grid retained, denser display mesh");
            Check(body.mass == 80 && body.GetComponent<VesselDynamics>().addedMass.enabled, "existing mass/added inertia retained");
            Check(rig.points.Length == 3 && rig.points.All(p => p.sphere.GetComponent<VesselCrestWakeInput>().rig == rig), "same three-point rig reused");
            var savedPosition = body.position; var savedRotation = body.rotation;
            var savedVelocity = body.linearVelocity; var savedAngular = body.angularVelocity;
            var savedCameraPosition = camera.transform.position; var savedCameraRotation = camera.transform.rotation;
            var savedRect = camera.rect; int savedMask = camera.cullingMask;
            float strength = fft.waveStrength;
            var material = water.Surface.Material;
            bool reflections = water.Reflections.Enabled;
            float geometryMode = material.GetFloat("_GeometryOnly");
            float time = Time.fixedTime;
            try
            {
                VerifyReflectionLifecycle(water, Check);
                water.Reflections.Enabled = false; // Native field/render test does not need recursive reflection cameras.
                VesselWakeIntegrationEditor.ReinitializeWater(water);
                Check(water.HasInitializedSurface && WaterRenderer.Instance == water, "one initialized native surface");
                Check(fft.Initialize() && fft.PrepareSurfaceData(time), "original FFT initialized at one physical time");
                Check(bridge.BindPreparedSnapshot(time), "FFT binding precedes native wave composition");
                var input = (AnimatedWavesLodInput)typeof(FFTToCrestDisplay).GetField("input", Hidden).GetValue(bridge);
                StartNative(input); Subscribe(input, true);
                foreach (var point in rig.points)
                {
                    Invoke(point.sphere.GetComponent<VesselCrestWakeInput>(), "OnEnable");
                    StartNative(point.sphere); Subscribe(point.sphere, true);
                }
                Invoke(stepper, "OnEnable");
                rig.emitting = false;
                Check(stepper.Advance(time), "current-step combined snapshot prepared");
                rig.emitting = true;
                Check(!stepper.EmissionReady && !rig.TryGetInput(0, out _), "initial placement drop cannot emit a wake during settling");
                rig.emitting = false;
                Check(surface.PrepareSurfaceData(time) && surface.UsingWake, "hull and display share the completed frame");
                Check(surface.TrySample(body.position, time, out var sample) && fft.TrySample(body.position, time, out var baseline)
                    && Mathf.Abs(sample.Height - baseline.Height) < 0.001f, "zero-wake final GPU height agrees with FFT within 1mm");
                for (int i = 0; i < 8; i++)
                {
                    var p = body.position + new Vector3(i * 0.17f, -0.2f, -i * 0.09f);
                    Check(fft.TrySample(p, time, out var complete) && fft.TrySampleVelocity(p, time, out var velocity)
                        && (complete.Velocity - velocity).sqrMagnitude < 1e-12f,
                        "velocity-only FFT query agrees with full query in the nonzero background sea");
                }
                int reads = stepper.Readbacks, fftReads = fft.SurfaceDataReadbackCount;
                for (int i = 0; i < 100; i++) surface.TrySample(body.position + new Vector3(i * 0.001f, 0, 0), time, out _);
                Check(reads == stepper.Readbacks && fftReads == fft.SurfaceDataReadbackCount, "point queries cause no additional GPU readbacks");

                // Frozen background and prescribed body trajectory: exercise native GPU interactions in Edit Mode.
                // This is not a Play/PhysX acceptance run.
                fft.waveStrength = 0; fft.EvaluateAtTime(time); stepper.ResetWaves();
                body.rotation = Quaternion.identity; body.position = new Vector3(0, -0.13f, 0);
                body.linearVelocity = new Vector3(0, 0, 2); body.angularVelocity = Vector3.zero;
                rig.emitting = true;
                var clock = typeof(CrestWakeStepper).GetField("clock", Hidden).GetValue(stepper);
                var delta = clock.GetType().GetProperty("Delta");
                for (int i = 0; i < 60; i++)
                {
                    body.position = new Vector3(0, -0.13f, i * 0.04f);
                    body.transform.SetPositionAndRotation(body.position, Quaternion.identity);
                    Physics.SyncTransforms(); // Editor prescribed pose, not a PhysX simulation step.
                    water.Viewpoint.position = new Vector3(0, 3, body.position.z);
                    Check(rig.Prepare(time), "prepared moving-body input");
                    bridge.BindPreparedSnapshot(time);
                    delta.SetValue(clock, 0.02f);
                    Check(water.RunExternalSimulationStep(), "native dynamic wave step");
                    Invoke(stepper, "Capture", time);
                }
                delta.SetValue(clock, 0f);
                float peak = Mathf.Max(Mathf.Abs(stepper.MinimumHeight), Mathf.Abs(stepper.MaximumHeight));
                report.AppendLine($"Editor prescribed-motion peak={peak:F6}m, gain={rig.strength:F2}");
                foreach (var p in rig.points) report.AppendLine($"{p.sphere.name}: valid={p.sphere.HasValidInput}, weight={p.sphere.CurrentInputWeight:F3}, velocity={p.sphere.SampledRelativeVelocity}");
                Check(peak > 0.003f && peak < 0.15f, $"ship-induced wave amplitude is visible-scale and bounded: {peak:F6}m");
                Check(surface.PrepareSurfaceData(time), "composite provider consumes generated wake");
                var grid = (Vector4[])typeof(CrestWakeStepper).GetField("pixels", Hidden).GetValue(stepper);
                int resolution = (int)typeof(CrestWakeStepper).GetField("resolution", Hidden).GetValue(stepper);
                var origin = (Vector2)typeof(CrestWakeStepper).GetField("origin", Hidden).GetValue(stepper);
                float spacing = (float)typeof(CrestWakeStepper).GetField("texel", Hidden).GetValue(stepper);
                int target = Enumerable.Range(resolution * 3, grid.Length - resolution * 6)
                    .Where(i => i % resolution >= 3 && i % resolution < resolution - 3).OrderByDescending(i => Mathf.Abs(grid[i].w)).First();
                Vector3 probe = new Vector3(origin.x + target % resolution * spacing, 0, origin.y + target / resolution * spacing);
                Check(surface.TrySample(probe, time, out var combined) && Mathf.Abs(combined.Height - water.SeaLevel - grid[target].x) < 0.00001f,
                    "physics reads the exact final height, no duplicate addition");
                Check(stepper.TrySampleCombined(probe, time, out _, out _, out float vertical)
                    && Mathf.Abs(combined.Velocity.y - vertical) < 0.00001f && Mathf.Abs(combined.Velocity.x) < 0.00001f,
                    "dynamic vertical velocity approximation, horizontal background velocity retained");
                var state = new VesselState(body);
                var wakeLoad = hull.CalculateBuoyancy(state, time);
                hull.waterSurface = fft;
                var baseLoad = hull.CalculateBuoyancy(state, time);
                hull.waterSurface = surface;
                float loadChange = (wakeLoad.Force - baseLoad.Force).magnitude + (wakeLoad.Torque - baseLoad.Torque).magnitude;
                Check(loadChange > 0.0001f && !float.IsNaN(loadChange), "generated wake changes actual hull buoyancy load");
                report.AppendLine($"Buoyancy force/torque difference metric={loadChange:F6}");
                VesselWakeOptimizationChecks.Run(surface, hull, time, Check);

                material.SetFloat("_GeometryOnly", 1);
                camera.rect = new Rect(0, 0, 1, 1);
                camera.transform.position = body.position + new Vector3(2.8f, 1.6f, -3.8f);
                camera.transform.LookAt(body.position);
                camera.cullingMask = 1 << water.Surface.Layer;
                Color[] waves = Render(camera, "Logs/WakeStage2_Water_WithWake.png");
                camera.cullingMask = savedMask;
                Render(camera, "Logs/WakeStage2_Scene_WithWake.png");
                material.SetFloat("_GeometryOnly", 0);
                water.Reflections.Enabled = reflections;
                Render(camera, "Logs/WakeStage2_FullAppearance_WithWake.png");
                Check(ReflectionObjects(water).Length == (reflections ? 1 : 0), "real camera rendering does not multiply reflection cameras");
                material.SetFloat("_GeometryOnly", 1);
                water.Reflections.Enabled = false;
                rig.emitting = false;
                water.DynamicWavesLod.ResetSimulation();
                delta.SetValue(clock, 0.02f); water.RunExternalSimulationStep(); delta.SetValue(clock, 0f);
                Invoke(stepper, "Capture", time);
                camera.cullingMask = 1 << water.Surface.Layer;
                Color[] flat = Render(camera, "Logs/WakeStage2_Water_WithoutWake.png");
                int changed = 0; float maximum = 0;
                for (int i = 0; i < waves.Length; i++)
                {
                    float diff = Mathf.Max(Mathf.Abs(waves[i].r - flat[i].r), Mathf.Abs(waves[i].g - flat[i].g), Mathf.Abs(waves[i].b - flat[i].b));
                    maximum = Mathf.Max(maximum, diff); if (diff > 0.01f) changed++;
                }
                report.AppendLine($"3D water render difference: pixels>0.01={changed}, max={maximum:F4}");
                Check(changed > 100 && maximum > 0.02f, "actual 3D water render changes with wake; not just heatmap");

                fft.waveStrength = strength; fft.EvaluateAtTime(time);
                stepper.wakeEnabled = false; stepper.ResetWaves();
                Check(surface.PrepareSurfaceData(time) && !surface.UsingWake, "master off returns original FFT physics");
                Check(surface.TrySample(body.position, time, out var off) && fft.TrySample(body.position, time, out var raw)
                    && off.Height == raw.Height && off.Velocity == raw.Velocity, "master-off height and velocity exactly match background");
                Check(!surface.TrySample(body.position, time + 0.02f, out _), "stale physical query rejected");
            }
            finally
            {
                body.position = savedPosition; body.rotation = savedRotation;
                body.transform.SetPositionAndRotation(savedPosition, savedRotation);
                Physics.SyncTransforms();
                body.linearVelocity = savedVelocity; body.angularVelocity = savedAngular;
                camera.transform.SetPositionAndRotation(savedCameraPosition, savedCameraRotation);
                camera.rect = savedRect; camera.cullingMask = savedMask;
                material.SetFloat("_GeometryOnly", geometryMode);
                fft.waveStrength = strength; rig.emitting = true; stepper.wakeEnabled = true;
                foreach (var point in rig.points)
                {
                    Invoke(point.sphere.GetComponent<VesselCrestWakeInput>(), "OnDisable");
                    Invoke(point.sphere, "OnDisable");
                    Subscribe(point.sphere, false);
                }
                var boundInput = typeof(FFTToCrestDisplay).GetField("input", Hidden).GetValue(bridge);
                if (boundInput != null) Invoke(boundInput, "OnDisable");
                Invoke(stepper, "OnDisable");
                Invoke(bridge, "OnDisable");
                water.Reflections.Enabled = reflections;
                VesselWakeIntegrationEditor.ReinitializeWater(water);
                VesselWakeIntegrationEditor.RemoveOrphanReflectionObjects(scene);
                Invoke(fft, "OnDisable");
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
            File.WriteAllText("Logs/WakeIntegrationVerification.txt", $"PASSED {checks} Editor/GPU checks. NO Play run.\n" + report);
            Debug.Log($"组合海面与三维尾波检查通过：{checks}项；未进入Play。\n" + report);
        }

        private static GameObject[] ReflectionObjects(WaterRenderer water) => Resources.FindObjectsOfTypeAll<GameObject>()
            .Where(g => g.scene == water.gameObject.scene && g.name == "_Crest_WaterReflectionCamera").ToArray();

        private static void VerifyReflectionLifecycle(WaterRenderer water, Action<bool, string> check)
        {
            bool enabled = water.Reflections.Enabled;
            water.Reflections.Enabled = true;
            VesselWakeIntegrationEditor.RemoveOrphanReflectionObjects(water.gameObject.scene);
            for (int i = 0; i < 3; i++)
            {
                VesselWakeIntegrationEditor.ReinitializeWater(water);
                check(ReflectionObjects(water).Length == 1 && ReflectionObjects(water)[0].transform.parent != null,
                    "rebuild replaces one owned reflection camera without orphan roots");
            }
            var reflections = water.Reflections;
            var original = ReflectionObjects(water)[0];
            for (int i = 0; i < 20; i++) Invoke(reflections, "CreateWaterObjects", water.Viewer);
            check(ReflectionObjects(water).Length == 1 && ReflectionObjects(water)[0] == original,
                "repeated reflection initialization reuses its camera");
            // Reproduce the failed-allocation boundary: no owner container and no live camera.
            // The allocation must be rejected before creating any root GameObject.
            Invoke(reflections, "OnDestroy");
            var property = typeof(WaterRenderer).GetProperty("Container", Hidden);
            var container = property.GetValue(water);
            try
            {
                property.SetValue(water, null);
                for (int i = 0; i < 20; i++) Invoke(reflections, "CreateWaterObjects", water.Viewer);
                check(ReflectionObjects(water).Length == 0, "missing owner container allocates no orphan cameras");
            }
            finally { property.SetValue(water, container); }
            Invoke(reflections, "CreateWaterObjects", water.Viewer);
            check(ReflectionObjects(water).Length == 1, "reflection camera recovers once its owner is ready");
            water.Reflections.Enabled = enabled;
        }

        private static Color[] Render(Camera camera, string path)
        {
            // Match runtime LateUpdate: transforms, bounds and per-chunk material blocks
            // must be published after the explicit solver steps and before culling/rendering.
            Invoke(WaterRenderer.Instance, "UpdateExternalPresentation");
            var owner = WaterRenderer.Instance;
            var root = (Transform)typeof(SurfaceRenderer).GetProperty("Root", Hidden).GetValue(owner.Surface);
            var meshes = root.GetComponentsInChildren<MeshRenderer>(true);
            // A synchronous Editor render request does not run the ordinary
            // OnWillRenderObject loop. Publish the same native chunk bindings explicitly.
            foreach (var mesh in meshes)
            {
                var chunk = mesh.GetComponents<Component>().First(c => c.GetType().Name == "WaterChunkRenderer");
                Invoke(chunk, "Bind");
            }
            File.AppendAllText("Logs/WakeRenderState.txt", $"\n{path}: rootActive={root.gameObject.activeInHierarchy}, layer={owner.Surface.Layer}, meshes={meshes.Length}, enabled={meshes.Count(r => r.enabled)}, forcedOff={meshes.Count(r => r.forceRenderingOff)}, cameraMask={camera.cullingMask}, pipeline={GraphicsSettings.currentRenderPipeline}, materialQueue={owner.Surface.Material.renderQueue}, forward={owner.Surface.Material.GetShaderPassEnabled("UniversalForward")}, camera={camera.transform.position}\n");
            if (meshes.Length > 0) File.AppendAllText("Logs/WakeRenderState.txt", $"first={meshes[0].bounds}, layer={meshes[0].gameObject.layer}, material={meshes[0].sharedMaterial}\n");
            var target = new RenderTexture(960, 640, 24, RenderTextureFormat.ARGB32);
            target.Create();
            var previous = RenderTexture.active;
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            try
            {
                RenderPipeline.SubmitRenderRequest(camera, new UniversalRenderPipeline.SingleCameraRequest { destination = target });
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply();
                File.WriteAllBytes(path, image.EncodeToPNG());
                return image.GetPixels();
            }
            finally { RenderTexture.active = previous; target.Release(); UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(image); }
        }
    }
}
