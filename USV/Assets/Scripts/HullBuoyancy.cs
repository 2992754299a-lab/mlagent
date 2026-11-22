using System.Collections.Generic;
using UnityEngine;

namespace USV.Simulation
{
    public enum HullGeometryMode { BoxColliders = 0, ClosedMesh = 1 }

    /// <summary>
    /// Initial hydrostatic approximation: sample hull-box unions or a closed hull mesh into cells,
    /// estimate submerged volume, and sum Archimedes forces and dissipative water resistance.
    /// This is not mesh-accurate hydrodynamics or the complete six-DOF model from the thesis.
    /// Overlaps between source boxes are counted once. Superstructure boxes must be excluded.
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody))]
    public class HullBuoyancy : MonoBehaviour
    {
        public StillWaterSurface waterSurface;
        public HullGeometryMode geometryMode = HullGeometryMode.BoxColliders;
        public MeshFilter hullMesh;
        [Tooltip("只选择排水船体的盒碰撞体，不包括船舱、测量框。Hull displacement boxes only.")]
        public BoxCollider[] hullColliders = new BoxCollider[0];
        [Tooltip("船体局部 X/Y/Z 方向的体积采样分辨率。Volume sampling resolution.")]
        public Vector3Int resolution = new Vector3Int(10, 8, 24);
        [Min(0f), Tooltip("近似线性水阻尼系数，单位 1/s。测试参数，不是实测水动力系数。")]
        public float waterResistance = 6f;
        public bool showSamples = true;

        public float SubmergedVolume { get; private set; }
        public float BuoyancyNewtons { get; private set; }
        public float DraftEstimate { get; private set; }
        public float HullVolume => localCellVolume * samples.Count * VolumeScale;
        public int SampleCount => samples.Count;

        private readonly List<Vector3> samples = new List<Vector3>();
        private Rigidbody body;
        private Bounds localHullBounds;
        private Vector3 cellSize;
        private float localCellVolume;
        private bool prepared;

        private float VolumeScale => Mathf.Abs(Vector3.Dot(
            transform.TransformVector(Vector3.right), Vector3.Cross(
                transform.TransformVector(Vector3.up), transform.TransformVector(Vector3.forward))));

        private void OnValidate()
        {
            resolution = new Vector3Int(Mathf.Clamp(resolution.x, 2, 32),
                Mathf.Clamp(resolution.y, 2, 32), Mathf.Clamp(resolution.z, 2, 32));
            waterResistance = Mathf.Max(0f, waterResistance);
            prepared = false;
        }

        private void OnEnable() => prepared = false;

        // Rebuild after changing the hull boxes or their transforms.
        public bool RebuildSamples(bool reportErrors = true)
        {
            prepared = false;
            samples.Clear();
            body = GetComponent<Rigidbody>();
            if (geometryMode == HullGeometryMode.ClosedMesh)
                return RebuildMeshSamples(reportErrors);
            if (body == null || hullColliders == null || hullColliders.Length == 0)
                return Fail("请指定船体盒碰撞体 / Assign hull boxes.", reportErrors);

            bool hasBounds = false;
            foreach (BoxCollider box in hullColliders)
            {
                if (box == null || !box.enabled || box.isTrigger || !box.gameObject.activeInHierarchy)
                    return Fail("船体列表存在空引用、禁用对象或触发器 / Invalid hull box.", reportErrors);
                if (box.attachedRigidbody != body)
                    return Fail("所有船体碰撞体必须属于本船刚体 / Hull boxes must share this Rigidbody.", reportErrors);

                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 sign = new Vector3((corner & 1) == 0 ? -1 : 1,
                        (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
                    Vector3 point = transform.InverseTransformPoint(box.transform.TransformPoint(
                        box.center + Vector3.Scale(box.size * 0.5f, sign)));
                    if (!hasBounds) { localHullBounds = new Bounds(point, Vector3.zero); hasBounds = true; }
                    else localHullBounds.Encapsulate(point);
                }
            }

            int nx = Mathf.Clamp(resolution.x, 2, 32);
            int ny = Mathf.Clamp(resolution.y, 2, 32);
            int nz = Mathf.Clamp(resolution.z, 2, 32);
            cellSize = new Vector3(localHullBounds.size.x / nx,
                localHullBounds.size.y / ny, localHullBounds.size.z / nz);
            localCellVolume = cellSize.x * cellSize.y * cellSize.z;
            if (localCellVolume <= 0f)
                return Fail("船体体积为零 / Hull volume is zero.", reportErrors);

            for (int x = 0; x < nx; x++)
            for (int y = 0; y < ny; y++)
            for (int z = 0; z < nz; z++)
            {
                Vector3 localPoint = localHullBounds.min + Vector3.Scale(cellSize,
                    new Vector3(x + 0.5f, y + 0.5f, z + 0.5f));
                Vector3 worldPoint = transform.TransformPoint(localPoint);
                foreach (BoxCollider box in hullColliders)
                {
                    Vector3 offset = box.transform.InverseTransformPoint(worldPoint) - box.center;
                    Vector3 half = box.size * 0.5f;
                    if (Mathf.Abs(offset.x) <= half.x && Mathf.Abs(offset.y) <= half.y &&
                        Mathf.Abs(offset.z) <= half.z)
                    {
                        samples.Add(localPoint);
                        break; // Union, not the sum of overlapping box volumes.
                    }
                }
            }

            prepared = samples.Count > 0;
            return prepared || Fail("没有生成有效采样点 / No hull samples generated.", reportErrors);
        }

        private bool RebuildMeshSamples(bool reportErrors)
        {
            if (hullMesh == null || hullMesh.sharedMesh == null || !hullMesh.sharedMesh.isReadable)
                return Fail("请指定 BuoyancyHull 的 Mesh Filter，并开启 FBX 的 Read/Write。", reportErrors);

            // Bake the source's relative position, rotation and scale into boat-local coordinates once.
            Vector3[] vertices = hullMesh.sharedMesh.vertices;
            int[] triangles = hullMesh.sharedMesh.triangles;
            if (vertices.Length == 0 || triangles.Length == 0)
                return Fail("排水船壳没有有效网格 / Empty displacement mesh.", reportErrors);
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
            if (localCellVolume <= 0f) return Fail("排水船壳体积为零 / Zero-size displacement mesh.", reportErrors);

            // One Z-directed scanline per X/Y column, rather than one ray per voxel.
            // Intersect the source triangles directly: no extra MeshCollider or scene raycasts.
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
                    // Tiny deterministic offsets avoid rays lying exactly along mesh edges.
                    float rx = px + epsilon * (attempt == 0 ? 0.37f : -0.73f);
                    float ry = py + epsilon * (attempt == 0 ? 0.61f : -0.29f);
                    for (int i = 0; i < triangles.Length; i += 3)
                    {
                        Vector3 a = vertices[triangles[i]];
                        Vector3 b = vertices[triangles[i + 1]];
                        Vector3 c = vertices[triangles[i + 2]];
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
                {
                    samples.Clear();
                    return Fail("船壳截线未闭合，请检查 BuoyancyHull 的封口或重叠面。", reportErrors);
                }
                int crossing = 0;
                for (int z = 0; z < nz; z++)
                {
                    float pz = localHullBounds.min.z + cellSize.z * (z + 0.5f);
                    while (crossing < crossings.Count && crossings[crossing] < pz) crossing++;
                    if (crossing % 2 == 1) samples.Add(new Vector3(px, py, pz));
                }
            }
            prepared = samples.Count > 0;
            return prepared || Fail("船壳内未生成采样点 / No samples inside displacement mesh.", reportErrors);
        }

        private bool Fail(string message, bool reportErrors)
        {
            if (reportErrors) Debug.LogError(message, this);
            return false;
        }

        private void FixedUpdate() => ApplyForces();

        // Public so a separate physics-scene validation can advance this model explicitly.
        public void ApplyForces()
        {
            SubmergedVolume = 0f;
            BuoyancyNewtons = 0f;
            DraftEstimate = 0f;
            if (waterSurface == null) return;
            if (!prepared && !RebuildSamples()) { enabled = false; return; }
            if (body.isKinematic) return;

            // First-stage assumption: gravity points down world Y, and the water is horizontal.
            float gravity = Mathf.Max(0f, -Physics.gravity.y);
            float density = Mathf.Max(1f, waterSurface.density);
            float cellVolume = localCellVolume * VolumeScale;
            float height = Mathf.Abs(transform.TransformVector(new Vector3(cellSize.x, 0f, 0f)).y)
                + Mathf.Abs(transform.TransformVector(new Vector3(0f, cellSize.y, 0f)).y)
                + Mathf.Abs(transform.TransformVector(new Vector3(0f, 0f, cellSize.z)).y);
            height = Mathf.Max(height, 0.00001f);
            Vector3 totalForce = Vector3.zero;
            Vector3 totalTorque = Vector3.zero;
            Vector3 centerOfMass = body.worldCenterOfMass;

            foreach (Vector3 localPoint in samples)
            {
                Vector3 worldPoint = transform.TransformPoint(localPoint);
                float depth = waterSurface.GetHeight(worldPoint) - worldPoint.y;
                // Vertical slice approximation of each cell; exact for upright axis-aligned cells.
                // At heel, this is a smoothed voxel approximation, not exact clipped-polyhedron volume.
                float fraction = Mathf.Clamp01(0.5f + depth / height);
                if (fraction <= 0f) continue;
                float volume = fraction * cellVolume;
                Vector3 forcePoint = worldPoint + Vector3.up * ((fraction - 1f) * height * 0.5f);
                float displacedMass = density * volume;
                Vector3 lift = Vector3.up * (displacedMass * gravity);
                Vector3 relativeVelocity = body.GetPointVelocity(forcePoint) - waterSurface.GetVelocity(forcePoint);
                Vector3 force = lift - relativeVelocity * (Mathf.Max(0f, waterResistance) * displacedMass);
                totalForce += force;
                totalTorque += Vector3.Cross(forcePoint - centerOfMass, force);
                SubmergedVolume += volume;
                BuoyancyNewtons += lift.y;
            }

            // Summing forces and moments is equivalent to applying each force at its own location.
            // No position/rotation assignment and no frozen axes: the Rigidbody integrates all six DOF.
            body.AddForce(totalForce, ForceMode.Force);
            body.AddTorque(totalTorque, ForceMode.Force);
            float lowest = float.PositiveInfinity;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 sign = new Vector3((corner & 1) == 0 ? -1 : 1,
                    (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
                lowest = Mathf.Min(lowest, transform.TransformPoint(localHullBounds.center +
                    Vector3.Scale(localHullBounds.extents, sign)).y);
            }
            DraftEstimate = Mathf.Max(0f, waterSurface.GetHeight(body.position) - lowest);
        }

        private void OnDrawGizmosSelected()
        {
            if (!showSamples || (!prepared && !RebuildSamples(false))) return;
            int stride = Mathf.Max(1, samples.Count / 160);
            float radius = Mathf.Min(cellSize.x, Mathf.Min(cellSize.y, cellSize.z)) * 0.18f;
            for (int i = 0; i < samples.Count; i += stride)
            {
                Vector3 point = transform.TransformPoint(samples[i]);
                Gizmos.color = waterSurface != null && point.y < waterSurface.GetHeight(point)
                    ? Color.cyan : Color.yellow;
                Gizmos.DrawSphere(point, radius);
            }
            Gizmos.color = Color.red;
            Gizmos.DrawSphere(body.worldCenterOfMass, 0.025f);
        }
    }
}
