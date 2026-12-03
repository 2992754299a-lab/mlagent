using System;
using UnityEngine;
using UnityEngine.Serialization;
using Unity.Profiling;
using WaveHarmonic.Crest;

namespace USV.Simulation
{
    /// <summary>Retained visual direction history only. No foam generation, water
    /// queries, wave advancement or vessel loads. Receives the prepared rig frame.</summary>
    [DisallowMultipleComponent]
    public sealed class VesselWakeFlow : MonoBehaviour
    {
        public CrestWakeStepper stepper;
        public ComputeShader visualFlowCompute;
        [Min(0)] public int sternPoint;
        [FormerlySerializedAs("sternEmitter")] public Transform flowEmitter;
        [FormerlySerializedAs("sternContactHalfHeight"), Min(0.025f)] public float contactHalfHeight=0.2f;
        [InspectorName("新增视觉流纹 / Emit Detail Flow")] public bool emitting=true;
        [InspectorName("显示局部流纹 / Show Detail Flow")] public bool showFlow=true;
        [Min(0.01f)] public float width=0.6f;
        [Min(0)] public float footprintLength=0.6f;
        [Min(0)] public float minimumSpeed=0.15f;
        [FormerlySerializedAs("foamRate"), Min(0)] public float inputRate=2f;
        [Min(0)] public float flowSpeedScale=0.3f;
        [Min(0.1f)] public float flowLifetime=2.5f;
        [Min(8)] public float flowArea=16f;
        public bool Initialized=>compute!=null && flowA!=null && flowB!=null;
        public float InputWeight { get; private set; }
        public string Status { get; private set; }="等待物理步 / Waiting for physics step";
        const int Resolution=256;
        ComputeShader compute;
        RenderTexture flowA,flowB;
        HullBuoyancy hull;
        Vector2 previousPosition,previousOrigin;
        float previousArea,lastTime=float.NaN;
        bool continuous,failed;
        static readonly ProfilerMarker UpdateMarker=new("USV.Wake.VisualFlow");

        void OnEnable() { failed=false; continuous=false; lastTime=float.NaN; }
        void Initialize()
        {
            if(stepper==null || stepper.rig==null || stepper.rig.body==null || stepper.water==null
                || flowEmitter==null || visualFlowCompute==null)
                throw new InvalidOperationException("视觉流纹引用不完整 / Missing visual-flow references.");
            hull=stepper.rig.body.GetComponent<HullBuoyancy>();
            compute=Instantiate(visualFlowCompute); compute.hideFlags=HideFlags.HideAndDontSave;
            flowA=NewTexture("Visual wake flow A"); flowB=NewTexture("Visual wake flow B");
            previousOrigin=SnappedOrigin(stepper.rig.body.position); previousArea=Mathf.Max(8,flowArea);
        }
        public void Prepare(float time,float dt)
        {
            if(!isActiveAndEnabled || failed || time==lastTime) return;
            try
            {
                using(UpdateMarker.Auto())
                {
                    if(!Initialized) Initialize();
                    lastTime=time; InputWeight=0;
                    var rig=stepper.rig;
                    Vector2 position=Vector2.zero,velocity=Vector2.zero;
                    if(emitting && stepper.wakeEnabled && stepper.EmissionReady && hull!=null
                        && hull.SubmergedVolume>0 && rig.TryGetInput(sternPoint,out var sample))
                    {
                        var local=rig.body.transform.InverseTransformPoint(flowEmitter.position);
                        var localForward=rig.body.transform.InverseTransformDirection(flowEmitter.forward);
                        sample.Position=rig.body.position+rig.body.rotation*Vector3.Scale(local,rig.body.transform.lossyScale);
                        sample.BodyVelocity=rig.body.GetPointVelocity(sample.Position);
                        InputWeight=EvaluateInput(sample,stepper.water.SeaLevel,contactHalfHeight,
                            minimumSpeed,inputRate,rig.body.rotation*localForward);
                        position=new Vector2(sample.Position.x,sample.Position.z);
                        var relative=sample.BodyVelocity-sample.WaterVelocity;
                        velocity=new Vector2(relative.x,relative.z);
                    }
                    var direction=velocity.sqrMagnitude>1e-6f ? velocity.normalized : Vector2.zero;
                    var start=continuous && Vector2.Distance(position,previousPosition)<2 ? previousPosition : position;
                    start-=direction*Mathf.Max(0,footprintLength);
                    UpdateFlow(start,position,-Vector2.ClampMagnitude(velocity,4)*Mathf.Max(0,flowSpeedScale),
                        Mathf.Max(0.025f,width*0.5f),time,dt);
                    previousPosition=position; continuous=InputWeight>0;
                    Status=continuous ? "仅视觉流纹 / Visual detail flow only" : "旧流纹衰减中 / Existing flow fading";
                }
            }
            catch(Exception error)
            {
                failed=true; InputWeight=0; Status=error.Message;
                Shader.SetGlobalFloat("_USVWakeVisualEnabled",0);
                Debug.LogError("视觉流纹停止，物理尾波保持原配置 / Visual flow stopped: "+error.Message,this);
            }
        }
        public static float EvaluateInput(SphereWaterInteraction.ExternalInputSample sample,float seaLevel,
            float halfHeight,float threshold,float rate,Vector3 forward)
        {
            if(!Finite(sample.Position)||!Finite(sample.BodyVelocity)||!Finite(sample.WaterVelocity)
                ||!Finite(sample.Displacement)||!Finite(forward)||!Finite(seaLevel)||!Finite(halfHeight)
                ||halfHeight<=0||!Finite(threshold)||!Finite(rate)) return 0;
            var relative=sample.BodyVelocity-sample.WaterVelocity;
            Vector2 velocity=new(relative.x,relative.z),direction=new(forward.x,forward.z);
            if(direction.sqrMagnitude<1e-6f) return 0;
            float speed=velocity.magnitude;
            float wet=Mathf.Clamp01((seaLevel+sample.Displacement.y-sample.Position.y+halfHeight)/(2*halfHeight));
            float aft=Mathf.Clamp01(Vector2.Dot(velocity,direction.normalized)/Mathf.Max(speed,0.001f));
            return Mathf.Max(0,rate)*Mathf.Clamp(speed-Mathf.Max(0,threshold),0,3)*wet*aft;
        }
        static RenderTexture NewTexture(string label)
        {
            var rt=new RenderTexture(Resolution,Resolution,0,RenderTextureFormat.ARGBHalf)
            { name=label,enableRandomWrite=true,wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear,hideFlags=HideFlags.HideAndDontSave };
            if(!rt.Create()) { Release(rt); throw new InvalidOperationException("Visual-flow texture allocation failed."); }
            Clear(rt); return rt;
        }
        Vector2 SnappedOrigin(Vector3 position)
        {
            float cell=Mathf.Max(8,flowArea)/Resolution;
            return new Vector2(Mathf.Round(position.x/cell)*cell,Mathf.Round(position.z/cell)*cell);
        }
        void UpdateFlow(Vector2 start,Vector2 end,Vector2 velocity,float radius,float time,float dt)
        {
            var origin=SnappedOrigin(stepper.rig.body.position); float area=Mathf.Max(8,flowArea);
            compute.SetVector("_Region",new Vector4(origin.x,origin.y,1/area,area));
            compute.SetVector("_PreviousRegion",new Vector4(previousOrigin.x,previousOrigin.y,1/previousArea,previousArea));
            compute.SetVector("_Segment",new Vector4(start.x,start.y,end.x,end.y));
            compute.SetVector("_Velocity",new Vector4(velocity.x,velocity.y,0,0));
            compute.SetFloat("_Radius",radius); compute.SetFloat("_Rate",InputWeight);
            compute.SetFloat("_Delta",Mathf.Max(0,dt)); compute.SetFloat("_Lifetime",Mathf.Max(0.1f,flowLifetime));
            compute.SetTexture(0,"_Source",flowA); compute.SetTexture(0,"_Target",flowB);
            compute.Dispatch(0,Resolution/8,Resolution/8,1);
            (flowA,flowB)=(flowB,flowA); previousOrigin=origin; previousArea=area;
            Shader.SetGlobalTexture("_USVWakeFlowTexture",flowA);
            Shader.SetGlobalVector("_USVWakeFlowRegion",new Vector4(origin.x,origin.y,1/area,area));
            Shader.SetGlobalFloat("_USVWakeVisualTime",time); Shader.SetGlobalFloat("_USVWakeVisualEnabled",1);
            BindVisibility();
        }
        void LateUpdate() { if(Initialized && !failed) BindVisibility(); }
        void BindVisibility()=>Shader.SetGlobalFloat("_USVWakeFlowVisible",showFlow ? 1 : 0);
        public void ResetHistory()
        {
            continuous=false; lastTime=float.NaN; InputWeight=0;
            if(flowA!=null) Clear(flowA); if(flowB!=null) Clear(flowB);
        }
        void OnDisable()
        {
            Shader.SetGlobalFloat("_USVWakeVisualEnabled",0);
            Shader.SetGlobalTexture("_USVWakeFlowTexture",Texture2D.blackTexture);
            Release(compute);
            foreach(var rt in new[]{flowA,flowB}) if(rt!=null) { rt.Release(); Release(rt); }
            compute=null; flowA=flowB=null;
        }
        static void Clear(RenderTexture rt)
        { var old=RenderTexture.active; RenderTexture.active=rt; GL.Clear(false,true,Color.clear); RenderTexture.active=old; }
        static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
        static bool Finite(Vector3 value)=>Finite(value.x)&&Finite(value.y)&&Finite(value.z);
        static void Release(UnityEngine.Object item)
        { if(item!=null) { if(Application.isPlaying) Destroy(item); else DestroyImmediate(item); } }
    }
}
