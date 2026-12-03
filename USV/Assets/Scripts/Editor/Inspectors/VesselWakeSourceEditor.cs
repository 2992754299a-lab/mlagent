using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(VesselWakeSource))]
    public sealed partial class VesselWakeSourceEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var source = (VesselWakeSource)target;
            var snapshot = source.Snapshot;
            EditorGUILayout.HelpBox("第一关：只读取已有运动和水面快照。尚未生成扰动图或尾波。\n" +
                "单点取重心的水平投影；速度为质心速度，角速度单独记录。", MessageType.Info);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField("脚本 / Script", MonoScript.FromMonoBehaviour(source), typeof(MonoScript), false);
                EditorGUILayout.ObjectField("刚体 / Rigidbody", source.Body, typeof(Rigidbody), true);
                EditorGUILayout.ObjectField("船壳 / Hull", source.Hull, typeof(HullBuoyancy), true);
                EditorGUILayout.ObjectField("水面 / Water", source.Water, typeof(StillWaterSurface), true);
                EditorGUILayout.Toggle("数据有效 / Data Valid", snapshot.IsValid);
            }
            EditorGUILayout.HelpBox(source.Status, Application.isPlaying && source.isActiveAndEnabled && !snapshot.IsValid
                ? MessageType.Warning : MessageType.None);
            if (snapshot.IsValid)
            {
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.Toggle("船壳浸水 / In Water", snapshot.IsInWater);
                    EditorGUILayout.FloatField("物理时间 (s) / Time", snapshot.SimulationTime);
                    EditorGUILayout.Vector3Field("扰动点世界坐标 (m) / Position", snapshot.Position);
                    EditorGUILayout.Vector3Field("船速，世界 (m/s) / Vessel", snapshot.VesselVelocity);
                    EditorGUILayout.Vector3Field("水速，世界 (m/s) / Water", snapshot.WaterVelocity);
                    EditorGUILayout.Vector3Field("相对水速，世界 (m/s) / Relative", snapshot.RelativeVelocity);
                    EditorGUILayout.FloatField("相对速率 (m/s) / Speed", snapshot.RelativeVelocity.magnitude);
                    EditorGUILayout.Vector3Field("角速度，世界 (rad/s) / Angular", snapshot.AngularVelocity);
                    EditorGUILayout.Vector3Field("角速度，世界 (°/s)", snapshot.AngularVelocity * Mathf.Rad2Deg);
                }
            }
            EditorGUILayout.HelpBox("选中本艇并开启 Scene Gizmos：青色箭头=相对水速，白线=船艏方向。\n" +
                "箭头按 1 m/s = 1 m 绘制，最长 5 m；黄圈=离水，灰圈=无有效快照。", MessageType.Info);
            if (Application.isPlaying) Repaint();
        }

    }
}
