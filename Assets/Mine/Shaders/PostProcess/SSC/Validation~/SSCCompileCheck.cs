using System;
using UnityEditor;
using UnityEngine;
public class Script
{
    public static object Main()
    {
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Mine/Shaders/PostProcess/SSC/SSC.shader");
        if (shader == null) throw new Exception("SSC.shader missing");
        string[] passes = { "SSC", "Composite", "Columns", "Height X", "Height Z" };
        if (shader.passCount != passes.Length) throw new Exception("Expected five SSC passes");
        var results = new System.Collections.Generic.List<string>();
        ShaderUtil.ClearShaderMessages(shader);
        var material = new Material(shader);
        try
        {
            if (!material.HasProperty("_Count") || !material.HasProperty("_TextureTaps")
                || !material.HasProperty("_EdgeErosion") || !material.HasProperty("_FourPointShadow"))
                throw new Exception("SSC volume controls are missing");
            for (int pass = 0; pass < shader.passCount; pass++)
            {
                if (material.FindPass(passes[pass]) != pass) throw new Exception("Unexpected pass: " + passes[pass]);
                ShaderUtil.CompilePass(material, pass, true);
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(material); }
        var messages = ShaderUtil.GetShaderMessages(shader);
        results.Add("passes=" + shader.passCount + " messages=" + messages.Length);
        foreach (var message in messages)
        {
            if (message.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                throw new Exception(message.message);
            results.Add(message.severity + ": " + message.message);
        }
        return results;
    }
}
