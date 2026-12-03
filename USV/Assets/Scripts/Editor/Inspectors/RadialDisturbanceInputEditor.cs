using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(RadialDisturbanceInput))]
    public sealed partial class RadialDisturbanceInputEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var input = (RadialDisturbanceInput)target;
            EditorGUILayout.HelpBox("第二关：固定点径向输入图。只在点击按钮时生成；位置取本对象的世界坐标。\n" +
                "图中数值是竖直扰动源项，尚未写入 Crest，也不是海面浪高。", MessageType.Info);
            EditorGUI.BeginChangeCheck();
            Vector3 center = EditorGUILayout.Vector3Field("中心世界坐标 (m) / Center", input.transform.position);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(input.transform, "Move radial source centre");
                input.transform.position = center;
            }
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("radius"), new GUIContent("半径 (m) / Radius"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("strength"), new GUIContent("强度 (m/s²) / Strength"));
            serializedObject.ApplyModifiedProperties();
            using (new EditorGUI.DisabledScope(!input.isActiveAndEnabled))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("单次生成 / Generate")) { input.Generate(); SceneView.RepaintAll(); }
                if (GUILayout.Button("清空 / Clear")) { input.ClearInput(); SceneView.RepaintAll(); }
            }
            EditorGUILayout.HelpBox(input.Status, MessageType.None);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.Toggle("已生成有效输入 / Has Input", input.HasInput);
                EditorGUILayout.IntField("生成次数 / Generation Count", input.GenerationCount);
                EditorGUILayout.Vector2Field("源项范围 (m/s²) / Min–Max", new Vector2(input.Minimum, input.Maximum));
            }
            Rect rect = GUILayoutUtility.GetAspectRect(1f);
            GUI.DrawTexture(rect, input.PreviewTexture != null ? input.PreviewTexture : Texture2D.blackTexture, ScaleMode.ScaleToFit, false);
            EditorGUILayout.HelpBox("预览：黑=零，青=正向，橙=负向；使用固定色调压缩显示强度，真实浮点数据不截断。\n" +
                "固定图域 8×8 m，129×129 采样点；圆圈是扰动半径，方框是图域。+X 向右，+Z 向上。\n" +
                "改变位置、半径或强度后重新生成。旋转和缩放不改变世界米制图域。", MessageType.Info);
            if (Application.isPlaying) Repaint();
        }

        private void OnSceneGUI()
        {
            var input = (RadialDisturbanceInput)target;
            Vector3 center = input.transform.position;
            if (float.IsNaN(center.x) || float.IsInfinity(center.x) || float.IsNaN(center.y) || float.IsInfinity(center.y)
                || float.IsNaN(center.z) || float.IsInfinity(center.z) || float.IsNaN(input.radius) || float.IsInfinity(input.radius)) return;
            var depth = Handles.zTest;
            var color = Handles.color;
            try
            {
                // Keep debug coverage visible over Crest's depth-writing water surface.
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                Handles.color = Color.gray;
                Handles.DrawWireCube(center, new Vector3(RadialDisturbanceInput.MapSize, 0f, RadialDisturbanceInput.MapSize));
                Handles.color = !input.HasInput ? Color.gray : input.strength >= 0f ? Color.cyan : new Color(1f, 0.5f, 0f);
                Handles.DrawWireDisc(center, Vector3.up, input.radius, 2f);
                Handles.Label(center + Vector3.up * 0.1f, $"径向输入 / Source: r={input.radius:F2} m");
            }
            finally { Handles.zTest = depth; Handles.color = color; }
        }

    }
}
