using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(VesselCrestWakeInput))]
    public sealed class VesselCrestWakeInputEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var input = (VesselCrestWakeInput)target;
            EditorGUILayout.HelpBox(input.Status, MessageType.None);
            using (new EditorGUI.DisabledScope(true))
            { EditorGUILayout.Toggle("数据有效", input.DataValid); EditorGUILayout.FloatField("水面输入时间 (s)", input.SampleTime); EditorGUILayout.Vector3Field("相对水速 (m/s)", input.RelativeVelocity); }
            if (Application.isPlaying) Repaint();
        }
    }
}
