using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace USV.Simulation.Editor
{
    public sealed partial class VesselWakeSourceEditor
    {
        [MenuItem("USV/船水交互 Water Interaction/1 配置运动输入 Setup or Select")]
        public static void Setup()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("请先退出 Play / Exit Play first.");
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var selected = Selection.activeGameObject;
            var hull = selected != null ? selected.GetComponentInParent<HullBuoyancy>() : null;
            if (hull == null || hull.gameObject.scene != scene)
            {
                var hulls = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<HullBuoyancy>(true)).ToArray();
                if (hulls.Length != 1)
                    throw new InvalidOperationException("请先在 Hierarchy 选中要配置的船 / Select the vessel first.");
                hull = hulls[0];
            }
            var source = hull.GetComponent<VesselWakeSource>();
            if (source == null)
            {
                source = Undo.AddComponent<VesselWakeSource>(hull.gameObject);
                EditorSceneManager.MarkSceneDirty(scene);
            }
            Selection.activeGameObject = source.gameObject;
            EditorGUIUtility.PingObject(source);
            Debug.Log("运动输入组件已配置。保存场景后，由你进入 Play 验收只读数据；第一关不生成尾波。", source);
        }
    }
}
