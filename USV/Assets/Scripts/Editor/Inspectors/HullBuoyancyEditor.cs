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
}
