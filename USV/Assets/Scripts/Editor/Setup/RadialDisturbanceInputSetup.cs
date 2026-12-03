using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace USV.Simulation.Editor
{
    public sealed partial class RadialDisturbanceInputEditor
    {
        [MenuItem("USV/船水交互 Water Interaction/2 配置径向输入 Setup Radial Input")]
        public static void Setup()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("请先退出 Play / Exit Play first.");
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var inputs = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<RadialDisturbanceInput>(true)).ToArray();
            if (inputs.Length > 1) throw new InvalidOperationException("存在多个测试输入，请直接选择要使用的对象。");
            RadialDisturbanceInput input;
            if (inputs.Length == 1) input = inputs[0];
            else
            {
                var root = new GameObject("RadialDisturbance_Test");
                Undo.RegisterCreatedObjectUndo(root, "Add radial disturbance test");
                input = Undo.AddComponent<RadialDisturbanceInput>(root);
                var hull = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<HullBuoyancy>(true)).FirstOrDefault();
                if (hull != null)
                {
                    var center = hull.GetComponent<Rigidbody>().worldCenterOfMass;
                    root.transform.position = new Vector3(center.x + 2f,
                        hull.waterSurface != null ? hull.waterSurface.transform.position.y : 0f, center.z);
                }
                EditorSceneManager.MarkSceneDirty(scene);
            }
            Selection.activeGameObject = input.gameObject;
            EditorGUIUtility.PingObject(input);
        }

    }
}
