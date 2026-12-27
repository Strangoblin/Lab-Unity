using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mine.Interaction
{
    // The shared Origin texture has already discarded absolute height and motion.
    // Register through the manager, but let the Mist fixed tick request both poses
    // together, after MotionController.LateUpdate and ground recapture.
    [AddComponentMenu("Mine/Interaction/Mist Interaction Processor")]
    public sealed class MistInteractionProcessor : InteractionProcessor
    {
        public override string InteractionKey => "mist";
        [Tooltip("Closed MeshRenderers that displace local fog. Materials need no Interaction pass.")]
        public MeshRenderer[] interactors = System.Array.Empty<MeshRenderer>();

        private MistInteractionBodies _bodies;
        internal MistInteractionBodies SampleBodies()
        {
            _bodies ??= new MistInteractionBodies();
            _bodies.Sync(interactors);
            return _bodies;
        }

        // No originRT sampling or simulation on the shared Update clock. The
        // consumer requests poses only when local flow interaction is enabled.
        protected override bool CreateResources() => true;
        protected override void ProcessStep(float deltaTime, Vector2 worldDelta) { }
        protected override void BindTextures() { }
        protected override void BindGlobals() { }
        public override void ResetGlobals() { }
        protected override void ReleaseResources() => _bodies = null;
    }

    // The fallback anchor and the manager use the same fixed-step pose history.
    internal sealed class MistInteractionBodies
    {
        private sealed class Body
        {
            public MeshRenderer renderer;
            public Mesh mesh;
            public Matrix4x4 pose;
            public Vector4 shape;
            public bool initialized;
            public bool hidden;
        }

        private readonly List<Body> _bodies = new();
        private readonly MaterialPropertyBlock _props = new();
        private static readonly int Shape = Shader.PropertyToID("_ToonMotionShape");
        private static readonly int Pivot = Shader.PropertyToID("_ToonMotionPivotOS");
        private static readonly int Softness = Shader.PropertyToID("_UseVertexSoftness");
        public int Revision { get; private set; }
        public int Count => _bodies.Count;

        public void Sync(MeshRenderer[] renderers, MeshRenderer anchor = null)
        {
            int count = 0;
            int length = renderers != null ? renderers.Length : (anchor ? 1 : 0);
            for (int i = 0; i < length; i++)
            {
                var renderer = renderers != null ? renderers[i] : anchor;
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                    renderer.forceRenderingOff || !renderer.TryGetComponent(out MeshFilter filter) || !filter.sharedMesh)
                    continue;
                if (i > 0 && System.Array.IndexOf(renderers, renderer, 0, i) >= 0) continue;
                if (count == _bodies.Count) _bodies.Add(new Body());
                var body = _bodies[count++];
                if (body.renderer == renderer && body.mesh == filter.sharedMesh) continue;
                body.renderer = renderer;
                body.mesh = filter.sharedMesh;
                body.initialized = false;
                Revision++;
            }
            if (_bodies.Count == count) return;
            _bodies.RemoveRange(count, _bodies.Count - count);
            Revision++;
        }

        public void ResetHistory()
        {
            foreach (var body in _bodies) body.initialized = false;
        }

        // Scope this to the synchronous ground-camera request only. Never change
        // scene layers or let a moving body get baked into a cached obstacle.
        public void HideFromCapture(bool hide)
        {
            foreach (var body in _bodies)
            {
                if (!body.renderer) continue;
                if (hide)
                {
                    body.hidden = !body.renderer.forceRenderingOff;
                    if (body.hidden) body.renderer.forceRenderingOff = true;
                }
                else if (body.hidden)
                {
                    body.renderer.forceRenderingOff = false;
                    body.hidden = false;
                }
            }
        }

        public void Draw(CommandBuffer cmd, Material material, float fraction)
        {
            foreach (var body in _bodies)
            {
                var renderer = body.renderer;
                if (!renderer || !body.mesh) continue;
                renderer.GetPropertyBlock(_props);
                Vector4 shape = _props.GetVector(Shape);
                Vector4 pivot = _props.GetVector(Pivot);
                bool deform = shape.x > 0.0001f;
                if (!deform) shape = new Vector4(1,0,0,0);
                var current = renderer.localToWorldMatrix;
                if (!body.initialized)
                {
                    body.pose = current;
                    body.shape = shape;
                    body.initialized = true;
                }
                // Split a slow frame's motion between the remaining fixed ticks.
                if (fraction < 1f)
                {
                    for (int j=0; j<3; j++)
                        current.SetRow(j, Vector4.Lerp(body.pose.GetRow(j), current.GetRow(j), fraction));
                    shape = Vector4.Lerp(body.shape, shape, fraction);
                }
                var mat = renderer.sharedMaterial;
                float soft = deform && mat && mat.HasProperty(Softness) ? mat.GetFloat(Softness) : 0f;
                _props.Clear();
                _props.SetVector(Shape, shape);
                _props.SetVector(Pivot, pivot);
                _props.SetFloat(Softness, soft);
                _props.SetVector("_MistOldShape", body.shape);
                _props.SetMatrix("_MistBodyNow", current);
                _props.SetMatrix("_MistBodyPrev", body.pose);
                _props.SetVector("_MistBodySigns", new Vector4(Mathf.Sign(current.determinant), Mathf.Sign(body.pose.determinant),0,0));
                for (int sub=0; sub<body.mesh.subMeshCount; sub++)
                {
                    cmd.DrawMesh(body.mesh, Matrix4x4.identity, material, sub, 1, _props);
                    cmd.DrawMesh(body.mesh, Matrix4x4.identity, material, sub, 2, _props);
                }
                body.pose = current;
                body.shape = shape;
            }
        }
    }
}
