using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(CrestRadialWaveTest))]
    public sealed class CrestRadialWaveTestEditor : UnityEditor.Editor
    {
        public const string ScenePath = "Assets/Scenes/Experiments/Crest/Test1.unity";
        private const string InputPath = "Assets/Shaders/CrestInputs/RadialToCrestDynamic.shader";
        private const string PreviewPath = "Assets/Shaders/Diagnostics/CrestDynamicHeightPreview.shader";

        public override void OnInspectorGUI()
        {
            var test = (CrestRadialWaveTest)target;
            EditorGUILayout.HelpBox("第三关：独立动态波高预览。此场景不含 FFT 和船体，不显示海面网格。\n" +
                "单次注入：生成第二关的图 → 在一个 1/60 s 步内改变速度 → 原生 Crest 传播/衰减。\n" +
                "保留 Crest 必需的 Animated Waves 模块，但不添加 FFT/Gerstner 造浪源。\n" +
                "只输入 LOD 0；直接读取 12×12 m 的原始动态波高，颜色放大不改变数值。", MessageType.Info);
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(Application.isPlaying))
            {
                foreach (string name in new[] { "source", "water", "inputShader", "previewShader" })
                    EditorGUILayout.PropertyField(serializedObject.FindProperty(name));
            }
            EditorGUILayout.PropertyField(serializedObject.FindProperty("heightColorRange"), new GUIContent("满色波高 (m) / Color Range"));
            serializedObject.ApplyModifiedProperties();
            using (new EditorGUI.DisabledScope(!Application.isPlaying || !test.Ready))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("单次注入 / Impulse")) test.Pulse();
                if (GUILayout.Button(test.Running ? "暂停 / Pause" : "传播 / Run")) test.SetRunning(!test.Running);
                if (GUILayout.Button("单步 / Step")) test.StepOnce();
            }
            EditorGUILayout.HelpBox(test.Status, MessageType.None);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.Toggle("原生求解器就绪 / Ready", test.Ready);
                EditorGUILayout.FloatField("模拟时间 (s)", test.SimulationTime);
                EditorGUILayout.IntField("已推进步数", test.StepCount);
                EditorGUILayout.IntField("已注入次数", test.PulseCount);
            }
            Rect rect = GUILayoutUtility.GetAspectRect(1f);
            GUI.DrawTexture(rect, test.PreviewTexture != null ? test.PreviewTexture : Texture2D.blackTexture, ScaleMode.ScaleToFit, false);
            EditorGUILayout.HelpBox("青=正波高，橙=负波高，黑=零；+X 向右，+Z 向上。\n" +
                "注入完成的第一步只改变速度，下一步才出现波高，这是正常现象。\n" +
                "测试时钟每渲染帧最多推进一个 1/60 s 步；模拟时间与电脑实际耗时可能不同。\n" +
                "重新进入 Play 可清零；回主工程场景请打开 Main。", MessageType.Info);
            if (Application.isPlaying) Repaint();
        }

        [MenuItem("USV/船水交互 Water Interaction/诊断 Diagnostics/旧径向测试 Legacy Radial Test")]
        public static void Setup()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("请先退出 Play。");
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty)
                throw new InvalidOperationException("请先保存当前场景，再打开独立测试场景。");
            if (File.Exists(ScenePath))
            {
                var existing = EditorSceneManager.OpenScene(ScenePath);
                var existingTest = existing.GetRootGameObjects()
                    .Select(g => g.GetComponentInChildren<CrestRadialWaveTest>(true)).First(t => t != null);
                RepairRequiredConfiguration(existingTest.water);
                EditorSceneManager.SaveScene(existing);
                Selection.activeGameObject = existingTest.gameObject;
                VerifyScene();
                return;
            }
            var inputShader = AssetDatabase.LoadAssetAtPath<Shader>(InputPath);
            var previewShader = AssetDatabase.LoadAssetAtPath<Shader>(PreviewPath);
            RequireShader(inputShader);
            RequireShader(previewShader);
            const string settingsPath = "Assets/Settings/Experiments/Crest/RadialWaveTest_Settings.asset";
            var settings = AssetDatabase.LoadAssetAtPath<DynamicWavesLodSettings>(settingsPath);
            if (settings == null)
            {
                settings = CreateInstance<DynamicWavesLodSettings>();
                settings.Damping = 0.3f;
                settings.HorizontalDisplace = 0f;
                settings.GravityMultiplier = 1f;
                settings.CourantNumber = 0.7f;
                AssetDatabase.CreateAsset(settings, settingsPath);
            }
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var cameraObject = new GameObject("Main Camera", typeof(Camera));
            cameraObject.tag = "MainCamera";
            var camera = cameraObject.GetComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.025f, 0.025f, 0.025f);
            cameraObject.transform.position = new Vector3(0, 8, -8);
            cameraObject.transform.LookAt(Vector3.zero);
            var viewpoint = new GameObject("Fixed_LOD_Centre");
            viewpoint.transform.position = new Vector3(0, 3, 0);
            var waterRoot = new GameObject("Crest_DynamicSolver_Only");
            waterRoot.SetActive(false);
            var water = waterRoot.AddComponent<WaterRenderer>();
            water.Surface.Enabled = false;
            // Crest requires this module even when only raw Dynamic Waves are being inspected.
            // It is a displacement/composition container, not an automatic FFT/Gerstner source.
            water.AnimatedWavesLod.Enabled = true;
            water.DynamicWavesLod.Enabled = true;
            water.DynamicWavesLod.Settings = settings;
            water.DynamicWavesLod.SimulationFrequency = 60;
            water.DynamicWavesLod.TextureFormatMode = LodTextureFormatMode.Precision;
            water.DepthLod.Enabled = water.LevelLod.Enabled = water.FlowLod.Enabled = false;
            water.FoamLod.Enabled = water.ShadowLod.Enabled = water.ClipLod.Enabled = false;
            water.AbsorptionLod.Enabled = water.ScatteringLod.Enabled = water.AlbedoLod.Enabled = false;
            water.Reflections.Enabled = water.Underwater.Enabled = water.Meniscus.Enabled = false;
            water.LodLevels = 4;
            water.LodResolution = 256;
            water.ScaleRange = new Vector2(4, 4);
            water.Viewer = camera;
            water.Viewpoint = viewpoint.transform;
            var root = new GameObject("RadialWave_Test");
            var source = root.AddComponent<RadialDisturbanceInput>();
            source.radius = 1f;
            source.strength = 20f; // Visible diagnostic impulse; not a calibrated vessel parameter.
            var test = root.AddComponent<CrestRadialWaveTest>();
            test.source = source;
            test.water = water;
            test.inputShader = inputShader;
            test.previewShader = previewShader;
            RepairRequiredConfiguration(water);
            waterRoot.SetActive(true);
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            Selection.activeGameObject = root;
            VerifyScene();
            Debug.Log("第3关测试场景已创建并保存。主 Main 未改；由你进入 Play 验收单次注入、传播和衰减。", test);
        }

        private static void RepairRequiredConfiguration(WaterRenderer water)
        {
            if (water == null || water.gameObject.scene.path != ScenePath && water.gameObject.scene.path != "")
                throw new InvalidOperationException("仅修复独立 RadialWaveTest 场景的 Water Renderer。");
            // Re-enter Crest's complete initialization lifecycle after changing required modules.
            water.enabled = false;
            water.AnimatedWavesLod.Enabled = true;
            water.CenterOfDetailDisplacementCorrection = false;
            var sun = water.PrimaryLight;
            if (sun == null)
            {
                var lightObject = new GameObject("Test_Directional_Light", typeof(Light));
                var light = lightObject.GetComponent<Light>();
                light.type = LightType.Directional;
                lightObject.transform.rotation = Quaternion.Euler(50, -30, 0);
                sun = light;
            }
            water.PrimaryLight = sun;
            water.enabled = true;
        }

        [MenuItem("USV/船水交互 Water Interaction/诊断 Diagnostics/旧径向场景校验 Verify Legacy Scene")]
        public static void VerifyScene()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Editor-only check; exit Play first.");
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (scene.path != ScenePath) throw new InvalidOperationException("请先打开 RadialWaveTest。");
            var objects = scene.GetRootGameObjects();
            var test = objects.SelectMany(g => g.GetComponentsInChildren<CrestRadialWaveTest>(true)).Single();
            var water = test.water;
            if (water == null) throw new InvalidOperationException("缺少测试 Water Renderer。");
            // Lod.Enabled also includes its runtime GPU initialization flag. The menu can run
            // before Unity Start, so inspect serialized configuration here rather than GPU readiness.
            var waterSettings = new SerializedObject(water);
            if (!water.isActiveAndEnabled || !waterSettings.FindProperty("_AnimatedWavesLod._Enabled").boolValue
                || !waterSettings.FindProperty("_DynamicWavesLod._Enabled").boolValue || water.DynamicWavesLod.SimulationFrequency != 60
                || water.Surface.Enabled || water.Viewer == null || water.PrimaryLight == null
                || objects.SelectMany(g => g.GetComponentsInChildren<FFTOcean_Script>(true)).Any()
                || objects.SelectMany(g => g.GetComponentsInChildren<ShapeWaves>(true)).Any(s => s.isActiveAndEnabled))
                throw new InvalidOperationException("动态波测试场景配置不完整，或存在额外造浪源。");
            RequireShader(test.inputShader);
            RequireShader(test.previewShader);
            // Crest's validation helper is internal. Invoke the installed version's own entry point
            // from this Editor-only check rather than duplicating its dependency rules.
            var helper = Type.GetType("WaveHarmonic.Crest.Editor.ValidatedHelper, WaveHarmonic.Crest.Shared.Editor", true);
            var validate = helper.GetMethod("ExecuteValidators", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(UnityEngine.Object) }, null);
            var messageType = helper.GetNestedType("ShowMessage", BindingFlags.Public);
            var messenger = Delegate.CreateDelegate(messageType, helper.GetMethod("DebugLog"));
            var validateData = helper.GetMethod("ExecuteValidators", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(object), messageType }, null);
            int errors = 0, warnings = 0;
            void Capture(string message, string stack, LogType type)
            {
                if (type is LogType.Error or LogType.Exception or LogType.Assert) errors++;
                if (type == LogType.Warning) warnings++;
            }
            bool valid;
            Application.logMessageReceived += Capture;
            try
            {
                valid = validate != null && (bool)validate.Invoke(null, new object[] { water });
                // Cover the dependency even if the native Simulations list awaits Unity Start.
                valid &= validateData != null && (bool)validateData.Invoke(null, new object[] { water.DynamicWavesLod, messenger });
                valid &= validateData != null && (bool)validateData.Invoke(null, new object[] { water.AnimatedWavesLod, messenger });
            }
            finally { Application.logMessageReceived -= Capture; }
            if (!valid || errors != 0) throw new InvalidOperationException($"Crest 原生场景校验失败：{errors} 个错误。请查看首条 Console 日志。");
            Directory.CreateDirectory("Logs");
            File.WriteAllText("Logs/CrestDynamicSceneVerification.txt",
                $"PASSED Crest native WaterRenderer validation: {errors} errors, {warnings} warnings. No Play run.\n" +
                "Animated Waves + Dynamic Waves enabled; Surface disabled; no FFT or ShapeWaves sources.\n" +
                "Preview samples raw Dynamic Waves, not the combined Animated Waves output.\n");
            Debug.Log($"第3关场景校验通过：Crest 原生校验 {errors} 错误、{warnings} 警告。未运行 Play。", test);
        }

        private static void RequireShader(Shader shader)
        {
            if (shader == null || !shader.isSupported || ShaderUtil.ShaderHasError(shader))
                throw new InvalidOperationException("Shader 缺失或编译失败: " + (shader != null ? shader.name : "null"));
        }

        [MenuItem("USV/船水交互 Water Interaction/诊断 Diagnostics/旧动态输入校验 Verify Legacy Input")]
        public static void Verify()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Editor-only check; exit Play first.");
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(InputPath);
            RequireShader(shader);
            RequireShader(AssetDatabase.LoadAssetAtPath<Shader>(PreviewPath));
            var scene = EditorSceneManager.NewPreviewScene();
            GameObject root = null;
            Material material = null;
            Mesh mesh = null;
            RenderTexture target = null;
            Texture2D readback = null;
            var savedTarget = RenderTexture.active;
            int lodID = Shader.PropertyToID("_Crest_LodIndex"), dtID = Shader.PropertyToID("_Crest_SimDeltaTime");
            int weightID = Shader.PropertyToID("_Crest_Weight");
            int paramsID = Shader.PropertyToID("g_Crest_SamplingParametersDynamicWaves");
            int cascadeID = Shader.PropertyToID("g_Crest_SamplingParametersCascadeDynamicWaves");
            int savedLod = Shader.GetGlobalInteger(lodID);
            float savedDt = Shader.GetGlobalFloat(dtID), savedWeight = Shader.GetGlobalFloat(weightID);
            Vector4 savedParams = Shader.GetGlobalVector(paramsID);
            Vector4[] savedCascade = Shader.GetGlobalVectorArray(cascadeID);
            int checks = 0;
            void Check(bool ok, string description)
            { if (!ok) throw new InvalidOperationException("Dynamic input check failed: " + description); checks++; }
            try
            {
                root = new GameObject("Native dynamic input GPU check") { hideFlags = HideFlags.HideAndDontSave };
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
                var source = root.AddComponent<RadialDisturbanceInput>();
                source.strength = 20;
                Check(source.Generate(), "source generation");
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                material.SetTexture("_SourceMap", source.SourceTexture);
                material.SetVector("_WorldToSourceUV", source.WorldToUV);
                mesh = new Mesh();
                mesh.vertices = new[] { new Vector3(-4, 0, -4), new Vector3(-4, 0, 4), new Vector3(4, 0, -4), new Vector3(4, 0, 4) };
                mesh.triangles = new[] { 0, 1, 2, 2, 1, 3 };
                target = new RenderTexture(129, 129, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                target.Create();
                readback = new Texture2D(129, 129, TextureFormat.RGBAFloat, false, true);
                var cascade = new Vector4[15];
                cascade[0] = new Vector4(0, 0, 16f / 256f, 0);
                Shader.SetGlobalVectorArray(cascadeID, cascade);
                Shader.SetGlobalVector(paramsID, new Vector4(4, 256, 1f / 256, 0));
                Shader.SetGlobalFloat(weightID, 1);
                Color[] Draw(int lod, float delta)
                {
                    Shader.SetGlobalInteger(lodID, lod);
                    Shader.SetGlobalFloat(dtID, delta);
                    using (var buffer = new CommandBuffer())
                    {
                        buffer.SetRenderTarget(target);
                        buffer.ClearRenderTarget(false, true, Color.clear);
                        var view = Matrix4x4.Scale(new Vector3(1, 1, -1))
                            * Matrix4x4.TRS(new Vector3(0, 10, 0), Quaternion.Euler(90, 0, 0), Vector3.one).inverse;
                        buffer.SetViewProjectionMatrices(view, Matrix4x4.Ortho(-4, 4, -4, 4, 0.1f, 100));
                        buffer.DrawMesh(mesh, Matrix4x4.identity, material);
                        Graphics.ExecuteCommandBuffer(buffer);
                    }
                    RenderTexture.active = target;
                    readback.ReadPixels(new Rect(0, 0, 129, 129), 0, 0);
                    readback.Apply(false);
                    return readback.GetPixels();
                }
                int center = 64 * 129 + 64;
                var first = Draw(0, CrestRadialWaveTest.StepDuration);
                Check(Mathf.Abs(first[center].g - 20f / 60f) < 0.0001f, "m/s2 times native timestep writes vertical velocity");
                Check(first.All(c => Mathf.Abs(c.r) < 0.000001f), "injection never writes wave height");
                Check(Mathf.Abs(first[0].g) < 0.000001f, "source exterior remains zero");
                Check(Draw(1, CrestRadialWaveTest.StepDuration).All(c => Mathf.Abs(c.g) < 0.000001f), "other LODs receive no duplicate input");
                Check(Draw(0, 0).All(c => Mathf.Abs(c.g) < 0.000001f), "zero-time step applies no impulse");
                source.strength = -20;
                source.Generate();
                Check(Mathf.Abs(Draw(0, CrestRadialWaveTest.StepDuration)[center].g + 20f / 60f) < 0.0001f, "negative impulse preserves sign");
                Directory.CreateDirectory("Logs");
                File.WriteAllText("Logs/CrestDynamicInputVerification.txt", $"PASSED {checks} Unity Editor GPU checks. No Play run.\nInput/preview shaders supported, no shader errors.\nChecks cover velocity channel, dt, LOD isolation and sign; runtime propagation/decay acceptance remains with user.\n");
                Debug.Log($"第3关输入 GPU 检查通过：{checks} 项。未运行 Play；传播、衰减仍由你验收。");
            }
            finally
            {
                RenderTexture.active = savedTarget;
                Shader.SetGlobalInteger(lodID, savedLod);
                Shader.SetGlobalFloat(dtID, savedDt);
                Shader.SetGlobalFloat(weightID, savedWeight);
                Shader.SetGlobalVector(paramsID, savedParams);
                if (savedCascade.Length > 0) Shader.SetGlobalVectorArray(cascadeID, savedCascade);
                if (target != null) { target.Release(); DestroyImmediate(target); }
                if (readback != null) DestroyImmediate(readback);
                if (mesh != null) DestroyImmediate(mesh);
                if (material != null) DestroyImmediate(material);
                if (root != null) DestroyImmediate(root);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
