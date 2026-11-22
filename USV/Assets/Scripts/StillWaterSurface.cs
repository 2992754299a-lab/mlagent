using UnityEngine;

namespace USV.Simulation
{
    /// <summary>Flat-water data source. The mesh is visual only; it does not support the boat.</summary>
    public class StillWaterSurface : MonoBehaviour
    {
        [Min(1f), Tooltip("海水密度 kg/m³；1025 是本测试的假定值。Water density, not a measured vessel parameter.")]
        public float density = 1025f;

        public virtual float GetHeight(Vector3 worldPosition) => transform.position.y;

        public virtual Vector3 GetVelocity(Vector3 worldPosition) => Vector3.zero;
    }
}
