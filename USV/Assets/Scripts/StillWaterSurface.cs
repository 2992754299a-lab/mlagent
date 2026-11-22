using UnityEngine;

namespace USV.Simulation
{
    /// <summary>
    /// 当前阶段的静水数据源：水平水面、水密度均匀、水体静止；海面网格只负责显示。
    /// 【波浪接入】此类的查询与 HullBuoyancy.CalculateBuoyancy / VesselDynamics.CalculateResistance 必须配套修改，
    /// 确保渲染和物理读取同一波场、同一时间的数据；本类目前没有动态海面查询或缓存。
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

        /// <summary>
        /// 统一物理查询接口。未来波浪适配器继承本类并覆盖 Sample，使用传入的 simulationTime。
        /// 静水仍调用原高度/速度接口，兼容已有数据源；波浪几何裁剪、动压力和异步缓存需另行实现。
        /// 同一物理步所有模块使用同一个时刻，海面显示也应与该数据源保持一致。
        /// </summary>
        public virtual WaterSample Sample(Vector3 worldPosition, float simulationTime) =>
            new WaterSample(GetHeight(worldPosition), GetVelocity(worldPosition), Vector3.up);

        /// <summary>获取指定位置的水面世界坐标 Y；当前所有位置都返回同一个静水位。</summary>
        /// <param name="worldPosition">世界坐标查询点；静水实现暂不使用其位置差异。</param>
        /// <remarks>
        /// 【当前假设】水面水平且不随时间变化，直接返回本对象的世界坐标 Y。
        /// 【波浪接入】改为按水平位置和统一物理时间查询波面高度，并处理结果是否就绪。
        /// 若海洋系统采用异步查询，应先批量提交并缓存结果，再供船体受力和 Gizmos 读取；
        /// 不应在本方法被逐点调用时反复提交同一查询，也不应以静水位掩盖未就绪的数据。
        /// </remarks>
        public virtual float GetHeight(Vector3 worldPosition) => transform.position.y;

        /// <summary>获取用于相对速度阻尼的水体速度；当前静水条件下返回零。</summary>
        /// <remarks>
        /// 【波浪接入】提供与高度查询一致时刻的局部水体运动速度，按需要结合波浪和海流。
        /// 水体运动速度不是波峰传播速度；若以海面速度近似水下速度，应明确这一近似。
        /// 同步检查 VesselDynamics.CalculateResistance 中的相对速度、阻尼参数与查询缓存策略。
        /// </remarks>
        public virtual Vector3 GetVelocity(Vector3 worldPosition) => Vector3.zero;
    }
}
