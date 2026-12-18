using UnityEngine;
using System.Collections.Generic;

namespace Mine.Surfaces
{
    /// <summary>均布之后按格点抽取三级嵌套集合。每级读取同一个索引表的前 Count 个点。</summary>
    public sealed class SurfaceSampleLod
    {
        public const int MaxLevel = 2;
        public IReadOnlyList<int> Indices { get; }
        public SurfaceSampling Sampling { get; }
        private readonly int[] _counts = new int[MaxLevel + 1];
        private readonly int[] _empty = new int[MaxLevel + 1];

        public int Count(int level) => _counts[level];
        public int EmptyPatches(int level) => _empty[level];

        public SurfaceSampleLod(SurfaceSampling sampling)
        {
            Sampling = sampling;
            var indices = new List<int>(sampling.Points.Count);
            var used = new bool[sampling.Points.Count];
            var represented = new bool[sampling.PatchCount];
            int empty = sampling.PatchCount;
            for (int level = MaxLevel; level >= 0; level--)
            {
                for (int i = 0; i < used.Length; i++)
                    if (!used[i] && Retain(sampling.Points[i], level))
                        Take(i);

                // 极小实例至少保留一个原有点，后续各级继承该点。
                if (indices.Count == 0 && used.Length != 0 && level > 0)
                {
                    int first = 0;
                    while (first < used.Length && !Retain(sampling.Points[first], level - 1))
                        first++;
                    Take(first < used.Length ? first : 0);
                }
                _counts[level] = indices.Count;
                _empty[level] = empty;
            }
            Indices = indices.AsReadOnly();

            void Take(int id)
            {
                indices.Add(id);
                used[id] = true;
                int patch = sampling.Points[id].Patch;
                if (represented[patch])
                    return;
                represented[patch] = true;
                empty--;
            }
        }

        private static bool Retain(SurfaceSampling.Sample p, int level)
        {
            if (level == 0)
                return true;
            // 不同面片错开抽取起点，防止小面片全部命中左下角。单行沿长轴抽取。
            uint phase = unchecked((uint)p.Patch * 2654435769u);
            int x = p.X + (int)(phase >> 24);
            int y = p.Y + (int)((phase >> 16) & 255);
            int stride = 1 << level;
            return p.SingleRow ? x % (stride * stride) == 0 : x % stride == 0 && y % stride == 0;
        }

        /// <summary>以基础间距的投影像素数自动选档，临界值留出回差。</summary>
        public static int Select(float pixels, int previous)
        {
            int level = Mathf.Clamp(previous, 0, MaxLevel);
            while (level < MaxLevel && pixels * (1 << level) < 5f)
                level++;
            while (level > 0 && pixels * (1 << (level - 1)) > 6f)
                level--;
            return level;
        }
    }
}
