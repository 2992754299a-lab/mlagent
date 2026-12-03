using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(FFTToCrestDisplay))]
    public sealed partial class FFTToCrestDisplayEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(Application.isPlaying))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("source"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("water"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("inputShader"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("inputSize"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("enableDynamicWaves"));
            }
            serializedObject.ApplyModifiedProperties();
            var bridge = (FFTToCrestDisplay)target;
            EditorGUILayout.HelpBox("本组件只接管显示，不造浪、不查询 Crest 水速、不施加船体受力。\n" +
                "海面外观请调整 Water Renderer 的 Surface Material。启用尾波后由 Crest 原生合成，组合水面提供物理查询。", MessageType.Info);
            if (!Application.isPlaying)
                EditorGUILayout.HelpBox("编辑模式可预览材质和灯光；FFT 位移仅在 Play 中初始化。当前平静海面不代表运行时波形。", MessageType.Info);
            EditorGUILayout.HelpBox(bridge.Status, Application.isPlaying && !bridge.SnapshotBound ? MessageType.Warning : MessageType.None);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.Toggle("已绑定快照 / Snapshot Bound", bridge.SnapshotBound);
                EditorGUILayout.Toggle("Crest 网格已初始化 / Crest Surface Ready", bridge.CrestSurfaceReady);
                EditorGUILayout.FloatField("FFT 快照时间 (s) / Snapshot Time", bridge.BoundTime);
            }
            if (bridge.Faulted) EditorGUILayout.HelpBox(bridge.FirstCrestError, MessageType.Error);
            if (Application.isPlaying) Repaint();
        }

    }
}
