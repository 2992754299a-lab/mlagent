using System;
using System.Linq;
using System.Reflection;
using UnityEngine;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    internal static class VesselWakeGpuChecks
    {
        private sealed class Clock : ITimeProvider
        { public float Time { get; set; } public float Delta { get; set; } = 0.02f; }
        private static readonly BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

        internal static void Run(VesselWakeLab fixture, Action<bool, string> check)
        {
            var water = fixture.stepper.water;
            if (!water.HasInitializedSurface) StartNative(water);
            var clock = new Clock();
            var spheres = fixture.rig.points.Select(p => p.sphere).ToArray();
            var saved = spheres.Select(s => s.SampleExternalInput).ToArray();
            bool oldManual = water.ExternalSimulationUpdate;
            var update = typeof(SphereWaterInteraction).GetMethod("OnUpdate", Hidden);
            var late = typeof(WaterRenderer).GetMethod("LateUpdate", Hidden);
            water.ExternalSimulationUpdate = true;
            water.TimeProviders.Push(clock);
            try
            {
                check(water.HasInitializedSurface, "native surface initialized in Editor");
                foreach (var sphere in spheres) sphere.enabled = false;
                water.DynamicWavesLod.ResetSimulation();
                check(water.RunExternalSimulationStep(), "external native update available");
                check(water.TimeProvider == clock && water.DynamicWavesLod.LastUpdateSubstepCount == 1, "50Hz native update uses owned clock");
                Capture(fixture.stepper, 0);
                check(Mathf.Max(Mathf.Abs(fixture.stepper.MinimumHeight), Mathf.Abs(fixture.stepper.MaximumHeight)) < 0.00001f,
                    "zero source keeps combined surface flat");
                for (int i = 0; i < spheres.Length; i++)
                {
                    Vector3 p = spheres[i].transform.position; p.y = -0.05f;
                    spheres[i].SampleExternalInput = (Vector3 _, out SphereWaterInteraction.ExternalInputSample sample) =>
                    { sample = new() { Position = p, BodyVelocity = new Vector3(1, 0, 0) }; return true; };
                    spheres[i].enabled = true;
                    if (typeof(SphereWaterInteraction).GetField("_Input", Hidden).GetValue(spheres[i]) == null) StartNative(spheres[i]);
                }
                void Step()
                {
                    clock.Time += clock.Delta;
                    foreach (var s in spheres) update.Invoke(s, new object[] { water });
                    if (!water.RunExternalSimulationStep()) throw new InvalidOperationException("Native step failed");
                    check(water.DynamicWavesLod.LastUpdateSubstepCount == 1, "one actual native substep per physics call");
                }
                for (int i = 0; i < 12; i++) Step();
                Capture(fixture.stepper, 0);
                float peak = Mathf.Max(Mathf.Abs(fixture.stepper.MinimumHeight), Mathf.Abs(fixture.stepper.MaximumHeight));
                check(peak > 0.000001f && peak < 0.5f, "three official sphere kernels generate finite native waves");
                float beforeMin = fixture.stepper.MinimumHeight, beforeMax = fixture.stepper.MaximumHeight;
                late.Invoke(water, null); late.Invoke(water, null);
                Capture(fixture.stepper, 0);
                check(fixture.stepper.MinimumHeight == beforeMin && fixture.stepper.MaximumHeight == beforeMax,
                    "render LateUpdate cannot advance the externally owned field");
                foreach (var s in spheres) s.enabled = false;
                for (int i = 0; i < 12; i++) { clock.Time += clock.Delta; water.RunExternalSimulationStep(); }
                Capture(fixture.stepper, 0);
                check(Mathf.Max(Mathf.Abs(fixture.stepper.MinimumHeight), Mathf.Abs(fixture.stepper.MaximumHeight)) > 0.000001f,
                    "existing waves continue after source removal");
                water.DynamicWavesLod.ResetSimulation();
                water.RunExternalSimulationStep();
                Capture(fixture.stepper, 0);
                check(Mathf.Abs(fixture.stepper.MinimumHeight) + Mathf.Abs(fixture.stepper.MaximumHeight) < 0.00001f,
                    "reset removes native wave history");
                VerifyCoordinates(fixture, check);
            }
            finally
            {
                for (int i = 0; i < spheres.Length; i++)
                {
                    spheres[i].enabled = false; spheres[i].SampleExternalInput = saved[i];
                    typeof(SphereWaterInteraction).GetMethod("OnDisable", Hidden).Invoke(spheres[i], null);
                }
                water.TimeProviders.Pop(clock);
                water.ExternalSimulationUpdate = oldManual;
                water.DynamicWavesLod.ResetSimulation();
                typeof(CrestWakeStepper).GetMethod("OnDisable", Hidden).Invoke(fixture.stepper, null);
            }
        }

        private static void Capture(CrestWakeStepper stepper, float time) =>
            typeof(CrestWakeStepper).GetMethod("Capture", Hidden).Invoke(stepper, new object[] { time });

        internal static void VerifyLifecycle(VesselWakeLab fixture, Action<bool, string> check)
        {
            var stepper = fixture.stepper;
            var adapters = fixture.rig.points.Select(p => p.sphere.GetComponent<VesselCrestWakeInput>()).ToArray();
            void Invoke(object component, string method) => component.GetType().GetMethod(method, Hidden).Invoke(component, null);
            var subscribe = typeof(WaveHarmonic.Crest.Internal.ManagedBehaviour<WaterRenderer>).GetMethod("UpdateSubscription", Hidden);
            try
            {
                foreach (var input in adapters)
                {
                    Invoke(input, "OnEnable");
                    StartNative(input.GetComponent<SphereWaterInteraction>());
                    // Native MonoBehaviour lifecycle is not dispatched by batch Edit Mode.
                    // Emulate the subscription that its real OnEnable performs in Play.
                    subscribe.Invoke(input.GetComponent<SphereWaterInteraction>(), new object[] { true });
                }
                Invoke(stepper, "OnEnable");
                Invoke(stepper, "FixedUpdate");
                check(stepper.Ready && stepper.SnapshotValid && stepper.SnapshotTime == Time.fixedTime,
                    "runtime driver acquires clock after native initialization and publishes current frame");
                check(adapters.All(a => a.DataValid), "all adapters consume the independent prepared frame");
                int steps = stepper.Steps, reads = stepper.Readbacks;
                Invoke(stepper, "FixedUpdate");
                check(stepper.Steps == steps && stepper.Readbacks == reads, "duplicate physical time does not solve/read twice");
                stepper.paused = true;
                Invoke(stepper, "FixedUpdate");
                check(stepper.Steps == steps && stepper.Readbacks == reads, "paused driver submits no update/readback");
                stepper.paused = false;
                Invoke(stepper, "OnDisable");
                check(!stepper.water.ExternalSimulationUpdate && !stepper.SnapshotValid, "disable releases clock and invalidates snapshot");
                Invoke(stepper, "OnEnable");
                Invoke(stepper, "FixedUpdate");
                check(stepper.Ready && stepper.SnapshotValid, "driver can be re-enabled without stale ownership");
            }
            finally
            {
                Invoke(stepper, "OnDisable");
                foreach (var input in adapters)
                {
                    Invoke(input, "OnDisable");
                    typeof(SphereWaterInteraction).GetMethod("OnDisable", Hidden).Invoke(input.GetComponent<SphereWaterInteraction>(), null);
                    subscribe.Invoke(input.GetComponent<SphereWaterInteraction>(), new object[] { false });
                }
            }
        }

        private static void StartNative(UnityEngine.Object component) =>
            typeof(WaveHarmonic.Crest.Internal.CustomBehaviour).GetMethod("Start", Hidden | BindingFlags.DeclaredOnly).Invoke(component, null);

        private static void VerifyCoordinates(VesselWakeLab fixture, Action<bool, string> check)
        {
            const int size = 64, slices = 4;
            const float dx = 0.25f;
            const string textureKey = "g_Crest_CascadeAnimatedWaves", mapKey = "g_Crest_SamplingParametersCascadeAnimatedWaves",
                dimensionsKey = "g_Crest_SamplingParametersAnimatedWaves";
            var oldTexture = Shader.GetGlobalTexture(textureKey);
            var oldMapping = Shader.GetGlobalVectorArray(mapKey);
            var oldDimensions = Shader.GetGlobalVector(dimensionsKey);
            var field = new Texture2DArray(size, size, slices, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            try
            {
                var pixels = new Color[size * size];
                for (int z = 0; z < size; z++) for (int x = 0; x < size; x++)
                {
                    float wx = 100 + (x + 0.5f - size * 0.5f) * dx;
                    float wz = -40 + (z + 0.5f - size * 0.5f) * dx;
                    pixels[z * size + x] = new Color(0, 0.02f * (wx - 100) - 0.03f * (wz + 40), 0, 0);
                }
                for (int i = 0; i < slices; i++) field.SetPixels(pixels, i);
                field.Apply();
                // Capture accepts RenderTexture only in production. Copy the test array through the GPU.
                var rt = new RenderTexture(size, size, 0)
                { dimension = UnityEngine.Rendering.TextureDimension.Tex2DArray, volumeDepth = slices,
                    graphicsFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R32G32B32A32_SFloat };
                rt.Create();
                try
                {
                    Graphics.CopyTexture(field, rt);
                    var mapping = new Vector4[15];
                    for (int i = 0; i < slices; i++) mapping[i] = new Vector4(100, -40, dx, 0);
                    Shader.SetGlobalTexture(textureKey, rt);
                    Shader.SetGlobalVectorArray(mapKey, mapping);
                    Shader.SetGlobalVector(dimensionsKey, new Vector4(slices, size, 1f / size, 0));
                    Capture(fixture.stepper, 7);
                    var p = new Vector3(101.2f, 0, -42.3f);
                    check(fixture.stepper.TrySample(p, 7, out float height, out var normal)
                        && Mathf.Abs(height - fixture.stepper.water.SeaLevel - (0.02f * 1.2f + 0.03f * 2.3f)) < 0.0001f,
                        "translated grid and half-texel bilinear height mapping");
                    check(Vector3.Angle(normal, new Vector3(-0.02f, 1, 0.03f).normalized) < 0.05f, "GPU slopes become correct CPU normal");
                    check(!fixture.stepper.TrySample(p, 8, out _, out _), "wrong snapshot time rejected");
                    check(!fixture.stepper.TrySample(Vector3.zero, 7, out _, out _), "out-of-domain query rejected");
                    foreach (float invalid in new[] { float.NaN, float.PositiveInfinity })
                    {
                        pixels[size / 2 * size + size / 2] = new Color(0, invalid, 0, 0);
                        field.SetPixels(pixels, 0); field.Apply(); Graphics.CopyTexture(field, rt);
                        bool rejected = false;
                        try { Capture(fixture.stepper, 7); }
                        catch (TargetInvocationException error)
                        { rejected = error.InnerException is InvalidOperationException; }
                        check(rejected, "GPU reduction rejects non-finite wave data instead of skipping validation");
                    }
                }
                finally { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
            }
            finally
            {
                Shader.SetGlobalTexture(textureKey, oldTexture);
                Shader.SetGlobalVectorArray(mapKey, oldMapping);
                Shader.SetGlobalVector(dimensionsKey, oldDimensions);
                UnityEngine.Object.DestroyImmediate(field);
            }
        }
    }
}
