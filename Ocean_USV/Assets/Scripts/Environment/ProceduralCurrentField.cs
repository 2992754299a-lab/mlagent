using System;
using System.Collections.Generic;
using UnityEngine;

namespace USV.Simulation
{
    /// <summary>
    /// 面向 RL 泛化训练的可叠加程序化海流场（L1 时变全局流 + L2 无散度空间非均匀流）。
    /// 支持 Arena 局部坐标隔离、确定性随机化与纯 CPU 零延迟查询。
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("USV/程序化海流场 (Procedural Current Field)")]
    public sealed class ProceduralCurrentField : MonoBehaviour, ICurrentField
    {
        [Serializable]
        public struct TidalCurrentConfig
        {
            [InspectorName("启用潮汐周期流")]
            public bool enabled;
            [Min(0f), InspectorName("潮汐振幅 (m/s)")]
            public float amplitudeMps;
            [InspectorName("潮汐流向 (°)")]
            [Tooltip("0° 为 +Z，90° 为 +X；振幅按 sin 相位正负往复。")]
            public float headingDegrees;
            [Min(1f), InspectorName("周期 (s)")]
            public float periodSeconds;
            [InspectorName("初相位 (rad)")]
            public float phaseRadians;

            public static TidalCurrentConfig Default => new TidalCurrentConfig
            {
                enabled = false,
                amplitudeMps = 0.3f,
                headingDegrees = 90f,
                periodSeconds = 60f,
                phaseRadians = 0f
            };
        }

        [Serializable]
        public struct OuDriftConfig
        {
            [InspectorName("启用 OU 慢变漂移")]
            public bool enabled;
            [Min(0.1f), InspectorName("流速时间常数 τ_v (s)")]
            public float speedTauSeconds;
            [Min(0f), InspectorName("流速稳态标准差 σ_v (m/s)")]
            public float speedSigmaMps;
            [Min(0f), InspectorName("流速漂移限幅 (m/s)")]
            public float maxSpeedDeltaMps;
            [Min(0.1f), InspectorName("流向时间常数 τ_β (s)")]
            public float headingTauSeconds;
            [Min(0f), InspectorName("流向稳态标准差 σ_β (°)")]
            public float headingSigmaDegrees;
            [Min(0f), InspectorName("流向漂移限幅 (°)")]
            public float maxHeadingDeltaDegrees;

            public static OuDriftConfig Default => new OuDriftConfig
            {
                enabled = false,
                speedTauSeconds = 20f,
                speedSigmaMps = 0.15f,
                maxSpeedDeltaMps = 0.5f,
                headingTauSeconds = 30f,
                headingSigmaDegrees = 15f,
                maxHeadingDeltaDegrees = 45f
            };
        }

        [Serializable]
        public struct ShearFlowConfig
        {
            public enum Profile
            {
                [InspectorName("双曲正切剪切 (Tanh)")] Tanh = 0,
                [InspectorName("高斯急流带 (Gaussian Jet)")] GaussianJet = 1,
                [InspectorName("正弦交替剪切 (Sinusoidal)")] Sinusoidal = 2
            }

            [InspectorName("启用剪切流")]
            public bool enabled;
            [InspectorName("剖面类型")]
            public Profile profile;
            [InspectorName("峰值流速 (m/s)")]
            public float peakSpeedMps;
            [InspectorName("剪切流向 (°)")]
            [Tooltip("沿流向的切向方向，0° 为 +Z，90° 为 +X。")]
            public float headingDegrees;
            [Min(0.1f), InspectorName("剪切特征宽度 (m)")]
            public float widthMeters;
            [InspectorName("中心偏移 (Local X, Z)")]
            public Vector2 originOffsetXZ;
            [InspectorName("横向缓慢迁移速度 (m/s)")]
            public float lateralDriftSpeedMps;

            public static ShearFlowConfig Default => new ShearFlowConfig
            {
                enabled = false,
                profile = Profile.Tanh,
                peakSpeedMps = 0.8f,
                headingDegrees = 90f,
                widthMeters = 2f,
                originOffsetXZ = Vector2.zero,
                lateralDriftSpeedMps = 0f
            };
        }

        [Serializable]
        public struct VortexSpec
        {
            [InspectorName("启用此涡旋")]
            public bool enabled;
            [InspectorName("涡心位置 (Local X, Z)")]
            public Vector2 centerXZ;
            [Min(0.1f), InspectorName("核心半径 R (m)")]
            [Tooltip("切向速度达到峰值处的半径。")]
            public float coreRadiusMeters;
            [InspectorName("峰值切向流速 (m/s)")]
            [Tooltip("正值表示从 +Y 俯视顺时针旋转（对应 Unity +Y 正偏航）。")]
            public float peakSpeedMps;
            [InspectorName("涡心平移速度 (m/s, X, Z)")]
            public Vector2 driftVelocityXZ;
        }

        [Serializable]
        public struct CurlNoiseConfig
        {
            [InspectorName("启用解析 2D Curl Noise")]
            public bool enabled;
            [Min(0f), InspectorName("湍流流速幅值 (m/s)")]
            public float amplitudeMps;
            [Min(0.5f), InspectorName("特征涡尺度 (m)")]
            public float spatialScaleMeters;
            [Range(1, 3), InspectorName("倍频层数 (Octaves)")]
            public int octaves;
            [Min(0f), InspectorName("时间演化速率")]
            public float timeScale;
            [InspectorName("种子偏移")]
            public int seedOffset;

            public static CurlNoiseConfig Default => new CurlNoiseConfig
            {
                enabled = false,
                amplitudeMps = 0.4f,
                spatialScaleMeters = 12f,
                octaves = 2,
                timeScale = 0.05f,
                seedOffset = 0
            };
        }

        [Serializable]
        public struct CurrentRandomizationProfile
        {
            [Min(0f)] public float minBaseSpeedMps;
            [Min(0f)] public float maxBaseSpeedMps;
            public bool randomizeBaseHeading;

            public bool allowTidal;
            [Min(0f)] public float maxTidalAmplitudeMps;
            [Min(1f)] public float minTidalPeriodSeconds;
            [Min(1f)] public float maxTidalPeriodSeconds;

            public bool allowOuDrift;

            public bool allowShear;
            [Min(0f)] public float maxShearPeakSpeedMps;
            [Min(0.1f)] public float minShearWidthMeters;
            [Min(0.1f)] public float maxShearWidthMeters;

            public bool allowVortices;
            [Range(0, 8)] public int minVortexCount;
            [Range(0, 8)] public int maxVortexCount;
            [Min(1f)] public float arenaHalfExtentMeters;
            [Min(0.1f)] public float minVortexRadiusMeters;
            [Min(0.1f)] public float maxVortexRadiusMeters;
            [Min(0f)] public float maxVortexPeakSpeedMps;

            public bool allowCurlNoise;
            [Min(0f)] public float maxCurlAmplitudeMps;
            [Min(0.5f)] public float minCurlScaleMeters;
            [Min(0.5f)] public float maxCurlScaleMeters;

            public static CurrentRandomizationProfile Default => new CurrentRandomizationProfile
            {
                minBaseSpeedMps = 0f,
                maxBaseSpeedMps = 0.8f,
                randomizeBaseHeading = true,
                allowTidal = true,
                maxTidalAmplitudeMps = 0.3f,
                minTidalPeriodSeconds = 30f,
                maxTidalPeriodSeconds = 90f,
                allowOuDrift = true,
                allowShear = true,
                maxShearPeakSpeedMps = 0.6f,
                minShearWidthMeters = 1.5f,
                maxShearWidthMeters = 5f,
                allowVortices = true,
                minVortexCount = 1,
                maxVortexCount = 3,
                arenaHalfExtentMeters = 25f,
                minVortexRadiusMeters = 2f,
                maxVortexRadiusMeters = 6f,
                maxVortexPeakSpeedMps = 0.8f,
                allowCurlNoise = true,
                maxCurlAmplitudeMps = 0.4f,
                minCurlScaleMeters = 8f,
                maxCurlScaleMeters = 20f
            };
        }

        private const float LambOseenAlpha = 1.2564312086f;
        private static readonly float LambOseenNormFactor = 1f - Mathf.Exp(-LambOseenAlpha);

        [Header("坐标系与约束")]
        [InspectorName("使用局部坐标 (Arena 隔离)")]
        [Tooltip("开启后将世界位置先变换到本组件 Transform 局部 XZ 平面再计算 L2 空间流场，便于多训练场并行。")]
        public bool useLocalCoordinates = true;
        [InspectorName("随机种子")]
        public int randomSeed = 12345;
        [Min(0f), InspectorName("合流速度上限 (m/s，0 不限)")]
        public float maxTotalSpeedMps = 5f;
        [InspectorName("在 FixedUpdate 自动推进动态流态")]
        public bool autoStepInFixedUpdate = true;

        [Header("L1：全局时变流层")]
        public TidalCurrentConfig tidalCurrent = TidalCurrentConfig.Default;
        public OuDriftConfig ouDrift = OuDriftConfig.Default;

        [Header("L2：无散度空间非均匀流层 (∇·v = 0)")]
        public ShearFlowConfig shearFlow = ShearFlowConfig.Default;
        [InspectorName("Lamb-Oseen 涡旋列表")]
        public List<VortexSpec> vortices = new List<VortexSpec>();
        public CurlNoiseConfig curlNoise = CurlNoiseConfig.Default;

        [Header("调试可视化 (Scene Gizmos)")]
        [InspectorName("选中时绘制流场箭头")]
        public bool showGizmos = true;
        [Min(2f), InspectorName("Gizmos 范围半径 (m)")]
        public float gizmoGridExtent = 12f;
        [Min(0.5f), InspectorName("Gizmos 网格间距 (m)")]
        public float gizmoGridStep = 2f;
        [Min(0.1f), InspectorName("Gizmos 箭头缩放")]
        public float gizmoArrowScale = 1.2f;

        [Header("运行记录（由脚本更新）")]
        [SerializeField, InspectorName("OU 当前流速漂移 (m/s)")]
        private float currentOuSpeedDeltaMps;
        [SerializeField, InspectorName("OU 当前流向漂移 (°)")]
        private float currentOuHeadingDeltaDegrees;

        public float CurrentOuSpeedDeltaMps => currentOuSpeedDeltaMps;
        public float CurrentOuHeadingDeltaDegrees => currentOuHeadingDeltaDegrees;

        private System.Random rng;
        private bool hasSpareGaussian;
        private float spareGaussian;

        private void OnEnable() => EnsureRng();

        private void OnValidate()
        {
            maxTotalSpeedMps = NonnegativeFinite(maxTotalSpeedMps);
            tidalCurrent.amplitudeMps = NonnegativeFinite(tidalCurrent.amplitudeMps);
            tidalCurrent.periodSeconds = Mathf.Max(1f, FiniteOr(tidalCurrent.periodSeconds, 60f));
            tidalCurrent.headingDegrees = FiniteOr(tidalCurrent.headingDegrees, 0f);
            tidalCurrent.phaseRadians = FiniteOr(tidalCurrent.phaseRadians, 0f);

            ouDrift.speedTauSeconds = Mathf.Max(0.1f, FiniteOr(ouDrift.speedTauSeconds, 20f));
            ouDrift.speedSigmaMps = NonnegativeFinite(ouDrift.speedSigmaMps);
            ouDrift.maxSpeedDeltaMps = NonnegativeFinite(ouDrift.maxSpeedDeltaMps);
            ouDrift.headingTauSeconds = Mathf.Max(0.1f, FiniteOr(ouDrift.headingTauSeconds, 30f));
            ouDrift.headingSigmaDegrees = NonnegativeFinite(ouDrift.headingSigmaDegrees);
            ouDrift.maxHeadingDeltaDegrees = NonnegativeFinite(ouDrift.maxHeadingDeltaDegrees);

            shearFlow.peakSpeedMps = FiniteOr(shearFlow.peakSpeedMps, 0f);
            shearFlow.headingDegrees = FiniteOr(shearFlow.headingDegrees, 90f);
            shearFlow.widthMeters = Mathf.Max(0.1f, FiniteOr(shearFlow.widthMeters, 2f));
            shearFlow.lateralDriftSpeedMps = FiniteOr(shearFlow.lateralDriftSpeedMps, 0f);

            curlNoise.amplitudeMps = NonnegativeFinite(curlNoise.amplitudeMps);
            curlNoise.spatialScaleMeters = Mathf.Max(0.5f, FiniteOr(curlNoise.spatialScaleMeters, 12f));
            curlNoise.octaves = Mathf.Clamp(curlNoise.octaves, 1, 3);
            curlNoise.timeScale = NonnegativeFinite(curlNoise.timeScale);

            if (vortices != null)
            {
                for (int i = 0; i < vortices.Count; i++)
                {
                    VortexSpec spec = vortices[i];
                    spec.coreRadiusMeters = Mathf.Max(0.1f, FiniteOr(spec.coreRadiusMeters, 2.5f));
                    spec.peakSpeedMps = FiniteOr(spec.peakSpeedMps, 0f);
                    vortices[i] = spec;
                }
            }
        }

        private void FixedUpdate()
        {
            if (autoStepInFixedUpdate)
                StepDynamicState(Time.fixedDeltaTime);
        }

        /// <summary>重置 OU 动态漂移状态并以指定或当前种子重设随机数发生器。</summary>
        public void ResetDynamicState(int? newSeed = null)
        {
            if (newSeed.HasValue) randomSeed = newSeed.Value;
            rng = new System.Random(randomSeed);
            hasSpareGaussian = false;
            spareGaussian = 0f;
            currentOuSpeedDeltaMps = 0f;
            currentOuHeadingDeltaDegrees = 0f;
        }

        /// <summary>推进一帧 OU 慢变过程（在非 FixedUpdate 或自动化验证中可显式调用）。</summary>
        public void StepDynamicState(float deltaTime)
        {
            if (!ouDrift.enabled || !IsFinite(deltaTime) || deltaTime <= 0f)
                return;

            EnsureRng();
            currentOuSpeedDeltaMps = StepOuScalar(
                currentOuSpeedDeltaMps,
                deltaTime,
                Mathf.Max(0.1f, FiniteOr(ouDrift.speedTauSeconds, 20f)),
                NonnegativeFinite(ouDrift.speedSigmaMps),
                NonnegativeFinite(ouDrift.maxSpeedDeltaMps));

            currentOuHeadingDeltaDegrees = StepOuScalar(
                currentOuHeadingDeltaDegrees,
                deltaTime,
                Mathf.Max(0.1f, FiniteOr(ouDrift.headingTauSeconds, 30f)),
                NonnegativeFinite(ouDrift.headingSigmaDegrees),
                NonnegativeFinite(ouDrift.maxHeadingDeltaDegrees));
        }

        /// <summary>仅采样本组件自身产生的 L1+L2 流场（不含外部基础流）。</summary>
        public Vector3 SampleCurrent(Vector3 worldPosition, float time)
        {
            return SampleTotalCurrent(worldPosition, time, 0f, 0f);
        }

        /// <summary>叠加基础均匀流、L1 时变流与 L2 空间非均匀流，返回世界坐标水平速度 (m/s)。</summary>
        public Vector3 SampleTotalCurrent(Vector3 worldPosition, float time, float baseSpeedMps, float baseHeadingDegrees)
        {
            if (!IsFinite(time)) time = 0f;

            // L1: 基础流 + OU 慢变漂移（在世界航向坐标系中合成）
            float speed = NonnegativeFinite(baseSpeedMps);
            float heading = FiniteOr(baseHeadingDegrees, 0f);
            if (ouDrift.enabled)
            {
                speed = Mathf.Max(0f, speed + currentOuSpeedDeltaMps);
                heading += currentOuHeadingDeltaDegrees;
            }
            Vector3 worldVelocity = HeadingToVector(heading) * speed;

            // L1: 潮汐周期流
            if (tidalCurrent.enabled && tidalCurrent.amplitudeMps > 0f)
            {
                float period = Mathf.Max(1f, FiniteOr(tidalCurrent.periodSeconds, 60f));
                float omega = (2f * Mathf.PI) / period;
                float phase = FiniteOr(tidalCurrent.phaseRadians, 0f);
                float tidalMag = NonnegativeFinite(tidalCurrent.amplitudeMps) * Mathf.Sin(omega * time + phase);
                worldVelocity += HeadingToVector(FiniteOr(tidalCurrent.headingDegrees, 0f)) * tidalMag;
            }

            // L2: 在局部 XZ（或世界 XZ）中求无散度空间流场，再旋转回世界坐标
            Vector2 evalXZ = WorldToEvalXZ(worldPosition);
            Vector2 localL2 = Vector2.zero;

            if (shearFlow.enabled)
                localL2 += EvaluateShearFlow(evalXZ, time, shearFlow);

            if (vortices != null && vortices.Count > 0)
            {
                for (int i = 0; i < vortices.Count; i++)
                {
                    VortexSpec spec = vortices[i];
                    if (spec.enabled)
                        localL2 += EvaluateLambOseenVortex(evalXZ, time, spec);
                }
            }

            if (curlNoise.enabled && curlNoise.amplitudeMps > 0f)
                localL2 += EvaluateCurlNoise(evalXZ, time, curlNoise, randomSeed);

            worldVelocity += EvalVectorToWorld(localL2);
            worldVelocity.y = 0f;

            if (!IsFinite(worldVelocity)) return Vector3.zero;
            if (maxTotalSpeedMps > 0f)
            {
                float sqrMag = worldVelocity.sqrMagnitude;
                float maxSq = maxTotalSpeedMps * maxTotalSpeedMps;
                if (sqrMag > maxSq)
                    worldVelocity *= maxTotalSpeedMps / Mathf.Sqrt(sqrMag);
            }
            return worldVelocity;
        }

        /// <summary>面向 RL Episode Reset 的确定性域随机化接口。</summary>
        public void Randomize(
            int seed,
            CurrentRandomizationProfile profile,
            out float sampledBaseSpeedMps,
            out float sampledBaseHeadingDegrees)
        {
            ResetDynamicState(seed);

            float minSpeed = NonnegativeFinite(profile.minBaseSpeedMps);
            float maxSpeed = Mathf.Max(minSpeed, NonnegativeFinite(profile.maxBaseSpeedMps));
            sampledBaseSpeedMps = NextRange(minSpeed, maxSpeed);
            sampledBaseHeadingDegrees = profile.randomizeBaseHeading ? NextRange(0f, 360f) : 0f;

            if (profile.allowTidal)
            {
                tidalCurrent.enabled = true;
                tidalCurrent.amplitudeMps = NextRange(0f, NonnegativeFinite(profile.maxTidalAmplitudeMps));
                tidalCurrent.headingDegrees = NextRange(0f, 360f);
                float minP = Mathf.Max(1f, FiniteOr(profile.minTidalPeriodSeconds, 30f));
                float maxP = Mathf.Max(minP, FiniteOr(profile.maxTidalPeriodSeconds, 90f));
                tidalCurrent.periodSeconds = NextRange(minP, maxP);
                tidalCurrent.phaseRadians = NextRange(0f, 2f * Mathf.PI);
            }
            else
            {
                tidalCurrent.enabled = false;
            }

            ouDrift.enabled = profile.allowOuDrift;

            if (profile.allowShear)
            {
                shearFlow.enabled = true;
                shearFlow.profile = (ShearFlowConfig.Profile)rng.Next(0, 3);
                float maxPeak = NonnegativeFinite(profile.maxShearPeakSpeedMps);
                shearFlow.peakSpeedMps = NextRange(-maxPeak, maxPeak);
                shearFlow.headingDegrees = NextRange(0f, 360f);
                float minW = Mathf.Max(0.1f, FiniteOr(profile.minShearWidthMeters, 1.5f));
                float maxW = Mathf.Max(minW, FiniteOr(profile.maxShearWidthMeters, 5f));
                shearFlow.widthMeters = NextRange(minW, maxW);
                float extent = Mathf.Max(1f, FiniteOr(profile.arenaHalfExtentMeters, 25f));
                shearFlow.originOffsetXZ = new Vector2(NextRange(-extent * 0.5f, extent * 0.5f), NextRange(-extent * 0.5f, extent * 0.5f));
            }
            else
            {
                shearFlow.enabled = false;
            }

            if (vortices == null) vortices = new List<VortexSpec>();
            vortices.Clear();
            if (profile.allowVortices)
            {
                int minV = Mathf.Clamp(profile.minVortexCount, 0, 8);
                int maxV = Mathf.Clamp(profile.maxVortexCount, minV, 8);
                int count = rng.Next(minV, maxV + 1);
                float extent = Mathf.Max(1f, FiniteOr(profile.arenaHalfExtentMeters, 25f));
                float minR = Mathf.Max(0.1f, FiniteOr(profile.minVortexRadiusMeters, 2f));
                float maxR = Mathf.Max(minR, FiniteOr(profile.maxVortexRadiusMeters, 6f));
                float maxVSpeed = NonnegativeFinite(profile.maxVortexPeakSpeedMps);
                for (int i = 0; i < count; i++)
                {
                    float sign = rng.NextDouble() < 0.5 ? -1f : 1f;
                    vortices.Add(new VortexSpec
                    {
                        enabled = true,
                        centerXZ = new Vector2(NextRange(-extent, extent), NextRange(-extent, extent)),
                        coreRadiusMeters = NextRange(minR, maxR),
                        peakSpeedMps = sign * NextRange(0.1f * maxVSpeed, maxVSpeed),
                        driftVelocityXZ = Vector2.zero
                    });
                }
            }

            if (profile.allowCurlNoise)
            {
                curlNoise.enabled = true;
                curlNoise.amplitudeMps = NextRange(0f, NonnegativeFinite(profile.maxCurlAmplitudeMps));
                float minScale = Mathf.Max(0.5f, FiniteOr(profile.minCurlScaleMeters, 8f));
                float maxScale = Mathf.Max(minScale, FiniteOr(profile.maxCurlScaleMeters, 20f));
                curlNoise.spatialScaleMeters = NextRange(minScale, maxScale);
                curlNoise.seedOffset = rng.Next(0, 100000);
            }
            else
            {
                curlNoise.enabled = false;
            }
        }

        private Vector2 WorldToEvalXZ(Vector3 worldPosition)
        {
            if (!useLocalCoordinates)
                return new Vector2(worldPosition.x, worldPosition.z);

            Vector3 local = transform.InverseTransformPoint(worldPosition);
            return new Vector2(local.x, local.z);
        }

        private Vector3 EvalVectorToWorld(Vector2 evalXZ)
        {
            Vector3 v = new Vector3(evalXZ.x, 0f, evalXZ.y);
            if (!useLocalCoordinates) return v;

            // 只保留水平旋转，避免缩放影响流速物理量纲
            Vector3 worldDir = transform.rotation * v;
            worldDir.y = 0f;
            return worldDir;
        }

        private static Vector2 EvaluateShearFlow(Vector2 posXZ, float time, ShearFlowConfig config)
        {
            float peak = FiniteOr(config.peakSpeedMps, 0f);
            if (Mathf.Abs(peak) < 1e-7f) return Vector2.zero;

            float rad = FiniteOr(config.headingDegrees, 0f) * Mathf.Deg2Rad;
            float tx = Mathf.Sin(rad);
            float tz = Mathf.Cos(rad);
            // 正交法向 n_hat = (cos, -sin)
            float nx = tz;
            float nz = -tx;

            float dx = posXZ.x - config.originOffsetXZ.x;
            float dz = posXZ.y - config.originOffsetXZ.y;
            float s = dx * nx + dz * nz - FiniteOr(config.lateralDriftSpeedMps, 0f) * time;
            float width = Mathf.Max(0.1f, FiniteOr(config.widthMeters, 2f));

            float speed;
            switch (config.profile)
            {
                case ShearFlowConfig.Profile.Tanh:
                    speed = peak * (float)Math.Tanh(s / width);
                    break;
                case ShearFlowConfig.Profile.GaussianJet:
                {
                    float u = s / width;
                    speed = peak * Mathf.Exp(-0.5f * u * u);
                    break;
                }
                case ShearFlowConfig.Profile.Sinusoidal:
                    speed = peak * Mathf.Sin(2f * Mathf.PI * s / width);
                    break;
                default:
                    speed = 0f;
                    break;
            }
            return new Vector2(tx * speed, tz * speed);
        }

        private static Vector2 EvaluateLambOseenVortex(Vector2 posXZ, float time, VortexSpec spec)
        {
            float peak = FiniteOr(spec.peakSpeedMps, 0f);
            if (Mathf.Abs(peak) < 1e-7f) return Vector2.zero;

            Vector2 center = spec.centerXZ + spec.driftVelocityXZ * time;
            float dx = posXZ.x - center.x;
            float dz = posXZ.y - center.y;
            float r2 = dx * dx + dz * dz;
            if (r2 < 1e-10f) return Vector2.zero;

            float r = Mathf.Sqrt(r2);
            float radius = Mathf.Max(0.1f, FiniteOr(spec.coreRadiusMeters, 2.5f));
            float u = r / radius;
            float vTheta = peak * (radius / r) * (1f - Mathf.Exp(-LambOseenAlpha * u * u)) / LambOseenNormFactor;

            // 正 peak 表示从 +Y 俯视顺时针旋转：e_theta = (dz / r, -dx / r)
            return new Vector2((dz / r) * vTheta, (-dx / r) * vTheta);
        }

        /// <summary>
        /// 解析 2D 五次平滑梯度噪声流函数 ψ 的旋度 (∂ψ/∂z, -∂ψ/∂x)。
        /// 空间导数由解析公式直接给出，无差分误差且严格满足 ∇·v ≡ 0。
        /// </summary>
        private static Vector2 EvaluateCurlNoise(Vector2 posXZ, float time, CurlNoiseConfig config, int baseSeed)
        {
            float amp = NonnegativeFinite(config.amplitudeMps);
            if (amp <= 0f) return Vector2.zero;

            float scale = Mathf.Max(0.5f, FiniteOr(config.spatialScaleMeters, 12f));
            int octaves = Mathf.Clamp(config.octaves, 1, 3);
            float timeScale = NonnegativeFinite(config.timeScale);
            int seed = baseSeed ^ (config.seedOffset * 73856093);

            float pxBase = posXZ.x / scale;
            float pzBase = posXZ.y / scale;

            float sumVx = 0f;
            float sumVz = 0f;
            float weightSum = 0f;
            float octaveWeight = 1f;
            float freq = 1f;

            for (int o = 0; o < octaves; o++)
            {
                EvaluateQuinticGradientDerivatives(
                    pxBase * freq + o * 17.31f,
                    pzBase * freq - o * 11.73f,
                    time * timeScale,
                    seed + o * 19349663,
                    out float dPsiDx,
                    out float dPsiDz);

                // ψ_o = (scale / freq) * octaveWeight * noise => ∇ψ_o 的速度幅值与 octaveWeight 成正比
                sumVx += octaveWeight * dPsiDz;
                sumVz -= octaveWeight * dPsiDx;
                weightSum += octaveWeight;
                octaveWeight *= 0.5f;
                freq *= 2f;
            }

            if (weightSum <= 0f) return Vector2.zero;
            float gain = amp / weightSum;
            return new Vector2(sumVx * gain, sumVz * gain);
        }

        private static void EvaluateQuinticGradientDerivatives(
            float px, float pz, float scaledTime, int seed,
            out float dPsiDx, out float dPsiDz)
        {
            int ix0 = Mathf.FloorToInt(px);
            int iz0 = Mathf.FloorToInt(pz);
            int ix1 = ix0 + 1;
            int iz1 = iz0 + 1;

            float fx = px - ix0;
            float fz = pz - iz0;
            float fx1 = fx - 1f;
            float fz1 = fz - 1f;

            float ux = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f);
            float uz = fz * fz * fz * (fz * (fz * 6f - 15f) + 10f);
            float dux = 30f * fx * fx * fx1 * fx1;
            float duz = 30f * fz * fz * fz1 * fz1;

            LatticeGradient(ix0, iz0, scaledTime, seed, out float g00x, out float g00z);
            LatticeGradient(ix1, iz0, scaledTime, seed, out float g10x, out float g10z);
            LatticeGradient(ix0, iz1, scaledTime, seed, out float g01x, out float g01z);
            LatticeGradient(ix1, iz1, scaledTime, seed, out float g11x, out float g11z);

            float n00 = g00x * fx + g00z * fz;
            float n10 = g10x * fx1 + g10z * fz;
            float n01 = g01x * fx + g01z * fz1;
            float n11 = g11x * fx1 + g11z * fz1;

            float psi0 = n00 + ux * (n10 - n00);
            float psi1 = n01 + ux * (n11 - n01);

            float dPsi0Dx = g00x + ux * (g10x - g00x) + dux * (n10 - n00);
            float dPsi1Dx = g01x + ux * (g11x - g01x) + dux * (n11 - n01);
            dPsiDx = dPsi0Dx + uz * (dPsi1Dx - dPsi0Dx);

            float dPsi0Dz = g00z + ux * (g10z - g00z);
            float dPsi1Dz = g01z + ux * (g11z - g01z);
            dPsiDz = dPsi0Dz + uz * (dPsi1Dz - dPsi0Dz) + duz * (psi1 - psi0);
        }

        private static void LatticeGradient(int ix, int iz, float scaledTime, int seed, out float gx, out float gz)
        {
            uint h = Hash2D(ix, iz, seed);
            float baseAngle = (h & 0xFFFFu) * (2f * Mathf.PI / 65536f);
            float spinRate = (((h >> 16) & 0xFFFFu) * (1f / 65535f) * 2f - 1f) * (2f * Mathf.PI);
            float angle = baseAngle + spinRate * scaledTime;
            gx = Mathf.Cos(angle);
            gz = Mathf.Sin(angle);
        }

        private static uint Hash2D(int x, int z, int seed)
        {
            unchecked
            {
                uint h = (uint)seed;
                h ^= (uint)x * 0x27d4eb2du;
                h = (h << 13) | (h >> 19);
                h ^= (uint)z * 0x165667b1u;
                h ^= h >> 16;
                h *= 0x85ebca6bu;
                h ^= h >> 13;
                h *= 0xc2b2ae35u;
                h ^= h >> 16;
                return h;
            }
        }

        private float StepOuScalar(float current, float dt, float tau, float sigma, float maxAbs)
        {
            float decay = Mathf.Exp(-dt / tau);
            float diffusionScale = sigma * Mathf.Sqrt(Mathf.Max(0f, 1f - decay * decay));
            float next = decay * current + diffusionScale * NextGaussian();
            return maxAbs > 0f ? Mathf.Clamp(next, -maxAbs, maxAbs) : next;
        }

        private float NextGaussian()
        {
            EnsureRng();
            if (hasSpareGaussian)
            {
                hasSpareGaussian = false;
                return spareGaussian;
            }

            double u1;
            do
            {
                u1 = rng.NextDouble();
            } while (u1 <= 1e-12);
            double u2 = rng.NextDouble();

            double mag = Math.Sqrt(-2.0 * Math.Log(u1));
            double z0 = mag * Math.Cos(2.0 * Math.PI * u2);
            double z1 = mag * Math.Sin(2.0 * Math.PI * u2);
            spareGaussian = (float)z1;
            hasSpareGaussian = true;
            return (float)z0;
        }

        private float NextRange(float minInclusive, float maxInclusive)
        {
            EnsureRng();
            return minInclusive + (float)rng.NextDouble() * (maxInclusive - minInclusive);
        }

        private void EnsureRng()
        {
            if (rng == null)
                rng = new System.Random(randomSeed);
        }

        private static Vector3 HeadingToVector(float headingDegrees) =>
            Quaternion.Euler(0f, headingDegrees, 0f) * Vector3.forward;

        private static float NonnegativeFinite(float v) =>
            !float.IsNaN(v) && !float.IsInfinity(v) ? Mathf.Max(0f, v) : 0f;

        private static float FiniteOr(float v, float fallback) =>
            !float.IsNaN(v) && !float.IsInfinity(v) ? v : fallback;

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        private static bool IsFinite(Vector3 v) =>
            IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);

        private void OnDrawGizmosSelected()
        {
            if (!showGizmos) return;
            float extent = Mathf.Max(2f, gizmoGridExtent);
            float step = Mathf.Max(0.5f, gizmoGridStep);
            float time = Application.isPlaying ? Time.fixedTime : 0f;
            var marine = GetComponent<MarineEnvironment>();
            float baseSpeed = marine != null ? Mathf.Max(0f, marine.currentSpeedMps) : 0f;
            float baseHeading = marine != null ? marine.currentHeadingDegrees : 0f;
            Vector3 windDrift = marine != null ? marine.WindDriftVelocity : Vector3.zero;

            for (float x = -extent; x <= extent + 0.001f; x += step)
            {
                for (float z = -extent; z <= extent + 0.001f; z += step)
                {
                    Vector3 origin = useLocalCoordinates
                        ? transform.TransformPoint(new Vector3(x, 0f, z))
                        : new Vector3(x, 0f, z);
                    origin.y = transform.position.y;
                    Vector3 vel = SampleTotalCurrent(origin, time, baseSpeed, baseHeading) + windDrift;
                    float speed = vel.magnitude;
                    if (speed < 1e-4f) continue;

                    float t = Mathf.Clamp01(speed / 1.5f);
                    Gizmos.color = Color.Lerp(new Color(0.1f, 0.75f, 1f, 0.9f), new Color(1f, 0.35f, 0.1f, 0.95f), t);
                    Vector3 tip = origin + vel * gizmoArrowScale;
                    Gizmos.DrawLine(origin, tip);

                    Vector3 back = -vel.normalized * Mathf.Min(0.25f, speed * gizmoArrowScale * 0.3f);
                    Vector3 side = Vector3.Cross(Vector3.up, back) * 0.45f;
                    Gizmos.DrawLine(tip, tip + back + side);
                    Gizmos.DrawLine(tip, tip + back - side);
                }
            }
        }
    }
}
