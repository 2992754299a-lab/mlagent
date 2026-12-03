using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USV.Simulation.Editor
{
    /// <summary>Wave-data setup and optional numerical GPU validation; Crest owns rendering.</summary>
    public static partial class FFTOceanEditor
    {
        private const string ComputePath = "Assets/Shaders/Ocean/FFTOcean_Compute.compute";
        private const string OceanName = "FFT_Ocean";
        [MenuItem("USV/海洋数据 Ocean Data/添加或选中 FFT 数据源 Add or Select")]
        public static void SetupOcean()
        {
            if (Application.isPlaying) throw new InvalidOperationException("请先停止运行 / Exit Play Mode first.");
            var scene = SceneManager.GetActiveScene();
            var existing = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<FFTOcean_Script>(true)).FirstOrDefault();
            if (existing != null) { Selection.activeGameObject = existing.gameObject; return; }
            var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
            if (compute == null) throw new InvalidOperationException("FFT Compute Shader 未导入。");
            var water = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<StillWaterSurface>(true)).FirstOrDefault();
            var go = new GameObject(OceanName);
            Undo.RegisterCreatedObjectUndo(go, "Add FFT data source");
            SceneManager.MoveGameObjectToScene(go, scene);
            if (water != null)
            {
                go.transform.SetParent(water.transform.parent, true);
                go.transform.position = water.transform.position;
            }
            var ocean = Undo.AddComponent<FFTOcean_Script>(go);
            ocean.FFTComputeShader = compute;
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);
            Debug.Log("已添加 FFT 数据源。海面显示由 Crest 接入对象负责，船体 Water Surface 可继续引用此数据源。", go);
        }

        [MenuItem("USV/海洋数据 Ocean Data/应用 Phillips 基线 Apply Phillips Baseline")]
        public static void ApplyPhillipsBaseline()
        {
            SetupOcean();
            var ocean = Selection.activeGameObject.GetComponent<FFTOcean_Script>();
            Undo.RecordObjects(new UnityEngine.Object[] { ocean, ocean.gameObject }, "Configure Phillips ocean");
            ocean.spectrumModel = FFTOcean_Script.SpectrumModel.Phillips;
            ocean.choppiness = 0f;
            ocean.layerCount = 1;
            ocean.enableSurfaceQueries = true;
            if (ocean.name == "JONSWAP_Ocean_Preview") ocean.name = OceanName;
            ocean.RebuildSpectrum();
            EditorUtility.SetDirty(ocean);
            EditorSceneManager.MarkSceneDirty(ocean.gameObject.scene);
        }

    }
}
