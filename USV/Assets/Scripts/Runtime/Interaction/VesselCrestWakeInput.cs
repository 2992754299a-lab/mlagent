using UnityEngine;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>Prepared FFT snapshot -> official Crest sphere kernel. No preparation, GPU readback or forces.</summary>
    [DisallowMultipleComponent, RequireComponent(typeof(SphereWaterInteraction))]
    public sealed class VesselCrestWakeInput : MonoBehaviour
    {
        public VesselWakeSource source;
        public VesselWakeRig rig;
        public int pointIndex;
        public bool DataValid { get; private set; }
        public float SampleTime { get; private set; }
        public Vector3 RelativeVelocity { get; private set; }
        public string Status { get; private set; } = "等待有效船体快照 / Waiting for vessel snapshot";
        private SphereWaterInteraction interaction;
        private SphereWaterInteraction.ExternalInputSampler sampler;
        private bool ownsInput;

        private void OnEnable()
        {
            interaction = GetComponent<SphereWaterInteraction>();
            if (source == null) source = GetComponentInParent<VesselWakeSource>();
            sampler ??= Sample;
            if (interaction.SampleExternalInput != null && interaction.SampleExternalInput != sampler)
            {
                Status = "交互球已绑定其他外部采样器 / Input already owned";
                enabled = false;
                return;
            }
            interaction.SampleExternalInput = sampler;
            ownsInput = true;
            interaction.enabled = true;
        }

        private bool Sample(Vector3 worldPosition, out SphereWaterInteraction.ExternalInputSample result)
        {
            result = default;
            DataValid = false;
            RelativeVelocity = Vector3.zero;
            if (rig != null)
            {
                if (!rig.TryGetInput(pointIndex, out result))
                { Status = "预备输入无效或已停止 / Prepared input unavailable"; return false; }
                DataValid = true;
                SampleTime = rig.SampleTime;
                RelativeVelocity = result.BodyVelocity - result.WaterVelocity;
                Status = "复用受力计算前的独立输入帧 / Prepared pre-force frame";
                return true;
            }
            if (source == null || !source.DataValid || !source.Snapshot.IsInWater || WaterRenderer.Instance == null)
            { Status = "船体/水面数据无效，停止输入 / Invalid source; no wake input"; return false; }
            var snapshot = source.Snapshot;
            // Resolve the sphere point in the same rigid-body pose as the prepared water snapshot.
            // This avoids mixing an interpolated render pose with a fixed-step water sample.
            Vector3 localPoint = source.Body.transform.InverseTransformPoint(worldPosition);
            Vector3 point = snapshot.BodyPosition + snapshot.BodyRotation * Vector3.Scale(localPoint, source.Body.transform.lossyScale);
            if (!source.Water.TrySample(point, snapshot.SimulationTime, out var sample))
            { Status = "交互点采样无效，停止输入 / Point sample unavailable"; return false; }
            Vector3 pointVelocity = snapshot.VesselVelocity + Vector3.Cross(snapshot.AngularVelocity, point - snapshot.CenterOfMass);
            if (!Finite(point) || !Finite(pointVelocity) || !Finite(sample.Velocity) || !Finite(sample.Height))
            { Status = "交互数据含无效数值 / Non-finite interaction data"; return false; }
            result = new SphereWaterInteraction.ExternalInputSample
            {
                Position = point, BodyVelocity = pointVelocity, WaterVelocity = sample.Velocity,
                Displacement = new Vector3(0, sample.Height - WaterRenderer.Instance.SeaLevel, 0)
            };
            DataValid = true;
            SampleTime = snapshot.SimulationTime;
            RelativeVelocity = pointVelocity - sample.Velocity;
            Status = "复用本步 FFT 高度与三维水速 / Prepared FFT snapshot";
            return true;
        }

        private void OnDisable()
        {
            DataValid = false;
            if (ownsInput && interaction != null && interaction.SampleExternalInput == sampler)
            {
                interaction.enabled = false;
                interaction.SampleExternalInput = null;
            }
            ownsInput = false;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    }
}
