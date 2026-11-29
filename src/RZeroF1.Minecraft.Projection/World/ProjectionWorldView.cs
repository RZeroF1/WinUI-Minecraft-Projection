namespace RZeroF1.Minecraft.Projection;

internal sealed class ProjectionWorldView
{
    private readonly ProjectionDocument _document;
    private readonly IReadOnlyDictionary<ProjectionPosition, ProjectionBlock> _blockMap;
    private readonly IProjectionWorldContext? _context;

    internal ProjectionWorldView(ProjectionDocument document,
        IReadOnlyDictionary<ProjectionPosition, ProjectionBlock> blockMap, IProjectionWorldContext? context)
    {
        _document = document;
        _blockMap = blockMap;
        _context = context;
        DimensionId = context?.DimensionId;
        WorldBounds = context?.WorldBounds;
    }

    internal string? DimensionId { get; }
    internal ProjectionWorldBounds? WorldBounds { get; }

    internal float? GetMovingPistonProgress(ProjectionPosition position) =>
        _context?.GetMovingPistonProgress(position);

    internal ProjectionWorldBlock GetBlock(ProjectionPosition position)
    {
        if (_blockMap.TryGetValue(position, out var block))
            return ProjectionWorldBlock.FromState(_document.Palette[block.StateIndex]);
        foreach (var bounds in _document.CoveredRegions)
            if (bounds.Contains(position))
                return ProjectionWorldBlock.Air;
        if (WorldBounds is { } world && !world.Contains(position))
            return ProjectionWorldBlock.Unknown;
        return _context?.GetBlock(position) ?? ProjectionWorldBlock.Unknown;
    }
}
