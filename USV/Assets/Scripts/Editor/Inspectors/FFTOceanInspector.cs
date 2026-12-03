using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(FFTOcean_Script))]
    public sealed class FFTOceanInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            EditorGUILayout.HelpBox("Phillips 海浪与海面查询 / Ocean + Surface Queries\n" +
                "高度、法线、水速来自同一份 FFT 数据。船体 Water Surface 引用此组件后，由物理步驱动波浪。\n" +
                "查询要求 Choppiness = 0；水速采用平均水面处的线性波近似，不随查询深度衰减。", MessageType.Info);
            serializedObject.Update();
            Field("FFTComputeShader", "计算 Shader / Compute Shader");
            Field("waveStrength", "起伏强度 / Wave Strength");
            Field("choppiness", "水平挤压 / Choppiness");
            Field("spectrumModel", "波谱方法 / Spectrum Model");
            bool phillips = serializedObject.FindProperty("spectrumModel").enumValueIndex == 1;
            if (phillips)
            {
                Field("phillipsAmplitude", "Phillips 谱强度 A / Amplitude");
                Field("phillipsShortWaveDamping", "短波抑制长度 (m) / Short Wave Damping");
                EditorGUILayout.HelpBox("按论文采用深水关系；0° 为 +Z、90° 为 +X 的风向主轴。标准平方方向项前后对称。", MessageType.None);
            }
            else Field("waterDepth", "水深 (m) / Water Depth");
            Field("layerCount", "启用层数 / Layer Count");
            SerializedProperty layers = serializedObject.FindProperty("layers");
            for (int i = 0; i < Mathf.Min(layers.arraySize, serializedObject.FindProperty("layerCount").intValue); i++)
            {
                SerializedProperty layer = layers.GetArrayElementAtIndex(i);
                layer.isExpanded = EditorGUILayout.Foldout(layer.isExpanded, "波浪层 / Layer " + i, true);
                if (!layer.isExpanded) continue;
                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(layer.FindPropertyRelative("patchLength"), new GUIContent("周期边长 (m) / Patch Length"));
                EditorGUILayout.PropertyField(layer.FindPropertyRelative("weight"), new GUIContent("叠加权重 / Weight"));
                DrawSpectrum(layer.FindPropertyRelative("primary"), "主波谱 / Primary", phillips);
                DrawSpectrum(layer.FindPropertyRelative("secondary"), "次波谱 / Secondary", phillips);
                EditorGUI.indentLevel--;
            }
            Field("minimumWavelength", "最短波长 (m) / Minimum Wavelength");
            Field("playbackSpeed", "预览播放速度 / Playback Speed");
            using (new EditorGUI.DisabledScope(((FFTOcean_Script)target).PhysicsDriven))
                Field("automaticPlayback", "独立数据时钟 / Automatic Playback");
            Field("seed", "随机种子 / Seed");
            Field("density", "水密度 (kg/m³) / Density");
            Field("enableSurfaceQueries", "启用海面查询 / Enable Surface Queries");
            Field("showQueryProbe", "显示查询点 / Show Query Probe");
            Field("queryProbeXZ", "查询世界坐标 XZ / Probe XZ");
            serializedObject.ApplyModifiedProperties();
            var ocean = (FFTOcean_Script)target;
            if (!Application.isPlaying) return;
            if (GUILayout.Button("重新生成波谱 / Rebuild Spectrum")) ocean.RebuildSpectrum();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.Toggle("已初始化 / Ready", ocean.IsReady);
                EditorGUILayout.Toggle("由物理步驱动 / Physics Driven", ocean.PhysicsDriven);
                EditorGUILayout.FloatField("波浪时间 (s) / Wave Time", ocean.WaveTime);
                EditorGUILayout.IntField("波谱生成次数 / Spectrum Builds", ocean.SpectrumBuildCount);
                EditorGUILayout.Toggle("海面数据就绪 / Surface Data Ready", ocean.SurfaceDataReady);
                EditorGUILayout.FloatField("数据时间 (s) / Snapshot Time", ocean.SurfaceDataTime);
                EditorGUILayout.DoubleField("同步读取耗时 (ms) / Readback", ocean.SurfaceDataReadbackMilliseconds);
                if (ocean.TrySample(new Vector3(ocean.queryProbeXZ.x, 0f, ocean.queryProbeXZ.y), ocean.SurfaceDataTime, out var sample))
                {
                    EditorGUILayout.FloatField("查询高度 (m) / Height", sample.Height);
                    EditorGUILayout.Vector3Field("水速 (m/s) / Water Velocity", sample.Velocity);
                    EditorGUILayout.Vector3Field("水面法线 / Normal", sample.Normal);
                }
            }
            if (!string.IsNullOrEmpty(ocean.SurfaceDataError)) EditorGUILayout.HelpBox(ocean.SurfaceDataError, MessageType.Warning);
            Repaint();
        }

        private void Field(string name, string label) => EditorGUILayout.PropertyField(serializedObject.FindProperty(name), new GUIContent(label), true);

        private static void DrawSpectrum(SerializedProperty spectrum, string label, bool phillips)
        {
            spectrum.isExpanded = EditorGUILayout.Foldout(spectrum.isExpanded, label, true);
            if (!spectrum.isExpanded) return;
            EditorGUI.indentLevel++;
            string[] names = phillips ? new[] { "scale", "windSpeed", "direction" }
                : new[] { "scale", "windSpeed", "direction", "fetch", "directionality", "swell", "gamma", "shortWaveFade" };
            string[] labels = { "能量比例 / Energy Scale", "风速 (m/s) / Wind Speed", "方向 (°) / Direction", "风程 (m) / Fetch",
                "方向集中度 / Directionality", "附加集中 / Swell Spreading", "峰值增强 / Gamma", "短波衰减 / Short Wave Fade" };
            for (int i = 0; i < names.Length; i++) EditorGUILayout.PropertyField(spectrum.FindPropertyRelative(names[i]), new GUIContent(labels[i]));
            EditorGUI.indentLevel--;
        }
    }
}
