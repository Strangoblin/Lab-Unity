using System;
using UnityEngine;

namespace Mine.SSVGI.Editor
{
    /// <summary>Build the same nested point sets for manual and automatic receiver bakes.</summary>
    public static class SurfaceLODBake
    {
        [Serializable]
        public sealed class Settings
        {
            [Min(2)] public int levels = 3;
            [Min(1.05f)] public float spacingScale = 1.5f;
            public bool buildProgressive = true;
        }

        public static VGIPointLayout BakeFromLayout(VGIPointLayout source, Settings settings = null)
        {
            settings ??= new Settings();
            var mode = settings.buildProgressive ? SSVGIManager.PointLodMode.Progressive : SSVGIManager.PointLodMode.Stage;
            var layout = SurfacePointBaker.BuildLodLayout(source, settings.levels, settings.spacingScale, (int)mode, out _);
            try
            {
                if (settings.buildProgressive) SurfacePointBaker.AttachProgressiveTable(layout);
                layout.sourceMesh = source.sourceMesh;
                return layout;
            }
            catch
            {
                SurfaceBakePipeline.ReleaseTemporary(layout);
                throw;
            }
        }
    }
}
