using System.Collections.Generic;
using UnityEngine;

namespace USV.Simulation
{
    /// <summary>
    /// 保留旧工程的封闭船壳体积采样和竖直浮力公式；只计算，不自行施力。
    /// 每格用水平切片近似浸水体积和作用点，不是动态压力或精确船壳积分。
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody))]
    [AddComponentMenu("USV/船壳浮力 (Hull Buoyancy)")]
    public sealed class HullBuoyancy : MonoBehaviour
    {
        [InspectorName("封闭浮力网格 (Mesh Filter)")]
        [Tooltip("指定旧工程 BuoyancyHull 对应的封闭网格；不要用整艘外观模型或碰撞盒代替。")]
        public MeshFilter hullMesh;
        [InspectorName("采样分辨率 (X / Y / Z)")]
        [Tooltip("船体局部轴的网格划分数量。先用 10×8×24；提高后需检查原生查询预算。")]
        public Vector3Int resolution = new(10, 8, 24);
        [InspectorName("显示采样点 (Gizmos)")]
        [Tooltip("绿色：未浸水；黄色：部分浸水；青色：完全浸水；灰色：本物理步无有效计算结果。红点为重心。")]
        public bool showSamples = true;

        [Header("运行记录（由脚本更新）")]
        [SerializeField, InspectorName("有效采样数量")]
        private int sampleCount;
        [SerializeField, InspectorName("船壳采样总体积 (m³)")]
        private float hullVolume;
        [SerializeField, InspectorName("浸水体积 (m³)")]
        private float submergedVolume;

        public int SampleCount => samples.Count;
        public float HullVolume => localCellVolume * samples.Count * VolumeScale;
        public float SubmergedVolume => submergedVolume;
        public Bounds LocalHullBounds => localHullBounds;

        public readonly struct WetSample
        {
            public readonly Vector3 Position, WaterVelocity;
            public readonly float DisplacedMass;
            public WetSample(Vector3 position, Vector3 velocity, float mass)
            { Position = position; WaterVelocity = velocity; DisplacedMass = mass; }
        }
        public IReadOnlyList<WetSample> WetSamples => wetSamples;

        private readonly List<Vector3> samples = new();
        private readonly List<WetSample> wetSamples = new();
        private Bounds localHullBounds;
        private Vector3 cellSize;
        private float localCellVolume;
        private float worldCellHeight;
        private bool prepared;
        private Vector3[] worldPoints;
        private float[] submergedFractions;
        private bool hasSubmersionData;
        private float submersionFixedTime;
        private float VolumeScale => Mathf.Abs(Vector3.Dot(transform.TransformVector(Vector3.right),
            Vector3.Cross(transform.TransformVector(Vector3.up), transform.TransformVector(Vector3.forward))));

        private void OnValidate()
        {
            resolution = new Vector3Int(Mathf.Clamp(resolution.x, 2, 32),
                Mathf.Clamp(resolution.y, 2, 32), Mathf.Clamp(resolution.z, 2, 32));
            prepared = false;
            hasSubmersionData = false;
        }
        private void OnDisable() => ClearWaterState();

        public void ClearWaterState()
        { wetSamples.Clear(); submergedVolume = 0f; hasSubmersionData = false; }

        public bool RebuildSamples(bool reportErrors = true)
        {
            prepared = false;
            samples.Clear();
            sampleCount = 0;
            hullVolume = 0f;
            ClearWaterState();
            if (hullMesh == null || hullMesh.sharedMesh == null || !hullMesh.sharedMesh.isReadable)
                return Fail("请指定封闭浮力网格，并在模型导入设置中开启读/写 (Read/Write)。", reportErrors);
            if (!hullMesh.transform.IsChildOf(transform))
                return Fail("浮力网格必须位于本船 USV 根节点下面。", reportErrors);

            Vector3[] vertices = hullMesh.sharedMesh.vertices;
            int[] triangles = hullMesh.sharedMesh.triangles;
            if (vertices.Length == 0 || triangles.Length == 0)
                return Fail("封闭浮力网格没有有效三角面。", reportErrors);
            Matrix4x4 meshToBoat = transform.worldToLocalMatrix * hullMesh.transform.localToWorldMatrix;
            localHullBounds = new Bounds(meshToBoat.MultiplyPoint3x4(vertices[0]), Vector3.zero);
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i] = meshToBoat.MultiplyPoint3x4(vertices[i]);
                localHullBounds.Encapsulate(vertices[i]);
            }

            int nx = Mathf.Clamp(resolution.x, 2, 32);
            int ny = Mathf.Clamp(resolution.y, 2, 32);
            int nz = Mathf.Clamp(resolution.z, 2, 32);
            cellSize = new Vector3(localHullBounds.size.x / nx,
                localHullBounds.size.y / ny, localHullBounds.size.z / nz);
            localCellVolume = cellSize.x * cellSize.y * cellSize.z;
            if (localCellVolume <= 0f) return Fail("封闭浮力网格体积为零。", reportErrors);

            // 沿局部 Z 扫描三角面，奇偶交点判定内部；保留旧算法，无场景射线或附加 MeshCollider。
            var crossings = new List<float>();
            float epsilon = localHullBounds.size.magnitude * 0.000001f;
            for (int x = 0; x < nx; x++)
            for (int y = 0; y < ny; y++)
            {
                float px = localHullBounds.min.x + cellSize.x * (x + 0.5f);
                float py = localHullBounds.min.y + cellSize.y * (y + 0.5f);
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    crossings.Clear();
                    float rx = px + epsilon * (attempt == 0 ? 0.37f : -0.73f);
                    float ry = py + epsilon * (attempt == 0 ? 0.61f : -0.29f);
                    for (int i = 0; i < triangles.Length; i += 3)
                    {
                        Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                        float denominator = (b.y - c.y) * (a.x - c.x) + (c.x - b.x) * (a.y - c.y);
                        if (Mathf.Abs(denominator) < 1e-10f) continue;
                        float u = ((b.y - c.y) * (rx - c.x) + (c.x - b.x) * (ry - c.y)) / denominator;
                        float v = ((c.y - a.y) * (rx - c.x) + (a.x - c.x) * (ry - c.y)) / denominator;
                        if (u >= 0f && v >= 0f && u + v <= 1f)
                            crossings.Add(u * a.z + v * b.z + (1f - u - v) * c.z);
                    }
                    crossings.Sort();
                    for (int i = crossings.Count - 1; i > 0; i--)
                        if (crossings[i] - crossings[i - 1] < epsilon) crossings.RemoveAt(i);
                    if (crossings.Count % 2 == 0) break;
                }
                if (crossings.Count % 2 != 0)
                { samples.Clear(); return Fail("船壳截线未闭合，请检查封口或是否选错浮力网格。", reportErrors); }
                int crossing = 0;
                for (int z = 0; z < nz; z++)
                {
                    float pz = localHullBounds.min.z + cellSize.z * (z + 0.5f);
                    while (crossing < crossings.Count && crossings[crossing] < pz) crossing++;
                    if (crossing % 2 == 1) samples.Add(new Vector3(px, py, pz));
                }
            }
            prepared = samples.Count > 0;
            sampleCount = samples.Count;
            hullVolume = HullVolume;
            worldPoints = new Vector3[samples.Count];
            submergedFractions = new float[samples.Count];
            return prepared || Fail("船壳内未生成有效采样点。", reportErrors);
        }

        private bool Fail(string message, bool reportErrors)
        { if (reportErrors) Debug.LogError(message, this); return false; }

        public Vector3[] GetQueryPositions(VesselState state)
        {
            if (!prepared && !RebuildSamples()) return null;
            // 与速度、重心使用同一物理状态；Transform 的插值显示姿态不用于受力。
            // 本船根节点保持单位缩放、无剪切；模型的 1.8 倍缩放已烘入局部采样。
            Matrix4x4 matrix = Matrix4x4.TRS(state.Position, state.Rotation, transform.lossyScale);
            for (int i = 0; i < samples.Count; i++) worldPoints[i] = matrix.MultiplyPoint3x4(samples[i]);
            worldCellHeight = Mathf.Abs(matrix.MultiplyVector(new Vector3(cellSize.x, 0f, 0f)).y)
                + Mathf.Abs(matrix.MultiplyVector(new Vector3(0f, cellSize.y, 0f)).y)
                + Mathf.Abs(matrix.MultiplyVector(new Vector3(0f, 0f, cellSize.z)).y);
            return worldPoints;
        }

        public VesselLoad CalculateBuoyancy(VesselState state, float[] heights, Vector3[] velocities, float density)
        {
            ClearWaterState();
            var load = new VesselLoad();
            if (!prepared || worldPoints == null || heights == null || velocities == null
                || heights.Length != samples.Count || velocities.Length != samples.Count) return load;
            float gravity = Mathf.Max(0f, -Physics.gravity.y);
            float cellVolume = localCellVolume * VolumeScale;
            float height = Mathf.Max(worldCellHeight, 0.00001f);
            for (int i = 0; i < samples.Count; i++)
            {
                Vector3 point = worldPoints[i];
                float fraction = Mathf.Clamp01(0.5f + (heights[i] - point.y) / height);
                // 仅缓存调试颜色依据，复用实际浮力计算，不额外查询海面。
                submergedFractions[i] = fraction;
                if (fraction <= 0f) continue;
                float volume = fraction * cellVolume;
                Vector3 forcePoint = point + Vector3.up * ((fraction - 1f) * height * 0.5f);
                float mass = Mathf.Max(1f, density) * volume;
                // 作用点仅改变世界 Y；原生表面查询只依赖世界 XZ，可复用此格的水速。
                wetSamples.Add(new WetSample(forcePoint, velocities[i], mass));
                load.AddAtPosition(Vector3.up * (mass * gravity), forcePoint, state.CenterOfMass);
                submergedVolume += volume;
            }
            submersionFixedTime = Time.fixedTime;
            hasSubmersionData = true;
            return load;
        }

        private void OnDrawGizmosSelected()
        {
            if (!showSamples || (!prepared && !RebuildSamples(false))) return;
            int stride = Mathf.Max(1, samples.Count / 160);
            float radius = Mathf.Min(cellSize.x, Mathf.Min(cellSize.y, cellSize.z)) * 0.18f;
            bool showSubmersion = Application.isPlaying && isActiveAndEnabled && hasSubmersionData
                && submersionFixedTime == Time.fixedTime
                && submergedFractions != null && submergedFractions.Length == samples.Count;
            for (int i = 0; i < samples.Count; i += stride)
            {
                float fraction = showSubmersion ? submergedFractions[i] : 0f;
                Gizmos.color = !showSubmersion ? Color.gray
                    : fraction <= 0f ? Color.green : fraction >= 1f ? Color.cyan : Color.yellow;
                Gizmos.DrawSphere(transform.TransformPoint(samples[i]), radius);
            }
            var body = GetComponent<Rigidbody>();
            if (body == null) return;
            Gizmos.color = Color.red;
            Gizmos.DrawSphere(body.worldCenterOfMass, 0.025f);
        }
    }
}
