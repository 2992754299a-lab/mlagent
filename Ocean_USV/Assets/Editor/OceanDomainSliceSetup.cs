using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    public static class OceanDomainSliceSetup
    {
        private const string MainScenePath = "Assets/Scenes/Main.unity";
        private const string MaterialsFolder = "Assets/Materials/Environment";
        private const string SliceFolder = MaterialsFolder + "/DomainSlice";
        private const string SliceLitShader = "USV/Environment/DomainSliceLit";
        private const string SliceWallShader = "USV/Environment/DomainSliceWall";
        private const string IslandAlbedo = "_SampleTexture2D_87e91fbd6a714e76bab5a1043f157555_Texture_1_Texture2D";
        private const string IslandNormal = "_SampleTexture2D_f88bb44809284aceab57f4b3e55313f7_Texture_1_Texture2D";
        private const string IslandRoughness = "_SampleTexture2D_ce646c1ebe204690bbd69fdf5f3bdca6_Texture_1_Texture2D";

        [MenuItem("USV/Ocean Domain/Setup 500x500 Slice Switch in Main.unity")]
        public static void SetupMainScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            Scene scene = EditorSceneManager.OpenScene(MainScenePath, OpenSceneMode.Single);
            WaterRenderer water = UnityEngine.Object.FindAnyObjectByType<WaterRenderer>();
            if (water == null)
                throw new InvalidOperationException("Main.unity is missing a Crest WaterRenderer.");

            Transform terrainRoot = FindTerrainRoot();
            Shader litShader = RequireShader(SliceLitShader);
            Shader wallShader = RequireShader(SliceWallShader);
            Shader unlitShader = RequireShader("Universal Render Pipeline/Unlit");
            DynamicObstacleDirector obstacles = UnityEngine.Object.FindAnyObjectByType<DynamicObstacleDirector>();
            EnsureSliceFolder();

            GameObject root = Array.Find(scene.GetRootGameObjects(), item => item.name == "OceanDomainSlice")
                ?? new GameObject("OceanDomainSlice");
            root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            root.transform.localScale = Vector3.one;
            OceanDomainSliceSwitch target = GetOrAdd<OceanDomainSliceSwitch>(root);

            Transform trainingBody = GetOrCreateChild(root.transform, "TrainingWaterBody");
            WaterBody body = GetOrAdd<WaterBody>(trainingBody.gameObject);
            body.Clipped = true;

            GameObject outline = GetOrCreateChild(root.transform, "DomainBoundaryOutline").gameObject;
            LineRenderer line = GetOrAdd<LineRenderer>(outline);
            line.useWorldSpace = true;
            line.loop = true;
            line.widthMultiplier = 0.6f;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.sharedMaterial = GetOrCreateMaterial(SliceFolder + "/DomainBoundaryLine.mat", unlitShader);
            line.sharedMaterial.SetColor("_BaseColor", new Color(0.1f, 0.95f, 1f));
            EditorUtility.SetDirty(line.sharedMaterial);

            Transform walls = GetOrCreateChild(root.transform, "CrossSectionWalls");
            GetOrAdd<MeshFilter>(walls.gameObject).sharedMesh = GetOrCreateWallMesh();
            MeshRenderer wallRenderer = GetOrAdd<MeshRenderer>(walls.gameObject);
            wallRenderer.shadowCastingMode = ShadowCastingMode.Off;
            wallRenderer.receiveShadows = false;
            wallRenderer.sharedMaterial = GetOrCreateMaterial(SliceFolder + "/DomainSliceWall.mat", wallShader);

            var serializedWater = new SerializedObject(water);
            SerializedProperty overrideResolution = serializedWater.FindProperty("_ClipLod._OverrideResolution");
            SerializedProperty resolution = serializedWater.FindProperty("_ClipLod._Resolution");
            if (overrideResolution == null || resolution == null)
                throw new InvalidOperationException("Crest WaterRenderer is missing its Clip LOD resolution settings.");
            overrideResolution.boolValue = true;
            resolution.intValue = 512;
            serializedWater.ApplyModifiedProperties();

            RebuildTerrainBindings(target, terrainRoot, litShader);
            target.waterRenderer = water;
            target.trainingWaterBody = body;
            target.boundaryLine = line;
            target.crossSectionWallsRoot = walls;
            target.dynamicObstacleDirector = obstacles;
            target.domainCenterXZ = Vector2.zero;
            target.domainSizeXZ = new Vector2(500f, 500f);
            target.SetDisplayMode(OceanDomainDisplayMode.VastOcean);

            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene))
                throw new InvalidOperationException("Could not save the domain slice setup in Main.unity.");

            Debug.Log($"Ocean domain slice configured in Main.unity (500 × 500 m, {target.terrainBindings.Count} terrain renderers).", target);
        }

        public static void RebuildTerrainBindings(OceanDomainSliceSwitch target, Transform terrainRoot)
        {
            Shader litShader = RequireShader(SliceLitShader);
            EnsureSliceFolder();
            RebuildTerrainBindings(target, terrainRoot, litShader);
        }

        private static void RebuildTerrainBindings(OceanDomainSliceSwitch target, Transform terrainRoot, Shader litShader)
        {
            var originalsBySlice = new Dictionary<Material, Material>();
            foreach (TerrainMaterialBinding binding in target.terrainBindings)
            {
                for (int i = 0; i < binding.slicedMaterials.Length; i++)
                {
                    Material sliced = binding.slicedMaterials[i];
                    if (sliced != null)
                        originalsBySlice[sliced] = binding.originalMaterials[i];
                }
            }

            var slicesByOriginal = new Dictionary<Material, Material>();
            var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var boundRenderers = new HashSet<MeshRenderer>();
            var bindings = new List<TerrainMaterialBinding>();
            foreach (MeshRenderer renderer in terrainRoot.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;

                Material[] originals = renderer.sharedMaterials;
                var slices = new Material[originals.Length];
                for (int i = 0; i < originals.Length; i++)
                {
                    Material original = originals[i];
                    if (original == null)
                        continue;

                    if (original.shader == litShader)
                    {
                        if (!originalsBySlice.TryGetValue(original, out Material source) || source == null)
                            throw new InvalidOperationException($"Terrain renderer '{renderer.name}' has a sliced material '{original.name}' without an original binding.");
                        original = source;
                        originals[i] = source;
                    }

                    if (!slicesByOriginal.TryGetValue(original, out Material sliced))
                    {
                        string basePath = SliceFolder + "/Slice_" + SanitizeName(original.name);
                        string path = basePath + ".mat";
                        for (int suffix = 2; !usedPaths.Add(path); suffix++)
                            path = $"{basePath}_{suffix}.mat";

                        sliced = GetOrCreateMaterial(path, litShader);
                        CopyTerrainMaterial(original, sliced);
                        slicesByOriginal.Add(original, sliced);
                    }

                    slices[i] = sliced;
                }

                boundRenderers.Add(renderer);
                bindings.Add(new TerrainMaterialBinding
                {
                    renderer = renderer,
                    originalMaterials = originals,
                    slicedMaterials = slices,
                });
            }

            foreach (TerrainMaterialBinding oldBinding in target.terrainBindings)
            {
                MeshRenderer renderer = oldBinding.renderer;
                if (renderer == null || boundRenderers.Contains(renderer))
                    continue;

                Material[] materials = renderer.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < materials.Length; i++)
                {
                    Material material = materials[i];
                    if (material != null && originalsBySlice.TryGetValue(material, out Material original))
                    {
                        materials[i] = original;
                        changed = true;
                    }
                }

                if (changed)
                    renderer.sharedMaterials = materials;
            }

            target.terrainBindings = bindings;
        }

        internal static Transform FindTerrainRoot()
        {
            GameObject terrain = GameObject.Find("地形");
            if (terrain == null)
                throw new InvalidOperationException("The scene is missing the active terrain root '地形'.");
            return terrain.transform;
        }

        private static Shader RequireShader(string name)
        {
            Shader shader = Shader.Find(name);
            if (shader == null)
                throw new InvalidOperationException($"Required shader '{name}' was not found.");
            return shader;
        }

        private static void EnsureSliceFolder()
        {
            if (!AssetDatabase.IsValidFolder(SliceFolder) && string.IsNullOrEmpty(AssetDatabase.CreateFolder(MaterialsFolder, "DomainSlice")))
                throw new InvalidOperationException($"Could not create asset folder '{SliceFolder}'.");
        }

        private static T GetOrAdd<T>(GameObject owner) where T : Component
        {
            return owner.TryGetComponent<T>(out T component) ? component : owner.AddComponent<T>();
        }

        private static Transform GetOrCreateChild(Transform parent, string name)
        {
            Transform child = parent.Find(name);
            if (child == null)
            {
                child = new GameObject(name).transform;
                child.SetParent(parent, false);
            }
            child.localRotation = Quaternion.identity;
            return child;
        }

        private static Material GetOrCreateMaterial(string path, Shader shader)
        {
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, path);
            }
            else if (material.shader != shader)
            {
                material.shader = shader;
                EditorUtility.SetDirty(material);
            }

            return material;
        }

        private static string SanitizeName(string name)
        {
            foreach (char character in Path.GetInvalidFileNameChars())
                name = name.Replace(character, '_');
            return name;
        }

        private static void CopyTerrainMaterial(Material original, Material sliced)
        {
            bool isIsland = original.HasProperty(IslandAlbedo);
            string albedo = isIsland ? IslandAlbedo : original.HasProperty("_BaseMap") ? "_BaseMap" : "_MainTex";
            string color = original.HasProperty("_BaseColor") ? "_BaseColor" : "_Color";
            bool hasAlbedo = original.HasProperty(albedo);
            sliced.SetTexture("_BaseMap", hasAlbedo ? original.GetTexture(albedo) : null);
            sliced.SetTextureScale("_BaseMap", hasAlbedo ? original.GetTextureScale(albedo) : Vector2.one);
            sliced.SetTextureOffset("_BaseMap", hasAlbedo ? original.GetTextureOffset(albedo) : Vector2.zero);
            sliced.SetColor("_BaseColor", !isIsland && original.HasProperty(color) ? original.GetColor(color) : Color.white);

            string normal = isIsland ? IslandNormal : "_BumpMap";
            Texture normalTexture = original.HasProperty(normal) ? original.GetTexture(normal) : null;
            sliced.SetTexture("_BumpMap", normalTexture);
            CoreUtils.SetKeyword(sliced, "_NORMALMAP", normalTexture != null);
            sliced.SetFloat("_BumpScale", original.HasProperty("_BumpScale") ? original.GetFloat("_BumpScale") : 1f);
            sliced.SetFloat("_Metallic", original.HasProperty("_Metallic") ? original.GetFloat("_Metallic") : 0f);
            sliced.SetFloat("_Smoothness", original.HasProperty("_Smoothness") ? original.GetFloat("_Smoothness") : 0.5f);

            Texture roughness = isIsland ? original.GetTexture(IslandRoughness) : null;
            sliced.SetTexture("_RoughnessMap", roughness);
            sliced.SetFloat("_UseRoughnessMap", roughness != null ? 1f : 0f);
            CoreUtils.SetKeyword(sliced, "_USV_USE_ROUGHNESS_MAP", roughness != null);
            sliced.SetFloat("_Cull", 0f);
            EditorUtility.SetDirty(sliced);
        }

        private static Mesh GetOrCreateWallMesh()
        {
            const string path = SliceFolder + "/DomainSliceWalls.asset";
            Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (mesh != null)
                return mesh;

            var corners = new[]
            {
                new Vector3(-0.5f, 0f, -0.5f),
                new Vector3(0.5f, 0f, -0.5f),
                new Vector3(0.5f, 0f, 0.5f),
                new Vector3(-0.5f, 0f, 0.5f),
            };
            var vertices = new Vector3[16];
            var uv = new Vector2[16];
            var triangles = new int[24];
            for (int side = 0; side < corners.Length; side++)
            {
                Vector3 start = corners[side];
                Vector3 end = corners[(side + 1) % corners.Length];
                int vertex = side * 4;
                vertices[vertex] = start + Vector3.down;
                vertices[vertex + 1] = start;
                vertices[vertex + 2] = end;
                vertices[vertex + 3] = end + Vector3.down;
                uv[vertex] = Vector2.zero;
                uv[vertex + 1] = Vector2.up;
                uv[vertex + 2] = Vector2.one;
                uv[vertex + 3] = Vector2.right;

                int index = side * 6;
                triangles[index] = vertex;
                triangles[index + 1] = vertex + 1;
                triangles[index + 2] = vertex + 2;
                triangles[index + 3] = vertex;
                triangles[index + 4] = vertex + 2;
                triangles[index + 5] = vertex + 3;
            }

            mesh = new Mesh { name = "DomainSliceWalls", vertices = vertices, uv = uv, triangles = triangles };
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }
    }

    [CustomEditor(typeof(OceanDomainSliceSwitch))]
    public sealed class OceanDomainSliceSwitchEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var slice = (OceanDomainSliceSwitch)target;
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawModeButton(slice, "广阔海域", OceanDomainDisplayMode.VastOcean);
                DrawModeButton(slice, "广阔 + 边界线", OceanDomainDisplayMode.VastWithBoundary);
                DrawModeButton(slice, "500×500 切蛋糕", OceanDomainDisplayMode.TrainingSlice);
            }

            if (GUILayout.Button("重建地形裁剪材质映射"))
            {
                Transform terrain = OceanDomainSliceSetup.FindTerrainRoot();
                Undo.RecordObject(slice, "Rebuild Ocean Domain Terrain Bindings");
                OceanDomainSliceSetup.RebuildTerrainBindings(slice, terrain);
                slice.ApplyMode();
                AssetDatabase.SaveAssets();
            }
        }

        private static void DrawModeButton(OceanDomainSliceSwitch slice, string label, OceanDomainDisplayMode mode)
        {
            if (GUILayout.Button(label))
            {
                Undo.RecordObject(slice, "Change Ocean Domain Display Mode");
                slice.SetDisplayMode(mode);
            }
        }
    }
}
