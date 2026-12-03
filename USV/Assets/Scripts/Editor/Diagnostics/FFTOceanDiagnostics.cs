using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USV.Simulation.Editor
{
    public static partial class FFTOceanEditor
    {
        [Serializable]
        private class ValidationResult
        {
            public bool ok;
            public string error, graphicsDevice;
            public float heightRms, maximumHeight, timeDifference, repeatError, zeroSpectrumError;
            public float directSumError, displayedHeightError, verticalVelocityError, periodicError, energyScalingError, multiLayerError;
            public bool queriesUseCache, wrongTimeRejected, choppinessRejected, zeroStrengthIsStill, zeroWindIsStill, jonswapPassed;
            public double readbackMilliseconds;
            public bool resourcesReleased;
            public int spectrumBuilds;
        }

        [MenuItem("USV/海洋数据 Ocean Data/检查 FFT 数据与查询 Validate FFT Data")]
        public static void Validate()
        {
            if (Application.isPlaying) throw new InvalidOperationException("请先停止运行 / Exit Play Mode first.");
            const string directory = "Temp/FFTOceanValidation";
            Directory.CreateDirectory(directory);
            var result = new ValidationResult { graphicsDevice = SystemInfo.graphicsDeviceName };
            var scene = EditorSceneManager.NewPreviewScene();
            FFTOcean_Script ocean = null;
            try
            {
                var go = new GameObject("Ocean GPU data validation");
                SceneManager.MoveGameObjectToScene(go, scene);
                ocean = go.AddComponent<FFTOcean_Script>();
                ocean.FFTComputeShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
                Require(ocean.Initialize(), "Ocean initialization failed.");
                float[] first = ReadHeights(ocean);
                Require(first.All(Finite), "Non-finite values in initial GPU height output.");
                result.heightRms = Rms(first);
                result.maximumHeight = first.Max(value => Mathf.Abs(value));
                Require(result.heightRms > 0.0001f && result.maximumHeight < 20f, "Unexpected wave magnitude.");
                ocean.EvaluateAtTime(2f);
                float[] second = ReadHeights(ocean);
                Require(second.All(Finite), "Non-finite values after time evolution.");
                result.timeDifference = Difference(first, second);
                Require(result.timeDifference > 0.0001f, "The waves did not evolve.");
                ocean.EvaluateAtTime(0f);
                result.repeatError = MaximumDifference(first, ReadHeights(ocean));
                Require(result.repeatError < 0.00001f, "Fixed time/seed did not reproduce heights.");
                result.spectrumBuilds = ocean.SpectrumBuildCount;
                Require(result.spectrumBuilds == 1, "Initial spectrum was unnecessarily rebuilt each frame.");
                ValidateSurfaceQueries(ocean, result);
                ocean.layers[0].primary.scale = 0f;
                ocean.RebuildSpectrum(); ocean.EvaluateAtTime(0f);
                result.zeroSpectrumError = ReadHeights(ocean).Max(value => Mathf.Abs(value));
                Require(result.zeroSpectrumError < 0.000001f, "Zero spectrum did not produce zero height.");
                ocean.ReleaseResources();
                result.resourcesReleased = !ocean.IsReady && ocean.InitialSpectrumTexture == null && ocean.DisplacementTexture == null;
                Require(result.resourcesReleased, "GPU resources were not released.");
                Require(ocean.Initialize(), "Reinitialization after cleanup failed.");
                ocean.ReleaseResources();
                result.ok = true;
            }
            catch (Exception error) { result.error = error.ToString(); Debug.LogException(error); }
            finally
            {
                if (ocean != null) ocean.ReleaseResources();
                EditorSceneManager.ClosePreviewScene(scene);
                File.WriteAllText(directory + "/result.json", JsonUtility.ToJson(result, true));
            }
            Debug.Log("FFT ocean data validation: " + (result.ok ? "PASS" : "FAIL") + ". See " + directory + "/result.json");
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static void ValidateSurfaceQueries(FFTOcean_Script ocean, ValidationResult result)
        {
            Require(ocean.SurfaceDataReady, "Surface snapshot is not ready: " + ocean.SurfaceDataError);
            ocean.transform.position = new Vector3(0f, 1.25f, 0f);
            ocean.EvaluateAtTime(2f);
            Color[] initial = ReadLayer(ocean.InitialSpectrumTexture, 0);
            Color[] displayed = ReadLayer(ocean.DisplacementTexture, 0);
            float step = ocean.layers[0].patchLength / FFTOcean_Script.Resolution;
            Vector3[] points = { new Vector3(0f, 0f, 0f), new Vector3(7 * step, 0f, 19 * step),
                new Vector3(-13 * step, -0.4f, 11 * step), new Vector3(127 * step, 2f, -33 * step) };
            int reads = ocean.SurfaceDataReadbackCount;
            for (int i = 0; i < points.Length; i++)
            {
                var actual = ocean.Sample(points[i], 2f);
                var reference = DirectSum(initial, ocean, points[i], 2f);
                result.directSumError = Mathf.Max(result.directSumError, Mathf.Abs(actual.Height - reference.Height),
                    (actual.Velocity - reference.Velocity).magnitude, (actual.Normal - reference.Normal).magnitude);
                int x = Mathf.RoundToInt(points[i].x / step) & (FFTOcean_Script.Resolution - 1);
                int z = Mathf.RoundToInt(points[i].z / step) & (FFTOcean_Script.Resolution - 1);
                float expectedDisplayHeight = ocean.transform.position.y + displayed[z * FFTOcean_Script.Resolution + x].g * ocean.waveStrength;
                result.displayedHeightError = Mathf.Max(result.displayedHeightError, Mathf.Abs(actual.Height - expectedDisplayHeight));
                var periodic = ocean.Sample(points[i] + new Vector3(ocean.layers[0].patchLength, 0f, -ocean.layers[0].patchLength), 2f);
                result.periodicError = Mathf.Max(result.periodicError, Mathf.Abs(periodic.Height - actual.Height), (periodic.Velocity - actual.Velocity).magnitude);
            }
            result.queriesUseCache = reads == ocean.SurfaceDataReadbackCount;
            result.wrongTimeRejected = !ocean.TrySample(Vector3.zero, 1f, out _);
            Require(result.queriesUseCache && result.wrongTimeRejected, "Queries performed readback or accepted a stale time.");
            Require(result.directSumError < 0.001f, "GPU FFT/query differs from independent Fourier/linear-wave evaluation: " + result.directSumError);
            Require(result.displayedHeightError < 0.001f && result.periodicError < 0.0001f, "Display/query height or periodic coordinates disagree.");
            const float dt = 0.002f;
            var velocity = points.Select(point => ocean.Sample(point, 2f).Velocity.y).ToArray();
            ocean.PrepareSurfaceData(2f - dt);
            var before = points.Select(point => ocean.Sample(point, 2f - dt).Height).ToArray();
            ocean.PrepareSurfaceData(2f + dt);
            for (int i = 0; i < points.Length; i++)
                result.verticalVelocityError = Mathf.Max(result.verticalVelocityError,
                    Mathf.Abs((ocean.Sample(points[i], 2f + dt).Height - before[i]) / (2f * dt) - velocity[i]));
            Require(result.verticalVelocityError < 0.002f, "Vertical water velocity is inconsistent with height evolution.");
            ocean.EvaluateAtTime(0f);
            float referenceRms = Rms(ReadHeights(ocean));
            ocean.phillipsAmplitude *= 4f;
            ocean.RebuildSpectrum(); ocean.EvaluateAtTime(0f);
            result.energyScalingError = Mathf.Abs(Rms(ReadHeights(ocean)) / referenceRms - 2f);
            Require(result.energyScalingError < 0.001f, "Four times Phillips energy did not double height amplitude.");
            ocean.phillipsAmplitude /= 4f;
            ocean.RebuildSpectrum(); ocean.EvaluateAtTime(2f);
            Vector3 offGrid = new Vector3(-0.137f, 0f, 2.718f);
            ocean.layers[0].weight = 0.3f;
            ocean.EvaluateAtTime(2f);
            var layer0 = ocean.Sample(offGrid, 2f);
            ocean.layerCount = 2; ocean.layers[0].weight = 0f; ocean.layers[1].weight = 0.7f;
            ocean.RebuildSpectrum(); ocean.EvaluateAtTime(2f);
            var layer1 = ocean.Sample(offGrid, 2f);
            ocean.layers[0].weight = 0.3f; ocean.EvaluateAtTime(2f);
            var combined = ocean.Sample(offGrid, 2f);
            result.multiLayerError = Mathf.Max(Mathf.Abs(combined.Height - (layer0.Height + layer1.Height - ocean.transform.position.y)),
                (combined.Velocity - layer0.Velocity - layer1.Velocity).magnitude);
            Require(result.multiLayerError < 0.0001f, "Layer weights were not shared by height and velocity queries.");
            ocean.layerCount = 1; ocean.layers[0].weight = 1f; ocean.layers[1].weight = 0.35f;
            ocean.RebuildSpectrum(); ocean.EvaluateAtTime(2f);
            ocean.choppiness = 0.1f; ocean.EvaluateAtTime(2f);
            result.choppinessRejected = !ocean.TrySample(Vector3.zero, 2f, out _);
            Require(result.choppinessRejected, "Unsupported horizontal displacement silently produced a query.");
            ocean.choppiness = 0f; ocean.waveStrength = 0f; ocean.EvaluateAtTime(2f);
            var zero = ocean.Sample(offGrid, 2f);
            result.zeroStrengthIsStill = zero.Height == ocean.transform.position.y && zero.Velocity == Vector3.zero && zero.Normal == Vector3.up;
            Require(result.zeroStrengthIsStill, "Zero wave strength did not produce still-water samples.");
            ocean.waveStrength = 0.6f;
            ocean.layers[0].primary.windSpeed = 0f;
            ocean.RebuildSpectrum(); ocean.EvaluateAtTime(2f);
            zero = ocean.Sample(offGrid, 2f);
            result.zeroWindIsStill = Mathf.Abs(zero.Height - ocean.transform.position.y) < 0.000001f && zero.Velocity.sqrMagnitude < 1e-10f;
            Require(result.zeroWindIsStill, "Zero Phillips wind did not produce still water.");
            ocean.layers[0].primary.windSpeed = 7f;
            ocean.spectrumModel = FFTOcean_Script.SpectrumModel.JONSWAP;
            ocean.RebuildSpectrum(); ocean.EvaluateAtTime(2f);
            var jon = ocean.Sample(offGrid, 2f);
            result.jonswapPassed = Finite(jon.Height) && jon.Velocity.sqrMagnitude > 0.000001f && Rms(ReadHeights(ocean)) > 0.0001f;
            Require(result.jonswapPassed, "JONSWAP comparison mode failed.");
            ocean.spectrumModel = FFTOcean_Script.SpectrumModel.Phillips;
            ocean.transform.position = Vector3.zero;
            ocean.RebuildSpectrum(); ocean.EvaluateAtTime(2f);
            result.readbackMilliseconds = ocean.SurfaceDataReadbackMilliseconds;
        }

        // Slow reference sum in double precision, independent of the GPU IFFT and CPU bilinear lookup.
        private static StillWaterSurface.WaterSample DirectSum(Color[] initial, FFTOcean_Script ocean, Vector3 point, float time)
        {
            double height = 0, sx = 0, sz = 0, ux = 0, uy = 0, uz = 0;
            int n = FFTOcean_Script.Resolution;
            double dk = 2.0 * Math.PI / ocean.layers[0].patchLength;
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                Color h = initial[z * n + x];
                if (h.r == 0f && h.g == 0f && h.b == 0f && h.a == 0f) continue;
                double kx = (x - n / 2) * dk, kz = (z - n / 2) * dk;
                double k = Math.Sqrt(kx * kx + kz * kz);
                if (k < 0.0001) continue;
                double omega = Math.Sqrt(9.81 * k), c = Math.Cos(omega * time), s = Math.Sin(omega * time);
                double pr = h.r * c + h.g * s, pi = h.g * c - h.r * s;
                double nr = h.b * c - h.a * s, ni = h.a * c + h.b * s;
                double cr = Math.Cos(kx * point.x + kz * point.z), si = Math.Sin(kx * point.x + kz * point.z);
                double real = (pr + nr) * cr - (pi + ni) * si;
                double imaginary = (pr + nr) * si + (pi + ni) * cr;
                double differenceReal = (pr - nr) * cr - (pi - ni) * si;
                double differenceImaginary = (pr - nr) * si + (pi - ni) * cr;
                height += real; sx -= kx * imaginary; sz -= kz * imaginary;
                ux += 9.81 * kx / omega * differenceReal;
                uz += 9.81 * kz / omega * differenceReal;
                uy += omega * differenceImaginary;
            }
            float scale = ocean.waveStrength * ocean.layers[0].weight;
            return new StillWaterSurface.WaterSample(ocean.transform.position.y + (float)height * scale,
                new Vector3((float)ux, (float)uy, (float)uz) * scale,
                new Vector3(-(float)sx * scale, 1f, -(float)sz * scale).normalized);
        }

        private static Color[] ReadLayer(RenderTexture source, int layer)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture copy = RenderTexture.GetTemporary(source.width, source.height, 0, source.format, RenderTextureReadWrite.Linear);
            var readable = new Texture2D(source.width, source.height, TextureFormat.RGBAFloat, false, true);
            try
            {
                Graphics.CopyTexture(source, layer, 0, copy, 0, 0);
                RenderTexture.active = copy;
                readable.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
                readable.Apply();
                return readable.GetPixels();
            }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(copy); UnityEngine.Object.DestroyImmediate(readable); }
        }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        private static float Rms(float[] values) => Mathf.Sqrt(values.Select(value => value * value).Average());
        private static float Difference(float[] a, float[] b) => Mathf.Sqrt(a.Zip(b, (x, y) => (x - y) * (x - y)).Average());
        private static float MaximumDifference(float[] a, float[] b) => a.Zip(b, (x, y) => Mathf.Abs(x - y)).Max();

        // The displacement array stores Y in G. Do not allocate a duplicate first-layer height texture.
        private static float[] ReadHeights(FFTOcean_Script ocean) =>
            ReadLayer(ocean.DisplacementTexture, 0).Select(pixel => pixel.g).ToArray();
    }
}
