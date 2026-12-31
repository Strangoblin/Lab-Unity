using UnityEngine;
using System.Collections.Generic;

namespace Mine.Curves
{
    /// <summary>Rectangular cross sections for a continuous sweep.</summary>
    [CreateAssetMenu(menuName = "Mine/Curve/Mesh Profile")]
    public sealed class CurveMeshProfile : CurveProfile
    {
        public List<CurvePlacement> Sections = new();
        public override IReadOnlyList<CurvePlacement> Layers => Sections;
    }
}
