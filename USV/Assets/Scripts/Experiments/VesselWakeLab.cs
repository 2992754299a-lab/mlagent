using UnityEngine;

namespace USV.Simulation
{
    /// <summary>Stage-one fixture. Only this test vessel is reset/held; main-scene dynamics are untouched.</summary>
    [DefaultExecutionOrder(-150), DisallowMultipleComponent]
    public sealed class VesselWakeLab : MonoBehaviour
    {
        public CrestWakeStepper stepper;
        public VesselWakeRig rig;
        public VesselDynamics dynamics;
        public Camera view;
        public Shader previewShader;
        [Range(0.001f, 0.1f)] public float colorRange = 0.01f;
        public bool Paused { get; private set; }
        public bool Lifted { get; private set; }
        private Material previewMaterial;
        private RenderTexture preview;
        private Vector3 initialPosition, savedVelocity, savedAngularVelocity, cameraOffset;
        private Quaternion initialRotation;
        private float warmupUntil;
        private bool warmedUp;

        private void Start()
        {
            if (stepper == null || rig?.body == null || dynamics == null || previewShader == null)
            { Debug.LogError("整艇实验引用不完整 / Incomplete vessel lab", this); enabled = false; return; }
            initialPosition = rig.body.position; initialRotation = rig.body.rotation;
            cameraOffset = view.transform.position - rig.body.position;
            previewMaterial = new Material(previewShader) { hideFlags = HideFlags.HideAndDontSave };
            preview = new RenderTexture(256, 256, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            preview.Create();
            ResetVessel();
        }

        public void Drive(float throttle, float turn)
        {
            if (Paused || Lifted || !warmedUp) return;
            dynamics.SetCommand(throttle, turn);
        }
        public void ResetVessel()
        {
            Paused = Lifted = false; stepper.paused = false;
            dynamics.enabled = true; dynamics.ClearCommand();
            var body = rig.body;
            body.isKinematic = false; body.position = initialPosition; body.rotation = initialRotation;
            body.linearVelocity = body.angularVelocity = Vector3.zero; body.WakeUp();
            rig.emitting = false; warmedUp = false;
            warmupUntil = Time.fixedTime + 5;
            stepper.ResetWaves();
        }
        public void TogglePause()
        {
            if (Lifted) return;
            Paused = !Paused; stepper.paused = Paused;
            if (Paused)
            {
                savedVelocity = rig.body.linearVelocity; savedAngularVelocity = rig.body.angularVelocity;
                // Keep the force coordinator enabled: disabling it clears the saved command.
                // Its existing kinematic guard skips loads while the test vessel is held.
                rig.body.isKinematic = true;
            }
            else
            {
                rig.body.isKinematic = false; rig.body.linearVelocity = savedVelocity;
                rig.body.angularVelocity = savedAngularVelocity;
            }
        }
        public void ToggleLift()
        {
            if (Paused) return;
            Lifted = !Lifted;
            dynamics.ClearCommand();
            rig.body.isKinematic = Lifted;
            rig.body.position += Vector3.up * (Lifted ? 2 : -2);
            if (!Lifted) { rig.body.linearVelocity = rig.body.angularVelocity = Vector3.zero; }
            // No pose-difference velocity: external inputs use Rigidbody point velocity.
            rig.Invalidate();
        }
        private void FixedUpdate()
        {
            if (!warmedUp && !Paused && !Lifted && Time.fixedTime >= warmupUntil)
            {
                stepper.ResetWaves(); rig.emitting = true; warmedUp = true;
            }
        }
        private void LateUpdate()
        {
            if (previewMaterial == null) return;
            var p = rig.body.position;
            view.transform.position = p + cameraOffset;
            view.transform.LookAt(p);
            previewMaterial.SetFloat("_Combined", 1);
            previewMaterial.SetFloat("_HeightRange", colorRange);
            previewMaterial.SetFloat("_MapSize", 12);
            previewMaterial.SetVector("_CenterXZ", new Vector4(p.x, p.z, 0, 0));
            Graphics.Blit(Texture2D.blackTexture, preview, previewMaterial);
        }
        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, Mathf.Max(280, Screen.width * 0.38f), Screen.height - 20), GUI.skin.box);
            GUILayout.Label("整艇尾波 / Vessel Wake — 第一次中间验收");
            GUILayout.Label(warmedUp ? "静水受力；尾波暂不反馈浮力和水阻" : "静水稳定准备中（5秒）；完成后清波");
            GUI.enabled = warmedUp && !Paused && !Lifted;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("前进")) Drive(0.5f, 0);
            if (GUILayout.Button("倒退")) Drive(-0.5f, 0);
            if (GUILayout.Button("停推")) Drive(0, 0);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("左转")) Drive(0.5f, -0.5f);
            if (GUILayout.Button("右转")) Drive(0.5f, 0.5f);
            if (GUILayout.Button(rig.emitting ? "关闭输入" : "开启输入")) rig.emitting = !rig.emitting;
            GUILayout.EndHorizontal();
            GUI.enabled = stepper.Ready;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Paused ? "继续" : "暂停")) TogglePause();
            if (GUILayout.Button(Lifted ? "放回水中" : "完全离水")) ToggleLift();
            if (GUILayout.Button("复位")) ResetVessel();
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            GUILayout.Label(stepper.Status);
            GUILayout.Label($"速度 {rig.body.linearVelocity.magnitude:F2} m/s | 艏摇 {rig.body.angularVelocity.y * Mathf.Rad2Deg:F1} °/s");
            GUILayout.Label($"t={stepper.SnapshotTime:F3}s | 波步={stepper.Steps} | 读回={stepper.Readbacks} ({stepper.ReadbackMilliseconds:F2} ms)");
            GUILayout.Label($"合成波高 {stepper.MinimumHeight * 1000:F2} .. {stepper.MaximumHeight * 1000:F2} mm | 均值 {stepper.MeanHeight * 1000:F3} mm");
            foreach (var point in rig.points)
            {
                var v = point.sample.BodyVelocity - point.sample.WaterVelocity;
                GUILayout.Label($"{point.sphere.name}: |相对速度|={v.magnitude:F2}, 输入={(point.sphere.HasValidInput && point.sphere.CurrentInputWeight != 0 ? "有" : "无")}");
            }
            if (Mathf.Max(Mathf.Abs(stepper.MinimumHeight), Mathf.Abs(stepper.MaximumHeight)) > colorRange)
                GUILayout.Label("颜色已饱和，可增大 Color Range；不代表波高停止增长。");
            float size = Mathf.Min(Screen.width * 0.34f, Mathf.Max(100, Screen.height - 390));
            if (preview != null) GUI.DrawTexture(GUILayoutUtility.GetRect(size, size), preview, ScaleMode.ScaleToFit);
            GUILayout.Label("青色升高 / 橙色降低；地图12m，跟随艇。停推后艇会滑行。");
            GUILayout.EndArea();
        }
        private void OnDisable()
        {
            if (preview != null) { preview.Release(); Destroy(preview); }
            if (previewMaterial != null) Destroy(previewMaterial);
        }
    }
}
