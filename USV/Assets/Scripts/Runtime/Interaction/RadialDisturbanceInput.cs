using System;
using UnityEngine;

namespace USV.Simulation
{
    /// <summary>
    /// Stage 2: a manually generated, world-anchored source map, not a wave-height field.
    /// Matches Crest 5.6.3 DynamicWavesAddBump's radial kernel: pow((1-r*r)^2, 0.05).
    /// Crest's simulation timestep, LOD weights and boundary feathering belong to the later injection stage.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class RadialDisturbanceInput : MonoBehaviour
    {
        public const int Resolution = 129;
        public const float MapSize = 8f;
        public const float MaxRadius = 3.5f;

        [Range(0.05f, MaxRadius), InspectorName("半径 (m) / Radius")]
        public float radius = 1f;
        [Tooltip("竖直加速度源项的幅值；下一关才乘模拟步长、写入 Crest 速度通道。不是浪高。")]
        [InspectorName("源项强度 (m/s²) / Strength")]
        public float strength = 1f;

        public bool HasInput => generated && isActiveAndEnabled && sourceTexture != null
            && transform.position.Equals(generatedCenter) && radius == generatedRadius && strength == generatedStrength;
        public Texture2D SourceTexture => HasInput ? sourceTexture : null;
        public Texture2D PreviewTexture => HasInput ? previewTexture : null;
        public Vector3 GeneratedCenter => HasInput ? generatedCenter : default;
        public float Minimum => HasInput ? minimum : 0f;
        public float Maximum => HasInput ? maximum : 0f;
        public int GenerationCount { get; private set; }
        public string Status => !isActiveAndEnabled ? "组件已停用 / Disabled"
            : generated && !HasInput ? "位置或参数已变化，请重新生成 / Settings changed; generate again"
            : status;

        // Grid nodes include both map boundaries. This transform maps each node to its texel centre.
        public Vector4 WorldToUV
        {
            get
            {
                if (!HasInput) return default;
                float scale = (Resolution - 1f) / (Resolution * MapSize);
                return new Vector4(scale, scale, 0.5f - generatedCenter.x * scale, 0.5f - generatedCenter.z * scale);
            }
        }

        private Texture2D sourceTexture, previewTexture;
        private float[] values;
        private Color32[] preview;
        private Vector3 generatedCenter;
        private float generatedRadius, generatedStrength, minimum, maximum;
        private bool generated;
        private string status = "尚未生成 / Not generated";

        private void OnEnable()
        {
            generated = false;
            GenerationCount = 0;
            status = "点击单次生成查看输入图 / Generate once to inspect the source";
        }

        private void OnValidate()
        {
            // Validation can run outside Unity's main thread: do not create or upload textures here.
            generated = false;
            status = "参数已变化，请单次生成 / Generate after changing settings";
        }

        public bool Generate()
        {
            generated = false;
            Vector3 center = transform.position;
            if (!isActiveAndEnabled || !Finite(center.x) || !Finite(center.y) || !Finite(center.z)
                || !Finite(radius) || radius < 0.05f || radius > MaxRadius || !Finite(strength))
            {
                status = "要求有效位置、有限强度及 0.05–3.5 m 半径 / Invalid input settings";
                return false;
            }
            if (!SystemInfo.SupportsTextureFormat(TextureFormat.RFloat))
            {
                status = "设备不支持 RFloat 输入纹理 / RFloat textures are not supported";
                return false;
            }
            EnsureTextures();
            minimum = maximum = 0f;
            float spacing = MapSize / (Resolution - 1);
            for (int z = 0; z < Resolution; z++)
            for (int x = 0; x < Resolution; x++)
            {
                float dx = (x - Resolution / 2) * spacing / radius;
                float dz = (z - Resolution / 2) * spacing / radius;
                float q = 1f - dx * dx - dz * dz;
                float value = q <= 0f ? 0f : strength * Mathf.Pow(q * q, 0.05f);
                int index = z * Resolution + x;
                values[index] = value;
                minimum = Mathf.Min(minimum, value);
                maximum = Mathf.Max(maximum, value);
                // Fixed compression preserves visible strength differences. Source data stays unclamped.
                byte light = (byte)(255f * (Mathf.Abs(value) / (1f + Mathf.Abs(value))));
                preview[index] = value >= 0f ? new Color32(0, light, light, 255)
                    : new Color32(light, (byte)(light / 2), 0, 255);
            }
            sourceTexture.SetPixelData(values, 0);
            sourceTexture.Apply(false, false);
            previewTexture.SetPixels32(preview);
            previewTexture.Apply(false, false);
            generatedCenter = center;
            generatedRadius = radius;
            generatedStrength = strength;
            generated = true;
            GenerationCount++;
            status = "输入图已生成；尚未注入水面 / Source generated, not injected into water";
            return true;
        }

        public void ClearInput()
        {
            generated = false;
            minimum = maximum = 0f;
            if (values != null)
            {
                Array.Clear(values, 0, values.Length);
                for (int i = 0; i < preview.Length; i++) preview[i] = new Color32(0, 0, 0, 255);
                sourceTexture.SetPixelData(values, 0);
                sourceTexture.Apply(false, false);
                previewTexture.SetPixels32(preview);
                previewTexture.Apply(false, false);
            }
            status = "已清空，输入为零 / Cleared, zero input";
        }

        private void EnsureTextures()
        {
            if (sourceTexture != null) return;
            values = new float[Resolution * Resolution];
            preview = new Color32[values.Length];
            sourceTexture = new Texture2D(Resolution, Resolution, TextureFormat.RFloat, false, true)
            { name = "Radial source (acceleration)", hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            previewTexture = new Texture2D(Resolution, Resolution, TextureFormat.RGBA32, false, false)
            { name = "Radial source preview", hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        }

        private void OnDisable() => ReleaseTextures();
        private void OnDestroy() => ReleaseTextures();

        private void ReleaseTextures()
        {
            generated = false;
            Release(sourceTexture);
            Release(previewTexture);
            sourceTexture = previewTexture = null;
            values = null;
            preview = null;
        }

        private static void Release(UnityEngine.Object value)
        {
            if (value == null) return;
            if (Application.isPlaying) Destroy(value); else DestroyImmediate(value);
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
