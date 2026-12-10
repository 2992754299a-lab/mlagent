using System;
using UnityEngine;

namespace USV.Simulation
{
    public enum TargetShipArchetype { LargeSlow = 0, MediumPatrol = 1, SmallAgile = 2 }
    public enum TargetShipBehaviorMode { BlindRoute = 0, ReactiveColregs = 1, ReactiveAvoidance = 2 }
    public enum EncounterGeometryType { Background = 0, HeadOn = 1, CrossingStarboard = 2, CrossingPort = 3, Overtaking = 4 }

    /// <summary>Inspector 数值修正，非有限输入重置到允许的下界。</summary>
    internal static class ShipConfigBounds
    {
        internal static float AtLeast(float value, float min) =>
            float.IsNaN(value) || float.IsInfinity(value) ? min : Mathf.Max(value, min);

        internal static float Between(float value, float min, float max) => Mathf.Min(AtLeast(value, min), max);
    }

    /// <summary>船体尺度与一阶动力学参数。</summary>
    [Serializable]
    public struct ShipKinematicsConfig
    {
        internal void Validate()
        {
            minSpeedMps = ShipConfigBounds.AtLeast(minSpeedMps, 0f);
            maxSpeedMps = ShipConfigBounds.AtLeast(maxSpeedMps, minSpeedMps);
            cruiseSpeedMps = ShipConfigBounds.Between(cruiseSpeedMps, minSpeedMps, maxSpeedMps);
            yawTimeConstantSec = ShipConfigBounds.AtLeast(yawTimeConstantSec, 0.05f);
            speedTimeConstantSec = ShipConfigBounds.AtLeast(speedTimeConstantSec, 0.05f);
            maxYawRateDegPerSec = ShipConfigBounds.AtLeast(maxYawRateDegPerSec, 1f);
            maxAccelMps2 = ShipConfigBounds.AtLeast(maxAccelMps2, 0f);
            hullLengthMeters = ShipConfigBounds.AtLeast(hullLengthMeters, 0.1f);
            hullBeamMeters = ShipConfigBounds.AtLeast(hullBeamMeters, 0.1f);
        }

        [InspectorName("巡航速度 (Cruise Speed Mps)")] public float cruiseSpeedMps;
        [InspectorName("最低航速 (Min Speed Mps)")] public float minSpeedMps;
        [InspectorName("最高航速 (Max Speed Mps)")] public float maxSpeedMps;
        [InspectorName("转首时间常数 (Yaw Time Constant Sec)")] public float yawTimeConstantSec;
        [InspectorName("最大转首率 (Max Yaw Rate Deg Per Sec)")] public float maxYawRateDegPerSec;
        [InspectorName("航速时间常数 (Speed Time Constant Sec)")] public float speedTimeConstantSec;
        [InspectorName("最大加速度 (Max Accel Mps2)")] public float maxAccelMps2;
        [InspectorName("船长 (Hull Length Meters)")] public float hullLengthMeters;
        [InspectorName("船宽 (Hull Beam Meters)")] public float hullBeamMeters;

        public static ShipKinematicsConfig Default => new ShipKinematicsConfig
        {
            cruiseSpeedMps = 1.9f,
            minSpeedMps = 0f,
            maxSpeedMps = 2.4f,
            yawTimeConstantSec = 1.6f,
            maxYawRateDegPerSec = 31.5f,
            speedTimeConstantSec = 2f,
            maxAccelMps2 = 0.8f,
            hullLengthMeters = 2.85f,
            hullBeamMeters = 1.15f,
        };
    }

    /// <summary>分舷椭圆安全域的四个半轴。</summary>
    [Serializable]
    public struct ShipDomainConfig
    {
        internal void Validate()
        {
            foreMeters = ShipConfigBounds.AtLeast(foreMeters, 0.1f);
            aftMeters = ShipConfigBounds.AtLeast(aftMeters, 0.1f);
            starboardMeters = ShipConfigBounds.AtLeast(starboardMeters, 0.1f);
            portMeters = ShipConfigBounds.AtLeast(portMeters, 0.1f);
        }

        [InspectorName("船首半轴 (Fore Meters)")] public float foreMeters;
        [InspectorName("船尾半轴 (Aft Meters)")] public float aftMeters;
        [InspectorName("右舷半轴 (Starboard Meters)")] public float starboardMeters;
        [InspectorName("左舷半轴 (Port Meters)")] public float portMeters;

        /// <summary>由船体长宽推算安全域，单位为米。</summary>
        public static ShipDomainConfig FromHullSize(float length, float beam)
        {
            if (!(length > 0f && beam > 0f)) throw new ArgumentException("船长与船宽必须为正。");
            return new ShipDomainConfig { foreMeters = 1.8f * length, aftMeters = 0.9f * length,
                starboardMeters = 1.5f * beam, portMeters = 1.5f * beam };
        }

        public static ShipDomainConfig Default => FromHullSize(ShipKinematicsConfig.Default.hullLengthMeters,
            ShipKinematicsConfig.Default.hullBeamMeters);
    }

    /// <summary>航速与航向 OU 扰动的稳态标准差和限幅。</summary>
    [Serializable]
    public struct ShipOuNoiseConfig
    {
        internal void Validate()
        {
            speedTauSec = ShipConfigBounds.AtLeast(speedTauSec, 0f);
            speedSigmaMps = ShipConfigBounds.AtLeast(speedSigmaMps, 0f);
            maxSpeedDeltaMps = ShipConfigBounds.AtLeast(maxSpeedDeltaMps, 0f);
            headingTauSec = ShipConfigBounds.AtLeast(headingTauSec, 0f);
            headingSigmaDeg = ShipConfigBounds.AtLeast(headingSigmaDeg, 0f);
            maxHeadingDeltaDeg = ShipConfigBounds.AtLeast(maxHeadingDeltaDeg, 0f);
        }

        [InspectorName("启用扰动 (Enabled)")] public bool enabled;
        [InspectorName("速度相关时间 (Speed Tau Sec)")] public float speedTauSec;
        [InspectorName("速度标准差 (Speed Sigma Mps)")] public float speedSigmaMps;
        [InspectorName("速度偏差限幅 (Max Speed Delta Mps)")] public float maxSpeedDeltaMps;
        [InspectorName("航向相关时间 (Heading Tau Sec)")] public float headingTauSec;
        [InspectorName("航向标准差 (Heading Sigma Deg)")] public float headingSigmaDeg;
        [InspectorName("航向偏差限幅 (Max Heading Delta Deg)")] public float maxHeadingDeltaDeg;

        public static ShipOuNoiseConfig Default => new ShipOuNoiseConfig
        {
            enabled = true,
            speedTauSec = 6f,
            speedSigmaMps = 0.1f,
            maxSpeedDeltaMps = 0.4f,
            headingTauSec = 8f,
            headingSigmaDeg = 4f,
            maxHeadingDeltaDeg = 15f,
        };
    }

    /// <summary>航段跟踪、静障触须与会遇反应参数。</summary>
    [Serializable]
    public struct ShipGuidanceConfig
    {
        internal void Validate()
        {
            lookaheadMeters = ShipConfigBounds.AtLeast(lookaheadMeters, 0.1f);
            integralGain = ShipConfigBounds.AtLeast(integralGain, 0f);
            maxIntegralMeters = ShipConfigBounds.AtLeast(maxIntegralMeters, 0f);
            waypointArrivalRadiusMeters = ShipConfigBounds.AtLeast(waypointArrivalRadiusMeters, 0.1f);
            headingKp = ShipConfigBounds.AtLeast(headingKp, 0f);
            headingKd = ShipConfigBounds.AtLeast(headingKd, 0f);
            islandLookaheadMeters = ShipConfigBounds.AtLeast(islandLookaheadMeters, 0f);
            islandWhiskerAngleDeg = ShipConfigBounds.Between(islandWhiskerAngleDeg, 0f, 180f);
            islandAvoidanceGain = ShipConfigBounds.AtLeast(islandAvoidanceGain, 0f);
            colregsTriggerRangeMeters = ShipConfigBounds.AtLeast(colregsTriggerRangeMeters, 0f);
            colregsTriggerTcpaSec = ShipConfigBounds.AtLeast(colregsTriggerTcpaSec, 0f);
            colregsSafeDcpaMeters = ShipConfigBounds.AtLeast(colregsSafeDcpaMeters, 0.1f);
            reactionDelaySec = ShipConfigBounds.AtLeast(reactionDelaySec, 0f);
            avoidanceCourseOffsetDeg = ShipConfigBounds.Between(avoidanceCourseOffsetDeg, 0f, 180f);
            avoidanceSpeedFactor = ShipConfigBounds.Between(avoidanceSpeedFactor, 0.1f, 1f);
        }

        [InspectorName("前视距离 (Lookahead Meters)")] public float lookaheadMeters;
        [InspectorName("积分增益 (Integral Gain)")] public float integralGain;
        [InspectorName("积分限幅 (Max Integral Meters)")] public float maxIntegralMeters;
        [InspectorName("到点半径 (Waypoint Arrival Radius Meters)")] public float waypointArrivalRadiusMeters;
        [InspectorName("循环航线 (Loop Route)")] public bool loopRoute;
        [InspectorName("航向比例增益 (Heading Kp)")] public float headingKp;
        [InspectorName("转首率阻尼 (Heading Kd)")] public float headingKd;
        [InspectorName("避岛前视距离 (Island Lookahead Meters)")] public float islandLookaheadMeters;
        [InspectorName("侧触须夹角 (Island Whisker Angle Deg)")] public float islandWhiskerAngleDeg;
        [InspectorName("避岛角增益 (Island Avoidance Gain)")] public float islandAvoidanceGain;
        [InspectorName("行为模式 (Behavior Mode)")] public TargetShipBehaviorMode behaviorMode;
        [InspectorName("会遇触发距离 (Colregs Trigger Range Meters)")] public float colregsTriggerRangeMeters;
        [InspectorName("会遇触发时间 (Colregs Trigger Tcpa Sec)")] public float colregsTriggerTcpaSec;
        [InspectorName("安全会遇距离 (Colregs Safe Dcpa Meters)")] public float colregsSafeDcpaMeters;
        [InspectorName("反应延迟 (Reaction Delay Sec)")] public float reactionDelaySec;
        [InspectorName("避碰转向角 (Avoidance Course Offset Deg)")] public float avoidanceCourseOffsetDeg;
        [InspectorName("避碰速度系数 (Avoidance Speed Factor)")] public float avoidanceSpeedFactor;

        public static ShipGuidanceConfig Default => new ShipGuidanceConfig
        {
            lookaheadMeters = 8f,
            integralGain = 0.25f,
            maxIntegralMeters = 6f,
            waypointArrivalRadiusMeters = 3.5f,
            loopRoute = true,
            headingKp = 0.045f,
            headingKd = 0.015f,
            islandLookaheadMeters = 12f,
            islandWhiskerAngleDeg = 30f,
            islandAvoidanceGain = 45f,
            behaviorMode = TargetShipBehaviorMode.BlindRoute,
            colregsTriggerRangeMeters = 22f,
            colregsTriggerTcpaSec = 14f,
            colregsSafeDcpaMeters = 4.5f,
            reactionDelaySec = 0.6f,
            avoidanceCourseOffsetDeg = 35f,
            avoidanceSpeedFactor = 0.65f,
        };
    }

    /// <summary>三类船型的物理参数抽样范围。</summary>
    [Serializable]
    public struct ArchetypeRandomRange
    {
        [InspectorName("船长 (Length Range)")] public Vector2 lengthRange;
        [InspectorName("船宽 (Beam Range)")] public Vector2 beamRange;
        [InspectorName("航速 (Speed Range)")] public Vector2 speedRange;
        [InspectorName("转首时间常数 (Yaw Tau Range)")] public Vector2 yawTauRange;
        [InspectorName("最大转首率 (Max Yaw Rate Range)")] public Vector2 maxYawRateRange;
        [InspectorName("航速时间常数 (Speed Tau Range)")] public Vector2 speedTauRange;
        [InspectorName("加速度 (Max Accel Range)")] public Vector2 maxAccelRange;
        [InspectorName("速度标准差 (Ou Speed Sigma)")] public float ouSpeedSigma;
        [InspectorName("航向标准差 (Ou Heading Sigma Deg)")] public float ouHeadingSigmaDeg;

        /// <summary>返回指定船型的抽样区间。</summary>
        public static ArchetypeRandomRange DefaultFor(TargetShipArchetype archetype)
        {
            switch (archetype)
            {
                case TargetShipArchetype.LargeSlow:
                    return new ArchetypeRandomRange
                    {
                        lengthRange = new Vector2(4f, 6f),
                        beamRange = new Vector2(1.5f, 2.2f),
                        speedRange = new Vector2(0.8f, 1.5f),
                        yawTauRange = new Vector2(2.5f, 4f),
                        maxYawRateRange = new Vector2(12f, 20f),
                        speedTauRange = new Vector2(3f, 5f),
                        maxAccelRange = new Vector2(0.25f, 0.45f),
                        ouSpeedSigma = 0.05f, ouHeadingSigmaDeg = 2f
                    };
                case TargetShipArchetype.MediumPatrol:
                    return new ArchetypeRandomRange
                    {
                        lengthRange = new Vector2(2.2f, 3.5f),
                        beamRange = new Vector2(0.9f, 1.4f),
                        speedRange = new Vector2(1.4f, 2.4f),
                        yawTauRange = new Vector2(1.2f, 2f),
                        maxYawRateRange = new Vector2(25f, 38f),
                        speedTauRange = new Vector2(1.5f, 2.5f),
                        maxAccelRange = new Vector2(0.6f, 1f),
                        ouSpeedSigma = 0.1f, ouHeadingSigmaDeg = 4f
                    };
                case TargetShipArchetype.SmallAgile:
                    return new ArchetypeRandomRange
                    {
                        lengthRange = new Vector2(1.4f, 2.2f),
                        beamRange = new Vector2(0.6f, 1f),
                        speedRange = new Vector2(1.8f, 3.2f),
                        yawTauRange = new Vector2(0.6f, 1.2f),
                        maxYawRateRange = new Vector2(40f, 60f),
                        speedTauRange = new Vector2(0.8f, 1.5f),
                        maxAccelRange = new Vector2(1f, 1.8f),
                        ouSpeedSigma = 0.2f, ouHeadingSigmaDeg = 8f
                    };
                default: throw new ArgumentOutOfRangeException(nameof(archetype));
            }
        }
    }
}
