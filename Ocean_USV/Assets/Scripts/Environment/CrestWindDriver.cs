using UnityEngine;

namespace USV.Simulation
{
    [RequireComponent(typeof(MarineEnvironment), typeof(WindZone))]
    public sealed class CrestWindDriver : MonoBehaviour
    {
        private MarineEnvironment environment;
        private WindZone zone;

        private void Awake()
        {
            environment = GetComponent<MarineEnvironment>();
            zone = GetComponent<WindZone>();
            zone.mode = WindZoneMode.Directional;
            ApplyWind();
        }

        private void Update() => ApplyWind();

        private void ApplyWind()
        {
            zone.windMain = Mathf.Max(0, environment.windSpeedMps);
            transform.rotation = Quaternion.Euler(0, environment.windHeadingDegrees, 0);
        }
    }
}
