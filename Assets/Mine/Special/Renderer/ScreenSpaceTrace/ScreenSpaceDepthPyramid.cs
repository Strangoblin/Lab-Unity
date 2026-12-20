// ═══════════════════════════════════════════════════════════════
//  ScreenSpaceDepthPyramid — lazy, frame-local RenderGraph depth hierarchy service.
// ═══════════════════════════════════════════════════════════════
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using System.Collections.Generic;

namespace Mine.ScreenSpaceTrace
{
    public static class ScreenSpaceDepthPyramid
    {
        public struct Request
        {
            public TextureHandle Source;
            public ComputeShader Shader;
            public int SourceRevision;
            public int Width;
            public int Height;
            public Vector4 SourceUvScaleBias;
            public Vector4 ZBufferParams;
            public float NearPlane;
            public float FarPlane;
            public bool LinearDepth;
            public bool DeviceDepth;
            public bool Orthographic;
            public bool ReversedZ;
        }

        public readonly struct Result
        {
            public readonly TextureHandle Texture;
            public readonly int Width;
            public readonly int Height;
            public readonly int MipCount;

            internal Result(TextureHandle texture, int width, int height, int mipCount)
            {
                Texture = texture;
                Width = width;
                Height = height;
                MipCount = mipCount;
            }
        }

        private sealed class FrameCache : ContextItem
        {
            public readonly List<CacheEntry> Entries = new();
            public FrameCache() { }
            public override void Reset() => Entries.Clear();
        }

        private struct CacheEntry
        {
            public RenderGraph Graph;
            public Request Request;
            public Result Result;
        }

        private sealed class CopyPassData
        {
            public Request Request;
            public TextureHandle Destination;
            public int Kernel;
            public int ExtraMips;
        }

        private struct ReduceStep
        {
            public int Kernel;
            public int SourceMip;
            public int StepCount;
            public int SourceWidth;
            public int SourceHeight;
            public int DestWidth;
            public int DestHeight;
            public bool UseUavSource;
            public bool SingleWorkgroup;
            public bool ExactMulti;
        }

        private sealed class ReduceChainPassData
        {
            public ComputeShader Shader;
            public TextureHandle Texture;
            public float FarPlane;
            public List<ReduceStep> Steps;
        }

        public static bool TryGet(RenderGraph graph, ContextContainer frameData, Request request,
            out Result result, out string reason)
        {
            result = default;
            reason = Validate(graph, frameData, request);
            if (reason != null)
                return false;
            FrameCache cache = frameData.GetOrCreate<FrameCache>();
            foreach (CacheEntry entry in cache.Entries)
            {
                if (entry.Graph == graph && SameRequest(entry.Request, request))
                {
                    result = entry.Result;
                    return true;
                }
            }
            int mipCount = 1;
            for (int size = Mathf.Max(request.Width, request.Height); size > 1; size >>= 1)
                mipCount++;
            TextureHandle texture = graph.CreateTexture(new TextureDesc(request.Width, request.Height)
            {
                name = "Screen Trace Eye Depth Pyramid",
                format = GraphicsFormat.R32_SFloat,
                dimension = TextureDimension.Tex2D,
                slices = 1,
                msaaSamples = MSAASamples.None,
                useMipMap = true,
                autoGenerateMips = false,
                enableRandomWrite = true,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            });

            int currentMip = RecordCopyStage(graph, request, texture, mipCount);
            if (currentMip < mipCount - 1)
                RecordReduceChain(graph, request, texture, currentMip, mipCount);

            result = new Result(texture, request.Width, request.Height, mipCount);
            cache.Entries.Add(new CacheEntry { Graph = graph, Request = request, Result = result });
            return true;
        }

        private static int CountExact2x2Steps(int width, int height, int remainingMips, int maxSteps)
        {
            int steps = 0;
            int w = width;
            int h = height;
            while (steps < maxSteps && steps < remainingMips && (w & 1) == 0 && (h & 1) == 0 && w >= 2 && h >= 2)
            {
                w >>= 1;
                h >>= 1;
                steps++;
            }
            return steps;
        }

        private static string Validate(RenderGraph graph, ContextContainer frameData, Request request)
        {
            if (graph == null || frameData == null || !request.Source.IsValid() || request.Shader == null)
                return "Missing graph, frame data, depth source or compute shader.";
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat,
                GraphicsFormatUsage.LoadStore | GraphicsFormatUsage.Sample))
                return "Compute shaders or R32_SFloat load/store are unavailable.";
            if (request.Width < 1 || request.Height < 1 || request.Width > SystemInfo.maxTextureSize
                || request.Height > SystemInfo.maxTextureSize || !float.IsFinite(request.NearPlane)
                || !float.IsFinite(request.FarPlane) || request.NearPlane <= 0f || request.FarPlane <= request.NearPlane
                || !Finite(request.SourceUvScaleBias) || request.SourceUvScaleBias.x == 0f
                || request.SourceUvScaleBias.y == 0f || !Finite(request.ZBufferParams))
                return "Invalid viewport, UV mapping or depth conversion parameters.";
            TextureDesc source = graph.GetTextureDesc(request.Source);
            if (source.dimension != TextureDimension.Tex2D || source.slices > 1 || source.msaaSamples != MSAASamples.None)
                return "Only resolved, single-slice 2D depth is supported; resolve MSAA/XR in the caller.";
            if (!request.Shader.HasKernel("CopyDepth") || !request.Shader.HasKernel("ReduceDepth"))
                return "Depth pyramid kernels are missing.";
            return null;
        }

        private static bool Finite(Vector4 value) => float.IsFinite(value.x) && float.IsFinite(value.y)
            && float.IsFinite(value.z) && float.IsFinite(value.w);

        private static bool SameRequest(Request first, Request second) => first.Source.Equals(second.Source)
            && first.Shader == second.Shader && first.SourceRevision == second.SourceRevision
            && first.Width == second.Width && first.Height == second.Height
            && first.SourceUvScaleBias.Equals(second.SourceUvScaleBias) && first.ZBufferParams.Equals(second.ZBufferParams)
            && first.NearPlane == second.NearPlane && first.FarPlane == second.FarPlane
            && first.LinearDepth == second.LinearDepth && first.DeviceDepth == second.DeviceDepth
            && first.Orthographic == second.Orthographic && first.ReversedZ == second.ReversedZ;

        private static bool UseDeviceDepth(Request request) => request.DeviceDepth && !request.LinearDepth;

        private static float FarSentinel(Request request) =>
            UseDeviceDepth(request) ? (request.ReversedZ ? 0f : 1f) : request.FarPlane;

        private static int RecordCopyStage(RenderGraph graph, Request request, TextureHandle destination, int mipCount)
        {
            int exactSteps = CountExact2x2Steps(request.Width, request.Height, mipCount - 1, 3);
            string kernelName = exactSteps == 3 ? "CopyAndReduce3"
                : exactSteps == 2 ? "CopyAndReduce2"
                : exactSteps == 1 ? "CopyAndReduce1" : null;
            if (kernelName != null && request.Shader.HasKernel(kernelName))
            {
                using var builder = graph.AddComputePass<CopyPassData>("Screen Trace Copy And Reduce Depth", out var data);
                data.Request = request;
                data.Destination = destination;
                data.Kernel = request.Shader.FindKernel(kernelName);
                data.ExtraMips = exactSteps;
                builder.UseTexture(request.Source, AccessFlags.Read);
                builder.UseTexture(destination, AccessFlags.Write);
                builder.SetRenderFunc((CopyPassData pass, ComputeGraphContext context) =>
                {
                    Request input = pass.Request;
                    context.cmd.SetComputeTextureParam(input.Shader, pass.Kernel, SourceDepthId, input.Source);
                    context.cmd.SetComputeTextureParam(input.Shader, pass.Kernel, Destination0Id, pass.Destination, 0);
                    context.cmd.SetComputeTextureParam(input.Shader, pass.Kernel, Destination1Id, pass.Destination, 1);
                    if (pass.ExtraMips >= 2)
                        context.cmd.SetComputeTextureParam(input.Shader, pass.Kernel, Destination2Id, pass.Destination, 2);
                    if (pass.ExtraMips >= 3)
                        context.cmd.SetComputeTextureParam(input.Shader, pass.Kernel, Destination3Id, pass.Destination, 3);
                    context.cmd.SetComputeVectorParam(input.Shader, DestinationSizeId, new Vector4(input.Width, input.Height, 0, 0));
                    context.cmd.SetComputeVectorParam(input.Shader, SourceUvScaleBiasId, input.SourceUvScaleBias);
                    context.cmd.SetComputeVectorParam(input.Shader, SourceZBufferParamsId, input.ZBufferParams);
                    context.cmd.SetComputeVectorParam(input.Shader, DepthParamsId,
                        new Vector4(input.NearPlane, FarSentinel(input), input.Orthographic ? 1 : 0, input.ReversedZ ? 1 : 0));
                    context.cmd.SetComputeIntParam(input.Shader, SourceIsLinearId, input.LinearDepth ? 1 : 0);
                    context.cmd.SetComputeIntParam(input.Shader, StoreDeviceDepthId, UseDeviceDepth(input) ? 1 : 0);
                    context.cmd.DispatchCompute(input.Shader, pass.Kernel, (input.Width + 15) / 16, (input.Height + 15) / 16, 1);
                });
                return exactSteps;
            }

            using (var builder = graph.AddComputePass<CopyPassData>("Screen Trace Copy Depth", out var data))
            {
                data.Request = request;
                data.Destination = destination;
                data.Kernel = request.Shader.FindKernel("CopyDepth");
                data.ExtraMips = 0;
                builder.UseTexture(request.Source, AccessFlags.Read);
                builder.UseTexture(destination, AccessFlags.Write);
                builder.SetRenderFunc((CopyPassData pass, ComputeGraphContext context) =>
                {
                    Request input = pass.Request;
                    context.cmd.SetComputeTextureParam(input.Shader, pass.Kernel, SourceDepthId, input.Source);
                    context.cmd.SetComputeTextureParam(input.Shader, pass.Kernel, DestinationId, pass.Destination, 0);
                    context.cmd.SetComputeVectorParam(input.Shader, DestinationSizeId, new Vector4(input.Width, input.Height, 0, 0));
                    context.cmd.SetComputeVectorParam(input.Shader, SourceUvScaleBiasId, input.SourceUvScaleBias);
                    context.cmd.SetComputeVectorParam(input.Shader, SourceZBufferParamsId, input.ZBufferParams);
                    context.cmd.SetComputeVectorParam(input.Shader, DepthParamsId,
                        new Vector4(input.NearPlane, FarSentinel(input), input.Orthographic ? 1 : 0, input.ReversedZ ? 1 : 0));
                    context.cmd.SetComputeIntParam(input.Shader, SourceIsLinearId, input.LinearDepth ? 1 : 0);
                    context.cmd.SetComputeIntParam(input.Shader, StoreDeviceDepthId, UseDeviceDepth(input) ? 1 : 0);
                    context.cmd.DispatchCompute(input.Shader, pass.Kernel, (input.Width + 7) / 8, (input.Height + 7) / 8, 1);
                });
            }
            return 0;
        }

        private static void RecordReduceChain(RenderGraph graph, Request request, TextureHandle texture,
            int startMip, int mipCount)
        {
            var steps = new List<ReduceStep>(mipCount - 1 - startMip);
            bool hasUavReduce = request.Shader.HasKernel("ReduceDepthUAV");
            int currentMip = startMip;
            while (currentMip < mipCount - 1)
            {
                int srcWidth = Mathf.Max(1, request.Width >> currentMip);
                int srcHeight = Mathf.Max(1, request.Height >> currentMip);
                int remaining = mipCount - 1 - currentMip;

                if (srcWidth <= 32 && srcHeight <= 32 && remaining >= 2)
                {
                    int tailSteps = Mathf.Min(remaining, 4);
                    string tailKernel = tailSteps == 4 ? "ReduceTail4"
                        : tailSteps == 3 ? "ReduceTail3" : "ReduceTail2";
                    if (request.Shader.HasKernel(tailKernel))
                    {
                        steps.Add(new ReduceStep
                        {
                            Kernel = request.Shader.FindKernel(tailKernel),
                            SourceMip = currentMip,
                            StepCount = tailSteps,
                            SourceWidth = srcWidth,
                            SourceHeight = srcHeight,
                            UseUavSource = true,
                            SingleWorkgroup = true
                        });
                        currentMip += tailSteps;
                        continue;
                    }
                }

                int exactSteps = CountExact2x2Steps(srcWidth, srcHeight, remaining, 4);
                if (exactSteps >= 2)
                {
                    string exactKernel = exactSteps == 4 ? "ReduceExact4"
                        : exactSteps == 3 ? "ReduceExact3" : "ReduceExact2";
                    if (request.Shader.HasKernel(exactKernel))
                    {
                        steps.Add(new ReduceStep
                        {
                            Kernel = request.Shader.FindKernel(exactKernel),
                            SourceMip = currentMip,
                            StepCount = exactSteps,
                            SourceWidth = srcWidth,
                            SourceHeight = srcHeight,
                            UseUavSource = true,
                            ExactMulti = true
                        });
                        currentMip += exactSteps;
                        continue;
                    }
                }

                int dstMip = currentMip + 1;
                steps.Add(new ReduceStep
                {
                    Kernel = request.Shader.FindKernel(hasUavReduce ? "ReduceDepthUAV" : "ReduceDepth"),
                    SourceMip = currentMip,
                    StepCount = 1,
                    SourceWidth = srcWidth,
                    SourceHeight = srcHeight,
                    DestWidth = Mathf.Max(1, request.Width >> dstMip),
                    DestHeight = Mathf.Max(1, request.Height >> dstMip),
                    UseUavSource = hasUavReduce
                });
                currentMip = dstMip;
            }

            using var builder = graph.AddComputePass<ReduceChainPassData>("Screen Trace Reduce Depth Pyramid", out var data);
            data.Shader = request.Shader;
            data.Texture = texture;
            data.FarPlane = FarSentinel(request);
            data.Steps = steps;
            builder.UseTexture(texture, AccessFlags.ReadWrite);
            builder.SetRenderFunc<ReduceChainPassData>(ExecuteReduceChain);
        }

        private static void ExecuteReduceChain(ReduceChainPassData pass, ComputeGraphContext context)
        {
            context.cmd.SetComputeVectorParam(pass.Shader, DepthParamsId, new Vector4(0, pass.FarPlane, 0, 0));
            for (int i = 0; i < pass.Steps.Count; i++)
            {
                ReduceStep step = pass.Steps[i];
                if (step.SingleWorkgroup || step.ExactMulti)
                {
                    context.cmd.SetComputeTextureParam(pass.Shader, step.Kernel, SourceMipTexId, pass.Texture, step.SourceMip);
                    context.cmd.SetComputeVectorParam(pass.Shader, SourceSizeId, new Vector4(step.SourceWidth, step.SourceHeight, 0, 0));
                    context.cmd.SetComputeTextureParam(pass.Shader, step.Kernel, Destination0Id, pass.Texture, step.SourceMip + 1);
                    context.cmd.SetComputeTextureParam(pass.Shader, step.Kernel, Destination1Id, pass.Texture, step.SourceMip + 2);
                    if (step.StepCount >= 3)
                        context.cmd.SetComputeTextureParam(pass.Shader, step.Kernel, Destination2Id, pass.Texture, step.SourceMip + 3);
                    if (step.StepCount >= 4)
                        context.cmd.SetComputeTextureParam(pass.Shader, step.Kernel, Destination3Id, pass.Texture, step.SourceMip + 4);
                    if (step.SingleWorkgroup)
                        context.cmd.DispatchCompute(pass.Shader, step.Kernel, 1, 1, 1);
                    else
                        context.cmd.DispatchCompute(pass.Shader, step.Kernel, (step.SourceWidth + 15) / 16, (step.SourceHeight + 15) / 16, 1);
                    continue;
                }

                if (step.UseUavSource)
                {
                    context.cmd.SetComputeTextureParam(pass.Shader, step.Kernel, SourceMipTexId, pass.Texture, step.SourceMip);
                    context.cmd.SetComputeVectorParam(pass.Shader, SourceSizeId, new Vector4(step.SourceWidth, step.SourceHeight, 0, 0));
                }
                else
                {
                    context.cmd.SetComputeTextureParam(pass.Shader, step.Kernel, SourcePyramidId, pass.Texture);
                    context.cmd.SetComputeIntParam(pass.Shader, SourceMipId, step.SourceMip);
                }
                context.cmd.SetComputeTextureParam(pass.Shader, step.Kernel, DestinationId, pass.Texture, step.SourceMip + 1);
                context.cmd.SetComputeVectorParam(pass.Shader, DestinationSizeId, new Vector4(step.DestWidth, step.DestHeight, 0, 0));
                context.cmd.DispatchCompute(pass.Shader, step.Kernel, (step.DestWidth + 7) / 8, (step.DestHeight + 7) / 8, 1);
            }
        }

        private static readonly int SourceDepthId = Shader.PropertyToID("_SourceDepth");
        private static readonly int SourcePyramidId = Shader.PropertyToID("_SourcePyramid");
        private static readonly int SourceMipTexId = Shader.PropertyToID("_SourceMipTex");
        private static readonly int DestinationId = Shader.PropertyToID("_Destination");
        private static readonly int Destination0Id = Shader.PropertyToID("_Destination0");
        private static readonly int Destination1Id = Shader.PropertyToID("_Destination1");
        private static readonly int Destination2Id = Shader.PropertyToID("_Destination2");
        private static readonly int Destination3Id = Shader.PropertyToID("_Destination3");
        private static readonly int DestinationSizeId = Shader.PropertyToID("_DestinationSize");
        private static readonly int SourceSizeId = Shader.PropertyToID("_SourceSize");
        private static readonly int SourceUvScaleBiasId = Shader.PropertyToID("_SourceUvScaleBias");
        private static readonly int SourceZBufferParamsId = Shader.PropertyToID("_SourceZBufferParams");
        private static readonly int DepthParamsId = Shader.PropertyToID("_DepthParams");
        private static readonly int SourceMipId = Shader.PropertyToID("_SourceMip");
        private static readonly int SourceIsLinearId = Shader.PropertyToID("_SourceIsLinear");
        private static readonly int StoreDeviceDepthId = Shader.PropertyToID("_StoreDeviceDepth");
    }
}
