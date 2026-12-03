using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using WaveHarmonic.Crest;

namespace USV.Simulation.Editor
{
    public static partial class BoatAttackAppearanceEditor
    {
        [MenuItem("USV/Boat Attack 外观/2 几何验收 Geometry Only")]
        public static void GeometryOnly() => SetGeometryOnly(true);
        [MenuItem("USV/Boat Attack 外观/3 完整外观 Full Appearance")]
        public static void FullAppearance() => SetGeometryOnly(false);

        private static void SetGeometryOnly(bool value)
        {
            var material = WaterMaterial();
            Undo.RecordObject(material, "Set water acceptance view");
            material.SetFloat("_GeometryOnly", value ? 1 : 0);
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);
            SceneView.RepaintAll();
        }

        [MenuItem("USV/Boat Attack 外观/验证 Shader Verify Shaders")]
        public static void VerifyShaders()
        {
            var report = new System.Text.StringBuilder();
            bool failed = false;
            foreach (var path in new[] { ShaderPath, "Assets/Shaders/Sky/BoatAttackSky.shader" })
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                if (shader == null) { failed = true; report.AppendLine("MISSING " + path); continue; }
                ShaderUtil.ClearShaderMessages(shader);
                if (path == ShaderPath)
                {
                    bool supportsForwardPlus = shader.keywordSpace.keywords.Any(k => k.name == "_CLUSTER_LIGHT_LOOP");
                    report.AppendLine("Forward+ variant declared=" + supportsForwardPlus);
                    failed |= !supportsForwardPlus;
                }
                var material = new Material(shader);
                try
                {
                    string[][] variants = path == ShaderPath ? new[]
                    {
                        new[] { "_SURFACE_TYPE_TRANSPARENT" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "INSTANCING_ON" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_MAIN_LIGHT_SHADOWS", "_SHADOWS_SOFT_MEDIUM" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_CLUSTER_LIGHT_LOOP" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_CLUSTER_LIGHT_LOOP", "INSTANCING_ON" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_CLUSTER_LIGHT_LOOP", "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_ATLAS" },
                        new[] { "_SURFACE_TYPE_TRANSPARENT", "_CLUSTER_LIGHT_LOOP", "INSTANCING_ON", "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_BOX_PROJECTION", "_REFLECTION_PROBE_ATLAS", "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT_MEDIUM" }
                    } : new[] { new[] { "_SUNDISK_HIGH_QUALITY" } };
                    foreach (var keywords in variants)
                    {
                        material.shaderKeywords = keywords;
                        material.enableInstancing = keywords.Contains("INSTANCING_ON");
                        for (int pass = 0; pass < material.passCount; pass++)
                            ShaderUtil.CompilePass(material, pass, true);
                    }
                    foreach (var message in ShaderUtil.GetShaderMessages(shader))
                    {
                        report.AppendLine($"{message.severity}: {message.file}:{message.line}: {message.message}");
                        failed |= message.severity.ToString() == "Error";
                    }
                    report.AppendLine($"{path}: passes={material.passCount}; variants={variants.Length}; supported={shader.isSupported}");
                    failed |= !shader.isSupported;
                }
                finally { UnityEngine.Object.DestroyImmediate(material); }
            }
            string output = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/BoatAttackShaderVerification.txt"));
            File.WriteAllText(output, (failed ? "FAILED\n" : "PASSED\n") + report);
            if (failed) throw new InvalidOperationException("Boat Attack Shader 编译失败，详见 " + output + "\n" + report);
            Debug.Log("Boat Attack Shader 静态编译通过；运行验收尚未执行。\n" + report);
        }
    }
}
