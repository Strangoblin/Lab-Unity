// ════════════════════════════════════════════════════════════════
//  SSGITemporalFilter — per-camera shared depth and per-signal color history.
// ════════════════════════════════════════════════════════════════
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

internal sealed class SSGITemporalFilter
{
    internal enum Signal { AO, DiffuseGI, SpecularGI }

    internal static ScriptableRenderPassInput Inputs(bool motion)
    {
        var inputs = ScriptableRenderPassInput.Color | ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal;
        return motion ? inputs | ScriptableRenderPassInput.Motion : inputs;
    }

    internal readonly struct HistoryKey : System.IEquatable<HistoryKey>
    {
        readonly SSGITraceBackend _backend;
        readonly Vector4 _geometry;
        readonly Vector4 _spatial;
        readonly Vector4 _sampling;
        readonly EntityId _shaderId;
        readonly EntityId _environmentId;
        readonly uint _environmentVersion;
        readonly bool _usesTransparentDepth;
        readonly bool _usesTransparentNormal;
        readonly int _environmentFlags;

        public HistoryKey(SSGITraceBackend backend, Vector4 geometry, Vector4 spatial,
            Vector4 sampling, EntityId shaderId, EntityId environmentId = default, uint environmentVersion = 0,
            bool usesTransparentDepth = false, bool usesTransparentNormal = false,
            int environmentFlags = 0)
        {
            _backend = backend;
            _geometry = geometry;
            _spatial = spatial;
            _sampling = sampling;
            _shaderId = shaderId;
            _environmentId = environmentId;
            _environmentVersion = environmentVersion;
            _usesTransparentDepth = usesTransparentDepth;
            _usesTransparentNormal = usesTransparentNormal;
            _environmentFlags = environmentFlags;
        }

        public bool Equals(HistoryKey other) => _backend == other._backend
            && _geometry.Equals(other._geometry) && _spatial.Equals(other._spatial)
            && _sampling.Equals(other._sampling) && _shaderId == other._shaderId
            && _environmentId == other._environmentId && _environmentVersion == other._environmentVersion
            && _usesTransparentDepth == other._usesTransparentDepth
            && _usesTransparentNormal == other._usesTransparentNormal
            && _environmentFlags == other._environmentFlags;
    }

    sealed class CameraHistory
    {
        public Camera camera;
        public readonly RTHandle[,] color = new RTHandle[3, 2];
        public readonly RTHandle[] depth = new RTHandle[2];
        public readonly bool[] valid = new bool[3];
        public readonly int[] lastSignalFrame = { -1, -1, -1 };
        public readonly int[] lastColorSide = { -1, -1, -1 };
        public readonly bool[] written = new bool[3];
        public readonly HistoryKey[] keys = new HistoryKey[3];
        public readonly Vector4[] depthLayouts = new Vector4[3];
        public readonly Vector4[] depthScales = new Vector4[3];
        public readonly int[] colorWidth = new int[3];
        public readonly int[] colorHeight = new int[3];
        public int width;
        public int height;
        public int frameIndex;
        public int sampleIndex;
        public int diffuseSamples;
        public int diffuseAge;
        public int diffuseSettings;
        public int diffuseInterval;
        public bool reuseDiffuse;
        public bool produced;
        public int targetWidth;
        public int targetHeight;
        public int lastFrame = -1;
        public Matrix4x4 previousViewProjection;
        public Matrix4x4 previousViewMatrix;
        public Matrix4x4 currentViewProjection;
        public Matrix4x4 currentViewMatrix;
        public bool stable;
        public bool hasMotion;

        public void Ensure(int targetWidth, int targetHeight, EntityId cameraId)
        {
            if (width == targetWidth && height == targetHeight
                && IsUsable(depth[0]) && IsUsable(depth[1]))
                return;
            Release();
            width = targetWidth;
            height = targetHeight;
            depth[0] = Allocate(width, height, GraphicsFormat.R16_SFloat, FilterMode.Point, $"SSGI_DepthA_{cameraId}");
            depth[1] = Allocate(width, height, GraphicsFormat.R16_SFloat, FilterMode.Point, $"SSGI_DepthB_{cameraId}");
        }

        public void EnsureColor(Signal signal, int targetColorWidth, int targetColorHeight, EntityId cameraId)
        {
            int channel = (int)signal;
            int w = targetColorWidth > 0 ? targetColorWidth : width;
            int h = targetColorHeight > 0 ? targetColorHeight : height;
            if (colorWidth[channel] == w && colorHeight[channel] == h
                && IsUsable(color[channel, 0]) && IsUsable(color[channel, 1]))
                return;
            for (int side = 0; side < 2; ++side)
            {
                color[channel, side]?.Release();
                color[channel, side] = null;
            }
            GraphicsFormat format = SelectColorFormat(signal);
            FilterMode filter = signal == Signal.AO ? FilterMode.Point : FilterMode.Bilinear;
            color[channel, 0] = Allocate(w, h, format, filter, $"SSGI_{signal}_A_{cameraId}");
            color[channel, 1] = Allocate(w, h, format, filter, $"SSGI_{signal}_B_{cameraId}");
            colorWidth[channel] = w;
            colorHeight[channel] = h;
            valid[channel] = false;
        }

        public void Release()
        {
            for (int channel = 0; channel < 3; ++channel)
            {
                for (int side = 0; side < 2; ++side)
                {
                    color[channel, side]?.Release();
                    color[channel, side] = null;
                }
                valid[channel] = false;
                written[channel] = false;
                lastSignalFrame[channel] = -1;
                lastColorSide[channel] = -1;
                keys[channel] = default;
                depthLayouts[channel] = default;
                depthScales[channel] = default;
                colorWidth[channel] = 0;
                colorHeight[channel] = 0;
            }
            for (int side = 0; side < 2; ++side)
            {
                depth[side]?.Release();
                depth[side] = null;
            }
            width = 0;
            height = 0;
            frameIndex = 0;
            diffuseSamples = diffuseAge = diffuseInterval = 0;
            reuseDiffuse = false;
            lastFrame = -1;
            stable = false;
        }
    }

    sealed class ResolveData
    {
        public bool reuse;
        public Material material;
        public TextureHandle current;
        public TextureHandle historyColor;
        public TextureHandle historyDepth;
        public TextureHandle motion;
        public Matrix4x4 previousViewMatrix;
        public Matrix4x4 previousViewProjection;
        public float blend;
        public float historyValid;
        public float useCameraMotion;
    }

    sealed class DepthData
    {
        public Material material;
        public TextureHandle source;
    }

    static readonly int HistoryColorID = Shader.PropertyToID("_SSGIHistoryColor");
    static readonly int HistoryDepthID = Shader.PropertyToID("_SSGIHistoryDepth");
    static readonly int MotionID = Shader.PropertyToID("_SSGIMotionTexture");
    static readonly int PreviousViewID = Shader.PropertyToID("_SSGIPreviousViewMatrix");
    static readonly int PreviousViewProjectionID = Shader.PropertyToID("_SSGIPreviousViewProjection");
    static readonly int BlendID = Shader.PropertyToID("_SSGITemporalBlend");
    static readonly int ValidID = Shader.PropertyToID("_SSGIHistoryValid");
    static readonly int ReuseID = Shader.PropertyToID("_SSGIReuseHistory");
    static readonly int UseCameraMotionID = Shader.PropertyToID("_SSGIUseCameraMotion");

    readonly Dictionary<EntityId, CameraHistory> _histories = new();
    // RenderGraph records each signal separately; queued draws must not share mutable uniforms.
    readonly Material[] _signalMaterials = new Material[3];
    readonly Material _depthMaterial;
    CameraHistory _active;
    EntityId _cameraId;
    TextureHandle _motion;

    public int FrameIndex => _active != null ? _active.sampleIndex : 0;

    public void InvalidateCamera(Camera camera)
    {
        if (camera == null || !_histories.TryGetValue(camera.GetEntityId(), out CameraHistory history))
            return;
        for (int channel = 0; channel < 3; ++channel)
            history.valid[channel] = false;
    }

    public SSGITemporalFilter(Shader shader)
    {
        if (shader == null)
            return;
        for (int channel = 0; channel < _signalMaterials.Length; ++channel)
            _signalMaterials[channel] = CoreUtils.CreateEngineMaterial(shader);
        _depthMaterial = CoreUtils.CreateEngineMaterial(shader);
    }

    public void BeginFrame(ContextContainer frameData)
    {
        _active = null;
        if (_depthMaterial == null)
            return;

        UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
        UniversalResourceData resources = frameData.Get<UniversalResourceData>();
        Camera camera = cameraData.camera;
        if (camera == null || !resources.cameraDepthTexture.IsValid())
            return;

        ReleaseUnusedHistories();
        _cameraId = camera.GetEntityId();
        if (!_histories.TryGetValue(_cameraId, out CameraHistory history))
        {
            history = new CameraHistory();
            _histories.Add(_cameraId, history);
        }

        history.camera = camera;
        history.targetWidth = Mathf.Max(cameraData.cameraTargetDescriptor.width, 1);
        history.targetHeight = Mathf.Max(cameraData.cameraTargetDescriptor.height, 1);
        history.currentViewMatrix = cameraData.GetViewMatrix();
        history.currentViewProjection = GL.GetGPUProjectionMatrix(
            cameraData.GetProjectionMatrix(), true) * history.currentViewMatrix;
        _motion = resources.motionVectorColor;
        history.hasMotion = _motion.IsValid();
        bool consecutive = history.lastFrame >= 0 && Time.frameCount - history.lastFrame <= 2;
        bool stableCamera = MatrixDifference(
            history.previousViewProjection, history.currentViewProjection) < 4f;
        history.stable = consecutive && stableCamera;
        for (int channel = 0; channel < 3; ++channel)
            history.written[channel] = false;
        history.produced = false;
        history.reuseDiffuse = false;
        _active = history;
    }

    // Advance once per camera request, including multiple requests in one Unity frame.
    public bool ScheduleDiffuse(RenderGraph graph, UniversalResourceData resources, int interval,
        int settings, bool force, out int sample, int colorWidth = 0, int colorHeight = 0)
    {
        sample = FrameIndex;
        if (_active == null)
            return true;

        const int channel = (int)Signal.DiffuseGI;
        var h = _active;
        if (interval <= 1)
        {
            h.diffuseInterval = interval;
            h.diffuseSamples = 0;
            if (interval == 0)
                h.valid[channel] = false;
            return interval == 1;
        }

        PrepareHistory(graph, resources, Signal.DiffuseGI, colorWidth, colorHeight);
        if (h.diffuseInterval != interval || h.diffuseSettings != settings || !h.valid[channel])
        {
            h.diffuseInterval = interval;
            h.diffuseSettings = settings;
            h.diffuseSamples = 0;
            h.valid[channel] = false;
        }
        h.diffuseAge++;
        h.reuseDiffuse = !force && h.diffuseSamples >= 8 && h.diffuseAge < interval
            && CanReproject(channel);
        if (h.reuseDiffuse)
            return false;

        sample = h.diffuseSamples++;
        h.diffuseAge = 0;
        return true;
    }

    bool CanReproject(int channel) => _active.stable && _active.valid[channel]
        && _active.lastSignalFrame[channel] >= 0 && Time.frameCount - _active.lastSignalFrame[channel] <= 2
        && _active.lastColorSide[channel] == (_active.frameIndex & 1);

    void PrepareHistory(RenderGraph graph, UniversalResourceData resources, Signal signal,
        int colorWidth = 0, int colorHeight = 0)
    {
        int channel = (int)signal;
        _active.Ensure(_active.targetWidth, _active.targetHeight, _cameraId);
        _active.EnsureColor(signal, colorWidth, colorHeight, _cameraId);
        TextureDesc depth = graph.GetTextureDesc(resources.cameraDepthTexture);
        var layout = new Vector4(depth.width, depth.height, depth.slices, (float)depth.dimension);
        Vector4 rtScale = RTHandles.rtHandleProperties.rtHandleScale;
        var scale = new Vector4(rtScale.x, rtScale.y,
            ScalableBufferManager.widthScaleFactor, ScalableBufferManager.heightScaleFactor);
        if (!layout.Equals(_active.depthLayouts[channel]) || !scale.Equals(_active.depthScales[channel]))
            _active.valid[channel] = false;
        _active.depthLayouts[channel] = layout;
        _active.depthScales[channel] = scale;
    }

    public TextureHandle Resolve(RenderGraph graph, ContextContainer frameData,
        TextureHandle current, Signal signal, float blend, HistoryKey historyKey = default)
    {
        bool scheduled = signal == Signal.DiffuseGI && _active != null && _active.diffuseInterval > 1;
        bool reuse = scheduled && _active.reuseDiffuse;
        if (_active == null || (!current.IsValid() && !reuse))
            return current;

        int channel = (int)signal;
        _active.produced = true;
        if (blend <= 0f && !scheduled)
        {
            _active.valid[channel] = false;
            return current;
        }
        UniversalResourceData resources = frameData.Get<UniversalResourceData>();
        int targetColorWidth = _active.colorWidth[channel];
        int targetColorHeight = _active.colorHeight[channel];
        if (!reuse && current.IsValid())
        {
            TextureDesc currentDesc = graph.GetTextureDesc(current);
            targetColorWidth = currentDesc.width;
            targetColorHeight = currentDesc.height;
        }
        if (!scheduled || targetColorWidth != _active.colorWidth[channel]
            || targetColorHeight != _active.colorHeight[channel])
            PrepareHistory(graph, resources, signal, targetColorWidth, targetColorHeight);
        if (!reuse && !historyKey.Equals(_active.keys[channel]))
        {
            _active.valid[channel] = false;
            _active.keys[channel] = historyKey;
        }
        int readSide = _active.frameIndex & 1;
        int writeSide = readSide ^ 1;
        TextureHandle historyColor = graph.ImportTexture(_active.color[channel, readSide]);
        TextureHandle historyDepth = graph.ImportTexture(_active.depth[readSide]);
        TextureHandle output = graph.ImportTexture(_active.color[channel, writeSide]);
        bool historyValid = CanReproject(channel);

        using (var builder = graph.AddRasterRenderPass<ResolveData>(
                   reuse ? "SSGI.DiffuseGI.Reproject" : $"SSGI.{signal}.Temporal", out var data))
        {
            data.material = _signalMaterials[channel];
            data.reuse = reuse;
            data.current = reuse ? historyColor : current;
            data.historyColor = historyColor;
            data.historyDepth = historyDepth;
            data.motion = _motion.IsValid() ? _motion : current;
            data.previousViewMatrix = _active.previousViewMatrix;
            data.previousViewProjection = _active.previousViewProjection;
            data.blend = Mathf.Clamp(blend, 0f, 0.98f);
            data.historyValid = historyValid ? 1f : 0f;
            // In Edit Mode (SceneView) or same-frame multi-renders, URP's _MotionVectorTexture does not
            // advance Time.frameCount so camera motion is zero; reproject via previousViewProjection instead.
            bool useCameraMotion = !Application.isPlaying || Time.frameCount == _active.lastFrame || !_motion.IsValid();
            data.useCameraMotion = useCameraMotion ? 1f : 0f;

            if (!reuse)
                builder.UseTexture(current, AccessFlags.Read);
            builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
            builder.UseTexture(historyColor, AccessFlags.Read);
            builder.UseTexture(historyDepth, AccessFlags.Read);
            if (_motion.IsValid())
                builder.UseTexture(_motion, AccessFlags.Read);
            builder.SetRenderAttachment(output, 0, AccessFlags.Write);
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc((ResolveData pass, RasterGraphContext context) =>
            {
                pass.material.SetMatrix(PreviousViewID, pass.previousViewMatrix);
                pass.material.SetMatrix(PreviousViewProjectionID, pass.previousViewProjection);
                pass.material.SetFloat(BlendID, pass.blend);
                pass.material.SetFloat(ValidID, pass.historyValid);
                pass.material.SetFloat(ReuseID, pass.reuse ? 1f : 0f);
                pass.material.SetFloat(UseCameraMotionID, pass.useCameraMotion);
                context.cmd.SetGlobalTexture(HistoryColorID, pass.historyColor);
                context.cmd.SetGlobalTexture(HistoryDepthID, pass.historyDepth);
                context.cmd.SetGlobalTexture(MotionID, pass.motion);
                Blitter.BlitTexture(context.cmd, pass.current,
                    new Vector4(1f, 1f, 0f, 0f), pass.material, 0);
            });
        }

        _active.written[channel] = true;
        return output;
    }

    public void CompleteFrame(RenderGraph graph, ContextContainer frameData)
    {
        if (_active == null)
            return;

        bool anyWritten = false;
        for (int channel = 0; channel < 3; ++channel)
            anyWritten |= _active.written[channel];
        if (anyWritten)
        {
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            TextureHandle output = graph.ImportTexture(_active.depth[(_active.frameIndex & 1) ^ 1]);
            using (var builder = graph.AddRasterRenderPass<DepthData>(
                       "SSGI.HistoryDepth", out var data))
            {
                data.material = _depthMaterial;
                data.source = resources.cameraDepthTexture;
                builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                builder.SetRenderAttachment(output, 0, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((DepthData pass, RasterGraphContext context) =>
                {
                    Blitter.BlitTexture(context.cmd, pass.source,
                        new Vector4(1f, 1f, 0f, 0f), pass.material, 1);
                });
            }
            for (int channel = 0; channel < 3; ++channel)
            {
                if (!_active.written[channel])
                    continue;
                _active.valid[channel] = true;
                _active.lastSignalFrame[channel] = Time.frameCount;
                _active.lastColorSide[channel] = (_active.frameIndex & 1) ^ 1;
            }
            _active.previousViewMatrix = _active.currentViewMatrix;
            _active.previousViewProjection = _active.currentViewProjection;
            _active.lastFrame = Time.frameCount;
            _active.frameIndex++;
        }
        if (_active.produced)
            _active.sampleIndex++;
        _active = null;
    }

    public void Release()
    {
        foreach (CameraHistory history in _histories.Values)
            history.Release();
        _histories.Clear();
        foreach (Material material in _signalMaterials)
            CoreUtils.Destroy(material);
        CoreUtils.Destroy(_depthMaterial);
        _active = null;
    }

    void ReleaseUnusedHistories()
    {
        var stale = new List<EntityId>();
        foreach (KeyValuePair<EntityId, CameraHistory> entry in _histories)
            if (entry.Value.camera == null)
                stale.Add(entry.Key);
        foreach (EntityId cameraId in stale)
        {
            _histories[cameraId].Release();
            _histories.Remove(cameraId);
        }
    }

    static GraphicsFormat SelectColorFormat(Signal signal)
    {
        if (signal == Signal.AO)
            return GraphicsFormat.R16_SFloat;
        if (signal == Signal.SpecularGI
            && SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.Render))
            return GraphicsFormat.B10G11R11_UFloatPack32;
        return GraphicsFormat.R16G16B16A16_SFloat;
    }

    static RTHandle Allocate(int width, int height,
        GraphicsFormat format, FilterMode filterMode, string textureName)
    {
        var descriptor = new RenderTextureDescriptor(width, height, format, 0)
        {
            msaaSamples = 1,
            useMipMap = false,
            autoGenerateMips = false,
            enableRandomWrite = false
        };
        var texture = new RenderTexture(descriptor)
        {
            name = textureName,
            hideFlags = HideFlags.HideAndDontSave,
            filterMode = filterMode,
            wrapMode = TextureWrapMode.Clamp
        };
        texture.Create();
        return RTHandles.Alloc(texture, transferOwnership: true);
    }

    static bool IsUsable(RTHandle handle) =>
        handle != null && handle.rt != null && handle.rt.IsCreated();

    static float MatrixDifference(Matrix4x4 left, Matrix4x4 right)
    {
        float difference = 0f;
        for (int index = 0; index < 16; ++index)
            difference += Mathf.Abs(left[index] - right[index]);
        return difference;
    }
}
