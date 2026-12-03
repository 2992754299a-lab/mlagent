using UnityEngine;
using UnityEngine.Rendering;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>Isolated official-input comparison. Diagnostic clock never drives a vessel Rigidbody.</summary>
    [DefaultExecutionOrder(250), DisallowMultipleComponent]
    public sealed class CrestWakeLab : MonoBehaviour
    {
        public enum InputMode { OfficialBump, OfficialSphere }
        public const float StepDuration = 1f / 60f;
        public const float PulseDuration = 0.1f;
        public WaterRenderer water;
        public DynamicWavesLodInput bump;
        public SphereWaterInteraction sphere;
        public Shader previewShader;
        public InputMode mode = InputMode.OfficialSphere;
        [Range(0.005f, 0.5f)] public float heightColorRange = 0.05f;
        [Tooltip("只用于核对外部采样入口；静水位0、水速0，运动由实验轨迹提供。")]
        public bool externalStillWater;

        public bool Running { get; private set; }
        public bool Emitting { get; private set; } = true;
        public bool Lifted { get; private set; }
        public int ActualSteps { get; private set; }
        public int InputSteps { get; private set; }
        public float SimulationTime => clock.Time;
        public bool Ready => initialized && water != null && water.isActiveAndEnabled
            && WaterRenderer.Instance == water && water.HasInitializedSurface
            && water.DynamicWavesLod.Enabled && water.TimeProvider == clock;
        public Texture PreviewTexture => Ready ? preview : null;
        public bool StatisticsValid { get; private set; }
        public float SampledTime { get; private set; }
        public float MinimumHeight { get; private set; }
        public float MaximumHeight { get; private set; }
        public float MeanHeight { get; private set; }
        public float[] CentreProfile { get; private set; }
        public string Status { get; private set; } = "进入 Play；主场景 FFT 和船体未接入。";

        private sealed class Clock : ITimeProvider
        { public float Time { get; set; } public float Delta { get; set; } }
        private readonly Clock clock = new();
        private RenderTexture preview;
        private Material previewMaterial;
        private bool initialized, singleStep, readbackPending;
        private int pulseSteps, generation;
        private float nextReadback;
        private InputMode appliedMode;
        private bool appliedExternal;

        private void Start()
        {
            if (water == null || bump == null || sphere == null || previewShader == null || !previewShader.isSupported
                || FindObjectsByType<FFTOcean_Script>().Length != 0 || !water.DynamicWavesLod.Enabled
                || water.DynamicWavesLod.SimulationFrequency != 60 || !water.HasInitializedSurface)
            { Status = "实验场景配置无效，请使用 USV 菜单重新配置。"; Debug.LogError(Status, this); enabled = false; return; }
            previewMaterial = new Material(previewShader) { hideFlags = HideFlags.HideAndDontSave };
            preview = new RenderTexture(256, 256, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                { name = "Official wake raw LOD0 preview", hideFlags = HideFlags.HideAndDontSave };
            preview.Create();
            water.TimeProviders.Push(clock);
            // ForceRenderingOff is runtime state. Keep the source object inactive in the saved scene
            // so opening the lab cannot emit continuously before this controller starts.
            bump.ForceRenderingOff = true;
            bump.gameObject.SetActive(true);
            initialized = true;
            ResetExperiment();
        }

        public void ResetExperiment()
        {
            if (!Ready) return;
            Running = singleStep = false;
            Emitting = true;
            Lifted = false;
            pulseSteps = ActualSteps = InputSteps = 0;
            clock.Time = clock.Delta = 0;
            water.DynamicWavesLod.ResetSimulation();
            bump.ForceRenderingOff = true;
            sphere.enabled = false;
            sphere.SampleExternalInput = externalStillWater ? SampleStillWater : null;
            sphere.transform.position = PositionAt(0);
            var visibleSphere = sphere.GetComponent<Renderer>();
            if (visibleSphere != null) visibleSphere.enabled = mode == InputMode.OfficialSphere;
            sphere.enabled = mode == InputMode.OfficialSphere && Emitting;
            appliedMode = mode;
            appliedExternal = externalStillWater;
            StatisticsValid = false;
            CentreProfile = null;
            generation++;
            readbackPending = false;
            nextReadback = 0;
            Status = "已清零并暂停 / Reset and paused";
        }

        public void SetMode(InputMode value) { mode = value; ResetExperiment(); }
        public void SetRunning(bool value) { if (Ready) Running = value; }
        public void StepOnce() { if (Ready) { Running = false; singleStep = true; } }
        public void Pulse() { if (Ready && Emitting && mode == InputMode.OfficialBump && pulseSteps == 0) pulseSteps = Mathf.RoundToInt(PulseDuration / StepDuration); }
        public void SetEmitting(bool value)
        {
            Emitting = value;
            if (sphere != null) sphere.enabled = value && mode == InputMode.OfficialSphere && Ready;
            if (!value) { pulseSteps = 0; if (bump != null) bump.ForceRenderingOff = true; }
        }
        public void ToggleLift()
        {
            if (!Ready) return;
            Lifted = !Lifted;
            sphere.enabled = false; // Reset native position history; lifting is a test teleport, not a splash impulse.
            sphere.transform.position = PositionAt(clock.Time);
            sphere.enabled = mode == InputMode.OfficialSphere && Emitting;
        }

        private Vector3 PositionAt(float time) => new(4f * Mathf.Sin(time * 0.5f), Lifted ? 2f : -0.1f, 0);
        private bool SampleStillWater(Vector3 position, out SphereWaterInteraction.ExternalInputSample sample)
        {
            sample = new SphereWaterInteraction.ExternalInputSample
            { Position = position, BodyVelocity = new Vector3(2f * Mathf.Cos(clock.Time * 0.5f), 0, 0),
                WaterVelocity = Vector3.zero, Displacement = Vector3.zero };
            return true;
        }

        private void Update()
        {
            clock.Delta = 0;
            if (!Ready) return;
            if (appliedMode != mode || appliedExternal != externalStillWater) ResetExperiment();
            bump.ForceRenderingOff = true;
            bool advance = Running || singleStep || pulseSteps > 0;
            if (!advance) return;
            clock.Delta = StepDuration;
            clock.Time += StepDuration;
            singleStep = false;
            sphere.transform.position = PositionAt(clock.Time);
            if (mode == InputMode.OfficialBump && pulseSteps > 0 && Emitting)
            { bump.ForceRenderingOff = false; pulseSteps--; }
        }

        private void LateUpdate()
        {
            if (!Ready) return;
            ActualSteps += water.DynamicWavesLod.LastUpdateSubstepCount;
            InputSteps += water.DynamicWavesLod.LastInputSubstepCount;
            bump.ForceRenderingOff = true;
            previewMaterial.SetFloat("_HeightRange", heightColorRange);
            previewMaterial.SetFloat("_MapSize", 12f);
            previewMaterial.SetVector("_CenterXZ", Vector4.zero);
            Graphics.Blit(Texture2D.blackTexture, preview, previewMaterial);
            Status = Running ? "原生求解器运行中 / Native simulation running" : "已暂停；边界吸收随模拟时间冻结 / Paused";
            // Debug only: one raw dynamic-LOD readback per wall-clock second, never an FFT readback.
            if (readbackPending || Time.unscaledTime < nextReadback || !SystemInfo.supportsAsyncGPUReadback) return;
            if (Shader.GetGlobalTexture("g_Crest_CascadeDynamicWaves") is not RenderTexture field) return;
            int size = field.width, version = generation;
            float time = clock.Time;
            readbackPending = true;
            nextReadback = Time.unscaledTime + 1f;
            AsyncGPUReadback.Request(field, 0, 0, size, 0, size, 0, 1, TextureFormat.RGFloat, request =>
            {
                if (this == null || !initialized || version != generation) return;
                readbackPending = false;
                StatisticsValid = false;
                if (request.hasError) return;
                var data = request.GetData<Vector2>();
                if (data.Length != size * size) return;
                float min = float.PositiveInfinity, max = float.NegativeInfinity;
                double sum = 0;
                for (int i = 0; i < data.Length; i++)
                {
                    float h = data[i].x;
                    if (float.IsNaN(h) || float.IsInfinity(h)) return;
                    min = Mathf.Min(min, h); max = Mathf.Max(max, h); sum += h;
                }
                var profile = new float[size];
                for (int i = 0; i < size; i++) profile[i] = data[(size / 2) * size + i].x;
                MinimumHeight = min; MaximumHeight = max; MeanHeight = (float)(sum / data.Length);
                SampledTime = time; CentreProfile = profile; StatisticsValid = true;
            });
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, Mathf.Max(260, Screen.width * 0.38f), Screen.height - 20), GUI.skin.box);
            GUILayout.Label("Official Crest inputs | isolated lab");
            GUI.enabled = Ready;
            int selected = GUILayout.Toolbar((int)mode, new[] { "Bump", "Sphere" });
            if (selected != (int)mode) SetMode((InputMode)selected);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Running ? "Pause" : "Run")) SetRunning(!Running);
            if (GUILayout.Button("Step")) StepOnce();
            if (GUILayout.Button("Reset")) ResetExperiment();
            GUILayout.EndHorizontal();
            if (mode == InputMode.OfficialBump)
            {
                if (GUILayout.Button("Pulse: native Add Bump, 0.1 s")) Pulse();
            }
            else
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(Emitting ? "Stop input" : "Enable input")) SetEmitting(!Emitting);
                if (GUILayout.Button(Lifted ? "Lower sphere" : "Lift out")) ToggleLift();
                GUILayout.EndHorizontal();
            }
            GUI.enabled = true;
            GUILayout.Label($"t={clock.Time:F3}s | native steps={ActualSteps}");
            GUILayout.Label($"input-substeps={InputSteps} | source={(externalStillWater ? "external flat water" : "native Crest queries")}");
            GUILayout.Label("Raw LOD0: cyan + / orange - / black 0");
            GUILayout.Label($"Full color = {heightColorRange * 1000:F0}mm | preview 12 x 12m");
            if (StatisticsValid)
            {
                GUILayout.Label($"LOD0 range: {MinimumHeight * 1000:F2} .. {MaximumHeight * 1000:F2}mm");
                GUILayout.Label($"LOD0 mean: {MeanHeight * 1000:F3}mm @ t={SampledTime:F3}s");
                if (Mathf.Max(Mathf.Abs(MinimumHeight), Mathf.Abs(MaximumHeight)) > heightColorRange)
                    GUILayout.Label("Color saturated; increase Color Range in Inspector.");
            }
            float width = Mathf.Min(Screen.width * 0.35f, Screen.height - 260);
            if (PreviewTexture != null) GUI.DrawTexture(GUILayoutUtility.GetRect(width, width), PreviewTexture, ScaleMode.ScaleToFit, false);
            GUILayout.Label("One 1/60s step per rendered frame; compare SIM time.");
            GUILayout.EndArea();
        }

        private void OnDisable()
        {
            initialized = false; generation++; clock.Delta = 0;
            if (bump != null) { bump.ForceRenderingOff = true; bump.gameObject.SetActive(false); }
            if (sphere != null) { sphere.enabled = false; sphere.SampleExternalInput = null; }
            if (water != null) water.TimeProviders.Pop(clock);
            if (preview != null) preview.Release();
            if (preview != null) Destroy(preview);
            if (previewMaterial != null) Destroy(previewMaterial);
        }
    }
}
