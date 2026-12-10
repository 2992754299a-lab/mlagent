using System;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static USV.Simulation.VesselEncounterMath;

namespace USV.Simulation.Editor
{
    /// <summary>在独立物理场景中手动步进，验证动力学、会遇、雷达和船池。</summary>
    public static class DynamicObstacleVerification
    {
        private const float Dt = 0.05f;

        /// <summary>从播放模式菜单运行全部物理与逻辑断言。</summary>
        [MenuItem("USV/Dynamic Obstacles/Run Verification (Play Mode)")]
        public static void Run()
        {
            if (!Application.isPlaying) throw new InvalidOperationException("请先进入 Play Mode。");
            var scene = SceneManager.CreateScene("Powered ships " + Guid.NewGuid().ToString("N"),
                new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            try
            {
                var vessel = Create(scene, "Dynamics and guidance");
                var plant = vessel.AddComponent<TargetShipPlant>();
                var guide = vessel.AddComponent<TargetShipGuidance>();
                plant.autoStep = guide.autoStep = false;
                guide.ouNoise.enabled = false;
                guide.islandMask = LayerMask.GetMask("Island");
                PhysicsScene physics = scene.GetPhysicsScene();
                TestDynamics(plant, physics);
                var sea = Create(scene, "Current").AddComponent<MarineEnvironment>();
                TestCurrentAndIlos(plant, guide, sea, physics);
                TestIsland(scene, plant, guide, physics);
                TestEncounterAndRoute(scene, plant, guide);
                vessel.SetActive(false);
                TestDirector(scene);
                Debug.Log("Dynamic obstacle verification PASS");
            }
            finally { SceneManager.UnloadSceneAsync(scene); }
        }

        private static GameObject Create(Scene scene, string name)
        {
            var obj = new GameObject(name);
            SceneManager.MoveGameObjectToScene(obj, scene);
            return obj;
        }

        private static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("Dynamic obstacle verification: " + name);
        }

        private static void Near(float actual, float expected, float tolerance, string name)
        {
            if (!(Mathf.Abs(actual - expected) <= tolerance))
                throw new InvalidOperationException(name + ": " + actual + " / " + expected);
        }

        private static void TestDynamics(TargetShipPlant plant, PhysicsScene physics)
        {
            plant.ResetState(Vector3.zero, 0f, 0f);
            var body = plant.GetComponent<Rigidbody>();
            plant.SetCommand(1f, 2.2f);
            for (int i = 1; i <= 400; i++)
            {
                Vector3 prev = plant.PositionXZ;
                float oldSpeed = plant.SurgeSpeedMps;
                plant.StepPhysics(Dt, i * Dt);
                physics.Simulate(Dt);
                float rate = plant.Kinematics.maxYawRateDegPerSec * (1f - Mathf.Exp(-i * Dt / plant.Kinematics.yawTimeConstantSec));
                Near(plant.YawRateDegPerSec, rate, 0.001f, "Nomoto step");
                float change = Mathf.Min((2.2f - oldSpeed) * (1f - Mathf.Exp(-Dt / plant.Kinematics.speedTimeConstantSec)),
                    plant.Kinematics.maxAccelMps2 * Dt);
                Near(plant.SurgeSpeedMps - oldSpeed, change, 0.00001f, "speed step");
                Near((body.position - prev).magnitude, Dt * plant.SurgeSpeedMps, 0.0001f, "physical displacement");
                Near((body.position - plant.PositionXZ).magnitude, 0f, 0.0001f, "rigidbody pose");
            }
            Near(plant.SurgeSpeedMps, 2.2f, 0.001f, "steady speed");
        }

        private static void TestCurrentAndIlos(TargetShipPlant plant, TargetShipGuidance guide, MarineEnvironment sea,
            PhysicsScene physics)
        {
            sea.currentSpeedMps = 0.15f;
            sea.currentHeadingDegrees = 90f;
            plant.currentEnvironment = sea;
            var origin = Vector3.right * 2f;
            plant.ResetState(origin, 0f, 1.9f);
            plant.StepPhysics(Dt, 0f);
            physics.Simulate(Dt);
            Near((plant.GroundVelocity - new Vector3(0.15f, 0f, 1.9f)).magnitude, 0f, 0.0001f, "current vector");
            Near((plant.PositionXZ - origin - plant.GroundVelocity * Dt).magnitude, 0f, 0.0001f, "drift");
            var route = new[] { Vector3.zero, Vector3.forward * 1800f };
            for (int side = -1; side <= 1; side += 2)
            {
                plant.ResetState(origin * side, 0f, 1.9f);
                guide.SetRoute(route, 1.9f, 1);
                guide.StepGuidance(Dt);
                Check(side * plant.CommandedRudder < 0f, "ILOS signed cross-track feedback");
            }
            for (int i = 0; i < 10000; i++)
            {
                guide.StepGuidance(Dt);
                plant.StepPhysics(Dt, i * Dt);
                physics.Simulate(Dt);
                if (i > 9500) Near(plant.PositionXZ.x, 0f, 0.04f, "steady cross-track error");
            }
            Near(Mathf.DeltaAngle(0f, plant.HeadingDegrees), -Mathf.Asin(0.15f / 1.9f) * Mathf.Rad2Deg,
                0.2f, "up-current heading");
        }

        private static void TestIsland(Scene scene, TargetShipPlant plant, TargetShipGuidance guide, PhysicsScene physics)
        {
            plant.currentEnvironment = null;
            var island = Create(scene, "Island");
            island.layer = LayerMask.NameToLayer("Island");
            island.transform.position = Vector3.forward * 15f;
            var box = island.AddComponent<BoxCollider>();
            box.size = new Vector3(3f, 5f, 3f);
            var hull = plant.gameObject.AddComponent<BoxCollider>();
            hull.size = new Vector3(plant.Kinematics.hullBeamMeters, 0.5f, plant.Kinematics.hullLengthMeters);
            plant.ResetState(Vector3.zero, 0f, 1.9f);
            guide.SetRoute(new[] { Vector3.zero, Vector3.forward * 80f }, 1.9f, 9);
            Physics.SyncTransforms();
            float maxDeviation = 0f;
            var body = plant.GetComponent<Rigidbody>();
            for (int i = 0; i < 700; i++)
            {
                guide.StepGuidance(Dt);
                plant.StepPhysics(Dt, i * Dt);
                physics.Simulate(Dt);
                Check(!Physics.ComputePenetration(hull, body.position, body.rotation, box, island.transform.position,
                    Quaternion.identity, out _, out _), "island penetration at " + body.position);
                maxDeviation = Mathf.Max(maxDeviation, Mathf.Abs(body.position.x));
            }
            Check(maxDeviation > 2f && body.position.z > 25f, "island bypass and forward progress");
            island.SetActive(false);
        }

        private static void TestEncounterAndRoute(Scene scene, TargetShipPlant plant, TargetShipGuidance guide)
        {
            // 目标沿 +Z 行驶，追船从其左后方以 80° 航向斜向追近。
            Vector3 stern = new Vector3(-6f, 50f, -8f);
            Vector3 fast = HeadingToForwardXZ(80f) * 3f;
            Check(ClassifyEncounter(stern, fast, 80f, Vector3.zero, Vector3.forward, 0f) == EncounterType.Overtaking,
                "oblique overtaking");
            Check(ClassifyEncounter(Vector3.zero, Vector3.forward, 0f, stern, fast, 80f) == EncounterType.Overtaken,
                "oblique overtaken");
            Check(ClassifyEncounter(Vector3.zero, Vector3.forward, 0f, stern, Vector3.up, 80f) == EncounterType.None,
                "opening stern contact");
            Check(ClassifyEncounter(Vector3.zero, fast, 0f, Vector3.up, -fast, 180f) == EncounterType.None,
                "coincident horizontal positions");

            var route = new[] { Vector3.zero, Vector3.forward * 80f };
            guide.SetRoute(route, 2f, 5);
            foreach (var invalid in new Vector3[][] { null, new[] { Vector3.zero },
                new[] { Vector3.right, Vector3.forward, Vector3.forward + Vector3.up },
                new[] { Vector3.right, Vector3.forward, Vector3.right } })
            {
                bool rejected = false;
                try { guide.SetRoute(invalid, 0.5f, 9); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected && guide.Waypoints.Count == 2 && guide.Waypoints[0] == route[0] &&
                    guide.Waypoints[1] == route[1], "invalid route preserves original");
            }

            var contact = Create(scene, "Encounter contact");
            contact.transform.SetPositionAndRotation(Vector3.forward * 12f, Quaternion.Euler(0f, 180f, 0f));
            var stationary = contact.AddComponent<Rigidbody>();
            stationary.isKinematic = true;
            guide.BindEgo(contact.transform, stationary);
            guide.guidance.behaviorMode = TargetShipBehaviorMode.ReactiveColregs;
            guide.guidance.reactionDelaySec = 2f * Dt;
            plant.ResetState(Vector3.zero, 0f, 2f);
            guide.StepGuidance(Dt);
            Near(plant.CommandedSpeedMps, 2f, 0.001f, "reaction delay");
            guide.StepGuidance(Dt);
            float reduced = 2f * guide.guidance.avoidanceSpeedFactor;
            Check(plant.CommandedRudder > 0f, "head-on starboard turn");
            Near(plant.CommandedSpeedMps, reduced, 0.001f, "give way");
            plant.ResetState(Vector3.zero, 180f, 2f);
            contact.transform.position = Vector3.right * 2f;
            guide.StepGuidance(Dt);
            Near(plant.CommandedSpeedMps, reduced, 0.001f, "abeam but not clear");
            contact.transform.position = Vector3.forward * 10f;
            guide.StepGuidance(Dt);
            Near(plant.CommandedSpeedMps, reduced, 0.001f, "return course still conflicts");
            plant.ResetState(Vector3.zero, 0f, 2f);
            contact.transform.position = Vector3.back * 10f;
            guide.StepGuidance(Dt);
            Near(plant.CommandedSpeedMps, 2f, 0.001f, "past and clear");
            Near(plant.CommandedRudder, 0f, 0.001f, "resume route");
        }

        private static string Snapshot(DynamicObstacleDirector director)
        {
            var signature = new StringBuilder();
            foreach (var ship in director.ActiveShips)
            {
                var guide = ship.GetComponent<TargetShipGuidance>();
                signature.Append(ship.name).Append(JsonUtility.ToJson(ship.Kinematics))
                    .Append(ship.PositionXZ.ToString("R")).Append(ship.HeadingDegrees.ToString("R"))
                    .Append(JsonUtility.ToJson(guide.guidance)).Append(JsonUtility.ToJson(guide.ouNoise));
                foreach (var point in guide.Waypoints) signature.Append(point.ToString("R"));
            }
            return signature.ToString();
        }

        private static void TestDirector(Scene scene)
        {
            var director = Create(scene, "Arena").AddComponent<DynamicObstacleDirector>();
            director.islandMask = LayerMask.GetMask("Island");
            director.transform.position = new Vector3(200f, 0f, -100f);
            var ego = Create(scene, "Ego");
            ego.transform.SetPositionAndRotation(director.transform.position, Quaternion.Euler(0f, 90f, 0f));
            ego.AddComponent<Rigidbody>().isKinematic = true;
            director.egoTransform = ego.transform;
            var template = Create(scene, "Ship template");
            template.AddComponent<BoxCollider>();
            template.AddComponent<TargetShipPlant>().autoStep = false;
            template.AddComponent<TargetShipGuidance>().autoStep = false;
            template.SetActive(false);
            director.defaultShipPrefab = template;
            director.shipCountRange = new Vector2Int(4, 4);
            director.ResetEpisode(17);
            Check(director.ActiveShips.Count == 4, "four ships");
            string initial = Snapshot(director);
            var first = director.ActiveShips[0];
            director.StepAll(Dt);
            director.ResetEpisode(17);
            Check(initial == Snapshot(director) && director.ActiveShips[0] == first, "seed replay and pool reuse");
            director.ResetEpisode(18);
            Check(initial != Snapshot(director), "distinct seeds");

            director.shipCountRange = Vector2Int.one;
            director.maxDirectedEncounters = 1;
            director.encounterTcpaRangeSec = new Vector2(16f, 18f);
            director.encounterDcpaRangeMeters = new Vector2(-2f, -1f);
            for (int kind = 1; kind <= 4; kind++)
            {
                director.headOnWeight = kind == 1 ? 1f : 0f;
                director.crossingStarboardWeight = kind == 2 ? 1f : 0f;
                director.crossingPortWeight = kind == 3 ? 1f : 0f;
                director.overtakingWeight = kind == 4 ? 1f : 0f;
                director.ResetEpisode(18 + kind);
                Check(director.ActiveShips.Count == 1, "directed ship generated");
                var ship = director.ActiveShips[0];
                Vector3 velocity = ego.transform.forward * director.egoReferenceSpeedMps;
                ComputeCpaTcpa(ego.transform.position, velocity, ship.PositionXZ, ship.GroundVelocity,
                    out float time, out float distance, out Vector3 a, out Vector3 b);
                Vector3 rel = (ship.GroundVelocity - velocity).normalized;
                float signed = Vector3.Dot(b - a, new Vector3(rel.z, 0f, -rel.x));
                Check(time >= 15.999f && time <= 18.001f && distance >= 0.999f && signed >= -2.001f && signed <= -0.999f,
                    "directed CPA " + kind);
                var actual = ClassifyEncounter(ego.transform.position, velocity, 90f, ship.PositionXZ, ship.GroundVelocity, ship.HeadingDegrees);
                Check(Vector3.Distance(ship.PositionXZ, ego.transform.position) >= director.minSpawnSeparationMeters &&
                    (actual == (EncounterType)kind || (kind == 4 && actual == EncounterType.Overtaken)),
                    "directed bearing and separation " + kind);
            }

            director.shipCountRange = new Vector2Int(2, 2);
            director.maxDirectedEncounters = 0;
            director.ResetEpisode(22);
            var near = director.ActiveShips[1];
            director.ActiveShips[0].ResetState(ego.transform.position + Vector3.right * 30f, 270f, 1f);
            near.ResetState(ego.transform.position + Vector3.right * 12f, 270f, 1f);
            Physics.SyncTransforms();
            var sensor = ego.AddComponent<VesselLidar>();
            sensor.ScanNow();
            Check(sensor.Samples[0].Category == RadarCategory.DynamicObstacle, "LiDAR semantic category");
            Near(sensor.Samples[0].Distance, 11.5f, 0.01f, "LiDAR nearest hull");
            near.ResetState(near.PositionXZ + Vector3.back * 3f, 270f, 1f);
            var buffer = new TargetShipObservation[2];
            Vector3 ownVelocity = Vector3.right * 2f;
            int count = director.FillNearestObservations(ego.transform.position, 90f, ownVelocity, 40f, buffer);
            Check(count == 2 && buffer[0].Distance < buffer[1].Distance, "sorted observations");
            var obs = buffer[0];
            Near((obs.RelativePositionXZ - new Vector2(3f, 12f)).magnitude, 0f, 0.001f, "body position");
            Near((obs.RelativeVelocityXZ - new Vector2(0f, -3f)).magnitude, 0f, 0.001f, "body velocity");
            Near(obs.Tcpa, 4f, 0.001f, "observed TCPA");
            Near(obs.Dcpa, 3f, 0.001f, "observed DCPA");
            Near(obs.RelativeBearingDeg, Mathf.Atan2(3f, 12f) * Mathf.Rad2Deg, 0.001f, "relative bearing");
            var closest = new TargetShipObservation[1];
            count = director.FillNearestObservations(ego.transform.position, 90f, ownVelocity, 40f, closest);
            Check(count == 1 && closest[0].Distance == obs.Distance, "bounded observations");
            director.EvaluateMinSafetyMetrics(ego.transform.position, ownVelocity, out float min, out float domain,
                out float dcpa, out float tcpa);
            Near(min, obs.Distance, 0.001f, "minimum distance");
            Near(domain, Mathf.Min(buffer[0].DomainDistance, buffer[1].DomainDistance), 0.001f, "minimum domain");
            Near(dcpa, 0f, 0.001f, "minimum future DCPA");
            Near(tcpa, 10f, 0.001f, "associated TCPA");
            TestMovingEncounter(scene, director);
            TestStepAllocations(director, buffer);
            director.DespawnAll();
            Check(!near.gameObject.activeSelf && director.ActiveShips.Count == 0, "despawn");
        }

        private static void TestMovingEncounter(Scene scene, DynamicObstacleDirector director)
        {
            float now = Time.fixedTime;
            Check(now > 0f, "nonzero physics clock");
            var sea = Create(scene, "Tidal current").AddComponent<MarineEnvironment>();
            var field = sea.gameObject.AddComponent<ProceduralCurrentField>();
            sea.proceduralCurrent = field;
            field.tidalCurrent.enabled = true;
            field.tidalCurrent.amplitudeMps = 0.6f;
            field.tidalCurrent.headingDegrees = 90f;
            field.tidalCurrent.periodSeconds = Mathf.Max(1f, now * 4f);
            field.tidalCurrent.phaseRadians = 0f;
            director.marineEnvironment = sea;
            Rigidbody ego = director.egoRigidbody;
            ego.isKinematic = false;
            ego.useGravity = false;
            ego.linearVelocity = new Vector3(2.6f, 0f, 0.4f);
            director.shipCountRange = Vector2Int.one;
            director.maxDirectedEncounters = 1;
            director.overtakingWeight = 0f;
            director.crossingStarboardWeight = 1f;
            director.encounterTcpaRangeSec = Vector2.one * 10f;
            director.encounterDcpaRangeMeters = Vector2.one * 2f;
            director.ResetEpisode(39);
            var ship = director.ActiveShips[0];
            Vector3 start = ship.PositionXZ;
            Vector3 current = sea.SampleCurrent(start, now);
            Check((current - sea.SampleCurrent(start, 0f)).magnitude > 0.001f, "distinguishable tidal clocks");
            Near((current - ship.CurrentVelocity).magnitude, 0f, 0.00001f, "reset clock");
            Vector3 ground = HeadingToForwardXZ(ship.HeadingDegrees) * ship.SurgeSpeedMps + current;
            ComputeCpaTcpa(ego.position, ego.linearVelocity, start, ground, out float time, out _, out Vector3 a, out Vector3 b);
            Vector3 relative = (ground - ego.linearVelocity).normalized;
            Near(time, 10f, 0.001f, "moving ego TCPA");
            Near(Vector3.Dot(b - a, new Vector3(relative.z, 0f, -relative.x)), 2f, 0.001f, "moving ego signed DCPA");
            Check(ClassifyEncounter(ego.position, ego.linearVelocity, 90f, start, ground, ship.HeadingDegrees) ==
                EncounterType.CrossingStarboard, "moving ego crossing");
            director.StepAll(Dt);
            Near((ship.CurrentVelocity - sea.SampleCurrent(start, now + Dt)).magnitude, 0f, 0.00001f, "manual step clock");
        }

        private static void TestStepAllocations(DynamicObstacleDirector director, TargetShipObservation[] buffer)
        {
            Vector3 ego = director.egoTransform.position;
            // 第一轮预热托管与原生绑定，第二轮只测运行时接口。
            for (int pass = 0; pass < 2; pass++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 64; i++)
                {
                    director.StepAll(Dt);
                    director.FillNearestObservations(ego, 90f, Vector3.zero, 50f, buffer);
                    director.EvaluateMinSafetyMetrics(ego, Vector3.zero, out _, out _, out _, out _);
                }
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                if (pass == 1) Check(bytes == 0, "managed allocations in 64 steps: " + bytes);
            }
        }
    }
}
