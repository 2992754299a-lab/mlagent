using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using WaveHarmonic.Crest;
using static USV.Simulation.VesselEncounterMath;

namespace USV.Simulation
{
    /// <summary>本艇坐标下的水平观测，距离单位米，速度单位米每秒，TCPA 为未来秒数。</summary>
    public readonly struct TargetShipObservation
    {
        public readonly Vector2 RelativePositionXZ, RelativeVelocityXZ;
        public readonly float Distance, RelativeBearingDeg, RelativeHeadingDeg, Dcpa, Tcpa, DomainDistance;
        public readonly EncounterType EncounterType;
        public readonly float HullLength, HullBeam;

        internal TargetShipObservation(TargetShipPlant ship, Vector3 ego, float heading, Vector3 velocity,
            Vector3 forward, Vector3 right)
        {
            Vector3 delta = ship.PositionXZ - ego, relativeVelocity = ship.GroundVelocity - velocity;
            RelativePositionXZ = new Vector2(Vector3.Dot(delta, right), Vector3.Dot(delta, forward));
            RelativeVelocityXZ = new Vector2(Vector3.Dot(relativeVelocity, right), Vector3.Dot(relativeVelocity, forward));
            Distance = RelativePositionXZ.magnitude;
            RelativeBearingDeg = Mathf.Atan2(RelativePositionXZ.x, RelativePositionXZ.y) * Mathf.Rad2Deg;
            RelativeHeadingDeg = Mathf.DeltaAngle(heading, ship.HeadingDegrees);
            ComputeFutureCpa(ego, velocity, ship.PositionXZ, ship.GroundVelocity, out Tcpa, out Dcpa);
            DomainDistance = EvaluateShipDomain(ship.PositionXZ, ship.HeadingDegrees, ship.ShipDomain, ego);
            EncounterType = ClassifyEncounter(ego, velocity, heading, ship.PositionXZ, ship.GroundVelocity, ship.HeadingDegrees);
            HullLength = ship.Kinematics.hullLengthMeters;
            HullBeam = ship.Kinematics.hullBeamMeters;
        }
    }

    /// <summary>为单个 Arena 生成确定性的会遇与背景航线，管理船池及观测。</summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(-20), AddComponentMenu("USV/动态障碍物/动态障碍物调度器 (Dynamic Obstacle Director)")]
    public sealed class DynamicObstacleDirector : MonoBehaviour
    {
        [InspectorName("大型慢船预制体 (Large Slow Prefab)")] public GameObject largeSlowPrefab;
        [InspectorName("中型巡逻船预制体 (Medium Patrol Prefab)")] public GameObject mediumPatrolPrefab;
        [InspectorName("小型灵活船预制体 (Small Agile Prefab)")] public GameObject smallAgilePrefab;
        [InspectorName("通用预制体 (Default Ship Prefab)")] public GameObject defaultShipPrefab;
        [InspectorName("本艇 (Ego Transform)")] public Transform egoTransform;
        [InspectorName("本艇刚体 (Ego Rigidbody)")] public Rigidbody egoRigidbody;
        [InspectorName("海流环境 (Marine Environment)")] public MarineEnvironment marineEnvironment;
        [InspectorName("海面渲染器 (Water Renderer)")] public WaterRenderer waterRenderer;
        [InspectorName("岛礁层 (Island Mask)")] public LayerMask islandMask;
        [InspectorName("海域半尺寸 (Arena Half Size X Z)")] public Vector2 arenaHalfSizeXZ = new Vector2(60f, 60f);
        [InspectorName("初始航路点数 (Initial Waypoint Count)")] public int initialWaypointCount = 5;
        [InspectorName("续航航段长度范围 (Route Leg Length Range Meters)")] public Vector2 routeLegLengthRangeMeters = new Vector2(25f, 55f);
        [InspectorName("常规最大转角 (Route Max Turn Deg)")] public float routeMaxTurnDeg = 65f;
        [InspectorName("动态续航阈值 (Extend When Remaining At Most)")] public int extendThresholdWaypoints = 2;
        [InspectorName("航路点滚动上限 (Max Stored Waypoints)")] public int maxStoredWaypoints = 10;
        [Range(0f, 1f)]
        [InspectorName("课程难度 (Curriculum Difficulty)")] public float curriculumDifficulty = 1f;
        [InspectorName("船数范围 (Ship Count Range)")] public Vector2Int shipCountRange = new Vector2Int(2, 6);
        [InspectorName("最大定向会遇数 (Max Directed Encounters)")] public int maxDirectedEncounters = 2;
        [InspectorName("会遇时间范围 (Encounter Tcpa Range Sec)")] public Vector2 encounterTcpaRangeSec = new Vector2(8f, 18f);
        [InspectorName("有符号会遇距离 (Encounter Dcpa Range Meters)")] public Vector2 encounterDcpaRangeMeters = new Vector2(-4f, 4f);
        [InspectorName("本艇参考速度 (Ego Reference Speed Mps)")] public float egoReferenceSpeedMps = 1.8f;
        [InspectorName("本艇出生间距 (Min Spawn Separation Meters)")] public float minSpawnSeparationMeters = 14f;
        [InspectorName("他船出生间距 (Min Inter Ship Separation Meters)")] public float minInterShipSeparationMeters = 8f;
        [InspectorName("按航线航行权重 (Blind Weight)")] public float blindWeight = 0.55f;
        [InspectorName("规则避让权重 (Reactive Colregs Weight)")] public float reactiveColregsWeight = 0.30f;
        [InspectorName("主动避让权重 (Reactive Avoidance Weight)")] public float reactiveAvoidanceWeight = 0.15f;
        [InspectorName("对遇权重 (Head On Weight)")] public float headOnWeight = 1f;
        [InspectorName("右交叉权重 (Crossing Starboard Weight)")] public float crossingStarboardWeight = 1f;
        [InspectorName("左交叉权重 (Crossing Port Weight)")] public float crossingPortWeight = 1f;
        [InspectorName("追越权重 (Overtaking Weight)")] public float overtakingWeight = 1f;
        [InspectorName("中途机动概率 (Mid Route Event Probability)")] public float midRouteEventProbability = 0.2f;
        [InspectorName("启动时生成 (Auto Reset On Start)")] public bool autoResetOnStart;

        private sealed class PoolEntry
        {
            public GameObject prefab;
            public TargetShipArchetype archetype;
            public TargetShipPlant plant;
            public TargetShipGuidance guidance;
            public System.Random routeRng;
            public float clearanceRadius;
        }

        private static readonly float[] ProbeAnglesDeg = { 0f, 25f, -25f, 50f, -50f, 80f, -80f, 115f, -115f, 150f, -150f, 180f };
        private static readonly float[] ProbeScales = { 1f, 0.7f, 0.45f };
        private readonly List<PoolEntry> pool = new List<PoolEntry>();
        private readonly List<PoolEntry> activeEntries = new List<PoolEntry>();
        private readonly List<TargetShipPlant> ships = new List<TargetShipPlant>();
        private readonly List<Vector3> route = new List<Vector3>(16);
        private readonly Collider[] overlap = new Collider[1];
        private System.Random rng;
        private PhysicsScene physicsScene;
        private float manualTime;
        public IReadOnlyList<TargetShipPlant> ActiveShips => ships;

        private void Reset() => islandMask = LayerMask.GetMask("Island");

        private void OnValidate()
        {
            arenaHalfSizeXZ.x = ShipConfigBounds.AtLeast(arenaHalfSizeXZ.x, 0.1f);
            arenaHalfSizeXZ.y = ShipConfigBounds.AtLeast(arenaHalfSizeXZ.y, 0.1f);
            initialWaypointCount = Mathf.Clamp(initialWaypointCount, 2, 12);
            routeLegLengthRangeMeters.x = ShipConfigBounds.AtLeast(routeLegLengthRangeMeters.x, 4f);
            routeLegLengthRangeMeters.y = ShipConfigBounds.AtLeast(routeLegLengthRangeMeters.y, routeLegLengthRangeMeters.x);
            routeMaxTurnDeg = ShipConfigBounds.Between(routeMaxTurnDeg, 10f, 150f);
            extendThresholdWaypoints = Mathf.Clamp(extendThresholdWaypoints, 1, 13);
            maxStoredWaypoints = Mathf.Clamp(maxStoredWaypoints, Mathf.Max(initialWaypointCount, extendThresholdWaypoints + 3), 16);
            curriculumDifficulty = ShipConfigBounds.Between(curriculumDifficulty, 0f, 1f);
            shipCountRange.x = Mathf.Max(0, shipCountRange.x);
            shipCountRange.y = Mathf.Max(shipCountRange.x, shipCountRange.y);
            maxDirectedEncounters = Mathf.Max(0, maxDirectedEncounters);
            encounterTcpaRangeSec.x = ShipConfigBounds.AtLeast(encounterTcpaRangeSec.x, 0f);
            encounterTcpaRangeSec.y = ShipConfigBounds.AtLeast(encounterTcpaRangeSec.y, encounterTcpaRangeSec.x);
            if (float.IsNaN(encounterDcpaRangeMeters.x) || float.IsInfinity(encounterDcpaRangeMeters.x))
                encounterDcpaRangeMeters.x = 0f;
            encounterDcpaRangeMeters.y = ShipConfigBounds.AtLeast(encounterDcpaRangeMeters.y, encounterDcpaRangeMeters.x);
            egoReferenceSpeedMps = ShipConfigBounds.AtLeast(egoReferenceSpeedMps, 0.1f);
            minSpawnSeparationMeters = ShipConfigBounds.AtLeast(minSpawnSeparationMeters, 0f);
            minInterShipSeparationMeters = ShipConfigBounds.AtLeast(minInterShipSeparationMeters, 0f);
            blindWeight = ShipConfigBounds.AtLeast(blindWeight, 0f);
            reactiveColregsWeight = ShipConfigBounds.AtLeast(reactiveColregsWeight, 0f);
            reactiveAvoidanceWeight = ShipConfigBounds.AtLeast(reactiveAvoidanceWeight, 0f);
            headOnWeight = ShipConfigBounds.AtLeast(headOnWeight, 0f);
            crossingStarboardWeight = ShipConfigBounds.AtLeast(crossingStarboardWeight, 0f);
            crossingPortWeight = ShipConfigBounds.AtLeast(crossingPortWeight, 0f);
            overtakingWeight = ShipConfigBounds.AtLeast(overtakingWeight, 0f);
            midRouteEventProbability = ShipConfigBounds.Between(midRouteEventProbability, 0f, 1f);
        }

        private void Start()
        {
            if (autoResetOnStart) ResetEpisode(0);
        }

        private float Sample(float low, float high) => Mathf.Lerp(low, high, (float)rng.NextDouble());
        private float Sample(Vector2 range) => Sample(range.x, range.y);

        private int DrawWeight(float a, float b, float c, float d = 0f)
        {
            if (a < 0f || b < 0f || c < 0f || d < 0f || a + b + c + d <= 0f)
                throw new ArgumentException("权重必须非负且至少一个为正。");
            double x = rng.NextDouble() * (a + b + c + d);
            if (x < a) return 0;
            if (x < a + b) return 1;
            return x < a + b + c ? 2 : 3;
        }

        /// <summary>以给定种子重新生成本海域的完整回合。</summary>
        public void ResetEpisode(int episodeSeed)
        {
            if (egoTransform == null) throw new InvalidOperationException("调度器需要绑定本艇。");
            if (shipCountRange.x < 0 || shipCountRange.y < shipCountRange.x)
                throw new ArgumentException("船数范围无效。");
            DespawnAll();
            rng = new System.Random(episodeSeed);
            physicsScene = gameObject.scene.GetPhysicsScene();
            float simTime = Time.fixedTime;
            if (egoRigidbody == null) egoRigidbody = egoTransform.GetComponent<Rigidbody>();
            Physics.SyncTransforms();
            Vector3 egoVelocity = egoRigidbody != null ? egoRigidbody.linearVelocity : Vector3.zero;
            egoVelocity.y = 0f;
            float egoHeading = ForwardXZToHeading(egoTransform.forward);
            if (egoVelocity.magnitude < 0.5f) egoVelocity = HeadingToForwardXZ(egoHeading) * egoReferenceSpeedMps;
            int capacity = Mathf.RoundToInt(Mathf.Lerp(shipCountRange.x, shipCountRange.y, curriculumDifficulty));
            int count = rng.Next(shipCountRange.x, capacity + 1);
            int directed = Mathf.Min(count, Mathf.RoundToInt(curriculumDifficulty * maxDirectedEncounters));
            manualTime = simTime;
            for (int i = 0; i < count; i++)
            {
                var geometry = i < directed ? (EncounterGeometryType)(1 + DrawWeight(headOnWeight,
                    crossingStarboardWeight, crossingPortWeight, overtakingWeight)) : EncounterGeometryType.Background;
                if (!TrySpawn(geometry, egoHeading, egoVelocity, simTime))
                {
                    DespawnAll();
                    throw new InvalidOperationException($"种子 {episodeSeed} 请求 {count} 艘船，第 {i + 1} 艘的 {geometry} 构型无法满足当前海域与间距约束。");
                }
            }
        }

        private GameObject PrefabFor(TargetShipArchetype type)
        {
            GameObject prefab = type == TargetShipArchetype.LargeSlow ? largeSlowPrefab :
                type == TargetShipArchetype.MediumPatrol ? mediumPatrolPrefab : smallAgilePrefab;
            if (prefab == null) prefab = defaultShipPrefab;
            if (prefab == null) throw new InvalidOperationException("缺少船型或通用预制体：" + type);
            return prefab;
        }

        private ShipKinematicsConfig SampleKinematics(ArchetypeRandomRange r)
        {
            return new ShipKinematicsConfig
            {
                hullLengthMeters = Sample(r.lengthRange), hullBeamMeters = Sample(r.beamRange),
                cruiseSpeedMps = Sample(r.speedRange), minSpeedMps = 0f, maxSpeedMps = r.speedRange.y,
                yawTimeConstantSec = Sample(r.yawTauRange), maxYawRateDegPerSec = Sample(r.maxYawRateRange),
                speedTimeConstantSec = Sample(r.speedTauRange), maxAccelMps2 = Sample(r.maxAccelRange)
            };
        }

        private bool TrySpawn(EncounterGeometryType geometry, float egoHeading, Vector3 egoVelocity, float simTime)
        {
            for (int attempt = 0; attempt < 64; attempt++)
            {
                var type = (TargetShipArchetype)rng.Next(3);
                GameObject prefab = PrefabFor(type);
                var template = prefab.GetComponent<TargetShipPlant>();
                if (template == null || !prefab.TryGetComponent<TargetShipGuidance>(out var settings))
                    throw new InvalidOperationException("他船预制体根节点需要动力学与制导组件。");
                var ranges = ArchetypeRandomRange.DefaultFor(type);
                var k = SampleKinematics(ranges);
                float heading, time = 0f;
                Vector3 start;
                if (geometry == EncounterGeometryType.Background)
                {
                    start = RandomPoint();
                    heading = Sample(0f, 360f);
                }
                else
                {
                    float offset = geometry == EncounterGeometryType.HeadOn ? 180f :
                        geometry == EncounterGeometryType.CrossingStarboard ? -90f :
                        geometry == EncounterGeometryType.CrossingPort ? 90f : 0f;
                    heading = egoHeading + offset;
                    time = Sample(encounterTcpaRangeSec);
                    float miss = Sample(encounterDcpaRangeMeters);
                    Vector3 waterVelocity = HeadingToForwardXZ(heading) * k.cruiseSpeedMps;
                    start = egoTransform.position;
                    // 空间非均匀海流下迭代估计出生点处的对地速度，再验算实际 CPA。
                    Vector3 relative = Vector3.zero;
                    for (int j = 0; j < 4; j++)
                    {
                        relative = waterVelocity + CurrentAt(start, template, simTime) - egoVelocity;
                        start = egoTransform.position - relative * time + RightOf(relative.normalized) * miss;
                        start.y = transform.position.y;
                    }
                    Vector3 ground = waterVelocity + CurrentAt(start, template, simTime);
                    ComputeCpaTcpa(egoTransform.position, egoVelocity, start, ground, out float tcpa,
                        out _, out Vector3 a, out Vector3 b);
                    float signedMiss = Vector3.Dot(b - a, RightOf((ground - egoVelocity).normalized));
                    EncounterType actual = ClassifyEncounter(egoTransform.position, egoVelocity, egoHeading, start, ground, heading);
                    bool matches = actual == (EncounterType)geometry ||
                        (geometry == EncounterGeometryType.Overtaking && actual == EncounterType.Overtaken);
                    if (!matches || Mathf.Abs(tcpa - time) > 0.01f || Mathf.Abs(signedMiss - miss) > 0.01f ||
                        tcpa < encounterTcpaRangeSec.x - 0.001f || tcpa > encounterTcpaRangeSec.y + 0.001f)
                        continue;
                }
                float radius = 0.5f * Mathf.Sqrt(k.hullLengthMeters * k.hullLengthMeters + k.hullBeamMeters * k.hullBeamMeters);
                if (!SpawnClear(start, radius)) continue;
                Vector3 direction = HeadingToForwardXZ(heading) * k.cruiseSpeedMps + CurrentAt(start, template, simTime);
                float length = geometry == EncounterGeometryType.Background
                    ? Mathf.Min(Sample(routeLegLengthRangeMeters), Mathf.Min(arenaHalfSizeXZ.x, arenaHalfSizeXZ.y) - radius)
                    : Mathf.Max(Sample(15f, 28f), direction.magnitude * time + settings.guidance.waypointArrivalRadiusMeters + 2f);
                Vector3 end = start + direction.normalized * length;
                if (!((end - start).sqrMagnitude >= 1e-8f) || !ClearLeg(start, end, radius)) continue;
                route.Clear();
                route.Add(start);
                route.Add(end);
                var shipRouteRng = new System.Random(rng.Next());
                while (route.Count < initialWaypointCount)
                {
                    Vector3 last = route[route.Count - 1];
                    float prevHeading = ForwardXZToHeading(last - route[route.Count - 2]);
                    if (!TryFindNextWaypoint(last, prevHeading, radius, shipRouteRng, out Vector3 nextPoint)) break;
                    route.Add(nextPoint);
                }
                if (route.Count < initialWaypointCount) continue;
                PoolEntry entry = Acquire(type, prefab);
                TargetShipPlant plant = entry.plant;
                plant.kinematics = k;
                plant.shipDomain = ShipDomainConfig.FromHullSize(k.hullLengthMeters, k.hullBeamMeters);
                plant.currentEnvironment = marineEnvironment;
                plant.water = waterRenderer;
                plant.waterSurfaceY = transform.position.y;
                plant.autoStep = template.autoStep;
                plant.ResetState(start, heading, k.cruiseSpeedMps, simTime);
                TargetShipGuidance guidance = entry.guidance;
                guidance.autoStep = settings.autoStep;
                guidance.guidance.loopRoute = false;
                guidance.guidance.behaviorMode = (TargetShipBehaviorMode)DrawWeight(blindWeight, reactiveColregsWeight, reactiveAvoidanceWeight);
                guidance.ouNoise.speedSigmaMps = ranges.ouSpeedSigma;
                guidance.ouNoise.headingSigmaDeg = ranges.ouHeadingSigmaDeg;
                guidance.islandMask = islandMask;
                guidance.BindEgo(egoTransform, egoRigidbody);
                guidance.SetRoute(route, k.cruiseSpeedMps, rng.Next());
                guidance.ConfigureMidRouteEvent(rng.NextDouble() < midRouteEventProbability, Sample(5f, 18f),
                    Sample(-25f, 25f), Sample(0.6f, 1.15f));
                entry.routeRng = shipRouteRng;
                entry.clearanceRadius = radius;
                activeEntries.Add(entry);
                ships.Add(plant);
                return true;
            }
            return false;
        }

        private Vector3 CurrentAt(Vector3 point, TargetShipPlant template, float simTime) =>
            template.coupleOceanCurrent && marineEnvironment != null ? marineEnvironment.SampleCurrent(point, simTime) : Vector3.zero;

        private Vector3 RandomPoint() => transform.position + new Vector3(Sample(-arenaHalfSizeXZ.x, arenaHalfSizeXZ.x),
            0f, Sample(-arenaHalfSizeXZ.y, arenaHalfSizeXZ.y));

        private bool Inside(Vector3 point, float radius)
        {
            Vector3 d = point - transform.position;
            return Mathf.Abs(d.x) + radius <= arenaHalfSizeXZ.x && Mathf.Abs(d.z) + radius <= arenaHalfSizeXZ.y;
        }

        private bool SpawnClear(Vector3 point, float radius)
        {
            if (!Inside(point, radius) || physicsScene.OverlapSphere(point, radius, overlap, islandMask,
                QueryTriggerInteraction.Ignore) != 0) return false;
            Vector3 delta = point - egoTransform.position;
            delta.y = 0f;
            if (delta.magnitude < minSpawnSeparationMeters) return false;
            for (int i = 0; i < ships.Count; i++)
                if (Vector3.Distance(point, ships[i].PositionXZ) < minInterShipSeparationMeters) return false;
            return true;
        }

        private bool ClearLeg(Vector3 start, Vector3 end, float radius)
        {
            Vector3 leg = end - start;
            return Inside(end, radius) &&
                physicsScene.OverlapSphere(start, radius, overlap, islandMask, QueryTriggerInteraction.Ignore) == 0 &&
                !physicsScene.SphereCast(start, radius, leg.normalized, out _, leg.magnitude, islandMask, QueryTriggerInteraction.Ignore);
        }

        private bool TryFindNextWaypoint(Vector3 from, float prevHeadingDeg, float clearanceRadius,
            System.Random routeRng, out Vector3 nextPoint)
        {
            float preferredHeading = prevHeadingDeg + Mathf.Lerp(-routeMaxTurnDeg, routeMaxTurnDeg, (float)routeRng.NextDouble());
            Vector3 local = from - transform.position;
            if (Mathf.Abs(local.x) > 0.7f * arenaHalfSizeXZ.x || Mathf.Abs(local.z) > 0.7f * arenaHalfSizeXZ.y)
            {
                float centerHeading = ForwardXZToHeading(-local) + Mathf.Lerp(-25f, 25f, (float)routeRng.NextDouble());
                preferredHeading = Mathf.LerpAngle(preferredHeading, centerHeading, 0.75f);
            }
            float targetLeg = Mathf.Min(Mathf.Lerp(routeLegLengthRangeMeters.x, routeLegLengthRangeMeters.y,
                (float)routeRng.NextDouble()), arenaHalfSizeXZ.magnitude);
            float arenaSpan = Mathf.Max(2f, Mathf.Min(arenaHalfSizeXZ.x, arenaHalfSizeXZ.y) - clearanceRadius);
            float minLeg = Mathf.Min(Mathf.Max(clearanceRadius * 2.5f, 8f), arenaSpan);
            float sign = routeRng.Next(2) == 0 ? 1f : -1f;
            for (int i = 0; i < ProbeScales.Length; i++)
            {
                float length = Mathf.Max(targetLeg * ProbeScales[i], minLeg);
                for (int j = 0; j < ProbeAnglesDeg.Length; j++)
                {
                    Vector3 candidate = from + HeadingToForwardXZ(preferredHeading + ProbeAnglesDeg[j] * sign) * length;
                    if (!ClearLeg(from, candidate, clearanceRadius)) continue;
                    nextPoint = candidate;
                    return true;
                }
            }
            nextPoint = default;
            return false;
        }

        private PoolEntry Acquire(TargetShipArchetype type, GameObject prefab)
        {
            for (int i = 0; i < pool.Count; i++)
            {
                var p = pool[i];
                if (p.archetype == type && p.prefab == prefab && !p.plant.gameObject.activeSelf)
                {
                    p.plant.gameObject.SetActive(true);
                    return p;
                }
            }
            GameObject instance = Instantiate(prefab, transform);
            instance.SetActive(true);
            var entry = new PoolEntry { archetype = type, prefab = prefab, plant = instance.GetComponent<TargetShipPlant>(),
                guidance = instance.GetComponent<TargetShipGuidance>() };
            pool.Add(entry);
            return entry;
        }

        /// <summary>停用本回合的船只，保留池供后续回合复用。</summary>
        public void DespawnAll()
        {
            for (int i = 0; i < ships.Count; i++) ships[i].gameObject.SetActive(false);
            ships.Clear();
            activeEntries.Clear();
        }

        private void FixedUpdate() => ExtendRoutesIfNeeded(autoStepOnly: true);

        private void ExtendRoutesIfNeeded(bool autoStepOnly = false)
        {
            int cap = Mathf.Clamp(maxStoredWaypoints, 3, 16);
            for (int i = 0; i < activeEntries.Count; i++)
            {
                PoolEntry entry = activeEntries[i];
                TargetShipGuidance guide = entry.guidance;
                if (guide.guidance.loopRoute || (autoStepOnly && !guide.autoStep)) continue;
                while (guide.RemainingWaypoints <= extendThresholdWaypoints &&
                    guide.Waypoints.Count - guide.CurrentSegmentIndex < cap)
                {
                    if (!TryFindNextWaypoint(guide.LastWaypoint, guide.LastLegHeadingDeg, entry.clearanceRadius,
                        entry.routeRng, out Vector3 nextPoint)) break;
                    guide.AppendWaypoint(nextPoint, cap);
                }
            }
        }

        /// <summary>切换本回合至手动步进并前进一步，物理场景由调用方统一模拟。</summary>
        public void StepAll(float dt)
        {
            if (dt <= 0f) throw new ArgumentOutOfRangeException(nameof(dt));
            ExtendRoutesIfNeeded();
            manualTime += dt;
            for (int i = 0; i < activeEntries.Count; i++)
            {
                PoolEntry entry = activeEntries[i];
                entry.guidance.autoStep = entry.plant.autoStep = false;
                entry.guidance.StepGuidance(dt);
                entry.plant.StepPhysics(dt, manualTime);
            }
        }

        /// <summary>按距离升序写入缓冲区，缓冲区满时只保留最近船只。</summary>
        public int FillNearestObservations(Vector3 egoPos, float egoHeadingDeg, Vector3 egoVelocity, float maxRange,
            TargetShipObservation[] buffer)
        {
            Vector3 forward = HeadingToForwardXZ(egoHeadingDeg), right = RightOf(forward);
            int count = 0;
            for (int i = 0; i < ships.Count && buffer.Length > 0; i++)
            {
                var obs = new TargetShipObservation(ships[i], egoPos, egoHeadingDeg, egoVelocity, forward, right);
                if (obs.Distance > maxRange || (count == buffer.Length && obs.Distance >= buffer[count - 1].Distance)) continue;
                int insert = Mathf.Min(count, buffer.Length - 1);
                while (insert > 0 && buffer[insert - 1].Distance > obs.Distance)
                {
                    buffer[insert] = buffer[insert - 1];
                    insert--;
                }
                buffer[insert] = obs;
                count = Mathf.Min(count + 1, buffer.Length);
            }
            return count;
        }

        /// <summary>分别取最小距离、归一化域距与未来 DCPA；时间关联至最小 DCPA，空集距离为正无穷。</summary>
        public void EvaluateMinSafetyMetrics(Vector3 egoPos, Vector3 egoVelocity,
            out float minDistance, out float minDomainDistance, out float minFutureDcpa, out float associatedTcpa)
        {
            minDistance = minDomainDistance = minFutureDcpa = float.PositiveInfinity;
            associatedTcpa = 0f;
            for (int i = 0; i < ships.Count; i++)
            {
                TargetShipPlant ship = ships[i];
                Vector3 d = ship.PositionXZ - egoPos;
                d.y = 0f;
                minDistance = Mathf.Min(minDistance, d.magnitude);
                minDomainDistance = Mathf.Min(minDomainDistance, EvaluateShipDomain(ship.PositionXZ, ship.HeadingDegrees, ship.ShipDomain, egoPos));
                ComputeFutureCpa(egoPos, egoVelocity, ship.PositionXZ, ship.GroundVelocity, out float t, out float distance);
                if (distance >= minFutureDcpa) continue;
                minFutureDcpa = distance;
                associatedTcpa = t;
            }
        }
    }
}
