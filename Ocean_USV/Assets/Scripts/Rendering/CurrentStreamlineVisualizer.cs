using System;
using UnityEngine;
using UnityEngine.Rendering;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>
    /// 可选 Game 视图海流短流线示踪粒子（纯调试/观测视觉辅助，零物理影响、零运行时 GC）。
    /// 在海面附近沿 ICurrentField 平流短拉伸粒子，使温和洋流、剪切带与涡旋结构在 Game 视图清晰可见。
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(ParticleSystem))]
    [AddComponentMenu("USV/海流流线示踪器 (Current Streamline Visualizer)")]
    public sealed class CurrentStreamlineVisualizer : MonoBehaviour
    {
        [Header("引用绑定")]
        [InspectorName("海流环境 (Marine Environment)")]
        public MarineEnvironment environment;
        [InspectorName("海面渲染器 (可选，用于读取海平面)")]
        public WaterRenderer water;
        [InspectorName("跟随中心 (船或相机，可选)")]
        public Transform followTarget;

        [Header("流线粒子参数")]
        [InspectorName("显示流线 (Visible)")]
        public bool visible = true;
        [Range(20, 800), InspectorName("粒子数量")]
        public int particleCount = 240;
        [Min(2f), InspectorName("分布半径 (m)")]
        public float spawnRadiusMeters = 25f;
        [Min(0.5f), InspectorName("单粒生命周期 (s)")]
        public float particleLifetimeSeconds = 3f;
        [InspectorName("相对海面高度偏移 (m)")]
        public float heightOffsetMeters = 0.12f;
        [Min(0.02f), InspectorName("流线宽度 (m)")]
        public float dashWidthMeters = 0.10f;
        [Min(0.1f), InspectorName("流速拉伸倍率")]
        public float velocityLengthScale = 1.6f;
        [Min(0f), InspectorName("最小可见流速 (m/s)")]
        public float minVisibleSpeedMps = 0.02f;
        [Min(0.1f), InspectorName("颜色映射上限流速 (m/s)")]
        public float referenceMaxSpeedMps = 1.2f;
        [InspectorName("低速颜色")]
        public Color slowColor = new Color(0.35f, 0.85f, 1f, 0.75f);
        [InspectorName("高速颜色")]
        public Color fastColor = new Color(1f, 0.55f, 0.15f, 0.9f);
        [InspectorName("BatchMode 无头训练时跳过")]
        public bool disableInBatchMode = true;

        private ParticleSystem system;
        private ParticleSystemRenderer systemRenderer;
        private ParticleSystem.Particle[] particles;
        private float[] ages;
        private float[] lifetimes;
        private Material runtimeMaterial;
        private Texture2D runtimeTexture;
        private System.Random rng;
        private bool initialized;

        private void Reset()
        {
            if (environment == null) environment = FindAnyObjectByType<MarineEnvironment>();
            if (water == null) water = FindAnyObjectByType<WaterRenderer>();
            if (followTarget == null)
            {
                VesselDynamics vessel = FindAnyObjectByType<VesselDynamics>();
                if (vessel != null) followTarget = vessel.transform;
            }
        }

        private void OnEnable()
        {
            EnsureSetup();
            ClearParticles();
        }

        private void OnValidate()
        {
            particleCount = Mathf.Clamp(particleCount, 20, 800);
            spawnRadiusMeters = Mathf.Max(2f, FiniteOr(spawnRadiusMeters, 25f));
            particleLifetimeSeconds = Mathf.Max(0.5f, FiniteOr(particleLifetimeSeconds, 3f));
            heightOffsetMeters = FiniteOr(heightOffsetMeters, 0.12f);
            dashWidthMeters = Mathf.Max(0.02f, FiniteOr(dashWidthMeters, 0.10f));
            velocityLengthScale = Mathf.Max(0.1f, FiniteOr(velocityLengthScale, 1.6f));
            minVisibleSpeedMps = Mathf.Max(0f, FiniteOr(minVisibleSpeedMps, 0.02f));
            referenceMaxSpeedMps = Mathf.Max(0.1f, FiniteOr(referenceMaxSpeedMps, 1.2f));
        }

        private void Update()
        {
            if (!Application.isPlaying) return;
            EnsureSetup();

            if (!visible || (disableInBatchMode && Application.isBatchMode)
                || environment == null || !environment.isActiveAndEnabled)
            {
                ClearParticles();
                return;
            }

            EnsureBufferSize();
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            if (dt <= 0f) return;

            if (systemRenderer != null)
                systemRenderer.velocityScale = velocityLengthScale;

            Vector3 center = followTarget != null ? followTarget.position : transform.position;
            float seaLevel = water != null ? water.SeaLevel : 0f;
            float y = seaLevel + heightOffsetMeters;
            float radius = Mathf.Max(2f, spawnRadiusMeters);
            float maxDistSq = (radius * 1.15f) * (radius * 1.15f);
            float simTime = Time.fixedTime;

            for (int i = 0; i < particleCount; i++)
            {
                ages[i] += dt;
                Vector3 pos = particles[i].position;
                float dx = pos.x - center.x;
                float dz = pos.z - center.z;
                if (ages[i] >= lifetimes[i] || dx * dx + dz * dz > maxDistSq)
                {
                    RespawnParticle(i, center, y, radius, false);
                    pos = particles[i].position;
                }

                Vector3 vel = environment.SampleCurrent(pos, simTime);
                vel.y = 0f;
                pos += vel * dt;
                pos.y = y;

                float speed = vel.magnitude;
                float normalizedAge = Mathf.Clamp01(ages[i] / lifetimes[i]);
                float fade = Mathf.Sin(normalizedAge * Mathf.PI);
                Color color = speed < minVisibleSpeedMps
                    ? new Color(slowColor.r, slowColor.g, slowColor.b, 0f)
                    : Color.Lerp(slowColor, fastColor, Mathf.Clamp01(speed / referenceMaxSpeedMps));
                color.a *= fade;

                particles[i].position = pos;
                particles[i].velocity = vel;
                particles[i].startSize = dashWidthMeters;
                particles[i].startColor = color;
                particles[i].remainingLifetime = Mathf.Max(0.01f, lifetimes[i] - ages[i]);
                particles[i].startLifetime = lifetimes[i];
            }

            system.SetParticles(particles, particleCount);
        }

        private void EnsureSetup()
        {
            if (system == null) system = GetComponent<ParticleSystem>();
            if (systemRenderer == null) systemRenderer = GetComponent<ParticleSystemRenderer>();
            if (rng == null) rng = new System.Random(4096);

            var main = system.main;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.loop = false;
            main.playOnAwake = false;
            main.maxParticles = Mathf.Max(20, particleCount);
            main.startSpeed = 0f;

            var emission = system.emission;
            emission.enabled = false;

            var shape = system.shape;
            shape.enabled = false;

            if (systemRenderer != null)
            {
                systemRenderer.renderMode = ParticleSystemRenderMode.Stretch;
                systemRenderer.cameraVelocityScale = 0f;
                systemRenderer.velocityScale = velocityLengthScale;
                systemRenderer.lengthScale = 1f;
                systemRenderer.shadowCastingMode = ShadowCastingMode.Off;
                systemRenderer.receiveShadows = false;
                EnsureVisualMaterial();
                if (runtimeMaterial != null)
                    systemRenderer.sharedMaterial = runtimeMaterial;
            }

            EnsureBufferSize();
            if (!initialized)
            {
                Vector3 center = followTarget != null ? followTarget.position : transform.position;
                float y = (water != null ? water.SeaLevel : 0f) + heightOffsetMeters;
                for (int i = 0; i < particleCount; i++)
                    RespawnParticle(i, center, y, Mathf.Max(2f, spawnRadiusMeters), true);
                initialized = true;
            }
        }

        private void EnsureBufferSize()
        {
            if (particles != null && particles.Length == particleCount)
                return;

            particles = new ParticleSystem.Particle[particleCount];
            ages = new float[particleCount];
            lifetimes = new float[particleCount];
            if (system != null)
            {
                var main = system.main;
                main.maxParticles = particleCount;
            }
            Vector3 center = followTarget != null ? followTarget.position : transform.position;
            float y = (water != null ? water.SeaLevel : 0f) + heightOffsetMeters;
            for (int i = 0; i < particleCount; i++)
                RespawnParticle(i, center, y, Mathf.Max(2f, spawnRadiusMeters), true);
        }

        private void RespawnParticle(int index, Vector3 center, float y, float radius, bool randomizeInitialAge)
        {
            double angle = rng.NextDouble() * Math.PI * 2.0;
            double r = Math.Sqrt(rng.NextDouble()) * radius;
            Vector3 pos = new Vector3(
                center.x + (float)(Math.Cos(angle) * r),
                y,
                center.z + (float)(Math.Sin(angle) * r));

            float baseLife = Mathf.Max(0.5f, particleLifetimeSeconds);
            float life = baseLife * (0.75f + (float)rng.NextDouble() * 0.5f);
            lifetimes[index] = life;
            ages[index] = randomizeInitialAge ? (float)rng.NextDouble() * life : 0f;

            particles[index].position = pos;
            particles[index].velocity = Vector3.zero;
            particles[index].startSize = dashWidthMeters;
            particles[index].startColor = new Color(slowColor.r, slowColor.g, slowColor.b, 0f);
            particles[index].startLifetime = life;
            particles[index].remainingLifetime = Mathf.Max(0.01f, life - ages[index]);
        }

        private void EnsureVisualMaterial()
        {
            if (runtimeTexture == null)
            {
                const int w = 32;
                const int h = 8;
                runtimeTexture = new Texture2D(w, h, TextureFormat.RGBA32, false)
                {
                    name = "StreamlineDashTex",
                    hideFlags = HideFlags.DontSave,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                var pixels = new Color[w * h];
                for (int iy = 0; iy < h; iy++)
                {
                    float vy = ((iy + 0.5f) / h) * 2f - 1f;
                    for (int ix = 0; ix < w; ix++)
                    {
                        float ux = ((ix + 0.5f) / w) * 2f - 1f;
                        float radial = Mathf.Clamp01(1f - vy * vy);
                        float longitudinal = Mathf.Clamp01(1f - ux * ux);
                        float alpha = radial * longitudinal;
                        pixels[iy * w + ix] = new Color(1f, 1f, 1f, alpha);
                    }
                }
                runtimeTexture.SetPixels(pixels);
                runtimeTexture.Apply(false, false);
            }

            if (runtimeMaterial == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
                if (shader != null)
                {
                    runtimeMaterial = new Material(shader)
                    {
                        name = "StreamlineDashMat",
                        hideFlags = HideFlags.DontSave,
                        mainTexture = runtimeTexture
                    };
                }
            }
        }

        private void ClearParticles()
        {
            if (system != null && system.particleCount > 0)
                system.Clear(false);
        }

        private void OnDisable() => ClearParticles();

        private void OnDestroy()
        {
            if (runtimeMaterial != null)
            {
                if (Application.isPlaying) Destroy(runtimeMaterial);
                else DestroyImmediate(runtimeMaterial);
                runtimeMaterial = null;
            }
            if (runtimeTexture != null)
            {
                if (Application.isPlaying) Destroy(runtimeTexture);
                else DestroyImmediate(runtimeTexture);
                runtimeTexture = null;
            }
        }

        private static float FiniteOr(float v, float fallback) =>
            !float.IsNaN(v) && !float.IsInfinity(v) ? v : fallback;
    }
}
