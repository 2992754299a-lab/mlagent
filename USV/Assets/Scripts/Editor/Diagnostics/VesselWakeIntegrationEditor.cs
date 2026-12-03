using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    public static class VesselWakeIntegrationEditor
    {
        private const string MainGuid = "99c9720ab356a0642a771bea13969a05";
        private const string TestGuid = "bb666ae12b85fa54ba76757e0fbb6cbc";
        private const string MaterialPath = "Assets/Materials/Water/VesselWake_Observation.mat";

        [MenuItem("USV/船水交互 Water Interaction/5 接入主海面 Setup Integrated Wake")]
        public static void Setup()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("请先退出 Play。");
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (SceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("请先保存已修改场景。");
            var testScene = EditorSceneManager.OpenScene(AssetDatabase.GUIDToAssetPath(TestGuid));
            var test = FindInScene<VesselWakeLab>(testScene);
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (material == null)
            {
                material = new Material(AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Water/BoatAttackFFT_Water.mat"));
                AssetDatabase.CreateAsset(material, MaterialPath);
            }
            material.SetFloat("_DetailStrength", 0.015f);
            material.SetFloat("_GeometryOnly", 1);
            EditorUtility.SetDirty(material);
            test.rig.strength = 2; // Visual model gain, not a calibrated hydrodynamic coefficient.
            ConfigureWater(test.stepper.water, material);
            test.view.fieldOfView = 40;
            test.view.transform.position = test.rig.body.position + new Vector3(2.8f, 1.6f, -3.8f);
            test.view.transform.LookAt(test.rig.body.position);
            EditorSceneManager.SaveScene(testScene);

            var main = EditorSceneManager.OpenScene(AssetDatabase.GUIDToAssetPath(MainGuid), OpenSceneMode.Additive);
            var bridge = FindInScene<FFTToCrestDisplay>(main);
            var hull = FindInScene<HullBuoyancy>(main);
            var body = hull.GetComponent<Rigidbody>();
            var rig = main.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<VesselWakeRig>(true)).SingleOrDefault();
            if (rig == null)
            {
                rig = UnityEngine.Object.Instantiate(test.rig);
                rig.name = "Vessel_Wake_Rig";
                rig.transform.SetParent(null, false);
                SceneManager.MoveGameObjectToScene(rig.gameObject, main);
                rig.transform.SetParent(body.transform, false);
                rig.transform.localPosition = Vector3.zero;
                rig.transform.localRotation = Quaternion.identity;
            }
            rig.body = body; rig.background = bridge.source; rig.water = bridge.water; rig.strength = 2;
            foreach (var point in rig.points) point.sphere.GetComponent<VesselCrestWakeInput>().source = null;
            var owner = main.GetRootGameObjects().FirstOrDefault(g => g.name == "Vessel_Wake_System");
            if (owner == null) { owner = new GameObject("Vessel_Wake_System"); SceneManager.MoveGameObjectToScene(owner, main); }
            var stepper = owner.GetComponent<CrestWakeStepper>() ?? owner.AddComponent<CrestWakeStepper>();
            stepper.water = bridge.water; stepper.rig = rig; stepper.captureShader = test.stepper.captureShader; stepper.fftDisplay = bridge;
            stepper.startupQuietSeconds = 5; // Main starts above water; exclude the initial placement drop.
            var viewpoint = owner.transform.Find("Wake_LOD_Centre");
            if (viewpoint == null) { viewpoint = new GameObject("Wake_LOD_Centre").transform; viewpoint.SetParent(owner.transform, false); }
            viewpoint.position = new Vector3(body.position.x, 3, body.position.z);
            stepper.viewpoint = viewpoint;
            rig.feedback = stepper;
            var surface = owner.GetComponent<CrestWakeSurface>() ?? owner.AddComponent<CrestWakeSurface>();
            surface.background = bridge.source; surface.stepper = stepper; surface.density = bridge.source.density;
            hull.waterSurface = surface;
            bridge.enableDynamicWaves = true;
            bridge.water.Reflections.Enabled = true;
            var mainMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Water/BoatAttackFFT_Water.mat");
            if (mainMaterial == null) throw new InvalidOperationException("Main water appearance material is missing.");
            ConfigureWater(bridge.water, mainMaterial);
            bridge.water.Viewpoint = viewpoint;
            var view = owner.GetComponent<VesselWakeView>() ?? owner.AddComponent<VesselWakeView>();
            view.stepper = stepper; view.dynamics = body.GetComponent<VesselDynamics>(); view.view = bridge.water.Viewer;
            view.observationMaterial = false;
            view.showDebugPanel = false;
            view.view.rect = new Rect(0, 0, 1, 1);
            EditorSceneManager.SaveScene(main);
            EditorSceneManager.CloseScene(testScene, true);
            SceneManager.SetActiveScene(main);
            ReinitializeWater(bridge.water);
            RemoveOrphanReflectionObjects(main);
            EditorSceneManager.SaveScene(main);
            AssetDatabase.SaveAssets();
            Selection.activeGameObject = owner;
        }

        private static void ConfigureWater(WaterRenderer water, Material material)
        {
            water.enabled = false;
            FFTToCrestDisplay.ConfigureWater(water, true);
            water.Surface.Material = material;
            water.ScaleRange = new Vector2(4, 4);
            water.GeometryDownSampleFactor = 1; // More geometry; preserve the accepted wave solver grid.
            water.AnimatedWavesLod.TextureFormatMode = LodTextureFormatMode.Precision;
            water.DynamicWavesLod.OverrideResolution = true;
            water.DynamicWavesLod.Resolution = 256;
            water.DynamicWavesLod.TextureFormatMode = LodTextureFormatMode.Precision;
            water.DynamicWavesLod.SimulationFrequency = 50;
            water.DynamicWavesLod.Settings = AssetDatabase.LoadAssetAtPath<DynamicWavesLodSettings>("Assets/Settings/Experiments/Crest/CrestWakeLab_DynamicWaves.asset");
            water.Underwater.Enabled = water.Meniscus.Enabled = false;
            water.WriteMotionVectors = false;
            var serialized = new SerializedObject(water);
            serialized.FindProperty("_FollowSceneCamera").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            water.enabled = true;
        }

        internal static T FindInScene<T>(Scene scene) where T : Component => scene.GetRootGameObjects()
            .SelectMany(g => g.GetComponentsInChildren<T>(true)).Single();

        internal static void ReinitializeWater(WaterRenderer water)
        {
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            bool started = (bool)typeof(WaveHarmonic.Crest.Internal.CustomBehaviour).GetField("_AfterStart", flags).GetValue(water);
            if (started) typeof(WaterRenderer).GetMethod("Rebuild", flags).Invoke(water, null);
            else typeof(WaveHarmonic.Crest.Internal.CustomBehaviour).GetMethod("Start", flags | System.Reflection.BindingFlags.DeclaredOnly).Invoke(water, null);
        }
        internal static void RemoveOrphanReflectionObjects(Scene scene)
        {
            // Only failed Crest-generated reflection roots, created before their parent assignment succeeded.
            foreach (var root in scene.GetRootGameObjects())
                if (root.name == "_Crest_WaterReflectionCamera" && root.transform.parent == null
                    && (root.GetComponents<Component>().Length == 1 || root.GetComponent<Camera>()?.cameraType == CameraType.Reflection))
                    UnityEngine.Object.DestroyImmediate(root);
        }

        [MenuItem("USV/船水交互 Water Interaction/验证组合海面 Verify Integrated Wake")]
        public static void Verify() => VesselWakeIntegrationChecks.Run();

        public static void ConfigureVerifyBatch()
        {
            try
            {
                var scene = SceneManager.GetActiveScene();
                RemoveOrphanReflectionObjects(scene);
                EditorSceneManager.SaveScene(scene);
                // Re-run accepted isolated native tests before the Main integration.
                var test = EditorSceneManager.OpenScene(AssetDatabase.GUIDToAssetPath(TestGuid));
                ReinitializeWater(FindInScene<VesselWakeLab>(test).stepper.water);
                VesselWakeLabEditor.Verify();
                var legacy = FindInScene<CrestWakeLab>(test);
                VesselWakeLabEditor.UseLegacyMode(legacy);
                CrestWakeLabEditor.Verify();
                typeof(VesselWakeLabEditor).GetMethod("UseVesselMode", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                    .Invoke(null, new object[] { FindInScene<VesselWakeLab>(test), legacy });
                EditorSceneManager.SaveScene(test);
                Setup(); Verify();
                BoatAttackAppearanceEditor.VerifyShaders();
                File.WriteAllText("Logs/WakeIntegration.result", "PASSED");
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                File.WriteAllText("Logs/WakeIntegration.result", "FAILED\n" + error);
                Debug.LogException(error); EditorApplication.Exit(1);
            }
        }

    }
}
