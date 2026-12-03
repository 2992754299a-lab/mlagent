using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace USV.Simulation.Editor
{
    public sealed partial class RadialDisturbanceInputEditor
    {
        [MenuItem("USV/船水交互 Water Interaction/诊断 Diagnostics/径向源图校验 Verify Radial Map")]
        public static void Verify()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Editor-only verification; exit Play first.");
            var scene = EditorSceneManager.NewPreviewScene();
            GameObject root = null;
            int checks = 0;
            void Check(bool result, string name)
            {
                if (!result) throw new InvalidOperationException("Radial map check failed: " + name);
                checks++;
            }
            try
            {
                root = new GameObject("Radial input verification") { hideFlags = HideFlags.HideAndDontSave };
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
                var input = root.AddComponent<RadialDisturbanceInput>();
                root.transform.position = new Vector3(2f, 0f, 3f);
                Check(!input.HasInput, "no automatic generation");
                Check(input.Generate(), "manual generation");
                var texture = input.SourceTexture;
                var pixels = texture.GetPixelData<float>(0);
                const int n = RadialDisturbanceInput.Resolution;
                int centre = (n / 2) * n + n / 2;
                Check(texture.format == TextureFormat.RFloat && texture.mipmapCount == 1, "linear float source, no mipmaps");
                Check(pixels[centre] == 1f && input.Minimum == 0f && input.Maximum == 1f, "amplitude and data range");
                bool symmetric = true, exteriorZero = true;
                int positiveCount = 0;
                for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    float value = pixels[z * n + x];
                    symmetric &= Mathf.Abs(value - pixels[z * n + n - 1 - x]) < 0.00001f
                        && Mathf.Abs(value - pixels[(n - 1 - z) * n + x]) < 0.00001f
                        && Mathf.Abs(value - pixels[x * n + z]) < 0.00001f;
                    float dx = (x - n / 2) * RadialDisturbanceInput.MapSize / (n - 1);
                    float dz = (z - n / 2) * RadialDisturbanceInput.MapSize / (n - 1);
                    if (dx * dx + dz * dz >= 1f) exteriorZero &= value == 0f;
                    if (value > 0f) positiveCount++;
                }
                Check(symmetric, "radial symmetry across both axes and diagonal");
                Check(exteriorZero, "outside radius is exactly zero");
                var uv = input.WorldToUV;
                Check(Mathf.Abs(2f * uv.x + uv.z - 0.5f) < 0.00001f
                    && Mathf.Abs(3f * uv.y + uv.w - 0.5f) < 0.00001f, "world centre maps to centre texel");
                Check(input.SourceTexture == texture && input.GenerationCount == 1, "reads do not regenerate");
                input.ClearInput();
                Check(!input.HasInput && input.SourceTexture == null, "clear removes published input");
                Check(texture.GetPixelData<float>(0).All(v => v == 0f), "clear zeroes the actual float texture");
                input.radius = 2f;
                input.Generate();
                Check(input.SourceTexture.GetPixelData<float>(0).Count(v => v > 0f) > positiveCount, "larger radius covers more texels");
                input.strength = 0.5f;
                input.Generate();
                Check(input.SourceTexture.GetPixelData<float>(0)[centre] == 0.5f, "strength changes data amplitude");
                input.strength = -2f;
                input.Generate();
                Check(input.SourceTexture.GetPixelData<float>(0)[centre] == -2f && input.Minimum == -2f && input.Maximum == 0f, "signed input retained");
                root.transform.position += Vector3.right;
                Check(!input.HasInput && input.SourceTexture == null && input.PreviewTexture == null, "moving centre invalidates old mapping");
                input.Generate();
                input.radius = 0f;
                Check(!input.Generate() && !input.HasInput, "invalid radius rejected");
                input.radius = 1f;
                input.strength = float.NaN;
                Check(!input.Generate(), "nonfinite strength rejected");
                input.strength = 1f;
                input.Generate();
                var allocated = input.SourceTexture;
                input.enabled = false;
                Check(!input.HasInput && allocated == null, "disable releases transient textures");
                input.enabled = true;
                Check(!input.HasInput, "re-enable waits for manual generation");
                string report = "PASSED " + checks + " Unity Editor checks; no Play run.\n";
                Directory.CreateDirectory("Logs");
                File.WriteAllText("Logs/RadialDisturbanceVerification.txt", report);
                Debug.Log(report);
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
