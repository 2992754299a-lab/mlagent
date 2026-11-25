using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace USV.Simulation.Editor
{
    [CustomEditor(typeof(FFTOcean_Script))]
    public sealed class FFTOceanInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            EditorGUILayout.HelpBox("Phillips 海浪与海面查询 / Ocean + Surface Queries\n" +
                "高度、法线、水速来自同一份 FFT 数据。船体 Water Surface 引用此组件后，由物理步驱动波浪。\n" +
                "查询要求 Choppiness = 0；水速采用平均水面处的线性波近似，不随查询深度衰减。", MessageType.Info);
            serializedObject.Update();
            Field("FFTComputeShader", "计算 Shader / Compute Shader");
            Field("FFTWaterShader", "显示 Shader / Water Shader");
            Field("surfaceSize", "海面尺寸 (m) / Surface Size");
            Field("meshCells", "网格格数 / Mesh Cells");
            Field("waveStrength", "起伏强度 / Wave Strength");
            Field("choppiness", "水平挤压 / Choppiness");
            Field("spectrumModel", "波谱方法 / Spectrum Model");
            bool phillips = serializedObject.FindProperty("spectrumModel").enumValueIndex == 1;
            if (phillips)
            {
                Field("phillipsAmplitude", "Phillips 谱强度 A / Amplitude");
                Field("phillipsShortWaveDamping", "短波抑制长度 (m) / Short Wave Damping");
                EditorGUILayout.HelpBox("按论文采用深水关系；0° 为 +Z、90° 为 +X 的风向主轴。标准平方方向项前后对称。", MessageType.None);
            }
            else Field("waterDepth", "水深 (m) / Water Depth");
            Field("layerCount", "启用层数 / Layer Count");
            SerializedProperty layers = serializedObject.FindProperty("layers");
            for (int i = 0; i < Mathf.Min(layers.arraySize, serializedObject.FindProperty("layerCount").intValue); i++)
            {
                SerializedProperty layer = layers.GetArrayElementAtIndex(i);
                layer.isExpanded = EditorGUILayout.Foldout(layer.isExpanded, "波浪层 / Layer " + i, true);
                if (!layer.isExpanded) continue;
                EditorGUI.indentLevel++;
                EditorGUILayout.PropertyField(layer.FindPropertyRelative("patchLength"), new GUIContent("周期边长 (m) / Patch Length"));
                EditorGUILayout.PropertyField(layer.FindPropertyRelative("weight"), new GUIContent("叠加权重 / Weight"));
                DrawSpectrum(layer.FindPropertyRelative("primary"), "主波谱 / Primary", phillips);
                DrawSpectrum(layer.FindPropertyRelative("secondary"), "次波谱 / Secondary", phillips);
                EditorGUI.indentLevel--;
            }
            Field("minimumWavelength", "最短波长 (m) / Minimum Wavelength");
            Field("playbackSpeed", "预览播放速度 / Playback Speed");
            using (new EditorGUI.DisabledScope(((FFTOcean_Script)target).PhysicsDriven))
                Field("automaticPlayback", "独立预览自动播放 / Automatic Playback");
            Field("seed", "随机种子 / Seed");
            Field("waterColor", "海水颜色 / Water Color");
            Field("crestColor", "浪峰颜色 / Crest Color");
            Field("smoothness", "光滑度 / Smoothness");
            Field("stillWaterRenderer", "原静水显示 / Still-water Renderer");
            Field("density", "水密度 (kg/m³) / Density");
            Field("enableSurfaceQueries", "启用海面查询 / Enable Surface Queries");
            Field("showQueryProbe", "显示查询点 / Show Query Probe");
            Field("queryProbeXZ", "查询世界坐标 XZ / Probe XZ");
            serializedObject.ApplyModifiedProperties();
            var ocean = (FFTOcean_Script)target;
            if (!Application.isPlaying) return;
            if (GUILayout.Button("重新生成波谱 / Rebuild Spectrum")) ocean.RebuildSpectrum();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.Toggle("已初始化 / Ready", ocean.IsReady);
                EditorGUILayout.Toggle("由物理步驱动 / Physics Driven", ocean.PhysicsDriven);
                EditorGUILayout.FloatField("预览时间 (s) / Preview Time", ocean.PreviewTime);
                EditorGUILayout.IntField("波谱生成次数 / Spectrum Builds", ocean.SpectrumBuildCount);
                EditorGUILayout.Toggle("海面数据就绪 / Surface Data Ready", ocean.SurfaceDataReady);
                EditorGUILayout.FloatField("数据时间 (s) / Snapshot Time", ocean.SurfaceDataTime);
                EditorGUILayout.DoubleField("同步读取耗时 (ms) / Readback", ocean.SurfaceDataReadbackMilliseconds);
                if (ocean.TrySample(new Vector3(ocean.queryProbeXZ.x, 0f, ocean.queryProbeXZ.y), ocean.SurfaceDataTime, out var sample))
                {
                    EditorGUILayout.FloatField("查询高度 (m) / Height", sample.Height);
                    EditorGUILayout.Vector3Field("水速 (m/s) / Water Velocity", sample.Velocity);
                    EditorGUILayout.Vector3Field("水面法线 / Normal", sample.Normal);
                }
            }
            if (!string.IsNullOrEmpty(ocean.SurfaceDataError)) EditorGUILayout.HelpBox(ocean.SurfaceDataError, MessageType.Warning);
            Repaint();
        }

        private void Field(string name, string label) => EditorGUILayout.PropertyField(serializedObject.FindProperty(name), new GUIContent(label), true);

        private static void DrawSpectrum(SerializedProperty spectrum, string label, bool phillips)
        {
            spectrum.isExpanded = EditorGUILayout.Foldout(spectrum.isExpanded, label, true);
            if (!spectrum.isExpanded) return;
            EditorGUI.indentLevel++;
            string[] names = phillips ? new[] { "scale", "windSpeed", "direction" }
                : new[] { "scale", "windSpeed", "direction", "fetch", "directionality", "swell", "gamma", "shortWaveFade" };
            string[] labels = { "能量比例 / Energy Scale", "风速 (m/s) / Wind Speed", "方向 (°) / Direction", "风程 (m) / Fetch",
                "方向集中度 / Directionality", "附加集中 / Swell Spreading", "峰值增强 / Gamma", "短波衰减 / Short Wave Fade" };
            for (int i = 0; i < names.Length; i++) EditorGUILayout.PropertyField(spectrum.FindPropertyRelative(names[i]), new GUIContent(labels[i]));
            EditorGUI.indentLevel--;
        }
    }

    /// <summary>Scene setup and an optional GPU/render validation menu.</summary>
    public static class FFTOceanEditor
    {
        private const string ComputePath = "Assets/Shaders/FFTOcean_Compute.compute";
        private const string ShaderPath = "Assets/Shaders/FFTOcean_Shader.shader";
        private const string PreviewName = "FFT_Ocean";
        [MenuItem("USV/海洋预览 Ocean Preview/添加或选中海面 Add or Select")]
        public static void SetupPreview()
        {
            if (Application.isPlaying) throw new InvalidOperationException("请先停止运行 / Exit Play Mode first.");
            var scene = SceneManager.GetActiveScene();
            var existing = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<FFTOcean_Script>(true)).FirstOrDefault();
            if (existing != null) { Selection.activeGameObject = existing.gameObject; return; }
            var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
            if (compute == null || shader == null) throw new InvalidOperationException("海面资源未导入 / Ocean assets are not imported.");
            var water = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<StillWaterSurface>(true)).FirstOrDefault();
            var go = new GameObject(PreviewName);
            Undo.RegisterCreatedObjectUndo(go, "Add FFT ocean");
            SceneManager.MoveGameObjectToScene(go, scene);
            if (water != null)
            {
                go.transform.SetParent(water.transform.parent, true);
                go.transform.position = water.transform.position;
            }
            var ocean = Undo.AddComponent<FFTOcean_Script>(go);
            ocean.FFTComputeShader = compute;
            ocean.FFTWaterShader = shader;
            ocean.stillWaterRenderer = water != null ? water.GetComponent<Renderer>() : null;
            EditorSceneManager.MarkSceneDirty(scene); // Never save over user changes automatically.
            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);
            Debug.Log("已添加 FFT_Ocean。点击 Play 预览海面；将船体 Water Surface 指向此组件可接入船浪交互，退出后恢复静水显示。 / Ocean added; assign the hull Water Surface to this ocean for coupling.", go);
        }

        [MenuItem("USV/海洋预览 Ocean Preview/应用 Phillips 基线 Apply Phillips Baseline")]
        public static void ApplyPhillipsBaseline()
        {
            SetupPreview();
            var ocean = Selection.activeGameObject.GetComponent<FFTOcean_Script>();
            Undo.RecordObjects(new UnityEngine.Object[] { ocean, ocean.gameObject }, "Configure Phillips ocean");
            ocean.spectrumModel = FFTOcean_Script.SpectrumModel.Phillips;
            ocean.choppiness = 0f;
            ocean.layerCount = 1;
            ocean.enableSurfaceQueries = true;
            if (ocean.name == "JONSWAP_Ocean_Preview") ocean.name = PreviewName;
            ocean.RebuildSpectrum();
            EditorUtility.SetDirty(ocean);
            EditorSceneManager.MarkSceneDirty(ocean.gameObject.scene);
        }

        [Serializable]
        private class ValidationResult
        {
            public bool ok;
            public string error, graphicsDevice;
            public float heightRms, maximumHeight, timeDifference, repeatError, zeroSpectrumError, imageDifference;
            public float directSumError, displayedHeightError, verticalVelocityError, periodicError, energyScalingError, multiLayerError;
            public bool queriesUseCache, wrongTimeRejected, choppinessRejected, zeroStrengthIsStill, zeroWindIsStill, jonswapPassed;
            public double readbackMilliseconds;
            public bool resourcesReleased, baselineRestored;
            public int spectrumBuilds;
            public string[] shaderMessages;
        }

        [MenuItem("USV/海洋预览 Ocean Preview/检查 GPU 与显示 Validate GPU and Render")]
        public static void Validate()
        {
            if (Application.isPlaying) throw new InvalidOperationException("请先停止运行 / Exit Play Mode first.");
            const string directory = "Temp/FFTOceanValidation";
            Directory.CreateDirectory(directory);
            var result = new ValidationResult { graphicsDevice = SystemInfo.graphicsDeviceName };
            var scene = EditorSceneManager.NewPreviewScene();
            FFTOcean_Script ocean = null;
            try
            {
                var go = new GameObject("Ocean GPU validation");
                SceneManager.MoveGameObjectToScene(go, scene);
                ocean = go.AddComponent<FFTOcean_Script>();
                ocean.FFTComputeShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
                ocean.FFTWaterShader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
                var baseline = new GameObject("Baseline renderer", typeof(MeshRenderer));
                SceneManager.MoveGameObjectToScene(baseline, scene);
                var renderer = baseline.GetComponent<MeshRenderer>();
                renderer.enabled = true;
                ocean.stillWaterRenderer = renderer;
                Require(ocean.Initialize(), "Ocean initialization failed.");
                Require(!renderer.enabled, "Baseline renderer was not hidden.");
                float[] first = ReadHeights(ocean.HeightTexture);
                Require(first.All(Finite), "Non-finite values in initial GPU height output.");
                result.heightRms = Rms(first);
                result.maximumHeight = first.Max(value => Mathf.Abs(value));
                Require(result.heightRms > 0.0001f && result.maximumHeight < 20f, "Unexpected wave magnitude.");
                var cameraGo = new GameObject("Ocean validation camera", typeof(Camera));
                SceneManager.MoveGameObjectToScene(cameraGo, scene);
                var camera = cameraGo.GetComponent<Camera>();
                camera.enabled = false;
                camera.scene = scene;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.45f, 0.65f, 0.8f);
                camera.nearClipPlane = 0.1f;
                camera.farClipPlane = 500f;
                camera.transform.position = new Vector3(18f, 13f, -24f);
                camera.transform.LookAt(new Vector3(0f, 0f, 6f));
                var lightGo = new GameObject("Ocean validation sun", typeof(Light));
                SceneManager.MoveGameObjectToScene(lightGo, scene);
                var sun = lightGo.GetComponent<Light>();
                sun.type = LightType.Directional;
                sun.intensity = 1.5f;
                sun.transform.rotation = Quaternion.Euler(38f, -25f, 0f);
                Color[] image0 = Capture(camera, directory + "/waves-t0.png");
                ocean.RenderAtTime(2f);
                float[] second = ReadHeights(ocean.HeightTexture);
                Require(second.All(Finite), "Non-finite values after time evolution.");
                result.timeDifference = Difference(first, second);
                Require(result.timeDifference > 0.0001f, "The waves did not evolve.");
                Color[] image2 = Capture(camera, directory + "/waves-t2.png");
                result.imageDifference = image0.Zip(image2, (a, b) => Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b)).Average();
                Require(result.imageDifference > 0.00001f, "Rendered frames did not change.");
                ocean.RenderAtTime(0f);
                result.repeatError = MaximumDifference(first, ReadHeights(ocean.HeightTexture));
                Require(result.repeatError < 0.00001f, "Fixed time/seed did not reproduce heights.");
                result.spectrumBuilds = ocean.SpectrumBuildCount;
                Require(result.spectrumBuilds == 1, "Initial spectrum was unnecessarily rebuilt each frame.");
                ValidateSurfaceQueries(ocean, result, camera, directory);
                ocean.waveStrength = 0f;
                ocean.RenderAtTime(0f);
                Capture(camera, directory + "/zero-display-amplitude.png");
                ocean.layers[0].primary.scale = 0f;
                ocean.RebuildSpectrum();
                ocean.RenderAtTime(0f);
                result.zeroSpectrumError = ReadHeights(ocean.HeightTexture).Max(value => Mathf.Abs(value));
                Require(result.zeroSpectrumError < 0.000001f, "Zero spectrum did not produce zero height.");
                ocean.ReleaseResources();
                result.resourcesReleased = !ocean.IsReady && ocean.HeightTexture == null && ocean.DisplacementTexture == null;
                result.baselineRestored = renderer.enabled;
                Require(result.resourcesReleased && result.baselineRestored, "Resources or baseline renderer not restored.");
                Require(ocean.Initialize(), "Reinitialization after cleanup failed.");
                ocean.ReleaseResources();
                result.shaderMessages = ShaderUtil.GetShaderMessages(ocean.FFTWaterShader).Select(message => message.severity + ": " + message.message).ToArray();
                Require(!ShaderUtil.ShaderHasError(ocean.FFTWaterShader), "Ocean render shader contains compiler errors.");
                result.ok = true;
            }
            catch (Exception error) { result.error = error.ToString(); Debug.LogException(error); }
            finally
            {
                if (ocean != null) ocean.ReleaseResources();
                EditorSceneManager.ClosePreviewScene(scene);
                File.WriteAllText(directory + "/result.json", JsonUtility.ToJson(result, true));
            }
            Debug.Log("FFT ocean GPU validation: " + (result.ok ? "PASS" : "FAIL") + ". See " + directory + "/result.json");
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static void ValidateSurfaceQueries(FFTOcean_Script ocean, ValidationResult result, Camera camera, string directory)
        {
            Require(ocean.SurfaceDataReady, "Surface snapshot is not ready: " + ocean.SurfaceDataError);
            ocean.transform.position = new Vector3(0f, 1.25f, 0f);
            ocean.RenderAtTime(2f);
            Color[] initial = ReadLayer(ocean.InitialSpectrumTexture, 0);
            Color[] displayed = ReadLayer(ocean.DisplacementTexture, 0);
            float step = ocean.layers[0].patchLength / FFTOcean_Script.Resolution;
            Vector3[] points = { new Vector3(0f, 0f, 0f), new Vector3(7 * step, 0f, 19 * step),
                new Vector3(-13 * step, -0.4f, 11 * step), new Vector3(127 * step, 2f, -33 * step) };
            int reads = ocean.SurfaceDataReadbackCount;
            for (int i = 0; i < points.Length; i++)
            {
                var actual = ocean.Sample(points[i], 2f);
                var reference = DirectSum(initial, ocean, points[i], 2f);
                result.directSumError = Mathf.Max(result.directSumError, Mathf.Abs(actual.Height - reference.Height),
                    (actual.Velocity - reference.Velocity).magnitude, (actual.Normal - reference.Normal).magnitude);
                int x = Mathf.RoundToInt(points[i].x / step) & (FFTOcean_Script.Resolution - 1);
                int z = Mathf.RoundToInt(points[i].z / step) & (FFTOcean_Script.Resolution - 1);
                float expectedDisplayHeight = ocean.transform.position.y + displayed[z * FFTOcean_Script.Resolution + x].g * ocean.waveStrength;
                result.displayedHeightError = Mathf.Max(result.displayedHeightError, Mathf.Abs(actual.Height - expectedDisplayHeight));
                var periodic = ocean.Sample(points[i] + new Vector3(ocean.layers[0].patchLength, 0f, -ocean.layers[0].patchLength), 2f);
                result.periodicError = Mathf.Max(result.periodicError, Mathf.Abs(periodic.Height - actual.Height), (periodic.Velocity - actual.Velocity).magnitude);
            }
            result.queriesUseCache = reads == ocean.SurfaceDataReadbackCount;
            result.wrongTimeRejected = !ocean.TrySample(Vector3.zero, 1f, out _);
            Require(result.queriesUseCache && result.wrongTimeRejected, "Queries performed readback or accepted a stale time.");
            Require(result.directSumError < 0.001f, "GPU FFT/query differs from independent Fourier/linear-wave evaluation: " + result.directSumError);
            Require(result.displayedHeightError < 0.001f && result.periodicError < 0.0001f, "Display/query height or periodic coordinates disagree.");
            const float dt = 0.002f;
            var velocity = points.Select(point => ocean.Sample(point, 2f).Velocity.y).ToArray();
            ocean.PrepareSurfaceData(2f - dt);
            var before = points.Select(point => ocean.Sample(point, 2f - dt).Height).ToArray();
            ocean.PrepareSurfaceData(2f + dt);
            for (int i = 0; i < points.Length; i++)
                result.verticalVelocityError = Mathf.Max(result.verticalVelocityError,
                    Mathf.Abs((ocean.Sample(points[i], 2f + dt).Height - before[i]) / (2f * dt) - velocity[i]));
            Require(result.verticalVelocityError < 0.002f, "Vertical water velocity is inconsistent with height evolution.");
            ocean.RenderAtTime(0f);
            float referenceRms = Rms(ReadHeights(ocean.HeightTexture));
            ocean.phillipsAmplitude *= 4f;
            ocean.RebuildSpectrum(); ocean.RenderAtTime(0f);
            result.energyScalingError = Mathf.Abs(Rms(ReadHeights(ocean.HeightTexture)) / referenceRms - 2f);
            Require(result.energyScalingError < 0.001f, "Four times Phillips energy did not double height amplitude.");
            ocean.phillipsAmplitude /= 4f;
            ocean.RebuildSpectrum(); ocean.RenderAtTime(2f);
            Vector3 offGrid = new Vector3(-0.137f, 0f, 2.718f);
            ocean.layers[0].weight = 0.3f;
            ocean.RenderAtTime(2f);
            var layer0 = ocean.Sample(offGrid, 2f);
            ocean.layerCount = 2; ocean.layers[0].weight = 0f; ocean.layers[1].weight = 0.7f;
            ocean.RebuildSpectrum(); ocean.RenderAtTime(2f);
            var layer1 = ocean.Sample(offGrid, 2f);
            ocean.layers[0].weight = 0.3f; ocean.RenderAtTime(2f);
            var combined = ocean.Sample(offGrid, 2f);
            result.multiLayerError = Mathf.Max(Mathf.Abs(combined.Height - (layer0.Height + layer1.Height - ocean.transform.position.y)),
                (combined.Velocity - layer0.Velocity - layer1.Velocity).magnitude);
            Require(result.multiLayerError < 0.0001f, "Layer weights were not shared by height and velocity queries.");
            ocean.layerCount = 1; ocean.layers[0].weight = 1f; ocean.layers[1].weight = 0.35f;
            ocean.RebuildSpectrum(); ocean.RenderAtTime(2f);
            ocean.choppiness = 0.1f; ocean.RenderAtTime(2f);
            result.choppinessRejected = !ocean.TrySample(Vector3.zero, 2f, out _);
            Require(result.choppinessRejected, "Unsupported horizontal displacement silently produced a query.");
            ocean.choppiness = 0f; ocean.waveStrength = 0f; ocean.RenderAtTime(2f);
            var zero = ocean.Sample(offGrid, 2f);
            result.zeroStrengthIsStill = zero.Height == ocean.transform.position.y && zero.Velocity == Vector3.zero && zero.Normal == Vector3.up;
            Require(result.zeroStrengthIsStill, "Zero wave strength did not produce still-water samples.");
            ocean.waveStrength = 0.6f;
            ocean.layers[0].primary.windSpeed = 0f;
            ocean.RebuildSpectrum(); ocean.RenderAtTime(2f);
            zero = ocean.Sample(offGrid, 2f);
            result.zeroWindIsStill = Mathf.Abs(zero.Height - ocean.transform.position.y) < 0.000001f && zero.Velocity.sqrMagnitude < 1e-10f;
            Require(result.zeroWindIsStill, "Zero Phillips wind did not produce still water.");
            ocean.layers[0].primary.windSpeed = 7f;
            ocean.spectrumModel = FFTOcean_Script.SpectrumModel.JONSWAP;
            ocean.RebuildSpectrum(); ocean.RenderAtTime(2f);
            var jon = ocean.Sample(offGrid, 2f);
            result.jonswapPassed = Finite(jon.Height) && jon.Velocity.sqrMagnitude > 0.000001f && Rms(ReadHeights(ocean.HeightTexture)) > 0.0001f;
            Require(result.jonswapPassed, "JONSWAP comparison mode failed.");
            Capture(camera, directory + "/jonswap-t2.png");
            ocean.spectrumModel = FFTOcean_Script.SpectrumModel.Phillips;
            ocean.transform.position = Vector3.zero;
            ocean.RebuildSpectrum(); ocean.RenderAtTime(2f);
            result.readbackMilliseconds = ocean.SurfaceDataReadbackMilliseconds;
            Capture(camera, directory + "/phillips-t2.png");
        }

        // Slow reference sum in double precision, independent of the GPU IFFT and CPU bilinear lookup.
        private static StillWaterSurface.WaterSample DirectSum(Color[] initial, FFTOcean_Script ocean, Vector3 point, float time)
        {
            double height = 0, sx = 0, sz = 0, ux = 0, uy = 0, uz = 0;
            int n = FFTOcean_Script.Resolution;
            double dk = 2.0 * Math.PI / ocean.layers[0].patchLength;
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                Color h = initial[z * n + x];
                if (h.r == 0f && h.g == 0f && h.b == 0f && h.a == 0f) continue;
                double kx = (x - n / 2) * dk, kz = (z - n / 2) * dk;
                double k = Math.Sqrt(kx * kx + kz * kz);
                if (k < 0.0001) continue;
                double omega = Math.Sqrt(9.81 * k), c = Math.Cos(omega * time), s = Math.Sin(omega * time);
                double pr = h.r * c + h.g * s, pi = h.g * c - h.r * s;
                double nr = h.b * c - h.a * s, ni = h.a * c + h.b * s;
                double cr = Math.Cos(kx * point.x + kz * point.z), si = Math.Sin(kx * point.x + kz * point.z);
                double real = (pr + nr) * cr - (pi + ni) * si;
                double imaginary = (pr + nr) * si + (pi + ni) * cr;
                double differenceReal = (pr - nr) * cr - (pi - ni) * si;
                double differenceImaginary = (pr - nr) * si + (pi - ni) * cr;
                height += real; sx -= kx * imaginary; sz -= kz * imaginary;
                ux += 9.81 * kx / omega * differenceReal;
                uz += 9.81 * kz / omega * differenceReal;
                uy += omega * differenceImaginary;
            }
            float scale = ocean.waveStrength * ocean.layers[0].weight;
            return new StillWaterSurface.WaterSample(ocean.transform.position.y + (float)height * scale,
                new Vector3((float)ux, (float)uy, (float)uz) * scale,
                new Vector3(-(float)sx * scale, 1f, -(float)sz * scale).normalized);
        }

        private static Color[] ReadLayer(RenderTexture source, int layer)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture copy = RenderTexture.GetTemporary(source.width, source.height, 0, source.format, RenderTextureReadWrite.Linear);
            var readable = new Texture2D(source.width, source.height, TextureFormat.RGBAFloat, false, true);
            try
            {
                Graphics.CopyTexture(source, layer, 0, copy, 0, 0);
                RenderTexture.active = copy;
                readable.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
                readable.Apply();
                return readable.GetPixels();
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(copy); UnityEngine.Object.DestroyImmediate(readable); }
        }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private static float Rms(float[] values) => Mathf.Sqrt(values.Select(value => value * value).Average());
        private static float Difference(float[] a, float[] b) => Mathf.Sqrt(a.Zip(b, (x, y) => (x - y) * (x - y)).Average());
        private static float MaximumDifference(float[] a, float[] b) => a.Zip(b, (x, y) => Mathf.Abs(x - y)).Max();

        private static float[] ReadHeights(RenderTexture texture)
        {
            RenderTexture previous = RenderTexture.active;
            var readable = new Texture2D(texture.width, texture.height, TextureFormat.RGBAFloat, false, true);
            try
            {
                RenderTexture.active = texture;
                readable.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
                readable.Apply();
                return readable.GetPixels().Select(pixel => pixel.r).ToArray();
            }
            finally { RenderTexture.active = previous; UnityEngine.Object.DestroyImmediate(readable); }
        }

        private static Color[] Capture(Camera camera, string path)
        {
            var texture = new RenderTexture(960, 600, 24, RenderTextureFormat.ARGB32);
            var readable = new Texture2D(960, 600, TextureFormat.RGB24, false);
            RenderTexture previous = RenderTexture.active;
            try
            {
                texture.Create();
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = texture };
                RenderPipeline.SubmitRenderRequest(camera, request);
                RenderTexture.active = texture;
                readable.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
                readable.Apply();
                File.WriteAllBytes(path, readable.EncodeToPNG());
                return readable.GetPixels();
            }
            finally
            {
                RenderTexture.active = previous;
                texture.Release();
                UnityEngine.Object.DestroyImmediate(texture);
                UnityEngine.Object.DestroyImmediate(readable);
            }
        }
    }
}
