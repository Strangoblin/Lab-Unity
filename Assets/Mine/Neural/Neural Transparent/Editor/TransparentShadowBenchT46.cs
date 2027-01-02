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
    /// <summary>
    /// T4.6 Apples-to-Apples GPU Performance & Visual Benchmark:
    ///   3 Analytic Transparent Shadow Equations vs Neural T4 & Neural T4.5.
    ///
    /// Measures 3 isolated timing layers on RTX 5070 / D3D12 (72 interleaved samples/group):
    ///   1. Caster & Splat 16x-Batched GPU Microbenchmark (512^2 Analytic vs T2 Cached vs T2 Live, + 256^2->128^2 Splat)
    ///   2. Receiver 16x-Batched 2048^2 Fullscreen Microbenchmark (isolates true per-pass shader ALU+Tex cost)
    ///   3. End-to-End Single-Frame URP Full Pipeline (512^2 Caster + [Splat] + 2048^2 3D Receiver)
    /// </summary>
    public static class TransparentShadowBenchT46
    {
        const string Root = ThinFilmT10Check.Root;
        const string Folder = Root + "/Offline~/results/T46/gpu";
        const string MomentAssetPath = Root + "/Runtime/T2PresetMoments.asset";
        const int ShadowRes = 512;
        const int RayRes = 256;
        const int CausticRes = 128;
        const float FixedScale = 4096.0f;
        const int SceneSize = 256;
        const int TimingSize = 2048;
        const int BatchCount = 16;

        static readonly int ShadowColorId = Shader.PropertyToID("_TransparentShadowColorTexture");
        static readonly int ShadowDepthId = Shader.PropertyToID("_TransparentShadowDepthTexture");
        static readonly int RecvDepthId = Shader.PropertyToID("_TransparentShadowReceiverDepthTexture");
        static readonly int CausticTexId = Shader.PropertyToID("_TransparentCausticTexture");
        static readonly int CausticAccumId = Shader.PropertyToID("_CausticAccum");
        static readonly int WorldToLightId = Shader.PropertyToID("_TransparentShadowWorldToLight");
        static readonly int BoundsId = Shader.PropertyToID("_TransparentShadowParams");
        static readonly int DepthParamsId = Shader.PropertyToID("_TransparentShadowDepth");
        static readonly int DispatchParamsId = Shader.PropertyToID("_CausticDispatchParams");
        static readonly int MainLightPosId = Shader.PropertyToID("_MainLightPosition");

        struct PresetSpec
        {
            public int index;
            public float rough, n2, disp, d, n1, sigma, scatter, tir, var;
            public Vector3 abs;
        }

        static readonly PresetSpec[] ShowcasePresets =
        {
            // 0: Soap Bubble (zero lens, thin film)
            new PresetSpec { index = 0, rough = 0.10f, n2 = 1.00f, disp = 0.000f, d = 420.0f, n1 = 1.33f, sigma = 8.0f,  abs = new Vector3(0.00f, 0.00f, 0.00f), scatter = 0.00f, tir = 0.00f, var = 0.55f },
            // 2: Frosted Glass (rough medium IOR)
            new PresetSpec { index = 2, rough = 0.46f, n2 = 1.52f, disp = 0.008f, d = 0.0f,   n1 = 1.52f, sigma = 0.0f,  abs = new Vector3(0.09f, 0.03f, 0.04f), scatter = 0.00f, tir = 0.15f, var = 0.00f },
            // 4: Cloudy Ice (IOR 1.31, strong focal spot at ground)
            new PresetSpec { index = 4, rough = 0.34f, n2 = 1.31f, disp = 0.012f, d = 0.0f,   n1 = 1.31f, sigma = 0.0f,  abs = new Vector3(0.38f, 0.11f, 0.04f), scatter = 1.65f, tir = 0.25f, var = 0.00f },
            // 3: Amethyst Crystal (high IOR + dispersion)
            new PresetSpec { index = 3, rough = 0.12f, n2 = 1.78f, disp = 0.055f, d = 0.0f,   n1 = 1.78f, sigma = 0.0f,  abs = new Vector3(0.42f, 1.55f, 0.20f), scatter = 0.06f, tir = 0.82f, var = 0.00f },
        };

        [MenuItem("Tools/Neural Transparent/Benchmark T4.6 (Analytic vs Neural)")]
        public static void Run()
        {
            var neuralCasterShader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/UnifiedTransparentT45.shader");
            var analyticCasterShader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/AnalyticShadowCasterT45.shader");
            var benchRecvShader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/ShadowBenchmarkT45.shader");
            var splatCS = AssetDatabase.LoadAssetAtPath<ComputeShader>($"{Root}/Runtime/CausticSplatT45.compute");
            var momentTex = AssetDatabase.LoadAssetAtPath<Texture2D>(MomentAssetPath);

            if (!neuralCasterShader || !analyticCasterShader || !benchRecvShader || !splatCS || !momentTex)
                throw new InvalidOperationException("T4.6 benchmark shaders or assets unavailable");

            int kClear = splatCS.FindKernel("CSClearCaustic");
            int kSplat = splatCS.FindKernel("CSSplatCaustics");
            int kResolve = splatCS.FindKernel("CSResolveCaustics");

            var neuralCachedMat = new Material(neuralCasterShader);
            neuralCachedMat.SetTexture("_MomentTable", momentTex);
            neuralCachedMat.SetFloat("_UseMomentCache", 1f);
            neuralCachedMat.EnableKeyword("_T2_MOMENT_CACHE");

            var neuralLiveMat = new Material(neuralCasterShader);
            neuralLiveMat.SetFloat("_UseMomentCache", 0f);
            neuralLiveMat.DisableKeyword("_T2_MOMENT_CACHE");

            var analyticCasterMat = new Material(analyticCasterShader);
            var recvMat = new Material(benchRecvShader);

            Directory.CreateDirectory(Folder);
            var previous = RenderTexture.active;

            try
            {
                int pNC_Col = neuralCachedMat.FindPass("TransparentShadowColor");
                int pNC_Dep = neuralCachedMat.FindPass("TransparentShadowDepthRG");
                int pAC_Col = analyticCasterMat.FindPass("TransparentShadowColor");
                int pAC_Dep = analyticCasterMat.FindPass("TransparentShadowDepthRG");
                int pR_Fwd = recvMat.FindPass("Forward");
                int pR_Micro = recvMat.FindPass("MicrobenchFullscreen");
                int pR_Dep = recvMat.FindPass("LightSpaceReceiverDepth");

                ShaderUtil.CompilePass(neuralCachedMat, pNC_Col, true);
                ShaderUtil.CompilePass(neuralCachedMat, pNC_Dep, true);
                ShaderUtil.CompilePass(neuralLiveMat, pNC_Col, true);
                ShaderUtil.CompilePass(analyticCasterMat, pAC_Col, true);
                ShaderUtil.CompilePass(analyticCasterMat, pAC_Dep, true);
                ShaderUtil.CompilePass(recvMat, pR_Fwd, true);
                ShaderUtil.CompilePass(recvMat, pR_Micro, true);
                ShaderUtil.CompilePass(recvMat, pR_Dep, true);

                ThinFilmT10Check.CheckShader(neuralCasterShader);
                ThinFilmT10Check.CheckShader(analyticCasterShader);
                ThinFilmT10Check.CheckShader(benchRecvShader);

                RunVisualAndBenchSuite(
                    neuralCachedMat, neuralLiveMat, analyticCasterMat, recvMat,
                    splatCS, kClear, kSplat, kResolve,
                    pNC_Col, pNC_Dep, pAC_Col, pAC_Dep, pR_Micro, pR_Dep);

                ThinFilmT10Check.CheckShader(neuralCasterShader);
                ThinFilmT10Check.CheckShader(analyticCasterShader);
                ThinFilmT10Check.CheckShader(benchRecvShader);

                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                var urp = UniversalRenderPipeline.asset;
                File.WriteAllText(Path.Combine(Folder, "device.txt"),
                    $"{device}\n{urp.name} / ToonOutlineDemoRenderer / scale {urp.renderScale} / {QualitySettings.activeColorSpace}");
                Debug.Log($"T4.6 analytic-vs-neural transparent shadow benchmark complete on {device}");
            }
            finally
            {
                Shader.SetGlobalVector(DepthParamsId, Vector4.zero);
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(neuralCachedMat);
                UnityEngine.Object.DestroyImmediate(neuralLiveMat);
                UnityEngine.Object.DestroyImmediate(analyticCasterMat);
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

        static void ApplyAnalyticPreset(Material m, PresetSpec p)
        {
            m.SetFloat("_Roughness", p.rough);
            m.SetFloat("_BulkIOR", p.n2);
            m.SetFloat("_Dispersion", p.disp);
            m.SetVector("_BodyAbsorption", new Vector4(p.abs.x, p.abs.y, p.abs.z, 0));
            m.SetFloat("_ApproxThickness", 0.50f);
        }

        static void RunVisualAndBenchSuite(
            Material neuralCachedMat, Material neuralLiveMat, Material analyticCasterMat, Material recvMat,
            ComputeShader splatCS, int kClear, int kSplat, int kResolve,
            int pNC_Col, int pNC_Dep, int pAC_Col, int pAC_Dep, int pR_Micro, int pR_Dep)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var shadowColorRt = new RenderTexture(ShadowRes, ShadowRes, 0, GraphicsFormat.R16G16B16A16_SFloat)
            { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            shadowColorRt.Create();

            var shadowDepthRgRt = new RenderTexture(ShadowRes, ShadowRes, 0, GraphicsFormat.R16G16_SFloat)
            { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            shadowDepthRgRt.Create();

            var recvDepthRt = new RenderTexture(ShadowRes, ShadowRes, 0, GraphicsFormat.R16_SFloat)
            { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            recvDepthRt.Create();

            var causticRt = new RenderTexture(CausticRes, CausticRes, 0, GraphicsFormat.R16G16B16A16_SFloat)
            { enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            causticRt.Create();

            var causticAccum = new ComputeBuffer(CausticRes * CausticRes * 3, sizeof(uint));

            var bgSnap = new RenderTexture(SceneSize, SceneSize, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            { useMipMap = true, autoGenerateMips = true, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
            bgSnap.Create();

            var visRt = RenderTexture.GetTemporary(SceneSize, SceneSize, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var timRt = RenderTexture.GetTemporary(TimingSize, TimingSize, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var px = new Texture2D(SceneSize, SceneSize, TextureFormat.RGBAFloat, false, true);
            var probe = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true);
            var previous = RenderTexture.active;

            try
            {
                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                SceneManager.MoveGameObjectToScene(ground, scene);
                ground.transform.position = Vector3.zero;
                ground.transform.localScale = new Vector3(0.80f, 1.0f, 0.80f);
                var groundRend = ground.GetComponent<Renderer>();
                groundRend.sharedMaterial = recvMat;
                var groundMesh = ground.GetComponent<MeshFilter>().sharedMesh;

                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.transform.position = new Vector3(0.0f, 0.78f, 0.0f);
                var sphereRend = sphere.GetComponent<Renderer>();
                sphereRend.sharedMaterial = neuralCachedMat;
                var sphereMesh = sphere.GetComponent<MeshFilter>().sharedMesh;

                var lightGo = new GameObject("Sun");
                SceneManager.MoveGameObjectToScene(lightGo, scene);
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 2.6f;
                light.color = new Color(1.0f, 0.98f, 0.95f);
                light.shadows = LightShadows.None;
                lightGo.transform.rotation = Quaternion.Euler(56f, -26f, 0f);

                var camGo = new GameObject("Cam");
                SceneManager.MoveGameObjectToScene(camGo, scene);
                var cam = camGo.AddComponent<Camera>();
                cam.scene = scene;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.11f, 0.12f, 0.15f, 1f);
                cam.fieldOfView = 35f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 50f;
                cam.aspect = 1.0f;
                camGo.transform.position = new Vector3(0.0f, 2.30f, -3.10f);
                camGo.transform.LookAt(new Vector3(0.12f, 0.25f, 0.0f));
                ThinFilmBSDFCheck.SelectIsolatedRenderer(cam);

                recvMat.SetFloat("_StencilStepUV", 4.0f / ShadowRes);
                recvMat.SetFloat("_CausticTexelUV", 1.0f / CausticRes);
                recvMat.SetFloat("_BenchPlaneExtent", 0.95f);

                void SetupLightParams(out Matrix4x4 w2l, out Vector4 boundsVec, out Vector4 depthParams, out Vector4 dispatchParams)
                {
                    w2l = light.transform.worldToLocalMatrix;
                    Bounds b = sphereRend.bounds;
                    b.Expand(0.8f);
                    float minX = float.MaxValue, maxX = float.MinValue;
                    float minY = float.MaxValue, maxY = float.MinValue;
                    float minZ = float.MaxValue, maxZ = float.MinValue;
                    for (int i = 0; i < 8; i++)
                    {
                        Vector3 corner = b.center + new Vector3(
                            (i & 1) == 0 ? -b.extents.x : b.extents.x,
                            (i & 2) == 0 ? -b.extents.y : b.extents.y,
                            (i & 4) == 0 ? -b.extents.z : b.extents.z);
                        Vector3 p = w2l.MultiplyPoint3x4(corner);
                        minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                        minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y);
                        minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
                    }
                    float maxExtent = Mathf.Max(0.01f, Mathf.Max(maxX - minX, maxY - minY) * 1.35f);
                    boundsVec = new Vector4((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, maxExtent, maxExtent);
                    depthParams = new Vector4(minZ - 4.0f, maxZ + 4.0f, 1.0f, 0.002f);
                    dispatchParams = new Vector4(RayRes, CausticRes, ShadowRes, FixedScale);
                }

                void RecordShadowGen(CommandBuffer cmd, Material cMat, int pCol, int pDep, bool runSplat,
                    Matrix4x4 w2l, Vector4 boundsVec, Vector4 depthParams, Vector4 dispatchParams)
                {
                    Vector3 lDir = -light.transform.forward;
                    cmd.SetGlobalMatrix(WorldToLightId, w2l);
                    cmd.SetGlobalVector(BoundsId, boundsVec);
                    cmd.SetGlobalVector(DepthParamsId, depthParams);
                    cmd.SetGlobalVector(MainLightPosId, new Vector4(lDir.x, lDir.y, lDir.z, 0.0f));

                    cmd.SetRenderTarget(shadowColorRt);
                    cmd.ClearRenderTarget(false, true, Color.white);
                    cmd.DrawMesh(sphereMesh, sphere.transform.localToWorldMatrix, cMat, 0, pCol);

                    cmd.SetRenderTarget(shadowDepthRgRt);
                    cmd.ClearRenderTarget(false, true, Color.white);
                    cmd.DrawMesh(sphereMesh, sphere.transform.localToWorldMatrix, cMat, 0, pDep);

                    cmd.SetGlobalTexture(ShadowColorId, shadowColorRt);
                    cmd.SetGlobalTexture(ShadowDepthId, shadowDepthRgRt);

                    if (runSplat)
                    {
                        cmd.SetRenderTarget(recvDepthRt);
                        cmd.ClearRenderTarget(false, true, Color.white);
                        cmd.DrawMesh(groundMesh, ground.transform.localToWorldMatrix, recvMat, 0, pR_Dep);

                        cmd.SetComputeVectorParam(splatCS, BoundsId, boundsVec);
                        cmd.SetComputeVectorParam(splatCS, DepthParamsId, depthParams);
                        cmd.SetComputeVectorParam(splatCS, DispatchParamsId, dispatchParams);

                        cmd.SetComputeBufferParam(splatCS, kClear, CausticAccumId, causticAccum);
                        cmd.DispatchCompute(splatCS, kClear, Mathf.CeilToInt((CausticRes * CausticRes * 3) / 64.0f), 1, 1);

                        cmd.SetComputeTextureParam(splatCS, kSplat, ShadowColorId, shadowColorRt);
                        cmd.SetComputeTextureParam(splatCS, kSplat, ShadowDepthId, shadowDepthRgRt);
                        cmd.SetComputeTextureParam(splatCS, kSplat, RecvDepthId, recvDepthRt);
                        cmd.SetComputeBufferParam(splatCS, kSplat, CausticAccumId, causticAccum);
                        cmd.DispatchCompute(splatCS, kSplat, RayRes / 8, RayRes / 8, 1);

                        cmd.SetComputeBufferParam(splatCS, kResolve, CausticAccumId, causticAccum);
                        cmd.SetComputeTextureParam(splatCS, kResolve, CausticTexId, causticRt);
                        cmd.DispatchCompute(splatCS, kResolve, CausticRes / 8, CausticRes / 8, 1);
                        cmd.SetGlobalTexture(CausticTexId, causticRt);
                    }
                }

                // ── 1. Visual comparison: 4 showcase materials x 5 shadow methods ──
                SetupLightParams(out var w2l, out var boundsVec, out var depthParams, out var dispatchParams);
                using (var fs = new FileStream(Path.Combine(Folder, "visuals.bin"), FileMode.Create))
                {
                    for (int m = 0; m < ShowcasePresets.Length; m++)
                    {
                        ApplyPreset(neuralCachedMat, ShowcasePresets[m]);
                        var cmd = new CommandBuffer();
                        RecordShadowGen(cmd, neuralCachedMat, pNC_Col, pNC_Dep, true, w2l, boundsVec, depthParams, dispatchParams);
                        Graphics.ExecuteCommandBuffer(cmd);
                        cmd.Release();

                        for (int mode = 0; mode < 5; mode++)
                        {
                            recvMat.SetFloat("_BenchMode", mode);
                            sphere.SetActive(false);
                            cam.targetTexture = bgSnap;
                            cam.Render();
                            sphere.SetActive(true);
                            neuralCachedMat.SetTexture("_BackgroundTex", bgSnap);
                            neuralCachedMat.SetFloat("_HasBackgroundTex", 1f);
                            neuralCachedMat.SetFloat("_BackgroundMaxMip", Mathf.Floor(Mathf.Log(SceneSize, 2f)));
                            cam.targetTexture = visRt;
                            cam.Render();
                            RenderTexture.active = visRt;
                            px.ReadPixels(new Rect(0, 0, SceneSize, SceneSize), 0, 0, false);
                            px.Apply(false, false);
                            byte[] raw = px.GetRawTextureData();
                            fs.Write(raw, 0, raw.Length);
                        }
                    }
                }

                // Setup Frosted Glass / Ice (active caustic across ground) for GPU timing benchmarks
                ApplyPreset(neuralCachedMat, ShowcasePresets[1]); // Frosted Glass (IOR 1.52, active caustics + roughness)
                ApplyPreset(neuralLiveMat, ShowcasePresets[1]);
                ApplyAnalyticPreset(analyticCasterMat, ShowcasePresets[1]);

                var initCmd = new CommandBuffer();
                RecordShadowGen(initCmd, neuralCachedMat, pNC_Col, pNC_Dep, true, w2l, boundsVec, depthParams, dispatchParams);
                Graphics.ExecuteCommandBuffer(initCmd);
                initCmd.Release();

                var sw = new Stopwatch();

                // ── 2. Caster & Splat 16x-Batched GPU Microbenchmark (amortized ms = elapsed / 16) ──
                var casterCmds = new (string name, CommandBuffer cmd, RenderTexture syncRt)[]
                {
                    ("Caster_Analytic_FresnelBeer_512", BuildBatchedCaster(analyticCasterMat, pAC_Col, pAC_Dep, false), shadowColorRt),
                    ("Caster_Neural_T2Cached_512",      BuildBatchedCaster(neuralCachedMat, pNC_Col, pNC_Dep, false),   shadowColorRt),
                    ("Caster_Neural_T2Live48_512",      BuildBatchedCaster(neuralLiveMat, pNC_Col, pNC_Dep, false),     shadowColorRt),
                    ("Splat_Compute_256x256_to_128",    BuildBatchedSplatOnly(),                                        causticRt),
                };

                CommandBuffer BuildBatchedCaster(Material cMat, int pCol, int pDep, bool runSplat)
                {
                    var cb = new CommandBuffer();
                    for (int b = 0; b < BatchCount; b++)
                        RecordShadowGen(cb, cMat, pCol, pDep, runSplat, w2l, boundsVec, depthParams, dispatchParams);
                    return cb;
                }

                CommandBuffer BuildBatchedSplatOnly()
                {
                    var cb = new CommandBuffer();
                    cb.SetComputeVectorParam(splatCS, BoundsId, boundsVec);
                    cb.SetComputeVectorParam(splatCS, DepthParamsId, depthParams);
                    cb.SetComputeVectorParam(splatCS, DispatchParamsId, dispatchParams);
                    for (int b = 0; b < BatchCount; b++)
                    {
                        cb.SetComputeBufferParam(splatCS, kClear, CausticAccumId, causticAccum);
                        cb.DispatchCompute(splatCS, kClear, Mathf.CeilToInt((CausticRes * CausticRes * 3) / 64.0f), 1, 1);
                        cb.SetComputeTextureParam(splatCS, kSplat, ShadowColorId, shadowColorRt);
                        cb.SetComputeTextureParam(splatCS, kSplat, ShadowDepthId, shadowDepthRgRt);
                        cb.SetComputeTextureParam(splatCS, kSplat, RecvDepthId, recvDepthRt);
                        cb.SetComputeBufferParam(splatCS, kSplat, CausticAccumId, causticAccum);
                        cb.DispatchCompute(splatCS, kSplat, RayRes / 8, RayRes / 8, 1);
                        cb.SetComputeBufferParam(splatCS, kResolve, CausticAccumId, causticAccum);
                        cb.SetComputeTextureParam(splatCS, kResolve, CausticTexId, causticRt);
                        cb.DispatchCompute(splatCS, kResolve, CausticRes / 8, CausticRes / 8, 1);
                    }
                    return cb;
                }

                for (int w = 0; w < 6; w++)
                    foreach (var c in casterCmds)
                    {
                        Graphics.ExecuteCommandBuffer(c.cmd);
                        RenderTexture.active = c.syncRt;
                        probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
                    }

                var casterLines = new List<string> { "case,round,sample,ms_per_pass" };
                for (int round = 0; round < 6; round++)
                {
                    for (int idx = 0; idx < casterCmds.Length; idx++)
                    {
                        var c = (round & 1) == 0 ? casterCmds[idx] : casterCmds[casterCmds.Length - 1 - idx];
                        for (int s = 0; s < 12; s++)
                        {
                            sw.Restart();
                            Graphics.ExecuteCommandBuffer(c.cmd);
                            RenderTexture.active = c.syncRt;
                            probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
                            sw.Stop();
                            casterLines.Add($"{c.name},{round},{s},{sw.Elapsed.TotalMilliseconds / BatchCount:F5}");
                        }
                    }
                }
                File.WriteAllLines(Path.Combine(Folder, "timing_caster.csv"), casterLines);
                foreach (var c in casterCmds) c.cmd.Release();

                // Re-populate shadow maps cleanly after caster microbench
                var refreshCmd = new CommandBuffer();
                RecordShadowGen(refreshCmd, neuralCachedMat, pNC_Col, pNC_Dep, true, w2l, boundsVec, depthParams, dispatchParams);
                Graphics.ExecuteCommandBuffer(refreshCmd);
                refreshCmd.Release();

                // ── 3. Receiver 16x-Batched 2048^2 Fullscreen GPU Microbenchmark (pure per-pass ALU + Texture!) ──
                var recvModes = new (string name, int mode)[]
                {
                    ("AnalyticT1_FresnelBeer_1Tap",    0),
                    ("AnalyticT2_JacobianCaustic_5Tap",1),
                    ("AnalyticT3_SplatAnalyticFilter", 2),
                    ("NeuralT4_LocalMLP_5Tap",         3),
                    ("NeuralT45_SplatNeuralFilter",    4),
                };

                var recvMicroCmd = new CommandBuffer();
                recvMicroCmd.SetRenderTarget(timRt);
                for (int b = 0; b < BatchCount; b++)
                    recvMicroCmd.DrawProcedural(Matrix4x4.identity, recvMat, pR_Micro, MeshTopology.Triangles, 3);

                for (int w = 0; w < 6; w++)
                    foreach (var rm in recvModes)
                    {
                        recvMat.SetFloat("_BenchMode", rm.mode);
                        Graphics.ExecuteCommandBuffer(recvMicroCmd);
                        RenderTexture.active = timRt;
                        probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
                    }

                var microLines = new List<string> { "case,round,sample,ms_per_pass" };
                for (int round = 0; round < 6; round++)
                {
                    for (int idx = 0; idx < recvModes.Length; idx++)
                    {
                        var rm = (round & 1) == 0 ? recvModes[idx] : recvModes[recvModes.Length - 1 - idx];
                        recvMat.SetFloat("_BenchMode", rm.mode);
                        for (int s = 0; s < 12; s++)
                        {
                            sw.Restart();
                            Graphics.ExecuteCommandBuffer(recvMicroCmd);
                            RenderTexture.active = timRt;
                            probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
                            sw.Stop();
                            microLines.Add($"{rm.name},{round},{s},{sw.Elapsed.TotalMilliseconds / BatchCount:F5}");
                        }
                    }
                }
                File.WriteAllLines(Path.Combine(Folder, "timing_receiver_micro.csv"), microLines);
                recvMicroCmd.Release();

                // ── 4. End-to-End Single-Frame URP Full Pipeline (512^2 Caster + [Splat] + 2048^2 3D Receiver) ──
                sphere.SetActive(false); // Benchmark receiver + shadow gen cleanly without forward sphere
                var e2eCases = new (string name, int mode, CommandBuffer genCmd)[]
                {
                    ("E2E_AnalyticT1_FresnelBeer",      0, BuildSingleGen(analyticCasterMat, pAC_Col, pAC_Dep, false)),
                    ("E2E_AnalyticT2_Jacobian5Tap",     1, BuildSingleGen(analyticCasterMat, pAC_Col, pAC_Dep, false)),
                    ("E2E_AnalyticT3_SplatAnalytic",    2, BuildSingleGen(analyticCasterMat, pAC_Col, pAC_Dep, true)),
                    ("E2E_NeuralT4_LocalMLP_Cached",    3, BuildSingleGen(neuralCachedMat,   pNC_Col, pNC_Dep, false)),
                    ("E2E_NeuralT45_SplatNeural_Cached",4, BuildSingleGen(neuralCachedMat,   pNC_Col, pNC_Dep, true)),
                };

                CommandBuffer BuildSingleGen(Material cMat, int pCol, int pDep, bool runSplat)
                {
                    var cb = new CommandBuffer();
                    RecordShadowGen(cb, cMat, pCol, pDep, runSplat, w2l, boundsVec, depthParams, dispatchParams);
                    return cb;
                }

                for (int w = 0; w < 6; w++)
                    foreach (var ec in e2eCases)
                    {
                        Graphics.ExecuteCommandBuffer(ec.genCmd);
                        recvMat.SetFloat("_BenchMode", ec.mode);
                        cam.targetTexture = timRt;
                        cam.Render();
                        RenderTexture.active = timRt;
                        probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
                    }

                var e2eLines = new List<string> { "case,round,sample,ms" };
                for (int round = 0; round < 6; round++)
                {
                    for (int idx = 0; idx < e2eCases.Length; idx++)
                    {
                        var ec = (round & 1) == 0 ? e2eCases[idx] : e2eCases[e2eCases.Length - 1 - idx];
                        recvMat.SetFloat("_BenchMode", ec.mode);
                        for (int s = 0; s < 12; s++)
                        {
                            sw.Restart();
                            Graphics.ExecuteCommandBuffer(ec.genCmd);
                            cam.targetTexture = timRt;
                            cam.Render();
                            RenderTexture.active = timRt;
                            probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
                            sw.Stop();
                            e2eLines.Add($"{ec.name},{round},{s},{sw.Elapsed.TotalMilliseconds:F4}");
                        }
                    }
                }
                File.WriteAllLines(Path.Combine(Folder, "timing_e2e_frame.csv"), e2eLines);
                foreach (var ec in e2eCases) ec.genCmd.Release();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(visRt);
                RenderTexture.ReleaseTemporary(timRt);
                UnityEngine.Object.DestroyImmediate(px);
                UnityEngine.Object.DestroyImmediate(probe);
                causticAccum.Release();
                shadowColorRt.Release(); UnityEngine.Object.DestroyImmediate(shadowColorRt);
                shadowDepthRgRt.Release(); UnityEngine.Object.DestroyImmediate(shadowDepthRgRt);
                recvDepthRt.Release(); UnityEngine.Object.DestroyImmediate(recvDepthRt);
                causticRt.Release(); UnityEngine.Object.DestroyImmediate(causticRt);
                bgSnap.Release(); UnityEngine.Object.DestroyImmediate(bgSnap);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
