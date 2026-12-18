using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Mine.SSVGI
{
    // Each camera owns two bounded sets. Only owner != 0 represents a resident surface sample.
    internal sealed class StaticProbeCache : IDisposable
    {
        public GraphicsBuffer Current { get; private set; }
        public GraphicsBuffer Previous { get; private set; }
        public Vector4 Grid { get; private set; }
        public int Phase { get; private set; }

        public Vector4 Region { get; private set; }

        // Round the projected bounds out to tile boundaries. A camera intersecting the
        // bounds falls back to the viewport so clipping cannot drop near-plane fragments.
        static Rect Project(Bounds bounds, Matrix4x4 projection, int width, int height)
        {
            var min = Vector2.one;
            var max = Vector2.zero;
            for (int i = 0; i < 8; i++)
            {
                var vertex = bounds.center + Vector3.Scale(bounds.extents, new Vector3(
                    (i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                var clip = projection * new Vector4(vertex.x, vertex.y, vertex.z, 1);
                if (clip.w <= 0)
                    return new Rect(0, 0, width, height);
                Vector2 uv = new Vector2(clip.x, SystemInfo.graphicsUVStartsAtTop ? -clip.y : clip.y)
                    * (.5f / clip.w) + Vector2.one * .5f;
                min = Vector2.Min(min, uv);
                max = Vector2.Max(max, uv);
            }
            return Rect.MinMaxRect(Mathf.Clamp(min.x * width - 1, 0, width - 1),
                Mathf.Clamp(min.y * height - 1, 0, height - 1),
                Mathf.Clamp(max.x * width + 1, 1, width), Mathf.Clamp(max.y * height + 1, 1, height));
        }

        public void Prepare(int width, int height, SSVGIManager manager, bool update, Bounds bounds,
            Matrix4x4 projection)
        {
            var rect = Project(bounds, projection, width, height);
            int budget = Mathf.Clamp(manager.probeBudget, 1, 65536);
            int pitch = Mathf.Max(Mathf.Clamp(manager.probePixels, 2, 32),
                Mathf.CeilToInt(Mathf.Sqrt(rect.width * rect.height / budget)));
            int cols, rows, x, y;
            while (true)
            {
                x = Mathf.FloorToInt(rect.xMin / pitch);
                y = Mathf.FloorToInt(rect.yMin / pitch);
                cols = Mathf.CeilToInt(rect.xMax / pitch) - x;
                rows = Mathf.CeilToInt(rect.yMax / pitch) - y;
                if (cols * rows <= budget)
                    break;
                pitch += Mathf.Max(1, pitch / 32);
            }
            int slots = cols * rows;
            int limit = Mathf.Clamp(manager.updatesPerObservation, 1, slots);
            int phases = (slots + limit - 1) / limit;
            // Grow in powers of two, shrink below a quarter. Preserve old world points
            // across resizes and never reproject the unused tail of either allocation.
            int oldSlots = (int)(Grid.x * Grid.y);
            (Current, Previous) = (Previous, Current);
            int stride = Marshal.SizeOf<SSVGIManager.StaticProbe>();
            if (Previous == null)
            {
                Previous = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, stride);
                Phase = -1;
                oldSlots = 0;
            }
            if (Current == null || Current.count < slots || Current.count > budget || Current.count > slots * 4)
            {
                Current?.Dispose();
                Current = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                    Mathf.Min(budget, Mathf.NextPowerOfTwo(slots)), stride);
            }
            Region = new Vector4(x, y, oldSlots, 0);
            if (update)
                Phase = (Phase + 1) % phases;
            Grid = new Vector4(cols, rows, pitch, phases);
        }

        public SSVGIManager.StaticProbe[] Read()
        {
            var data = new SSVGIManager.StaticProbe[(int)(Grid.x * Grid.y)];
            Current.GetData(data, 0, 0, data.Length);
            return data;
        }

        public void Dispose()
        {
            Current?.Dispose();
            Previous?.Dispose();
            Current = Previous = null;
        }
    }
}
