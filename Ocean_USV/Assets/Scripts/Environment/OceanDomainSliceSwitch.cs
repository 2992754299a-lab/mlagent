using System;
using System.Collections.Generic;
using UnityEngine;
using WaveHarmonic.Crest;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace USV.Simulation
{
    public enum OceanDomainDisplayMode
    {
        [InspectorName("广阔海域 (Vast Ocean)")] VastOcean = 0,
        [InspectorName("广阔海域 + 500×500 边界线 (Vast + Boundary)")] VastWithBoundary = 1,
        [InspectorName("500×500 切蛋糕展示 (Training Slice)")] TrainingSlice = 2,
    }

    [Serializable]
    public struct TerrainMaterialBinding
    {
        public MeshRenderer renderer;
        public Material[] originalMaterials;
        public Material[] slicedMaterials;
    }

    [ExecuteAlways, DisallowMultipleComponent, AddComponentMenu("USV/海域展示范围开关 (Ocean Domain Slice Switch)")]
    public sealed class OceanDomainSliceSwitch : MonoBehaviour
    {
        private static readonly int DomainSliceEnabledId = Shader.PropertyToID("_USV_DomainSliceEnabled");
        private static readonly int DomainSliceBoundsId = Shader.PropertyToID("_USV_DomainSliceBounds");

        [InspectorName("海域展示模式")] public OceanDomainDisplayMode displayMode = OceanDomainDisplayMode.VastOcean;
        [InspectorName("展示范围中心 (X/Z)")] public Vector2 domainCenterXZ = Vector2.zero;
        [InspectorName("展示范围尺寸 (X/Z)")] public Vector2 domainSizeXZ = new Vector2(500f, 500f);
        [InspectorName("Crest 海面渲染器")] public WaterRenderer waterRenderer;
        [InspectorName("训练海域水体")] public WaterBody trainingWaterBody;
        [InspectorName("地形材质映射")] public List<TerrainMaterialBinding> terrainBindings = new List<TerrainMaterialBinding>();

        [InspectorName("显示边界线")] public bool showBoundaryOutline = true;
        [InspectorName("边界线渲染器")] public LineRenderer boundaryLine;
        [InspectorName("边界线高度偏移")] public float boundaryHeightOffset = 0.35f;
        [InspectorName("显示剖面墙")] public bool showCrossSectionWalls = true;
        [InspectorName("剖面墙根节点")] public Transform crossSectionWallsRoot;
        [InspectorName("剖面墙底部世界高度")] public float wallBottomY = -40f;

        [InspectorName("启用运行时快捷键")] public bool enableRuntimeHotkey = true;
#if ENABLE_INPUT_SYSTEM
        [InspectorName("切换模式快捷键")] public Key cycleModeHotkey = Key.F8;
#endif

        [InspectorName("动态障碍物控制器")] public DynamicObstacleDirector dynamicObstacleDirector;
        [InspectorName("同步障碍物海域半尺寸")] public bool syncObstacleArenaHalfSize = false;
        [InspectorName("障碍物边界余量 (米)")] public float obstacleMarginMeters = 50f;

        public Rect BoundsXZ
        {
            get
            {
                Vector2 halfSize = domainSizeXZ * 0.5f;
                Vector2 min = domainCenterXZ - halfSize;
                Vector2 max = domainCenterXZ + halfSize;
                return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            }
        }

        public bool ContainsXZ(Vector3 worldPosition)
        {
            Rect bounds = BoundsXZ;
            return worldPosition.x >= bounds.xMin && worldPosition.x <= bounds.xMax
                && worldPosition.z >= bounds.yMin && worldPosition.z <= bounds.yMax;
        }

        public void SetDisplayMode(OceanDomainDisplayMode mode)
        {
            displayMode = mode;
            ApplyMode();
        }

        public void SetTrainingSlice(bool enabled)
        {
            SetDisplayMode(enabled ? OceanDomainDisplayMode.TrainingSlice : OceanDomainDisplayMode.VastOcean);
        }

        public void CycleDisplayMode()
        {
            SetDisplayMode(displayMode switch
            {
                OceanDomainDisplayMode.VastOcean => OceanDomainDisplayMode.VastWithBoundary,
                OceanDomainDisplayMode.VastWithBoundary => OceanDomainDisplayMode.TrainingSlice,
                _ => OceanDomainDisplayMode.VastOcean,
            });
        }

        public void ApplyMode()
        {
            Rect bounds = BoundsXZ;
            float minX = bounds.xMin;
            float minZ = bounds.yMin;
            float maxX = bounds.xMax;
            float maxZ = bounds.yMax;
            bool sliceActive = displayMode == OceanDomainDisplayMode.TrainingSlice;
            bool boundaryVisible = showBoundaryOutline && displayMode != OceanDomainDisplayMode.VastOcean;
            bool wallsVisible = showCrossSectionWalls && sliceActive;

            Shader.SetGlobalFloat(DomainSliceEnabledId, sliceActive ? 1f : 0f);
            Shader.SetGlobalVector(DomainSliceBoundsId, new Vector4(minX, minZ, maxX, maxZ));
            float seaLevel = waterRenderer != null ? waterRenderer.SeaLevel : 0f;

            if (trainingWaterBody != null)
            {
                trainingWaterBody.transform.position = new Vector3(domainCenterXZ.x, seaLevel, domainCenterXZ.y);
                trainingWaterBody.transform.localScale = new Vector3(domainSizeXZ.x, 1f, domainSizeXZ.y);
                trainingWaterBody.gameObject.SetActive(sliceActive);
            }

            if (waterRenderer != null)
            {
                waterRenderer.Surface.WaterBodyCulling = sliceActive;
                waterRenderer.ClipLod.DefaultClippingState = sliceActive
                    ? DefaultClippingState.EverythingClipped
                    : DefaultClippingState.NothingClipped;
                waterRenderer.ClipLod.Enabled = sliceActive;
            }

            foreach (TerrainMaterialBinding binding in terrainBindings)
            {
                Material[] materials = sliceActive ? binding.slicedMaterials : binding.originalMaterials;
                if (MaterialsDiffer(binding.renderer.sharedMaterials, materials))
                    binding.renderer.sharedMaterials = materials;
            }

            if (boundaryLine != null)
            {
                float y = seaLevel + boundaryHeightOffset;
                boundaryLine.useWorldSpace = true;
                boundaryLine.loop = true;
                boundaryLine.positionCount = 4;
                boundaryLine.SetPosition(0, new Vector3(minX, y, minZ));
                boundaryLine.SetPosition(1, new Vector3(maxX, y, minZ));
                boundaryLine.SetPosition(2, new Vector3(maxX, y, maxZ));
                boundaryLine.SetPosition(3, new Vector3(minX, y, maxZ));
                boundaryLine.enabled = boundaryVisible;
            }

            if (crossSectionWallsRoot != null)
            {
                crossSectionWallsRoot.position = new Vector3(domainCenterXZ.x, seaLevel, domainCenterXZ.y);
                crossSectionWallsRoot.localScale = new Vector3(domainSizeXZ.x, Mathf.Max(1f, seaLevel - wallBottomY), domainSizeXZ.y);
                crossSectionWallsRoot.gameObject.SetActive(wallsVisible);
            }

            if (syncObstacleArenaHalfSize && dynamicObstacleDirector != null)
            {
                dynamicObstacleDirector.arenaHalfSizeXZ = new Vector2(
                    Mathf.Max(5f, domainSizeXZ.x * 0.5f - obstacleMarginMeters),
                    Mathf.Max(5f, domainSizeXZ.y * 0.5f - obstacleMarginMeters));
            }
        }

        private static bool MaterialsDiffer(Material[] current, Material[] desired)
        {
            if (current.Length != desired.Length)
                return true;

            for (int i = 0; i < current.Length; i++)
            {
                if (current[i] != desired[i])
                    return true;
            }

            return false;
        }

        private void OnEnable() => ApplyMode();

        private void OnDisable()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall -= ApplyValidatedMode;
#endif
            Shader.SetGlobalFloat(DomainSliceEnabledId, 0f);
        }

        private void OnValidate()
        {
            domainSizeXZ.x = Mathf.Max(10f, domainSizeXZ.x);
            domainSizeXZ.y = Mathf.Max(10f, domainSizeXZ.y);
            wallBottomY = Mathf.Min(-1f, wallBottomY);
            obstacleMarginMeters = Mathf.Max(0f, obstacleMarginMeters);
#if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall -= ApplyValidatedMode;
            UnityEditor.EditorApplication.delayCall += ApplyValidatedMode;
#endif
        }

#if UNITY_EDITOR
        private void ApplyValidatedMode()
        {
            if (this != null && isActiveAndEnabled)
                ApplyMode();
        }
#endif

        private void Update()
        {
#if ENABLE_INPUT_SYSTEM
            if (Application.isPlaying && enableRuntimeHotkey)
            {
                Keyboard keyboard = Keyboard.current;
                if (keyboard != null && keyboard[cycleModeHotkey].wasPressedThisFrame)
                    CycleDisplayMode();
            }
#endif
        }
    }
}
