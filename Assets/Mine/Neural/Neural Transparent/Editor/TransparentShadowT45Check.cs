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
    /// Verify T4.5 upgraded isolated shadow pipeline closing all 3 gaps:
    ///   Gap 1: RG16F dual-surface depth (R = zFront, G = 1 - zBack)
    ///   Gap 2: ComputeShader sparse double-refraction forward splat + neural caustic filter
    ///   Gap 3: Light-space orthographic shadow frustum culling (off-screen casters project cleanly)
    /// </summary>
    public static class TransparentShadowT45Check
    {
        const string Root = ThinFilmT10Check.Root;
        const string Folder = Root + "/Offline~/results/T45/gpu";
        const string MomentAssetPath = Root + "/Runtime/T2PresetMoments.asset";
        const int ShadowRes = 512;
        const int RayRes = 256;
        const int CausticRes = 128;
        const float FixedScale = 4096.0f;
        const int SceneSize = 256;
        const int TimingSize = 2048;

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

        static readonly PresetSpec[] Presets =
        {
            new PresetSpec { index = 0, rough = 0.10f, n2 = 1.00f, disp = 0.000f, d = 420.0f, n1 = 1.33f, sigma = 8.0f,  abs = new Vector3(0.00f, 0.00f, 0.00f), scatter = 0.00f, tir = 0.00f, var = 0.55f },
            new PresetSpec { index = 1, rough = 0.28f, n2 = 1.33f, disp = 0.000f, d = 780.0f, n1 = 1.50f, sigma = 32.0f, abs = new Vector3(0.18f, 0.20f, 0.22f), scatter = 0.00f, tir = 0.00f, var = 0.45f },
            new PresetSpec { index = 2, rough = 0.46f, n2 = 1.52f, disp = 0.008f, d = 0.0f,   n1 = 1.52f, sigma = 0.0f,  abs = new Vector3(0.09f, 0.03f, 0.04f), scatter = 0.00f, tir = 0.15f, var = 0.00f },
            new PresetSpec { index = 3, rough = 0.12f, n2 = 1.78f, disp = 0.055f, d = 0.0f,   n1 = 1.78f, sigma = 0.0f,  abs = new Vector3(0.42f, 1.55f, 0.20f), scatter = 0.06f, tir = 0.82f, var = 0.00f },
            new PresetSpec { index = 4, rough = 0.34f, n2 = 1.31f, disp = 0.012f, d = 0.0f,   n1 = 1.31f, sigma = 0.0f,  abs = new Vector3(0.38f, 0.11f, 0.04f), scatter = 1.65f, tir = 0.25f, var = 0.00f },
            new PresetSpec { index = 5, rough = 0.16f, n2 = 1.85f, disp = 0.060f, d = 340.0f, n1 = 2.12f, sigma = 6.0f,  abs = new Vector3(0.16f, 0.42f, 0.12f), scatter = 0.10f, tir = 0.78f, var = 0.25f },
        };

        [MenuItem("Tools/Neural Transparent/Check T4.5")]
        public static void Run() => RunInternal(measureTiming: true);

        static void RunInternal(bool measureTiming)
        {
            var casterShader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/UnifiedTransparentT45.shader");
            var recvShader = AssetDatabase.LoadAssetAtPath<Shader>($"{Root}/Runtime/ShadowReceiverT45.shader");
            var splatCS = AssetDatabase.LoadAssetAtPath<ComputeShader>($"{Root}/Runtime/CausticSplatT45.compute");
            var momentTex = AssetDatabase.LoadAssetAtPath<Texture2D>(MomentAssetPath);
            if (!casterShader || !casterShader.isSupported || !recvShader || !recvShader.isSupported || !splatCS || !momentTex)
                throw new InvalidOperationException("T4.5 shaders, compute shader, or T2PresetMoments.asset unavailable");

            int kClear = splatCS.FindKernel("CSClearCaustic");
            int kSplat = splatCS.FindKernel("CSSplatCaustics");
            int kResolve = splatCS.FindKernel("CSResolveCaustics");
            if (kClear < 0 || kSplat < 0 || kResolve < 0)
                throw new InvalidOperationException("CausticSplatT45.compute missing expected kernels");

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
                int pDepRG = casterMat.FindPass("TransparentShadowDepthRG");
                int pRecvFwd = recvMat.FindPass("Forward");
                int pRecvDep = recvMat.FindPass("LightSpaceReceiverDepth");
                if (pFwd < 0 || pCol < 0 || pDepRG < 0 || pRecvFwd < 0 || pRecvDep < 0)
                    throw new InvalidOperationException("T4.5 shader missing expected passes");

                ShaderUtil.CompilePass(casterMat, pFwd, true);
                ShaderUtil.CompilePass(casterMat, pCol, true);
                ShaderUtil.CompilePass(casterMat, pDepRG, true);
                ShaderUtil.CompilePass(recvMat, pRecvFwd, true);
                ShaderUtil.CompilePass(recvMat, pRecvDep, true);
                ThinFilmT10Check.CheckShader(casterShader);
                ThinFilmT10Check.CheckShader(recvShader);

                CaptureAllT45Suites(casterMat, recvMat, splatCS, kClear, kSplat, kResolve, pCol, pDepRG, pRecvDep);
                if (measureTiming)
                    MeasureT45Timing(casterMat, recvMat, splatCS, kClear, kSplat, kResolve, pCol, pDepRG, pRecvDep);

                ThinFilmT10Check.CheckShader(casterShader);
                ThinFilmT10Check.CheckShader(recvShader);

                string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
                var urp = UniversalRenderPipeline.asset;
                File.WriteAllText(Path.Combine(Folder, "device.txt"),
                    $"{device}\n{urp.name} / ToonOutlineDemoRenderer / scale {urp.renderScale} / {QualitySettings.activeColorSpace}");
                Debug.Log($"T4.5 upgraded shadow pipeline check complete on {device}");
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

        /// <summary>Build a flat-top, convex-bottom plano-convex dome mesh (R16F is blind to its flat light-facing top!).</summary>
        static Mesh CreatePlanoConvexMesh(float radius, float height, int rings = 20, int segs = 36)
        {
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var tris = new List<int>();

            // 1. Flat top cap at y = 0 (light enters flat!)
            int topCenter = verts.Count;
            verts.Add(Vector3.zero);
            norms.Add(Vector3.up);
            for (int s = 0; s <= segs; s++)
            {
                float a = (float)s / segs * Mathf.PI * 2f;
                verts.Add(new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius));
                norms.Add(Vector3.up);
            }
            for (int s = 0; s < segs; s++)
            {
                tris.Add(topCenter);
                tris.Add(topCenter + 1 + s + 1);
                tris.Add(topCenter + 1 + s);
            }

            // 2. Convex bottom dome from y = 0 down to y = -height (light exits curved dome!)
            int domeStart = verts.Count;
            for (int r = 0; r <= rings; r++)
            {
                float phi = (float)r / rings * (Mathf.PI * 0.5f); // 0 = equator, pi/2 = bottom pole
                float rad = Mathf.Cos(phi) * radius;
                float y = -Mathf.Sin(phi) * height;
                for (int s = 0; s <= segs; s++)
                {
                    float a = (float)s / segs * Mathf.PI * 2f;
                    Vector3 p = new Vector3(Mathf.Cos(a) * rad, y, Mathf.Sin(a) * rad);
                    Vector3 n = new Vector3(p.x / (radius * radius), p.y / (height * height), p.z / (radius * radius)).normalized;
                    verts.Add(p);
                    norms.Add(n);
                }
            }
            int stride = segs + 1;
            for (int r = 0; r < rings; r++)
            {
                for (int s = 0; s < segs; s++)
                {
                    int i0 = domeStart + r * stride + s;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    tris.Add(i0); tris.Add(i1); tris.Add(i2);
                    tris.Add(i1); tris.Add(i3); tris.Add(i2);
                }
            }

            var mesh = new Mesh { name = "PlanoConvexLensT45" };
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// Execute upgraded T4.5 light-space shadow pipeline:
        ///   1. RGBA16F ShadowColor (T_RGB + packed optics)
        ///   2. RG16F ShadowDepth (R = zFront, G = 1 - zBack) — Gap 1
        ///   3. R16F ReceiverDepth (opaque receiver light-space depth for arbitrary 3D surfaces)
        ///   4. ComputeShader sparse double-refraction forward splat -> RGBA16F CausticTex — Gap 2
        /// </summary>
        static void CaptureUpgradedShadowMaps(
            IReadOnlyList<Renderer> casters, Renderer receiver, Material casterMat, Material recvMat,
            int passColor, int passDepthRG, int passRecvDepth,
            ComputeShader splatCS, int kClear, int kSplat, int kResolve,
            Light mainLight, Bounds shadowVolumeWS,
            RenderTexture shadowColorRt, RenderTexture shadowDepthRgRt, RenderTexture recvDepthRt,
            ComputeBuffer causticAccum, RenderTexture causticRt)
        {
            Matrix4x4 worldToLight = mainLight.transform.worldToLocalMatrix;
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = shadowVolumeWS.center + new Vector3(
                    (i & 1) == 0 ? -shadowVolumeWS.extents.x : shadowVolumeWS.extents.x,
                    (i & 2) == 0 ? -shadowVolumeWS.extents.y : shadowVolumeWS.extents.y,
                    (i & 4) == 0 ? -shadowVolumeWS.extents.z : shadowVolumeWS.extents.z);
                Vector3 p = worldToLight.MultiplyPoint3x4(corner);
                minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y);
                minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
            }

            Vector2 center = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
            float maxExtent = Mathf.Max(0.01f, Mathf.Max(maxX - minX, maxY - minY) * 1.35f);
            Vector2 size = new Vector2(maxExtent, maxExtent);
            minZ -= 4.0f;
            maxZ += 4.0f;
            Vector4 boundsVec = new Vector4(center.x, center.y, size.x, size.y);
            Vector4 depthParams = new Vector4(minZ, maxZ, 1.0f, 0.002f);
            Vector4 dispatchParams = new Vector4(RayRes, CausticRes, ShadowRes, FixedScale);
            Vector3 lDir = -mainLight.transform.forward;

            var cmd = new CommandBuffer();
            cmd.SetGlobalMatrix(WorldToLightId, worldToLight);
            cmd.SetGlobalVector(BoundsId, boundsVec);
            cmd.SetGlobalVector(DepthParamsId, depthParams);
            cmd.SetGlobalVector(MainLightPosId, new Vector4(lDir.x, lDir.y, lDir.z, 0.0f));

            // 1. ShadowColor (RGBA16F)
            cmd.SetRenderTarget(shadowColorRt);
            cmd.ClearRenderTarget(false, true, Color.white);
            foreach (var r in casters)
                cmd.DrawMesh(r.GetComponent<MeshFilter>().sharedMesh, r.transform.localToWorldMatrix, casterMat, 0, passColor);

            // 2. ShadowDepthRG (RG16F: R=zFront, G=1-zBack, single BlendOp Min)
            cmd.SetRenderTarget(shadowDepthRgRt);
            cmd.ClearRenderTarget(false, true, Color.white);
            foreach (var r in casters)
                cmd.DrawMesh(r.GetComponent<MeshFilter>().sharedMesh, r.transform.localToWorldMatrix, casterMat, 0, passDepthRG);

            // 3. Opaque Receiver Light-Space Depth (R16F)
            cmd.SetRenderTarget(recvDepthRt);
            cmd.ClearRenderTarget(false, true, Color.white);
            cmd.DrawMesh(receiver.GetComponent<MeshFilter>().sharedMesh, receiver.transform.localToWorldMatrix, recvMat, 0, passRecvDepth);

            // 4. ComputeShader Sparse Double-Refraction Forward Splat + Resolve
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

            cmd.SetGlobalTexture(ShadowColorId, shadowColorRt);
            cmd.SetGlobalTexture(ShadowDepthId, shadowDepthRgRt);
            cmd.SetGlobalTexture(CausticTexId, causticRt);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
        }

        static void CaptureAllT45Suites(
            Material casterMat, Material recvMat,
            ComputeShader splatCS, int kClear, int kSplat, int kResolve,
            int passColor, int passDepthRG, int passRecvDepth)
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

            var rt = RenderTexture.GetTemporary(SceneSize, SceneSize, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var px = new Texture2D(SceneSize, SceneSize, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;
            Mesh planoMesh = null;

            try
            {
                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                SceneManager.MoveGameObjectToScene(ground, scene);
                ground.transform.position = Vector3.zero;
                ground.transform.localScale = new Vector3(0.80f, 1.0f, 0.80f);
                var groundRend = ground.GetComponent<Renderer>();
                groundRend.sharedMaterial = recvMat;

                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.transform.position = new Vector3(0.0f, 0.78f, 0.0f);
                var sphereRend = sphere.GetComponent<Renderer>();
                sphereRend.sharedMaterial = casterMat;

                // R16F-blind Plano-Convex Lens (flat top facing sun, convex bottom dome!)
                var planoGo = new GameObject("PlanoConvexLens");
                SceneManager.MoveGameObjectToScene(planoGo, scene);
                planoMesh = CreatePlanoConvexMesh(0.55f, 0.55f);
                planoGo.AddComponent<MeshFilter>().sharedMesh = planoMesh;
                var planoRend = planoGo.AddComponent<MeshRenderer>();
                planoRend.sharedMaterial = casterMat;
                planoGo.transform.position = new Vector3(0.0f, 0.92f, 0.0f);
                planoGo.SetActive(false);

                var capsule = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                SceneManager.MoveGameObjectToScene(capsule, scene);
                capsule.transform.position = new Vector3(0.0f, 0.82f, 0.0f);
                capsule.transform.rotation = Quaternion.Euler(0, 0, 58f);
                capsule.transform.localScale = new Vector3(0.62f, 0.62f, 0.62f);
                var capsuleRend = capsule.GetComponent<Renderer>();
                capsuleRend.sharedMaterial = casterMat;
                capsule.SetActive(false);

                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                SceneManager.MoveGameObjectToScene(cube, scene);
                cube.transform.position = new Vector3(0.0f, 0.88f, 0.0f);
                cube.transform.rotation = Quaternion.Euler(28f, 38f, 22f);
                cube.transform.localScale = new Vector3(0.75f, 0.75f, 0.75f);
                var cubeRend = cube.GetComponent<Renderer>();
                cubeRend.sharedMaterial = casterMat;
                cube.SetActive(false);

                // Far distractor crystal for Gap 3 Light-Space Culling test
                var farCrystal = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(farCrystal, scene);
                farCrystal.transform.position = new Vector3(14.0f, 1.0f, 14.0f);
                var farRend = farCrystal.GetComponent<Renderer>();
                farRend.sharedMaterial = casterMat;
                farCrystal.SetActive(false);

                var lightGo = new GameObject("Sun");
                SceneManager.MoveGameObjectToScene(lightGo, scene);
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 2.6f;
                light.color = new Color(1.0f, 0.98f, 0.95f);
                light.shadows = LightShadows.None;
                lightGo.transform.rotation = Quaternion.Euler(58f, -26f, 0f);

                var camGo = new GameObject("Cam");
                SceneManager.MoveGameObjectToScene(camGo, scene);
                var cam = camGo.AddComponent<Camera>();
                cam.scene = scene;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.11f, 0.12f, 0.15f, 1f);
                cam.fieldOfView = 36f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 50f;
                cam.aspect = 1.0f;
                camGo.transform.position = new Vector3(0.0f, 2.35f, -3.15f);
                camGo.transform.LookAt(new Vector3(0.12f, 0.25f, 0.0f));
                ThinFilmBSDFCheck.SelectIsolatedRenderer(cam);

                // Dedicated orthographic culling camera aligned with light (Gap 3: Shadow-Space Culling)
                var lightCullGo = new GameObject("LightShadowCullCam");
                SceneManager.MoveGameObjectToScene(lightCullGo, scene);
                var lightCullCam = lightCullGo.AddComponent<Camera>();
                lightCullCam.scene = scene;
                lightCullCam.orthographic = true;
                lightCullCam.aspect = 1.0f;
                lightCullCam.nearClipPlane = 0.1f;
                lightCullCam.farClipPlane = 24.0f;
                lightCullCam.enabled = false;

                recvMat.SetFloat("_StencilStepUV", 4.0f / ShadowRes);
                recvMat.SetFloat("_CausticTexelUV", 1.0f / CausticRes);

                byte[] RenderFrame(GameObject activeCaster, int shadowMode, bool hideCasterInBg = true)
                {
                    recvMat.SetFloat("_ShadowMode", shadowMode);
                    if (activeCaster != null && hideCasterInBg)
                        activeCaster.SetActive(false);
                    cam.targetTexture = bgSnap;
                    cam.Render();
                    if (activeCaster != null)
                        activeCaster.SetActive(true);
                    casterMat.SetTexture("_BackgroundTex", bgSnap);
                    casterMat.SetFloat("_HasBackgroundTex", 1f);
                    casterMat.SetFloat("_BackgroundMaxMip", Mathf.Floor(Mathf.Log(SceneSize, 2f)));
                    cam.targetTexture = rt;
                    cam.Render();
                    RenderTexture.active = rt;
                    px.ReadPixels(new Rect(0, 0, SceneSize, SceneSize), 0, 0, false);
                    px.Apply(false, false);
                    return px.GetRawTextureData();
                }

                // ── Suite 1: 6 materials x 3 modes (T4 Old R16F / T4.5 Raw Splat / T4.5 Hybrid Neural) ──
                using (var fs = new FileStream(Path.Combine(Folder, "materials.bin"), FileMode.Create))
                {
                    var casters1 = new List<Renderer> { sphereRend };
                    for (int m = 0; m < Presets.Length; m++)
                    {
                        ApplyPreset(casterMat, Presets[m]);
                        Bounds vol = sphereRend.bounds;
                        vol.Expand(0.8f);
                        CaptureUpgradedShadowMaps(casters1, groundRend, casterMat, recvMat,
                            passColor, passDepthRG, passRecvDepth, splatCS, kClear, kSplat, kResolve,
                            light, vol, shadowColorRt, shadowDepthRgRt, recvDepthRt, causticAccum, causticRt);
                        if (m == 3)
                        {
                            // Verify Compute Splat actually executed and produced HDR caustic peak on Amethyst Crystal
                            var cTex = new Texture2D(CausticRes, CausticRes, TextureFormat.RGBAHalf, false, true);
                            RenderTexture.active = causticRt;
                            cTex.ReadPixels(new Rect(0, 0, CausticRes, CausticRes), 0, 0, false);
                            cTex.Apply(false, false);
                            var cols = cTex.GetPixels();
                            float cMax = 0f, cMean = 0f;
                            for (int k = 0; k < cols.Length; k++)
                            {
                                float v = Mathf.Max(cols[k].r, Mathf.Max(cols[k].g, cols[k].b));
                                if (v > cMax) cMax = v;
                                cMean += (cols[k].r + cols[k].g + cols[k].b) / 3f;
                            }
                            cMean /= cols.Length;
                            UnityEngine.Object.DestroyImmediate(cTex);
                            Debug.Log($"T4.5 ComputeSplat live readback (Amethyst): max={cMax:F3}, mean={cMean:F4}");
                            if (cMax < 1.25f)
                                throw new InvalidOperationException($"T4.5 ComputeSplat produced no caustic peak above unit light (max={cMax:F4})!");
                        }
                        for (int mode = 0; mode < 3; mode++)
                        {
                            byte[] raw = RenderFrame(sphere, mode);
                            fs.Write(raw, 0, raw.Length);
                        }
                    }
                }

                // ── Suite 2: 4-height dynamic focusing & non-local crossover sweep (Frosted/Crystal oblique sun) ──
                lightGo.transform.rotation = Quaternion.Euler(46f, -28f, 0f);
                ApplyPreset(casterMat, Presets[3]); // Amethyst Crystal
                float[] heights = { 0.55f, 0.80f, 1.15f, 1.65f };
                using (var fs = new FileStream(Path.Combine(Folder, "height_sweep.bin"), FileMode.Create))
                {
                    var casters1 = new List<Renderer> { sphereRend };
                    foreach (float h in heights)
                    {
                        sphere.transform.position = new Vector3(0.0f, h, 0.0f);
                        Bounds vol = sphereRend.bounds;
                        vol.Expand(1.4f);
                        CaptureUpgradedShadowMaps(casters1, groundRend, casterMat, recvMat,
                            passColor, passDepthRG, passRecvDepth, splatCS, kClear, kSplat, kResolve,
                            light, vol, shadowColorRt, shadowDepthRgRt, recvDepthRt, causticAccum, causticRt);
                        for (int mode = 0; mode < 3; mode++)
                        {
                            byte[] raw = RenderFrame(sphere, mode);
                            fs.Write(raw, 0, raw.Length);
                        }
                    }
                }
                lightGo.transform.rotation = Quaternion.Euler(58f, -26f, 0f);
                sphere.transform.position = new Vector3(0.0f, 0.78f, 0.0f);

                // ── Suite 3: 3 Challenging Shapes (Plano-Convex flat-front / Capsule / Tilted Cube), T4 Old vs T4.5 Hybrid ──
                sphere.SetActive(false);
                ApplyPreset(casterMat, Presets[5]); // Coated Crystal
                GameObject[] shapeObjs = { planoGo, capsule, cube };
                Renderer[] shapeRends = { planoRend, capsuleRend, cubeRend };
                using (var fs = new FileStream(Path.Combine(Folder, "shapes.bin"), FileMode.Create))
                {
                    for (int s = 0; s < shapeObjs.Length; s++)
                    {
                        shapeObjs[s].SetActive(true);
                        // For plano-convex lens, shine light straight down from top (90 deg pitch) so entry face is 100% flat!
                        lightGo.transform.rotation = s == 0 ? Quaternion.Euler(86f, 0f, 0f) : Quaternion.Euler(58f, -26f, 0f);
                        Bounds vol = shapeRends[s].bounds;
                        vol.Expand(0.8f);
                        CaptureUpgradedShadowMaps(new List<Renderer> { shapeRends[s] }, groundRend, casterMat, recvMat,
                            passColor, passDepthRG, passRecvDepth, splatCS, kClear, kSplat, kResolve,
                            light, vol, shadowColorRt, shadowDepthRgRt, recvDepthRt, causticAccum, causticRt);

                        // Mode 0: T4 Old R16F local MLP; Mode 2: T4.5 Full Hybrid
                        foreach (int mode in new[] { 0, 2 })
                        {
                            byte[] raw = RenderFrame(shapeObjs[s], mode);
                            fs.Write(raw, 0, raw.Length);
                        }
                        shapeObjs[s].SetActive(false);
                    }
                }

                // ── Suite 4: Gap 3 — Light-Space Shadow Culling vs Main-Camera Culling (Off-Screen Caster!) ──
                // Aim sun at 42 deg pitch from upper-left; place main camera zoomed onto visible ground center
                // so sphere is completely OUTSIDE main camera frustum, yet casts shadow + caustic into center of view!
                lightGo.transform.rotation = Quaternion.Euler(42f, 35f, 0f);
                Vector3 sunDir = lightGo.transform.forward; // direction light travels
                // Compute caster position along -sunDir from ground center (0, 0, 0) at distance 2.2
                Vector3 offscreenPos = -sunDir * 2.25f;
                sphere.SetActive(true);
                sphere.transform.position = offscreenPos;
                sphere.transform.localScale = Vector3.one * 1.15f;
                ApplyPreset(casterMat, Presets[3]); // Amethyst Crystal
                farCrystal.SetActive(true);

                // Frame visible ground tightly so offscreenPos is cleanly outside mainCam frustum
                cam.fieldOfView = 30f;
                camGo.transform.position = new Vector3(0.45f, 1.85f, -2.15f);
                camGo.transform.LookAt(new Vector3(0.0f, 0.0f, 0.0f));

                // Position light-space shadow culling camera covering the receiver area + back along sun ray
                lightCullGo.transform.rotation = lightGo.transform.rotation;
                lightCullGo.transform.position = -sunDir * 10.0f;
                lightCullCam.orthographicSize = 2.6f;

                Plane[] mainPlanes = GeometryUtility.CalculateFrustumPlanes(cam);
                Plane[] shadowPlanes = GeometryUtility.CalculateFrustumPlanes(lightCullCam);

                var allCandidates = new List<Renderer> { sphereRend, farRend };
                var keptByMainCam = new List<Renderer>();
                var keptByShadowFrustum = new List<Renderer>();
                foreach (var r in allCandidates)
                {
                    if (GeometryUtility.TestPlanesAABB(mainPlanes, r.bounds))
                        keptByMainCam.Add(r);
                    if (GeometryUtility.TestPlanesAABB(shadowPlanes, r.bounds))
                        keptByShadowFrustum.Add(r);
                }

                bool offscreenInMainCam = GeometryUtility.TestPlanesAABB(mainPlanes, sphereRend.bounds);
                bool offscreenInShadow = GeometryUtility.TestPlanesAABB(shadowPlanes, sphereRend.bounds);
                bool distractorInShadow = GeometryUtility.TestPlanesAABB(shadowPlanes, farRend.bounds);
                if (offscreenInMainCam || !offscreenInShadow || distractorInShadow)
                    throw new InvalidOperationException(
                        $"Gap 3 culling geometry check failed: offscreenInMain={offscreenInMainCam}, offscreenInShadow={offscreenInShadow}, distractorInShadow={distractorInShadow}");

                Bounds cullVol = new Bounds(Vector3.zero, new Vector3(3.2f, 3.2f, 3.2f));
                cullVol.Encapsulate(sphereRend.bounds);

                using (var fs = new FileStream(Path.Combine(Folder, "culling.bin"), FileMode.Create))
                {
                    // Pass A: Old Main-Camera Culling (drops off-screen caster!)
                    CaptureUpgradedShadowMaps(keptByMainCam, groundRend, casterMat, recvMat,
                        passColor, passDepthRG, passRecvDepth, splatCS, kClear, kSplat, kResolve,
                        light, cullVol, shadowColorRt, shadowDepthRgRt, recvDepthRt, causticAccum, causticRt);
                    byte[] rawMain = RenderFrame(null, 2, hideCasterInBg: false);
                    fs.Write(rawMain, 0, rawMain.Length);

                    // Pass B: New Light-Space Shadow Culling (keeps off-screen caster, culls far distractor!)
                    CaptureUpgradedShadowMaps(keptByShadowFrustum, groundRend, casterMat, recvMat,
                        passColor, passDepthRG, passRecvDepth, splatCS, kClear, kSplat, kResolve,
                        light, cullVol, shadowColorRt, shadowDepthRgRt, recvDepthRt, causticAccum, causticRt);
                    byte[] rawShadow = RenderFrame(null, 2, hideCasterInBg: false);
                    fs.Write(rawShadow, 0, rawShadow.Length);
                }

                File.WriteAllText(Path.Combine(Folder, "culling.json"),
                    "{\n" +
                    $"  \"offscreen_in_main_cam\": {(offscreenInMainCam ? "true" : "false")},\n" +
                    $"  \"offscreen_in_shadow_frustum\": {(offscreenInShadow ? "true" : "false")},\n" +
                    $"  \"distractor_culled_by_shadow_frustum\": {(!distractorInShadow ? "true" : "false")},\n" +
                    $"  \"main_cam_kept_count\": {keptByMainCam.Count},\n" +
                    $"  \"shadow_frustum_kept_count\": {keptByShadowFrustum.Count}\n" +
                    "}\n");
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(px);
                if (planoMesh) UnityEngine.Object.DestroyImmediate(planoMesh);
                causticAccum.Release();
                shadowColorRt.Release(); UnityEngine.Object.DestroyImmediate(shadowColorRt);
                shadowDepthRgRt.Release(); UnityEngine.Object.DestroyImmediate(shadowDepthRgRt);
                recvDepthRt.Release(); UnityEngine.Object.DestroyImmediate(recvDepthRt);
                causticRt.Release(); UnityEngine.Object.DestroyImmediate(causticRt);
                bgSnap.Release(); UnityEngine.Object.DestroyImmediate(bgSnap);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        static void MeasureT45Timing(
            Material casterMat, Material recvMat,
            ComputeShader splatCS, int kClear, int kSplat, int kResolve,
            int passColor, int passDepthRG, int passRecvDepth)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var shadowColorRt = new RenderTexture(ShadowRes, ShadowRes, 0, GraphicsFormat.R16G16B16A16_SFloat);
            shadowColorRt.Create();
            var shadowDepthRgRt = new RenderTexture(ShadowRes, ShadowRes, 0, GraphicsFormat.R16G16_SFloat);
            shadowDepthRgRt.Create();
            var recvDepthRt = new RenderTexture(ShadowRes, ShadowRes, 0, GraphicsFormat.R16_SFloat);
            recvDepthRt.Create();
            var causticRt = new RenderTexture(CausticRes, CausticRes, 0, GraphicsFormat.R16G16B16A16_SFloat) { enableRandomWrite = true };
            causticRt.Create();
            var causticAccum = new ComputeBuffer(CausticRes * CausticRes * 3, sizeof(uint));

            var rt = RenderTexture.GetTemporary(TimingSize, TimingSize, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var probe = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true);
            var previous = RenderTexture.active;

            try
            {
                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                SceneManager.MoveGameObjectToScene(ground, scene);
                ground.transform.position = Vector3.zero;
                ground.transform.localScale = new Vector3(0.8f, 1.0f, 0.8f);
                var groundRend = ground.GetComponent<Renderer>();
                groundRend.sharedMaterial = recvMat;

                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.transform.position = new Vector3(0.0f, 0.78f, 0.0f);
                var sphereRend = sphere.GetComponent<Renderer>();
                sphereRend.sharedMaterial = casterMat;
                ApplyPreset(casterMat, Presets[3]);

                var lightGo = new GameObject("Sun");
                SceneManager.MoveGameObjectToScene(lightGo, scene);
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 2.6f;
                light.shadows = LightShadows.None;
                lightGo.transform.rotation = Quaternion.Euler(58f, -26f, 0f);

                var camGo = new GameObject("Cam");
                SceneManager.MoveGameObjectToScene(camGo, scene);
                var cam = camGo.AddComponent<Camera>();
                cam.scene = scene;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.fieldOfView = 35f;
                cam.aspect = 1f;
                camGo.transform.position = new Vector3(0f, 2.2f, -2.5f);
                camGo.transform.LookAt(Vector3.zero);
                ThinFilmBSDFCheck.SelectIsolatedRenderer(cam);

                Bounds vol = sphereRend.bounds;
                vol.Expand(0.8f);
                CaptureUpgradedShadowMaps(new List<Renderer> { sphereRend }, groundRend, casterMat, recvMat,
                    passColor, passDepthRG, passRecvDepth, splatCS, kClear, kSplat, kResolve,
                    light, vol, shadowColorRt, shadowDepthRgRt, recvDepthRt, causticAccum, causticRt);
                sphere.SetActive(false);

                recvMat.SetFloat("_StencilStepUV", 4.0f / ShadowRes);
                recvMat.SetFloat("_CausticTexelUV", 1.0f / CausticRes);

                var splatCmd = new CommandBuffer();
                splatCmd.SetComputeBufferParam(splatCS, kClear, CausticAccumId, causticAccum);
                splatCmd.DispatchCompute(splatCS, kClear, Mathf.CeilToInt((CausticRes * CausticRes * 3) / 64.0f), 1, 1);
                splatCmd.SetComputeTextureParam(splatCS, kSplat, ShadowColorId, shadowColorRt);
                splatCmd.SetComputeTextureParam(splatCS, kSplat, ShadowDepthId, shadowDepthRgRt);
                splatCmd.SetComputeTextureParam(splatCS, kSplat, RecvDepthId, recvDepthRt);
                splatCmd.SetComputeBufferParam(splatCS, kSplat, CausticAccumId, causticAccum);
                splatCmd.DispatchCompute(splatCS, kSplat, RayRes / 8, RayRes / 8, 1);
                splatCmd.SetComputeBufferParam(splatCS, kResolve, CausticAccumId, causticAccum);
                splatCmd.SetComputeTextureParam(splatCS, kResolve, CausticTexId, causticRt);
                splatCmd.DispatchCompute(splatCS, kResolve, CausticRes / 8, CausticRes / 8, 1);

                var cases = new (string name, int mode, bool runSplat, bool runCam)[]
                {
                    ("T4_Old_R16F_LocalMLP",               0, false, true),
                    ("T45_ComputeSplat_256x256_Only",      2, true,  false),
                    ("T45_HybridReceiver_2048_Only",       2, false, true),
                    ("T45_FullPipeline_SplatPlusReceiver", 2, true,  true),
                };

                void RunOnce(int mode, bool runSplat, bool runCam)
                {
                    if (runSplat)
                        Graphics.ExecuteCommandBuffer(splatCmd);
                    if (runCam)
                    {
                        recvMat.SetFloat("_ShadowMode", mode);
                        cam.targetTexture = rt;
                        cam.Render();
                        RenderTexture.active = rt;
                    }
                    else
                    {
                        RenderTexture.active = causticRt;
                    }
                    probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
                }

                for (int w = 0; w < 6; w++)
                    foreach (var c in cases)
                        RunOnce(c.mode, c.runSplat, c.runCam);

                var lines = new List<string> { "case,round,sample,ms" };
                var sw = new Stopwatch();
                for (int round = 0; round < 6; round++)
                {
                    for (int idx = 0; idx < cases.Length; idx++)
                    {
                        var c = (round & 1) == 0 ? cases[idx] : cases[cases.Length - 1 - idx];
                        for (int s = 0; s < 12; s++)
                        {
                            sw.Restart();
                            RunOnce(c.mode, c.runSplat, c.runCam);
                            sw.Stop();
                            lines.Add($"{c.name},{round},{s},{sw.Elapsed.TotalMilliseconds:F4}");
                        }
                    }
                }
                splatCmd.Release();
                File.WriteAllLines(Path.Combine(Folder, "timing.csv"), lines);
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(probe);
                causticAccum.Release();
                shadowColorRt.Release(); UnityEngine.Object.DestroyImmediate(shadowColorRt);
                shadowDepthRgRt.Release(); UnityEngine.Object.DestroyImmediate(shadowDepthRgRt);
                recvDepthRt.Release(); UnityEngine.Object.DestroyImmediate(recvDepthRt);
                causticRt.Release(); UnityEngine.Object.DestroyImmediate(causticRt);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
