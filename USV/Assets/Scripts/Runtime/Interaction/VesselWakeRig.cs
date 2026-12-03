using System;
using UnityEngine;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>Sparse interaction proxies. Reads one pre-force body/water frame; never applies loads.</summary>
    [DisallowMultipleComponent]
    public sealed class VesselWakeRig : MonoBehaviour
    {
        [Serializable]
        public sealed class Point
        {
            public SphereWaterInteraction sphere;
            [Min(0f)] public float weight = 1f;
            [NonSerialized] public SphereWaterInteraction.ExternalInputSample sample;
            [NonSerialized] public bool valid;
        }

        public Rigidbody body;
        public StillWaterSurface background;
        public WaterRenderer water;
        public Point[] points = Array.Empty<Point>();
        [Range(0f, 20f)] public float strength = 1f;
        public bool emitting = true;
        public CrestWakeStepper feedback;
        private bool allowInput = true;
        public bool DataValid { get; private set; }
        public float SampleTime { get; private set; }
        public string Status { get; private set; } = "等待物理步 / Waiting for physics step";

        public bool Prepare(float time, bool enabledInput = true)
        {
            Invalidate();
            allowInput = enabledInput;
            if (!isActiveAndEnabled || body == null || background == null || water == null || points.Length == 0
                || !Finite(strength) || strength < 0 || !background.PrepareSurfaceData(time))
            { Status = "运动或水面未就绪 / Body or water unavailable"; return false; }
            var state = new VesselState(body);
            float total = 0;
            foreach (var point in points)
            {
                if (point == null || point.sphere == null || !Finite(point.weight) || point.weight < 0)
                { Status = "交互点配置无效 / Invalid proxy configuration"; return false; }
                total += point.weight;
            }
            if (!Finite(total) || total <= 0) { Status = "交互点总权重须大于零 / Zero total weight"; return false; }
            foreach (var point in points)
            {
                Vector3 local = body.transform.InverseTransformPoint(point.sphere.transform.position);
                Vector3 position = state.Position + state.Rotation * Vector3.Scale(local, body.transform.lossyScale);
                if (!background.TrySample(position, time, out var sample))
                { Invalidate(); Status = "本步交互点水面无效 / Current point query unavailable"; return false; }
                Vector3 velocity = state.PointVelocity(position);
                float height = sample.Height;
                Vector3 waterVelocity = sample.Velocity;
                // Explicit coupling: incoming source uses the previous completed dynamic field.
                // The current final surface is captured only after the native solve below.
                if (enabledInput && feedback != null && feedback.TrySamplePreviousWake(position, out var dh, out var vy))
                { height += dh; waterVelocity.y += vy; }
                if (!Finite(position) || !Finite(velocity) || !Finite(sample.Velocity) || !Finite(sample.Height))
                { Invalidate(); Status = "交互点含非有限数值 / Non-finite input"; return false; }
                point.sample = new SphereWaterInteraction.ExternalInputSample
                {
                    Position = position, BodyVelocity = velocity, WaterVelocity = waterVelocity,
                    Displacement = new Vector3(0, height - water.SeaLevel, 0)
                };
                point.sphere.Weight = strength * point.weight / total;
                point.valid = true;
            }
            SampleTime = time;
            DataValid = true;
            Status = emitting ? "本物理步输入已准备 / Prepared physics input" : "停止新增扰动；已有波继续传播 / Input stopped";
            return true;
        }

        public bool TryGetInput(int index, out SphereWaterInteraction.ExternalInputSample sample)
        {
            sample = default;
            if (!isActiveAndEnabled || !emitting || !allowInput || !DataValid || SampleTime != Time.fixedTime
                || index < 0 || index >= points.Length || !points[index].valid) return false;
            sample = points[index].sample;
            return true;
        }

        public void Invalidate()
        {
            DataValid = false;
            foreach (var point in points) if (point != null) point.valid = false;
        }
        private void OnDisable() => Invalidate();
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);

        private void OnDrawGizmosSelected()
        {
            foreach (var point in points)
            {
                if (point?.sphere == null) continue;
                Vector3 position = DataValid && point.valid ? point.sample.Position : point.sphere.transform.position;
                Gizmos.color = point.valid ? Color.cyan : Color.gray;
                Gizmos.DrawWireSphere(position, point.sphere.Radius);
                if (!point.valid) continue;
                Vector3 velocity = Vector3.ClampMagnitude(point.sample.BodyVelocity - point.sample.WaterVelocity, 3);
                Gizmos.DrawLine(position, position + velocity);
                if (velocity.sqrMagnitude > 0.000001f)
                {
                    Vector3 direction = velocity.normalized;
                    Vector3 side = Vector3.Cross(direction, Mathf.Abs(direction.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                    float head = Mathf.Min(0.12f, velocity.magnitude * 0.25f);
                    Gizmos.DrawLine(position + velocity, position + velocity - direction * head + side * head * 0.5f);
                    Gizmos.DrawLine(position + velocity, position + velocity - direction * head - side * head * 0.5f);
                }
            }
        }
    }
}
