// ════════════════════════════════════════════════════════════
//  ITerrainProvider — 数据生成策略与工厂
// ════════════════════════════════════════════════════════════

namespace Mine.Terrain
{
    /// <summary>
    /// 向空网格写入高度与地表层；提供者不持有渲染资源。
    /// </summary>
    public interface ITerrainProvider
    {
        void Generate(TerrainGrid grid, TerrainSettings settings);
    }

    /// <summary>
    /// 按枚举创建内置提供者；后续可扩展为资产驱动的注册表。
    /// </summary>
    public static class TerrainProviderFactory
    {
        // 两条路径都填充同一个 CPU 查询网格。GPU 产物由渲染层接管。
        internal static TerrainGpuSurface Generate(TerrainGrid grid, TerrainSettings settings)
        {
            if (settings.UsesCompute)
                return TerrainGpuSurface.Generate(grid, settings);
            Create(settings.Provider).Generate(grid, settings);
            return null;
        }

        /// <summary>仅用于直接创建无渲染资源的 CPU 提供者。</summary>
        public static ITerrainProvider Create(TerrainProviderKind kind)
        {
            switch (kind)
            {
                case TerrainProviderKind.Flat:
                    return new FlatTerrainProvider();
                case TerrainProviderKind.Noise:
                    return new NoiseTerrainProvider();
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(kind), kind,
                        "Unsupported terrain provider.");
            }
        }
    }
}
