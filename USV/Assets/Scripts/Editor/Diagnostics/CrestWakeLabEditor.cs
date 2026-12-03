using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(CrestWakeLab))]
    public sealed class CrestWakeLabEditor : UnityEditor.Editor
    {
        public const string ScenePath = "Assets/Scenes/Experiments/Crest/Test2.unity";
        private const string Package = "Packages/com.waveharmonic.crest/";
        private const string Samples = "Assets/Samples/Crest/5.6.3/";

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(Application.isPlaying))
                foreach (var field in new[] { "water", "bump", "sphere", "previewShader" })
                    EditorGUILayout.PropertyField(serializedObject.FindProperty(field));
            foreach (var field in new[] { "mode", "heightColorRange", "externalStillWater" })
                EditorGUILayout.PropertyField(serializedObject.FindProperty(field));
            serializedObject.ApplyModifiedProperties();
            var lab = (CrestWakeLab)target;
            EditorGUILayout.HelpBox("第3关：官方 Add Bump / Sphere Water Interaction，共用原生动态波求解器。\n" +
                "右侧水面显示多 LOD 合成结果；颜色图及数值只读取原始 LOD 0。\n" +
                "调试时钟只驱动实验轨迹。FFT 采样适配已准备，尚未挂到主船。", MessageType.Info);
            EditorGUILayout.HelpBox(lab.Status, MessageType.None);
            if (Application.isPlaying && lab.Ready)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(lab.Running ? "暂停" : "运行")) lab.SetRunning(!lab.Running);
                    if (GUILayout.Button("单步")) lab.StepOnce();
                    if (GUILayout.Button("清零")) lab.ResetExperiment();
                }
                if (lab.mode == CrestWakeLab.InputMode.OfficialBump && GUILayout.Button("官方径向脉冲：0.1秒")) lab.Pulse();
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.FloatField("模拟时间 (s)", lab.SimulationTime);
                    EditorGUILayout.IntField("原生实际子步", lab.ActualSteps);
                    EditorGUILayout.IntField("输入提交子步", lab.InputSteps);
                    EditorGUILayout.Vector2Field("LOD0 最小/最大波高 (mm)", new Vector2(lab.MinimumHeight, lab.MaximumHeight) * 1000);
                    EditorGUILayout.FloatField("LOD0 平均波高 (mm)", lab.MeanHeight * 1000);
                }
                DrawProfile(lab);
            }
            if (Application.isPlaying) Repaint();
        }

        private static void DrawProfile(CrestWakeLab lab)
        {
            Rect rect = GUILayoutUtility.GetRect(100, 85);
            EditorGUI.DrawRect(rect, new Color(0.06f, 0.06f, 0.06f));
            GUI.Label(rect, "z≈0 的 LOD0 波高剖面；横跨整个 LOD0");
            if (!lab.StatisticsValid || lab.CentreProfile == null) return;
            var points = new Vector3[lab.CentreProfile.Length];
            float scale = Mathf.Max(lab.heightColorRange, Mathf.Abs(lab.MinimumHeight), Mathf.Abs(lab.MaximumHeight));
            for (int i = 0; i < points.Length; i++) points[i] = new Vector3(
                Mathf.Lerp(rect.x, rect.xMax, i / (float)(points.Length - 1)), rect.center.y - lab.CentreProfile[i] / scale * 28);
            Handles.BeginGUI();
            Handles.color = Color.gray;
            Handles.DrawLine(new Vector3(rect.x, rect.center.y), new Vector3(rect.xMax, rect.center.y));
            Handles.color = Color.cyan;
            Handles.DrawAAPolyLine(2, points);
            Handles.EndGUI();
        }

        [MenuItem("USV/船水交互 Water Interaction/3 官方交互实验室 Official Wake Lab")]
        public static void Setup()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("请先退出 Play。");
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty) throw new InvalidOperationException("请先保存当前场景。");
            // Preserve already-imported sample edits. Only import files missing from the official references.
            ImportMissingSample("Wakes");
            ImportMissingSample("Ripples");
            if (File.Exists(ScenePath))
            {
                var existing = EditorSceneManager.OpenScene(ScenePath);
                var existingLab = existing.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<CrestWakeLab>()).Single();
                VesselWakeLabEditor.UseLegacyMode(existingLab);
                ConfigureEditorView(existingLab.water);
                existingLab.bump.gameObject.SetActive(false);
                existingLab.water.DynamicWavesLod.ResetSimulation();
                EditorSceneManager.SaveScene(existing);
                Selection.activeGameObject = existingLab.gameObject;
                Verify();
                return;
            }
            var nativeShader = AssetDatabase.LoadAssetAtPath<Shader>(Package + "Runtime/Shaders/Data/Input/DynamicWavesAddBump.shader");
            var previewShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/Diagnostics/CrestDynamicHeightPreview.shader");
            if (nativeShader == null || previewShader == null) throw new InvalidOperationException("等待 Shader 导入后再配置。");
            const string bumpPath = "Assets/Materials/Experiments/CrestWakeLab_AddBump.mat";
            var bumpMaterial = AssetDatabase.LoadAssetAtPath<Material>(bumpPath);
            if (bumpMaterial == null)
            {
                bumpMaterial = new Material(nativeShader);
                bumpMaterial.SetFloat("_Crest_Amplitude", 1f);
                bumpMaterial.SetFloat("_Crest_Radius", 1f);
                AssetDatabase.CreateAsset(bumpMaterial, bumpPath);
            }
            const string settingsPath = "Assets/Settings/Experiments/Crest/CrestWakeLab_DynamicWaves.asset";
            var settings = AssetDatabase.LoadAssetAtPath<DynamicWavesLodSettings>(settingsPath);
            if (settings == null)
            {
                settings = CreateInstance<DynamicWavesLodSettings>();
                settings.Damping = 0.3f; settings.CourantNumber = 0.7f;
                settings.HorizontalDisplace = 0; settings.GravityMultiplier = 1;
                AssetDatabase.CreateAsset(settings, settingsPath);
            }
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            // Scene switches may unload unreferenced assets. Reacquire persistent handles afterwards.
            settings = AssetDatabase.LoadAssetAtPath<DynamicWavesLodSettings>(settingsPath);
            bumpMaterial = AssetDatabase.LoadAssetAtPath<Material>(bumpPath);
            previewShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/Diagnostics/CrestDynamicHeightPreview.shader");
            var cameraObject = new GameObject("Main Camera", typeof(Camera));
            cameraObject.tag = "MainCamera";
            var camera = cameraObject.GetComponent<Camera>();
            cameraObject.transform.position = new Vector3(8, 7, -10);
            cameraObject.transform.LookAt(Vector3.zero);
            camera.rect = new Rect(0.4f, 0, 0.6f, 1);
            var lightObject = new GameObject("Directional Light", typeof(Light));
            var light = lightObject.GetComponent<Light>();
            light.type = LightType.Directional; light.intensity = 2;
            lightObject.transform.rotation = Quaternion.Euler(45, -35, 0);
            RenderSettings.sun = light;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.6f, 0.7f, 0.8f);
            var viewpoint = new GameObject("Fixed LOD Centre");
            viewpoint.transform.position = new Vector3(0, 3, 0);
            var waterRoot = new GameObject("Crest_Official_Dynamic_Water");
            waterRoot.SetActive(false);
            var water = waterRoot.AddComponent<WaterRenderer>();
            water.Surface.Material = AssetDatabase.LoadAssetAtPath<Material>(Package + "Runtime/Materials/Water.mat");
            water.Surface.Enabled = water.AnimatedWavesLod.Enabled = water.DynamicWavesLod.Enabled = true;
            water.DynamicWavesLod.Settings = settings;
            water.DynamicWavesLod.SimulationFrequency = 60;
            water.DynamicWavesLod.TextureFormatMode = LodTextureFormatMode.Precision;
            water.LodLevels = 4; water.LodResolution = 256; water.ScaleRange = new Vector2(4, 4);
            water.Viewer = camera; water.Viewpoint = viewpoint.transform; water.PrimaryLight = light;
            water.CenterOfDetailDisplacementCorrection = false;
            ConfigureEditorView(water);
            water.DepthLod.Enabled = water.FlowLod.Enabled = water.LevelLod.Enabled = false;
            water.FoamLod.Enabled = water.ShadowLod.Enabled = water.ClipLod.Enabled = false;
            water.AbsorptionLod.Enabled = water.ScatteringLod.Enabled = water.AlbedoLod.Enabled = false;
            water.Underwater.Enabled = water.Meniscus.Enabled = water.Reflections.Enabled = false;
            var bumpObject = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bumpObject.name = "Official_Add_Bump";
            DestroyImmediate(bumpObject.GetComponent<Collider>());
            bumpObject.SetActive(false);
            // Native Add Bump uses XZ offsets; use a horizontal 2 x 2 m quad.
            bumpObject.transform.rotation = Quaternion.Euler(90, 0, 0);
            bumpObject.transform.localScale = Vector3.one * 2;
            var renderer = bumpObject.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = bumpMaterial;
            var bump = bumpObject.AddComponent<DynamicWavesLodInput>(LodInputMode.Renderer);
            bump.GetData<DynamicWavesRendererLodInputData>().Renderer = renderer;
            bump.ForceRenderingOff = true;
            // Runtime-only source; a saved inactive object cannot emit while the editor is open.
            var sphereObject = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphereObject.name = "Official_Interaction_Sphere";
            DestroyImmediate(sphereObject.GetComponent<Collider>());
            sphereObject.transform.position = new Vector3(0, -0.1f, 0);
            sphereObject.transform.localScale = Vector3.one * 1.2f;
            var sphere = sphereObject.AddComponent<SphereWaterInteraction>();
            sphere.Radius = 0.6f; sphere.Weight = 1;
            sphere.CompensateForWaveMotion = 0; sphere.BoostLargeWaves = false;
            sphere.enabled = false;
            var root = new GameObject("Official_Wake_Lab");
            var lab = root.AddComponent<CrestWakeLab>();
            lab.water = water; lab.bump = bump; lab.sphere = sphere; lab.previewShader = previewShader;
            waterRoot.SetActive(true);
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            Selection.activeGameObject = root;
            Verify();
        }

        private static void ConfigureEditorView(WaterRenderer water)
        {
            var serialized = new SerializedObject(water);
            serialized.FindProperty("_FollowSceneCamera").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void ImportMissingSample(string name)
        {
            string source = Path.GetFullPath(Package + "Samples~/" + name);
            // Resolve the local package through AssetDatabase rather than assuming project-relative Packages storage.
            var packageInfo = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(Package + "package.json");
            if (packageInfo != null) source = Path.Combine(packageInfo.resolvedPath, "Samples~", name);
            string destination = Samples + name;
            if (!Directory.Exists(source)) throw new DirectoryNotFoundException(source);
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                string path = Path.Combine(destination, Path.GetRelativePath(source, file));
                if (File.Exists(path)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.Copy(file, path);
            }
            AssetDatabase.Refresh();
        }

        [MenuItem("USV/船水交互 Water Interaction/官方参考 References/Ripples")]
        private static void OpenRipples() => OpenReference("Ripples");
        [MenuItem("USV/船水交互 Water Interaction/官方参考 References/Wakes")]
        private static void OpenWakes() => OpenReference("Wakes");
        private static void OpenReference(string name)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty)
                throw new InvalidOperationException("请退出 Play 并保存当前场景。");
            ImportMissingSample(name);
            EditorSceneManager.OpenScene(Samples + name + "/Scenes/" + name + ".unity");
        }

        [MenuItem("USV/船水交互 Water Interaction/验证官方接入 Verify Official Inputs")]
        public static void Verify()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Editor-only verification; exit Play first.");
            var lab = FindFirstObjectByType<CrestWakeLab>();
            if (lab == null || lab.gameObject.scene.path != ScenePath) throw new InvalidOperationException("请打开 Official Wake Lab。");
            int checks = 0;
            void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException("Official wake check failed: " + label); checks++; }
            var config = new SerializedObject(lab.water);
            Check(config.FindProperty("_AnimatedWavesLod._Enabled").boolValue && config.FindProperty("_DynamicWavesLod._Enabled").boolValue, "required modules");
            Check(lab.water.DynamicWavesLod.SimulationFrequency == 60 && lab.water.DynamicWavesLod.Settings.HorizontalDisplace == 0,
                $"clock={lab.water.DynamicWavesLod.SimulationFrequency}, horizontal={lab.water.DynamicWavesLod.Settings.HorizontalDisplace}, settings={AssetDatabase.GetAssetPath(lab.water.DynamicWavesLod.Settings)}");
            Check(FindObjectsByType<FFTOcean_Script>().Length == 0 && FindObjectsByType<ShapeWaves>().Length == 0, "isolated from FFT and wave generators");
            Check(!lab.bump.gameObject.activeSelf && !lab.sphere.enabled, "saved editor scene has no active disturbance source");
            Check(lab.bump.GetData<DynamicWavesRendererLodInputData>().Renderer.sharedMaterial.shader.name == "Crest/Inputs/Dynamic Waves/Add Bump", "official bump shader");
            Check(!ShaderUtil.ShaderHasError(lab.previewShader), "preview shader");
            VerifyExternalInput(lab.water, Check);
            VerifyPauseKernel(Check);
            var helper = Type.GetType("WaveHarmonic.Crest.Editor.ValidatedHelper, WaveHarmonic.Crest.Shared.Editor", true);
            var validate = helper.GetMethod("ExecuteValidators", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(UnityEngine.Object) }, null);
            int errors = 0;
            void Capture(string message, string stack, LogType type) { if (type is LogType.Error or LogType.Exception or LogType.Assert) errors++; }
            Application.logMessageReceived += Capture;
            try { Check((bool)validate.Invoke(null, new object[] { lab.water }), "native water validation"); }
            finally { Application.logMessageReceived -= Capture; }
            Check(errors == 0, "no native validation errors");
            Directory.CreateDirectory("Logs");
            File.WriteAllText("Logs/CrestOfficialWakeVerification.txt", $"PASSED {checks} Editor checks; no Play run.\n" +
                "Official Add Bump and Sphere Water Interaction; external sample sign/invalid gating; native GPU pause and edge damping.\n" +
                "Runtime appearance and main-vessel FFT adapter acceptance remain with user.\n");
            Debug.Log($"官方交互接入检查通过：{checks}项，未运行 Play。请在实验室验证 Bump / Sphere、停止输入和离水。", lab);
        }

        private static void VerifyExternalInput(WaterRenderer water, Action<bool, string> check)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var root = new GameObject("External sphere check") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
            try
            {
                var sphere = root.AddComponent<SphereWaterInteraction>();
                sphere.WeightVerticalMultiplier = 0.5f;
                sphere.SampleExternalInput = (Vector3 p, out SphereWaterInteraction.ExternalInputSample s) =>
                { s = new() { Position = new Vector3(0, -0.1f, 0), BodyVelocity = new Vector3(2, 3, 4), WaterVelocity = Vector3.one }; return true; };
                var update = typeof(SphereWaterInteraction).GetMethod("OnUpdate", BindingFlags.NonPublic | BindingFlags.Instance);
                update.Invoke(sphere, new object[] { water });
                check(sphere.HasValidInput && (sphere.SampledRelativeVelocity - new Vector3(1, 1, 3)).sqrMagnitude < 0.000001f, "external 3D water speed subtraction before vertical weighting");
                sphere.SampleExternalInput = (Vector3 p, out SphereWaterInteraction.ExternalInputSample s) => { s = default; return false; };
                update.Invoke(sphere, new object[] { water });
                check(!sphere.HasValidInput && sphere.CurrentInputWeight == 0 && sphere.SampledRelativeVelocity == Vector3.zero, "invalid source stops input without flat-water fallback");
                sphere.SampleExternalInput = (Vector3 p, out SphereWaterInteraction.ExternalInputSample s) =>
                { s = new() { Position = new Vector3(0, 10, 0), BodyVelocity = Vector3.right }; return true; };
                update.Invoke(sphere, new object[] { water });
                check(sphere.HasValidInput && sphere.CurrentInputWeight == 0, "dry sphere has zero interaction weight");
            }
            finally
            {
                typeof(SphereWaterInteraction).GetMethod("OnDisable", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(root.GetComponent<SphereWaterInteraction>(), null);
                DestroyImmediate(root); EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        private static void VerifyPauseKernel(Action<bool, string> check)
        {
            const int size = 64, slices = 4;
            var shader = Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(Package + "Runtime/Shaders/Data/UpdateDynamicWaves.compute"));
            var descriptor = new RenderTextureDescriptor(size, size)
            { graphicsFormat = GraphicsFormat.R32G32_SFloat, dimension = TextureDimension.Tex2DArray, volumeDepth = slices, enableRandomWrite = true, msaaSamples = 1 };
            var source = new RenderTexture(descriptor); source.Create();
            var target = new RenderTexture(descriptor); target.Create();
            var flat = new Texture2DArray(1, 1, slices, TextureFormat.RGBAFloat, false, true);
            var depth = new Texture2DArray(1, 1, slices, TextureFormat.RGBAFloat, false, true);
            var readTarget = new RenderTexture(size, size, 0) { graphicsFormat = GraphicsFormat.R32G32_SFloat }; readTarget.Create();
            var pixels = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;
            try
            {
                using (var commands = new CommandBuffer())
                {
                    for (int i = 0; i < slices; i++)
                    { commands.SetRenderTarget(source, 0, CubemapFace.Unknown, i); commands.ClearRenderTarget(false, true, new Color(0.1f, 0.2f, 0, 0));
                        flat.SetPixels(new[] { Color.clear }, i); depth.SetPixels(new[] { new Color(-1000, 1000, 0, 0) }, i); }
                    Graphics.ExecuteCommandBuffer(commands);
                }
                flat.Apply(); depth.Apply();
                var parameters = new Vector4[15];
                for (int i = 0; i < slices; i++) parameters[i] = new Vector4(0, 0, 16f * Mathf.Pow(2, i) / size, 0);
                shader.SetVectorArray("g_Crest_SamplingParametersCascadeDynamicWaves", parameters);
                shader.SetVectorArray("g_Crest_SamplingParametersCascadeDynamicWavesSource", parameters);
                shader.SetVector("g_Crest_SamplingParametersDynamicWaves", new Vector4(slices, size, 1f / size, 0));
                foreach (var name in new[] { "Depth", "Flow", "Level" })
                { shader.SetVectorArray("g_Crest_SamplingParametersCascade" + name, parameters); shader.SetVector("g_Crest_SamplingParameters" + name, new Vector4(slices, size, 1f / size, 0)); }
                shader.SetTexture(0, "g_Crest_CascadeDynamicWavesSource", source);
                shader.SetTexture(0, "g_Crest_CascadeDepth", depth);
                shader.SetTexture(0, "g_Crest_CascadeFlow", flat);
                shader.SetTexture(0, "g_Crest_CascadeLevel", flat);
                shader.SetTexture(0, "_Crest_Target", target);
                shader.SetFloat("_Crest_Gravity", 9.81f); shader.SetFloat("_Crest_Damping", 0.3f);
                shader.SetFloat("_Crest_CourantNumber", 0.7f); shader.SetFloat("_Crest_LodChange", 0);
                shader.SetFloat("_Crest_AttenuationInShallows", 0);
                Color[] Dispatch(float dt)
                {
                    shader.SetFloat("_Crest_SimDeltaTime", dt);
                    shader.Dispatch(0, size / 8, size / 8, slices);
                    Graphics.CopyTexture(target, 0, 0, readTarget, 0, 0);
                    RenderTexture.active = readTarget;
                    pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0); pixels.Apply();
                    return pixels.GetPixels();
                }
                var paused = Dispatch(0);
                check(paused.All(c => Mathf.Abs(c.r - 0.1f) < 0.00001f && Mathf.Abs(c.g - 0.2f) < 0.00001f), "native GPU zero-dt freezes height and velocity including edges");
                var stepped = Dispatch(1f / 60);
                check(stepped[0].g < stepped[(size / 2) * size + size / 2].g && stepped[0].r < stepped[(size / 2) * size + size / 2].r, "positive-time step still absorbs edges");
            }
            finally
            {
                RenderTexture.active = previous;
                source.Release(); target.Release(); readTarget.Release();
                DestroyImmediate(source); DestroyImmediate(target); DestroyImmediate(readTarget);
                DestroyImmediate(flat); DestroyImmediate(depth); DestroyImmediate(pixels); DestroyImmediate(shader);
            }
        }
    }
}
