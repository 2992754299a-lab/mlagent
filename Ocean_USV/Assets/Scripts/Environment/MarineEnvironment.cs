using UnityEngine;

namespace USV.Simulation
{
    public sealed class MarineEnvironment : MonoBehaviour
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
    }
}
