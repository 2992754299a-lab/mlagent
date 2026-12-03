using System;
using UnityEngine;
using Unity.Profiling;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>Opt-in fixed-step owner. One native solve and one whole-grid readback per physical step.</summary>
    [DefaultExecutionOrder(-100), DisallowMultipleComponent]
    public sealed class CrestWakeStepper : MonoBehaviour
    {
        public WaterRenderer water;
        public VesselWakeRig rig;
        public Transform viewpoint;
        public ComputeShader captureShader;
        public bool paused;
        public bool wakeEnabled = true;
        [Min(0)] public float startupQuietSeconds;
        public bool EmissionReady => !warmingUp;
        public FFTToCrestDisplay fftDisplay;
        [UnityEngine.Serialization.FormerlySerializedAs("appearance")]
        public VesselWakeFlow visualFlow;
        public bool Faulted => faulted;
        public bool HasStarted => owned;
        private bool previousEnabled = true;
        public bool SnapshotValid { get; private set; }
        public float SnapshotTime { get; private set; }
        public int Steps { get; private set; }
        public int Readbacks { get; private set; }
        public double ReadbackMilliseconds { get; private set; }
        public float MinimumHeight { get; private set; }
        public float MaximumHeight { get; private set; }
        public float MeanHeight { get; private set; }
        public string Status { get; private set; } = "等待 Crest 初始化 / Waiting for Crest";
        public bool Ready => owned && water != null && water.isActiveAndEnabled && water.HasInitializedSurface;
        public float[] CentreProfile { get; private set; }
        private sealed class Clock : ITimeProvider
        { public float Time { get; set; } public float Delta { get; set; } }
        private readonly Clock clock = new();
        private bool owned, faulted, pending;
        private bool warmingUp;
        private float emitAfter;
        private ComputeShader capture;
        private static readonly ProfilerMarker InputMarker = new("USV.Wake.PrepareInputAndFFT");
        private static readonly ProfilerMarker SolveMarker = new("USV.Wake.NativeSolve");
        private static readonly ProfilerMarker CaptureMarker = new("USV.Wake.Capture");
        private static readonly ProfilerMarker ReadMarker = new("USV.Wake.ReadbackWait");
        private static readonly ProfilerMarker SummaryMarker = new("USV.Wake.Summary");
        private ComputeBuffer buffer, summaryBuffer;
        private Vector4[] summaries;
        private Vector4[] pixels, previousPixels;
        private bool frameStored, previousValid;
        private Vector2 previousOrigin;
        private float previousTexel;
        private int resolution;
        private Vector2 origin;
        private float texel, seaLevel;

        private void OnEnable()
        {
            pending = true; faulted = false;
            warmingUp = startupQuietSeconds > 0;
            emitAfter = Time.fixedTime + Mathf.Max(0, startupQuietSeconds);
        }
        private void Acquire()
        {
            if (water == null || rig == null || captureShader == null || !water.DynamicWavesLod.Enabled
                || Mathf.Abs(Time.fixedDeltaTime - 0.02f) > 0.000001f || water.ExternalSimulationUpdate
                || water.DynamicWavesLod.SimulationFrequency != 50)
            { Fail("整艇实验需要 0.02s 物理步及独占水面 / Invalid fixed-step configuration"); return; }
            capture = Instantiate(captureShader);
            water.DynamicWavesLod.ResetSimulation();
            water.TimeProviders.Push(clock);
            water.ExternalSimulationUpdate = true;
            owned = true;
        }

        private void FixedUpdate() => Advance(Time.fixedTime);

        /// <summary>Before vessel loads. Same-time calls are cached; renderer never advances this clock.</summary>
        public bool Advance(float time)
        {
            if (!isActiveAndEnabled) return false;
            if (pending && water != null && !water.HasInitializedSurface) return false;
            if (pending) { pending = false; Acquire(); }
            if (!Ready || faulted || paused) return false;
            try
            {
                if (water.TimeProvider != clock || !water.ExternalSimulationUpdate)
                { Fail("Water clock ownership changed"); return false; }
                if (SnapshotValid && time == SnapshotTime) return true;
                if (warmingUp && time >= emitAfter)
                {
                    water.DynamicWavesLod.ResetSimulation();
                    frameStored = previousValid = SnapshotValid = false;
                    warmingUp = false;
                }
                if (viewpoint != null && rig.body != null)
                    viewpoint.position = new Vector3(rig.body.position.x, 3 + rig.background.transform.position.y, rig.body.position.z);
                if (wakeEnabled != previousEnabled)
                { water.DynamicWavesLod.ResetSimulation(); frameStored = previousValid = SnapshotValid = false; previousEnabled = wakeEnabled; }
                using (InputMarker.Auto())
                    if (!rig.Prepare(time, wakeEnabled && !warmingUp)) { Fail(rig.Status); return false; }
                // Visual effects consume the already prepared proxies; they never feed the solve.
                if (visualFlow != null) visualFlow.Prepare(time, 1f / water.DynamicWavesLod.SimulationFrequency);
                if (fftDisplay != null)
                {
                    fftDisplay.additionalDisplacementBound = wakeEnabled ? 0.5f : 0;
                    if (!fftDisplay.BindPreparedSnapshot(time)) { Fail("FFT display snapshot not bound"); return false; }
                }
                clock.Time = time;
                clock.Delta = 1f / water.DynamicWavesLod.SimulationFrequency;
                SnapshotValid = false;
                using (SolveMarker.Auto())
                    if (!water.RunExternalSimulationStep()) { Fail("Native external step unavailable"); return false; }
                if (water.TimeProvider != clock) { Fail("Clock lost during native rebuild"); return false; }
                if (water.DynamicWavesLod.LastUpdateSubstepCount != 1)
                { Fail($"Unexpected native step count: {water.DynamicWavesLod.LastUpdateSubstepCount}"); return false; }
                Steps++;
                using (CaptureMarker.Auto()) Capture(time);
                clock.Delta = 0;
                Status = warmingUp ? "初始稳定中：暂不新增尾波 / Initial settling; no wake input"
                    : fftDisplay != null ? "FFT + wake: synchronized physical snapshot"
                    : "50Hz wake; isolated still-water physics";
                return true;
            }
            catch (Exception error) { Fail(error.Message); return false; }
        }

        private void Capture(float time)
        {
            if (capture == null) capture = Instantiate(captureShader);
            var texture = Shader.GetGlobalTexture("g_Crest_CascadeAnimatedWaves") as RenderTexture;
            if (texture == null) throw new InvalidOperationException("Crest 合成纹理不存在 / Missing combined texture");
            if (buffer == null || resolution != texture.width)
            {
                buffer?.Release(); summaryBuffer?.Release(); resolution = texture.width;
                buffer = new ComputeBuffer(resolution * resolution, 16);
                int groups = (resolution + 7) / 8;
                summaries = new Vector4[groups * groups];
                summaryBuffer = new ComputeBuffer(summaries.Length, 16);
                pixels = new Vector4[resolution * resolution];
                previousPixels = new Vector4[pixels.Length];
                frameStored = previousValid = false;
                CentreProfile = new float[resolution];
            }
            Vector4[] mapping = Shader.GetGlobalVectorArray("g_Crest_SamplingParametersCascadeAnimatedWaves");
            if (mapping.Length == 0 || mapping[0].z <= 0) throw new InvalidOperationException("Missing sampling coordinates");
            previousValid = frameStored;
            if (previousValid)
            {
                (pixels, previousPixels) = (previousPixels, pixels);
                previousOrigin = origin; previousTexel = texel;
            }
            texel = mapping[0].z;
            origin = new Vector2(mapping[0].x, mapping[0].y) - Vector2.one * ((resolution - 1) * texel * 0.5f);
            seaLevel = water.SeaLevel;
            capture.SetInt("_WakeResolution", resolution);
            var fft = rig != null ? rig.background as FFTOcean_Script : null;
            capture.SetTexture(0, "_DisplacementTexture", texture);
            bool hasFFT = fft != null && fft.TryBindDisplacementSnapshot(capture, 0);
            if (fft != null && !hasFFT) throw new InvalidOperationException("FFT capture snapshot unavailable");
            capture.SetInt("_WakeHasFFT", hasFFT ? 1 : 0);
            capture.SetBuffer(0, "_WakeSnapshot", buffer);
            capture.SetBuffer(0, "_WakeSummary", summaryBuffer);
            capture.Dispatch(0, (resolution + 7) / 8, (resolution + 7) / 8, 1);
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            using (ReadMarker.Auto())
            {
                buffer.GetData(pixels);
                summaryBuffer.GetData(summaries);
            }
            ReadbackMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Readbacks++;
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            double sum = 0;
            // GPU checks every grid value and reduces 8x8 groups. CPU scans 1/64 as many records.
            using (SummaryMarker.Auto())
                foreach (Vector4 p in summaries)
                {
                    if (p.w != 0) throw new InvalidOperationException("Non-finite combined surface");
                    if (p.x < min) min = p.x;
                    if (p.y > max) max = p.y;
                    sum += p.z;
                }
            for (int x = 0; x < resolution; x++) CentreProfile[x] = pixels[(resolution / 2) * resolution + x].x;
            MinimumHeight = min; MaximumHeight = max; MeanHeight = (float)(sum / pixels.Length);
            SnapshotTime = time; SnapshotValid = frameStored = true;
        }

        public bool TrySample(Vector3 world, float time, out float height, out Vector3 normal)
        {
            height = 0; normal = Vector3.up;
            if (!SnapshotValid || time != SnapshotTime || !Finite(world.x) || !Finite(world.z)) return false;
            if (!SampleGrid(pixels, origin, texel, world, out var value)) return false;
            height = seaLevel + value.x;
            normal = new Vector3(-value.y, 1, -value.z).normalized;
            return true;
        }

        public bool TrySamplePreviousWake(Vector3 world, out float dynamicHeight, out float verticalVelocity)
        {
            dynamicHeight = verticalVelocity = 0;
            if (!wakeEnabled || !SnapshotValid || !SampleGrid(pixels, origin, texel, world, out var now)) return false;
            dynamicHeight = now.w;
            if (previousValid && SampleGrid(previousPixels, previousOrigin, previousTexel, world, out var old))
                verticalVelocity = (now.w - old.w) * 50f;
            return Finite(dynamicHeight) && Finite(verticalVelocity);
        }

        public bool TrySampleCombined(Vector3 world, float time, out float height, out Vector3 normal, out float verticalVelocity)
        {
            verticalVelocity = 0;
            height = 0; normal = Vector3.up;
            if (!SnapshotValid || time != SnapshotTime || !Finite(world.x) || !Finite(world.z)
                || !SampleGrid(pixels, origin, texel, world, out var now)) return false;
            height = seaLevel + now.x;
            normal = new Vector3(-now.y, 1, -now.z).normalized;
            if (wakeEnabled && previousValid && SampleGrid(previousPixels, previousOrigin, previousTexel, world, out var old))
                verticalVelocity = (now.w - old.w) * 50f;
            return Finite(height) && Finite(verticalVelocity);
        }

        private bool SampleGrid(Vector4[] grid, Vector2 start, float spacing, Vector3 world, out Vector4 value)
        {
            value = default;
            if (grid == null || spacing <= 0 || !Finite(world.x) || !Finite(world.z)) return false;
            Vector2 p = (new Vector2(world.x, world.z) - start) / spacing;
            if (p.x < 1 || p.y < 1 || p.x >= resolution - 2 || p.y >= resolution - 2) return false;
            int x = Mathf.FloorToInt(p.x), z = Mathf.FloorToInt(p.y);
            value = Vector4.Lerp(Vector4.Lerp(grid[z * resolution + x], grid[z * resolution + x + 1], p.x - x),
                Vector4.Lerp(grid[(z + 1) * resolution + x], grid[(z + 1) * resolution + x + 1], p.x - x), p.y - z);
            return true;
        }

        public void ResetWaves()
        {
            if (!Ready) return;
            water.DynamicWavesLod.ResetSimulation();
            SnapshotValid = frameStored = previousValid = false; Steps = Readbacks = 0; clock.Delta = 0;
            if (water.TimeProvider == clock) faulted = false;
            rig.Invalidate();
            if (visualFlow != null) visualFlow.ResetHistory();
        }
        private void Fail(string reason)
        {
            SnapshotValid = false; faulted = true; rig?.Invalidate();
            Status = "尾波已停止 / Wake stopped: " + reason;
            Debug.LogError(Status, this);
        }
        private void OnDisable()
        {
            SnapshotValid = frameStored = previousValid = false; rig?.Invalidate();
            if (owned && water != null) { water.ExternalSimulationUpdate = false; water.TimeProviders.Pop(clock); }
            owned = false; buffer?.Release(); buffer = null; summaryBuffer?.Release(); summaryBuffer = null;
            if (capture != null)
            {
                if (Application.isPlaying) Destroy(capture); else DestroyImmediate(capture);
            }
        }
        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
    }
}
