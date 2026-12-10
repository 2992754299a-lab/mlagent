using UnityEngine;

namespace USV.Simulation
{
    public enum RadarCategory { None, Island, Obstacle, AllyUSV, Target, DynamicObstacle }

    // Attach to the root of an object whose semantic class is known in simulation.
    [DisallowMultipleComponent]
    public sealed class RadarObject : MonoBehaviour
    {
        public RadarCategory category = RadarCategory.Target;
    }
}
