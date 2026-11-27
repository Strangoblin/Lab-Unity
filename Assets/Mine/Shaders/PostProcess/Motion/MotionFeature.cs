using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Scripting.APIUpdating;

namespace Mine.Rendering
{
    /// <summary>Stable velocity for the current camera. RG is screen UV displacement per frame.</summary>
    public sealed class MotionFrameResources : ContextItem
    {
        public TextureHandle StableMotion { get; internal set; }

        public override void Reset() => StableMotion = default;
    }

    [MovedFrom(true, "Mine.ToonOutline", "Assembly-CSharp", "ToonOutlineFeature")]
    public sealed class MotionFeature : ScriptableRendererFeature
    {
        private const int k_MaxHoldFrames = 16;

        [SerializeField] private Shader _shader;

        [Header("Stabilization")]
        [SerializeField, Range(0, k_MaxHoldFrames)]
        [Tooltip("Maximum number of consecutive zero-motion frames that can reuse the last valid vector. Zero disables history.")]
        private int _holdFrames = 1;

        [SerializeField, Min(0f)]
        [Tooltip("Allowed relative difference in linear depth when reusing motion history. 0.01 is 1%.")]
        private float _relativeDepthTolerance = 0.01f;

        private Material _material;
        private MotionPass _pass;

        public override void Create()
        {
            CoreUtils.Destroy(_material);
            Shader shader = _shader != null ? _shader : Shader.Find("Hidden/PostProcess/Motion");
            _material = shader != null ? CoreUtils.CreateEngineMaterial(shader) : null;
            _pass = _material != null ? new MotionPass(_material, this) : null;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_pass != null && !UniversalRenderer.IsOffscreenDepthTexture(ref renderingData.cameraData))
                renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(_material);
            _material = null;
            _pass = null;
        }

        private sealed class MotionHistory : CameraHistoryItem
        {
            private const float k_CameraCutThreshold = 4f;

            public sealed class Eye
            {
                public Hash128 descriptor;
                public RTHandle lastWritten;
                public int lastFrame;
                public Matrix4x4 viewProjection;
                public Vector2 resolutionScale;

                public bool CanRead(RTHandle previous, int frame, Matrix4x4 projection, Vector2 scale)
                {
                    if (lastWritten == null || lastWritten != previous || lastFrame != frame - 1
                        || !resolutionScale.Equals(scale))
                        return false;

                    // Match the SSGI discontinuity check for large changes to the view or lens.
                    float difference = 0f;
                    for (int i = 0; i < 16; i++)
                        difference += Mathf.Abs(viewProjection[i] - projection[i]);
                    return difference < k_CameraCutThreshold;
                }
            }

            private readonly Eye[] _eyes = { new Eye(), new Eye() };

            public Eye Prepare(int eyeIndex, RenderTextureDescriptor descriptor,
                out RTHandle current, out RTHandle previous)
            {
                int id = MakeId((uint)eyeIndex);
                Eye eye = _eyes[eyeIndex];
                Hash128 key = Hash128.Compute(ref descriptor);
                current = GetCurrentFrameRT(id);
                previous = GetPreviousFrameRT(id);
                if (current == null || eye.descriptor != key || !current.rt.IsCreated() || !previous.rt.IsCreated())
                {
                    ReleaseHistoryFrameRT(id);
                    // Preserve URP's dynamic-scale flags. The camera's private RTHandle allocator disables them.
                    storage.AllocBuffer(id, (owner, _) =>
                    {
                        var texture = new RenderTexture(descriptor)
                        {
                            name = "Stable Motion History",
                            hideFlags = HideFlags.HideAndDontSave,
                            filterMode = FilterMode.Point,
                            wrapMode = TextureWrapMode.Clamp
                        };
                        texture.Create();
                        return owner.Alloc(texture, transferOwnership: true);
                    }, 2);
                    current = GetCurrentFrameRT(id);
                    previous = GetPreviousFrameRT(id);
                    eye.descriptor = key;
                    eye.lastWritten = null;
                }
                return eye;
            }

            public override void Reset()
            {
                for (int i = 0; i < _eyes.Length; i++)
                {
                    ReleaseHistoryFrameRT(MakeId((uint)i));
                    _eyes[i].lastWritten = null;
                }
            }
        }

        private sealed class MotionPass : ScriptableRenderPass
        {
            private static readonly int k_StableMotionId = Shader.PropertyToID("_StableMotionTexture");
            private static readonly int k_MotionDepthId = Shader.PropertyToID("_MotionInputDepth");
            private static readonly int k_MotionHistoryId = Shader.PropertyToID("_MotionHistoryTexture");
            private static readonly int k_HoldFramesId = Shader.PropertyToID("_MotionHoldFrames");
            private static readonly int k_DepthToleranceId = Shader.PropertyToID("_MotionDepthTolerance");
            private static readonly Vector4 k_BlitScaleBias = new Vector4(1f, 1f, 0f, 0f);
            private readonly Material _material;
            private readonly MotionFeature _feature;

            private sealed class MotionPassData
            {
                public Material material;
                public TextureHandle motion;
                public TextureHandle depth;
                public TextureHandle history;
                public int holdFrames;
                public float depthTolerance;
                public MotionHistory.Eye eye;
                public RTHandle target;
                public int frame;
                public Matrix4x4 viewProjection;
                public Vector2 resolutionScale;
            }

            public MotionPass(Material material, MotionFeature feature)
            {
                _material = material;
                _feature = feature;
                // Publish before consumers at BeforeRenderingTransparents, independent of feature list order.
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents - 1;

                // URP schedules motion vectors alongside the depth copy. Request depth here to
                // bring both passes forward when the renderer usually copies depth after transparents.
                ConfigureInput(ScriptableRenderPassInput.Motion | ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                if (!resources.motionVectorColor.IsValid() || !resources.cameraDepthTexture.IsValid())
                    return;

                frameData.GetOrCreate<MotionFrameResources>().StableMotion = RecordStableMotion(renderGraph,
                    frameData.Get<UniversalCameraData>(), resources.motionVectorColor, resources.cameraDepthTexture);
            }

            private TextureHandle RecordStableMotion(RenderGraph graph, UniversalCameraData cameraData,
                TextureHandle motion, TextureHandle depth)
            {
                TextureDesc descriptor = graph.GetTextureDesc(motion);
                descriptor.name = "Stable Motion";
                descriptor.format = GraphicsFormat.R16G16B16A16_SFloat;
                descriptor.clearBuffer = false;

                int holdFrames = Mathf.Clamp(_feature._holdFrames, 0, k_MaxHoldFrames);
                var historyManager = cameraData.historyManager;
                int eyeIndex = cameraData.xr.enabled && !cameraData.xr.singlePassEnabled ? cameraData.xr.multipassId : 0;
                MotionHistory motionHistory = null;
                if (holdFrames > 0 && historyManager != null && (uint)eyeIndex < 2)
                {
                    historyManager.RequestAccess<MotionHistory>();
                    motionHistory = historyManager.GetHistoryForWrite<MotionHistory>();
                }

                using var builder = graph.AddRasterRenderPass<MotionPassData>("Stable Motion", out var passData);
                passData.material = _material;
                passData.motion = motion;
                passData.depth = depth;
                passData.history = default;
                passData.holdFrames = holdFrames;
                passData.depthTolerance = Mathf.Max(0f, _feature._relativeDepthTolerance);
                passData.eye = null;

                TextureHandle output;
                if (motionHistory != null)
                {
                    var historyDescriptor = new RenderTextureDescriptor(descriptor.width, descriptor.height,
                        descriptor.format, GraphicsFormat.None, 1)
                    {
                        dimension = descriptor.dimension,
                        volumeDepth = descriptor.slices,
                        vrUsage = descriptor.vrUsage,
                        autoGenerateMips = false,
                        useDynamicScale = descriptor.useDynamicScale,
                        useDynamicScaleExplicit = descriptor.useDynamicScaleExplicit
                    };

                    passData.frame = Time.frameCount;
                    passData.viewProjection = GL.GetGPUProjectionMatrix(cameraData.GetProjectionMatrix(), true)
                        * cameraData.GetViewMatrix();
                    passData.resolutionScale = descriptor.useDynamicScale || descriptor.useDynamicScaleExplicit
                        ? new Vector2(ScalableBufferManager.widthScaleFactor, ScalableBufferManager.heightScaleFactor)
                        : Vector2.one;
                    passData.eye = motionHistory.Prepare(eyeIndex, historyDescriptor,
                        out passData.target, out RTHandle previous);
                    if (passData.eye.CanRead(previous, passData.frame, passData.viewProjection, passData.resolutionScale))
                    {
                        passData.history = graph.ImportTexture(previous);
                        builder.UseTexture(passData.history, AccessFlags.Read);
                    }
                    output = graph.ImportTexture(passData.target);
                }
                else
                {
                    output = graph.CreateTexture(descriptor);
                }

                builder.UseTexture(motion, AccessFlags.Read);
                builder.UseTexture(depth, AccessFlags.Read);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderAttachment(output, 0, AccessFlags.WriteAll);
                builder.SetGlobalTextureAfterPass(output, k_StableMotionId);
                builder.SetRenderFunc(static (MotionPassData data, RasterGraphContext context) =>
                {
                    bool hasHistory = data.history.IsValid();
                    context.cmd.SetGlobalTexture(k_MotionDepthId, data.depth);
                    context.cmd.SetGlobalTexture(k_MotionHistoryId, hasHistory ? data.history : data.motion);
                    context.cmd.SetGlobalFloat(k_HoldFramesId, hasHistory ? data.holdFrames : 0f);
                    context.cmd.SetGlobalFloat(k_DepthToleranceId, data.depthTolerance);
                    Blitter.BlitTexture(context.cmd, data.motion, k_BlitScaleBias, data.material, 0);

                    if (data.eye != null)
                    {
                        data.eye.lastWritten = data.target;
                        data.eye.lastFrame = data.frame;
                        data.eye.viewProjection = data.viewProjection;
                        data.eye.resolutionScale = data.resolutionScale;
                    }
                });
                return output;
            }
        }
    }
}
