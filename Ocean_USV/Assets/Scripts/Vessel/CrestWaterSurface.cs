using UnityEngine;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>
    /// 每船一批原生水面查询。只读背景波，不调度 Crest、不生成尾波。
    /// GPU 结果为原生异步近似；公开接口没有源时间戳，不能解释为当前物理时刻的快照。
    /// </summary>
    [DisallowMultipleComponent, AddComponentMenu("USV/水面查询 (Crest Water Surface)")]
    public sealed class CrestWaterSurface : MonoBehaviour
    {
        [InspectorName("海面渲染器 (Water Renderer)")]
        public WaterRenderer water;
        [Min(1f), InspectorName("水密度 (kg/m³)")]
        public float density = 1025f;
        [Min(0f), InspectorName("最小空间长度 (m)")]
        [Tooltip("传给原生查询的波长过滤尺度；0 表示不过滤小波。不是采样间距。")]
        public float minimumSpatialLength;

        [Header("运行记录（由脚本更新）")]
        [SerializeField, InspectorName("查询有效")]
        private bool dataReady;
        [SerializeField, InspectorName("查询状态")]
        private string status = "尚未查询";
        [SerializeField, InspectorName("最后成功读取帧（非源数据帧）")]
        private int lastReadFrame = -1;
        [SerializeField, InspectorName("查询未就绪步数（累计）")]
        [Tooltip("启动时少量等待正常；若运行中持续增加，先排查查询，不能只调大水阻。")]
        private int invalidReadCount;

        public bool DataReady => dataReady;
        public string Status => status;
        public float[] Heights { get; private set; }
        // 原生位移差分得到的近表面波浪运动速度近似（零均值轨道运动），不是波峰传播速度或平均海流。
        // 边界约定：L1/L2 平均输运海流（含可选风生表层流）由 ICurrentField 统一提供，
        // 并在 VesselDynamics 中按每个浸水采样点位置与此处波面速度线性叠加，不重复计入波浪漂移。
        public Vector3[] SurfaceVelocities { get; private set; }

        private int ownerId;

        private void OnEnable()
        {
            ownerId = GetEntityId().GetHashCode();
            dataReady = false;
            lastReadFrame = -1;
            invalidReadCount = 0;
            status = "等待原生异步查询";
        }

        private void OnDisable() => dataReady = false;

        public bool TryReadBatch(Vector3[] positions)
        {
            dataReady = false;
            if (!isActiveAndEnabled || water == null || !water.isActiveAndEnabled)
                return Unavailable("未绑定或未启用海面渲染器");
            if (water.AnimatedWavesLod.CollisionSource != CollisionSource.GPU)
                return Unavailable("本阶段需要原生 GPU 查询；不自动回退静水");
            if (!SystemInfo.supportsAsyncGPUReadback)
                return Unavailable("当前设备不支持异步 GPU 读回");
            if (positions == null || positions.Length == 0)
                return Unavailable("没有船壳采样点");
            if (positions.Length + 64 > water.AnimatedWavesLod.MaximumQueryCount)
                return Unavailable("采样点超过查询预算，请降低船壳采样分辨率");
            var provider = water.CollisionProvider;
            if (provider == null) return Unavailable("等待 Crest 查询提供器初始化");

            if (Heights == null || Heights.Length != positions.Length)
            {
                Heights = new float[positions.Length];
                SurfaceVelocities = new Vector3[positions.Length];
            }

            // 固定点数、固定顺序。原生提供器处理世界 XZ 与水平位移反查。
            // 不请求密集法线，避免每个浮力点再增加两次查询。
            int code = provider.Query(ownerId, minimumSpatialLength, positions,
                Heights, null, SurfaceVelocities, CollisionLayer.AfterAnimatedWaves);
            // RetrieveSucceeded 只判断高度取回；此处同时要求速度通道有效。
            if (code != 0) return Unavailable("原生异步查询未就绪/失败，状态码 " + code);
            for (int i = 0; i < positions.Length; i++)
            {
                Vector3 v = SurfaceVelocities[i];
                if (!Finite(Heights[i]) || !Finite(v.x) || !Finite(v.y) || !Finite(v.z))
                    return Unavailable("原生查询返回非有限数值");
            }

            dataReady = true;
            lastReadFrame = Time.frameCount;
            status = "有效：原生异步结果，源时刻未公开";
            return true;
        }

        private bool Unavailable(string message)
        { status = message; invalidReadCount++; return false; }
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
