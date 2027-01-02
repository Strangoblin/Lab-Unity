using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace Lab.NeuralTransparent
{
    /// <summary>Verify T4 transparent shadows synced to TransparentFeature's exact 2-RT contract, plus receiver timing.</summary>
    public static class TransparentShadowT4Check
    {
        const string Root = ThinFilmT10Check.Root;
        const string Folder = Root + "/Offline~/results/T4/gpu";
        const string MomentAssetPath = Root + "/Runtime/T2PresetMoments.asset";
        const int ShadowRes = 512;
        const int SceneSize = 256;
        const int TimingSize = 2048;

        static readonly int ShadowColorId = Shader.PropertyToID("_TransparentShadowColorTexture");
        static readonly int ShadowDepthId = Shader.PropertyToID("_TransparentShadowDepthTexture");
        static readonly int WorldToLightId = Shader.PropertyToID("_TransparentShadowWorldToLight");
        static readonly int BoundsId = Shader.PropertyToID("_TransparentShadowParams");
        static readonly int DepthParamsId = Shader.PropertyToID("_TransparentShadowDepth");
        static readonly int MainLightPosId = Shader.PropertyToID("_MainLightPosition");

        struct PresetSpec
        {
            public int index;
            public float rough, n2, disp, d, n1, sigma, scatter, tir, var;
            public Vector3 abs;
        }

        static readonly PresetSpec[] Presets =
        {
            new PresetSpec { index = 0, rough = 0.10f, n2 = 1.00f, disp = 0.000f, d = 420.0f, n1 = 1.33f, sigma = 8.0f,  abs = new Vector3(0.00f, 0.00f, 0.00f), scatter = 0.00f, tir = 0.00f, var = 0.55f },
            new PresetSpec { index = 1, rough = 0.28f, n2 = 1.33f, disp = 0.000f, d = 780.0f, n1 = 1.50f, sigma = 32.0f, abs = new Vector3(0.18f, 0.20f, 0.22f), scatter = 0.00f, tir = 0.00f, var = 0.45f },
            new PresetSpec { index = 2, rough = 0.46f, n2 = 1.52f, disp = 0.008f, d = 0.0f,   n1 = 1.52f, sigma = 0.0f,  abs = new Vector3(0.09f, 0.03f, 0.04f), scatter = 0.00f, tir = 0.15f, var = 0.00f },
            new PresetSpec { index = 3, rough = 0.12f, n2 = 1.78f, disp = 0.055f, d = 0.0f,   n1 = 1.78f, sigma = 0.0f,  abs = new Vector3(0.42f, 1.55f, 0.20f), scatter = 0.06f, tir = 0.82f, var = 0.00f },
            new PresetSpec { index = 4, rough = 0.34f, n2 = 1.31f, disp = 0.012f, d = 0.0f,   n1 = 1.31f, sigma = 0.0f,  abs = new Vector3(0.38f, 0.11f, 0.04f), scatter = 1.65f, tir = 0.25f, var = 0.00f },
            new PresetSpec { index = 5, rough = 0.16f, n2 = 1.85f, disp = 0.060f, d = 340.0f, n1 = 2.12f, sigma = 6.0f,  abs = new Vector3(0.16f, 0.42f, 0.12f), scatter = 0.10f, tir = 0.78f, var = 0.25f },
        };

        [MenuItem("Tools/Neural Transparent/Check T4")]
        public static void Run() => RunInternal(measureTiming: true);

        static void RunInternal(bool measureTiming)
        {
            var casterShader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/UnifiedTransparentT4.shader");
            var recvShader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/ShadowReceiverT4.shader");
            var momentTex = AssetDatabase.LoadAssetAtPath<Texture2D>(MomentAssetPath);
            if (!casterShader || !casterShader.isSupported || !recvShader || !recvShader.isSupported || !momentTex)
                throw new InvalidOperationException("T4 shaders or T2PresetMoments.asset unavailable");

            var casterMat = new Material(casterShader);
            casterMat.SetTexture("_MomentTable", momentTex);
            casterMat.SetFloat("_UseMomentCache", 1);
            casterMat.EnableKeyword("_T2_MOMENT_CACHE");
            var recvMat = new Material(recvShader);

            Directory.CreateDirectory(Folder);
            var previous = RenderTexture.active;

            try
            {
                int pFwd = casterMat.FindPass("Forward");
                int pCol = casterMat.FindPass("TransparentShadowColor");
                int pDep = casterMat.FindPass("TransparentShadowDepth");
                if (pFwd < 0 || pCol < 0 || pDep < 0)
                    throw new InvalidOperationException("T4 caster shader missing TransparentShadowColor/Depth passes");

                ShaderUtil.CompilePass(casterMat, pFwd, true);
                ShaderUtil.CompilePass(casterMat, pCol, true);
                ShaderUtil.CompilePass(casterMat, pDep, true);
                ShaderUtil.CompilePass(recvMat, 0, true);
                ThinFilmT10Check.CheckShader(casterShader);
                ThinFilmT10Check.CheckShader(recvShader);

                CaptureAllShadowSuites(casterMat, recvMat, pCol, pDep);
                if (measureTiming)
                    MeasureReceiverTiming(casterMat, recvMat, pCol, pDep);

                ThinFilmT10Check.CheckShader(casterShader);
                ThinFilmT10Check.CheckShader(recvShader);

                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                var urp = UniversalRenderPipeline.asset;
                File.WriteAllText(Path.Combine(Folder, "device.txt"),
                    $"{device}\n{urp.name} / ToonOutlineDemoRenderer / scale {urp.renderScale} / {QualitySettings.activeColorSpace}");
                Debug.Log($"T4 transparent shadow + neural caustic check complete on {device}");
            }
            finally
            {
                Shader.SetGlobalVector(DepthParamsId, Vector4.zero);
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(casterMat);
                UnityEngine.Object.DestroyImmediate(recvMat);
            }
        }

        static void ApplyPreset(Material m, PresetSpec p)
        {
            m.SetFloat("_Preset", p.index);
            m.SetFloat("_Roughness", p.rough);
            m.SetFloat("_BulkIOR", p.n2);
            m.SetFloat("_Dispersion", p.disp);
            m.SetFloat("_FilmThicknessNm", p.d);
            m.SetFloat("_ThicknessVariation", p.var);
            m.SetFloat("_FilmIOR", p.n1);
            m.SetFloat("_FilmSigmaNm", p.sigma);
            m.SetVector("_BodyAbsorption", new Vector4(p.abs.x, p.abs.y, p.abs.z, 0));
            m.SetFloat("_ScatterTau", p.scatter);
            m.SetFloat("_TirFactor", p.tir);
        }

        // Exact isolated replica of TransparentLightPass.cs (RGBA16F ShadowColor + R16F ShadowDepth, cleared to white)
        static void CaptureLightSpaceShadowMaps(
            Renderer casterRenderer, Material casterMat, int passColor, int passDepth,
            Light mainLight, RenderTexture shadowColorRt, RenderTexture shadowDepthRt)
        {
            Matrix4x4 worldToLight = mainLight.transform.worldToLocalMatrix;
            Bounds b = casterRenderer.bounds;
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = b.center + new Vector3(
                    (i & 1) == 0 ? -b.extents.x : b.extents.x,
                    (i & 2) == 0 ? -b.extents.y : b.extents.y,
                    (i & 4) == 0 ? -b.extents.z : b.extents.z);
                Vector3 p = worldToLight.MultiplyPoint3x4(corner);
                minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y);
                minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
            }

            // Match TransparentLightPass padding (1.35x XY, depth padding 4.0)
            Vector2 center = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
            Vector2 size = new Vector2(Mathf.Max(0.01f, (maxX - minX) * 1.35f), Mathf.Max(0.01f, (maxY - minY) * 1.35f));
            minZ -= 4.0f;
            maxZ += 4.0f;
            Vector4 boundsVec = new Vector4(center.x, center.y, size.x, size.y);
            Vector4 depthParams = new Vector4(minZ, maxZ, 1.0f, 0.002f);
            Vector3 lDir = -mainLight.transform.forward;

            var mesh = casterRenderer.GetComponent<MeshFilter>().sharedMesh;
            var matrix = casterRenderer.transform.localToWorldMatrix;

            var cmd = new CommandBuffer();
            cmd.SetGlobalMatrix(WorldToLightId, worldToLight);
            cmd.SetGlobalVector(BoundsId, boundsVec);
            cmd.SetGlobalVector(DepthParamsId, depthParams);
            cmd.SetGlobalVector(MainLightPosId, new Vector4(lDir.x, lDir.y, lDir.z, 0.0f));

            // 1. ShadowColor (RGBA16F, cleared to white)
            cmd.SetRenderTarget(shadowColorRt);
            cmd.ClearRenderTarget(false, true, Color.white);
            cmd.DrawMesh(mesh, matrix, casterMat, 0, passColor);

            // 2. ShadowDepth (R16F, cleared to white = 1.0)
            cmd.SetRenderTarget(shadowDepthRt);
            cmd.ClearRenderTarget(false, true, Color.white);
            cmd.DrawMesh(mesh, matrix, casterMat, 0, passDepth);

            cmd.SetGlobalTexture(ShadowColorId, shadowColorRt);
            cmd.SetGlobalTexture(ShadowDepthId, shadowDepthRt);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        static void CaptureAllShadowSuites(Material casterMat, Material recvMat, int passColor, int passDepth)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var shadowColorRt = new RenderTexture(ShadowRes, ShadowRes, 0, GraphicsFormat.R16G16B16A16_SFloat)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            shadowColorRt.Create();

            var shadowDepthRt = new RenderTexture(ShadowRes, ShadowRes, 0, GraphicsFormat.R16_SFloat)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            shadowDepthRt.Create();

            var bgSnap = new RenderTexture(SceneSize, SceneSize, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                useMipMap = true, autoGenerateMips = true, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp,
            };
            bgSnap.Create();

            var rt = RenderTexture.GetTemporary(SceneSize, SceneSize, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var px = new Texture2D(SceneSize, SceneSize, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;

            try
            {
                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                SceneManager.MoveGameObjectToScene(ground, scene);
                ground.transform.position = Vector3.zero;
                ground.transform.localScale = new Vector3(0.65f, 1.0f, 0.65f);
                ground.GetComponent<Renderer>().sharedMaterial = recvMat;

                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.transform.position = new Vector3(0.0f, 0.78f, 0.0f);
                var casterRend = sphere.GetComponent<Renderer>();
                casterRend.sharedMaterial = casterMat;

                var capsule = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                SceneManager.MoveGameObjectToScene(capsule, scene);
                capsule.transform.position = new Vector3(0.0f, 0.85f, 0.0f);
                capsule.transform.localScale = new Vector3(0.55f, 0.55f, 0.55f);
                capsule.transform.rotation = Quaternion.Euler(25.0f, 15.0f, 35.0f);
                var capsuleRend = capsule.GetComponent<Renderer>();
                capsuleRend.sharedMaterial = casterMat;
                capsule.SetActive(false);

                var camObj = new GameObject("T4 Camera");
                SceneManager.MoveGameObjectToScene(camObj, scene);
                var cam = camObj.AddComponent<Camera>();
                cam.enabled = false;
                cam.scene = scene;
                cam.transform.position = new Vector3(0.0f, 1.85f, -2.55f);
                cam.transform.LookAt(new Vector3(0.28f, 0.36f, 0.0f));
                cam.orthographic = false;
                cam.fieldOfView = 38.0f;
                cam.aspect = 1.0f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 15.0f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.05f, 0.07f, 0.09f, 1.0f);
                cam.allowMSAA = false;
                var urp = cam.GetUniversalAdditionalCameraData();
                urp.renderPostProcessing = false;
                urp.volumeLayerMask = 0;
                urp.renderShadows = false;
                ThinFilmBSDFCheck.SelectIsolatedRenderer(cam);

                var lightObj = new GameObject("T4 Key Light");
                SceneManager.MoveGameObjectToScene(lightObj, scene);
                var key = lightObj.AddComponent<Light>();
                key.type = LightType.Directional;
                key.color = Color.white;
                key.intensity = 1.25f;
                key.shadows = LightShadows.None;
                key.transform.rotation = Quaternion.Euler(52.0f, -38.0f, 0.0f);

                recvMat.SetFloat("_StencilStepUV", 4.0f / ShadowRes); // 4 texels at 512 = smooth curvature stencil
                recvMat.SetFloat("_GridStrength", 0.10f);

                // Helper to render ground snapshot (with transparent shadow) then full scene (ground + refracting sphere)
                void RenderCombo(Renderer activeCaster, int shadowMode, Stream stream)
                {
                    recvMat.SetFloat("_ShadowMode", shadowMode);
                    activeCaster.gameObject.SetActive(false);
                    cam.targetTexture = bgSnap;
                    cam.Render();
                    activeCaster.gameObject.SetActive(true);

                    casterMat.SetTexture("_BackgroundTex", bgSnap);
                    casterMat.SetFloat("_HasBackgroundTex", 1.0f);
                    cam.targetTexture = rt;
                    cam.Render();
                    RenderTexture.active = rt;
                    px.ReadPixels(new Rect(0, 0, SceneSize, SceneSize), 0, 0, false);
                    var data = px.GetRawTextureData();
                    stream.Write(data, 0, data.Length);
                }

                // Suite 1: 6 transparent materials x 3 shadow modes (0=Legacy, 1=T4-A Direct Neural T, 2=T4-B Neural Caustic)
                using (var stream = File.Create(Path.Combine(Folder, "materials.bin")))
                {
                    foreach (var p in Presets)
                    {
                        ApplyPreset(casterMat, p);
                        CaptureLightSpaceShadowMaps(casterRend, casterMat, passColor, passDepth, key, shadowColorRt, shadowDepthRt);
                        for (int mode = 0; mode < 3; mode++)
                            RenderCombo(casterRend, mode, stream);
                    }
                }

                // Suite 2: Dynamic Receiver Height Sweep (dz = 0.25, 0.70, 1.30, 2.05 m) on Amethyst Crystal (Preset 3)
                ApplyPreset(casterMat, Presets[3]);
                float[] heights = { 0.65f, 1.05f, 1.55f, 2.15f };
                using (var stream = File.Create(Path.Combine(Folder, "height_sweep.bin")))
                {
                    // Overhead oblique view focused on the ground shadow patch
                    cam.transform.position = new Vector3(0.45f, 2.35f, -2.35f);
                    cam.transform.LookAt(new Vector3(0.45f, 0.10f, 0.25f));
                    foreach (float yPos in heights)
                    {
                        sphere.transform.position = new Vector3(0.0f, yPos, 0.0f);
                        CaptureLightSpaceShadowMaps(casterRend, casterMat, passColor, passDepth, key, shadowColorRt, shadowDepthRt);
                        RenderCombo(casterRend, 1, stream); // T4-A Direct T (distance-invariant)
                        RenderCombo(casterRend, 2, stream); // T4-B Neural Caustic (dynamically focuses with height!)
                    }
                }

                // Suite 3: Non-Spherical Generalization (Sphere vs Stretched Ellipsoid vs Tilted Capsule Prism) on Coated Crystal (Preset 5)
                ApplyPreset(casterMat, Presets[5]);
                cam.transform.position = new Vector3(0.0f, 1.85f, -2.55f);
                cam.transform.LookAt(new Vector3(0.28f, 0.36f, 0.0f));
                using (var stream = File.Create(Path.Combine(Folder, "shapes.bin")))
                {
                    // Shape 0: Sphere
                    sphere.transform.position = new Vector3(0.0f, 0.78f, 0.0f);
                    sphere.transform.localScale = Vector3.one;
                    CaptureLightSpaceShadowMaps(casterRend, casterMat, passColor, passDepth, key, shadowColorRt, shadowDepthRt);
                    RenderCombo(casterRend, 2, stream);

                    // Shape 1: Triaxial Ellipsoid
                    sphere.transform.localScale = new Vector3(1.35f, 0.75f, 0.90f);
                    CaptureLightSpaceShadowMaps(casterRend, casterMat, passColor, passDepth, key, shadowColorRt, shadowDepthRt);
                    RenderCombo(casterRend, 2, stream);

                    // Shape 2: Tilted Capsule Prism
                    sphere.SetActive(false);
                    capsule.SetActive(true);
                    CaptureLightSpaceShadowMaps(capsuleRend, casterMat, passColor, passDepth, key, shadowColorRt, shadowDepthRt);
                    RenderCombo(capsuleRend, 2, stream);
                }

                cam.targetTexture = null;
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                shadowColorRt.Release(); UnityEngine.Object.DestroyImmediate(shadowColorRt);
                shadowDepthRt.Release(); UnityEngine.Object.DestroyImmediate(shadowDepthRt);
                bgSnap.Release(); UnityEngine.Object.DestroyImmediate(bgSnap);
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(px);
            }
        }

        static void MeasureReceiverTiming(Material casterMat, Material recvMat, int passColor, int passDepth)
        {
            var labels = new[] { "Legacy_1Tap_Shadow", "T4A_DirectNeuralT_1Tap", "T4B_NeuralCaustic_5TapMLP" };
            var scene = EditorSceneManager.NewPreviewScene();
            var shadowColorRt = new RenderTexture(ShadowRes, ShadowRes, 0, GraphicsFormat.R16G16B16A16_SFloat) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            shadowColorRt.Create();
            var shadowDepthRt = new RenderTexture(ShadowRes, ShadowRes, 0, GraphicsFormat.R16_SFloat) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            shadowDepthRt.Create();
            var rt = RenderTexture.GetTemporary(TimingSize, TimingSize, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var px = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true);
            var previous = RenderTexture.active;

            try
            {
                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                SceneManager.MoveGameObjectToScene(ground, scene);
                ground.transform.position = Vector3.zero;
                ground.transform.localScale = new Vector3(0.45f, 1.0f, 0.45f);
                ground.GetComponent<Renderer>().sharedMaterial = recvMat;

                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.transform.position = new Vector3(0.0f, 0.78f, 0.0f);
                ApplyPreset(casterMat, Presets[3]);
                var casterRend = sphere.GetComponent<Renderer>();
                casterRend.sharedMaterial = casterMat;

                var lightObj = new GameObject("T4 Timing Light");
                SceneManager.MoveGameObjectToScene(lightObj, scene);
                var key = lightObj.AddComponent<Light>();
                key.type = LightType.Directional;
                key.color = Color.white;
                key.intensity = 1.25f;
                key.shadows = LightShadows.None;
                key.transform.rotation = Quaternion.Euler(52.0f, -38.0f, 0.0f);

                // Bake shadow map once, then measure pure receiver ground shading cost across 2048^2 frame
                CaptureLightSpaceShadowMaps(casterRend, casterMat, passColor, passDepth, key, shadowColorRt, shadowDepthRt);
                sphere.SetActive(false);

                var camObj = new GameObject("T4 Timing Camera");
                SceneManager.MoveGameObjectToScene(camObj, scene);
                var cam = camObj.AddComponent<Camera>();
                cam.enabled = false;
                cam.scene = scene;
                cam.transform.position = new Vector3(0.35f, 2.2f, 0.20f);
                cam.transform.LookAt(new Vector3(0.35f, 0.0f, 0.20f));
                cam.orthographic = true;
                cam.orthographicSize = 1.25f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.allowMSAA = false;
                cam.allowDynamicResolution = false;
                var urp = cam.GetUniversalAdditionalCameraData();
                urp.renderPostProcessing = false;
                urp.volumeLayerMask = 0;
                urp.renderShadows = false;
                ThinFilmBSDFCheck.SelectIsolatedRenderer(cam);

                recvMat.SetFloat("_StencilStepUV", 4.0f / ShadowRes);
                var req = new RenderPipeline.StandardRequest { destination = rt };
                Action renderSync = () =>
                {
                    RenderPipeline.SubmitRenderRequest(cam, req);
                    RenderTexture.active = rt;
                    px.ReadPixels(new Rect(TimingSize / 2, TimingSize / 2, 1, 1), 0, 0, false);
                };

                for (int mode = 0; mode < 3; mode++)
                {
                    recvMat.SetFloat("_ShadowMode", mode);
                    for (int w = 0; w < 20; w++) renderSync();
                }

                int[][] orders =
                {
                    new[] { 0, 1, 2 }, new[] { 2, 1, 0 },
                    new[] { 1, 2, 0 }, new[] { 0, 2, 1 },
                    new[] { 2, 0, 1 }, new[] { 1, 0, 2 },
                };
                var lines = new List<string> { "round,variant,sample,ms" };
                var sw = new Stopwatch();
                for (int r = 0; r < orders.Length; r++)
                {
                    foreach (int mode in orders[r])
                    {
                        recvMat.SetFloat("_ShadowMode", mode);
                        for (int w = 0; w < 8; w++) renderSync();
                        for (int s = 0; s < 12; s++)
                        {
                            sw.Restart();
                            renderSync();
                            sw.Stop();
                            lines.Add(FormattableString.Invariant($"{r},{labels[mode]},{s},{sw.Elapsed.TotalMilliseconds:F4}"));
                        }
                    }
                }
                File.WriteAllLines(Path.Combine(Folder, "timing.csv"), lines);
            }
            finally
            {
                RenderTexture.active = previous;
                EditorSceneManager.ClosePreviewScene(scene);
                shadowColorRt.Release(); UnityEngine.Object.DestroyImmediate(shadowColorRt);
                shadowDepthRt.Release(); UnityEngine.Object.DestroyImmediate(shadowDepthRt);
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(px);
            }
        }
    }
}
