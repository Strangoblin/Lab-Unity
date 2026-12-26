using System;
using UnityEngine;

namespace Mine.Rendering
{
    /// <summary>Wrapped UV phases for the five bands of Volume_TextureDensity.</summary>
    public static class VolumeScroll
    {
        public static void Compute(double time, float speed, float rotationDegrees, float frequency,
            out Vector4 scrollA, out Vector4 scrollB, out Vector4 scrollC, float detailSpreadDegrees = 0f)
        {
            double radians = rotationDegrees * Math.PI / 180.0;
            double x = Math.Cos(radians);
            double z = Math.Sin(radians);
            double cycles = speed * time * frequency;
            // Rotate velocity before wrapping. Rotating an already wrapped UV would jump each cycle.
            double spread = detailSpreadDegrees * Math.PI / 180.0;
            double cos = Math.Cos(spread), sin = Math.Sin(spread);
            Vector2 Phase(double factor, double dx, double dz)
            {
                double u = cycles * factor * dx;
                double v = cycles * factor * dz;
                return new Vector2((float)(u - Math.Floor(u)), (float)(v - Math.Floor(v)));
            }

            // Cumulative frequency ratios match VolumeSamplingFunction.hlsl.
            const double f1 = 2.02, f2 = f1 * 2.23, f3 = f2 * 2.41, f4 = f3 * 2.62;
            double plusX = x * cos - z * sin, plusZ = z * cos + x * sin;
            double minusX = x * cos + z * sin, minusZ = z * cos - x * sin;
            Vector2 p0 = Phase(1.0, x, z);
            Vector2 p1 = Phase(f1 * 1.15, plusX, plusZ);
            Vector2 p2 = Phase(f2 * 1.30, minusX, minusZ);
            Vector2 p3 = Phase(f3 * 1.45, plusX, plusZ);
            Vector2 p4 = Phase(f4 * 1.60, minusX, minusZ);
            scrollA = new Vector4(p0.x, p0.y, p1.x, p1.y);
            scrollB = new Vector4(p2.x, p2.y, p3.x, p3.y);
            scrollC = new Vector4(p4.x, p4.y, 0f, 0f);
        }
    }
}
