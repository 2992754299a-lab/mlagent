using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    public static class MainSceneCurrentMigrator
    {
        private const string MainScenePath = "Assets/Scenes/Main.unity";

        [MenuItem("USV/Ocean Current/Migrate Wind & Current to Main.unity")]
        public static void MigrateMainScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            Scene scene = EditorSceneManager.OpenScene(MainScenePath, OpenSceneMode.Single);
            if (!scene.IsValid())
                throw new InvalidOperationException("无法打开场景: " + MainScenePath);

            MarineEnvironment marineEnv = UnityEngine.Object.FindAnyObjectByType<MarineEnvironment>();
            WaterRenderer water = UnityEngine.Object.FindAnyObjectByType<WaterRenderer>();
            ShapeGerstner gerstner = UnityEngine.Object.FindAnyObjectByType<ShapeGerstner>();
            VesselDynamics vessel = UnityEngine.Object.FindAnyObjectByType<VesselDynamics>();

            if (marineEnv == null)
                throw new InvalidOperationException("Main.unity 中未找到 MarineEnvironment。");
            if (water == null)
                throw new InvalidOperationException("Main.unity 中未找到 WaterRenderer。");
            if (gerstner == null)
                throw new InvalidOperationException("Main.unity 中未找到 ShapeGerstner。");

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Migrate Ocean Current & Wind to Main.unity");

            Transform envGroupParent = marineEnv.transform.parent;

            // 1. Environment 挂载 ProceduralCurrentField（默认全关，保留已有风流参数与 USV 引用不变）
            ProceduralCurrentField proceduralField = marineEnv.GetComponent<ProceduralCurrentField>();
            if (proceduralField == null)
                proceduralField = Undo.AddComponent<ProceduralCurrentField>(marineEnv.gameObject);

            // 2. 独立叶节点 OceanWindZone（绝不挂在 Environment 上，避免旋转其下 Water/Waves/Lighting）
            CrestWindDriver windDriver = UnityEngine.Object.FindAnyObjectByType<CrestWindDriver>();
            GameObject windGo;
            if (windDriver != null && windDriver.gameObject != marineEnv.gameObject)
            {
                windGo = windDriver.gameObject;
            }
            else
            {
                windGo = new GameObject("OceanWindZone");
                Undo.RegisterCreatedObjectUndo(windGo, "Create OceanWindZone");
                if (envGroupParent != null)
                    windGo.transform.SetParent(envGroupParent, false);
                windGo.transform.localPosition = Vector3.zero;
                windGo.transform.localRotation = Quaternion.identity;
                windDriver = Undo.AddComponent<CrestWindDriver>(windGo);
            }
            WindZone windZone = windGo.GetComponent<WindZone>();
            if (windZone == null)
                windZone = Undo.AddComponent<WindZone>(windGo);

            Undo.RecordObject(windZone, "Configure OceanWindZone");
            windZone.mode = WindZoneMode.Directional;
            Undo.RecordObject(windDriver, "Bind CrestWindDriver");
            windDriver.environment = marineEnv;

            // 3. WaterRenderer：接入 WindZone、取消覆写、启用 FlowLod
            var waterSo = new SerializedObject(water);
            waterSo.FindProperty("_WindZone").objectReferenceValue = windZone;
            waterSo.FindProperty("_OverrideWindZoneWindSpeed").boolValue = false;
            waterSo.FindProperty("_OverrideWindZoneWindDirection").boolValue = false;
            SerializedProperty flowEnabledProp = waterSo.FindProperty("_FlowLod._Enabled");
            if (flowEnabledProp != null)
                flowEnabledProp.boolValue = true;
            waterSo.ApplyModifiedProperties();
            if (!water.FlowLod.Enabled)
            {
                Undo.RecordObject(water, "Enable Crest FlowLod");
                water.FlowLod.Enabled = true;
            }

            // 4. Waves：取消 ShapeGerstner 全局风覆写，并清理已禁用的冗余 ShapeFFT
            var gerstnerSo = new SerializedObject(gerstner);
            gerstnerSo.FindProperty("_OverrideGlobalWindSpeed").boolValue = false;
            gerstnerSo.FindProperty("_OverrideGlobalWindDirection").boolValue = false;
            gerstnerSo.ApplyModifiedProperties();

            bool removedDisabledFft = false;
            ShapeFFT[] ffts = UnityEngine.Object.FindObjectsByType<ShapeFFT>(FindObjectsInactive.Include);
            for (int i = 0; i < ffts.Length; i++)
            {
                ShapeFFT fft = ffts[i];
                if (fft != null && !fft.enabled)
                {
                    Undo.DestroyObjectImmediate(fft);
                    removedDisabledFft = true;
                }
            }

            // 5. CurrentFlowVisual：配置 FlowLodInput (Texture + Additive + NegativeValues) 与 CrestCurrentFlowInput
            CrestCurrentFlowInput flowVisual = UnityEngine.Object.FindAnyObjectByType<CrestCurrentFlowInput>();
            GameObject flowGo;
            if (flowVisual != null)
            {
                flowGo = flowVisual.gameObject;
            }
            else
            {
                flowGo = new GameObject("CurrentFlowVisual");
                Undo.RegisterCreatedObjectUndo(flowGo, "Create CurrentFlowVisual");
                if (envGroupParent != null)
                    flowGo.transform.SetParent(envGroupParent, false);
                flowGo.transform.localPosition = Vector3.zero;
                flowGo.transform.localRotation = Quaternion.identity;
            }

            FlowLodInput flowInput = flowGo.GetComponent<FlowLodInput>();
            if (flowInput == null)
                flowInput = Undo.AddComponent<FlowLodInput>(flowGo);
            ConfigureFlowInput(flowInput);

            if (flowVisual == null)
                flowVisual = Undo.AddComponent<CrestCurrentFlowInput>(flowGo);

            Undo.RecordObject(flowVisual, "Bind CrestCurrentFlowInput");
            flowVisual.environment = marineEnv;
            flowVisual.water = water;
            flowVisual.followTarget = vessel != null ? vessel.transform : null;
            flowVisual.coverageMeters = 120f;

            Undo.CollapseUndoOperations(undoGroup);
            EditorSceneManager.MarkSceneDirty(scene);
            bool saved = EditorSceneManager.SaveScene(scene);

            bool flowValid = flowInput.Mode == LodInputMode.Texture && flowInput.Data is FlowTextureLodInputData;
            Debug.Log(
                $"[MainSceneCurrentMigrator] 迁移完成 (saved={saved})\n" +
                $"- Environment ({marineEnv.name}): ProceduralCurrentField 已就绪\n" +
                $"- OceanWindZone: WindZone + CrestWindDriver -> {marineEnv.name}\n" +
                $"- WaterRenderer ({water.name}): WindZone 已绑定, FlowLod.Enabled={water.FlowLod.Enabled}\n" +
                $"- ShapeGerstner ({gerstner.name}): OverrideGlobalWind 已关闭, 清理禁用 ShapeFFT={removedDisabledFft}\n" +
                $"- CurrentFlowVisual: FlowLodInput(Texture+Additive)={flowValid}, FollowTarget={(flowVisual.followTarget != null ? flowVisual.followTarget.name : "None")}");
        }

        private static void ConfigureFlowInput(FlowLodInput flowInput)
        {
            var inputSo = new SerializedObject(flowInput);
            inputSo.FindProperty("_Mode").intValue = (int)LodInputMode.Texture;
            inputSo.FindProperty("_Blend").intValue = (int)LodInputBlend.Additive;
            inputSo.FindProperty("_FeatherWidth").floatValue = 0.1f;
            inputSo.FindProperty("_Weight").floatValue = 0f;

            SerializedProperty dataProp = inputSo.FindProperty("_Data");
            if (!(flowInput.Data is FlowTextureLodInputData))
                dataProp.managedReferenceValue = new FlowTextureLodInputData();
            inputSo.ApplyModifiedProperties();

            inputSo.Update();
            dataProp = inputSo.FindProperty("_Data");
            SerializedProperty inputRef = dataProp.FindPropertyRelative("_Input");
            if (inputRef != null) inputRef.objectReferenceValue = flowInput;
            SerializedProperty mulProp = dataProp.FindPropertyRelative("_Multiplier");
            if (mulProp != null) mulProp.vector4Value = Vector4.one;
            SerializedProperty negProp = dataProp.FindPropertyRelative("_NegativeValues");
            if (negProp != null) negProp.boolValue = true;
            inputSo.ApplyModifiedProperties();
        }
    }
}
