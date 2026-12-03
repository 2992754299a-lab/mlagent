using UnityEngine;
using UnityEngine.Rendering;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>
    /// Binds the prepared background FFT. Crest optionally adds native dynamic waves once.
    /// Runs before Crest WaterRenderer (order 200). Never calls PrepareSurfaceData.
    /// </summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(100)]
    public sealed class FFTToCrestDisplay : MonoBehaviour
    {
        [InspectorName("FFT 数据源 / Source")] public FFTOcean_Script source;
        [InspectorName("专用 Crest 水面 / Water Renderer")] public WaterRenderer water;
        [InspectorName("位移输入 Shader / Input Shader")] public Shader inputShader;
        [Tooltip("仅在这个世界坐标区域注入 FFT，范围外 Crest 保持平静。第一版验收限定在区域内部。")]
        [InspectorName("输入覆盖尺寸 (m) / Input Size")] public Vector2 inputSize = new Vector2(1024f, 1024f);
        public bool enableDynamicWaves;
        [System.NonSerialized] public float additionalDisplacementBound;

        public bool SnapshotBound { get; private set; }
        public float BoundTime { get; private set; }
        public string Status { get; private set; } = "等待 Play / Enter Play Mode";
        public bool Faulted { get; private set; }
        public string FirstCrestError { get; private set; } = "";
        public bool CrestSurfaceReady => !Faulted && water != null && water.enabled && water.HasInitializedSurface;

        private GameObject inputObject;
        private Mesh inputMesh;
        private Material inputMaterial;
        private AnimatedWavesLodInput input;
        private bool initialized, initializePending;
        private string pendingFault;
        private int activationFrame = -1;

        private void OnEnable()
        {
            initializePending = Application.isPlaying;
            Faulted = false;
            FirstCrestError = "";
            pendingFault = null;
            activationFrame = -1;
            if (Application.isPlaying)
            {
                Application.logMessageReceived -= CaptureCrestError;
                Application.logMessageReceived += CaptureCrestError;
            }
        }

        private void CaptureCrestError(string message, string stackTrace, LogType type)
        {
            if (Faulted || pendingFault != null || type is not (LogType.Error or LogType.Exception or LogType.Assert)) return;
            if (stackTrace.Contains("WaveHarmonic.Crest") || message.StartsWith("Crest:"))
                pendingFault = message + "\n" + stackTrace;
        }

        private void Start()
        {
            if (water == null) return;
            // Component.enabled and Surface.Enabled are separate switches. Older scenes
            // can enable WaterRenderer while leaving its Surface module disabled.
            // Order 100 runs before Crest's Start (200): configure all modules together
            // so its initial mesh and color/depth passes use the same settings.
            water.enabled = false;
            ConfigureWater(water, enableDynamicWaves);
            water.enabled = true;
        }

        private void StopCrest(string reason)
        {
            Faulted = true;
            SnapshotBound = false;
            FirstCrestError = reason;
            Status = "Crest 已故障停用；FFT 物理数据源保留 / Crest display stopped after an error";
            if (water != null) water.enabled = false;
            if (input != null) input.ForceRenderingOff = true;
            Debug.LogError(Status + "\nFirst error: " + reason, this);
        }

        private void Initialize()
        {
            if (source == null || water == null || inputShader == null || !inputShader.isSupported)
            { Status = "缺少引用或输入 Shader 不受支持 / Missing reference or unsupported shader"; return; }
            if (source.GetComponentInParent<WaterRenderer>() != null)
            { Status = "FFT 不能置于会移动的 Crest 根对象内 / Keep FFT outside the moving Crest hierarchy"; return; }
            foreach (var shape in FindObjectsByType<ShapeWaves>())
                if (shape.isActiveAndEnabled)
                { Status = "请先关闭 Crest 自带造浪 / Disable Crest Shape FFT/Gerstner"; return; }

            // Start configures Crest before its native Start. Never retry a disabled
            // renderer here: Crest may have disabled itself after validation failed.
            if (!water.enabled)
            { StopCrest("Crest Water Renderer is disabled after Start. Check its first validation error in the Console."); return; }
            inputMaterial = new Material(inputShader) { name = "USV FFT to Crest (runtime)", hideFlags = HideFlags.HideAndDontSave };
            inputMesh = new Mesh { name = "USV displacement input area", hideFlags = HideFlags.HideAndDontSave };
            inputMesh.vertices = new[] { new Vector3(-0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f),
                new Vector3(0.5f, 0, -0.5f), new Vector3(0.5f, 0, 0.5f) };
            inputMesh.triangles = new[] { 0, 1, 2, 2, 1, 3 };
            inputMesh.RecalculateBounds();
            // Independent root: WaterRenderer moves with the viewer; this area must not.
            inputObject = new GameObject("USV_FFT_DisplacementInput") { hideFlags = HideFlags.HideAndDontSave };
            inputObject.SetActive(false);
            inputObject.AddComponent<MeshFilter>().sharedMesh = inputMesh;
            var renderer = inputObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = inputMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.forceRenderingOff = true;
            input = inputObject.AddComponent<AnimatedWavesLodInput>(LodInputMode.Renderer);
            input.GetData<AnimatedWavesRendererLodInputData>().Renderer = renderer;
            input.DisplacementPass = DisplacementPass.LodIndependent; // After LOD combine: no repeated accumulation.
            input.FollowHorizontalWaveMotion = true; // Source requires zero horizontal displacement.
            input.FilterByWavelength = false;
            input.Weight = 1f;
            input.ForceRenderingOff = true;
            inputObject.SetActive(true);
            if (enableDynamicWaves && !input.EnsureInitializedForExternalStep())
                throw new System.InvalidOperationException("FFT input could not register before the physics step");
            initialized = true;
        }

        private void LateUpdate() => BindPreparedSnapshot(source != null ? source.SurfaceDataTime : 0);

        /// <summary>May be called before an externally owned Crest physics step. No FFT preparation.</summary>
        public bool BindPreparedSnapshot(float expectedTime)
        {
            if (Faulted) return false;
            if (pendingFault != null) { StopCrest(pendingFault); return false; }
            // Initialize after all OnEnable callbacks, including Crest's modules, have completed.
            if (initializePending || !initialized) { initializePending = false; Initialize(); }
            if (!initialized) return false;
            SnapshotBound = false;
            if (source == null || water == null) { Status = "引用已移除 / Reference removed"; return false; }
            bool valid = source.choppiness == 0f && water.gameObject.activeInHierarchy
                && inputSize.x > 0f && inputSize.y > 0f
                && !float.IsInfinity(inputSize.x) && !float.IsInfinity(inputSize.y);
            if (!valid)
                Status = "要求零 Choppiness、启用专用水面对象，并设置有效覆盖尺寸。";
            else if (source.SurfaceDataTime != expectedTime || !source.TryBindDisplacementSnapshot(inputMaterial))
                Status = "等待原 FFT 的有效物理快照 / Waiting for FFT snapshot: " + source.SurfaceDataError;
            else
            {
                SnapshotBound = true;
                BoundTime = source.SurfaceDataTime;
                var center = source.transform.position;
                inputObject.transform.SetPositionAndRotation(new Vector3(center.x, source.SnapshotWaterLevel, center.z), Quaternion.identity);
                inputObject.transform.localScale = new Vector3(inputSize.x, 1f, inputSize.y);
                // Only the mean water level is shared; Crest owns its horizontal camera tracking.
                var waterPosition = water.transform.position;
                waterPosition.y = source.SnapshotWaterLevel;
                water.transform.position = waterPosition;
                input.MaximumDisplacementVertical = source.SnapshotDisplacementBound * 1.1f + additionalDisplacementBound + 0.05f;
                input.MaximumDisplacementHorizontal = 0f;
            }
            input.ForceRenderingOff = !SnapshotBound;
            // Appearance consumes the existing snapshot and never advances its wave clock.
            Shader.SetGlobalFloat("_USVWaveTime", BoundTime);
            Shader.SetGlobalFloat("_USVWaveBound", source.SnapshotDisplacementBound + additionalDisplacementBound);
            Shader.SetGlobalFloat("_USVSeaLevel", source.SnapshotWaterLevel);
            Shader.SetGlobalFloat("_USVReflectionAvailable", water.Reflections.Enabled ? 1f : 0f);
            UpdateDisplayState();
            return SnapshotBound;
        }

        /// <summary>Keep Crest's lifecycle independent of FFT snapshot availability.</summary>
        private void UpdateDisplayState()
        {
            if (!initialized || water == null || Faulted) return;
            // ForceRenderingOff withholds the wave input while a snapshot is unavailable.
            // Disabling WaterRenderer here interrupts Start/rebuild and can leave no surface.
            if (!water.enabled)
            {
                StopCrest("Crest Water Renderer was disabled during initialization. Check its first validation error in the Console.");
                return;
            }
            bool visible = CrestSurfaceReady;
            if (SnapshotBound && !visible && activationFrame < 0) activationFrame = Time.frameCount;
            if (SnapshotBound && !visible && Time.frameCount - activationFrame > 120)
            { StopCrest("Crest did not produce an initialized surface within 120 frames.\n" + water.SurfaceInitializationState); return; }
            if (SnapshotBound)
                Status = visible
                    ? (enableDynamicWaves ? "同源 FFT＋原生动态波 / FFT + native wake" : "Crest 显示同源 FFT / Crest displays FFT snapshot")
                    : "等待 Crest 完成 Start 初始化 / Waiting for Crest initialization";
        }

        private void OnDisable()
        {
            Application.logMessageReceived -= CaptureCrestError;
            Shader.SetGlobalFloat("_USVReflectionAvailable", 0f);
            initializePending = false;
            SnapshotBound = false;
            if (water != null && Application.isPlaying) water.enabled = false;
            if (inputObject != null) inputObject.SetActive(false);
            Release(inputObject);
            Release(inputMesh);
            Release(inputMaterial);
            initialized = false;
        }

        /// <summary>Configure our dedicated renderer while disabled, before Crest initializes its passes.</summary>
        public static void ConfigureWater(WaterRenderer renderer, bool dynamicWaves = false)
        {
            if (renderer.enabled)
                throw new System.InvalidOperationException("Disable the dedicated Crest renderer before configuring it.");
            renderer.Surface.Enabled = true;
            renderer.AnimatedWavesLod.Enabled = true;
            renderer.DynamicWavesLod.Enabled = dynamicWaves;
            renderer.FlowLod.Enabled = false;
            renderer.LevelLod.Enabled = false;
            // Underwater, meniscus, reflections and other appearance settings are owned
            // by Crest's Inspector or the selected appearance profile, not this bridge.
            renderer.WriteToColorTexture = true;
            renderer.WriteToDepthTexture = true;
        }

        private static void Release(Object value)
        {
            if (value == null) return;
            if (Application.isPlaying) Destroy(value); else DestroyImmediate(value);
        }

        private void OnDrawGizmosSelected()
        {
            if (source == null) return;
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireCube(source.transform.position, new Vector3(inputSize.x, 0.1f, inputSize.y));
            var point = new Vector3(source.queryProbeXZ.x, 0f, source.queryProbeXZ.y);
            if (!source.TrySample(point, source.SurfaceDataTime, out var sample)) return;
            point.y = sample.Height;
            Gizmos.color = Color.magenta;
            Gizmos.DrawSphere(point, 0.12f);
            Gizmos.DrawLine(point - Vector3.up, point + Vector3.up);
        }
    }
}
