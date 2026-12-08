using UnityEngine;

namespace USV.Simulation
{
    public sealed class MarineEnvironment : MonoBehaviour, ICurrentField
    {
        [Min(0)] public float windSpeedMps = 5f;
        [Tooltip("Direction the wind blows toward. 0 = +Z, 90 = +X.")]
        public float windHeadingDegrees;
        public Vector3 WindVelocity => Quaternion.Euler(0, windHeadingDegrees, 0)
            * Vector3.forward * Mathf.Max(0, windSpeedMps);

        [Min(0f), InspectorName("背景流速 (Current Speed, m/s)")]
        public float currentSpeedMps;
        [InspectorName("海流流向 (Current Heading, °)")]
        [Tooltip("水流流去的方向，世界坐标 0° 为 +Z，90° 为 +X。")]
        public float currentHeadingDegrees;
        public Vector3 CurrentVelocity => Quaternion.Euler(0f, currentHeadingDegrees, 0f)
            * Vector3.forward * Mathf.Max(0f, currentSpeedMps);

        [Header("程序化海流扩展（L1 时变 + L2 空间非均匀）")]
        [InspectorName("程序化海流场 (可选)")]
        [Tooltip("未显式指定时自动尝试读取同物体上的 ProceduralCurrentField。")]
        public ProceduralCurrentField proceduralCurrent;

        [Header("风生表层流（可选，默认关闭）")]
        [InspectorName("启用风生表层流 (Enable Wind Drift)")]
        [Tooltip("仅把风生平均漂流统一计入海流场；Crest 波面速度近似仅表示零均值波浪轨道运动，两者不重复叠加。")]
        public bool enableWindDrift;
        [Range(0f, 0.1f), InspectorName("风生流比例 (Wind Drift Factor)")]
        public float windDriftFactor = 0.025f;
        [Range(-90f, 90f), InspectorName("风生流偏角 (°, 正值右偏)")]
        public float windDriftAngleOffsetDegrees = 15f;

        public Vector3 WindDriftVelocity
        {
            get
            {
                if (!enableWindDrift || !Finite(windSpeedMps) || windSpeedMps <= 0f)
                    return Vector3.zero;
                float factor = Finite(windDriftFactor) ? Mathf.Clamp(windDriftFactor, 0f, 0.1f) : 0f;
                float offset = Finite(windDriftAngleOffsetDegrees) ? windDriftAngleOffsetDegrees : 0f;
                return Quaternion.Euler(0f, offset, 0f) * (WindVelocity * factor);
            }
        }

        public ProceduralCurrentField ActiveProceduralField
        {
            get
            {
                ProceduralCurrentField field = proceduralCurrent != null
                    ? proceduralCurrent
                    : GetComponent<ProceduralCurrentField>();
                return field != null && field.isActiveAndEnabled ? field : null;
            }
        }

        /// <summary>查询世界坐标与时刻处的总平均水平海流速度 (m/s)，不含 Crest 波浪轨道速度。</summary>
        public Vector3 SampleCurrent(Vector3 worldPosition, float time)
        {
            ProceduralCurrentField field = ActiveProceduralField;
            Vector3 velocity = field != null
                ? field.SampleTotalCurrent(worldPosition, time, Mathf.Max(0f, currentSpeedMps), currentHeadingDegrees) + WindDriftVelocity
                : CurrentVelocity + WindDriftVelocity;

            if (field != null && field.maxTotalSpeedMps > 0f)
            {
                float sqrMag = velocity.sqrMagnitude;
                float maxSq = field.maxTotalSpeedMps * field.maxTotalSpeedMps;
                if (sqrMag > maxSq)
                    velocity *= field.maxTotalSpeedMps / Mathf.Sqrt(sqrMag);
            }
            velocity.y = 0f;
            return Finite(velocity.x) && Finite(velocity.z) ? velocity : Vector3.zero;
        }

        public Vector3 SampleCurrent(Vector3 worldPosition) => SampleCurrent(worldPosition, Time.fixedTime);

        public void StepDynamicState(float deltaTime)
        {
            ProceduralCurrentField field = ActiveProceduralField;
            if (field != null)
                field.StepDynamicState(deltaTime);
        }

        public void RandomizeCurrent(int seed, ProceduralCurrentField.CurrentRandomizationProfile profile)
        {
            ProceduralCurrentField field = ActiveProceduralField;
            if (field == null) return;
            field.Randomize(seed, profile, out float sampledSpeed, out float sampledHeading);
            currentSpeedMps = sampledSpeed;
            currentHeadingDegrees = sampledHeading;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
