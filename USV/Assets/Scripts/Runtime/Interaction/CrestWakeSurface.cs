using UnityEngine;

namespace USV.Simulation
{
    /// <summary>Prepared FFT + final Crest height/slope. Dynamic velocity is a small-wave vertical approximation.</summary>
    [DisallowMultipleComponent]
    public sealed class CrestWakeSurface : StillWaterSurface
    {
        public FFTOcean_Script background;
        public CrestWakeStepper stepper;
        public bool UsingWake { get; private set; }
        public override bool SupportsColumnSampleReuse => true;
        public override float QueryTime => preparedTime;
        public string Status { get; private set; } = "等待准备 / Waiting for preparation";
        private float preparedTime = float.NaN;
        private bool valid;

        public override bool PrepareSurfaceData(float time)
        {
            valid = UsingWake = false;
            if (!isActiveAndEnabled || background == null || stepper == null || !background.PrepareSurfaceData(time))
            { SurfaceDataError = "背景 FFT 不可用 / Background FFT unavailable"; return false; }
            density = background.density;
            bool ready = stepper.Advance(time);
            if (!ready && (stepper.HasStarted || stepper.Faulted))
            { SurfaceDataError = stepper.Status; return false; }
            // Startup only: current FFT remains valid while Crest's native Start completes.
            // No old dynamic snapshot is relabelled as the current physical step.
            UsingWake = ready && stepper.wakeEnabled;
            preparedTime = time; valid = true; SurfaceDataError = "";
            Status = UsingWake ? "同源 FFT＋尾波高度/法线；动态竖直水速近似" : ready ? "尾波关闭：原 FFT" : "初始化中：当前步 FFT，无尾波";
            return true;
        }

        public override bool TrySample(Vector3 position, float time, out WaterSample sample)
        {
            sample = default;
            if (!valid || !isActiveAndEnabled || time != preparedTime) return false;
            if (!UsingWake) return background.TrySample(position, time, out sample);
            if (!background.TrySampleVelocity(position, time, out var velocity)) return false;
            if (!stepper.TrySampleCombined(position, time, out float height, out var normal, out float vertical)) return false;
            velocity.y += vertical;
            sample = new WaterSample(height, velocity, normal);
            return true;
        }
        public override WaterSample Sample(Vector3 position, float time) => TrySample(position, time, out var sample)
            ? sample : throw new System.InvalidOperationException("组合水面快照无效或越界 / Composite snapshot invalid or outside coverage");
        public override float GetHeight(Vector3 position) => Sample(position, QueryTime).Height;
        public override Vector3 GetVelocity(Vector3 position) => Sample(position, QueryTime).Velocity;
        private void OnDisable() { valid = UsingWake = false; preparedTime = float.NaN; }
    }
}
