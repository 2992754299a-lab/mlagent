using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    public static class BoatAttackAppearanceEditor
    {
        private const string WaterPath = "Assets/Settings/BoatAttackFFT_Water.mat";
        private const string SkyPath = "Assets/Settings/BoatAttack_ClearSky.mat";
        private const string GradePath = "Assets/Settings/BoatAttack_ColorGrade.asset";
        private const string ArtPath = "Assets/Art/BoatAttack/";
        private const string ShaderPath = "Assets/Shaders/BoatAttack/BoatAttackCrest.shader";

        [MenuItem("USV/Boat Attack 外观/1 应用外观 Apply Appearance")]
        public static void Apply()
        {
            if (Application.isPlaying) throw new InvalidOperationException("请先退出 Play。");
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var bridges = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<FFTToCrestDisplay>(true)).ToArray();
            if (bridges.Length != 1 || bridges[0].water == null || bridges[0].source == null)
                throw new InvalidOperationException("请打开无人艇场景，场景中应有一个已配置的 FFTToCrestDisplay。");
            var bridge = bridges[0];
            var water = bridge.water;
            var material = WaterMaterial();
            var sky = SkyMaterial();
            var grade = AssetDatabase.LoadAssetAtPath<VolumeProfile>(GradePath);
            if (grade == null || grade.components.Any(c => c == null))
                throw new InvalidOperationException("Boat Attack 调色配置存在缺失组件；请先等待资源导入完成。");

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Apply Boat Attack appearance");
            foreach (var settings in Resources.FindObjectsOfTypeAll<RenderSettings>())
                Undo.RecordObject(settings, "Set Boat Attack environment");
            Undo.RecordObject(water, "Set water appearance");
            water.enabled = false;
            water.Surface.Material = material;
            FFTToCrestDisplay.ConfigureWater(water);
            // This surface-only port does not provide underwater fog or motion-vector passes.
            water.Underwater.Enabled = false;
            water.Meniscus.Enabled = false;
            water.WriteMotionVectors = false;
            // This shader uses URP scene depth/shadows and its own optional foam mask.
            water.DepthLod.Enabled = false;
            water.FoamLod.Enabled = false;
            water.ShadowLod.Enabled = false;
            water.Reflections.Enabled = true;
            water.Reflections.ReflectionSide = WaterReflectionSide.Above;
            water.Reflections.Resolution = 512;
            water.Reflections.Layers = ~(1 << water.Surface.Layer);
            water.Reflections.RenderOnlySingleCamera = false;
            water.Reflections.HDR = true;
            water.enabled = true;

            var sun = RenderSettings.sun;
            if (sun == null)
                sun = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Light>(true))
                    .FirstOrDefault(l => l.type == LightType.Directional && l.isActiveAndEnabled);
            if (sun != null)
            {
                Undo.RecordObjects(new UnityEngine.Object[] { sun, sun.transform }, "Set Boat Attack sunlight");
                sun.transform.rotation = Quaternion.Euler(35f, 240f, 0f);
                sun.color = new Color(0.9339623f, 0.8468677f, 0.6828498f);
                sun.intensity = 4f;
                sun.useColorTemperature = false;
                RenderSettings.sun = sun;
            }
            RenderSettings.skybox = sky;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = 1f;

            var camera = Camera.main;
            if (camera != null)
            {
                Undo.RecordObject(camera, "Set camera background");
                camera.clearFlags = CameraClearFlags.Skybox;
                var data = camera.GetUniversalAdditionalCameraData();
                Undo.RecordObject(data, "Enable water color, depth and grading");
                data.requiresDepthOption = CameraOverrideOption.On;
                data.requiresColorOption = CameraOverrideOption.On;
                data.renderPostProcessing = true;
                data.volumeLayerMask |= 1;
                water.Viewer = camera;
            }

            if (!grade.TryGet<Tonemapping>(out var tonemapping))
            {
                tonemapping = grade.Add<Tonemapping>(true);
                AssetDatabase.AddObjectToAsset(tonemapping, grade);
            }
            tonemapping.mode.Override(TonemappingMode.ACES);
            EditorUtility.SetDirty(tonemapping);
            EditorUtility.SetDirty(grade);
            AssetDatabase.SaveAssetIfDirty(grade);

            var root = scene.GetRootGameObjects().FirstOrDefault(g => g.name == "BoatAttack_Environment");
            if (root == null)
            {
                root = new GameObject("BoatAttack_Environment");
                Undo.RegisterCreatedObjectUndo(root, "Add appearance color grading");
            }
            var volume = root.GetComponent<Volume>() ?? Undo.AddComponent<Volume>(root);
            Undo.RecordObject(volume, "Set Boat Attack color grading");
            volume.isGlobal = true;
            volume.priority = 100;
            volume.weight = 1;
            volume.sharedProfile = grade;

            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (pipeline != null)
            {
                var serialized = new SerializedObject(pipeline);
                var downsampling = serialized.FindProperty("m_OpaqueDownsampling");
                if (downsampling != null)
                {
                    downsampling.intValue = (int)Downsampling.None;
                    serialized.ApplyModifiedProperties();
                    AssetDatabase.SaveAssetIfDirty(pipeline);
                }
            }
            Shader.SetGlobalFloat("_USVReflectionAvailable", 1f);
            Shader.SetGlobalFloat("_USVSeaLevel", bridge.source.transform.position.y);
            EditorSceneManager.MarkSceneDirty(scene);
            Undo.CollapseUndoOperations(group);
            SceneView.RepaintAll();
            EditorApplication.QueuePlayerLoopUpdate();
            Selection.activeGameObject = water.gameObject;
            Debug.Log("Boat Attack 外观已配置。FFT 和船体受力未改动。请保存场景，再按几何、水色、反射顺序验收。", water);
        }

        private static Material WaterMaterial()
        {
            var existing = AssetDatabase.LoadAssetAtPath<Material>(WaterPath);
            if (existing != null)
            {
                // These are uniform UI toggles, not shader variants.
                existing.DisableKeyword("_CREST_PLANARREFLECTIONSENABLED_ON");
                existing.DisableKeyword("_GEOMETRYONLY_ON");
                existing.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                EditorUtility.SetDirty(existing);
                AssetDatabase.SaveAssetIfDirty(existing);
                return existing;
            }
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
            if (shader == null) throw new InvalidOperationException("请先等待 Boat Attack Shader 导入完成。");
            var material = new Material(shader) { name = "BoatAttackFFT_Water", enableInstancing = true };
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            if (!material.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"))
                throw new InvalidOperationException("水面 Shader 缺少 Crest 透明队列所需的关键字。");
            EnsureRamp();
            material.SetTexture("_AbsorptionScatteringRamp", RequiredTexture("BoatAttack_Ramp.png"));
            material.SetTexture("_SurfaceMap", RequiredTexture("WaterSurface_single.tif"));
            material.SetTexture("_FoamMap", RequiredTexture("WaterFoam.png"));
            material.SetFloat("_Visibility", 9f); // Original demo's WaterSurfaceData, not a wave amplitude.
            material.SetFloat("_FoamStrength", 0f);
            AssetDatabase.CreateAsset(material, WaterPath);
            return material;
        }

        private static void EnsureRamp()
        {
            const string path = ArtPath + "BoatAttack_Ramp.png";
            if (AssetDatabase.LoadAssetAtPath<Texture2D>(path) != null) return;
            // Original Assets/Data/WaterSurfaceData.asset, pinned in SOURCE.json.
            var absorption = new Gradient();
            absorption.SetKeys(new[]
            {
                new GradientColorKey(Color.white, 0),
                new GradientColorKey(new Color(0.8117647f, 1, 1), 488f / 65535),
                new GradientColorKey(new Color(0.13510147f, 0.8679245f, 0.8679245f), 2338f / 65535),
                new GradientColorKey(new Color(0.021626905f, 0.49048996f, 0.509434f), 16925f / 65535),
                new GradientColorKey(new Color(0, 0.275f, 0.44f), 34547f / 65535),
                new GradientColorKey(Color.black, 1)
            }, new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(1, 1) });
            var scattering = new Gradient();
            scattering.SetKeys(new[]
            {
                new GradientColorKey(new Color(0.18356179f, 0.23584908f, 0.21841997f), 0),
                new GradientColorKey(new Color(0.23375759f, 0.4811321f, 0.47868282f), 21566f / 65535),
                new GradientColorKey(new Color(0.11574403f, 0.41769665f, 0.4811321f), 1)
            }, new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(1, 1) });
            var foam = RequiredTexture("DefaultFoamRamp.tif");
            var texture = new Texture2D(128, 4, TextureFormat.RGBA32, false);
            try
            {
                var colors = new Color[128 * 4];
                for (int i = 0; i < 128; i++)
                {
                    colors[i] = absorption.Evaluate(i / 128f);
                    colors[i + 128] = scattering.Evaluate(i / 128f);
                    colors[i + 256] = foam.GetPixelBilinear(i / 128f, 0.5f);
                }
                texture.SetPixels(colors);
                texture.Apply();
                File.WriteAllBytes(path, texture.EncodeToPNG());
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.mipmapEnabled = false;
            importer.sRGBTexture = true;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.SaveAndReimport();
        }

        private static Texture2D RequiredTexture(string name)
        {
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(ArtPath + name);
            if (texture == null) throw new InvalidOperationException("缺少外观纹理：" + name);
            return texture;
        }

        private static Material SkyMaterial()
        {
            var existing = AssetDatabase.LoadAssetAtPath<Material>(SkyPath);
            if (existing != null) return existing;
            var shader = Shader.Find("USV/Sky/Boat Attack Clear");
            if (shader == null) throw new InvalidOperationException("缺少 Boat Attack 天空 Shader。");
            var material = new Material(shader) { name = "BoatAttack_ClearSky" };
            material.SetFloat("_SunDisk", 2);
            material.EnableKeyword("_SUNDISK_HIGH_QUALITY");
            material.SetFloat("_SunSize", 0.025f);
            material.SetFloat("_SunSizeConvergence", 1);
            material.SetFloat("_AtmosphereThickness", 0.6f);
            material.SetFloat("_Exposure", 4);
            material.SetColor("_SkyTint", Color.white);
            material.SetColor("_GroundColor", new Color(0.43454075f, 0.6274593f, 0.8773585f));
            AssetDatabase.CreateAsset(material, SkyPath);
            return material;
        }

        [MenuItem("USV/Boat Attack 外观/2 几何验收 Geometry Only")]
        public static void GeometryOnly() => SetGeometryOnly(true);
        [MenuItem("USV/Boat Attack 外观/3 完整外观 Full Appearance")]
        public static void FullAppearance() => SetGeometryOnly(false);

        private static void SetGeometryOnly(bool value)
        {
            var material = WaterMaterial();
            Undo.RecordObject(material, "Set water acceptance view");
            material.SetFloat("_GeometryOnly", value ? 1 : 0);
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);
            SceneView.RepaintAll();
        }

        [MenuItem("USV/Boat Attack 外观/验证 Shader Verify Shaders")]
        public static void VerifyShaders()
        {
            var report = new System.Text.StringBuilder();
            bool failed = false;
            foreach (var path in new[] { ShaderPath, "Assets/Shaders/BoatAttack/BoatAttackSky.shader" })
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader == null) { failed = true; report.AppendLine("MISSING " + path); continue; }
                ShaderUtil.ClearShaderMessages(shader);
                if (path == ShaderPath)
                {
                    bool supportsForwardPlus = shader.keywordSpace.keywords.Any(k => k.name == "_CLUSTER_LIGHT_LOOP");
                    report.AppendLine("Forward+ variant declared=" + supportsForwardPlus);
                    failed |= !supportsForwardPlus;
                }
                var material = new Material(shader);
                try
                {
                    string[][] variants = path == ShaderPath ? new[]
                    {
                        new[] { "_SURFACE_TYPE_TRANSPARENT" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "INSTANCING_ON" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_MAIN_LIGHT_SHADOWS", "_SHADOWS_SOFT_MEDIUM" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_CLUSTER_LIGHT_LOOP" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_CLUSTER_LIGHT_LOOP", "INSTANCING_ON" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_CLUSTER_LIGHT_LOOP", "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_ATLAS" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_CLUSTER_LIGHT_LOOP", "INSTANCING_ON", "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_BOX_PROJECTION", "_REFLECTION_PROBE_ATLAS", "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT_MEDIUM" }
                    } : new[] { new[] { "_SUNDISK_HIGH_QUALITY" } };
                    foreach (var keywords in variants)
                    {
                        material.shaderKeywords = keywords;
                        material.enableInstancing = keywords.Contains("INSTANCING_ON");
                        for (int pass = 0; pass < material.passCount; pass++)
                            ShaderUtil.CompilePass(material, pass, true);
                    }
                    foreach (var message in ShaderUtil.GetShaderMessages(shader))
                    {
                        report.AppendLine($"{message.severity}: {message.file}:{message.line}: {message.message}");
                        failed |= message.severity.ToString() == "Error";
                    }
                    report.AppendLine($"{path}: passes={material.passCount}; variants={variants.Length}; supported={shader.isSupported}");
                    failed |= !shader.isSupported;
                }
                finally { UnityEngine.Object.DestroyImmediate(material); }
            }
            string output = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/BoatAttackShaderVerification.txt"));
            File.WriteAllText(output, (failed ? "FAILED\n" : "PASSED\n") + report);
            if (failed) throw new InvalidOperationException("Boat Attack Shader 编译失败，详见 " + output + "\n" + report);
            Debug.Log("Boat Attack Shader 静态编译通过；运行验收尚未执行。\n" + report);
        }
    }
}
