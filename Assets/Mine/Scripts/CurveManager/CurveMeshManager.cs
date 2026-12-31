using UnityEngine;
using System;

namespace Mine.Curves
{
    /// <summary>Sweep continuous sections independently of instance placement.</summary>
    public sealed class CurveMeshManager : CurveOutput
    {
        public override Type ProfileType => typeof(CurveMeshProfile);

        protected override void Build(Batch batch, CurvePath path, CurvePlacement layer)
        {
            batch.Owned = true;
            batch.Mesh = CurveSweep.Build(path, layer, batch.Mesh);
            batch.Resize(1);
            batch.Local[0] = Matrix4x4.identity;
        }
    }
}
