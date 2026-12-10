using System;
using UnityEngine;

namespace USV.Simulation
{
    public enum EncounterType { None = 0, HeadOn = 1, CrossingStarboard = 2, CrossingPort = 3, Overtaking = 4, Overtaken = 5 }

    /// <summary>水平航向、会遇几何与随机过程。航向从世界 +Z 顺时针计量。</summary>
    public static class VesselEncounterMath
    {
        public static Vector3 HeadingToForwardXZ(float headingDeg)
        {
            float rad = headingDeg * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
        }

        public static float ForwardXZToHeading(Vector3 dir) =>
            Mathf.Repeat(Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg, 360f);

        internal static Vector3 RightOf(Vector3 forward) => new Vector3(forward.z, 0f, -forward.x);

        /// <summary>匀速外推的水平最近会遇点，负 TCPA 表示已经过会遇点。</summary>
        public static void ComputeCpaTcpa(Vector3 posA, Vector3 velA, Vector3 posB, Vector3 velB,
            out float tcpa, out float dcpa, out Vector3 cpaPosA, out Vector3 cpaPosB)
        {
            posA.y = posB.y = velA.y = velB.y = 0f;
            Vector3 dp = posB - posA, dv = velB - velA;
            tcpa = dv.sqrMagnitude < 1e-8f ? 0f : -Vector3.Dot(dp, dv) / dv.sqrMagnitude;
            cpaPosA = posA + velA * tcpa;
            cpaPosB = posB + velB * tcpa;
            dcpa = Vector3.Distance(cpaPosA, cpaPosB);
        }

        /// <summary>只考虑当前及未来的最近距离。</summary>
        public static void ComputeFutureCpa(Vector3 posA, Vector3 velA, Vector3 posB, Vector3 velB,
            out float futureTcpa, out float futureDcpa)
        {
            ComputeCpaTcpa(posA, velA, posB, velB, out futureTcpa, out futureDcpa, out _, out _);
            if (futureTcpa >= 0f) return;
            futureTcpa = 0f;
            Vector3 dp = posB - posA;
            dp.y = 0f;
            futureDcpa = dp.magnitude;
        }

        /// <summary>按水平对地速度、相对舷角及首向依次判定追越、对遇与交叉。</summary>
        public static EncounterType ClassifyEncounter(Vector3 ownPos, Vector3 ownVel, float ownHeadingDeg,
            Vector3 targetPos, Vector3 targetVel, float targetHeadingDeg)
        {
            Vector3 dp = targetPos - ownPos;
            dp.y = ownVel.y = targetVel.y = 0f;
            if (dp.sqrMagnitude < 1e-8f) return EncounterType.None;
            float bearing = ForwardXZToHeading(dp);
            float relBearingOwn = Mathf.DeltaAngle(ownHeadingDeg, bearing);
            float relBearingTarget = Mathf.DeltaAngle(targetHeadingDeg, bearing + 180f);
            float closingSpeed = -Vector3.Dot(dp.normalized, targetVel - ownVel);
            if (closingSpeed > 1e-3f)
            {
                if (Mathf.Abs(relBearingTarget) > 112.5f && Vector3.Dot(ownVel, dp) > 0f)
                    return EncounterType.Overtaking;
                if (Mathf.Abs(relBearingOwn) > 112.5f && Vector3.Dot(targetVel, -dp) > 0f)
                    return EncounterType.Overtaken;
            }
            if (Mathf.Abs(relBearingOwn) <= 15f && Mathf.Abs(Mathf.DeltaAngle(ownHeadingDeg, targetHeadingDeg + 180f)) <= 15f)
                return EncounterType.HeadOn;
            if (relBearingOwn > 0f && relBearingOwn <= 112.5f) return EncounterType.CrossingStarboard;
            if (relBearingOwn < 0f && relBearingOwn >= -112.5f) return EncounterType.CrossingPort;
            return EncounterType.None;
        }

        /// <summary>点到船心的分象限归一化距离，1 为安全域边界。</summary>
        public static float EvaluateShipDomain(Vector3 shipPos, float shipHeadingDeg, ShipDomainConfig domain,
            Vector3 queryWorldPos)
        {
            Vector3 forward = HeadingToForwardXZ(shipHeadingDeg), delta = queryWorldPos - shipPos;
            float x = Vector3.Dot(delta, RightOf(forward)), z = Vector3.Dot(delta, forward);
            x /= x >= 0f ? domain.starboardMeters : domain.portMeters;
            z /= z >= 0f ? domain.foreMeters : domain.aftMeters;
            return Mathf.Sqrt(x * x + z * z);
        }

        /// <summary>精确离散 OU 转移。零步长保持状态，零方差仅衰减，零相关时间独立重采样。</summary>
        public static float StepOu(float current, float dt, float tau, float sigma, float maxAbs, System.Random rng)
        {
            if (dt <= 0f) return Mathf.Clamp(current, -maxAbs, maxAbs);
            double decay = tau > 0f ? Math.Exp(-(double)dt / tau) : 0d;
            double next = current * decay;
            if (sigma > 0f)
            {
                double z = Math.Sqrt(-2d * Math.Log(1d - rng.NextDouble())) *
                    Math.Cos(2d * Math.PI * rng.NextDouble());
                next += sigma * Math.Sqrt(1d - decay * decay) * z;
            }
            return Mathf.Clamp((float)next, -maxAbs, maxAbs);
        }
    }
}
