using UnityEditor;
using UnityEngine;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(HullBuoyancy))]
    public class HullBuoyancyEditor : UnityEditor.Editor
    {
        /// <summary>
        /// 绘制静水/波浪共用的浮力配置、采样重建按钮、水面就绪状态和只读诊断，不计算受力。
        /// 局部水位到船壳包围盒最低点的距离仅用于调试，不表示整船真实吃水。
        /// </summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.HelpBox("体积采样浮力：按所选碰撞盒或封闭船壳估算局部浸水和排水量。\n" +
                "Water Surface 选择 OceanGround 使用静水，选择 FFT_Ocean 接入波浪；物理步统一准备数据。\n" +
                "质量、重心和阻尼均为可调测试参数，尚未标定为实船或论文的完整水动力模型。", MessageType.Info);
            Field("waterSurface", "水面 / Water Surface");
            Field("geometryMode", "排水几何 / Geometry Mode");
            if (serializedObject.FindProperty("geometryMode").enumValueIndex == 0)
                Field("hullColliders", "排水船体 / Hull Colliders");
            else
                Field("hullMesh", "排水船壳 / Buoyancy Hull Mesh");
            Field("resolution", "采样分辨率 / Resolution");
            var dynamics = ((HullBuoyancy)target).GetComponent<VesselDynamics>();
            if (dynamics == null || !dynamics.isActiveAndEnabled)
                Field("waterResistance", "兼容水阻尼 (1/s) / Legacy Resistance");
            else
                EditorGUILayout.HelpBox("水阻和推进由 Vessel Dynamics 组件统一管理；本组件只提供浮力和浸水采样。", MessageType.Info);
            Field("showSamples", "显示采样点 / Show Samples");
            serializedObject.ApplyModifiedProperties();

            var hull = (HullBuoyancy)target;
            if (GUILayout.Button("重建浮力采样 / Rebuild Samples")) hull.RebuildSamples();
            if (dynamics == null && !Application.isPlaying &&
                GUILayout.Button("添加运动控制 / Add Vessel Dynamics"))
                Undo.AddComponent<VesselDynamics>(hull.gameObject);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.IntField("采样数量 / Sample Count", hull.SampleCount);
                EditorGUILayout.FloatField("近似船体体积 (m³)", hull.HullVolume);
                EditorGUILayout.FloatField("当前排水体积 (m³)", hull.SubmergedVolume);
                EditorGUILayout.FloatField("当前浮力 (N)", hull.BuoyancyNewtons);
                EditorGUILayout.FloatField("船根处水位到包围盒最低点 (m)", hull.DraftEstimate);
                EditorGUILayout.Toggle("水面数据就绪 / Water Data Ready", hull.WaterDataReady);
            }
            if (!string.IsNullOrEmpty(hull.WaterDataError)) EditorGUILayout.HelpBox(hull.WaterDataError, MessageType.Error);
            if (hull.waterSurface != null && hull.HullVolume > 0f &&
                hull.GetComponent<Rigidbody>().mass >= hull.waterSurface.density * hull.HullVolume)
                EditorGUILayout.HelpBox("测试质量超过本近似船体的最大排水能力，船会下沉。", MessageType.Warning);
            if (Application.isPlaying) Repaint();
        }

        /// <summary>
        /// 按序列化字段名绘制中英文标签，与水面物理模型无关。
        /// 字段名对应运行时序列化字段，水面引用可选择静水或 FFT 提供器。
        /// </summary>
        private void Field(string name, string label) => EditorGUILayout.PropertyField(
            serializedObject.FindProperty(name), new GUIContent(label), true);
    }

    [CustomEditor(typeof(VesselDynamics))]
    public class VesselDynamicsEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.HelpBox("简化推进：通过重心的前后推力 + 绕船体 Y 轴的力矩，可原地转向。\n" +
                "W/S 或 ↑/↓ 前后，A/D 或 ←/→ 转向；松键/空格撤去指令，船不会立即停住。\n" +
                "Script 接收油门/转向；Autopilot 根据目标速度、航向或航点生成相同指令。\n" +
                "Clear Command 会退出自动控制并清零推进输出；惯性和波浪继续作用，不是定点保持。", MessageType.Info);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("inputSource"));
            int input = serializedObject.FindProperty("inputSource").enumValueIndex;
            if (input == 0)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("throttle"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("steering"));
            }
            EditorGUILayout.PropertyField(serializedObject.FindProperty("propulsion"), new GUIContent("推进参数 / Propulsion"), true);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("resistance"), new GUIContent("水阻参数 / Water Resistance"), true);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("addedMass"), new GUIContent("附加惯性 / Added Inertia"), true);
            if (serializedObject.FindProperty("addedMass").FindPropertyRelative("enabled").boolValue)
                EditorGUILayout.HelpBox("常量附加惯性近似：不改变船重和静态吃水，包含附加惯性的转动耦合。\n" +
                    "比值为未标定测试初值；适合近正常吃水的小波浪，不包含波浪加速度激励、辐射记忆和入水冲击。", MessageType.Info);
            if (input == 2)
            {
                var control = serializedObject.FindProperty("autopilot");
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("自动控制 / Autopilot", EditorStyles.boldLabel);
                EditorGUILayout.PropertyField(control.FindPropertyRelative("mode"), new GUIContent("模式 / Mode"));
                EditorGUILayout.PropertyField(control.FindPropertyRelative("targetSpeed"));
                if (control.FindPropertyRelative("mode").enumValueIndex == 0)
                    EditorGUILayout.PropertyField(control.FindPropertyRelative("targetHeading"));
                else
                {
                    EditorGUILayout.PropertyField(control.FindPropertyRelative("waypoints"), true);
                    EditorGUILayout.PropertyField(control.FindPropertyRelative("arrivalRadius"));
                    EditorGUILayout.PropertyField(control.FindPropertyRelative("lookAhead"));
                    EditorGUILayout.PropertyField(control.FindPropertyRelative("slowdownDistance"));
                    EditorGUILayout.HelpBox("航点填世界坐标，Y 忽略；沿线段前视跟踪，末点减速，到达后目标速度归零。\n" +
                        "修改正在运行的路径后，点击 Restart Route 重新开始。大角度转向会自动降速。", MessageType.Info);
                }
                EditorGUILayout.PropertyField(control.FindPropertyRelative("speedPid"), true);
                EditorGUILayout.PropertyField(control.FindPropertyRelative("headingPid"), true);
                EditorGUILayout.PropertyField(control.FindPropertyRelative("derivativeFilterTime"));
                EditorGUILayout.HelpBox("目标速度是船体前向对地速度；航向 0°=世界 +Z，90°=+X。\n" +
                    "PID 参数为待验收初值，航向增益使用弧度。没有实现位置保持或障碍规避。", MessageType.Info);
            }
            EditorGUILayout.PropertyField(serializedObject.FindProperty("additionalLoads"), true);
            serializedObject.ApplyModifiedProperties();
            var vessel = (VesselDynamics)target;
            if (vessel.inputSource == VesselDynamics.InputSource.Autopilot &&
                vessel.autopilot.mode == VesselDynamics.AutopilotMode.Waypoints &&
                GUILayout.Button("重新开始路径 / Restart Route"))
            {
                Undo.RecordObject(vessel, "Restart vessel route");
                vessel.RestartRoute();
                EditorUtility.SetDirty(vessel);
            }
            if (GUILayout.Button("撤去推进 / Clear Command"))
            {
                Undo.RecordObject(vessel, "Clear vessel command");
                vessel.ClearCommand();
                EditorUtility.SetDirty(vessel);
            }
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.FloatField("当前油门 / Throttle", vessel.Throttle);
                EditorGUILayout.FloatField("当前转向 / Steering", vessel.Steering);
                EditorGUILayout.FloatField("推进器输出 (N)", vessel.ActualThrust);
                EditorGUILayout.FloatField("转向输出 (N·m)", vessel.ActualYawTorque);
                EditorGUILayout.FloatField("对地前向速度 (m/s) / Forward", vessel.ForwardSpeed);
                EditorGUILayout.FloatField("对地侧向速度 (m/s) / Lateral", vessel.LateralSpeed);
                EditorGUILayout.FloatField("对地水平速度 (m/s) / Horizontal", vessel.HorizontalSpeed);
                EditorGUILayout.FloatField("艏摇角速度 (°/s)", vessel.YawRateDegrees);
                EditorGUILayout.FloatField("当前航向 (°) / Heading", vessel.HeadingDegrees);
                EditorGUILayout.TextField("控制状态 / Control Status", vessel.ControlStatus ?? "");
                if (vessel.inputSource == VesselDynamics.InputSource.Autopilot)
                {
                    EditorGUILayout.FloatField("有效目标速度 (m/s)", vessel.DesiredForwardSpeed);
                    EditorGUILayout.FloatField("有效目标航向 (°)", vessel.DesiredHeadingDegrees);
                    EditorGUILayout.FloatField("航向误差 (°)", vessel.HeadingErrorDegrees);
                    if (vessel.autopilot.mode == VesselDynamics.AutopilotMode.Waypoints)
                    {
                        int count = vessel.autopilot.waypoints?.Length ?? 0;
                        EditorGUILayout.TextField("航点进度 / Waypoint", vessel.RouteCompleted ? "完成 / Complete"
                            : count == 0 ? "无航点 / Empty" : Mathf.Min(vessel.WaypointIndex + 1, count) + " / " + count);
                        EditorGUILayout.FloatField("距当前航点 (m)", vessel.DistanceToWaypoint);
                        EditorGUILayout.FloatField("距路径直线 (m)", vessel.CrossTrackError);
                    }
                }
                EditorGUILayout.Vector3Field("浮力 (N)", vessel.BuoyancyLoad.Force);
                EditorGUILayout.Vector3Field("水阻力 (N)", vessel.ResistanceLoad.Force);
                EditorGUILayout.Vector3Field("推进力 (N)", vessel.PropulsionLoad.Force);
                EditorGUILayout.Vector3Field("环境力 (N)", vessel.EnvironmentLoad.Force);
                EditorGUILayout.Vector3Field("附加惯性修正力 (N)", vessel.AddedMassLoad.Force);
                EditorGUILayout.Vector3Field("附加惯性修正力矩 (N·m)", vessel.AddedMassLoad.Torque);
                EditorGUILayout.Vector3Field("合力，不含重力 (N)", vessel.TotalLoad.Force);
                EditorGUILayout.Vector3Field("合力矩 (N·m)", vessel.TotalLoad.Torque);
            }
            if (!string.IsNullOrEmpty(vessel.AddedMassError)) EditorGUILayout.HelpBox(vessel.AddedMassError, MessageType.Error);
            foreach (var component in vessel.additionalLoads ?? new MonoBehaviour[0])
                if (component != null && !(component is IVesselLoadProvider))
                    EditorGUILayout.HelpBox(component.name + " 未实现 IVesselLoadProvider，不参与载荷计算。", MessageType.Warning);
            if (Application.isPlaying) Repaint();
        }
    }

    [CustomEditor(typeof(StillWaterSurface))]
    public class StillWaterSurfaceEditor : UnityEditor.Editor
    {
        /// <summary>
        /// 绘制静水密度及固定水位说明；当前水位取对象世界坐标 Y。
        /// 本编辑器仅针对静水；FFT 海况、查询状态和快照时间由 FFTOceanInspector 单独绘制。
        /// </summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("density"),
                new GUIContent("水密度 (kg/m³) / Density"));
            serializedObject.ApplyModifiedProperties();
            EditorGUILayout.HelpBox("静水位取本对象的世界坐标 Y。海面仅用于显示，不需要实体碰撞体。", MessageType.Info);
        }
    }
}
