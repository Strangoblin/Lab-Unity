using System;
using System.IO;
using UnityEditor;
using UnityEngine;

// 真实列场三遍 + SSC_Sample 垂直切片。同密度大小两团应有相同峰位、不同高度。
public class Script
{
    const int Size = 128;
    const int Rows = 201;
    const string Probe = @"
    float4 Frag_ColumnProbe(Varyings input) : SV_Target
    {
        float y = round((input.texcoord.y - 0.5) * 201.0) * 0.1;
        float3 size = _CloudParamB.xyz;
        float3 p = float3((input.texcoord.x - 0.5) * size.x, y, 0);
        VolumeSample s = SSC_Sample(p, size, SSC_Shape(false), 4, false);
        float4 c = SAMPLE_TEXTURE2D_LOD(_SSCColumns, sampler_LinearClamp, float2(input.texcoord.x, 0.5), 0);
        return float4(s.density, y, c.b, c.a);
    }
    ENDHLSL";

    public static object Main()
    {
        string source = File.ReadAllText("Assets/Mine/Shaders/PostProcess/SSC/SSC.shader")
            .Replace("Shader \"PostProcess/SSC\"", "Shader \"Hidden/SSC/ColumnCheck\"");
        int end = source.IndexOf("ENDHLSL", StringComparison.Ordinal);
        source = source.Remove(end, 7).Insert(end, Probe).Replace("#pragma fragment Frag_SSC", "#pragma fragment Frag_ColumnProbe");
        var shader = ShaderUtil.CreateShaderAsset(source);
        var material = new Material(shader);
        var map = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
        var read = new Texture2D(Size, Rows, TextureFormat.RGBAFloat, false, true);
        var previous = RenderTexture.active;
        var a = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var b = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var slice = RenderTexture.GetTemporary(Size, Rows, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
        try
        {
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                bool filled = Mathf.Abs(y - 63.5f) < 2 && Mathf.Abs(x - 31.5f) < 2
                    || Mathf.Abs(y - 63.5f) < 16 && Mathf.Abs(x - 95.5f) < 16;
                map.SetPixel(x, y, filled ? Color.white : Color.black);
            }
            map.Apply();
            material.SetVector("_BlitScaleBias", new Vector4(1,1,0,0));
            material.SetTexture("_MainTex2D", map);
            material.SetTexture("_Layer2Tex", Texture2D.whiteTexture);
            material.SetInteger("_TextureTaps", 1);
            material.SetVector("_Scroll1A", new Vector4(.5f,.5f,0,0));
            material.SetVector("_CloudParamA", new Vector4(4,0,0,60));
            material.SetVector("_CloudParamB", new Vector4(64,20,64,.5f));
            material.SetVector("_Cloud2ParamB", new Vector4(64,6,64,.5f));
            material.SetFloat("_CloudMiddle", .2f);
            material.SetFloat("_CloudThreshold", .2f);
            material.SetFloat("_Cloud2Enabled", 1);
            void Draw(int pass, RenderTexture target)
            {
                ShaderUtil.CompilePass(material, pass, true);
                RenderTexture.active = target;
                if (!material.SetPass(pass)) throw new Exception("SSC pass " + pass);
                Graphics.DrawProceduralNow(MeshTopology.Triangles, 3);
            }
            void Capture(float smoothing)
            {
                material.SetFloat("_HeightSmoothing", smoothing);
                Draw(2, a);
                material.SetTexture("_BlitTexture", a);
                Draw(3, b);
                material.SetTexture("_BlitTexture", b);
                Draw(4, a);
                material.SetTexture("_SSCColumns", a);
                Draw(0, slice);
                read.ReadPixels(new Rect(0,0,Size,Rows), 0,0);
            }
            float Height(int x)
            {
                Color peak = Color.clear;
                int count = 0;
                for (int i = 0; i < Rows; i++)
                {
                    Color sample = read.GetPixel(x,i);
                    if (sample.r > peak.r) peak = sample;
                    if (sample.r > 0) count++;
                }
                if (!(peak.r > .99f && Mathf.Abs(peak.g + 6) < .01f && Mathf.Abs(peak.a - 6) < .01f
                    && Mathf.Abs(count * .1f - peak.b) < .12f))
                    throw new Exception($"Column {x}: peak {peak}, occupied rows {count}");
                return peak.b;
            }
            Capture(1f);
            float small = Height(32), large = Height(96);
            if (!(small > 0 && small < large && large <= 15.01f && read.GetPixel(64,100).r == 0))
                throw new Exception("Unexpected heights or spill into empty columns");
            Capture(0.5f);
            float medium = Height(32);
            Capture(0f);
            float raw = Height(32);
            if (!(small < medium && medium < raw && Mathf.Abs(raw - Height(96)) < .01f))
                throw new Exception($"Unexpected smoothing response: {small}, {medium}, {raw}");
            return $"Peak Y=54 m, small at 0/0.5/1={raw:F2}/{medium:F2}/{small:F2} m, large={large:F2} m, layer 2 clamped to 6 m";
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(a);
            RenderTexture.ReleaseTemporary(b);
            RenderTexture.ReleaseTemporary(slice);
            UnityEngine.Object.DestroyImmediate(read);
            UnityEngine.Object.DestroyImmediate(map);
            UnityEngine.Object.DestroyImmediate(material);
            UnityEngine.Object.DestroyImmediate(shader);
        }
    }
}
