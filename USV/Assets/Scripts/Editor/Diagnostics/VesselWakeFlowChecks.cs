using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
namespace USV.Simulation.Editor
{
    public static class VesselWakeFlowChecks
    {
        const BindingFlags Hidden=BindingFlags.NonPublic|BindingFlags.Instance;
        static readonly StringBuilder Report=new();
        static int checks;
        static void Check(bool ok,string label)
        { if(!ok) throw new InvalidOperationException(label); checks++; Report.AppendLine("PASS "+label); }
        static void Invoke(object o,string method)=>o.GetType().GetMethod(method,Hidden).Invoke(o,null);
        [MenuItem("USV/视觉流纹 Visual Flow/验证保留链路 Verify Retained Flow")]
        public static void Run()
        {
            if(Application.isPlaying) throw new InvalidOperationException("Editor checks only; no Play.");
            checks=0; Report.Clear();
            try
            {
                var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                var flow=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<VesselWakeFlow>(true)).Single();
                var stepper=flow.stepper; var water=stepper.water;
                Check(stepper.visualFlow==flow && flow.flowEmitter!=null && flow.visualFlowCompute!=null,"flow-only references survive retirement");
                var settings=new SerializedObject(water).FindProperty("_FoamLod").FindPropertyRelative("_Settings").objectReferenceValue;
                Check(!water.FoamLod.Enabled && settings==null,"retired foam module is disabled and settings detached");
                Check(!water.FlowLod.Enabled,"retained direction map does not enable physical Crest Flow");
                Check(!File.Exists("Assets/Scripts/Runtime/Interaction/VesselWakeAppearance.cs")
                    && !File.Exists("Assets/Shaders/CrestInputs/VesselFoamInput.shader")
                    && !File.Exists("Assets/Shaders/CrestInputs/WaveCrestFoamInput.shader")
                    && !File.Exists("Assets/Settings/Rendering/VesselWake_Foam.asset"),"retired generators and settings are absent from Assets");
                Check(!File.ReadAllText("Assets/Shaders/Water/BoatAttackCrest.hlsl").Contains("USVSurfaceFoam"),"water shading has no retired foam overlay");
                Check(scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Transform>(true))
                    .All(t=>GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject)==0),"Main has no missing MonoScripts");
                var sample=new WaveHarmonic.Crest.SphereWaterInteraction.ExternalInputSample
                {Position=new Vector3(0,-0.1f,0),BodyVelocity=Vector3.forward*2};
                float Weight(WaveHarmonic.Crest.SphereWaterInteraction.ExternalInputSample s)=>VesselWakeFlow.EvaluateInput(s,0,0.2f,0.15f,2,Vector3.forward);
                Check(Mathf.Abs(Weight(sample)-2.775f)<1e-5f,"retained flow input keeps the existing wet-motion weighting");
                var test=sample;test.Position.y=1;Check(Weight(test)==0,"airborne flow input stops");
                test=sample;test.BodyVelocity=Vector3.back;Check(Weight(test)==0,"reverse input retains previous gating");
                test=sample;test.BodyVelocity.x=float.NaN;Check(Weight(test)==0,"non-finite flow input is rejected");
                VerifyFlow(flow.visualFlowCompute);
                Invoke(flow,"Initialize");
                try { Check(flow.Initialized,"flow initializes without any foam simulation or renderer inputs"); }
                finally { Invoke(flow,"OnDisable"); }
                BoatAttackAppearanceEditor.VerifyShaders();
                Invoke(stepper.fftDisplay,"OnDisable");Invoke(stepper.fftDisplay,"OnEnable");water.enabled=true;
                stepper.visualFlow=null;
                try { VesselWakeIntegrationChecks.Run(); }
                finally
                {
                    stepper.visualFlow=flow;EditorUtility.SetDirty(stepper);
                    UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
                    UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
                }
                Check(File.ReadAllText("Logs/WakeIntegrationVerification.txt").StartsWith("PASSED"),"existing combined-water regression passes with foam retired");
                File.WriteAllText("Logs/FlowRetentionVerification.txt",$"PASSED {checks} Editor/GPU checks. No new foam installed; no Play acceptance.\n"+Report);
                Debug.Log($"泡沫移除与流纹保留检查通过 {checks} 项；新泡沫方案待实现。");
            }
            catch(Exception error)
            { File.WriteAllText("Logs/FlowRetentionVerification.txt","FAILED\n"+Report+error);throw; }
        }
        static RenderTexture NewRT()
        {
            var rt=new RenderTexture(64,64,0,RenderTextureFormat.ARGBFloat)
            {enableRandomWrite=true,filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            rt.Create(); var old=RenderTexture.active;RenderTexture.active=rt;GL.Clear(false,true,Color.clear);RenderTexture.active=old;return rt;
        }
        static Color[] Read(RenderTexture rt)
        {
            var old=RenderTexture.active;var cpu=new Texture2D(64,64,TextureFormat.RGBAFloat,false,true);
            try { RenderTexture.active=rt;cpu.ReadPixels(new Rect(0,0,64,64),0,0);cpu.Apply();return cpu.GetPixels(); }
            finally {RenderTexture.active=old;UnityEngine.Object.DestroyImmediate(cpu);}
        }
        static void VerifyFlow(ComputeShader source)
        {
            var cs=UnityEngine.Object.Instantiate(source);var a=NewRT();var b=NewRT();
            void Step(float origin,float previous,float rate,float dt)
            {
                cs.SetVector("_Region",new Vector4(origin,0,1f/16,16));
                cs.SetVector("_PreviousRegion",new Vector4(previous,0,1f/16,16));
                cs.SetVector("_Segment",new Vector4(0,-1,0,1));cs.SetVector("_Velocity",new Vector4(1.5f,0,0,0));
                cs.SetFloat("_Radius",0.8f);cs.SetFloat("_Rate",rate);cs.SetFloat("_Delta",dt);cs.SetFloat("_Lifetime",2.5f);
                cs.SetTexture(0,"_Source",a);cs.SetTexture(0,"_Target",b);cs.Dispatch(0,8,8,1);(a,b)=(b,a);
            }
            try
            {
                Step(0,0,2,0.02f);var injected=Read(a)[32*64+32];
                Check(injected.b>0&&Mathf.Abs(injected.r/injected.b-1.5f)<1e-4f,"GPU direction field stores weighted visual velocity");
                Step(0,0,0,0.25f);var decayed=Read(a)[32*64+32];
                Check(Mathf.Abs(decayed.b-injected.b*Mathf.Exp(-0.25f/2.5f))<1e-5f,"retained flow history decays after input stops");
                Step(1,0,0,0);Check(Mathf.Abs(Read(a)[32*64+28].b-decayed.b)<1e-5f,"region movement preserves world-space flow history");
                Step(1000,1,0,0);Check(Read(a).All(c=>c.b==0),"non-overlapping region clears stale history");
            }
            finally {a.Release();b.Release();UnityEngine.Object.DestroyImmediate(a);UnityEngine.Object.DestroyImmediate(b);UnityEngine.Object.DestroyImmediate(cs);}
        }
    }
}
