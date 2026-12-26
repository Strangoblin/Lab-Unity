// ════════════════════════════════════════════════════════════════
//  BuildMistDemo — idempotent builder for MistDemo.unity test scene
// ════════════════════════════════════════════════════════════════
using System.Collections.Generic;
using System.Text;
using Mine.Fields;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// <summary>
/// Builds Assets/Mine/Scripts/FieldManager/Mist/MistDemo.unity with:
///   - Undulating valley + asymmetric hills terrain mesh (0..18 m elevation)
///   - Steep rock wall & elevated stone bridge (for GroundHeightRT & Phase 2B obstacles)
///   - Layer 6 reference patch in valley floor
///   - FieldManager + WindFieldProvider + MistFieldProvider + orthographic capture camera
///   - MistRenderController (HDR stage Mesh/AABB raymarch + analytic outer fog + Debug views)
///   - FollowTarget beacon & overlooking Main Camera
/// Leaves the currently open scene unmodified.
/// </summary>
public class Script
{
    private const string MistFolder       = "Assets/Mine/Scripts/FieldManager/Mist";
    private const string DemoFolder       = MistFolder + "/Demo";
    private const string ScenePath        = MistFolder + "/MistDemo.unity";
    private const string TerrainMeshPath  = DemoFolder + "/Meshes/MistTestTerrain.asset";
    private const string TerrainMatPath   = DemoFolder + "/Materials/MistTerrain.mat";
    private const string StoneMatPath     = DemoFolder + "/Materials/MistStone.mat";
    private const string WaterRefMatPath  = DemoFolder + "/Materials/MistValleyRef.mat";
    private const string BeaconMatPath    = DemoFolder + "/Materials/MistFollowBeacon.mat";

    private const string FieldPrefabPath  = "Assets/Mine/Scripts/FieldManager/FieldManager.prefab";
    private const string MistShaderPath   = MistFolder + "/Mist.shader";

    private const int DefaultLayer = 0;
    private const int ReferenceLayer = 6;

    public static object Main()
    {
        Scene previousActive = EditorSceneManager.GetActiveScene();
        Scene scene = default;
        bool targetWasOpen = false;
        var suspended = new List<(Behaviour behaviour, bool enabled)>();
        var sb = new StringBuilder();

        try
        {
            EnsureFolder(DemoFolder + "/Materials");
            EnsureFolder(DemoFolder + "/Meshes");

            GameObject fieldPrefab = Load<GameObject>(FieldPrefabPath);
            Shader mistShader = Load<Shader>(MistShaderPath);

            Require(fieldPrefab != null, "Missing " + FieldPrefabPath);
            Require(mistShader != null, "Missing " + MistShaderPath);

            // Materials
            Material terrainMat = EnsureLitMaterial(TerrainMatPath, new Color(0.30f, 0.36f, 0.25f, 1f), smoothness: 0.15f);
            Material stoneMat   = EnsureLitMaterial(StoneMatPath,   new Color(0.42f, 0.43f, 0.46f, 1f), smoothness: 0.22f);
            Material refMat     = EnsureLitMaterial(WaterRefMatPath, new Color(0.16f, 0.27f, 0.34f, 1f), smoothness: 0.65f);
            Material beaconMat  = EnsureLitMaterial(BeaconMatPath,  new Color(0.95f, 0.45f, 0.12f, 1f), smoothness: 0.40f);

            Mesh terrainMesh = EnsureReliefTerrainMesh(TerrainMeshPath, size: 160f, segments: 128);

            // Suspend active FieldManager / providers in other loaded scenes to avoid static registry collisions.
            suspended = SuspendForeignFieldObjects();

            Scene existing = EditorSceneManager.GetSceneByPath(ScenePath);
            if (existing.IsValid() && existing.isLoaded)
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                EditorSceneManager.CloseScene(existing, true);
                targetWasOpen = true;
            }

            NewSceneMode sceneMode = targetWasOpen ? NewSceneMode.Single : NewSceneMode.Additive;
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, sceneMode);
            EditorSceneManager.SetActiveScene(scene);

            // RenderSettings for crisp outdoor valley atmosphere.
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.36f, 0.46f, 0.62f, 1f);
            RenderSettings.ambientEquatorColor = new Color(0.28f, 0.32f, 0.36f, 1f);
            RenderSettings.ambientGroundColor = new Color(0.14f, 0.16f, 0.14f, 1f);
            RenderSettings.fog = false;

            // Directional Light
            var lightGO = new GameObject("Directional Light");
            lightGO.transform.rotation = Quaternion.Euler(26f, -38f, 0f);
            var sun = lightGO.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.color = new Color(1.0f, 0.94f, 0.84f, 1f);
            sun.intensity = 1.6f;
            sun.shadows = LightShadows.Soft;
            RenderSettings.sun = sun;

            // Main Camera overlooking valley, ridges, bridge, wall and outer horizon.
            var mainCamGO = new GameObject("Main Camera") { tag = "MainCamera" };
            mainCamGO.transform.SetPositionAndRotation(new Vector3(-34f, 21f, -36f), Quaternion.identity);
            mainCamGO.transform.LookAt(new Vector3(4f, 4.5f, 4f));
            var mainCam = mainCamGO.AddComponent<Camera>();
            mainCam.clearFlags = CameraClearFlags.SolidColor;
            mainCam.backgroundColor = new Color(0.46f, 0.58f, 0.72f, 1f);
            mainCam.fieldOfView = 52f;
            mainCam.nearClipPlane = 0.2f;
            mainCam.farClipPlane = 400f;
            mainCam.allowHDR = true;
            var mainAdditional = mainCam.GetUniversalAdditionalCameraData();
            mainAdditional.SetRenderer(0);
            mainAdditional.renderPostProcessing = true;

            // Terrain Mesh (Layer 0)
            var terrainGO = new GameObject("MistTestTerrain");
            terrainGO.layer = DefaultLayer;
            terrainGO.isStatic = true;
            terrainGO.AddComponent<MeshFilter>().sharedMesh = terrainMesh;
            terrainGO.AddComponent<MeshRenderer>().sharedMaterial = terrainMat;

            // Global Volume (HDR Tonemapping / PostProcessing so Mist HDR injection is exercised end-to-end)
            var volumeProfile = Load<VolumeProfile>("Assets/Settings/DefaultVolumeProfile.asset");
            if (volumeProfile != null)
            {
                var volGO = new GameObject("Global Volume");
                var vol = volGO.AddComponent<Volume>();
                vol.isGlobal = true;
                vol.sharedProfile = volumeProfile;
            }

            // Valley Layer 6 Reference Surface (tests Layer 6 ground capture, top at y = 3.0 m above 2.13 m valley floor)
            var valleyRefGO = GameObject.CreatePrimitive(PrimitiveType.Cube);
            valleyRefGO.name = "ValleyLayer6Reference";
            valleyRefGO.layer = ReferenceLayer;
            valleyRefGO.transform.position = new Vector3(-8f, 2.8f, -6f);
            valleyRefGO.transform.localScale = new Vector3(12f, 0.4f, 12f);
            valleyRefGO.GetComponent<MeshRenderer>().sharedMaterial = refMat;
            Object.DestroyImmediate(valleyRefGO.GetComponent<Collider>());

            // Steep Rock Wall (tests sharp gradient & future Phase 2B cliff boundary)
            var steepWallGO = GameObject.CreatePrimitive(PrimitiveType.Cube);
            steepWallGO.name = "SteepRockWall";
            steepWallGO.layer = DefaultLayer;
            steepWallGO.transform.position = new Vector3(10f, 5.5f, -8f);
            steepWallGO.transform.localScale = new Vector3(4f, 9f, 14f);
            steepWallGO.GetComponent<MeshRenderer>().sharedMaterial = stoneMat;
            Object.DestroyImmediate(steepWallGO.GetComponent<Collider>());

            // Elevated Stone Bridge across the central valley (y = 7.5 m top deck)
            var bridgeGO = GameObject.CreatePrimitive(PrimitiveType.Cube);
            bridgeGO.name = "StoneBridge";
            bridgeGO.layer = DefaultLayer;
            bridgeGO.transform.position = new Vector3(-2f, 7.0f, 6f);
            bridgeGO.transform.localScale = new Vector3(16f, 1.0f, 4f);
            bridgeGO.GetComponent<MeshRenderer>().sharedMaterial = stoneMat;
            Object.DestroyImmediate(bridgeGO.GetComponent<Collider>());

            // Bridge piers
            CreatePillar("StoneBridge_PierL", new Vector3(-9f, 3.5f, 6f), new Vector3(2f, 7f, 4f), stoneMat, DefaultLayer);
            CreatePillar("StoneBridge_PierR", new Vector3(5f, 3.5f, 6f), new Vector3(2f, 7f, 4f), stoneMat, DefaultLayer);

            // Landmarks outside local domain (verify seamless outer global height fog)
            CreatePillar("DistantMonolith_N", new Vector3(15f, 14f, 56f), new Vector3(6f, 24f, 6f), stoneMat, DefaultLayer);
            CreatePillar("DistantMonolith_E", new Vector3(58f, 12f, 18f), new Vector3(5f, 20f, 5f), stoneMat, DefaultLayer);

            // Follow Target Beacon (drag in Scene View to test SnappedCenter & GroundHeightRT updates)
            var targetGO = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            targetGO.name = "MistFollowTarget";
            targetGO.layer = 2; // Ignore Raycast (excluded from GroundHeightRT so beacon doesn't pollute ground elevation)
            targetGO.transform.position = new Vector3(0f, 3.0f, 0f);
            targetGO.transform.localScale = Vector3.one * 1.4f;
            targetGO.GetComponent<MeshRenderer>().sharedMaterial = beaconMat;
            Object.DestroyImmediate(targetGO.GetComponent<Collider>());

            // Instantiate FieldManager.prefab (contains FieldManager + Wind + Wave + Mist)
            var fmGO = (GameObject)PrefabUtility.InstantiatePrefab(fieldPrefab, scene);
            Require(fmGO != null, "Failed to instantiate FieldManager.prefab");
            fmGO.transform.position = Vector3.zero;

            var windProvider = fmGO.GetComponentInChildren<WindFieldProvider>(true);
            Require(windProvider != null, "FieldManager.prefab missing WindFieldProvider");
            SetSerialized(windProvider, "_followTarget", targetGO.transform);

            var waveProvider = fmGO.GetComponentInChildren<WaveFieldProvider>(true);
            if (waveProvider != null)
                waveProvider.gameObject.SetActive(false); // Dry mountain valley demo does not need FFT ocean wave.

            var mistProvider = fmGO.GetComponentInChildren<MistFieldProvider>(true);
            Require(mistProvider != null, "FieldManager.prefab missing MistFieldProvider");
            SetSerialized(mistProvider, "_followTarget", targetGO.transform);
            SetSerializedFloat(mistProvider, "_baseThickness", 4.2f);
            SetSerializedFloat(mistProvider, "_heightFade", 0.45f);

            // Scene-level HDR RenderGraph injector (zero edits to PC_Renderer.asset)
            var renderGO = new GameObject("Mist Render Controller");
            renderGO.AddComponent<MistRenderController>();
            // Render settings live on the prefab's Mist node, including both shader references.
            Require(mistProvider.RenderSettings.mistShader == mistShader && mistProvider.RenderSettings.shellHeightCompute,
                "Run UpdateFieldManagerPrefab to bind the Mist shaders.");

            AssetDatabase.SaveAssets();
            bool saved = EditorSceneManager.SaveScene(scene, ScenePath);
            Require(saved, "Failed to save scene at " + ScenePath);

            sb.AppendLine("Built MistDemo successfully at " + ScenePath);
            sb.AppendLine("Terrain mesh vertices: " + terrainMesh.vertexCount);
            return sb.ToString();
        }
        finally
        {
            if (targetWasOpen)
            {
                if (System.IO.File.Exists(ScenePath))
                    EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            }
            else
            {
                if (scene.IsValid() && scene.isLoaded)
                    EditorSceneManager.CloseScene(scene, true);

                if (previousActive.IsValid() && previousActive.isLoaded)
                    EditorSceneManager.SetActiveScene(previousActive);
            }

            for (int i = 0; i < suspended.Count; i++)
                if (suspended[i].behaviour != null)
                    suspended[i].behaviour.enabled = suspended[i].enabled;
        }
    }

    // ── Terrain Relief Height Function (shared conceptually with verification) ──
    public static float EvaluateTerrainHeight(float x, float z)
    {
        // Central valley basin near origin surrounded by asymmetric ridges:
        //   +X ridge peaks ~13.5 m around (20, 0)
        //   +Z ridge peaks ~17.5 m around (0, 22)
        //   -X/-Z rolling hills ~7-10 m
        float r = Mathf.Sqrt(x * x + z * z);
        float basin = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((r - 8f) / 22f));

        float ridgeX = 13.5f * Mathf.Exp(-((x - 20f) * (x - 20f) / 140f + (z - 2f) * (z - 2f) / 240f));
        float ridgeZ = 17.5f * Mathf.Exp(-((x + 2f) * (x + 2f) / 220f + (z - 22f) * (z - 22f) / 130f));
        float hillSW = 9.0f * Mathf.Exp(-((x + 22f) * (x + 22f) / 200f + (z + 18f) * (z + 18f) / 200f));
        float outerRim = 5.5f * basin + 2.2f * Mathf.Sin(x * 0.08f) * Mathf.Cos(z * 0.07f) * basin;
        float micro = 0.45f * Mathf.Sin(x * 0.25f + 0.5f) * Mathf.Sin(z * 0.22f);

        return Mathf.Max(0f, ridgeX + ridgeZ + hillSW + outerRim + micro);
    }

    private static Mesh EnsureReliefTerrainMesh(string path, float size, int segments)
    {
        Mesh mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool createNew = mesh == null;
        if (createNew)
            mesh = new Mesh { name = "MistTestTerrain" };
        else
            mesh.Clear();

        int vertsPerSide = segments + 1;
        var vertices = new Vector3[vertsPerSide * vertsPerSide];
        var uvs = new Vector2[vertices.Length];
        var triangles = new int[segments * segments * 6];
        float half = size * 0.5f;

        for (int z = 0; z < vertsPerSide; z++)
        {
            float vz = (float)z / segments;
            float wz = -half + vz * size;
            for (int x = 0; x < vertsPerSide; x++)
            {
                float vx = (float)x / segments;
                float wx = -half + vx * size;
                int idx = z * vertsPerSide + x;
                vertices[idx] = new Vector3(wx, EvaluateTerrainHeight(wx, wz), wz);
                uvs[idx] = new Vector2(vx, vz);
            }
        }

        int t = 0;
        for (int z = 0; z < segments; z++)
        {
            for (int x = 0; x < segments; x++)
            {
                int i00 = z * vertsPerSide + x;
                int i10 = i00 + 1;
                int i01 = i00 + vertsPerSide;
                int i11 = i01 + 1;
                triangles[t++] = i00; triangles[t++] = i01; triangles[t++] = i11;
                triangles[t++] = i00; triangles[t++] = i11; triangles[t++] = i10;
            }
        }

        mesh.indexFormat = vertices.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.vertices = vertices;
        mesh.uv = uvs;
        mesh.triangles = triangles;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        if (createNew) AssetDatabase.CreateAsset(mesh, path);
        else EditorUtility.SetDirty(mesh);
        return mesh;
    }

    private static void CreatePillar(string name, Vector3 pos, Vector3 scale, Material mat, int layer)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.layer = layer;
        go.transform.position = pos;
        go.transform.localScale = scale;
        go.GetComponent<MeshRenderer>().sharedMaterial = mat;
        Object.DestroyImmediate(go.GetComponent<Collider>());
    }

    private static Material EnsureLitMaterial(string path, Color color, float smoothness)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        Require(shader != null, "Missing URP Lit shader");
        Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, path);
        }
        else if (mat.shader != shader)
        {
            mat.shader = shader;
        }
        mat.SetColor("_BaseColor", color);
        mat.SetFloat("_Smoothness", smoothness);
        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static List<(Behaviour behaviour, bool enabled)> SuspendForeignFieldObjects()
    {
        var list = new List<(Behaviour, bool)>();
        foreach (var fm in Object.FindObjectsByType<FieldManager>())
        {
            list.Add((fm, fm.enabled));
            fm.enabled = false;
        }
        foreach (var fp in Object.FindObjectsByType<FieldProvider>())
        {
            list.Add((fp, fp.enabled));
            fp.enabled = false;
        }
        return list;
    }

    private static void EnsureFolder(string path)
    {
        string[] parts = path.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = current + "/" + parts[i];
            if (!AssetDatabase.IsValidFolder(next))
                AssetDatabase.CreateFolder(current, parts[i]);
            current = next;
        }
    }

    private static T Load<T>(string path) where T : Object => AssetDatabase.LoadAssetAtPath<T>(path);

    private static void Require(bool cond, string message)
    {
        if (!cond) throw new System.InvalidOperationException(message);
    }

    private static void SetSerialized(Object target, string propName, Object value)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(propName);
        Require(p != null, target.GetType().Name + "." + propName + " not found");
        p.objectReferenceValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetSerializedFloat(Object target, string propName, float value)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(propName);
        Require(p != null, target.GetType().Name + "." + propName + " not found");
        p.floatValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetSerializedInt(Object target, string propName, int value)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(propName);
        Require(p != null, target.GetType().Name + "." + propName + " not found");
        p.intValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetSerializedBool(Object target, string propName, bool value)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(propName);
        Require(p != null, target.GetType().Name + "." + propName + " not found");
        p.boolValue = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetSerializedVector2(Object target, string propName, Vector2 value)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(propName);
        Require(p != null, target.GetType().Name + "." + propName + " not found");
        p.vector2Value = value;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void SetSerializedLayerMask(Object target, string propName, int mask)
    {
        var so = new SerializedObject(target);
        var p = so.FindProperty(propName);
        Require(p != null, target.GetType().Name + "." + propName + " not found");
        p.intValue = mask;
        so.ApplyModifiedPropertiesWithoutUndo();
    }
}
