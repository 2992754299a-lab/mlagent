using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace USV.Simulation
{
    /// <summary>世界坐标下的力 N、关于重心的力矩 N·m；不含引擎重力。</summary>
    public struct VesselLoad
    {
        public Vector3 Force, Torque;
        public void Add(VesselLoad other) { Force += other.Force; Torque += other.Torque; }
        public void AddAtPosition(Vector3 force, Vector3 position, Vector3 centerOfMass)
        {
            Force += force;
            Torque += Vector3.Cross(position - centerOfMass, force);
        }
    }

    public readonly struct VesselState
    {
        public readonly Vector3 Position, CenterOfMass, Velocity, AngularVelocity;
        public readonly Quaternion Rotation;
        public VesselState(Rigidbody body)
        {
            Position = body.position;
            CenterOfMass = body.worldCenterOfMass;
            Velocity = body.linearVelocity;
            AngularVelocity = body.angularVelocity;
            Rotation = body.rotation;
        }
        public Vector3 PointVelocity(Vector3 worldPosition) =>
            Velocity + Vector3.Cross(AngularVelocity, worldPosition - CenterOfMass);
    }

    /// <summary>唯一施力入口：浮力、分布式水阻、理想推进与转向；未接入自动控制或附加惯性。</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Rigidbody), typeof(HullBuoyancy), typeof(CrestWaterSurface))]
    [AddComponentMenu("USV/船体动力学 (Vessel Dynamics)")]
    public sealed class VesselDynamics : MonoBehaviour
    {
        public enum InputSource
        {
            [InspectorName("脚本 (Script)")] Script = 0,
            [InspectorName("键盘 (Keyboard)")] Keyboard = 1
        }

        [InspectorName("本地重心 (m)")]
        [Tooltip("相对 USV 根节点；X 向右、Y 向上、Z 向船首。沿用旧场景初值，未做实船标定。")]
        public Vector3 localCenterOfMass = new(0f, 0.15f, -0.08f);

        [Header("第二阶段：采样点水阻")]
        [InspectorName("启用水阻 (Enable Resistance)")]
        [Tooltip("首次加入时默认关闭，保留仅浮力对照。开启后，湿采样点阻力自然产生阻力矩。")]
        public bool enableResistance;
        [InspectorName("海流环境 (Current Environment)")]
        [Tooltip("共用场景风源与海流。未绑定或关闭时停用直接风载并使用零背景流速。")]
        public MarineEnvironment currentEnvironment;
        [InspectorName("线性水阻系数 (1/s，X / Y / Z)")]
        [Tooltip("本地 X 为侧向、Y 为上下、Z 为前后。旧场景初值，尚未实船标定。")]
        public Vector3 linearResistance = new(3f, 6f, 0.5f);
        [InspectorName("二次水阻系数 (1/m，X / Y / Z)")]
        [Tooltip("每点阻力 = -排水质量 × (线性系数×相对速度 + 二次系数×|相对速度|×相对速度)。")]
        public Vector3 quadraticResistance = new(1f, 0f, 0.15f);

        [Header("第三阶段：推进与转向")]
        [InspectorName("启用推进 (Enable Propulsion)")]
        [Tooltip("默认关闭，便于保留前两阶段对照；开启后使用下面的输入和推力参数。")]
        public bool enablePropulsion;
        [InspectorName("输入来源 (Input Source)")]
        [Tooltip("键盘：W/S 前后、A/D 转向，空格撤去推进。脚本：使用 SetCommand/ClearCommand。")]
        public InputSource inputSource = InputSource.Keyboard;
        [Min(0f), InspectorName("最大前进推力 (N)")]
        public float forwardThrust = 160f;
        [Min(0f), InspectorName("最大倒推力 (N)")]
        public float reverseThrust = 90f;
        [Min(0f), InspectorName("最大转向力矩 (N·m)")]
        public float yawTorque = 15f;
        [Min(0f), InspectorName("推进响应时间 (s)")]
        [Tooltip("一阶响应时间常数，约达到目标的 63% 所需时间；0 表示立即响应。")]
        public float responseTime = 0.5f;
        [InspectorName("推进需要浸水 (Require Water Contact)")]
        [Tooltip("简化为船壳浸水体积大于零；不是真实推进器浸没计算。")]
        public bool requireWaterContact = true;

        [Header("直接风载")]
        [InspectorName("启用风载 (Enable Wind Load)")]
        public bool enableWindLoad = true;
        [Min(0f), InspectorName("正面迎风面积 (Front Area, m²)")]
        public float frontWindArea = 0.15f;
        [Min(0f), InspectorName("侧面迎风面积 (Side Area, m²)")]
        public float sideWindArea = 0.4f;
        [Min(0f), InspectorName("空气阻力系数 (Drag Coefficient)")]
        public float windDragCoefficient = 1f;
        [InspectorName("风压中心 (Local Pressure Center, m)")]
        [Tooltip("相对艇体根节点，X 向右、Y 向上、Z 向前。面积、系数和作用点均为初估值。")]
        public Vector3 localWindPressureCenter = new(0f, 0.35f, 0f);

        [Header("运行记录（由脚本更新）")]
        [SerializeField, InspectorName("相对风速 (Apparent Wind, m/s，世界坐标)")]
        private Vector3 apparentWind;
        [SerializeField, InspectorName("风载合力 (Wind Force, N，世界坐标)")]
        private Vector3 windForce;
        [SerializeField, InspectorName("风载合矩 (Wind Torque, N·m，世界坐标)")]
        private Vector3 windTorque;
        [SerializeField, InspectorName("本步水面数据有效")]
        private bool waterDataReady;
        [SerializeField, InspectorName("浮力 (N，世界坐标)")]
        private Vector3 buoyancyForce;
        [SerializeField, InspectorName("浮力矩 (N·m，世界坐标)")]
        private Vector3 buoyancyTorque;
        [SerializeField, InspectorName("水阻合力 (N，世界坐标)")]
        private Vector3 resistanceForce;
        [SerializeField, InspectorName("水阻合矩 (N·m，世界坐标)")]
        private Vector3 resistanceTorque;
        [SerializeField, InspectorName("控制指令（油门 / 转向）")]
        private Vector2 command;
        [SerializeField, InspectorName("实际推进推力 (N，有符号)")]
        private float actualThrust;
        [SerializeField, InspectorName("实际转向力矩 (N·m，有符号)")]
        private float actualYawTorque;
        [SerializeField, InspectorName("重心处海流 (m/s，世界坐标)")]
        private Vector3 centerCurrentVelocity;
        [SerializeField, InspectorName("船体绝对速度 (m/s，世界坐标)")]
        private Vector3 worldVelocity;
        [SerializeField, InspectorName("船体水平航速 (m/s)")]
        private float horizontalSpeed;

        public Vector2 Command => command;
        public float ActualThrust => actualThrust;
        public float ActualYawTorque => actualYawTorque;
        public Vector3 CenterCurrentVelocity => centerCurrentVelocity;
        public Vector3 WorldVelocity => worldVelocity;
        public float HorizontalSpeed => horizontalSpeed;
        private float filteredThrust, filteredYawTorque;
        private Rigidbody body;
        private HullBuoyancy hull;
        private CrestWaterSurface surface;

        private void OnValidate()
        {
            linearResistance = Nonnegative(linearResistance);
            quadraticResistance = Nonnegative(quadraticResistance);
            forwardThrust = Coefficient(forwardThrust);
            reverseThrust = Coefficient(reverseThrust);
            yawTorque = Coefficient(yawTorque);
            responseTime = Coefficient(responseTime);
        }

        private void Awake()
        {
            body = GetComponent<Rigidbody>();
            hull = GetComponent<HullBuoyancy>();
            surface = GetComponent<CrestWaterSurface>();
            body.centerOfMass = localCenterOfMass;
            body.automaticInertiaTensor = true;
            body.ResetInertiaTensor();
            if (!hull.RebuildSamples()) enabled = false;
        }

        /// <summary>归一化指令：油门 [-1,1]，转向 [-1,1]；脚本控制需选“脚本”输入来源。</summary>
        public void SetCommand(float throttle, float steering)
        {
            if (!Finite(throttle) || !Finite(steering))
            {
                ClearCommand();
                throw new System.ArgumentException("推进与转向指令必须为有限数值。");
            }
            command = new Vector2(Mathf.Clamp(throttle, -1f, 1f), Mathf.Clamp(steering, -1f, 1f));
        }

        /// <summary>立即撤去指令与推进器输出，不直接改变刚体速度或位置。</summary>
        public void ClearCommand() { command = Vector2.zero; ResetPropulsionOutput(); }

        private void ResetPropulsionOutput()
        { filteredThrust = filteredYawTorque = actualThrust = actualYawTorque = 0f; }

        private void Update()
        {
            if (inputSource != InputSource.Keyboard) return;
            if (!enablePropulsion || !Application.isFocused) { ClearCommand(); return; }
            float drive = 0f, turn = 0f;
#if ENABLE_INPUT_SYSTEM
            Keyboard keys = Keyboard.current;
            if (keys != null)
            {
                if (keys.spaceKey.isPressed) { ClearCommand(); return; }
                drive = (keys.wKey.isPressed || keys.upArrowKey.isPressed ? 1f : 0f)
                    - (keys.sKey.isPressed || keys.downArrowKey.isPressed ? 1f : 0f);
                turn = (keys.dKey.isPressed || keys.rightArrowKey.isPressed ? 1f : 0f)
                    - (keys.aKey.isPressed || keys.leftArrowKey.isPressed ? 1f : 0f);
            }
#elif ENABLE_LEGACY_INPUT_MANAGER
            if (Input.GetKey(KeyCode.Space)) { ClearCommand(); return; }
            drive = (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1f : 0f)
                - (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? 1f : 0f);
            turn = (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1f : 0f)
                - (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);
#endif
            SetCommand(drive, turn);
        }

        private void OnApplicationFocus(bool focused)
        { if (!focused && inputSource == InputSource.Keyboard) ClearCommand(); }

        private void OnDisable()
        {
            apparentWind = windForce = windTorque = Vector3.zero;
            ClearCommand();
            waterDataReady = false;
            buoyancyForce = buoyancyTorque = Vector3.zero;
            resistanceForce = resistanceTorque = Vector3.zero;
            centerCurrentVelocity = Vector3.zero;
            worldVelocity = Vector3.zero;
            horizontalSpeed = 0f;
        }

        private void FixedUpdate()
        {
            apparentWind = windForce = windTorque = Vector3.zero;
            waterDataReady = false;
            buoyancyForce = buoyancyTorque = Vector3.zero;
            resistanceForce = resistanceTorque = Vector3.zero;
            actualThrust = actualYawTorque = 0f;
            centerCurrentVelocity = Vector3.zero;
            worldVelocity = Vector3.zero;
            horizontalSpeed = 0f;
            hull.ClearWaterState();
            if (body.isKinematic || !hull.isActiveAndEnabled) { ResetPropulsionOutput(); return; }
            if (body.centerOfMass != localCenterOfMass) body.centerOfMass = localCenterOfMass;
            var state = new VesselState(body);
            worldVelocity = SanitizeVector(state.Velocity);
            horizontalSpeed = new Vector2(worldVelocity.x, worldVelocity.z).magnitude;
            Vector3[] positions = hull.GetQueryPositions(state);
            if (positions == null) { enabled = false; return; }
            if (!surface.TryReadBatch(positions)) { ResetPropulsionOutput(); return; }

            VesselLoad load = hull.CalculateBuoyancy(state,
                surface.Heights, surface.SurfaceVelocities, surface.density);
            waterDataReady = true;
            buoyancyForce = load.Force;
            buoyancyTorque = load.Torque;
            ICurrentField currentField = currentEnvironment != null && currentEnvironment.isActiveAndEnabled
                ? currentEnvironment
                : null;
            float simTime = Time.fixedTime;
            centerCurrentVelocity = currentField != null
                ? SanitizeVector(currentField.SampleCurrent(state.CenterOfMass, simTime))
                : Vector3.zero;
            if (enableResistance)
            {
                VesselLoad resistance = CalculateResistance(state, hull.WetSamples,
                    linearResistance, quadraticResistance, currentField, simTime);
                resistanceForce = resistance.Force;
                resistanceTorque = resistance.Torque;
                load.Add(resistance);
            }
            if (enableWindLoad && currentField != null)
            {
                Vector3 point = state.Position + state.Rotation * localWindPressureCenter;
                apparentWind = SanitizeVector(currentEnvironment.WindVelocity - state.PointVelocity(point));
                Vector3 local = Quaternion.Inverse(state.Rotation) * apparentWind;
                const float airDensity = 1.225f; // kg/m³
                float factor = 0.5f * airDensity * Coefficient(windDragCoefficient);
                Vector3 localForce = new(
                    factor * Coefficient(sideWindArea) * local.x * Mathf.Abs(local.x),
                    0f,
                    factor * Coefficient(frontWindArea) * local.z * Mathf.Abs(local.z));
                VesselLoad wind = default;
                wind.AddAtPosition(state.Rotation * localForce, point, state.CenterOfMass);
                windForce = wind.Force;
                windTorque = wind.Torque;
                load.Add(wind);
            }
            load.Add(CalculatePropulsion(state, Time.fixedDeltaTime, hull.SubmergedVolume > 0f));
            body.AddForce(load.Force, ForceMode.Force);
            body.AddTorque(load.Torque, ForceMode.Force);
        }

        /// <summary>
        /// 只返回载荷。沿本地 +Z 通过重心推进，绕本地 +Y 施加独立转向力矩，可原地转向。
        /// 这是旧工程的理想执行器模型，不是双推进器/舵或已标定的推进性能模型。
        /// </summary>
        public VesselLoad CalculatePropulsion(VesselState state, float deltaTime, bool hasWaterContact)
        {
            if (!enablePropulsion || !Finite(deltaTime) || deltaTime <= 0f)
            { ResetPropulsionOutput(); return default; }
            if (!Finite(command.x) || !Finite(command.y)) { ClearCommand(); return default; }
            float drive = Mathf.Clamp(command.x, -1f, 1f);
            float turn = Mathf.Clamp(command.y, -1f, 1f);
            float targetThrust = drive * Coefficient(drive >= 0f ? forwardThrust : reverseThrust);
            float targetTorque = turn * Coefficient(yawTorque);
            float tau = Coefficient(responseTime);
            float blend = tau <= 0f ? 1f : 1f - Mathf.Exp(-deltaTime / tau);
            filteredThrust = Mathf.Lerp(filteredThrust, targetThrust, blend);
            filteredYawTorque = Mathf.Lerp(filteredYawTorque, targetTorque, blend);
            actualThrust = actualYawTorque = 0f;
            if (requireWaterContact && !hasWaterContact) return default;
            actualThrust = filteredThrust;
            actualYawTorque = filteredYawTorque;
            return new VesselLoad
            {
                Force = state.Rotation * (Vector3.forward * actualThrust),
                Torque = state.Rotation * (Vector3.up * actualYawTorque)
            };
        }

        /// <summary>
        /// 按每个湿采样点位置实时查询局部海流（L1/L2 平均输运流）并与 Crest 近表面波浪速度线性叠加。
        /// 当船体横跨剪切流或涡旋边缘时，船首与船尾的横向流速差自然产生偏航/横倾力矩。
        /// </summary>
        public static VesselLoad CalculateResistance(VesselState state,
            System.Collections.Generic.IReadOnlyList<HullBuoyancy.WetSample> wetSamples,
            Vector3 linear, Vector3 quadratic, ICurrentField currentField, float time)
        {
            var load = new VesselLoad();
            if (wetSamples == null || wetSamples.Count == 0) return load;
            Quaternion toLocal = Quaternion.Inverse(state.Rotation);
            linear = Nonnegative(linear);
            quadratic = Nonnegative(quadratic);
            for (int i = 0; i < wetSamples.Count; i++)
            {
                var sample = wetSamples[i];
                Vector3 localCurrent = currentField != null
                    ? SanitizeVector(currentField.SampleCurrent(sample.Position, time))
                    : Vector3.zero;
                // 边界约定：localCurrent 为平均输运海流，sample.WaterVelocity 为 Crest 零均值波浪运动近似。
                AccumulateSampleResistance(ref load, sample, state, toLocal, linear, quadratic,
                    localCurrent + sample.WaterVelocity);
            }
            return load;
        }

        /// <summary>
        /// 保留旧工程的点阻力算法（均匀背景流重载）。点速度包含 V + ω×r，作用点使转动自然受到阻尼。
        /// 阻力针对船体相对表面运动速度；不是经过实船标定的阻力/辐射阻尼模型。
        /// </summary>
        public static VesselLoad CalculateResistance(VesselState state,
            System.Collections.Generic.IReadOnlyList<HullBuoyancy.WetSample> wetSamples,
            Vector3 linear, Vector3 quadratic, Vector3 backgroundCurrent = default)
        {
            var load = new VesselLoad();
            if (wetSamples == null || wetSamples.Count == 0) return load;
            Quaternion toLocal = Quaternion.Inverse(state.Rotation);
            linear = Nonnegative(linear);
            quadratic = Nonnegative(quadratic);
            for (int i = 0; i < wetSamples.Count; i++)
            {
                var sample = wetSamples[i];
                AccumulateSampleResistance(ref load, sample, state, toLocal, linear, quadratic,
                    backgroundCurrent + sample.WaterVelocity);
            }
            return load;
        }

        private static void AccumulateSampleResistance(ref VesselLoad load,
            in HullBuoyancy.WetSample sample, in VesselState state, Quaternion toLocal,
            Vector3 linear, Vector3 quadratic, Vector3 waterVelocity)
        {
            Vector3 velocity = toLocal * (state.PointVelocity(sample.Position) - waterVelocity);
            Vector3 signedSquare = Vector3.Scale(velocity,
                new Vector3(Mathf.Abs(velocity.x), Mathf.Abs(velocity.y), Mathf.Abs(velocity.z)));
            Vector3 localForce = -sample.DisplacedMass *
                (Vector3.Scale(linear, velocity) + Vector3.Scale(quadratic, signedSquare));
            load.AddAtPosition(state.Rotation * localForce, sample.Position, state.CenterOfMass);
        }

        private static Vector3 SanitizeVector(Vector3 value) =>
            Finite(value.x) && Finite(value.y) && Finite(value.z) ? value : Vector3.zero;

        private static Vector3 Nonnegative(Vector3 value) =>
            new(Coefficient(value.x), Coefficient(value.y), Coefficient(value.z));
        private static float Coefficient(float value) =>
            float.IsNaN(value) || float.IsInfinity(value) ? 0f : Mathf.Max(0f, value);
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
