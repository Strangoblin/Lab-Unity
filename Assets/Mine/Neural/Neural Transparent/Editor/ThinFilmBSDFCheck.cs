using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace Lab.NeuralTransparent
{
    /// <summary>Verify T1.1 rough thin-film transparent BSDF (reflection, backlit transmission, RGB background blend).</summary>
    public static class ThinFilmBSDFCheck
    {
        const string Root = ThinFilmT10Check.Root;
        const int SweepW = 256;
        const int SweepH = 128;
        const int SceneSize = 256;

        struct PresetSpec
        {
            public float n1, n2, sigma, absK, dRef, roughness, variation;
            public int cull; // 0 = Off (double-wall), 2 = Back (single-wall)
        }

        static readonly PresetSpec[] Presets =
        {
            new PresetSpec { n1 = 1.33f, n2 = 1.00f, sigma = 8.0f,   absK = 0.00000f, dRef = 420.0f,  roughness = 0.12f, variation = 0.55f, cull = 0 },
            new PresetSpec { n1 = 1.50f, n2 = 1.33f, sigma = 32.0f,  absK = 0.00025f, dRef = 780.0f,  roughness = 0.24f, variation = 0.45f, cull = 2 },
            new PresetSpec { n1 = 2.05f, n2 = 1.52f, sigma = 6.0f,   absK = 0.00000f, dRef = 340.0f,  roughness = 0.18f, variation = 0.00f, cull = 2 },
            new PresetSpec { n1 = 1.55f, n2 = 1.33f, sigma = 55.0f,  absK = 0.00040f, dRef = 1450.0f, roughness = 0.36f, variation = 0.35f, cull = 2 },
            new PresetSpec { n1 = 1.68f, n2 = 1.46f, sigma = 125.0f, absK = 0.00015f, dRef = 1000.0f, roughness = 0.42f, variation = 0.00f, cull = 2 },
        };

        [MenuItem("Tools/Neural Transparent/Check T1.1")]
        public static void Run()
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/ThinFilmBSDF.shader");
            if (!shader || !shader.isSupported)
                throw new InvalidOperationException("ThinFilmBSDF shader unavailable");

            var matPath = $"{Root}/Runtime/ThinFilmBSDF.mat";
            var sample = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (!sample)
            {
                sample = new Material(shader);
                sample.SetFloat("_ThicknessNm", 420.0f);
                sample.SetFloat("_ThicknessVariation", 0.55f);
                sample.SetFloat("_FilmIOR", 1.33f);
                sample.SetFloat("_SubstrateIOR", 1.00f);
                sample.SetFloat("_CoherenceSigma", 8.0f);
                sample.SetFloat("_AbsorptionK", 0.0f);
                sample.SetFloat("_Roughness", 0.14f);
                sample.SetFloat("_DirectWeight", 1.0f);
                sample.SetFloat("_BacklitWeight", 1.0f);
                sample.SetFloat("_EnvWeight", 0.8f);
                sample.SetFloat("_Cull", 0);
                AssetDatabase.CreateAsset(sample, matPath);
                AssetDatabase.SaveAssets();
            }

            var mat = new Material(sample);
            mat.DisableKeyword("_THINFILM_NEURAL_IBL");
            mat.SetFloat("_UseNeuralIBL", 0);
            var previous = RenderTexture.active;
            var sweepRt = RenderTexture.GetTemporary(SweepW, SweepH, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var sweepPx = new Texture2D(SweepW, SweepH, TextureFormat.RGBAFloat, false, true);
            var folder = Directory.CreateDirectory($"{Root}/Offline~/results/T11/gpu");

            try
            {
                int passTrans = mat.FindPass("TransmissionMultiply");
                int passFwd = mat.FindPass("Forward");
                if (passTrans < 0 || passFwd < 0)
                    throw new InvalidOperationException("ThinFilmBSDF missing expected passes");
                ShaderUtil.CompilePass(mat, passTrans, true);
                ShaderUtil.CompilePass(mat, passFwd, true);
                ThinFilmT10Check.CheckShader(shader);

                // 1. Direct BSDF sweep: X = signed NdotL [-1,1], Y = roughness [0.04, 0.90]
                mat.SetFloat("_Sweep", 1);
                mat.SetFloat("_SweepViewCos", 0.70f);
                mat.SetFloat("_SweepAzimuth", 0.0f);
                mat.SetFloat("_DirectWeight", 1.0f);
                mat.SetFloat("_BacklitWeight", 1.0f);
                mat.SetFloat("_EnvWeight", 0.0f);
                mat.SetFloat("_ThicknessVariation", 0.0f);

                using (var stream = File.Create(Path.Combine(folder.FullName, "sweep.bin")))
                {
                    foreach (var p in Presets)
                    {
                        ApplyPreset(mat, p, useVariation: false);
                        // Modes 2 (DirectNeural) and 3 (Direct3Wav)
                        foreach (int mode in new[] { 2, 3 })
                        {
                            mat.SetFloat("_Mode", mode);
                            RenderTexture.active = sweepRt;
                            GL.Clear(true, true, Color.black);
                            Graphics.Blit(Texture2D.whiteTexture, sweepRt, mat, passFwd);
                            RenderTexture.active = sweepRt;
                            sweepPx.ReadPixels(new Rect(0, 0, SweepW, SweepH), 0, 0, false);
                            var data = sweepPx.GetRawTextureData();
                            stream.Write(data, 0, data.Length);
                        }
                    }
                }

                // 2. Transparent 3D sphere over checkerboard backdrop (frontlit, backlit, and white-backdrop T verification)
                CaptureTransparentScenes(mat, folder.FullName);
                ThinFilmT10Check.CheckShader(shader);

                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                File.WriteAllText(Path.Combine(folder.FullName, "device.txt"), device);
                Debug.Log($"T1.1 BSDF check complete on {device}");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(sweepRt);
                UnityEngine.Object.DestroyImmediate(sweepPx);
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        internal static void SelectIsolatedRenderer(Camera camera)
        {
            var urp = UniversalRenderPipeline.asset;
            if (urp != null && urp.rendererDataList != null)
            {
                for (int i = 0; i < urp.rendererDataList.Length; i++)
                {
                    if (urp.rendererDataList[i] && urp.rendererDataList[i].name == "ToonOutlineDemoRenderer")
                    {
                        camera.GetUniversalAdditionalCameraData().SetRenderer(i);
                        return;
                    }
                }
            }
        }

        static void ApplyPreset(Material mat, PresetSpec p, bool useVariation)
        {
            mat.SetFloat("_ThicknessNm", p.dRef);
            mat.SetFloat("_ThicknessVariation", useVariation ? p.variation : 0.0f);
            mat.SetFloat("_FilmIOR", p.n1);
            mat.SetFloat("_SubstrateIOR", p.n2);
            mat.SetFloat("_CoherenceSigma", p.sigma);
            mat.SetFloat("_AbsorptionK", p.absK);
            mat.SetFloat("_Roughness", p.roughness);
            mat.SetFloat("_Cull", p.cull);
        }

        static Texture2D BuildCheckerTexture(int size = 128)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Point;
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool odd = ((x / 16) + (y / 16)) % 2 == 1;
                    // Neutral high-contrast checker so RGB complementary transmission tint is immediately visible
                    float g = odd ? 0.88f : 0.24f;
                    pixels[y * size + x] = new Color(g, g, g, 1.0f);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(false, false);
            return tex;
        }

        static void CaptureTransparentScenes(Material mat, string folder)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var rt = RenderTexture.GetTemporary(SceneSize, SceneSize, 24, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            var px = new Texture2D(SceneSize, SceneSize, TextureFormat.RGBAFloat, false, true);
            var checkerTex = BuildCheckerTexture(128);
            var unlitShader = Shader.Find("Universal Render Pipeline/Unlit");
            var bgMat = new Material(unlitShader);
            bgMat.SetTexture("_BaseMap", checkerTex);
            bgMat.SetColor("_BaseColor", Color.white);
            var whiteMat = new Material(unlitShader);
            whiteMat.SetColor("_BaseColor", Color.white);
            var previous = RenderTexture.active;

            try
            {
                var backdrop = GameObject.CreatePrimitive(PrimitiveType.Quad);
                SceneManager.MoveGameObjectToScene(backdrop, scene);
                backdrop.transform.position = new Vector3(0, 0, 1.2f);
                backdrop.transform.localScale = new Vector3(3.2f, 3.2f, 1.0f);
                var bgRenderer = backdrop.GetComponent<Renderer>();
                bgRenderer.sharedMaterial = bgMat;

                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.GetComponent<Renderer>().sharedMaterial = mat;

                var camObj = new GameObject("T11 Camera");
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
                cam.targetTexture = rt;
                var urp = cam.GetUniversalAdditionalCameraData();
                urp.renderPostProcessing = false;
                urp.volumeLayerMask = 0;
                urp.renderShadows = false;
                SelectIsolatedRenderer(cam);

                var lightObj = new GameObject("T11 Key Light");
                SceneManager.MoveGameObjectToScene(lightObj, scene);
                var key = lightObj.AddComponent<Light>();
                key.type = LightType.Directional;
                key.color = Color.white;
                key.intensity = 1.0f;
                key.shadows = LightShadows.None;

                mat.SetFloat("_Sweep", 0);
                mat.SetFloat("_EnvSource", 2); // GradientSky for transparent visual beauty

                // Per preset: 5 frames:
                // 0: FullNeural Frontlit (key 20, 45, 0) + Env 0.55 over checker
                // 1: Full3Wav  Frontlit (same) over checker
                // 2: FullNeural Backlit  (key 15, 162, 0) + Env 0.25 over checker
                // 3: Full3Wav  Backlit  (same) over checker
                // 4: WhiteBackdrop Transmission-Only Verification (Direct=0, Env=0, Cull=Back, var=0)
                using var stream = File.Create(Path.Combine(folder, "scene.bin"));
                foreach (var p in Presets)
                {
                    // Frontlit Neural & 3Wav
                    bgRenderer.sharedMaterial = bgMat;
                    key.enabled = true;
                    key.transform.rotation = Quaternion.Euler(20, 45, 0);
                    ApplyPreset(mat, p, useVariation: true);
                    mat.SetFloat("_DirectWeight", 1.0f);
                    mat.SetFloat("_BacklitWeight", 1.0f);
                    mat.SetFloat("_EnvWeight", 0.55f);
                    foreach (int mode in new[] { 0, 1 })
                    {
                        mat.SetFloat("_Mode", mode);
                        RenderAndWrite(cam, rt, px, stream);
                    }

                    // Backlit Neural & 3Wav
                    key.transform.rotation = Quaternion.Euler(15, 162, 0);
                    mat.SetFloat("_DirectWeight", 1.0f);
                    mat.SetFloat("_BacklitWeight", 1.0f);
                    mat.SetFloat("_EnvWeight", 0.25f);
                    foreach (int mode in new[] { 0, 1 })
                    {
                        mat.SetFloat("_Mode", mode);
                        RenderAndWrite(cam, rt, px, stream);
                    }

                    // White backdrop pure transmission verification (single wall Cull=Back, no variation)
                    bgRenderer.sharedMaterial = whiteMat;
                    key.enabled = false;
                    ApplyPreset(mat, p, useVariation: false);
                    mat.SetFloat("_Cull", 2);
                    mat.SetFloat("_DirectWeight", 0.0f);
                    mat.SetFloat("_BacklitWeight", 0.0f);
                    mat.SetFloat("_EnvWeight", 0.0f);
                    mat.SetFloat("_Mode", 0);
                    RenderAndWrite(cam, rt, px, stream);
                }
                cam.targetTexture = null;
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(px);
                UnityEngine.Object.DestroyImmediate(checkerTex);
                UnityEngine.Object.DestroyImmediate(bgMat);
                UnityEngine.Object.DestroyImmediate(whiteMat);
            }
        }

        static void RenderAndWrite(Camera cam, RenderTexture rt, Texture2D px, Stream stream)
        {
            cam.Render();
            RenderTexture.active = rt;
            px.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            var data = px.GetRawTextureData();
            stream.Write(data, 0, data.Length);
        }
    }
}
