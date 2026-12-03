using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace USV.Simulation.Editor
{
    public static class VesselWakeFlowSetup
    {
        [MenuItem("USV/视觉流纹 Visual Flow/检查引用 Validate References")]
        public static void ValidateReferences()
        {
            var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var flows=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<VesselWakeFlow>(true)).ToArray();
            if(flows.Length!=1 || flows[0].stepper==null || flows[0].flowEmitter==null || flows[0].visualFlowCompute==null)
                throw new InvalidOperationException("当前场景需要一个已配置的视觉流纹组件。");
            Selection.activeObject=flows[0];
            Debug.Log("仅保留视觉流纹；旧泡沫生成与着色已移除。新泡沫方案尚未接入。",flows[0]);
        }
    }
    [CustomEditor(typeof(VesselWakeFlow))]
    sealed class VesselWakeFlowInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            EditorGUILayout.HelpBox("仅驱动细节法线，不生成泡沫、不改变波形或船体载荷。",MessageType.Info);
            var flow=(VesselWakeFlow)target;
            EditorGUILayout.LabelField("状态 / Status",flow.Status);
            using(new EditorGUI.DisabledScope(true)) EditorGUILayout.FloatField("输入权重 / Input Weight",flow.InputWeight);
            if(Application.isPlaying) Repaint();
        }
    }
}
