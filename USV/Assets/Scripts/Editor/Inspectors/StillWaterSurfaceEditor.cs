using UnityEditor;
using UnityEngine;

namespace USV.Simulation.Editor
{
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
