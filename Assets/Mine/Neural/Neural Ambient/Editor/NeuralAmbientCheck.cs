using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Stopwatch = System.Diagnostics.Stopwatch;
using Object = UnityEngine.Object;

namespace Lab.NeuralAmbient
{
    /// <summary>Verify Neural Ambient GPU parity, dual-material Opaque/Transparent plug-in, URP passes and 2048^2 Pareto timing.</summary>
    public static class NeuralAmbientCheck
    {
        const string Root = "Assets/Mine/Neural/Neural Ambient";
        const string Folder = Root + "/Offline~/results/A1/gpu/";
        const string OpaqueMatPath = Root + "/Runtime/NeuralAmbientOpaque.mat";
        const string TransMatPath = Root + "/Runtime/NeuralAmbientTransparent.mat";

        static readonly string[] BenchLabels =
        {
            "Opaque_L6Direct",
            "Opaque_A0Analytic",
            "Opaque_A1Spatial24",
            "Opaque_A1Hybrid24",
            "Opaque_L6ProbeCache",
            "Opaque_L6SH4Cache",
            "Trans_A1Hybrid24",
        };

        [MenuItem("Tools/Neural Ambient/Create Example Materials")]
        public static void EnsureMaterials()
        {
            var opShader = AssetDatabase.LoadAssetAtPath<Shader>(Root + "/Runtime/NeuralAmbientOpaque.shader");
            var trShader = AssetDatabase.LoadAssetAtPath<Shader>(Root + "/Runtime/NeuralAmbientTransparent.shader");
            var t2Cache = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Mine/Neural/Neural Transparent/Runtime/T2PresetMoments.asset");
            if (!opShader || !trShader || !t2Cache)
                throw new InvalidOperationException("Missing Neural Ambient shaders or T2PresetMoments.asset");

            var opMat = AssetDatabase.LoadAssetAtPath<Material>(OpaqueMatPath);
            if (!opMat)
            {
                opMat = new Material(opShader);
                opMat.SetFloat("_Preset", 5);
                opMat.SetFloat("_BodyFraction", 0.55f);
                opMat.SetFloat("_AmbientMode", 3);
                opMat.SetFloat("_DirectWeight", 1.0f);
                opMat.SetFloat("_AmbientWeight", 1.0f);
                AssetDatabase.CreateAsset(opMat, OpaqueMatPath);
            }
            else
            {
                opMat.shader = opShader;
                EditorUtility.SetDirty(opMat);
            }

            var trMat = AssetDatabase.LoadAssetAtPath<Material>(TransMatPath);
            if (!trMat)
            {
                trMat = new Material(trShader);
                trMat.SetFloat("_Preset", 5);
                trMat.SetFloat("_UseMomentCache", 1);
                trMat.EnableKeyword("_T2_MOMENT_CACHE");
                trMat.SetTexture("_MomentTable", t2Cache);
                trMat.SetFloat("_Roughness", 0.18f);
                trMat.SetFloat("_PeakAniso", 0.55f);
                trMat.SetFloat("_PeakRotation", 25.0f);
                trMat.SetFloat("_AmbientMode", 3);
                trMat.SetFloat("_DirectWeight", 1.0f);
                trMat.SetFloat("_AmbientWeight", 1.0f);
                AssetDatabase.CreateAsset(trMat, TransMatPath);
            }
            else
            {
                trMat.shader = trShader;
                trMat.SetTexture("_MomentTable", t2Cache);
                trMat.EnableKeyword("_T2_MOMENT_CACHE");
                EditorUtility.SetDirty(trMat);
            }
            AssetDatabase.SaveAssets();
        }

        [MenuItem("Tools/Neural Ambient/Check A1-A2")]
        public static void Run()
        {
            EnsureMaterials();
            var opAsset = AssetDatabase.LoadAssetAtPath<Material>(OpaqueMatPath);
            var trAsset = AssetDatabase.LoadAssetAtPath<Material>(TransMatPath);
            var l6Asset = AssetDatabase.LoadAssetAtPath<Material>("Assets/Mine/Neural/Neural Opaque/Runtime/OpaqueL6.mat");
            if (!opAsset || !trAsset || !l6Asset)
                throw new InvalidOperationException("Missing required materials");

            Directory.CreateDirectory(Folder);
            var previous = RenderTexture.active;
            var urp = UniversalRenderPipeline.asset;

            // 1. Compile all URP passes cleanly
            var opMat = new Material(opAsset);
            var trMat = new Material(trAsset);
            try
            {
                CompilePasses(opMat, new[] { "Forward", "DepthOnly", "DepthNormals", "ShadowCaster" });
                CompilePasses(trMat, new[] { "Forward" });

                // 2. GPU vs CPU bit-exact parity sweep
                RunParitySweep(opMat);

                // 3. Dual-material (Opaque L6 + Transparent T3) 3D alcove vs courtyard showcase + PC_Renderer smoke
                RunDualMaterialShowcase(opMat, trMat);

                // 4. 2048^2 Pareto timing benchmark
                RunTimingBenchmark(opAsset, trAsset, l6Asset);

                CheckShader(opAsset.shader);
                CheckShader(trAsset.shader);
            }
            finally
            {
                if (opMat) Object.DestroyImmediate(opMat);
                if (trMat) Object.DestroyImmediate(trMat);
                RenderTexture.active = previous;
            }

            if (previous != RenderTexture.active || urp != UniversalRenderPipeline.asset)
                throw new InvalidOperationException("Neural Ambient render state changed");

            string device = $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}";
            File.WriteAllText(Folder + "device.txt", device + "\n" + FormattableString.Invariant(
                $"{urp.name} / ToonOutlineDemoRenderer / scale {urp.renderScale} / {QualitySettings.activeColorSpace}"));
            Debug.Log("Neural Ambient A1-A2 check complete on " + device);
        }

        static void CompilePasses(Material m, string[] passes)
        {
            if (!m.shader.isSupported) throw new InvalidOperationException("Unsupported shader: " + m.shader.name);
            foreach (string passName in passes)
            {
                int pass = m.FindPass(passName);
                if (pass < 0) throw new InvalidOperationException($"Missing pass {passName} in {m.shader.name}");
                ShaderUtil.CompilePass(m, pass, true);
            }
            CheckShader(m.shader);
        }

        static void CheckShader(Shader shader)
        {
            foreach (var msg in ShaderUtil.GetShaderMessages(shader))
                Debug.LogWarning($"{shader.name} {msg.severity} at {msg.line}: {msg.message}");
            if (ShaderUtil.ShaderHasError(shader))
                throw new InvalidOperationException(shader.name + " compile error");
        }

        static int FindDemoRenderer()
        {
            var renderers = UniversalRenderPipeline.asset.rendererDataList;
            for (int i = 0; i < renderers.Length; ++i)
                if (renderers[i] && renderers[i].name == "ToonOutlineDemoRenderer") return i;
            throw new InvalidOperationException("Missing ToonOutlineDemoRenderer");
        }

        static void Read(RenderTexture rt, Texture2D pixels, Stream stream)
        {
            RenderTexture.active = rt;
            pixels.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            var data = pixels.GetRawTextureData();
            stream.Write(data, 0, data.Length);
        }

        static void RunParitySweep(Material m)
        {
            const int size = 128;
            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            try
            {
                m.SetFloat("_Sweep", 1);
                m.SetFloat("_UseSSGITextures", 0);
                using var stream = File.Create(Folder + "parity_scans.bin");
                // 4 modes (0..3) x 2 SSGI states (blindspot, dynamic green bounce) x 2 roughness (0.15, 0.85)
                for (int mode = 0; mode < 4; ++mode)
                {
                    m.SetFloat("_AmbientMode", mode);
                    for (int state = 0; state < 2; ++state)
                    {
                        m.SetFloat("_TestSSGIAO", state == 0 ? 1.0f : 0.35f);
                        m.SetVector("_TestSSGIDiffuse", state == 0 ? Vector4.zero : new Vector4(0.2f, 1.4f, 0.35f, 0f));
                        m.SetFloat("_TestSSGIConf", state == 0 ? 0.0f : 0.85f);
                        foreach (float rough in new[] { 0.15f, 0.85f })
                        {
                            m.SetFloat("_SweepRoughness", rough);
                            RenderTexture.active = rt;
                            GL.Clear(true, true, Color.clear);
                            Graphics.Blit(Texture2D.whiteTexture, rt, m, 0);
                            Read(rt, pixels, stream);
                        }
                    }
                }
                m.SetFloat("_Sweep", 0);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(pixels);
            }
        }

        static void RunDualMaterialShowcase(Material opMat, Material trMat)
        {
            const int size = 256;
            var scene = EditorSceneManager.NewPreviewScene();
            var rt = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            try
            {
                var camGo = new GameObject("AmbientCam");
                SceneManager.MoveGameObjectToScene(camGo, scene);
                var cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.scene = scene;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.05f, 0.06f, 0.08f, 1f);
                cam.allowMSAA = false;
                cam.fieldOfView = 34;
                cam.aspect = 1;
                cam.targetTexture = rt;
                var camData = cam.GetUniversalAdditionalCameraData();
                camData.SetRenderer(FindDemoRenderer());
                camData.renderPostProcessing = false;
                camData.renderShadows = false;

                var lightGo = new GameObject("AmbientSun");
                SceneManager.MoveGameObjectToScene(lightGo, scene);
                var key = lightGo.AddComponent<Light>();
                key.type = LightType.Directional;
                key.color = Color.white;
                key.intensity = 0.35f; // Low direct light so spatial ambient differences shine clearly
                key.transform.rotation = Quaternion.Euler(32, -55, 0);

                var sOpaque = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                var sTrans = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sOpaque, scene);
                SceneManager.MoveGameObjectToScene(sTrans, scene);
                sOpaque.GetComponent<Renderer>().sharedMaterial = opMat;
                sTrans.GetComponent<Renderer>().sharedMaterial = trMat;

                opMat.SetFloat("_Sweep", 0);
                opMat.SetFloat("_Preset", 5); // Splice (Slab + Brushed)
                opMat.SetFloat("_DirectWeight", 0.35f);
                opMat.SetFloat("_AmbientWeight", 1.0f);
                trMat.SetFloat("_Preset", 5); // Coated Crystal
                trMat.SetFloat("_PeakAniso", 0.55f);
                trMat.SetFloat("_DirectWeight", 0.35f);
                trMat.SetFloat("_AmbientWeight", 1.0f);

                // Location 0: Deep Occluded Alcove (-1.25, 0.85, +1.15) — warm terracotta + cool cyan bounce!
                // Location 1: Open Sunlit Courtyard (+1.15, 1.0, -0.3) — high sky visibility + sun portal!
                Vector3[] centers = { new(-1.25f, 0.85f, 1.15f), new(1.15f, 1.0f, -0.3f) };

                using var stream = File.Create(Folder + "dual_showcase.bin");
                for (int loc = 0; loc < 2; ++loc)
                {
                    Vector3 c = centers[loc];
                    sOpaque.transform.position = c + new Vector3(-0.55f, 0, 0);
                    sTrans.transform.position = c + new Vector3(0.55f, 0, 0);
                    cam.transform.position = c + new Vector3(0, 0.15f, -3.1f);
                    cam.transform.LookAt(c);

                    // 4 captures per location:
                    // 0 = GlobalSky, 1 = A0 Analytic (blindspot conf=0), 2 = A1 Spatial24, 3 = A1 Hybrid24 (live green dynamic SSGI)
                    for (int mIdx = 0; mIdx < 4; ++mIdx)
                    {
                        opMat.SetFloat("_AmbientMode", mIdx);
                        trMat.SetFloat("_AmbientMode", mIdx);
                        bool dyn = (mIdx == 3);
                        float ao = dyn ? (loc == 0 ? 0.18f : 0.72f) : 1.0f;
                        Vector4 diff = dyn ? (loc == 0 ? new Vector4(0.25f, 1.55f, 0.40f, 0f) : new Vector4(0.15f, 0.45f, 0.20f, 0f)) : Vector4.zero;
                        float conf = dyn ? 0.85f : 0.0f;
                        opMat.SetFloat("_TestSSGIAO", ao);
                        opMat.SetVector("_TestSSGIDiffuse", diff);
                        opMat.SetFloat("_TestSSGIConf", conf);
                        trMat.SetFloat("_TestSSGIAO", ao);
                        trMat.SetVector("_TestSSGIDiffuse", diff);
                        trMat.SetFloat("_TestSSGIConf", conf);
                        cam.Render();
                        Read(rt, pixels, stream);
                    }
                }

                // Frame 8: Default PC_Renderer smoke check (Hybrid24 on both Opaque + Transparent)
                camData.SetRenderer(-1);
                cam.Render();
                Read(rt, pixels, stream);
                cam.targetTexture = null;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(pixels);
            }
        }

        static void RunTimingBenchmark(Material opAsset, Material trAsset, Material l6Asset)
        {
            const int size = 2048;
            var scene = EditorSceneManager.NewPreviewScene();
            var target = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var sample = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var mats = new Material[BenchLabels.Length];
            var rows = new StringBuilder("round,block,mode,index,submit_ms,wall_ms,center_green\n");
            try
            {
                for (int i = 0; i < 4; ++i)
                {
                    mats[i] = new Material(opAsset);
                    mats[i].SetFloat("_Sweep", 0);
                    mats[i].SetFloat("_Preset", 5);
                    mats[i].SetFloat("_DirectWeight", 1);
                    mats[i].SetFloat("_AmbientWeight", i == 0 ? 0 : 1);
                    mats[i].SetFloat("_AmbientMode", i == 0 ? 0 : i); // 1=A0Analytic, 2=A1Spatial24, 3=A1Hybrid24
                    mats[i].SetFloat("_TestSSGIAO", 0.35f);
                    mats[i].SetVector("_TestSSGIDiffuse", new Vector4(0.3f, 0.4f, 0.3f, 0));
                    mats[i].SetFloat("_TestSSGIConf", 0.8f);
                }
                mats[4] = new Material(l6Asset);
                mats[4].SetFloat("_Sky", 0); // URP Probe + 320 KiB Cache
                mats[4].EnableKeyword("_LOBE_ENVIRONMENT");
                mats[4].EnableKeyword("_LOBE_MOMENTS");

                mats[5] = new Material(l6Asset);
                mats[5].SetFloat("_Sky", 7); // Classified HDRI SH4 + 320 KiB Cache
                mats[5].SetFloat("_SkyIndex", 6);
                mats[5].SetFloat("_DetailSH", 1);
                mats[5].EnableKeyword("_LOBE_ENVIRONMENT");
                mats[5].EnableKeyword("_LOBE_MOMENTS");

                mats[6] = new Material(trAsset);
                mats[6].SetFloat("_AmbientMode", 3);
                mats[6].SetFloat("_DirectWeight", 1);
                mats[6].SetFloat("_AmbientWeight", 1);
                mats[6].EnableKeyword("_T2_MOMENT_CACHE");

                foreach (var m in mats) ShaderUtil.CompilePass(m, m.FindPass("Forward"), true);

                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                SceneManager.MoveGameObjectToScene(sphere, scene);
                sphere.transform.position = new Vector3(-0.8f, 0.9f, 0.6f);
                var mesh = sphere.GetComponent<Renderer>();

                var camGo = new GameObject("BenchCam");
                SceneManager.MoveGameObjectToScene(camGo, scene);
                var cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.scene = scene;
                cam.transform.position = sphere.transform.position + new Vector3(0, 0, -2.0f);
                cam.transform.LookAt(sphere.transform.position);
                cam.fieldOfView = 32;
                cam.aspect = 1;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.allowMSAA = false;
                cam.allowDynamicResolution = false;
                var camData = cam.GetUniversalAdditionalCameraData();
                camData.SetRenderer(FindDemoRenderer());
                camData.renderPostProcessing = false;
                camData.renderShadows = false;

                var lightGo = new GameObject("BenchLight");
                SceneManager.MoveGameObjectToScene(lightGo, scene);
                var key = lightGo.AddComponent<Light>();
                key.type = LightType.Directional;
                key.color = Color.white;
                key.intensity = 1;
                key.transform.rotation = Quaternion.Euler(15, 60, 0);

                var req = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
                if (!RenderPipeline.SupportsRenderRequest(cam, req))
                    throw new InvalidOperationException("SingleCameraRequest unsupported");

                var clock = new Stopwatch();
                int count = mats.Length;
                for (int round = -1; round < 6; ++round)
                for (int block = 0; block < count; ++block)
                {
                    int i = round < 0 ? block : ((round % 2 == 0 ? block : count - 1 - block) + 3 * (round / 2)) % count;
                    mesh.sharedMaterial = mats[i];
                    for (int j = -8; j < 12; ++j)
                    {
                        clock.Restart();
                        RenderPipeline.SubmitRenderRequest(cam, req);
                        double submit = clock.Elapsed.TotalMilliseconds;
                        RenderTexture.active = target;
                        sample.ReadPixels(new Rect(size / 2, size / 2, 1, 1), 0, 0, false);
                        clock.Stop();
                        double wall = clock.Elapsed.TotalMilliseconds;
                        float green = sample.GetPixel(0, 0).g;
                        if (!(green > 0 && green < 65504)) throw new InvalidDataException($"Bad center pixel on {BenchLabels[i]}: {green}");
                        if (round >= 0 && j >= 0)
                            rows.AppendLine(FormattableString.Invariant($"{round},{block},{BenchLabels[i]},{j},{submit:F6},{wall:F6},{green:F8}"));
                    }
                }
                File.WriteAllText(Folder + "timing.csv", rows.ToString());
            }
            finally
            {
                foreach (var m in mats) if (m) Object.DestroyImmediate(m);
                EditorSceneManager.ClosePreviewScene(scene);
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(sample);
            }
        }
    }
}
