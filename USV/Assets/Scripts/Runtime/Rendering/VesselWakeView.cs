using UnityEngine;

namespace USV.Simulation
{
    /// <summary>Inspection controls and close camera; never invents a second wave displacement.</summary>
    [DefaultExecutionOrder(-200)]
    public sealed class VesselWakeView : MonoBehaviour
    {
        public CrestWakeStepper stepper;
        public VesselDynamics dynamics;
        public Camera view;
        public bool follow = true;
        [InspectorName("简化波形调试着色 / Geometry Debug Shading")]
        public bool observationMaterial = false;
        [InspectorName("显示调试面板 / Show Debug Panel")]
        public bool showDebugPanel = false;
        public Vector3 cameraOffset = new Vector3(2.8f, 1.6f, -3.8f);
        private Material original, instance;
        private float originalStrength;
        private bool quiet;

        private void OnEnable()
        {
            if (!Application.isPlaying || stepper == null || stepper.water == null) return;
            original = stepper.water.Surface.Material;
            instance = new Material(original) { hideFlags = HideFlags.HideAndDontSave };
            instance.SetFloat("_GeometryOnly", observationMaterial ? 1 : 0);
            stepper.water.Surface.Material = instance;
            if (stepper.rig.background is FFTOcean_Script fft) originalStrength = fft.waveStrength;
        }
        private void LateUpdate()
        {
            if (instance != null) instance.SetFloat("_GeometryOnly", observationMaterial ? 1 : 0);
            if (follow && view != null && stepper.rig.body != null)
            {
                var position = stepper.rig.body.position;
                view.transform.position = position + cameraOffset;
                view.transform.LookAt(position + Vector3.up * 0.05f);
            }
        }
        private void Drive(float throttle, float turn)
        { dynamics.inputSource = VesselDynamics.InputSource.Script; dynamics.SetCommand(throttle, turn); }
        private void OnGUI()
        {
            if (!showDebugPanel || stepper == null || dynamics == null) return;
            GUILayout.BeginArea(new Rect(10, 10, 300, 300), GUI.skin.box);
            GUILayout.Label("无人艇 / FFT＋尾波");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("前进")) Drive(0.5f, 0);
            if (GUILayout.Button("倒退")) Drive(-0.5f, 0);
            if (GUILayout.Button("停推")) Drive(0, 0);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("左转")) Drive(0.5f, -0.5f);
            if (GUILayout.Button("右转")) Drive(0.5f, 0.5f);
            GUILayout.EndHorizontal();
            stepper.rig.emitting = GUILayout.Toggle(stepper.rig.emitting, "新增扰动（关闭后旧波继续传播）");
            stepper.wakeEnabled = GUILayout.Toggle(stepper.wakeEnabled, "尾波系统（关闭后恢复原 FFT）");
            observationMaterial = GUILayout.Toggle(observationMaterial, "简化波形调试着色（隐藏海水材质细节）");
            follow = GUILayout.Toggle(follow, "近距离跟随视角");
            if (stepper.rig.background is FFTOcean_Script fft)
            {
                bool next = GUILayout.Toggle(quiet, "静水观察（暂时关闭背景海浪）");
                if (next != quiet) { quiet = next; fft.waveStrength = quiet ? 0 : originalStrength; stepper.ResetWaves(); }
            }
            GUILayout.Label(stepper.Status);
            GUILayout.Label($"波高范围 {stepper.MinimumHeight:F3} .. {stepper.MaximumHeight:F3} m");
            GUILayout.Label($"快照 {stepper.SnapshotTime:F2}s | 读回 {stepper.ReadbackMilliseconds:F2}ms");
            GUILayout.EndArea();
        }
        private void OnDisable()
        {
            if (stepper != null && stepper.rig.background is FFTOcean_Script fft && quiet) fft.waveStrength = originalStrength;
            if (instance != null)
            {
                if (stepper != null && stepper.water != null) stepper.water.Surface.Material = original;
                if (Application.isPlaying) Destroy(instance); else DestroyImmediate(instance);
            }
        }
    }
}
