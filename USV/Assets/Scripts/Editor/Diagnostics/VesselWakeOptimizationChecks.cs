using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace USV.Simulation.Editor
{
    // Temporary reference provider: retain the pre-optimization query path and two hull queries.
    sealed class WakeReferenceSurface : StillWaterSurface
    {
        internal CrestWakeSurface source;
        public override bool PrepareSurfaceData(float time) => source.PrepareSurfaceData(time);
        public override bool TrySample(Vector3 p, float t, out WaterSample sample)
        {
            sample = default;
            if (!source.background.TrySample(p, t, out var raw)
                || !source.stepper.TrySample(p, t, out float h, out var n)) return false;
            source.stepper.TrySamplePreviousWake(p, out _, out float v);
            var velocity = raw.Velocity; velocity.y += v;
            sample = new WaterSample(h, velocity, n); return true;
        }
    }

    internal static class VesselWakeOptimizationChecks
    {
        internal static void Run(CrestWakeSurface surface, HullBuoyancy hull, float time, Action<bool, string> check)
        {
            var report = new StringBuilder("Editor microbenchmarks, not Play FPS; same snapshot and unchanged sampling resolution.\n");
            var stepper = surface.stepper;
            var grid = (Vector4[])typeof(CrestWakeStepper).GetField("pixels", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(stepper);
            float min = float.PositiveInfinity, max = float.NegativeInfinity; double sum = 0;
            foreach (var p in grid) { min = Mathf.Min(min, p.x); max = Mathf.Max(max, p.x); sum += p.x; }
            check(stepper.MinimumHeight == min && stepper.MaximumHeight == max
                && Math.Abs(stepper.MeanHeight - sum / grid.Length) < 0.000001,
                "GPU summary agrees with reference full-grid min/max/mean");
            var root = new GameObject("Wake optimization reference") { hideFlags = HideFlags.HideAndDontSave };
            var reference = root.AddComponent<WakeReferenceSurface>(); reference.source = surface;
            var original = hull.waterSurface;
            try
            {
                for (int i = 0; i < 12; i++)
                {
                    Vector3 p = hull.transform.position + new Vector3((i % 4 - 1.5f) * 0.3f, -0.25f, (i / 4 - 1) * 0.4f);
                    check(reference.TrySample(p, time, out var before) && surface.TrySample(p, time, out var after)
                        && Mathf.Abs(before.Height - after.Height) < 0.000001f
                        && (before.Velocity - after.Velocity).sqrMagnitude < 1e-10f
                        && (before.Normal - after.Normal).sqrMagnitude < 1e-10f,
                        "optimized combined query preserves height, normal and water velocity");
                }
                var state = new VesselState(hull.GetComponent<Rigidbody>());
                hull.waterSurface = reference; var oldLoad = hull.CalculateBuoyancy(state, time);
                var oldWet = new System.Collections.Generic.List<HullBuoyancy.WetSample>(hull.WetSamples);
                hull.waterSurface = surface; var newLoad = hull.CalculateBuoyancy(state, time);
                check((oldLoad.Force - newLoad.Force).magnitude < 0.001f && (oldLoad.Torque - newLoad.Torque).magnitude < 0.001f
                    && oldWet.Count == hull.WetSamples.Count, "column reuse preserves buoyancy force, torque and wet-cell count");
                for (int i = 0; i < oldWet.Count; i++)
                    if ((oldWet[i].WaterVelocity - hull.WetSamples[i].WaterVelocity).sqrMagnitude > 1e-10f)
                        throw new InvalidOperationException("Column reuse changed drag input velocity");
                check(true, "column reuse preserves all wet-cell drag velocities");
                double oldMs = TimeCalls(() => { hull.waterSurface = reference; hull.CalculateBuoyancy(state, time); }, 30);
                double newMs = TimeCalls(() => { hull.waterSurface = surface; hull.CalculateBuoyancy(state, time); }, 30);
                report.AppendLine($"Hull cells={hull.SampleCount}; old query path={oldMs:F4} ms/step; optimized={newMs:F4} ms/step; ratio={oldMs / newMs:F2}x");
                var summaries = (Vector4[])typeof(CrestWakeStepper).GetField("summaries", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(stepper);
                float sink = 0;
                double scanMs = TimeCalls(() =>
                {
                    float lo = float.PositiveInfinity, hi = float.NegativeInfinity; double total = 0;
                    foreach (var p in grid)
                    {
                        if (Bad(p.x) || Bad(p.y) || Bad(p.z) || Bad(p.w)) throw new InvalidOperationException();
                        lo = Mathf.Min(lo, p.x); hi = Mathf.Max(hi, p.x); total += p.x;
                    }
                    sink = lo + hi + (float)total;
                }, 60);
                double summaryMs = TimeCalls(() =>
                {
                    float lo = float.PositiveInfinity, hi = float.NegativeInfinity; double total = 0;
                    foreach (var p in summaries)
                    {
                        if (p.w != 0) throw new InvalidOperationException();
                        if (p.x < lo) lo = p.x; if (p.y > hi) hi = p.y; total += p.z;
                    }
                    sink = lo + hi + (float)total;
                }, 60);
                report.AppendLine($"CPU statistics only: old={scanMs:F4} ms; optimized={summaryMs:F4} ms; records={grid.Length}->{summaries.Length}; sink={sink}");
                report.AppendLine("GPU solve, transfers and render timings excluded from these microbenchmarks; measure Play CPU Usage next.");
            }
            finally { hull.waterSurface = original; UnityEngine.Object.DestroyImmediate(root); }
            File.WriteAllText("Logs/WakeOptimizationVerification.txt", "PASSED\n" + report);
        }

        private static bool Bad(float v) => float.IsNaN(v) || float.IsInfinity(v);
        private static double TimeCalls(Action call, int count)
        {
            for (int i = 0; i < 3; i++) call();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < count; i++) call();
            return watch.Elapsed.TotalMilliseconds / count;
        }
    }
}
