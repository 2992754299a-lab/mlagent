using UnityEngine;
using UnityEngine.Rendering;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>
    /// Stage 3 only: one source-map impulse into Crest's native dynamic-wave velocity channel.
    /// Use in the isolated test scene. No FFT, vessel queries or forces. Preview reads the
    /// raw dynamic field; Crest's required Animated Waves module remains enabled internally.
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(250)]
    public sealed class CrestRadialWaveTest : MonoBehaviour
    {
        public const float StepDuration = 1f / 60f;
        public const float PreviewSize = 12f;
        public RadialDisturbanceInput source;
        public WaterRenderer water;
        public Shader inputShader, previewShader;
        [Tooltip("固定显示色标；只放大预览颜色，不改变真实波高。")]
        [Range(0.001f, 0.2f)] public float heightColorRange = 0.03f;

        public bool Running { get; private set; }
        public int StepCount { get; private set; }
        public int PulseCount { get; private set; }
        public float SimulationTime => StepCount * StepDuration;
        public Texture PreviewTexture => Ready ? preview : null;
        public bool Ready => initialized && water != null && water.isActiveAndEnabled
            && WaterRenderer.Instance == water && water.AnimatedWavesLod.Enabled && water.DynamicWavesLod.Enabled
            && water.TimeProvider == clock
            && Shader.GetGlobalTexture("g_Crest_CascadeDynamicWaves") is RenderTexture;
        public string Status { get; private set; } = "进入 Play；仅用于独立测试场景 / Enter Play in the test scene";

        private sealed class TestClock : ITimeProvider
        {
            public float Time { get; set; }
            public float Delta { get; set; }
        }

        private readonly TestClock clock = new();
        private GameObject inputObject;
        private Mesh mesh;
        private Material inputMaterial, previewMaterial;
        private DynamicWavesLodInput input;
        private RenderTexture preview;
        private bool initialized, pulseQueued, stepQueued, pulseThisFrame, stepped;

        private void Start()
        {
            // This harness must never be attached to the main FFT scene.
            if (water == null || source == null || inputShader == null || previewShader == null
                || !inputShader.isSupported || !previewShader.isSupported
                || FindObjectsByType<FFTOcean_Script>().Length != 0
                || !water.AnimatedWavesLod.Enabled || !water.DynamicWavesLod.Enabled || water.Surface.Enabled
                || water.DynamicWavesLod.SimulationFrequency != 60)
            {
                Status = "配置无效：要求独立场景、启用 Animated Waves 和 60 Hz Dynamic Waves，关闭 FFT/Surface。";
                Debug.LogError(Status, this);
                enabled = false;
                return;
            }
            inputMaterial = new Material(inputShader) { hideFlags = HideFlags.HideAndDontSave };
            previewMaterial = new Material(previewShader) { hideFlags = HideFlags.HideAndDontSave };
            mesh = new Mesh { name = "Radial source coverage", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = new[] { new Vector3(-0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f),
                new Vector3(0.5f, 0, -0.5f), new Vector3(0.5f, 0, 0.5f) };
            mesh.triangles = new[] { 0, 1, 2, 2, 1, 3 };
            mesh.RecalculateBounds();
            inputObject = new GameObject("Radial_DynamicWave_Input") { hideFlags = HideFlags.HideAndDontSave };
            inputObject.SetActive(false);
            inputObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = inputObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = inputMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.forceRenderingOff = true;
            input = inputObject.AddComponent<DynamicWavesLodInput>(LodInputMode.Renderer);
            input.GetData<DynamicWavesRendererLodInputData>().Renderer = renderer;
            input.ForceRenderingOff = true;
            inputObject.SetActive(true);
            preview = new RenderTexture(256, 256, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                { name = "Crest independent height preview", hideFlags = HideFlags.HideAndDontSave };
            preview.Create();
            // Crest Start (200) has already installed its default provider. Own only this test clock.
            water.TimeProviders.Push(clock);
            initialized = true;
            Status = "已暂停。单次注入会生成输入图，并只推进一个 1/60 s 步。";
        }

        public void Pulse()
        {
            if (!Ready || pulseQueued) return;
            if (!source.Generate()) { Status = source.Status; return; }
            pulseQueued = true;
        }

        public void SetRunning(bool value) => Running = value;
        public void StepOnce() { if (Ready) { Running = false; stepQueued = true; } }

        private void Update()
        {
            clock.Delta = 0f;
            pulseThisFrame = stepped = false;
            if (input != null) input.ForceRenderingOff = true;
            if (!Ready)
            {
                if (initialized) Status = "Crest 尚未就绪或配置已改变；停止推进 / Crest unavailable";
                return;
            }
            if (pulseQueued && !source.HasInput)
            {
                pulseQueued = false;
                Status = "输入已失效，本次注入取消；请重新注入。";
            }
            pulseThisFrame = pulseQueued;
            stepped = Running || stepQueued || pulseThisFrame;
            if (!stepped) return;
            // Exactly one native substep per render frame, even on slow machines. No repeated force
            // from multiple catch-up substeps. This is a diagnostic clock, not real-time vessel time.
            clock.Delta = StepDuration;
            clock.Time = (StepCount + 1) * StepDuration;
            if (pulseThisFrame)
            {
                inputMaterial.SetTexture("_SourceMap", source.SourceTexture);
                inputMaterial.SetVector("_WorldToSourceUV", source.WorldToUV);
                inputObject.transform.SetPositionAndRotation(source.GeneratedCenter, Quaternion.identity);
                inputObject.transform.localScale = new Vector3(RadialDisturbanceInput.MapSize, 1, RadialDisturbanceInput.MapSize);
                input.ForceRenderingOff = false;
            }
            pulseQueued = stepQueued = false;
        }

        private void LateUpdate()
        {
            // Crest LateUpdate (200) has now executed the native simulation command buffer.
            if (!Ready) return;
            if (stepped) StepCount++;
            if (pulseThisFrame) PulseCount++;
            input.ForceRenderingOff = true;
            previewMaterial.SetFloat("_HeightRange", heightColorRange);
            previewMaterial.SetFloat("_MapSize", PreviewSize);
            previewMaterial.SetVector("_CenterXZ", new Vector4(0, 0, 0, 0));
            Graphics.Blit(Texture2D.blackTexture, preview, previewMaterial);
            Status = Running ? "动态波传播中 / Native solver running" : "已暂停，可单步观察 / Paused";
        }

        private void OnGUI()
        {
            float width = Mathf.Min(Screen.width - 24, 560);
            GUILayout.BeginArea(new Rect(12, 12, width, Screen.height - 24), GUI.skin.box);
            GUILayout.Label("Stage 3 | Crest native dynamic waves | LOD 0 only");
            GUILayout.Label($"Simulation {SimulationTime:F3} s | steps {StepCount} | impulses {PulseCount}");
            GUI.enabled = Ready;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Single impulse")) Pulse();
            if (GUILayout.Button(Running ? "Pause" : "Run")) SetRunning(!Running);
            if (GUILayout.Button("+ 1/60 s")) StepOnce();
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            GUILayout.Label($"Height: cyan + / orange - / black 0 | full color = {heightColorRange * 1000:F0} mm");
            GUILayout.Label("12 x 12 m | +X right, +Z up | Run: one 1/60 s step per rendered frame");
            float size = Mathf.Max(32, Mathf.Min(width - 16, Screen.height - 170));
            if (PreviewTexture != null) GUI.DrawTexture(GUILayoutUtility.GetRect(size, size), PreviewTexture, ScaleMode.ScaleToFit, false);
            else GUILayout.Label(Status);
            GUILayout.EndArea();
        }

        private void OnDisable()
        {
            Running = false;
            clock.Delta = 0;
            if (water != null) water.TimeProviders.Pop(clock);
            if (inputObject != null) inputObject.SetActive(false);
            Release(inputObject); Release(mesh); Release(inputMaterial); Release(previewMaterial);
            if (preview != null) preview.Release();
            Release(preview);
            initialized = false;
            pulseQueued = stepQueued = false;
        }

        private static void Release(Object value)
        {
            if (value == null) return;
            if (Application.isPlaying) Destroy(value); else DestroyImmediate(value);
        }
    }
}
