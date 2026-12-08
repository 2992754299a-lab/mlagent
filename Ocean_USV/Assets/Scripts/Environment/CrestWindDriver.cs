using UnityEngine;

namespace USV.Simulation
{
    [RequireComponent(typeof(WindZone))]
    public sealed class CrestWindDriver : MonoBehaviour
    {
        [InspectorName("风源环境 (Marine Environment)")]
        [Tooltip("未指定时自动从同一物体获取 MarineEnvironment；独立风区物体可手动引用外部环境。")]
        public MarineEnvironment environment;

        private WindZone zone;

        private void Awake()
        {
            if (environment == null) environment = GetComponent<MarineEnvironment>();
            zone = GetComponent<WindZone>();
            zone.mode = WindZoneMode.Directional;
            ApplyWind();
        }

        private void Update() => ApplyWind();

        private void ApplyWind()
        {
            if (environment == null || zone == null) return;
            zone.windMain = Mathf.Max(0f, environment.windSpeedMps);
            transform.rotation = Quaternion.Euler(0f, environment.windHeadingDegrees, 0f);
        }
    }
}
