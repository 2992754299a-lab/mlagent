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
    /// FixedUpdate: 状态快照 -> 浮力/浸水 -> 控制 -> 水阻/推进/环境 -> 附加惯性修正 -> 刚体。
    /// 船头为本地 +Z，右侧为 +X，上方为 +Y；不冻结六自由度，不直接修改位置、姿态或速度。
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody), typeof(HullBuoyancy))]
    public class VesselDynamics : MonoBehaviour
    {
        // 保留 Script=0、Keyboard=1，兼容已保存的场景。
        public enum InputSource
        {
            [InspectorName("脚本 / Script")] Script,
            [InspectorName("键盘 / Keyboard")] Keyboard,
            [InspectorName("自动控制 / Autopilot")] Autopilot
        }
        public enum AutopilotMode
        {
            [InspectorName("定速定向 / Speed and Heading")] SpeedAndHeading,
            [InspectorName("航点跟踪 / Waypoints")] Waypoints
        }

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
            [InspectorName("水速参与阻力 / Use Water Velocity")]
            [Tooltip("开启时使用船体速度减水速；关闭仅用于单独检查动态浮力，原水阻仍然保留。")]
            public bool useWaterVelocity = true;
            [InspectorName("线性系数 (1/s) / Linear XYZ")]
            [Tooltip("船体局部 X 侧向、Y 上下、Z 前后；默认 (6,6,6) 延续原静浮水阻。")]
            public Vector3 linear = Vector3.one * 6f;
            [InspectorName("平方系数 (1/m) / Quadratic XYZ")]
            [Tooltip("每点阻力 = -排水质量 × (线性系数×速度 + 平方系数×|速度|×速度)。默认关闭平方项。")]
            public Vector3 quadratic = Vector3.zero;
        }

        [Serializable]
        public class AddedMassParameters
        {
            [InspectorName("启用附加惯性 / Enable Added Inertia")]
            public bool enabled;
            [InspectorName("附加质量/船重 XYZ / Mass Ratios")]
            [Tooltip("X 左右、Y 上下、Z 前后；附加质量=比值×实际船重。仅为未标定测试初值，不改变重力和排水重量。")]
            public Vector3 massRatios = new Vector3(0.5f, 0.5f, 0.1f);
            [InspectorName("附加惯量/船体惯量 XYZ / Inertia Ratios")]
            [Tooltip("绕 X 纵摇、Y 艏摇、Z 横摇；使用船体坐标下惯量的对角分量。未标定测试初值。")]
            public Vector3 inertiaRatios = new Vector3(0.5f, 0.5f, 0.2f);
        }

        [Serializable]
        public class PidGains
        {
            [Min(0f)] public float p;
            [Min(0f)] public float i;
            [Min(0f)] public float d;
            public PidGains(float p, float i, float d) { this.p = p; this.i = i; this.d = d; }
            public void Sanitize() { p = Nonnegative(p); i = Nonnegative(i); d = Nonnegative(d); }
        }

        /// <summary>输出为 [-1,1]；微分作用于测量，避免目标切换冲击；条件积分防止输出饱和时积分累积。</summary>
        public struct PidState
        {
            public float Integral { get; private set; }
            public float FilteredRate { get; private set; }

            public float Step(float error, float measurementRate, float dt, PidGains gains,
                float filterTime, bool allowIntegral)
            {
                if (!Finite(error) || !Finite(measurementRate) || !Finite(dt) || dt <= 0f) return 0f;
                float blend = filterTime <= 0f ? 1f : 1f - Mathf.Exp(-dt / filterTime);
                FilteredRate = Mathf.Lerp(FilteredRate, measurementRate, blend);
                float integral = gains.i > 0f && allowIntegral
                    ? Mathf.Clamp(Integral + error * dt, -1f / gains.i, 1f / gains.i) : 0f;
                float output = gains.p * error + gains.i * integral - gains.d * FilteredRate;
                if (Mathf.Abs(output) <= 1f || output * error <= 0f) Integral = integral;
                else if (!allowIntegral || gains.i <= 0f) Integral = 0f;
                return Mathf.Clamp(gains.p * error + gains.i * Integral - gains.d * FilteredRate, -1f, 1f);
            }
        }

        [Serializable]
        public class AutopilotParameters
        {
            public AutopilotMode mode;
            [Min(0f), InspectorName("目标前向对地速度 (m/s) / Target Speed")]
            public float targetSpeed = 2f;
            [InspectorName("目标航向 (°) / Target Heading")]
            [Tooltip("世界水平面：0° 为 +Z，90° 为 +X。不是模型欧拉角；航点模式自动生成目标航向。")]
            public float targetHeading;
            [InspectorName("速度 PID / Speed PID")]
            public PidGains speedPid = new PidGains(0.8f, 0.15f, 0f);
            [InspectorName("航向 PID / Heading PID")]
            [Tooltip("航向误差与微分均使用弧度，输出归一化转向指令。参数为待验收初值。")]
            public PidGains headingPid = new PidGains(1.5f, 0.05f, 1.2f);
            [Min(0f), InspectorName("微分滤波时间 (s) / Derivative Filter")]
            public float derivativeFilterTime = 0.2f;
            [InspectorName("航点世界坐标 / World Waypoints")]
            [Tooltip("仅使用 X/Z；Y 忽略。依次到达，最后一点减速停车，不代表定点保持。")]
            public Vector3[] waypoints = new Vector3[0];
            [Min(0.1f), InspectorName("到达半径 (m) / Arrival Radius")]
            public float arrivalRadius = 2f;
            [Min(0.1f), InspectorName("路径前视距离 (m) / Look Ahead")]
            public float lookAhead = 5f;
            [Min(0.1f), InspectorName("末点减速距离 (m) / Slowdown Distance")]
            public float slowdownDistance = 5f;
        }

        [InspectorName("控制来源 / Input Source")]
        public InputSource inputSource = InputSource.Keyboard;
        [SerializeField, Range(-1f, 1f), InspectorName("油门指令 / Throttle")]
        private float throttle;
        [SerializeField, Range(-1f, 1f), InspectorName("转向指令 / Steering")]
        private float steering;
        public PropulsionParameters propulsion = new PropulsionParameters();
        public ResistanceParameters resistance = new ResistanceParameters();
        public AddedMassParameters addedMass = new AddedMassParameters();
        public AutopilotParameters autopilot = new AutopilotParameters();
        [InspectorName("额外载荷组件 / Additional Loads")]
        [Tooltip("仅填写实现 IVesselLoadProvider 的组件。每个组件只登记一次；禁用的组件不参与计算。")]
        public MonoBehaviour[] additionalLoads = new MonoBehaviour[0];

        public float Throttle => throttle;
        public float Steering => steering;
        public float ActualThrust { get; private set; }
        public float ActualYawTorque { get; private set; }
        public float ForwardSpeed { get; private set; }
        public float LateralSpeed { get; private set; }
        public float HorizontalSpeed { get; private set; }
        public float YawRateDegrees { get; private set; }
        public VesselLoad BuoyancyLoad { get; private set; }
        public VesselLoad ResistanceLoad { get; private set; }
        public VesselLoad PropulsionLoad { get; private set; }
        public VesselLoad EnvironmentLoad { get; private set; }
        public VesselLoad AddedMassLoad { get; private set; }
        public VesselLoad TotalLoad { get; private set; }
        public float HeadingDegrees { get; private set; }
        public float DesiredHeadingDegrees { get; private set; }
        public float DesiredForwardSpeed { get; private set; }
        public float HeadingErrorDegrees { get; private set; }
        public int WaypointIndex { get; private set; }
        public bool RouteCompleted { get; private set; }
        public float DistanceToWaypoint { get; private set; }
        public float CrossTrackError { get; private set; }
        public string ControlStatus { get; private set; } = "手动控制 / Manual";
        public string AddedMassError { get; private set; }

        private Rigidbody body;
        private HullBuoyancy hull;
        private PidState speedController, headingController;
        private bool controllerInitialized, routeInitialized;
        private float previousSpeed, previousHeading;
        private Vector3 routeStart;
        private InputSource previousInputSource;
        private AutopilotMode previousAutopilotMode;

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
            addedMass.massRatios = Nonnegative(addedMass.massRatios);
            addedMass.inertiaRatios = Nonnegative(addedMass.inertiaRatios);
            autopilot.targetSpeed = Nonnegative(autopilot.targetSpeed);
            autopilot.targetHeading = Finite(autopilot.targetHeading) ? Mathf.Repeat(autopilot.targetHeading, 360f) : 0f;
            autopilot.speedPid.Sanitize();
            autopilot.headingPid.Sanitize();
            autopilot.derivativeFilterTime = Nonnegative(autopilot.derivativeFilterTime);
            autopilot.arrivalRadius = Mathf.Max(0.1f, Nonnegative(autopilot.arrivalRadius));
            autopilot.lookAhead = Mathf.Max(0.1f, Nonnegative(autopilot.lookAhead));
            autopilot.slowdownDistance = Mathf.Max(0.1f, Nonnegative(autopilot.slowdownDistance));
            throttle = Mathf.Clamp(throttle, -1f, 1f);
            steering = Mathf.Clamp(steering, -1f, 1f);
        }

        /// <summary>
        /// 控制接口：[-1,1] 油门和转向，正值为前进/右转。指令保留到下一次赋值；不是目标速度/角速度。
        /// 直接控制前将 Input Source 改为 Script，以免键盘或自动控制覆盖。
        /// </summary>
        public void SetCommand(float throttleCommand, float steeringCommand)
        {
            if (!Finite(throttleCommand) || !Finite(steeringCommand))
                throw new ArgumentException("控制指令必须为有限数值 / Commands must be finite.");
            throttle = Mathf.Clamp(throttleCommand, -1f, 1f);
            steering = Mathf.Clamp(steeringCommand, -1f, 1f);
        }

        /// <summary>退出自动控制，清零指令和推进器输出；不修改刚体速度，环境受力继续计算。</summary>
        public void ClearCommand()
        {
            if (inputSource == InputSource.Autopilot) inputSource = InputSource.Script;
            throttle = steering = 0f;
            ActualThrust = ActualYawTorque = 0f;
            ResetControllers();
            ControlStatus = "已撤去推进 / Command cleared";
        }

        /// <summary>自动定速定向。可由上层重复更新目标，目标更新不会每帧清除积分。</summary>
        public void SetAutopilotTarget(float forwardSpeed, float headingDegrees)
        {
            if (!Finite(forwardSpeed) || forwardSpeed < 0f || !Finite(headingDegrees))
                throw new ArgumentException("目标速度须非负且目标均为有限数值 / Invalid autopilot target.");
            autopilot.targetSpeed = forwardSpeed;
            autopilot.targetHeading = Mathf.Repeat(headingDegrees, 360f);
            autopilot.mode = AutopilotMode.SpeedAndHeading;
            inputSource = InputSource.Autopilot;
        }

        /// <summary>设置并重新开始一条世界坐标路径；复制输入，外部后续改数组不会悄悄改变路径。</summary>
        public void SetRoute(Vector3[] worldWaypoints, float cruiseSpeed)
        {
            if (worldWaypoints == null || worldWaypoints.Length == 0 || !Finite(cruiseSpeed) || cruiseSpeed < 0f)
                throw new ArgumentException("需要非空路径和非负速度 / Invalid route.");
            foreach (var point in worldWaypoints)
                if (!Finite(point)) throw new ArgumentException("航点须为有限世界坐标 / Invalid waypoint.");
            autopilot.waypoints = (Vector3[])worldWaypoints.Clone();
            autopilot.targetSpeed = cruiseSpeed;
            RestartRoute();
        }

        public void RestartRoute()
        {
            routeInitialized = false;
            WaypointIndex = 0;
            RouteCompleted = false;
            autopilot.mode = AutopilotMode.Waypoints;
            inputSource = InputSource.Autopilot;
            ResetControllers();
        }

        private void ResetControllers()
        {
            speedController = headingController = default;
            controllerInitialized = false;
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
            TotalLoad = BuoyancyLoad = ResistanceLoad = PropulsionLoad = EnvironmentLoad = AddedMassLoad = default;
            if (!isActiveAndEnabled || body == null || body.isKinematic || deltaTime <= 0f) return;
            var state = new VesselState(body);
            Vector3 localVelocity = Quaternion.Inverse(state.Rotation) * state.Velocity;
            ForwardSpeed = localVelocity.z;
            LateralSpeed = localVelocity.x;
            HorizontalSpeed = new Vector2(state.Velocity.x, state.Velocity.z).magnitude;
            YawRateDegrees = (Quaternion.Inverse(state.Rotation) * state.AngularVelocity).y * Mathf.Rad2Deg;
            Vector3 forward = state.Rotation * Vector3.forward;
            HeadingDegrees = Mathf.Repeat(Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg, 360f);

            BuoyancyLoad = hull.CalculateBuoyancy(state, simulationTime);
            if (!hull.WaterDataReady)
            {
                ResetControllers();
                ControlStatus = "等待有效水面数据 / Waiting for water data";
                return;
            }
            UpdateControl(state, deltaTime, new Vector2(forward.x, forward.z).sqrMagnitude > 0.0001f);
            ResistanceLoad = CalculateResistance(state, hull.WetSamples, resistance.linear, resistance.quadratic, resistance.useWaterVelocity);
            PropulsionLoad = CalculatePropulsion(state, deltaTime);
            EnvironmentLoad = CalculateEnvironment(state, simulationTime, deltaTime);
            var total = BuoyancyLoad;
            total.Add(ResistanceLoad);
            total.Add(PropulsionLoad);
            total.Add(EnvironmentLoad);
            AddedMassLoad = CalculateAddedMass(state, total);
            total.Add(AddedMassLoad);
            TotalLoad = total;
            // 附加惯性求解已考虑引擎重力的加速度，但未把重力本身再加入脚本载荷。
            body.AddForce(total.Force, ForceMode.Force);
            body.AddTorque(total.Torque, ForceMode.Force);
        }

        private void UpdateControl(VesselState state, float dt, bool validHeading)
        {
            if (inputSource != previousInputSource || autopilot.mode != previousAutopilotMode)
            {
                ResetControllers();
                routeInitialized = false;
                previousInputSource = inputSource;
                previousAutopilotMode = autopilot.mode;
            }
            if (inputSource != InputSource.Autopilot)
            {
                ControlStatus = "手动控制 / Manual";
                return;
            }
            if (!validHeading)
            {
                ResetControllers();
                SetCommand(0f, 0f);
                ControlStatus = "船头投影过小，暂停自动控制 / Heading unavailable";
                return;
            }

            if (!controllerInitialized)
            {
                previousSpeed = ForwardSpeed;
                previousHeading = HeadingDegrees;
                DesiredHeadingDegrees = HeadingDegrees;
                controllerInitialized = true;
            }
            float desiredSpeed = autopilot.targetSpeed;
            float desiredHeading = autopilot.targetHeading;
            if (autopilot.mode == AutopilotMode.Waypoints)
            {
                if (!TryGetRouteTarget(state.Position, out desiredHeading, out desiredSpeed))
                {
                    ResetControllers();
                    SetCommand(0f, 0f);
                    return;
                }
                ControlStatus = RouteCompleted ? "路径完成，减速停车 / Route complete, stopping"
                    : "航点跟踪 / Following waypoints";
            }
            else ControlStatus = "定速定向 / Holding speed and heading";

            if (!Finite(desiredSpeed) || desiredSpeed < 0f || !Finite(desiredHeading))
            {
                ResetControllers();
                SetCommand(0f, 0f);
                ControlStatus = "自动控制目标无效 / Invalid control target";
                return;
            }
            DesiredHeadingDegrees = Mathf.Repeat(desiredHeading, 360f);
            HeadingErrorDegrees = Mathf.DeltaAngle(HeadingDegrees, DesiredHeadingDegrees);
            // 大角度转弯先降速；90°以上先原地调整，目标为零时仍允许反推制动。
            DesiredForwardSpeed = desiredSpeed * Mathf.Clamp01(Mathf.Cos(HeadingErrorDegrees * Mathf.Deg2Rad));
            bool allowIntegral = hull.SubmergedVolume > 0f;
            float drive = speedController.Step(DesiredForwardSpeed - ForwardSpeed,
                (ForwardSpeed - previousSpeed) / dt, dt, autopilot.speedPid, autopilot.derivativeFilterTime, allowIntegral);
            float turn = headingController.Step(HeadingErrorDegrees * Mathf.Deg2Rad,
                Mathf.DeltaAngle(previousHeading, HeadingDegrees) * Mathf.Deg2Rad / dt,
                dt, autopilot.headingPid, autopilot.derivativeFilterTime, allowIntegral);
            previousSpeed = ForwardSpeed;
            previousHeading = HeadingDegrees;
            SetCommand(drive, turn);
        }

        /// <summary>水平面线段前视引导；偏离线段时前视点引导回线，而非只始终朝向末端。</summary>
        private bool TryGetRouteTarget(Vector3 position, out float heading, out float speed)
        {
            heading = DesiredHeadingDegrees;
            speed = 0f;
            var points = autopilot.waypoints;
            if (points == null || points.Length == 0)
            {
                ControlStatus = "没有航点 / No waypoints";
                return false;
            }
            position.y = 0f;
            if (!routeInitialized)
            {
                routeStart = position;
                WaypointIndex = 0;
                RouteCompleted = false;
                routeInitialized = true;
            }
            if (RouteCompleted) return true;
            float radius = Mathf.Max(0.1f, autopilot.arrivalRadius);
            while (WaypointIndex < points.Length)
            {
                Vector3 end = points[WaypointIndex];
                Vector3 start = WaypointIndex == 0 ? routeStart : points[WaypointIndex - 1];
                if (!Finite(end) || !Finite(start))
                {
                    ControlStatus = "航点坐标无效 / Invalid waypoint";
                    return false;
                }
                start.y = end.y = 0f;
                Vector3 segment = end - start;
                float length = segment.magnitude;
                Vector3 direction = length > 0.0001f ? segment / length : Vector3.zero;
                float along = Vector3.Dot(position - start, direction);
                CrossTrackError = length > 0.0001f
                    ? (position - start - along * direction).magnitude : (position - end).magnitude;
                DistanceToWaypoint = (end - position).magnitude;
                if (DistanceToWaypoint <= radius || length <= 0.0001f || (along >= length && CrossTrackError <= radius))
                {
                    WaypointIndex++;
                    continue;
                }
                Vector3 lookAt = start + direction * Mathf.Clamp(along + Mathf.Max(0.1f, autopilot.lookAhead), 0f, length);
                Vector3 bearing = lookAt - position;
                if (bearing.sqrMagnitude < 0.0001f) bearing = end - position;
                heading = Mathf.Atan2(bearing.x, bearing.z) * Mathf.Rad2Deg;
                speed = autopilot.targetSpeed;
                if (WaypointIndex == points.Length - 1)
                    speed *= Mathf.Clamp01(DistanceToWaypoint / Mathf.Max(radius, autopilot.slowdownDistance));
                return true;
            }
            RouteCompleted = true;
            DistanceToWaypoint = 0f;
            return true; // 后续保持末次航向、目标速度为零；不是位置保持。
        }

        private VesselLoad CalculateAddedMass(VesselState state, VesselLoad external)
        {
            AddedMassError = null;
            if (!addedMass.enabled || hull.SubmergedVolume <= 0f) return default;
            Vector3 mass = body.mass * Nonnegative(addedMass.massRatios);
            // 自动惯量可能有旋转主轴，不能把 inertiaTensor 的 XYZ 直接当成船体 XYZ。
            Vector3 inertia = body.inertiaTensor;
            Quaternion axes = body.inertiaTensorRotation;
            Vector3 diagonal = new Vector3(InertiaMultiply(inertia, axes, Vector3.right).x,
                InertiaMultiply(inertia, axes, Vector3.up).y, InertiaMultiply(inertia, axes, Vector3.forward).z);
            Vector3 angular = Vector3.Scale(diagonal, Nonnegative(addedMass.inertiaRatios));
            if (TryCalculateAddedMassCorrection(state, external, body.mass, inertia, axes,
                mass, angular, body.useGravity ? Physics.gravity : Vector3.zero, out var correction)) return correction;
            AddedMassError = "附加惯性求解失败，请检查质量和惯量 / Invalid mass or inertia for added inertia.";
            return default;
        }

        /// <summary>
        /// 常量、重心处、船体轴对角的附加惯性近似。求解本步加速度后施加等效修正，不反馈上一帧加速度。
        /// 包含附加惯性的旋转坐标/科氏项；保留 Unity 自身刚体积分，不另抄一套刚体科氏项。
        /// 使用静止平均水体参考，不包含波浪水体加速度激励、频率相关辐射记忆、入水冲击及碰撞冲量修正。
        /// 小波浪、近正常吃水适用；完全离水时由调用处关闭，不是完整出入水模型。
        /// </summary>
        public static bool TryCalculateAddedMassCorrection(VesselState state, VesselLoad external,
            float bodyMass, Vector3 principalInertia, Quaternion inertiaRotation,
            Vector3 addedLinearMass, Vector3 addedAngularInertia, Vector3 gravity, out VesselLoad correction)
        {
            correction = default;
            if (!Finite(bodyMass) || bodyMass <= 0f || !Finite(principalInertia) ||
                principalInertia.x <= 0f || principalInertia.y <= 0f || principalInertia.z <= 0f ||
                !Finite(addedLinearMass) || !Finite(addedAngularInertia)) return false;
            Vector3 a = Nonnegative(addedLinearMass), b = Nonnegative(addedAngularInertia);
            if (a.sqrMagnitude == 0f && b.sqrMagnitude == 0f) return true;
            Quaternion toLocal = Quaternion.Inverse(state.Rotation);
            Vector3 velocity = toLocal * state.Velocity, omega = toLocal * state.AngularVelocity;
            Vector3 momentum = Vector3.Scale(a, velocity);
            Vector3 forceCoupling = Vector3.Scale(a, Vector3.Cross(omega, velocity)) - Vector3.Cross(omega, momentum);
            Vector3 acceleration = Divide(toLocal * (external.Force + bodyMass * gravity) + forceCoupling,
                Vector3.one * bodyMass + a);
            Vector3 torqueCoupling = -Vector3.Cross(omega, Vector3.Scale(b, omega)) - Vector3.Cross(velocity, momentum);
            Vector3 c0 = InertiaMultiply(principalInertia, inertiaRotation, Vector3.right) + Vector3.right * b.x;
            Vector3 c1 = InertiaMultiply(principalInertia, inertiaRotation, Vector3.up) + Vector3.up * b.y;
            Vector3 c2 = InertiaMultiply(principalInertia, inertiaRotation, Vector3.forward) + Vector3.forward * b.z;
            Vector3 rhs = toLocal * external.Torque + torqueCoupling;
            float determinant = Vector3.Dot(c0, Vector3.Cross(c1, c2));
            if (!Finite(determinant) || determinant <= 0f) return false;
            Vector3 angularAcceleration = new Vector3(Vector3.Dot(rhs, Vector3.Cross(c1, c2)),
                Vector3.Dot(rhs, Vector3.Cross(c2, c0)), Vector3.Dot(rhs, Vector3.Cross(c0, c1))) / determinant;
            correction.Force = state.Rotation * (forceCoupling - Vector3.Scale(a, acceleration));
            correction.Torque = state.Rotation * (torqueCoupling - Vector3.Scale(b, angularAcceleration));
            return Finite(correction.Force) && Finite(correction.Torque);
        }

        private static Vector3 InertiaMultiply(Vector3 principal, Quaternion axes, Vector3 value) =>
            axes * Vector3.Scale(principal, Quaternion.Inverse(axes) * value);

        private static Vector3 Divide(Vector3 value, Vector3 divisor) =>
            new Vector3(value.x / divisor.x, value.y / divisor.y, value.z / divisor.z);

        /// <summary>
        /// 水阻模块。共享浸水采样；按船体局部各方向计算阻力，再转回世界坐标。
        /// 每点速度包含平移和转动，因此自然产生阻力矩，无需另加一份重复的水阻转向力矩。
        /// </summary>
        public static VesselLoad CalculateResistance(VesselState state,
            System.Collections.Generic.IReadOnlyList<HullBuoyancy.WetSample> wetSamples,
            Vector3 linear, Vector3 quadratic, bool useWaterVelocity = true)
        {
            var load = new VesselLoad();
            Quaternion toLocal = Quaternion.Inverse(state.Rotation);
            linear = Nonnegative(linear);
            quadratic = Nonnegative(quadratic);
            for (int i = 0; i < wetSamples.Count; i++)
            {
                var sample = wetSamples[i];
                Vector3 waterVelocity = useWaterVelocity ? sample.WaterVelocity : Vector3.zero;
                Vector3 v = toLocal * (state.PointVelocity(sample.Position) - waterVelocity);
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
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        private static float Nonnegative(float value) => Finite(value) ? Mathf.Max(0f, value) : 0f;
        private static Vector3 Nonnegative(Vector3 value) => new Vector3(
            Nonnegative(value.x), Nonnegative(value.y), Nonnegative(value.z));
    }
}
