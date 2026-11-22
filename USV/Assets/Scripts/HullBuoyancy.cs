using System.Collections.Generic;
using UnityEngine;

namespace USV.Simulation
{
    /// <summary>
    /// Initial hydrostatic approximation: sample the UNION of selected hull boxes into cells,
    /// estimate submerged volume, and sum Archimedes forces and dissipative water resistance.
    /// This is not mesh-accurate hydrodynamics or the complete six-DOF model from the thesis.
    /// Overlaps between source boxes are counted once. Superstructure boxes must be excluded.
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody))]
    public class HullBuoyancy : MonoBehaviour
    {
        public StillWaterSurface waterSurface;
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
