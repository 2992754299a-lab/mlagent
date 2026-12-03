using UnityEngine;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>
    /// 可选的推进白沫视觉补充：只按实际前进推力驱动原生 Foam Input 的 Weight。
    /// 区域、纹理和衰减由 Crest 配置；不施力、不造浪、不读回海面、不调度模拟。
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(FoamLodInput))]
    [AddComponentMenu("USV/推进白沫输入 (Thrust Foam Input)")]
    public sealed class ThrustFoamInput : MonoBehaviour
    {
        [Header("推进白沫（可选视觉补充）")]
        [Tooltip("绑定本船 USV 根节点的 VesselDynamics。读取 ActualThrust，不读取按键或目标油门。")]
        public VesselDynamics vessel;
        [Range(0f, 1f), Tooltip("满前进推力时的原生输入权重。0 停止补充；不影响已有泡沫的衰减。")]
        public float maximumWeight = 1f;
        [Range(0f, 0.95f), Tooltip("前进推力低于额定值的此比例时不补泡沫；超过后线性映射到满权重。")]
        public float thrustDeadZone = 0.05f;

        [Header("运行记录（由脚本更新）")]
        [SerializeField] private float normalizedThrust;
        [SerializeField] private float inputWeight;
        [SerializeField] private string status = "编辑模式：不补充泡沫";

        private FoamLodInput input;
        private VesselDynamics cachedVessel;
        private HullBuoyancy hull;

        private void Reset()
        {
            vessel = GetComponentInParent<VesselDynamics>();
            CacheReferences();
            WriteWeight(0f);
        }

        private void OnEnable()
        {
            CacheReferences();
            WriteWeight(0f);
        }

        private void OnValidate()
        {
            maximumWeight = Finite(maximumWeight) ? Mathf.Clamp01(maximumWeight) : 0f;
            thrustDeadZone = Finite(thrustDeadZone) ? Mathf.Clamp(thrustDeadZone, 0f, 0.95f) : 0.05f;
        }

        private void CacheReferences()
        {
            if (input == null) input = GetComponent<FoamLodInput>();
            if (cachedVessel != vessel)
            {
                cachedVessel = vessel;
                hull = vessel != null ? vessel.GetComponent<HullBuoyancy>() : null;
            }
        }

        private void Update()
        {
            CacheReferences();
            // 原生输入在编辑模式也能运行；这里主动置零，避免未 Play 就持续添加泡沫。
            if (!Application.IsPlaying(gameObject))
            {
                normalizedThrust = 0f;
                status = "编辑模式：不补充泡沫";
                WriteWeight(0f);
                return;
            }
            WriteWeight(GetTargetWeight());
        }

        private float GetTargetWeight()
        {
            normalizedThrust = 0f;
            if (input == null || !input.isActiveAndEnabled)
                return Stop("原生 Foam Input 未启用");
            if (input.Mode != LodInputMode.Texture || input.Data is not FoamTextureLodInputData texture || texture.Texture == null)
                return Stop("请选择 Texture 模式并绑定纹理");
            if (input.Blend != LodInputBlend.Additive)
                return Stop("本原型使用 Additive（叠加）混合");
            if (vessel == null || !vessel.isActiveAndEnabled || !vessel.enablePropulsion)
                return Stop("未绑定或未启用本船推进");
            if (hull == null || !hull.isActiveAndEnabled || hull.SubmergedVolume <= 0f)
                return Stop("本船没有有效浸水体积");
            float actual = vessel.ActualThrust;
            float rated = vessel.forwardThrust;
            if (!Finite(actual) || !Finite(rated) || rated <= 0f || actual <= 0f)
                return Stop("没有实际前进推力：不补充泡沫");

            normalizedThrust = Mathf.Clamp01(actual / rated);
            float deadZone = Finite(thrustDeadZone) ? Mathf.Clamp(thrustDeadZone, 0f, 0.95f) : 0.05f;
            float maximum = Finite(maximumWeight) ? Mathf.Clamp01(maximumWeight) : 0f;
            float weight = maximum * Mathf.Clamp01((normalizedThrust - deadZone) / (1f - deadZone));
            status = weight > 0f ? "按实际前进推力补充泡沫" : "推力低于阈值或最大权重为零";
            return weight;
        }

        private float Stop(string message) { status = message; return 0f; }

        private void WriteWeight(float weight)
        {
            inputWeight = weight;
            // 不再乘 deltaTime：原生 Additive 泡沫输入已经按模拟步长积分。
            if (input != null) input.Weight = weight;
        }

        private void OnDisable()
        {
            normalizedThrust = 0f;
            status = "已关闭：停止新增泡沫，已有泡沫继续由海面模拟处理";
            WriteWeight(0f);
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
