using System.Collections.Generic;
using UnityEngine;
using Unity.Profiling;

namespace USV.Simulation
{
    public enum HullGeometryMode { BoxColliders = 0, ClosedMesh = 1 }

    /// <summary>
    /// 将碰撞盒并集或封闭船壳采样为小体积，用同一物理时刻的局部水面估算浸水和浮力。
    /// 保留原静水体积采样及竖直浮力；波浪下每个小格仍采用水平切片近似，适用于小幅缓波。
    /// 本组件不计算波浪动压力或精确船壳积分；水阻和可选附加惯性由 VesselDynamics 处理。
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
        [Min(0f), Tooltip("未启用 VesselDynamics 时的兼容线性水阻。添加运动组件时继承此值；启用后使用运动组件的水阻参数。")]
        public float waterResistance = 6f;
        public bool showSamples = true;

        // 当前采样近似得到的浸水体积，不是对真实浸水船壳做精确积分的结果。
        public float SubmergedVolume { get; private set; }
        // 仅统计向上的排水浮力，不包含水阻、推进、附加惯性或波浪动压力。
        public float BuoyancyNewtons { get; private set; }
        // 船根处局部水位到船壳包围盒最低点的距离，不是精确船底或整船动态水线。
        public float DraftEstimate { get; private set; }
        // 固定船壳的总体积采样估计，与当前水面高度无关；海浪变化不需要重建它。
        public float HullVolume => localCellVolume * samples.Count * VolumeScale;
        // 有效体积采样单元数量，用于评估浸水计算与逐点缓存查询的开销。
        public int SampleCount => samples.Count;
        public bool WaterDataReady { get; private set; }
        public string WaterDataError { get; private set; } = "";

        private readonly List<Vector3> samples = new List<Vector3>();
        private Rigidbody body;
        private Bounds localHullBounds;
        private Vector3 cellSize;
        private float localCellVolume;
        private bool prepared;
        private string lastReportedWaterError;

        /// <summary>本物理步的浸水采样，由浮力计算一次，供独立水阻方法共享。世界坐标，排水质量单位 kg。</summary>
        public readonly struct WetSample
        {
            public readonly Vector3 Position, WaterVelocity;
            public readonly float DisplacedMass;
            public WetSample(Vector3 position, Vector3 waterVelocity, float displacedMass)
            { Position = position; WaterVelocity = waterVelocity; DisplacedMass = displacedMass; }
        }
        private readonly List<WetSample> wetSamples = new List<WetSample>();
        public IReadOnlyList<WetSample> WetSamples => wetSamples;

        /// <summary>
        /// 将船舶局部小体积换算为世界体积，使用变换矩阵的体积缩放倍率。
        /// 属于几何换算，不依赖静水或波浪；船体刚性和缩放设定不变时可以继续使用。
        /// </summary>
        private float VolumeScale => Mathf.Abs(Vector3.Dot(
            transform.TransformVector(Vector3.right), Vector3.Cross(
                transform.TransformVector(Vector3.up), transform.TransformVector(Vector3.forward))));

        /// <summary>
        /// 编辑参数时限制采样分辨率和阻尼范围，并使旧采样缓存失效，不计算物理受力。
        /// 【波浪接入】若采样数量改变，还要配套更新海面批量查询的点集及缓存。
        /// </summary>
        private void OnValidate()
        {
            resolution = new Vector3Int(Mathf.Clamp(resolution.x, 2, 32),
                Mathf.Clamp(resolution.y, 2, 32), Mathf.Clamp(resolution.z, 2, 32));
            waterResistance = Mathf.Max(0f, waterResistance);
            prepared = false;
        }

        /// <summary>
        /// 组件启用后要求重新准备船壳采样。
        /// 【波浪接入】若数据提供器需要注册查询，应在启停生命周期中配套注册和清理。
        /// </summary>
        private void OnEnable()
        {
            prepared = false;
            lastReportedWaterError = null;
            ClearWaterState();
        }

        private void OnDisable() => ClearWaterState();

        private void ClearWaterState()
        {
            wetSamples.Clear();
            SubmergedVolume = BuoyancyNewtons = DraftEstimate = 0f;
            WaterDataReady = false;
            WaterDataError = "";
        }

        private VesselLoad RejectWaterData(string message)
        {
            ClearWaterState();
            WaterDataError = message;
            if (lastReportedWaterError != message)
            {
                Debug.LogError(message + " 本步未施加船体载荷，请停止运行并检查配置。 / No vessel loads applied for this step; check the water setup.", this);
                lastReportedWaterError = message;
            }
            return default;
        }

        /// <summary>
        /// 按当前模式重建固定船体的内部采样：碰撞盒模式对重叠体积去重，网格模式读取封闭船壳。
        /// 船壳几何、相对子物体变换或分辨率改变后需要重建；只排水的船体参与计算。
        /// 采样结果在船体局部坐标中缓存；波浪变化只更新浸水状态，不重建船壳采样。
        /// </summary>
        /// <param name="reportErrors">是否输出几何和引用配置错误。</param>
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

        /// <summary>
        /// 将可读取的封闭船壳变换到船舶局部坐标，再沿 Z 方向与三角面求交，保留内部采样单元。
        /// 这是船壳内部/外部判定，不是向海面发射射线，也不是浸水网格表面积分。
        /// 固定船壳采样供 CalculateBuoyancy 结合当前局部波面计算浸水比例。
        /// 小格子仅按中心点是否在船壳内保留，因此船壳边界仍有采样误差。
        /// </summary>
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

        /// <summary>
        /// 报告船壳采样或配置错误，并返回重建失败。
        /// 水面数据错误由 WaterDataReady、WaterDataError 和 RejectWaterData 单独处理。
        /// </summary>
        private bool Fail(string message, bool reportErrors)
        {
            if (reportErrors) Debug.LogError(message, this);
            return false;
        }

        /// <summary>
        /// 在固定物理时间步计算并施加受力。
        /// 有协调器时由它统一更新，否则使用兼容入口；各采样点共用同一物理时刻的数据。
        /// </summary>
        private void FixedUpdate()
        {
            // 已接入协调器时由它统一更新，避免浮力和阻力被施加两次。
            var dynamics = GetComponent<VesselDynamics>();
            if (dynamics == null || !dynamics.isActiveAndEnabled) ApplyForces();
        }

        /// <summary>
        /// 按小体积浸水比例求浮力和线性阻尼，合成力/力矩交给刚体积分。
        /// 本方法公开用于独立物理场景验证；不直接修改位姿，也不冻结六自由度。
        /// 协调器启用时转交给它，包含其中可选的附加惯性；无协调器时只计算浮力和兼容水阻。
        /// 浸水比例和作用位置采用近似，不包含波浪动压力或直接风载荷。
        /// </summary>
        public void ApplyForces()
        {
            var dynamics = GetComponent<VesselDynamics>();
            if (dynamics != null && dynamics.isActiveAndEnabled)
            {
                dynamics.ApplyForces(Time.fixedDeltaTime, Time.fixedTime);
                return;
            }
            // 兼容尚未添加运动组件的场景及已有静水测试，水阻仍调用独立方法。
            if (body == null) body = GetComponent<Rigidbody>();
            if (body == null || body.isKinematic) return;
            var state = new VesselState(body);
            var load = CalculateBuoyancy(state, Time.fixedTime);
            if (!WaterDataReady) return;
            load.Add(VesselDynamics.CalculateResistance(state, wetSamples,
                Vector3.one * Mathf.Max(0f, waterResistance), Vector3.zero));
            body.AddForce(load.Force, ForceMode.Force);
            body.AddTorque(load.Torque, ForceMode.Force);
        }

        /// <summary>
        /// 浮力模块：只计算载荷和浸水样本，不直接施力；保留现有体积采样与近似浮力作用点。
        /// 水位与水速读取同一物理时刻准备的快照；局部斜波面仍按水平切片近似，未实现动态压力。
        /// </summary>
        private static readonly ProfilerMarker LoadMarker = new("USV.Hull.Buoyancy");
        public VesselLoad CalculateBuoyancy(VesselState state, float simulationTime)
        {
            using (LoadMarker.Auto()) return CalculateBuoyancyCore(state, simulationTime);
        }

        private VesselLoad CalculateBuoyancyCore(VesselState state, float simulationTime)
        {
            var load = new VesselLoad();
            ClearWaterState();
            if (!isActiveAndEnabled) return load;
            if (waterSurface == null) return RejectWaterData("未指定水面 / Assign Water Surface.");
            if (!prepared && !RebuildSamples()) { enabled = false; return load; }
            if (body.isKinematic) return load;
            // 所有入口共用此处准备：运动协调器、兼容 ApplyForces 和直接调用均不会漏掉波浪更新。
            // FFT 提供器复用同一时间快照，逐点查询和多次调用不会重复读取 GPU。
            if (!waterSurface.PrepareSurfaceData(simulationTime))
                return RejectWaterData("海面数据未就绪 / Water data unavailable: " + waterSurface.SurfaceDataError);

            // 重力按世界 -Y 分量取值，水密度均匀；静水和波浪下的排水浮力均沿世界 +Y。
            // 本模块只计算排水浮力；扩展载荷不得重复计入已有浮力和相对水速阻力。
            float gravity = Mathf.Max(0f, -Physics.gravity.y);
            float density = Mathf.Max(1f, waterSurface.density);
            float cellVolume = localCellVolume * VolumeScale;
            float height = Mathf.Abs(transform.TransformVector(new Vector3(cellSize.x, 0f, 0f)).y)
                + Mathf.Abs(transform.TransformVector(new Vector3(0f, cellSize.y, 0f)).y)
                + Mathf.Abs(transform.TransformVector(new Vector3(0f, 0f, cellSize.z)).y);
            height = Mathf.Max(height, 0.00001f);

            bool reuseColumn = waterSurface.SupportsColumnSampleReuse;
            var localToWorld = transform.localToWorldMatrix;
            foreach (Vector3 localPoint in samples)
            {
                Vector3 worldPoint = localToWorld.MultiplyPoint3x4(localPoint);
                if (!waterSurface.TrySample(worldPoint, simulationTime, out var surfaceSample))
                    return RejectWaterData("船壳水面查询失败或时间不匹配 / Hull surface query failed or time mismatched.");
                float depth = surfaceSample.Height - worldPoint.y;
                // 【波浪接入 2/4：浸水几何】当前把每个小格内的水面看作水平面，用竖直厚度估计浸水比例。
                // 对正立且轴对齐的小格，此水平切片比例准确；倾斜时为平滑近似。
                // 局部波面有斜率/曲率时，需评估格子尺度，并考虑多点高度或局部平面裁剪。
                float fraction = Mathf.Clamp01(0.5f + depth / height);
                if (fraction <= 0f) continue;
                float volume = fraction * cellVolume;
                // 当前沿世界 Y 估计浸水部分中心；升级浸水几何时须同步更新这里，保证浮力矩与体积一致。
                Vector3 forcePoint = worldPoint + Vector3.up * ((fraction - 1f) * height * 0.5f);
                float displacedMass = density * volume;
                Vector3 lift = Vector3.up * (displacedMass * gravity);
                // 作用点水速与高度属于同一时刻。当前 FFT 返回近水面近似，不随吃水深度衰减。
                // forcePoint differs only in Y. Reuse only when the provider explicitly guarantees it.
                var forceSample = surfaceSample;
                if (!reuseColumn && !waterSurface.TrySample(forcePoint, simulationTime, out forceSample))
                    return RejectWaterData("船体水速查询失败或时间不匹配 / Hull water-velocity query failed or time mismatched.");
                Vector3 waterVelocity = forceSample.Velocity;
                wetSamples.Add(new WetSample(forcePoint, waterVelocity, displacedMass));
                load.AddAtPosition(lift, forcePoint, state.CenterOfMass);
                SubmergedVolume += volume;
                BuoyancyNewtons += lift.y;
            }

            // 浮力和水阻分开汇总，最终仅由协调器施力；未接入协调器时使用上方兼容入口。
            // 比较船根位置的局部水位和船壳包围盒最低点，仅供调试，不参与受力。
            // 倾斜时包围盒角点可能不在真实船壳上；波面起伏后，单一水位也不能代表整船水线。
            // 不将这个数值解释成船首、船尾或整船的真实吃水。
            float lowest = float.PositiveInfinity;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 sign = new Vector3((corner & 1) == 0 ? -1 : 1,
                    (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
                lowest = Mathf.Min(lowest, transform.TransformPoint(localHullBounds.center +
                    Vector3.Scale(localHullBounds.extents, sign)).y);
            }
            if (!waterSurface.TrySample(state.Position, simulationTime, out var draftSample))
                return RejectWaterData("局部吃水查询失败 / Local draft query failed.");
            DraftEstimate = Mathf.Max(0f, draftSample.Height - lowest);
            WaterDataReady = true;
            lastReportedWaterError = null;
            return load;
        }

        /// <summary>
        /// 选中船时绘制部分采样点：点位置在水上为黄色、水下为青色，红点是重心而不是浮心。
        /// 颜色只表示采样中心的位置，不表示整个小格已完全出水或浸没；绘制不参与受力。
        /// 只读取水面 QueryTime 对应的已有快照，不准备数据或发起 GPU 读回。
        /// FFT 未初始化或数据不可用时绘制灰点，编辑器绘制不覆盖物理数据。
        /// </summary>
        private void OnDrawGizmosSelected()
        {
            if (!showSamples || (!prepared && !RebuildSamples(false))) return;
            int stride = Mathf.Max(1, samples.Count / 160);
            float radius = Mathf.Min(cellSize.x, Mathf.Min(cellSize.y, cellSize.z)) * 0.18f;
            for (int i = 0; i < samples.Count; i += stride)
            {
                Vector3 point = transform.TransformPoint(samples[i]);
                Gizmos.color = Color.gray;
                if (waterSurface != null && waterSurface.TrySample(point, waterSurface.QueryTime, out var sample))
                    Gizmos.color = point.y < sample.Height ? Color.cyan : Color.yellow;
                Gizmos.DrawSphere(point, radius);
            }
            Gizmos.color = Color.red;
            Gizmos.DrawSphere(body.worldCenterOfMass, 0.025f);
        }
    }
}
