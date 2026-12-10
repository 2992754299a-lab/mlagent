using UnityEngine;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>积分他船水平运动，根据三点波高设置可视姿态。</summary>
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody), typeof(RadarObject)), DefaultExecutionOrder(0)]
    [AddComponentMenu("USV/动态障碍物/他船动力学 (Target Ship Plant)")]
    public sealed class TargetShipPlant : MonoBehaviour
    {
        [InspectorName("动力学 (Kinematics)")] public ShipKinematicsConfig kinematics = ShipKinematicsConfig.Default;
        [InspectorName("安全域 (Ship Domain)")] public ShipDomainConfig shipDomain = ShipDomainConfig.Default;
        [InspectorName("海流环境 (Current Environment)")] public MarineEnvironment currentEnvironment;
        [InspectorName("耦合海流 (Couple Ocean Current)")] public bool coupleOceanCurrent = true;
        [InspectorName("自动步进 (Auto Step)")] public bool autoStep = true;
        [InspectorName("同步波面姿态 (Sync Crest Wave Pose)")] public bool syncCrestWavePose = true;
        [InspectorName("海面渲染器 (Water)")] public WaterRenderer water;
        [InspectorName("参考水位 (Water Surface Y)")] public float waterSurfaceY;
        [InspectorName("纵摇限幅 (Max Visual Pitch Deg)")] public float maxVisualPitchDeg = 12f;
        [InspectorName("横摇限幅 (Max Visual Roll Deg)")] public float maxVisualRollDeg = 15f;

        /// <summary>水平物理位置，Y 为参考水位。</summary>
        public Vector3 PositionXZ { get; private set; }
        public float HeadingDegrees { get; private set; }
        public float YawRateDegPerSec { get; private set; }
        public float SurgeSpeedMps { get; private set; }
        public Vector3 CurrentVelocity { get; private set; }
        public Vector3 GroundVelocity { get; private set; }
        public ShipDomainConfig ShipDomain => shipDomain;
        public ShipKinematicsConfig Kinematics => kinematics;
        public float CommandedRudder { get; private set; }
        public float CommandedSpeedMps { get; private set; }
        private Rigidbody body;
        private int ownerId;
        private readonly Vector3[] queryPoints = new Vector3[3];
        private readonly float[] queryHeights = new float[3];

        private void OnValidate()
        {
            kinematics.Validate();
            shipDomain.Validate();
            maxVisualPitchDeg = ShipConfigBounds.AtLeast(maxVisualPitchDeg, 0f);
            maxVisualRollDeg = ShipConfigBounds.AtLeast(maxVisualRollDeg, 0f);
        }

        private void Reset()
        {
            body = GetComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            GetComponent<RadarObject>().category = RadarCategory.DynamicObstacle;
        }

        private void Awake()
        {
            Reset();
            ResetState(transform.position, VesselEncounterMath.ForwardXZToHeading(transform.forward), kinematics.cruiseSpeedMps, Time.fixedTime);
        }

        private void OnEnable()
        {
            body = GetComponent<Rigidbody>();
            ownerId = GetEntityId().GetHashCode();
        }

        private void FixedUpdate()
        {
            if (autoStep) StepPhysics(Time.fixedDeltaTime, Time.fixedTime);
        }

        /// <summary>输入归一化舵令及对水目标航速。</summary>
        public void SetCommand(float rudderNormalized, float targetSpeedMps)
        {
            CommandedRudder = Mathf.Clamp(rudderNormalized, -1f, 1f);
            CommandedSpeedMps = Mathf.Clamp(targetSpeedMps, kinematics.minSpeedMps, kinematics.maxSpeedMps);
        }

        /// <summary>重置水平状态、指令及刚体姿态。</summary>
        public void ResetState(Vector3 worldPos, float headingDeg, float initialSpeedMps, float currentTime = 0f)
        {
            worldPos.y = waterSurfaceY;
            PositionXZ = worldPos;
            HeadingDegrees = Mathf.Repeat(headingDeg, 360f);
            YawRateDegPerSec = 0f;
            SetCommand(0f, initialSpeedMps);
            SurgeSpeedMps = CommandedSpeedMps;
            UpdateVelocity(VesselEncounterMath.HeadingToForwardXZ(HeadingDegrees), currentTime);
            Quaternion rotation = Quaternion.Euler(0f, HeadingDegrees, 0f);
            transform.SetPositionAndRotation(worldPos, rotation);
            body.position = worldPos;
            body.rotation = rotation;
        }

        private void UpdateVelocity(Vector3 forward, float time)
        {
            CurrentVelocity = coupleOceanCurrent && currentEnvironment != null
                ? currentEnvironment.SampleCurrent(PositionXZ, time) : Vector3.zero;
            GroundVelocity = forward * SurgeSpeedMps + CurrentVelocity;
        }

        /// <summary>推进一个物理步，currentTime 为海流场使用的秒数。</summary>
        public void StepPhysics(float dt, float currentTime)
        {
            if (dt <= 0f) throw new System.ArgumentOutOfRangeException(nameof(dt));
            float yawBlend = 1f - Mathf.Exp(-dt / kinematics.yawTimeConstantSec);
            YawRateDegPerSec += (CommandedRudder * kinematics.maxYawRateDegPerSec - YawRateDegPerSec) * yawBlend;
            HeadingDegrees = Mathf.Repeat(HeadingDegrees + dt * YawRateDegPerSec, 360f);
            float deltaSpeed = (CommandedSpeedMps - SurgeSpeedMps) * (1f - Mathf.Exp(-dt / kinematics.speedTimeConstantSec));
            float limit = dt * kinematics.maxAccelMps2;
            SurgeSpeedMps += Mathf.Clamp(deltaSpeed, -limit, limit);
            Vector3 forward = VesselEncounterMath.HeadingToForwardXZ(HeadingDegrees);
            UpdateVelocity(forward, currentTime);
            Vector3 position = PositionXZ + GroundVelocity * dt;
            position.y = waterSurfaceY;
            PositionXZ = position;
            float pitch = 0f, roll = 0f;
            if (syncCrestWavePose && water != null && !Application.isBatchMode && water.CollisionProvider != null)
            {
                Vector3 bow = forward * (kinematics.hullLengthMeters * 0.5f);
                Vector3 side = VesselEncounterMath.RightOf(forward) * (kinematics.hullBeamMeters * 0.5f);
                queryPoints[0] = position + bow;
                queryPoints[1] = position - bow - side;
                queryPoints[2] = position - bow + side;
                var provider = water.CollisionProvider;
                int status = provider.Query(ownerId, 0f, queryPoints, queryHeights, null, null, CollisionLayer.AfterAnimatedWaves);
                if (provider.RetrieveSucceeded(status))
                {
                    float stern = 0.5f * (queryHeights[1] + queryHeights[2]);
                    position.y = 0.5f * (queryHeights[0] + stern);
                    pitch = Mathf.Clamp(Mathf.Atan2(stern - queryHeights[0], kinematics.hullLengthMeters)
                        * Mathf.Rad2Deg, -maxVisualPitchDeg, maxVisualPitchDeg);
                    roll = Mathf.Clamp(Mathf.Atan2(queryHeights[2] - queryHeights[1], kinematics.hullBeamMeters)
                        * Mathf.Rad2Deg, -maxVisualRollDeg, maxVisualRollDeg);
                }
            }
            body.MovePosition(position);
            body.MoveRotation(Quaternion.Euler(pitch, HeadingDegrees, roll));
        }
    }
}
