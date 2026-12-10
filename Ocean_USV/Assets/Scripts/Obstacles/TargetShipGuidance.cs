using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using static USV.Simulation.VesselEncounterMath;

namespace USV.Simulation
{
    /// <summary>航段 ILOS 跟踪与会遇行为，只向动力学组件输出舵令和航速。</summary>
    [DisallowMultipleComponent, RequireComponent(typeof(TargetShipPlant)), DefaultExecutionOrder(-10)]
    [AddComponentMenu("USV/动态障碍物/他船制导与行为 (Target Ship Guidance)")]
    public sealed class TargetShipGuidance : MonoBehaviour
    {
        [InspectorName("制导参数 (Guidance)")] public ShipGuidanceConfig guidance = ShipGuidanceConfig.Default;
        [InspectorName("航行扰动 (OU Noise)")] public ShipOuNoiseConfig ouNoise = ShipOuNoiseConfig.Default;
        [InspectorName("自动步进 (Auto Step)")] public bool autoStep = true;
        [InspectorName("岛礁层 (Island Mask)")] public LayerMask islandMask;
        [InspectorName("绘制辅助线 (Draw Gizmos)")] public bool drawGizmos = true;
        public IReadOnlyList<Vector3> Waypoints => waypoints;
        public int CurrentSegmentIndex => segment;
        public int RemainingWaypoints => routeCompleted ? 0 : (waypoints.Count > 1 ? Mathf.Max(0, waypoints.Count - 1 - segment) : 0);
        public Vector3 LastWaypoint => waypoints[waypoints.Count - 1];
        public float LastLegHeadingDeg => waypoints.Count >= 2
            ? ForwardXZToHeading(LastWaypoint - waypoints[waypoints.Count - 2]) : plant.HeadingDegrees;

        private readonly List<Vector3> waypoints = new List<Vector3>(16);
        private readonly RaycastHit[] hits = new RaycastHit[8];
        private TargetShipPlant plant;
        private Transform ego;
        private Rigidbody egoBody;
        private Vector3 previousEgo;
        private System.Random rng;
        private int segment;
        private bool routeCompleted;
        private float cruise, elapsed, integral, ouSpeed, ouHeading;
        private float threatTime, avoidanceSide, islandSide, islandClearTime;
        private bool eventEnabled;
        private float eventTime, eventOffset, eventSpeed;

        private void Reset() => islandMask = LayerMask.GetMask("Island");
        private void OnEnable()
        {
            plant = GetComponent<TargetShipPlant>();
        }

        private void OnValidate()
        {
            guidance.Validate();
            ouNoise.Validate();
        }

        /// <summary>绑定本艇，并初始化差分速度的参考位置。</summary>
        public void BindEgo(Transform egoTransform, Rigidbody egoRigidbody)
        {
            ego = egoTransform;
            egoBody = egoRigidbody;
            if (ego != null)
            {
                if (egoBody == null) egoBody = ego.GetComponent<Rigidbody>();
                previousEgo = ego.position;
            }
        }

        /// <summary>复制水平航线并重新播种，清空上一回合的制导状态。</summary>
        public void SetRoute(IReadOnlyList<Vector3> routeWaypoints, float cruiseSpeedMps, int shipSeed)
        {
            if (routeWaypoints == null) throw new ArgumentNullException(nameof(routeWaypoints));
            int count = routeWaypoints.Count;
            if (count < 2) throw new ArgumentException("航线至少需要两个航路点。");
            for (int i = 1; i < count + (guidance.loopRoute ? 1 : 0); i++)
            {
                Vector3 leg = routeWaypoints[i % count] - routeWaypoints[i - 1];
                leg.y = 0f;
                if (!(leg.sqrMagnitude >= 1e-8f)) throw new ArgumentException("水平航段长度必须为正。");
            }
            float waterY = plant.waterSurfaceY;
            bool reuseRoute = ReferenceEquals(routeWaypoints, waypoints);
            if (!reuseRoute) waypoints.Clear();
            for (int i = 0; i < count; i++)
            {
                Vector3 point = routeWaypoints[i];
                point.y = waterY;
                if (reuseRoute) waypoints[i] = point;
                else waypoints.Add(point);
            }
            cruise = cruiseSpeedMps;
            rng = new System.Random(shipSeed);
            segment = 0;
            routeCompleted = false;
            elapsed = integral = ouSpeed = ouHeading = threatTime = avoidanceSide = islandSide = islandClearTime = 0f;
            eventEnabled = false;
            if (ego != null) previousEgo = ego.position;
        }

        public void AppendWaypoint(Vector3 worldPoint, int maxStoredWaypoints = 12)
        {
            if (waypoints.Count < 2) throw new InvalidOperationException("追加航路点前必须先设置至少两点的航线。");
            if (maxStoredWaypoints < 3) throw new ArgumentOutOfRangeException(nameof(maxStoredWaypoints));
            Vector3 leg = worldPoint - LastWaypoint;
            leg.y = 0f;
            if (!(leg.sqrMagnitude >= 1e-8f)) throw new ArgumentException("水平航段长度必须为正。", nameof(worldPoint));
            worldPoint.y = plant.waterSurfaceY;
            while (waypoints.Count >= maxStoredWaypoints && segment > 0)
            {
                waypoints.RemoveAt(0);
                segment--;
            }
            if (waypoints.Count >= maxStoredWaypoints || waypoints.Count == waypoints.Capacity)
                throw new InvalidOperationException("航路缓存已满，且没有可移除的已通过航路点。");
            waypoints.Add(worldPoint);
            routeCompleted = false;
        }

        /// <summary>按航线经过时间触发改向和变速，持续至下一航段。</summary>
        public void ConfigureMidRouteEvent(bool enabled, float triggerTimeSec, float courseOffsetDeg, float speedMultiplier)
        {
            eventEnabled = enabled;
            eventTime = triggerTimeSec;
            eventOffset = courseOffsetDeg;
            eventSpeed = speedMultiplier;
        }

        private void FixedUpdate()
        {
            if (autoStep) StepGuidance(Time.fixedDeltaTime);
        }

        /// <summary>计算当前航段的期望航向，并叠加扰动和避让行为。</summary>
        public void StepGuidance(float dt)
        {
            if (dt <= 0f) throw new ArgumentOutOfRangeException(nameof(dt));
            if (routeCompleted)
            {
                plant.SetCommand(0f, 0f);
                return;
            }
            if (waypoints.Count == 0) return;
            elapsed += dt;
            int next = (segment + 1) % waypoints.Count;
            Vector3 position = plant.PositionXZ;
            Vector3 leg = waypoints[next] - waypoints[segment];
            Vector3 remaining = waypoints[next] - position;
            if (remaining.magnitude <= guidance.waypointArrivalRadiusMeters || Vector3.Dot(remaining, leg) <= 0f)
            {
                if (!guidance.loopRoute && next == waypoints.Count - 1)
                {
                    routeCompleted = true;
                    plant.SetCommand(0f, 0f);
                    return;
                }
                if (eventEnabled && elapsed >= eventTime) eventEnabled = false;
                segment = next;
                next = (segment + 1) % waypoints.Count;
                leg = waypoints[next] - waypoints[segment];
                integral = 0f;
            }
            Vector3 forward = leg.normalized;
            float error = Vector3.Dot(position - waypoints[segment], RightOf(forward));
            float lookahead = guidance.lookaheadMeters;
            float corrected = error + guidance.integralGain * integral;
            integral = Mathf.Clamp(integral + dt * lookahead * error / (lookahead * lookahead + corrected * corrected),
                -guidance.maxIntegralMeters, guidance.maxIntegralMeters);
            float heading = ForwardXZToHeading(forward) -
                Mathf.Atan2(error + guidance.integralGain * integral, lookahead) * Mathf.Rad2Deg;
            float speed = cruise;
            if (ouNoise.enabled)
            {
                ouSpeed = StepOu(ouSpeed, dt, ouNoise.speedTauSec, ouNoise.speedSigmaMps, ouNoise.maxSpeedDeltaMps, rng);
                ouHeading = StepOu(ouHeading, dt, ouNoise.headingTauSec, ouNoise.headingSigmaDeg, ouNoise.maxHeadingDeltaDeg, rng);
                heading += ouHeading;
                speed += ouSpeed;
            }
            if (eventEnabled && elapsed >= eventTime)
            {
                heading += eventOffset;
                speed *= eventSpeed;
            }
            ApplyEncounter(dt, ref heading, ref speed);
            ApplyWhiskers(dt, ref heading, ref speed);
            float headingError = Mathf.DeltaAngle(plant.HeadingDegrees, heading);
            plant.SetCommand(Mathf.Clamp(guidance.headingKp * headingError -
                guidance.headingKd * plant.YawRateDegPerSec, -1f, 1f), speed);
        }

        private float Whisker(PhysicsScene scene, float angle)
        {
            float range = guidance.islandLookaheadMeters;
            int count = scene.Raycast(plant.PositionXZ, HeadingToForwardXZ(plant.HeadingDegrees + angle),
                hits, range, islandMask, QueryTriggerInteraction.Ignore);
            float nearest = range;
            for (int i = 0; i < count; i++) nearest = Mathf.Min(nearest, hits[i].distance);
            return 1f - nearest / range;
        }

        private void ApplyWhiskers(float dt, ref float heading, ref float speed)
        {
            if (guidance.islandLookaheadMeters <= 0f) return;
            PhysicsScene scene = gameObject.scene.GetPhysicsScene();
            float center = Whisker(scene, 0f);
            float right = Whisker(scene, guidance.islandWhiskerAngleDeg);
            float left = Whisker(scene, -guidance.islandWhiskerAngleDeg);
            float proximity = Mathf.Max(center, Mathf.Max(right, left));
            if (proximity > 0f)
            {
                if (islandSide == 0f) islandSide = right <= left ? 1f : -1f;
                islandClearTime = 0f;
                heading = plant.HeadingDegrees + islandSide * guidance.islandAvoidanceGain * (0.5f + 0.5f * proximity);
                speed *= 1f - 0.7f * proximity;
            }
            else if (islandSide != 0f)
            {
                islandClearTime += dt;
                if (islandClearTime < plant.Kinematics.yawTimeConstantSec) heading = plant.HeadingDegrees;
                else islandSide = 0f;
            }
        }

        private void ApplyEncounter(float dt, ref float heading, ref float speed)
        {
            if (guidance.behaviorMode == TargetShipBehaviorMode.BlindRoute || ego == null) return;
            Vector3 pos = ego.position;
            Vector3 velocity = egoBody != null ? egoBody.linearVelocity : (pos - previousEgo) / dt;
            previousEgo = pos;
            Vector3 delta = pos - plant.PositionXZ;
            delta.y = 0f;
            ComputeFutureCpa(plant.PositionXZ, plant.GroundVelocity, pos, velocity, out float t, out float d);
            EncounterType type = ClassifyEncounter(plant.PositionXZ, plant.GroundVelocity, plant.HeadingDegrees,
                pos, velocity, ForwardXZToHeading(ego.forward));
            bool generic = guidance.behaviorMode == TargetShipBehaviorMode.ReactiveAvoidance;
            bool giveWay = generic || type == EncounterType.HeadOn || type == EncounterType.CrossingStarboard ||
                type == EncounterType.Overtaking;
            float range = delta.magnitude;
            bool closing = t > 0f;
            if (avoidanceSide == 0f)
            {
                if (!closing || range > guidance.colregsTriggerRangeMeters || !giveWay ||
                    t > guidance.colregsTriggerTcpaSec || d > guidance.colregsSafeDcpaMeters)
                {
                    threatTime = 0f;
                    return;
                }
                threatTime += dt;
                if (threatTime < guidance.reactionDelaySec) return;
                avoidanceSide = generic && Vector3.Dot(delta, RightOf(HeadingToForwardXZ(plant.HeadingDegrees))) > 0f ? -1f : 1f;
            }
            else if (!closing)
            {
                Vector3 routeVelocity = HeadingToForwardXZ(heading) * speed + plant.CurrentVelocity;
                ComputeFutureCpa(plant.PositionXZ, routeVelocity, pos, velocity, out float baseT, out float baseD);
                float safe = guidance.colregsSafeDcpaMeters;
                if (range > safe * 1.5f && EvaluateShipDomain(plant.PositionXZ, plant.HeadingDegrees, plant.ShipDomain, pos) > 1.25f &&
                    (baseT <= 0f || baseD > safe * 1.25f || range > guidance.colregsTriggerRangeMeters))
                {
                    avoidanceSide = threatTime = 0f;
                    return;
                }
            }
            heading += avoidanceSide * guidance.avoidanceCourseOffsetDeg;
            speed *= guidance.avoidanceSpeedFactor;
        }

        private void OnDrawGizmosSelected()
        {
            if (!drawGizmos || plant == null) return;
            Gizmos.color = Color.cyan;
            for (int i = 1; i < waypoints.Count; i++) Gizmos.DrawLine(waypoints[i - 1], waypoints[i]);
            if (waypoints.Count > 1)
            {
                if (guidance.loopRoute) Gizmos.DrawLine(waypoints[waypoints.Count - 1], waypoints[0]);
                int nextIndex = guidance.loopRoute ? (segment + 1) % waypoints.Count : Mathf.Min(segment + 1, waypoints.Count - 1);
                Gizmos.DrawWireSphere(waypoints[nextIndex], guidance.waypointArrivalRadiusMeters);
            }
            ShipDomainConfig domain = plant.ShipDomain;
            Vector3 forward = HeadingToForwardXZ(plant.HeadingDegrees), right = RightOf(forward);
            Vector3 last = plant.PositionXZ + forward * domain.foreMeters;
            Gizmos.color = Color.yellow;
            for (int i = 1; i <= 48; i++)
            {
                float angle = i * (2f * Mathf.PI / 48f);
                float x = Mathf.Sin(angle), z = Mathf.Cos(angle);
                Vector3 point = plant.PositionXZ + right * (x * (x >= 0f ? domain.starboardMeters : domain.portMeters))
                    + forward * (z * (z >= 0f ? domain.foreMeters : domain.aftMeters));
                Gizmos.DrawLine(last, point);
                last = point;
            }
        }
    }
}
