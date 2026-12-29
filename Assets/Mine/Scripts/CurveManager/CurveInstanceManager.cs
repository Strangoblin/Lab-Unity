using System;

namespace Mine.Curves
{
    /// <summary>Distribute instances on local paths, independently of the curve editor and mesh sweeps.</summary>
    public sealed class CurveInstanceManager : CurveOutput
    {
        public override Type ProfileType => typeof(CurveInstanceProfile);

        protected override void BindResources(Batch batch, CurvePlacement layer)
        {
            batch.Mesh = ((CurveInstanceLayer)layer).Mesh;
        }

        protected override void Build(Batch batch, CurvePath path, CurvePlacement layer)
        {
            var rule = (CurveInstanceLayer)layer;
            int count = rule.GetCount(path, out int first);
            batch.Resize(count);
            for (int i = 0; i < count; i++)
                batch.Local[i] = rule.Matrix(rule.Sample(path, i, count, first));
        }
    }
}
