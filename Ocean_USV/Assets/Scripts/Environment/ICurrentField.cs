using UnityEngine;

namespace USV.Simulation
{
    /// <summary>
    /// 时空海流场统一查询接口（CPU 侧物理真值，零延迟且支持无头并行训练）。
    /// 返回世界坐标下的水平平均输运流速 (m/s)，不包含 Crest 波浪引起的零均值轨道往复速度。
    /// </summary>
    public interface ICurrentField
    {
        Vector3 SampleCurrent(Vector3 worldPosition, float time);
    }
}
