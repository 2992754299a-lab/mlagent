using UnityEditor;
using UnityEngine;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(HullBuoyancy))]
    public class HullBuoyancyEditor : UnityEditor.Editor
    {
        /// <summary>
        /// 绘制当前静水测试面板、采样重建按钮和只读诊断数据，不执行船舶受力计算。
        /// 【波浪接入】同步更新“静水”提示、水面提供器字段、查询就绪状态和吃水数据的含义；
        /// 不应继续把动态波面下的局部测深显示成当前单一“包围盒吃水估计”。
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
        /// 【波浪接入】若运行时字段改名或更换数据源类型，需配套调整面板绑定和引用迁移。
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
                "脚本 / Script 模式保持上次指令；SetCommand(0, 0) 撤去目标推进，ClearCommand 立即清零推进输出。\n" +
                "零指令仍保留惯性和环境受力，不会定点停船。", MessageType.Info);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("inputSource"));
            if (serializedObject.FindProperty("inputSource").enumValueIndex == 0)
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("throttle"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("steering"));
            }
            EditorGUILayout.PropertyField(serializedObject.FindProperty("propulsion"), new GUIContent("推进参数 / Propulsion"), true);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("resistance"), new GUIContent("水阻参数 / Water Resistance"), true);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("additionalLoads"), true);
            serializedObject.ApplyModifiedProperties();
            var vessel = (VesselDynamics)target;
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
                EditorGUILayout.Vector3Field("浮力 (N)", vessel.BuoyancyLoad.Force);
                EditorGUILayout.Vector3Field("水阻力 (N)", vessel.ResistanceLoad.Force);
                EditorGUILayout.Vector3Field("推进力 (N)", vessel.PropulsionLoad.Force);
                EditorGUILayout.Vector3Field("环境力 (N)", vessel.EnvironmentLoad.Force);
                EditorGUILayout.Vector3Field("合力，不含重力 (N)", vessel.TotalLoad.Force);
                EditorGUILayout.Vector3Field("合力矩 (N·m)", vessel.TotalLoad.Torque);
            }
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
        /// 【波浪接入】为动态数据源配套显示海况、物理采样状态和时间信息，并更新本提示；
        /// 此编辑器目前针对 StillWaterSurface，不代表已支持其他波浪组件的配置界面。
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
