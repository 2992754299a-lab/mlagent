using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USV.Simulation
{
    public readonly struct RadarRaySample
    {
        public readonly Vector3 Direction, EndPoint;
        public readonly float Distance, NormalizedDistance;
        public readonly RadarCategory Category;
        // An invalid return provides no evidence of free water.
        public readonly bool Valid;
        public bool Hit => Valid && Category != RadarCategory.None;

        public RadarRaySample(Vector3 direction, Vector3 endPoint, float distance, float range,
            RadarCategory category, bool valid)
        {
            Direction = direction;
            EndPoint = endPoint;
            Distance = distance;
            NormalizedDistance = distance / range;
            Category = category;
            Valid = valid;
        }
    }

    [DisallowMultipleComponent]
    public sealed class VesselLidar : MonoBehaviour
    {
        [InspectorName("水平稳定 (Stabilize Horizon)")] public bool stabilizeHorizon = true;
        [Range(1, 1440)] public int rayCount = 180;
        [Range(1, 360)] public int sectorCount = 36;
        [Min(0.01f)] public float maxRange = 50f;
        [Min(0.001f)] public float scanIntervalSeconds = 0.1f;
        [Min(0f)] public float castRadius;
        public LayerMask detectionMask = Physics.DefaultRaycastLayers;
        public bool enableNoise;
        [Min(0f)] public float rangeNoiseMeters = 0.1f;
        [Range(0f, 1f)] public float dropoutProbability = 0.02f;
        public int seed = 1;

        [SerializeField, InspectorName("最近距离 (m，无命中为 -1)")] private float nearestDistance = -1f;
        [SerializeField, InspectorName("最近方位 (°，右舷为正)")] private float nearestBearing;
        public Vector3 ScanOrigin { get; private set; }
        public double ScanTime { get; private set; }
        public bool HasScan { get; private set; }
        public IReadOnlyList<RadarRaySample> Samples => samples;
        public IReadOnlyList<float> SectorDistances => sectors;
        public IReadOnlyList<bool> SectorHits => sectorHits;

        private RadarRaySample[] samples = Array.Empty<RadarRaySample>();
        private float[] sectors = Array.Empty<float>();
        private bool[] sectorHits = Array.Empty<bool>();
        private RaycastHit[] hits = new RaycastHit[16];
        private Transform ownRoot;
        private System.Random random;
        private double nextScan;
        private int waterMask, islandLayer;

        private void OnEnable()
        {
            var body = GetComponentInParent<Rigidbody>();
            ownRoot = body != null ? body.transform : transform;
            waterMask = LayerMask.GetMask("Water");
            islandLayer = LayerMask.NameToLayer("Island");
            ResetScan(seed);
        }

        public void ResetScan(int episodeSeed)
        {
            random = new System.Random(episodeSeed);
            HasScan = false;
            nextScan = double.NegativeInfinity;
            nearestDistance = -1f;
            nearestBearing = 0f;
            Array.Clear(samples, 0, samples.Length);
            Array.Fill(sectors, 1f);
            Array.Clear(sectorHits, 0, sectorHits.Length);
        }

        private void FixedUpdate()
        {
            if (Time.fixedTimeAsDouble + 1e-6 >= nextScan) ScanNow();
        }

        public void ScanNow()
        {
            if (!isActiveAndEnabled) return;
            int count = Mathf.Clamp(rayCount, 1, 1440);
            int bins = Mathf.Clamp(sectorCount, 1, Mathf.Min(count, 360));
            float range = Mathf.Max(0.01f, maxRange);
            if (samples.Length != count) samples = new RadarRaySample[count];
            if (sectors.Length != bins)
            {
                sectors = new float[bins];
                sectorHits = new bool[bins];
            }
            Array.Fill(sectors, 1f);
            Array.Clear(sectorHits, 0, bins);
            nearestDistance = -1f;
            nearestBearing = 0f;
            ScanOrigin = transform.position;
            ScanTime = Time.fixedTimeAsDouble;
            nextScan = ScanTime + Mathf.Max(0.001f, scanIntervalSeconds);
            Quaternion rotation = stabilizeHorizon
                ? Quaternion.Euler(0f, transform.eulerAngles.y, 0f) : transform.rotation;
            var scene = gameObject.scene.GetPhysicsScene();
            int mask = detectionMask.value & ~waterMask;
            for (int i = 0; i < count; i++)
            {
                float bearing = i * (360f / count);
                Vector3 direction = rotation * (Quaternion.Euler(0f, bearing, 0f) * Vector3.forward);
                bool valid = !enableNoise || random.NextDouble() >= dropoutProbability;
                float distance = range;
                RadarCategory category = RadarCategory.None;
                Vector3 end = ScanOrigin + direction * range;
                if (valid && TryNearest(scene, direction, range, mask, out RaycastHit hit))
                {
                    distance = hit.distance;
                    category = Classify(hit.collider);
                    float error = enableNoise ? ((float)random.NextDouble() * 2f - 1f) * rangeNoiseMeters : 0f;
                    distance = Mathf.Clamp(distance + error, 0f, range);
                    end = hit.point + direction * (distance - hit.distance);
                    // Sector 0 is centred on the bow. Indices increase toward starboard.
                    int sector = Mathf.FloorToInt((float)i * bins / count + 0.5f) % bins;
                    sectors[sector] = Mathf.Min(sectors[sector], distance / range);
                    sectorHits[sector] = true;
                    if (nearestDistance < 0f || distance < nearestDistance)
                    {
                        nearestDistance = distance;
                        nearestBearing = Mathf.DeltaAngle(0f, bearing);
                    }
                }
                samples[i] = new RadarRaySample(direction, end, distance, range, category, valid);
            }
            HasScan = true;
        }

        private bool TryNearest(PhysicsScene scene, Vector3 direction, float range, int mask, out RaycastHit nearest)
        {
            int n;
            while (true)
            {
                n = castRadius > 0f
                    ? scene.SphereCast(ScanOrigin, castRadius, direction, hits, range, mask, QueryTriggerInteraction.Ignore)
                    : scene.Raycast(ScanOrigin, direction, hits, range, mask, QueryTriggerInteraction.Ignore);
                if (n < hits.Length) break;
                // Unity does not promise nearest-first ordering for a full buffer.
                Array.Resize(ref hits, hits.Length * 2);
            }
            nearest = default;
            float best = float.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                var hit = hits[i];
                if (hit.distance >= best || hit.collider.transform.IsChildOf(ownRoot)) continue;
                best = hit.distance;
                nearest = hit;
            }
            return !float.IsPositiveInfinity(best);
        }

        private RadarCategory Classify(Collider collider)
        {
            var marker = collider.GetComponentInParent<RadarObject>();
            if (marker != null && marker.category != RadarCategory.None) return marker.category;
            if (collider.gameObject.layer == islandLayer || collider.CompareTag("Island")) return RadarCategory.Island;
            return collider.GetComponentInParent<VesselDynamics>() != null ? RadarCategory.AllyUSV : RadarCategory.Obstacle;
        }

        private void OnDrawGizmosSelected()
        {
            if (!Application.isPlaying || !HasScan) return;
            foreach (var sample in samples)
            {
                if (!sample.Valid) continue;
                Gizmos.color = sample.Hit ? Color.red : new Color(0.4f, 0.85f, 1f, 0.25f);
                Gizmos.DrawLine(ScanOrigin, sample.EndPoint);
            }
        }
    }
}
