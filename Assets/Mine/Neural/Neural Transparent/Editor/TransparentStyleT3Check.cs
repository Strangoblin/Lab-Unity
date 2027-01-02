using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Lab.NeuralTransparent
{
    /// <summary>Verify T3 three-layer orthogonal artistic controls (PBRToon normal compression, component isolation, geometry zero-drift).</summary>
    public static class TransparentStyleT3Check
    {
        const string Root = ThinFilmT10Check.Root;
        const string Folder = Root + "/Offline~/results/T3/gpu";
        const string MomentAssetPath = Root + "/Runtime/T2PresetMoments.asset";
        const string MatAssetPath = Root + "/Runtime/StyleTransparentT3.mat";
        const int SweepW = 128;
        const int SweepH = 64;
        const int SceneSize = 256;

        struct PresetSpec
        {
            public int index;
            public float rough, n2, disp, d, n1, sigma, scatter, tir, var;
            public Vector3 abs;
        }

        // Three representative transparent archetypes spanning film, crystal/dispersion/TIR, and volumetric ice
        static readonly PresetSpec[] TestPresets =
        {
            new PresetSpec { index = 5, rough = 0.16f, n2 = 1.85f, disp = 0.060f, d = 340.0f, n1 = 2.12f, sigma = 6.0f,  abs = new Vector3(0.16f, 0.42f, 0.12f), scatter = 0.10f, tir = 0.78f, var = 0.25f }, // Coated Crystal
            new PresetSpec { index = 4, rough = 0.34f, n2 = 1.31f, disp = 0.012f, d = 0.0f,   n1 = 1.31f, sigma = 0.0f,  abs = new Vector3(0.38f, 0.11f, 0.04f), scatter = 1.65f, tir = 0.25f, var = 0.00f }, // Cloudy Ice
            new PresetSpec { index = 3, rough = 0.12f, n2 = 1.78f, disp = 0.055f, d = 0.0f,   n1 = 1.78f, sigma = 0.0f,  abs = new Vector3(0.42f, 1.55f, 0.20f), scatter = 0.06f, tir = 0.82f, var = 0.00f }, // Amethyst Crystal
        };

        [MenuItem("Tools/Neural Transparent/Check T3")]
        public static void Run()
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/UnifiedTransparentT3.shader");
            var momentTex = AssetDatabase.LoadAssetAtPath<Texture2D>(MomentAssetPath);
            if (!shader || !shader.isSupported || !momentTex)
                throw new InvalidOperationException("T3 shader or T2PresetMoments.asset unavailable");

            var sample = AssetDatabase.LoadAssetAtPath<Material>(MatAssetPath);
            if (!sample)
            {
                sample = new Material(shader);
                ApplyPreset(sample, TestPresets[0], useVar: true);
                ApplyStyleState(sample, 9); // Default sample material shows stylized PBRToon Coated Crystal
                sample.SetTexture("_MomentTable", momentTex);
                sample.SetFloat("_UseMomentCache", 1);
                sample.EnableKeyword("_T2_MOMENT_CACHE");
                AssetDatabase.CreateAsset(sample, MatAssetPath);
                AssetDatabase.SaveAssets();
            }

            var mat = new Material(sample);
            mat.SetTexture("_MomentTable", momentTex);
            mat.SetFloat("_UseMomentCache", 1);
            mat.EnableKeyword("_T2_MOMENT_CACHE");

            var previous = RenderTexture.active;
            var sweepRt = RenderTexture.GetTemporary(SweepW, SweepH, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var sweepPx = new Texture2D(SweepW, SweepH, TextureFormat.RGBAFloat, false, true);
            Directory.CreateDirectory(Folder);

            try
            {
                int passFwd = mat.FindPass("Forward");
                int passDepth = mat.FindPass("DepthOnly");
                int passNorm = mat.FindPass("DepthNormals");
                if (passFwd < 0 || passDepth < 0 || passNorm < 0)
                    throw new InvalidOperationException("T3 shader missing Forward/DepthOnly/DepthNormals passes");

                foreach (bool cached in new[] { false, true })
                {
                    if (cached) mat.EnableKeyword("_T2_MOMENT_CACHE");
                    else mat.DisableKeyword("_T2_MOMENT_CACHE");
                    ShaderUtil.CompilePass(mat, passFwd, true);
                    ShaderUtil.CompilePass(mat, passDepth, true);
                    ShaderUtil.CompilePass(mat, passNorm, true);
                }
                ThinFilmT10Check.CheckShader(shader);

                mat.EnableKeyword("_T2_MOMENT_CACHE");
                mat.SetFloat("_UseMomentCache", 1);

                // 1. 10-State x 3-Preset x 5-Component UV Isolation Sweeps
                mat.SetFloat("_Sweep", 1);
                mat.SetFloat("_SweepAzimuth", 0.5f);
                mat.SetFloat("_DirectWeight", 1.0f);
                mat.SetFloat("_EnvWeight", 0.0f);
                mat.SetFloat("_RefractionStrength", 0.095f);
                mat.SetFloat("_DispersionStrength", 0.34f);

                using (var stream = File.Create(Path.Combine(Folder, "isolation.bin")))
                {
                    foreach (var p in TestPresets)
                    {
                        ApplyPreset(mat, p, useVar: false);
                        for (int state = 0; state < 10; state++)
                        {
                            ApplyStyleState(mat, state);
                            for (int comp = 0; comp < 5; comp++)
                            {
                                mat.SetFloat("_ViewComponent", comp);
                                RenderTexture.active = sweepRt;
                                GL.Clear(true, true, Color.clear);
                                Graphics.Blit(Texture2D.whiteTexture, sweepRt, mat, passFwd);
                                RenderTexture.active = sweepRt;
                                sweepPx.ReadPixels(new Rect(0, 0, SweepW, SweepH), 0, 0, false);
                                var data = sweepPx.GetRawTextureData();
                                stream.Write(data, 0, data.Length);
                            }
                        }
                    }
                }

                // 2. 3D Visual Style Showcase & Depth/Normal Zero-Drift Verification
                CaptureVisualAndGeometry(mat, passDepth, passNorm);
                ThinFilmT10Check.CheckShader(shader);

                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Path.Combine(Folder, "device.txt"), device);
                Debug.Log($"T3 orthogonal artistic control check complete on {device}");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(sweepRt);
                UnityEngine.Object.DestroyImmediate(sweepPx);
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        static void ApplyPreset(Material m, PresetSpec p, bool useVar)
        {
            m.SetFloat("_Preset", p.index);
            m.SetFloat("_Roughness", p.rough);
            m.SetFloat("_BulkIOR", p.n2);
            m.SetFloat("_Dispersion", p.disp);
            m.SetFloat("_FilmThicknessNm", p.d);
            m.SetFloat("_ThicknessVariation", useVar ? p.var : 0.0f);
            m.SetFloat("_FilmIOR", p.n1);
            m.SetFloat("_FilmSigmaNm", p.sigma);
            m.SetVector("_BodyAbsorption", new Vector4(p.abs.x, p.abs.y, p.abs.z, 0));
            m.SetFloat("_ScatterTau", p.scatter);
            m.SetFloat("_TirFactor", p.tir);
        }

        public static void ApplyStyleState(Material m, int state)
        {
            // Reset to exact neutral first
            m.SetFloat("_BodyFrontSharpness", 0.0f);
            m.SetFloat("_BodyBackSharpness", 0.0f);
            m.SetVector("_BodyNormalSlope", Vector4.zero);
            m.SetFloat("_PeakWidth", 1.0f);
            m.SetFloat("_NormalizePeak", 1.0f);
            m.SetFloat("_PeakAniso", 0.0f);
            m.SetFloat("_PeakRotation", 0.0f);
            m.SetFloat("_ReflHueShift", 0.0f);
            m.SetFloat("_RefractScaleArt", 1.0f);
            m.SetFloat("_DispersionScaleArt", 1.0f);
            m.SetFloat("_TransBlurScale", 1.0f);
            m.SetVector("_ComponentGain", Vector4.one);
            m.SetColor("_ReflTint", Color.white);
            m.SetColor("_BgTransTint", Color.white);
            m.SetColor("_InternalTint", Color.white);
            m.SetFloat("_RimIntensity", 0.0f);
            m.SetFloat("_RimPower", 3.5f);

            switch (state)
            {
                case 0: break; // Neutral
                case 1: m.SetFloat("_BodyFrontSharpness", 0.88f); break;
                case 2: m.SetFloat("_BodyBackSharpness", 0.85f); break;
                case 3: m.SetVector("_BodyNormalSlope", new Vector4(0.45f, -0.30f, 0, 0)); break;
                case 4: m.SetFloat("_PeakWidth", 1.80f); break;
                case 5: m.SetFloat("_PeakAniso", 0.60f); m.SetFloat("_PeakRotation", 60.0f); break;
                case 6: m.SetFloat("_RefractScaleArt", 2.00f); break;
                case 7: m.SetFloat("_DispersionScaleArt", 2.50f); break;
                case 8: m.SetFloat("_ReflHueShift", 120.0f); break;
                case 9: // Stylized PBRToon Combo
                    m.SetFloat("_BodyFrontSharpness", 0.82f);
                    m.SetFloat("_BodyBackSharpness", 0.72f);
                    m.SetVector("_BodyNormalSlope", new Vector4(0.25f, 0.15f, 0, 0));
                    m.SetFloat("_PeakWidth", 1.25f);
                    m.SetFloat("_DispersionScaleArt", 2.00f);
                    m.SetFloat("_RimIntensity", 0.45f);
                    break;
            }
        }

        static Texture2D BuildStudioBackdrop(int size = 256)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = y / (float)size;
                for (int x = 0; x < size; x++)
                {
                    bool odd = ((x / 16) + (y / 16)) % 2 == 1;
                    float g = odd ? 0.84f : 0.14f;
                    bool stripe = (x % 64) < 3 || (y % 64) < 3;
                    px[y * size + x] = stripe
                        ? new Color(0.95f, 0.92f, 0.84f, 1.0f)
                        : new Color(g * (0.94f + 0.10f * v), g * 0.98f, g * (1.06f - 0.10f * v), 1.0f);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            return tex;
        }

        static void CaptureVisualAndGeometry(Material mat, int passDepth, int passNorm)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var bgTex = BuildStudioBackdrop(256);
            var bgMat = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            bgMat.SetTexture("_BaseMap", bgTex);
            bgMat.SetColor("_BaseColor", Color.white);

            var bgSnap = new RenderTexture(SceneSize, SceneSize, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                useMipMap = true,
                autoGenerateMips = true,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            bgSnap.Create();

            var rt = RenderTexture.GetTemporary(SceneSize, SceneSize, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var px = new Texture2D(SceneSize, SceneSize, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;

            try
            {
                var backdrop = GameObject.CreatePrimitive(PrimitiveType.Quad);
                SceneManager.MoveGameObjectToScene(backdrop, scene);
                backdrop.transform.position = new Vector3(0, 0, 1.3f);
                backdrop.transform.localScale = new Vector3(3.4f, 3.4f, 1.0f);
                backdrop.GetComponent<Renderer>().sharedMaterial = bgMat;

                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.GetComponent<Renderer>().sharedMaterial = mat;

                var camObj = new GameObject("T3 Camera");
                SceneManager.MoveGameObjectToScene(camObj, scene);
                var cam = camObj.AddComponent<Camera>();
                cam.enabled = false;
                cam.scene = scene;
                cam.transform.position = new Vector3(0, 0, -2.0f);
                cam.orthographic = false;
                cam.fieldOfView = 34.0f;
                cam.aspect = 1.0f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 10.0f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.allowMSAA = false;
                var urp = cam.GetUniversalAdditionalCameraData();
                urp.renderPostProcessing = false;
                urp.volumeLayerMask = 0;
                urp.renderShadows = false;
                ThinFilmBSDFCheck.SelectIsolatedRenderer(cam);

                var lightObj = new GameObject("T3 Key Light");
                SceneManager.MoveGameObjectToScene(lightObj, scene);
                var key = lightObj.AddComponent<Light>();
                key.type = LightType.Directional;
                key.color = Color.white;
                key.intensity = 1.2f;
                key.shadows = LightShadows.None;

                // Capture clean opaque backdrop once
                sphere.SetActive(false);
                cam.targetTexture = bgSnap;
                cam.Render();
                sphere.SetActive(true);

                mat.SetFloat("_Sweep", 0);
                mat.SetFloat("_ViewComponent", 0);
                mat.SetTexture("_BackgroundTex", bgSnap);
                mat.SetFloat("_HasBackgroundTex", 1.0f);
                mat.SetFloat("_BackgroundMaxMip", 5.0f);
                mat.SetFloat("_RefractionStrength", 0.095f);
                mat.SetFloat("_DispersionStrength", 0.34f);
                mat.SetFloat("_DirectWeight", 1.0f);
                mat.SetFloat("_EnvWeight", 0.85f);
                mat.SetFloat("_EnvSource", 3);

                // Visual showcase frames: 3 presets x 6 curated states (0=Neutral, 1=FrontComp, 2=BackComp_Backlit, 5=PeakAnisoRot, 7=DispersionBoost, 9=PBRToonCombo)
                int[] showcaseStates = { 0, 1, 2, 5, 7, 9 };
                using (var stream = File.Create(Path.Combine(Folder, "scenes.bin")))
                {
                    cam.targetTexture = rt;
                    foreach (var p in TestPresets)
                    {
                        ApplyPreset(mat, p, useVar: true);
                        foreach (int st in showcaseStates)
                        {
                            ApplyStyleState(mat, st);
                            // Use backlit key light for state 2 (Back Compression) so backlit glow compression is vividly visible!
                            key.transform.rotation = st == 2
                                ? Quaternion.Euler(18.0f, 152.0f, 0.0f)
                                : Quaternion.Euler(22.0f, 48.0f, 0.0f);
                            RenderRead(cam, rt, px, stream);
                        }
                    }
                }

                // Geometry zero-drift check: render DepthOnly and DepthNormals directly via CommandBuffer for Neutral (0) vs Combo (9)
                backdrop.SetActive(false);
                ApplyPreset(mat, TestPresets[0], useVar: false);
                var mesh = sphere.GetComponent<MeshFilter>().sharedMesh;
                var matrix = sphere.transform.localToWorldMatrix;
                var view = cam.worldToCameraMatrix;
                var proj = GL.GetGPUProjectionMatrix(cam.projectionMatrix, true);

                using (var stream = File.Create(Path.Combine(Folder, "geom.bin")))
                {
                    foreach (int st in new[] { 0, 9 })
                    {
                        ApplyStyleState(mat, st);
                        foreach (int pass in new[] { passDepth, passNorm })
                        {
                            var cmd = new UnityEngine.Rendering.CommandBuffer();
                            cmd.SetRenderTarget(rt);
                            cmd.ClearRenderTarget(true, true, Color.clear);
                            cmd.SetViewProjectionMatrices(view, proj);
                            cmd.DrawMesh(mesh, matrix, mat, 0, pass);
                            Graphics.ExecuteCommandBuffer(cmd);
                            cmd.Release();
                            RenderTexture.active = rt;
                            px.ReadPixels(new Rect(0, 0, SceneSize, SceneSize), 0, 0, false);
                            var data = px.GetRawTextureData();
                            stream.Write(data, 0, data.Length);
                        }
                    }
                }
                cam.targetTexture = null;
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                bgSnap.Release(); UnityEngine.Object.DestroyImmediate(bgSnap);
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(px);
                UnityEngine.Object.DestroyImmediate(bgTex);
                UnityEngine.Object.DestroyImmediate(bgMat);
            }
        }

        static void RenderRead(Camera cam, RenderTexture rt, Texture2D px, Stream stream)
        {
            cam.Render();
            RenderTexture.active = rt;
            px.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            var data = px.GetRawTextureData();
            stream.Write(data, 0, data.Length);
        }
    }
}
