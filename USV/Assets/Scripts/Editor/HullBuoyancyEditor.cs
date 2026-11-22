using UnityEditor;
using UnityEngine;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(HullBuoyancy))]
    public class HullBuoyancyEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.HelpBox("静水测试近似模型：按所选碰撞盒或封闭船壳采样估算排水量。\n" +
                "质量、重心和阻尼均为可调测试参数，尚未标定为实船或论文的完整水动力模型。", MessageType.Info);
            Field("waterSurface", "水面 / Water Surface");
            Field("geometryMode", "排水几何 / Geometry Mode");
            if (serializedObject.FindProperty("geometryMode").enumValueIndex == 0)
                Field("hullColliders", "排水船体 / Hull Colliders");
            else
                Field("hullMesh", "排水船壳 / Buoyancy Hull Mesh");
            Field("resolution", "采样分辨率 / Resolution");
            Field("waterResistance", "水阻尼 (1/s) / Water Resistance");
            Field("showSamples", "显示采样点 / Show Samples");
            serializedObject.ApplyModifiedProperties();

            var hull = (HullBuoyancy)target;
            if (GUILayout.Button("重建浮力采样 / Rebuild Samples")) hull.RebuildSamples();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.IntField("采样数量 / Sample Count", hull.SampleCount);
                EditorGUILayout.FloatField("近似船体体积 (m³)", hull.HullVolume);
                EditorGUILayout.FloatField("当前排水体积 (m³)", hull.SubmergedVolume);
                EditorGUILayout.FloatField("当前浮力 (N)", hull.BuoyancyNewtons);
                EditorGUILayout.FloatField("包围盒吃水估计 (m)", hull.DraftEstimate);
            }
            if (hull.waterSurface != null && hull.HullVolume > 0f &&
                hull.GetComponent<Rigidbody>().mass >= hull.waterSurface.density * hull.HullVolume)
                EditorGUILayout.HelpBox("测试质量超过本近似船体的最大排水能力，船会下沉。", MessageType.Warning);
            if (Application.isPlaying) Repaint();
        }

        private void Field(string name, string label) => EditorGUILayout.PropertyField(
            serializedObject.FindProperty(name), new GUIContent(label), true);
    }

    [CustomEditor(typeof(StillWaterSurface))]
    public class StillWaterSurfaceEditor : UnityEditor.Editor
    {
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
