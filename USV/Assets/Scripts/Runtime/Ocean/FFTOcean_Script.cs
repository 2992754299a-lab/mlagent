using System;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.Rendering;

namespace USV.Simulation
{
    /// <summary>
    /// Phillips/deep-water FFT ocean with a JONSWAP/TMA comparison mode.
    /// Provides height, normal and linear near-surface water velocity from one GPU snapshot.
    /// No vessel loads are applied here. A hull referencing this provider drives its wave clock.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FFTOcean_Script : StillWaterSurface
    {
        public const int Resolution = 256; // Must match SIZE/LOG_SIZE in the compute shader.
        public enum SpectrumModel { JONSWAP = 0, Phillips = 1 }

        [Serializable]
        public struct SpectrumSettings
        {
            [Min(0f), InspectorName("能量比例 / Energy Scale")] public float scale;
            [Min(0f), InspectorName("风速 (m/s) / Wind Speed")] public float windSpeed;
            [Range(0f, 360f), InspectorName("方向 (°) / Direction")]
            [Tooltip("0° 为世界 +Z，90° 为 +X。JONSWAP 为传播去向；标准 Phillips 方向项前后对称，表示风向主轴。")]
            public float direction;
            [Min(1f), InspectorName("风程 (m) / Fetch")] public float fetch;
            [Range(0f, 1f), InspectorName("方向集中度 / Directionality")] public float directionality;
            [Range(0f, 1f), InspectorName("方向附加集中 / Swell Spreading")] public float swell;
            [Range(1f, 7f), InspectorName("峰值增强 / Peak Enhancement")] public float gamma;
            [Range(0f, 1f), InspectorName("短波衰减 / Short Wave Fade")] public float shortWaveFade;

            public static SpectrumSettings Default(float scale, float direction) => new SpectrumSettings
            {
                scale = scale, windSpeed = 7f, direction = direction, fetch = 10000f,
                directionality = 0.9f, swell = 0.1f, gamma = 3.3f, shortWaveFade = 0.1f
            };
        }

        [Serializable]
        public class WaveLayer
        {
            [Min(4f), InspectorName("周期区域边长 (m) / Patch Length")] public float patchLength = 64f;
            [Range(0f, 1f), InspectorName("叠加权重 / Weight")] public float weight = 1f;
            [InspectorName("主波谱 / Primary Spectrum")] public SpectrumSettings primary = SpectrumSettings.Default(1f, 0f);
            [InspectorName("次波谱 / Secondary Spectrum")] public SpectrumSettings secondary = SpectrumSettings.Default(0f, 45f);
        }

        // Layout matches Spectrum_parameters in the compute shader (9 floats).
        private struct SpectrumGpu
        {
            public float scale, angle, spreadBlend, swell, alpha, peakOmega, gamma, shortWavesFade, windSpeed;
        }

        [Header("资源 / Assets")]
        public ComputeShader FFTComputeShader;
        [Header("波浪数据 / Wave Data")]
        [Range(0f, 3f), InspectorName("起伏强度 / Wave Strength")] public float waveStrength = 0.6f;
        [Range(0f, 0.8f), InspectorName("水平挤压 / Choppiness")]
        [Tooltip("物理查询及 Crest 接入要求为 0；水平位移反求尚未实现。")]
        public float choppiness;
        [Header("造浪 / Waves")]
        [InspectorName("波谱方法 / Spectrum Model")] public SpectrumModel spectrumModel = SpectrumModel.Phillips;
        [Min(0f), InspectorName("Phillips 谱强度 A / Phillips Amplitude")] public float phillipsAmplitude = 0.001f;
        [Min(0f), InspectorName("Phillips 短波抑制长度 (m) / Short Wave Damping")] public float phillipsShortWaveDamping = 0.3f;
        [Range(1, 4), InspectorName("启用层数 / Layer Count")] public int layerCount = 1;
        [Tooltip("默认只启用第一层。多层是独立波谱的叠加，尚未校准为指定海况。")]
        public WaveLayer[] layers = { new WaveLayer(), new WaveLayer { patchLength = 32f, weight = 0.35f },
            new WaveLayer { patchLength = 16f, weight = 0.15f }, new WaveLayer { patchLength = 8f, weight = 0.05f } };
        [Min(0.1f), InspectorName("水深 (m) / Water Depth")] public float waterDepth = 10f;
        [Min(0.5f), InspectorName("最短波长 (m) / Minimum Wavelength")] public float minimumWavelength = 3f;
        [Range(0f, 2f), InspectorName("播放速度 / Playback Speed")] public float playbackSpeed = 1f;
        [Tooltip("独立运行时推进数据时钟；船体调用 PrepareSurfaceData 后改由物理时间驱动，忽略播放速度。")]
        [InspectorName("自动播放 / Automatic Playback")] public bool automaticPlayback = true;
        [InspectorName("随机种子 / Seed")] public int seed = 28;
        [Header("海面查询 / Surface Queries")]
        [Tooltip("每次更新一次性同步读取整份数据，逐点 Sample 只查 CPU 缓存。当前用于单艇前置验证，可能影响帧率。")]
        public bool enableSurfaceQueries = true;
        public bool showQueryProbe = true;
        [Tooltip("查询点世界坐标 X/Z；选中本对象后显示高度点、绿色法线和黄色水速。")]
        public Vector2 queryProbeXZ;

        public bool IsReady => runtimeCompute != null && displacement != null;
        public RenderTexture DisplacementTexture => displacement;
        public RenderTexture InitialSpectrumTexture => initial; // Read-only diagnostics, not a query API.
        public float WaveTime { get; private set; }
        public int SpectrumBuildCount { get; private set; }
        public bool SurfaceDataReady { get; private set; }
        public float SurfaceDataTime { get; private set; }
        public int SurfaceDataReadbackCount { get; private set; }
        public double SurfaceDataReadbackMilliseconds { get; private set; }
        public bool PhysicsDriven { get; private set; }
        public float SnapshotWaterLevel => snapshotWaterLevel;
        public float SnapshotDisplacementBound { get; private set; }
        public override float QueryTime => SurfaceDataTime;

        /// <summary>
        /// Bind the last successful physical snapshot to a display material. Does not evaluate
        /// waves, advance time or issue readbacks. Crest consumes this exact displacement snapshot.
        /// </summary>
        public bool TryBindDisplacementSnapshot(Material material)
        {
            if (material == null || !isActiveAndEnabled || !IsReady || !SurfaceDataReady
                || rebuildSpectrum || WaveTime != SurfaceDataTime) return false;
            material.SetTexture("_DisplacementTexture", displacement);
            material.SetVectorArray("_LayerScaleWeight", snapshotLayers);
            material.SetInt("_LayerCount", snapshotLayerCount);
            material.SetFloat("_WaveStrength", snapshotStrength);
            material.SetFloat("_GridTexelSize", 1f / Resolution);
            return true;
        }

        /// <summary>Same prepared FFT metadata for GPU surface capture; never evaluates or reads back.</summary>
        public bool TryBindDisplacementSnapshot(ComputeShader shader, int kernel)
        {
            if (shader == null || !isActiveAndEnabled || !IsReady || !SurfaceDataReady
                || rebuildSpectrum || WaveTime != SurfaceDataTime) return false;
            shader.SetTexture(kernel, "_DisplacementTexture", displacement);
            shader.SetVectorArray("_LayerScaleWeight", snapshotLayers);
            shader.SetInt("_LayerCount", snapshotLayerCount);
            shader.SetFloat("_WaveStrength", snapshotStrength);
            shader.SetFloat("_GridTexelSize", 1f / Resolution);
            return true;
        }

        private ComputeShader runtimeCompute;
        private ComputeBuffer spectrumBuffer, surfaceQueryBuffer;
        private RenderTexture initial, spectrum, displacement, velocitySpectrum;
        private readonly SpectrumGpu[] parameters = new SpectrumGpu[8];
        private readonly Vector4[] layerData = new Vector4[4];
        private readonly Vector4[] snapshotLayers = new Vector4[4];
        private Vector4[] surfaceSnapshot;
        private int snapshotLayerCount;
        private float snapshotStrength, snapshotWaterLevel;
        private int initializeKernel, conjugateKernel, updateKernel, horizontalKernel, verticalKernel, assembleKernel;
        private bool rebuildSpectrum = true;

        private void OnValidate()
        {
            layerCount = Mathf.Clamp(layerCount, 1, 4);
            waterDepth = Mathf.Max(0.1f, waterDepth);
            minimumWavelength = Mathf.Max(0.5f, minimumWavelength);
            phillipsAmplitude = Mathf.Max(0f, phillipsAmplitude);
            phillipsShortWaveDamping = Mathf.Max(0f, phillipsShortWaveDamping);
            rebuildSpectrum = true;
            SurfaceDataReady = false;
        }

        private void OnEnable()
        {
            // No edit-time generation or hidden changes to the user's scene.
            if (Application.isPlaying) Initialize();
        }

        public bool Initialize()
        {
            ReleaseResources();
            if (FFTComputeShader == null || !SystemInfo.supportsComputeShaders)
            {
                Debug.LogError("请指定 FFT Compute Shader，且设备须支持 Compute Shader。 / Assign the FFT compute shader; compute support is required.", this);
                return false;
            }
            try
            {
                runtimeCompute = Instantiate(FFTComputeShader);
                runtimeCompute.hideFlags = HideFlags.HideAndDontSave;
                initializeKernel = runtimeCompute.FindKernel("CS_InitializeSpectrum");
                conjugateKernel = runtimeCompute.FindKernel("CS_PackSpectrumConjugate");
                updateKernel = runtimeCompute.FindKernel("CS_UpdateSpectrum");
                horizontalKernel = runtimeCompute.FindKernel("CS_HorizontalIFFT");
                verticalKernel = runtimeCompute.FindKernel("CS_VerticalIFFT");
                assembleKernel = runtimeCompute.FindKernel("CS_AssembleTextures");
                initial = CreateTexture("Initial spectrum", RenderTextureFormat.ARGBFloat, 4);
                spectrum = CreateTexture("Time spectrum", RenderTextureFormat.ARGBFloat, 8);
                velocitySpectrum = CreateTexture("Water velocity spectrum", RenderTextureFormat.ARGBFloat, 4);
                displacement = CreateTexture("Displacement", RenderTextureFormat.ARGBHalf, 4);
                spectrumBuffer = new ComputeBuffer(8, 9 * sizeof(float));
                surfaceQueryBuffer = new ComputeBuffer(Resolution * Resolution * 4 * 2, 4 * sizeof(float));
                rebuildSpectrum = true;
                WaveTime = 0f;
                SpectrumBuildCount = 0;
                SurfaceDataReadbackCount = 0;
                EvaluateAtTime(0f);
                return true;
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
                ReleaseResources();
                return false;
            }
        }

        private void Update()
        {
            if (!Application.isPlaying || !automaticPlayback || PhysicsDriven) return;
            if (!IsReady) return;
            WaveTime += Time.deltaTime * playbackSpeed;
            EvaluateAtTime(WaveTime);
        }

        /// <summary>
        /// Evaluate one explicit wave time (seconds). GPU displacement and queries use this snapshot.
        /// Velocity is per wave-time second; Playback Speed only scrubs the preview timeline.
        /// Physical preparation takes ownership of the clock; Update then stops advancing the preview.
        /// </summary>
        public void EvaluateAtTime(float simulationTime)
        {
            if (!IsReady || float.IsNaN(simulationTime) || float.IsInfinity(simulationTime)) return;
            SurfaceDataReady = false;
            WaveTime = simulationTime;
            if (rebuildSpectrum) BuildSpectrum();
            runtimeCompute.SetFloat("_FrameTime", simulationTime);
            runtimeCompute.SetVector("_WaveSharp", new Vector4(choppiness, choppiness, 0f, 0f));
            runtimeCompute.SetTexture(updateKernel, "_InitialSpectrumTexture", initial);
            runtimeCompute.SetTexture(updateKernel, "_SpectrumTexture", spectrum);
            runtimeCompute.SetTexture(updateKernel, "_VelocitySpectrumTexture", velocitySpectrum);
            runtimeCompute.Dispatch(updateKernel, Resolution / 8, Resolution / 8, 1);
            runtimeCompute.SetTexture(horizontalKernel, "_FourierTarget", spectrum);
            runtimeCompute.SetTexture(horizontalKernel, "_VelocityFourierTarget", velocitySpectrum);
            runtimeCompute.Dispatch(horizontalKernel, 1, Resolution, 1);
            runtimeCompute.SetTexture(verticalKernel, "_FourierTarget", spectrum);
            runtimeCompute.SetTexture(verticalKernel, "_VelocityFourierTarget", velocitySpectrum);
            runtimeCompute.Dispatch(verticalKernel, 1, Resolution, 1);
            runtimeCompute.SetTexture(assembleKernel, "_SpectrumTexture", spectrum);
            runtimeCompute.SetTexture(assembleKernel, "_DisplacementTexture", displacement);
            runtimeCompute.SetTexture(assembleKernel, "_VelocitySpectrumTexture", velocitySpectrum);
            runtimeCompute.SetBuffer(assembleKernel, "_SurfaceQueryData", surfaceQueryBuffer);
            runtimeCompute.Dispatch(assembleKernel, Resolution / 8, Resolution / 8, 1);

            for (int i = 0; i < 4; i++)
                layerData[i] = new Vector4(1f / GetLayer(i).patchLength, GetLayer(i).weight, 0f, 0f);
            CaptureSurfaceData(simulationTime);
        }

        /// <summary>
        /// Prepare one physical wave time. Reuse a successful same-time snapshot for all callers.
        /// This takes clock ownership until resources are released; Sample never reads back the GPU.
        /// </summary>
        private static readonly ProfilerMarker PrepareMarker = new("USV.FFT.Prepare");
        private static readonly ProfilerMarker ReadMarker = new("USV.FFT.ReadbackWait");
        private static readonly ProfilerMarker ValidateMarker = new("USV.FFT.ValidateSnapshot");
        public override bool PrepareSurfaceData(float simulationTime)
        {
            using (PrepareMarker.Auto()) return PrepareSurfaceDataCore(simulationTime);
        }
        private bool PrepareSurfaceDataCore(float simulationTime)
        {
            PhysicsDriven = true;
            if (!isActiveAndEnabled || !Finite(simulationTime) || !IsReady)
            {
                SurfaceDataReady = false;
                SurfaceDataError = "海面未启用、未初始化或时间无效 / Ocean is disabled, not initialized, or time is invalid.";
                return false;
            }
            if (SurfaceDataReady && simulationTime == SurfaceDataTime && !rebuildSpectrum) return true;
            try
            {
                EvaluateAtTime(simulationTime);
                return SurfaceDataReady;
            }
            catch (Exception error)
            {
                SurfaceDataReady = false;
                SurfaceDataError = "海面数据准备失败 / Surface preparation failed: " + error.Message;
                return false;
            }
        }

        private void CaptureSurfaceData(float simulationTime)
        {
            if (!enableSurfaceQueries) { SurfaceDataError = "海面查询已关闭 / Surface queries are disabled."; return; }
            if (choppiness != 0f) { SurfaceDataError = "查询要求 Choppiness = 0；水平位移反求尚未实现。 / Queries require zero choppiness."; return; }
            if (Vector3.Dot(transform.up, Vector3.up) < 0.99999f)
            { SurfaceDataError = "查询要求海面保持水平 / Query surface must be horizontal."; return; }
            int count = Resolution * Resolution * layerCount * 2;
            if (surfaceSnapshot == null || surfaceSnapshot.Length != count) surfaceSnapshot = new Vector4[count];
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            using (ReadMarker.Auto()) surfaceQueryBuffer.GetData(surfaceSnapshot, 0, 0, count);
            SurfaceDataReadbackMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            SurfaceDataReadbackCount++;
            float maximumLayerHeight = 0f;
            using (ValidateMarker.Auto())
            for (int i = 0; i < count; i++)
            {
                Vector4 value = surfaceSnapshot[i];
                if (!Finite(value.x) || !Finite(value.y) || !Finite(value.z))
                { SurfaceDataError = "GPU 波浪数据含非有限数值 / Non-finite GPU wave data."; return; }
                if ((i & 1) == 0) maximumLayerHeight = Mathf.Max(maximumLayerHeight, Mathf.Abs(value.x));
            }
            snapshotLayerCount = layerCount;
            Array.Copy(layerData, snapshotLayers, 4);
            snapshotStrength = waveStrength;
            snapshotWaterLevel = transform.position.y;
            float absoluteWeights = 0f;
            for (int i = 0; i < snapshotLayerCount; i++) absoluteWeights += Mathf.Abs(snapshotLayers[i].y);
            SnapshotDisplacementBound = maximumLayerHeight * absoluteWeights * Mathf.Abs(snapshotStrength);
            SurfaceDataTime = simulationTime;
            SurfaceDataError = "";
            SurfaceDataReady = true;
        }

        /// <summary>
        /// World X/Z query at the exact prepared wave time. Water velocity is the linear velocity
        /// at mean surface, used as a near-surface approximation; worldPosition.y does not attenuate it.
        /// This is not a 3D water-velocity field or complete wave hydrodynamics.
        /// </summary>
        public override bool SupportsColumnSampleReuse => true;

        /// <summary>Velocity-only query of the same snapshot; skip unused height/slope interpolation.</summary>
        public bool TrySampleVelocity(Vector3 position, float time, out Vector3 velocity)
        {
            velocity = Vector3.zero;
            if (!isActiveAndEnabled || !SurfaceDataReady || rebuildSpectrum || !IsReady || time != SurfaceDataTime
                || !Finite(position.x) || !Finite(position.y) || !Finite(position.z)) return false;
            for (int layer = 0; layer < snapshotLayerCount; layer++)
            {
                Vector4 settings = snapshotLayers[layer];
                Vector4 water = Bilinear(layer, position.x * settings.x * Resolution, position.z * settings.x * Resolution, 1);
                velocity += new Vector3(water.x, water.y, water.z) * settings.y;
            }
            velocity *= snapshotStrength;
            return true;
        }

        public override bool TrySample(Vector3 worldPosition, float simulationTime, out WaterSample sample)
        {
            sample = default;
            if (!isActiveAndEnabled || !SurfaceDataReady || rebuildSpectrum || !IsReady || simulationTime != SurfaceDataTime
                || !Finite(worldPosition.x) || !Finite(worldPosition.y) || !Finite(worldPosition.z)) return false;
            float height = 0f;
            Vector2 gradient = Vector2.zero;
            Vector3 velocity = Vector3.zero;
            for (int layer = 0; layer < snapshotLayerCount; layer++)
            {
                Vector4 settings = snapshotLayers[layer];
                // The shader offsets UV by half a texel so physical grid nodes hit texel centers.
                float x = worldPosition.x * settings.x * Resolution;
                float z = worldPosition.z * settings.x * Resolution;
                Vector4 surface = Bilinear(layer, x, z, 0);
                Vector4 water = Bilinear(layer, x, z, 1);
                height += surface.x * settings.y;
                gradient += new Vector2(surface.y, surface.z) * settings.y;
                velocity += new Vector3(water.x, water.y, water.z) * settings.y;
            }
            gradient *= snapshotStrength;
            sample = new WaterSample(snapshotWaterLevel + height * snapshotStrength, velocity * snapshotStrength,
                new Vector3(-gradient.x, 1f, -gradient.y).normalized);
            return true;
        }

        public override WaterSample Sample(Vector3 worldPosition, float simulationTime)
        {
            if (TrySample(worldPosition, simulationTime, out WaterSample sample)) return sample;
            throw new InvalidOperationException("海面数据未就绪或查询时间不匹配。先调用 PrepareSurfaceData(time)，再查询同一 time。 / " +
                "Prepare a surface snapshot at the requested time first. " + SurfaceDataError);
        }

        public override float GetHeight(Vector3 worldPosition) => Sample(worldPosition, SurfaceDataTime).Height;
        public override Vector3 GetVelocity(Vector3 worldPosition) => Sample(worldPosition, SurfaceDataTime).Velocity;

        private Vector4 Bilinear(int layer, float x, float z, int channel)
        {
            int ix = Mathf.FloorToInt(x), iz = Mathf.FloorToInt(z);
            return Vector4.LerpUnclamped(
                Vector4.LerpUnclamped(Texel(layer, ix, iz, channel), Texel(layer, ix + 1, iz, channel), x - ix),
                Vector4.LerpUnclamped(Texel(layer, ix, iz + 1, channel), Texel(layer, ix + 1, iz + 1, channel), x - ix), z - iz);
        }

        private Vector4 Texel(int layer, int x, int z, int channel) =>
            surfaceSnapshot[2 * (layer * Resolution * Resolution + (z & (Resolution - 1)) * Resolution + (x & (Resolution - 1))) + channel];

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private void OnDrawGizmosSelected()
        {
            if (!showQueryProbe || !TrySample(new Vector3(queryProbeXZ.x, 0f, queryProbeXZ.y), SurfaceDataTime, out WaterSample sample)) return;
            var point = new Vector3(queryProbeXZ.x, sample.Height, queryProbeXZ.y);
            Gizmos.color = Color.magenta; Gizmos.DrawSphere(point, 0.12f);
            Gizmos.color = Color.green; Gizmos.DrawLine(point, point + sample.Normal);
            Gizmos.color = Color.yellow; Gizmos.DrawLine(point, point + sample.Velocity);
        }

        [ContextMenu("重新生成波谱 / Rebuild Spectrum")]
        public void RebuildSpectrum() { rebuildSpectrum = true; SurfaceDataReady = false; }

        private WaveLayer GetLayer(int index)
        {
            if (layers == null || layers.Length < 4) Array.Resize(ref layers, 4);
            if (layers[index] == null) layers[index] = new WaveLayer();
            layers[index].patchLength = Mathf.Max(4f, layers[index].patchLength);
            return layers[index];
        }

        private SpectrumGpu ToGpu(SpectrumSettings value)
        {
            float wind = Mathf.Max(0.1f, value.windSpeed), fetch = Mathf.Max(1f, value.fetch);
            return new SpectrumGpu
            {
                scale = Mathf.Max(0f, value.scale), angle = (90f - value.direction) * Mathf.Deg2Rad,
                spreadBlend = Mathf.Clamp01(value.directionality), swell = Mathf.Clamp01(value.swell),
                alpha = 0.076f * Mathf.Pow(9.81f * fetch / (wind * wind), -0.22f),
                peakOmega = 22f * Mathf.Pow(wind * fetch / (9.81f * 9.81f), -1f / 3f),
                gamma = Mathf.Clamp(value.gamma, 1f, 7f), shortWavesFade = Mathf.Max(0f, value.shortWaveFade),
                windSpeed = Mathf.Max(0f, value.windSpeed)
            };
        }

        private void BuildSpectrum()
        {
            for (int i = 0; i < 4; i++)
            {
                WaveLayer layer = GetLayer(i);
                parameters[i * 2] = ToGpu(layer.primary);
                parameters[i * 2 + 1] = ToGpu(layer.secondary);
                runtimeCompute.SetFloat("_LengthScale" + i, layer.patchLength);
            }
            spectrumBuffer.SetData(parameters);
            runtimeCompute.SetBuffer(initializeKernel, "_SpectrumParameters", spectrumBuffer);
            runtimeCompute.SetInt("_SpectrumModel", (int)spectrumModel);
            runtimeCompute.SetFloat("_PhillipsAmplitude", phillipsAmplitude);
            runtimeCompute.SetFloat("_PhillipsShortWaveDamping", phillipsShortWaveDamping);
            runtimeCompute.SetInt("_Resolution", Resolution);
            runtimeCompute.SetInt("_LayerCount", layerCount);
            runtimeCompute.SetInt("_Seed", seed);
            runtimeCompute.SetFloat("_Depth", waterDepth);
            runtimeCompute.SetFloat("_Gravity", 9.81f);
            runtimeCompute.SetFloat("_LowCutOff", 0.0001f);
            runtimeCompute.SetFloat("_HighCutOff", 2f * Mathf.PI / minimumWavelength);
            runtimeCompute.SetTexture(initializeKernel, "_InitialSpectrumTexture", initial);
            runtimeCompute.Dispatch(initializeKernel, Resolution / 8, Resolution / 8, 1);
            runtimeCompute.SetTexture(conjugateKernel, "_InitialSpectrumTexture", initial);
            runtimeCompute.Dispatch(conjugateKernel, Resolution / 8, Resolution / 8, 1);
            SpectrumBuildCount++;
            rebuildSpectrum = false;
        }

        private static RenderTexture CreateTexture(string label, RenderTextureFormat format, int slices)
        {
            var value = new RenderTexture(Resolution, Resolution, 0, format, RenderTextureReadWrite.Linear)
            {
                name = "FFT " + label, dimension = TextureDimension.Tex2DArray,
                volumeDepth = slices, enableRandomWrite = true, useMipMap = false,
                filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave
            };
            if (!value.Create()) { DestroyOwned(value); throw new InvalidOperationException("无法创建海面纹理 / Cannot create ocean texture: " + label); }
            return value;
        }

        private void OnDisable() => ReleaseResources();
        private void OnDestroy() => ReleaseResources();
        public void ReleaseResources()
        {
            PhysicsDriven = false;
            SurfaceDataReady = false;
            SurfaceDataError = "海面尚未初始化 / Ocean is not initialized.";
            surfaceSnapshot = null;
            foreach (var texture in new[] { initial, spectrum, displacement, velocitySpectrum })
                if (texture != null) { texture.Release(); DestroyOwned(texture); }
            initial = spectrum = displacement = velocitySpectrum = null;
            spectrumBuffer?.Release(); spectrumBuffer = null;
            surfaceQueryBuffer?.Release(); surfaceQueryBuffer = null;
            DestroyOwned(runtimeCompute); runtimeCompute = null;
        }

        private static void DestroyOwned(UnityEngine.Object value)
        {
            if (value == null) return;
            if (Application.isPlaying) Destroy(value); else DestroyImmediate(value);
        }
    }
}
