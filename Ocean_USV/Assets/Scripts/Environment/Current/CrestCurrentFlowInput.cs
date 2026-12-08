using Unity.Collections;
using UnityEngine;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>
    /// 驱动 Crest FlowLodInput 的动态有符号 Flow 纹理，将 CPU 侧 ICurrentField 流速同步到海面视觉与泡沫平流。
    /// 遵循只写输入原则：不接管 Crest 调度、不强行启用 FlowLod、编辑模式保持权重为零。
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(FlowLodInput))]
    [AddComponentMenu("USV/海流视觉同步 (Crest Current Flow Input)")]
    public sealed class CrestCurrentFlowInput : MonoBehaviour
    {
        [Header("引用绑定")]
        [InspectorName("海流环境 (Marine Environment)")]
        public MarineEnvironment environment;
        [InspectorName("海面渲染器 (Water Renderer)")]
        public WaterRenderer water;
        [InspectorName("跟随目标 (船或相机，可选)")]
        [Tooltip("留空则固定在当前位置；指定则按纹素步长自动跟随对齐。")]
        public Transform followTarget;

        [Header("覆盖范围")]
        [Min(10f), InspectorName("窗口覆盖边长 (m)")]
        public float coverageMeters = 120f;

        [HideInInspector]
        public bool followTargetEnabled = true;
        [HideInInspector]
        public bool manageTransformFootprint = true;
        [HideInInspector, Range(16, 256)]
        public int textureResolution = 64;
        [HideInInspector, Min(0f)]
        public float updateRateHz = 10f;
        [HideInInspector, Range(0f, 2f)]
        public float visualSpeedScale = 1f;
        [HideInInspector, Range(0f, 0.5f)]
        public float edgeFeatherWidth = 0.1f;
        [HideInInspector]
        public bool disableInBatchMode = true;

        [Header("运行记录（由脚本更新）")]
        [SerializeField, InspectorName("同步状态")]
        private string status = "编辑模式：未写入 Flow";
        [SerializeField, InspectorName("中心采样海流 (m/s, XZ)")]
        private Vector2 centerFlowVelocity;
        [SerializeField, InspectorName("窗口最大采样流速 (m/s)")]
        private float maxSampledSpeed;
        [SerializeField, InspectorName("纹理上传次数")]
        private int uploadCount;

        public string Status => status;
        public Vector2 CenterFlowVelocity => centerFlowVelocity;
        public float MaxSampledSpeed => maxSampledSpeed;
        public int UploadCount => uploadCount;
        public Texture2D RuntimeFlowTexture => flowTexture;

        private FlowLodInput input;
        private Texture2D flowTexture;
        private int allocatedResolution;
        private float nextUpdateTime;
        private Vector3 lastSnappedCenter;
        private bool hasUploadedOnce;

        private void Reset()
        {
            if (environment == null) environment = FindAnyObjectByType<MarineEnvironment>();
            if (water == null) water = FindAnyObjectByType<WaterRenderer>();
            if (followTarget == null)
            {
                VesselDynamics vessel = FindAnyObjectByType<VesselDynamics>();
                if (vessel != null) followTarget = vessel.transform;
            }
            CacheInput();
            SetStopped("编辑模式：未写入 Flow", detachTexture: true);
        }

        private void Awake()
        {
            CacheInput();
            PrimeOrResetOnLifecycle();
        }

        private void OnEnable()
        {
            CacheInput();
            hasUploadedOnce = false;
            nextUpdateTime = 0f;
            PrimeOrResetOnLifecycle();
        }

        private void PrimeOrResetOnLifecycle()
        {
            if (Application.IsPlaying(gameObject) && !(disableInBatchMode && Application.isBatchMode))
            {
                PrimeRuntimeTexture();
            }
            else
            {
                SetStopped("编辑模式：未写入 Flow", detachTexture: true);
            }
        }

        private void PrimeRuntimeTexture()
        {
            if (input == null || input.Mode != LodInputMode.Texture || input.Data is not FlowTextureLodInputData data)
            {
                SetStopped("等待 Texture 模式就绪", detachTexture: false);
                return;
            }
            EnsureTexture(textureResolution);
            input.Blend = LodInputBlend.Additive;
            input.FeatherWidth = edgeFeatherWidth;
            input.Weight = 0f;
            data.NegativeValues = true;
            data.Multiplier = Vector4.one;
            data.Texture = flowTexture;
            status = "已就绪：等待首帧采样海流";
        }

        private void OnValidate()
        {
            coverageMeters = Mathf.Max(10f, FiniteOr(coverageMeters, 120f));
            textureResolution = Mathf.Clamp(textureResolution, 16, 256);
            updateRateHz = NonnegativeFinite(updateRateHz);
            visualSpeedScale = Mathf.Clamp(FiniteOr(visualSpeedScale, 1f), 0f, 2f);
            edgeFeatherWidth = Mathf.Clamp(FiniteOr(edgeFeatherWidth, 0.1f), 0f, 0.5f);
        }

        private void Update()
        {
            CacheInput();
            if (!Application.IsPlaying(gameObject))
            {
                SetStopped("编辑模式：未写入 Flow", detachTexture: true);
                return;
            }

            if (disableInBatchMode && Application.isBatchMode)
            {
                SetStopped("BatchMode 无头模式：跳过视觉同步", detachTexture: true);
                return;
            }

            if (!ValidateBindings(out FlowTextureLodInputData data))
                return;

            EnsureTexture(textureResolution);
            ConfigureInput(data);

            bool cellChanged = UpdateFootprintIfNeeded(out Vector3 snappedCenter);
            float now = Time.unscaledTime;
            bool intervalElapsed = updateRateHz <= 0f || now >= nextUpdateTime;
            if (!hasUploadedOnce || cellChanged || intervalElapsed)
            {
                UploadFlow(snappedCenter, Time.fixedTime);
                if (updateRateHz > 0f)
                    nextUpdateTime = now + (1f / updateRateHz);
            }
        }

        /// <summary>立即采样并上传一次 Flow 纹理（适合场景重置或验证）。</summary>
        public bool ForceRefreshNow(float simTime)
        {
            CacheInput();
            if (!ValidateBindings(out FlowTextureLodInputData data))
                return false;

            EnsureTexture(textureResolution);
            ConfigureInput(data);
            UpdateFootprintIfNeeded(out Vector3 snappedCenter);
            UploadFlow(snappedCenter, simTime);
            return true;
        }

        /// <summary>按纹素步长对齐中心位置，防止窗口跟随平移时发生采样网格抖动。</summary>
        public static Vector3 ComputeSnappedPosition(Vector3 targetPosition, float seaLevel, float coverageMeters, int resolution)
        {
            float safeCoverage = Mathf.Max(1f, FiniteOr(coverageMeters, 120f));
            int safeRes = Mathf.Max(2, resolution);
            float texelWorld = safeCoverage / safeRes;
            float snappedX = Mathf.Round(FiniteOr(targetPosition.x, 0f) / texelWorld) * texelWorld;
            float snappedZ = Mathf.Round(FiniteOr(targetPosition.z, 0f) / texelWorld) * texelWorld;
            return new Vector3(snappedX, FiniteOr(seaLevel, 0f), snappedZ);
        }

        /// <summary>将 CPU 流场采样写入原生 RGFloat 纹理缓冲，坐标与 Crest DataIDToInputUV 一致。</summary>
        public static void SampleCurrentToBuffer(
            ICurrentField field,
            Vector2 centerXZ,
            Vector2 sizeXZ,
            int resolution,
            float seaLevel,
            float simTime,
            NativeArray<Vector2> buffer,
            out float maxSpeed)
        {
            maxSpeed = 0f;
            if (!buffer.IsCreated || resolution <= 0 || buffer.Length < resolution * resolution)
                return;

            float invRes = 1f / resolution;
            float safeTime = IsFinite(simTime) ? simTime : 0f;
            float safeY = IsFinite(seaLevel) ? seaLevel : 0f;

            for (int iy = 0; iy < resolution; iy++)
            {
                float worldZ = centerXZ.y + (((iy + 0.5f) * invRes) - 0.5f) * sizeXZ.y;
                int rowOffset = iy * resolution;
                for (int ix = 0; ix < resolution; ix++)
                {
                    float worldX = centerXZ.x + (((ix + 0.5f) * invRes) - 0.5f) * sizeXZ.x;
                    Vector2 flow = Vector2.zero;
                    if (field != null)
                    {
                        Vector3 v = field.SampleCurrent(new Vector3(worldX, safeY, worldZ), safeTime);
                        if (IsFinite(v.x) && IsFinite(v.z))
                            flow = new Vector2(v.x, v.z);
                    }
                    buffer[rowOffset + ix] = flow;
                    float speed = flow.magnitude;
                    if (speed > maxSpeed) maxSpeed = speed;
                }
            }
        }

        private bool ValidateBindings(out FlowTextureLodInputData data)
        {
            data = null;
            if (input == null || !input.isActiveAndEnabled)
                return SetStopped("原生 FlowLodInput 未启用");
            if (input.Mode != LodInputMode.Texture || input.Data is not FlowTextureLodInputData textureData)
                return SetStopped("请将 FlowLodInput 的 Mode 设为 Texture");
            if (water == null || !water.isActiveAndEnabled)
                return SetStopped("未绑定或未启用 WaterRenderer");
            if (!water.FlowLod.Enabled)
                return SetStopped("请在 WaterRenderer 上开启 FlowLod");
            if (environment == null || !environment.isActiveAndEnabled)
                return SetStopped("未绑定或未启用 MarineEnvironment");

            data = textureData;
            return true;
        }

        private void EnsureTexture(int resolution)
        {
            int safeRes = Mathf.Clamp(resolution, 16, 256);
            if (flowTexture != null && allocatedResolution == safeRes)
                return;

            ReleaseTexture();
            flowTexture = new Texture2D(safeRes, safeRes, TextureFormat.RGFloat, false, true)
            {
                name = "RuntimeCurrentFlowMap",
                hideFlags = HideFlags.DontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            NativeArray<Vector2> raw = flowTexture.GetRawTextureData<Vector2>();
            for (int i = 0; i < raw.Length; i++) raw[i] = Vector2.zero;
            flowTexture.Apply(false, false);
            allocatedResolution = safeRes;
            hasUploadedOnce = false;
        }

        private void ConfigureInput(FlowTextureLodInputData data)
        {
            // 必须使用 Additive：Crest Alpha 混合会按 saturate(length(source)) 衰减慢速海流。
            input.Blend = LodInputBlend.Additive;
            input.FeatherWidth = edgeFeatherWidth;
            input.Weight = visualSpeedScale;
            data.NegativeValues = true;
            data.Multiplier = Vector4.one;
            if (data.Texture != flowTexture)
                data.Texture = flowTexture;
        }

        private bool UpdateFootprintIfNeeded(out Vector3 snappedCenter)
        {
            float seaLevel = water != null ? water.SeaLevel : 0f;
            if (!manageTransformFootprint)
            {
                snappedCenter = transform.position;
                return false;
            }

            Vector3 targetPos = followTargetEnabled && followTarget != null
                ? followTarget.position
                : transform.position;
            snappedCenter = ComputeSnappedPosition(targetPos, seaLevel, coverageMeters, textureResolution);

            bool moved = !hasUploadedOnce || (snappedCenter - lastSnappedCenter).sqrMagnitude > 1e-6f;
            transform.SetPositionAndRotation(snappedCenter, Quaternion.identity);
            Vector3 desiredScale = new Vector3(coverageMeters, 1f, coverageMeters);
            if ((transform.localScale - desiredScale).sqrMagnitude > 1e-6f)
                transform.localScale = desiredScale;
            lastSnappedCenter = snappedCenter;
            return moved;
        }

        private void UploadFlow(Vector3 center, float simTime)
        {
            if (flowTexture == null) return;
            Vector2 centerXZ = new Vector2(center.x, center.z);
            Vector2 sizeXZ = new Vector2(transform.lossyScale.x, transform.lossyScale.z);
            NativeArray<Vector2> raw = flowTexture.GetRawTextureData<Vector2>();
            SampleCurrentToBuffer(environment, centerXZ, sizeXZ, allocatedResolution,
                center.y, simTime, raw, out float maxSpeed);
            flowTexture.Apply(false, false);

            Vector3 centerVel = environment.SampleCurrent(center, simTime);
            centerFlowVelocity = new Vector2(centerVel.x, centerVel.z);
            maxSampledSpeed = maxSpeed;
            uploadCount++;
            hasUploadedOnce = true;
            status = "同步中：Crest FlowLod 与泡沫平流已驱动";
        }

        private void CacheInput()
        {
            if (input == null) input = GetComponent<FlowLodInput>();
        }

        private bool SetStopped(string message, bool detachTexture = false)
        {
            status = message;
            centerFlowVelocity = Vector2.zero;
            maxSampledSpeed = 0f;
            if (input != null)
            {
                input.Weight = 0f;
                if (detachTexture && input.Data is FlowTextureLodInputData data && ReferenceEquals(data.Texture, flowTexture))
                    data.Texture = null;
            }
            return false;
        }

        private void OnDisable()
        {
            SetStopped("已关闭：停止向 Crest 写入海流", detachTexture: true);
        }

        private void OnDestroy()
        {
            SetStopped("已销毁：清理运行时 Flow 纹理", detachTexture: true);
            ReleaseTexture();
        }

        private void ReleaseTexture()
        {
            if (flowTexture == null) return;
            if (Application.isPlaying)
                Destroy(flowTexture);
            else
                DestroyImmediate(flowTexture);
            flowTexture = null;
            allocatedResolution = 0;
        }

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        private static float FiniteOr(float v, float fallback) => IsFinite(v) ? v : fallback;
        private static float NonnegativeFinite(float v) => IsFinite(v) ? Mathf.Max(0f, v) : 0f;
    }
}
