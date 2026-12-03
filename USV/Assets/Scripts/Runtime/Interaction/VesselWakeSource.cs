using UnityEngine;

namespace USV.Simulation
{
    /// <summary>
    /// First interaction stage: observes the existing physical step without generating waves or loads.
    /// HullBuoyancy/VesselDynamics run at order 0 and own surface preparation; this reader runs after them.
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody), typeof(HullBuoyancy)), DefaultExecutionOrder(10)]
    public sealed class VesselWakeSource : MonoBehaviour
    {
        public readonly struct WakeSnapshot
        {
            public readonly bool IsValid, IsInWater;
            public readonly float SimulationTime;
            public readonly Vector3 Position, VesselVelocity, WaterVelocity, RelativeVelocity, AngularVelocity;
            public readonly Vector3 BodyPosition, CenterOfMass;
            public readonly Quaternion BodyRotation;

            internal WakeSnapshot(float time, Vector3 position, Vector3 vesselVelocity,
                Vector3 waterVelocity, Vector3 angularVelocity, bool isInWater,
                Vector3 bodyPosition, Quaternion bodyRotation, Vector3 centerOfMass)
            {
                IsValid = true;
                IsInWater = isInWater;
                SimulationTime = time;
                Position = position;
                VesselVelocity = vesselVelocity;
                WaterVelocity = waterVelocity;
                RelativeVelocity = vesselVelocity - waterVelocity;
                AngularVelocity = angularVelocity;
                BodyPosition = bodyPosition;
                BodyRotation = bodyRotation;
                CenterOfMass = centerOfMass;
            }
        }

        public Rigidbody Body => body != null ? body : GetComponent<Rigidbody>();
        public HullBuoyancy Hull => hull != null ? hull : GetComponent<HullBuoyancy>();
        public StillWaterSurface Water
        {
            get { var owner = Hull; return owner != null ? owner.waterSurface : null; }
        }
        public WakeSnapshot Snapshot => IsSnapshotCurrent ? snapshot : default;
        public bool DataValid => IsSnapshotCurrent;
        public string Status => !isActiveAndEnabled ? "组件已停用 / Disabled"
            : !Application.isPlaying ? "等待 Play；第一关只读取运动输入 / Enter Play"
            : IsSnapshotCurrent ? (snapshot.IsInWater ? "数据有效，船壳浸水 / Valid, hull in water"
                : "数据有效，船壳离水 / Valid, hull out of water")
            : snapshot.IsValid ? "快照已失效，等待本物理步数据 / Waiting for current-step data" : error;

        private Rigidbody body;
        private HullBuoyancy hull;
        private StillWaterSurface sampledWater;
        private WakeSnapshot snapshot;
        private string error = "等待本物理步数据 / Waiting for current-step data";

        private bool IsSnapshotCurrent => snapshot.IsValid && isActiveAndEnabled
            && body != null && !body.isKinematic && hull != null && hull.isActiveAndEnabled
            && hull.WaterDataReady && sampledWater != null && sampledWater.isActiveAndEnabled
            && sampledWater == Water && snapshot.SimulationTime == Time.fixedTime
            && sampledWater.QueryTime == snapshot.SimulationTime;

        private void ResolveComponents()
        {
            if (body == null) body = GetComponent<Rigidbody>();
            if (hull == null) hull = GetComponent<HullBuoyancy>();
        }

        private void OnEnable()
        {
            ResolveComponents();
            Clear("等待本物理步数据 / Waiting for current-step data");
        }

        private void OnDisable() => Clear("组件已停用 / Disabled");

        private void Clear(string reason)
        {
            snapshot = default;
            sampledWater = null;
            error = reason;
        }

        private void FixedUpdate()
        {
            Clear("等待船壳完成本步水面采样 / Waiting for hull surface data");
            ResolveComponents();
            if (body == null || hull == null || !hull.isActiveAndEnabled || body.isKinematic) return;
            var water = Water;
            if (water == null || !water.isActiveAndEnabled || !hull.WaterDataReady) return;
            float time = Time.fixedTime;
            if (!Finite(time) || water.QueryTime != time)
            {
                error = "水面快照时间与本物理步不一致 / Surface snapshot time mismatch";
                return;
            }

            Vector3 center = body.worldCenterOfMass;
            Vector3 velocity = body.linearVelocity;
            Vector3 angularVelocity = body.angularVelocity;
            if (!Finite(center) || !Finite(velocity) || !Finite(angularVelocity)
                || !Finite(hull.SubmergedVolume) || hull.SubmergedVolume < 0f)
            {
                error = "船体状态含无效数值 / Invalid vessel state";
                return;
            }
            // TrySample reads the already prepared CPU snapshot. Never call PrepareSurfaceData here.
            if (!water.TrySample(center, time, out var sample)
                || !Finite(sample.Height) || !Finite(sample.Velocity) || !Finite(velocity - sample.Velocity))
            {
                error = "本步水面查询无效 / Current surface sample unavailable";
                return;
            }
            var position = new Vector3(center.x, sample.Height, center.z);
            snapshot = new WakeSnapshot(time, position, velocity, sample.Velocity,
                angularVelocity, hull.SubmergedVolume > 0f, body.position, body.rotation, body.worldCenterOfMass);
            sampledWater = water;
        }

        private void OnDrawGizmosSelected()
        {
            var current = Snapshot;
            if (!current.IsValid)
            {
                var rigidbody = body != null ? body : GetComponent<Rigidbody>();
                if (rigidbody == null || !Finite(rigidbody.worldCenterOfMass)) return;
                Gizmos.color = Color.gray;
                Gizmos.DrawWireSphere(rigidbody.worldCenterOfMass, 0.12f);
                return;
            }
            Gizmos.color = current.IsInWater ? Color.cyan : Color.yellow;
            Gizmos.DrawWireSphere(current.Position, 0.12f);
            Gizmos.color = Color.white;
            Gizmos.DrawLine(current.Position, current.Position + body.rotation * Vector3.forward * 0.75f);
            Gizmos.color = Color.cyan;
            DrawArrow(current.Position, Vector3.ClampMagnitude(current.RelativeVelocity, 5f));
        }

        private static void DrawArrow(Vector3 origin, Vector3 vector)
        {
            float length = vector.magnitude;
            if (length < 0.001f) return;
            Vector3 tip = origin + vector;
            Vector3 direction = vector / length;
            Vector3 side = Vector3.Cross(direction, Mathf.Abs(direction.y) < 0.95f ? Vector3.up : Vector3.right).normalized;
            float head = Mathf.Min(0.15f, length * 0.25f);
            Gizmos.DrawLine(origin, tip);
            Gizmos.DrawLine(tip, tip - direction * head + side * head * 0.5f);
            Gizmos.DrawLine(tip, tip - direction * head - side * head * 0.5f);
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    }
}
