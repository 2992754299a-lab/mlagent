using System;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace USV.Simulation
{
    /// <summary>世界坐标下的力 (N) 和关于船重心的力矩 (N·m)，不含引擎自带重力。</summary>
    public struct VesselLoad
    {
        public Vector3 Force;
        public Vector3 Torque;

        public void Add(VesselLoad other) { Force += other.Force; Torque += other.Torque; }

        public void AddAtPosition(Vector3 force, Vector3 worldPosition, Vector3 worldCenterOfMass)
        {
            Force += force;
            Torque += Vector3.Cross(worldPosition - worldCenterOfMass, force);
        }
    }

    /// <summary>同一物理步的刚体状态快照；速度为世界坐标，角速度单位 rad/s。</summary>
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

    /// <summary>
    /// 风/额外波浪载荷扩展接口。由协调器每步调用一次，只返回载荷，不再自行 AddForce 或修改位姿。
    /// 水面高度和水速引起的浮力/阻力已经由对应模块计算，扩展模块不得重复计入。
    /// 若需要论文中的面片波浪载荷，应另外准备面积、法线等几何数据。
    /// </summary>
    public interface IVesselLoadProvider
    {
        VesselLoad CalculateLoad(VesselState state, StillWaterSurface water, float simulationTime, float deltaTime);
    }

    /// <summary>
    /// 船舶运动唯一的受力更新入口。将推进、水阻和扩展接口合并在一个文件，避免每个小模块一个脚本。
    /// FixedUpdate: 状态快照 -> 浸水/浮力 -> 水阻 -> 推进 -> 额外载荷 -> 一次性施加给刚体。
    /// 船头为本地 +Z，右侧为 +X，上方为 +Y；不冻结六自由度，不直接修改位置、姿态或速度。
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody), typeof(HullBuoyancy))]
    public class VesselDynamics : MonoBehaviour
    {
        public enum InputSource { [InspectorName("脚本 / Script")] Script, [InspectorName("键盘 / Keyboard")] Keyboard }

        [Serializable]
        public class PropulsionParameters
        {
            [Min(0f), InspectorName("最大前进推力 (N) / Forward Thrust")]
            public float forwardThrust = 400f;
            [Min(0f), InspectorName("最大倒推力 (N) / Reverse Thrust")]
            public float reverseThrust = 200f;
            [Min(0f), InspectorName("最大转向力矩 (N·m) / Yaw Torque")]
            public float yawTorque = 80f;
            [Min(0f), InspectorName("响应时间 (s) / Response Time")]
            [Tooltip("一阶响应时间常数；达到目标约 63% 所需时间。0 为立即响应。")]
            public float responseTime = 0.25f;
            [InspectorName("需要浸水 / Require Water Contact")]
            [Tooltip("简化接水判据：船壳有浸水体积才施加推进，并非真实推进器浸水计算。")]
            public bool requireWaterContact = true;
        }

        [Serializable]
        public class ResistanceParameters
        {
            [InspectorName("线性系数 (1/s) / Linear XYZ")]
            [Tooltip("船体局部 X 侧向、Y 上下、Z 前后；默认 (6,6,6) 延续原静浮水阻。")]
            public Vector3 linear = Vector3.one * 6f;
            [InspectorName("平方系数 (1/m) / Quadratic XYZ")]
            [Tooltip("每点阻力 = -排水质量 × (线性系数×速度 + 平方系数×|速度|×速度)。默认关闭平方项。")]
            public Vector3 quadratic = Vector3.zero;
        }

        [InspectorName("控制来源 / Input Source")]
        public InputSource inputSource = InputSource.Keyboard;
        [SerializeField, Range(-1f, 1f), InspectorName("油门指令 / Throttle")]
        private float throttle;
        [SerializeField, Range(-1f, 1f), InspectorName("转向指令 / Steering")]
        private float steering;
        public PropulsionParameters propulsion = new PropulsionParameters();
        public ResistanceParameters resistance = new ResistanceParameters();
        [InspectorName("额外载荷组件 / Additional Loads")]
        [Tooltip("仅填写实现 IVesselLoadProvider 的组件。每个组件只登记一次；禁用的组件不参与计算。")]
        public MonoBehaviour[] additionalLoads = new MonoBehaviour[0];

        public float Throttle => throttle;
        public float Steering => steering;
        public float ActualThrust { get; private set; }
        public float ActualYawTorque { get; private set; }
        public float ForwardSpeed { get; private set; }
        public float YawRateDegrees { get; private set; }
        public VesselLoad BuoyancyLoad { get; private set; }
        public VesselLoad ResistanceLoad { get; private set; }
        public VesselLoad PropulsionLoad { get; private set; }
        public VesselLoad EnvironmentLoad { get; private set; }
        public VesselLoad TotalLoad { get; private set; }

        private Rigidbody body;
        private HullBuoyancy hull;

        private void ResolveComponents()
        {
            if (body == null) body = GetComponent<Rigidbody>();
            if (hull == null) hull = GetComponent<HullBuoyancy>();
        }

        private void Reset()
        {
            ResolveComponents();
            // 编辑器首次添加时继承原有静水阻尼，保留用户已经调好的基线。
            if (hull != null) resistance.linear = Vector3.one * hull.waterResistance;
        }

        private void Awake() => ResolveComponents();
        private void OnDisable() => ClearCommand();

        private void OnValidate()
        {
            propulsion.forwardThrust = Mathf.Max(0f, propulsion.forwardThrust);
            propulsion.reverseThrust = Mathf.Max(0f, propulsion.reverseThrust);
            propulsion.yawTorque = Mathf.Max(0f, propulsion.yawTorque);
            propulsion.responseTime = Mathf.Max(0f, propulsion.responseTime);
            resistance.linear = Nonnegative(resistance.linear);
            resistance.quadratic = Nonnegative(resistance.quadratic);
            throttle = Mathf.Clamp(throttle, -1f, 1f);
            steering = Mathf.Clamp(steering, -1f, 1f);
        }

        /// <summary>
        /// 控制接口：[-1,1] 油门和转向，正值为前进/右转。指令保留到下一次赋值；不是目标速度/角速度。
        /// 强化学习或控制算法调用前将 Input Source 改为 Script，以免键盘每帧覆盖。
        /// </summary>
        public void SetCommand(float throttleCommand, float steeringCommand)
        {
            if (!Finite(throttleCommand) || !Finite(steeringCommand))
                throw new ArgumentException("控制指令必须为有限数值 / Commands must be finite.");
            throttle = Mathf.Clamp(throttleCommand, -1f, 1f);
            steering = Mathf.Clamp(steeringCommand, -1f, 1f);
        }

        /// <summary>清零指令和推进器输出，不修改船速；船仍会因惯性滑行。</summary>
        public void ClearCommand()
        {
            throttle = steering = 0f;
            ActualThrust = ActualYawTorque = 0f;
        }

        private void Update()
        {
            if (inputSource != InputSource.Keyboard) return;
            float drive = 0f, turn = 0f;
#if ENABLE_INPUT_SYSTEM
            Keyboard keys = Keyboard.current;
            if (keys != null && Application.isFocused)
            {
                drive = (keys.wKey.isPressed || keys.upArrowKey.isPressed ? 1f : 0f)
                    - (keys.sKey.isPressed || keys.downArrowKey.isPressed ? 1f : 0f);
                turn = (keys.dKey.isPressed || keys.rightArrowKey.isPressed ? 1f : 0f)
                    - (keys.aKey.isPressed || keys.leftArrowKey.isPressed ? 1f : 0f);
                if (keys.spaceKey.isPressed) drive = turn = 0f;
            }
#elif ENABLE_LEGACY_INPUT_MANAGER
            if (Application.isFocused)
            {
                drive = (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1f : 0f)
                    - (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? 1f : 0f);
                turn = (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1f : 0f)
                    - (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);
                if (Input.GetKey(KeyCode.Space)) drive = turn = 0f;
            }
#endif
            SetCommand(drive, turn);
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused && inputSource == InputSource.Keyboard) SetCommand(0f, 0f);
        }

        private void FixedUpdate() => ApplyForces(Time.fixedDeltaTime, Time.fixedTime);

        /// <summary>公开给独立物理场景测试；同一步不可同时手动调用和由 FixedUpdate 调用。</summary>
        public void ApplyForces(float deltaTime, float simulationTime)
        {
            ResolveComponents();
            TotalLoad = BuoyancyLoad = ResistanceLoad = PropulsionLoad = EnvironmentLoad = default;
            if (!isActiveAndEnabled || body == null || body.isKinematic || deltaTime <= 0f) return;
            var state = new VesselState(body);
            ForwardSpeed = (Quaternion.Inverse(state.Rotation) * state.Velocity).z;
            YawRateDegrees = (Quaternion.Inverse(state.Rotation) * state.AngularVelocity).y * Mathf.Rad2Deg;

            BuoyancyLoad = hull.CalculateBuoyancy(state, simulationTime);
            ResistanceLoad = CalculateResistance(state, hull.WetSamples, resistance.linear, resistance.quadratic);
            PropulsionLoad = CalculatePropulsion(state, deltaTime);
            EnvironmentLoad = CalculateEnvironment(state, simulationTime, deltaTime);
            var total = BuoyancyLoad;
            total.Add(ResistanceLoad);
            total.Add(PropulsionLoad);
            total.Add(EnvironmentLoad);
            TotalLoad = total;
            // 引擎自行加入重力；此处只施加各模块载荷，不再补一遍重力或整套科氏项。
            body.AddForce(total.Force, ForceMode.Force);
            body.AddTorque(total.Torque, ForceMode.Force);
        }

        /// <summary>
        /// 水阻模块。共享浸水采样；按船体局部各方向计算阻力，再转回世界坐标。
        /// 每点速度包含平移和转动，因此自然产生阻力矩，无需另加一份重复的水阻转向力矩。
        /// </summary>
        public static VesselLoad CalculateResistance(VesselState state,
            System.Collections.Generic.IReadOnlyList<HullBuoyancy.WetSample> wetSamples,
            Vector3 linear, Vector3 quadratic)
        {
            var load = new VesselLoad();
            Quaternion toLocal = Quaternion.Inverse(state.Rotation);
            linear = Nonnegative(linear);
            quadratic = Nonnegative(quadratic);
            for (int i = 0; i < wetSamples.Count; i++)
            {
                var sample = wetSamples[i];
                Vector3 v = toLocal * (state.PointVelocity(sample.Position) - sample.WaterVelocity);
                Vector3 signedSquare = Vector3.Scale(v, new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z)));
                Vector3 localForce = -sample.DisplacedMass *
                    (Vector3.Scale(linear, v) + Vector3.Scale(quadratic, signedSquare));
                load.AddAtPosition(state.Rotation * localForce, sample.Position, state.CenterOfMass);
            }
            return load;
        }

        /// <summary>
        /// 理想推进模型：沿本地 +Z、通过重心施加推力，绕本地 +Y 施加独立力矩，可原地转向。
        /// 不是双推进器/舵的实物模型；以后替换本方法，控制接口与其他受力模块可以保留。
        /// </summary>
        private VesselLoad CalculatePropulsion(VesselState state, float deltaTime)
        {
            float drive = Mathf.Clamp(throttle, -1f, 1f);
            float targetThrust = drive * Mathf.Max(0f, drive >= 0f ? propulsion.forwardThrust : propulsion.reverseThrust);
            float targetTorque = Mathf.Clamp(steering, -1f, 1f) * Mathf.Max(0f, propulsion.yawTorque);
            float blend = propulsion.responseTime <= 0f ? 1f : 1f - Mathf.Exp(-deltaTime / propulsion.responseTime);
            ActualThrust = Mathf.Lerp(ActualThrust, targetThrust, blend);
            ActualYawTorque = Mathf.Lerp(ActualYawTorque, targetTorque, blend);
            if (propulsion.requireWaterContact && hull.SubmergedVolume <= 0f) return default;
            return new VesselLoad
            {
                Force = state.Rotation * (Vector3.forward * ActualThrust),
                Torque = state.Rotation * (Vector3.up * ActualYawTorque)
            };
        }

        private VesselLoad CalculateEnvironment(VesselState state, float time, float deltaTime)
        {
            var load = new VesselLoad();
            if (additionalLoads == null) return load;
            for (int i = 0; i < additionalLoads.Length; i++)
            {
                MonoBehaviour component = additionalLoads[i];
                if (component == null || !component.isActiveAndEnabled || !(component is IVesselLoadProvider provider)) continue;
                bool duplicate = false;
                for (int j = 0; j < i; j++) if (additionalLoads[j] == component) { duplicate = true; break; }
                if (!duplicate) load.Add(provider.CalculateLoad(state, hull.waterSurface, time, deltaTime));
            }
            return load;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static Vector3 Nonnegative(Vector3 value) => new Vector3(
            Mathf.Max(0f, value.x), Mathf.Max(0f, value.y), Mathf.Max(0f, value.z));
    }
}
