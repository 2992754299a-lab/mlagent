using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(FFTToCrestDisplay))]
    public sealed class FFTToCrestDisplayEditor : UnityEditor.Editor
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
            }
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("showCrest"));
            bool displayChanged = EditorGUI.EndChangeCheck();
            serializedObject.ApplyModifiedProperties();
            var bridge = (FFTToCrestDisplay)target;
            if (Application.isPlaying && displayChanged) bridge.RefreshDisplaySelection();
            EditorGUILayout.HelpBox("本组件只接管显示，不造浪、不查询 Crest 水速、不施加船体受力。\n" +
                "Play 后切换 Show Crest 比较两套显示。覆盖框外尚未接入 FFT；本轮不启用动态尾流。", MessageType.Info);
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

        [MenuItem("USV/Crest 显示 Crest Display/配置或选中接入对象 Setup or Select")]
        public static void Setup()
        {
            if (Application.isPlaying) throw new InvalidOperationException("请先退出 Play Mode。");
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var bridges = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<FFTToCrestDisplay>(true)).ToArray();
            if (bridges.Length != 0)
            {
                var existing = bridges[0];
                if (existing.water == null) throw new InvalidOperationException("接入对象缺少 Water Renderer 引用。");
                Undo.RecordObject(existing.water, "Repair Crest initialization settings");
                existing.water.enabled = false; // Unsubscribe camera callbacks before changing module configuration.
                FFTToCrestDisplay.ConfigureWater(existing.water);
                Undo.RecordObject(existing.gameObject, "Enable repaired Crest bridge");
                existing.water.enabled = true; // Start a complete native surface in Edit mode before FFT/Play.
                existing.gameObject.SetActive(true);
                EditorSceneManager.MarkSceneDirty(scene);
                Selection.activeGameObject = existing.gameObject;
                Debug.Log("已修正接入对象：先完整初始化 Crest 基础水面；Play 后接入 FFT。请检查 Crest Surface Ready。", existing);
                return;
            }
            var sources = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<FFTOcean_Script>(true)).ToArray();
            var source = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponent<FFTOcean_Script>() : null;
            if (source == null && sources.Length == 1) source = sources[0];
            if (source == null || source.gameObject.scene != scene)
                throw new InvalidOperationException("请在当前场景选中 FFT_Ocean，再执行此菜单。");
            if (scene.GetRootGameObjects().Any(g => g.GetComponentInChildren<WaterRenderer>(true) != null))
                throw new InvalidOperationException("当前场景已有 Crest Water Renderer；请先确认其用途，避免创建第二套水面。");
            if (scene.GetRootGameObjects().Any(g => g.GetComponentsInChildren<ShapeWaves>(true).Any(s => s.isActiveAndEnabled)))
                throw new InvalidOperationException("请先关闭 Crest 自带 Shape FFT/Gerstner，本次只使用已有 Phillips 数据。");
            var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/FFTToCrest.shader");
            var template = AssetDatabase.LoadAssetAtPath<Material>("Packages/com.waveharmonic.crest/Runtime/Materials/Water.mat");
            if (shader == null || template == null)
                throw new InvalidOperationException("请先等待脚本和 Shader 导入完成，并确认 Crest 包已安装。");

            const string materialPath = "Assets/Settings/CrestFFT_Water.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (material == null)
            {
                if (!AssetDatabase.IsValidFolder("Assets/Settings")) AssetDatabase.CreateFolder("Assets", "Settings");
                material = new Material(template) { name = "CrestFFT_Water" };
                AssetDatabase.CreateAsset(material, materialPath); // Keep package material unmodified.
            }
            var root = new GameObject("Crest_FFT_Display");
            root.SetActive(false);
            Undo.RegisterCreatedObjectUndo(root, "Setup FFT to Crest display");
            root.transform.position = new Vector3(0f, source.transform.position.y, 0f);
            var water = Undo.AddComponent<WaterRenderer>(root);
            water.enabled = false; // Configure before enabling the complete Crest lifecycle.
            water.Surface.Material = material;
            FFTToCrestDisplay.ConfigureWater(water);
            water.Viewer = Camera.main;
            var bridge = Undo.AddComponent<FFTToCrestDisplay>(root);
            bridge.source = source;
            bridge.water = water;
            bridge.inputShader = shader;
            water.enabled = true; // Let Crest initialize via its normal Start lifecycle, not a LateUpdate toggle.
            root.SetActive(true);
            EditorSceneManager.MarkSceneDirty(scene); // User chooses whether/when to save.
            Selection.activeGameObject = root;
            Debug.Log("Crest 接入对象已配置。原 FFT、船体和波浪参数未改动。请在 Play 中检查 Snapshot Bound，" +
                "并切换 Show Crest 做显示对照。场景尚未自动保存。", root);
        }
    }
}
