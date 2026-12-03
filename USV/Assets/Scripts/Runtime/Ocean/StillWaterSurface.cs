using UnityEngine;

namespace USV.Simulation
{
    /// <summary>
    /// 静水实现和水面查询基类。动态水面覆盖准备与查询方法，船体不依赖具体海浪类型。
    /// 每个物理步先准备整份数据，再逐点读取；调试绘制只查询已有数据。
    /// </summary>
    public class StillWaterSurface : MonoBehaviour
    {
        /// <summary>同一位置、时刻的水面样本。速度为水体速度而不是波峰传播速度，法线不直接作为浮力方向。</summary>
        public readonly struct WaterSample
        {
            public readonly float Height;
            public readonly Vector3 Velocity, Normal;

            public WaterSample(float height, Vector3 velocity, Vector3 normal)
            { Height = height; Velocity = velocity; Normal = normal; }
        }

        [Min(1f), Tooltip("海水密度 kg/m³；1025 是本测试的假定值。Water density, not a measured vessel parameter.")]
        public float density = 1025f;

        public string SurfaceDataError { get; protected set; } = "";
        /// <summary>Explicit opt-in: height/velocity/normal do not vary with query Y.</summary>
        public virtual bool SupportsColumnSampleReuse => false;
        public virtual float QueryTime => Application.isPlaying ? Time.fixedTime : 0f;

        /// <summary>物理步的数据准备入口。静水不需要 GPU 或缓存；动态水面保证同一步只准备一次。</summary>
        public virtual bool PrepareSurfaceData(float simulationTime)
        {
            bool valid = isActiveAndEnabled && !float.IsNaN(simulationTime) && !float.IsInfinity(simulationTime);
            SurfaceDataError = valid ? "" : "水面未启用或时间无效 / Water surface is disabled or time is invalid.";
            return valid;
        }

        /// <summary>不触发数据准备的查询。未就绪时返回 false，供受力计算和 Gizmos 共用。</summary>
        public virtual bool TrySample(Vector3 worldPosition, float simulationTime, out WaterSample sample)
        {
            sample = default;
            if (!isActiveAndEnabled || float.IsNaN(simulationTime) || float.IsInfinity(simulationTime)
                || !Finite(worldPosition.x) || !Finite(worldPosition.y) || !Finite(worldPosition.z)) return false;
            sample = Sample(worldPosition, simulationTime);
            return true;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        /// <summary>
        /// 统一物理查询接口。FFT 实现覆盖本方法，读取与传入 simulationTime 一致的已准备快照。
        /// 静水仍调用原高度/速度接口，兼容已有数据源；波浪几何裁剪、动压力和异步缓存需另行实现。
        /// 同一物理步所有模块使用同一个时刻；FFT 海面显示与物理查询使用同一数据源。
        /// </summary>
        public virtual WaterSample Sample(Vector3 worldPosition, float simulationTime) =>
            new WaterSample(GetHeight(worldPosition), GetVelocity(worldPosition), Vector3.up);

        /// <summary>获取指定位置的水面世界坐标 Y；当前所有位置都返回同一个静水位。</summary>
        /// <param name="worldPosition">世界坐标查询点；静水实现暂不使用其位置差异。</param>
        /// <remarks>
        /// 静水实现直接返回本对象的世界坐标 Y；FFT 覆盖此接口，从同一时刻快照按水平位置查询。
        /// 受力计算和调试绘制通过 TrySample 检查就绪状态，未就绪时不退回静水位。
        /// 若海洋系统采用异步查询，应先批量提交并缓存结果，再供船体受力和 Gizmos 读取；
        /// 不应在本方法被逐点调用时反复提交同一查询，也不应以静水位掩盖未就绪的数据。
        /// </remarks>
        public virtual float GetHeight(Vector3 worldPosition) => transform.position.y;

        /// <summary>获取用于相对速度阻尼的水体速度；当前静水条件下返回零。</summary>
        /// <remarks>
        /// FFT 水速与高度读取同一时刻快照，水阻使用船体采样点速度减去水体速度。
        /// FFT 当前采用平均水面处的线性水体速度，不是波峰传播速度，也不随查询深度衰减。
        /// 海流尚未接入；波浪与海流的组合水速仍需另行处理。
        /// </remarks>
        public virtual Vector3 GetVelocity(Vector3 worldPosition) => Vector3.zero;
    }
}
