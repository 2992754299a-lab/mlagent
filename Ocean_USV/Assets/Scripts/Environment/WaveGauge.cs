using System;
using System.IO;
using UnityEngine;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    public sealed class WaveGauge : MonoBehaviour
    {
        public WaterRenderer water;
        public MarineEnvironment environment;
        public ShapeGerstner gerstner;
        [Min(0)] public float warmupSeconds = 10f;
        [Min(10)] public float recordSeconds = 180f;

        private readonly Vector3[] positions = new Vector3[1];
        private readonly float[] heights = new float[1];
        private StreamWriter writer;
        private double start;
        private string path;
        private int owner, samples;

        private void OnEnable()
        {
            if (!water || !environment || !gerstner)
            {
                Debug.LogError("WaveGauge needs Water Renderer, Marine Environment and Shape Gerstner.", this);
                enabled = false;
                return;
            }
            owner = GetEntityId().GetHashCode();
            positions[0] = transform.position;
            start = Time.timeAsDouble;
            samples = 0;
            path = Path.Combine(Application.persistentDataPath,
                "WaveGauge_" + Guid.NewGuid().ToString("N") + ".csv");
            writer = new StreamWriter(path);
            writer.WriteLine("read_time_s,height_m,wind_mps,heading_deg,gerstner_weight");
            Debug.Log("WaveGauge recording to " + path, this);
        }

        private void LateUpdate()
        {
            double t = Time.timeAsDouble - start - warmupSeconds;
            if (t >= 0 && (!water.isActiveAndEnabled ||
                water.AnimatedWavesLod.CollisionSource != CollisionSource.GPU ||
                !SystemInfo.supportsAsyncGPUReadback || !gerstner.isActiveAndEnabled ||
                gerstner.OverrideGlobalWindSpeed || gerstner.OverrideGlobalWindDirection ||
                !water.WindZone || water.WindZone.gameObject != environment.gameObject ||
                !Mathf.Approximately(water.WindSpeed, 3.6f * environment.windSpeedMps) ||
                Mathf.Abs(Mathf.DeltaAngle(water.WindDirection, 90f - environment.windHeadingDegrees)) > 0.1f))
            {
                Debug.LogError("WaveGauge stopped. Check GPU collision, Wind Zone binding, effective wind and Gerstner global wind overrides.", this);
                enabled = false;
                return;
            }
            if (t >= recordSeconds)
            {
                enabled = false;
                return;
            }
            var provider = water.CollisionProvider;
            if (provider == null) return;
            int status = provider.Query(owner, 0f, positions, heights, null, null,
                CollisionLayer.AfterAnimatedWaves);
            if (!provider.RetrieveSucceeded(status) || t < 0 || !float.IsFinite(heights[0])) return;
            writer.WriteLine(FormattableString.Invariant(
                $"{t:F6},{heights[0]:R},{environment.windSpeedMps:R},{environment.windHeadingDegrees:R},{gerstner.Weight:R}"));
            samples++;
        }

        private void OnDisable()
        {
            if (writer == null) return;
            writer.Dispose();
            writer = null;
            Debug.Log($"WaveGauge closed: {samples} samples. {path}", this);
            if (samples == 0)
                Debug.LogWarning("No valid wave samples. Check warmup time and After Animated Waves collision layer.", this);
        }
    }
}
