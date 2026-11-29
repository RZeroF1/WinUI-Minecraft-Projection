namespace RZeroF1.Minecraft.Projection;

/// <summary>Inclusive block-coordinate bounds. A vertical range can leave X and Z unrestricted.</summary>
public readonly record struct ProjectionWorldBounds
{
    public ProjectionWorldBounds(ProjectionPosition min, ProjectionPosition max)
    {
        if (min.X > max.X || min.Y > max.Y || min.Z > max.Z)
            throw new ArgumentException("World bounds must be in ascending coordinate order.", nameof(max));
        Min = min;
        Max = max;
    }

    public ProjectionWorldBounds(int minY, int maxY)
        : this(new ProjectionPosition(int.MinValue, minY, int.MinValue),
            new ProjectionPosition(int.MaxValue, maxY, int.MaxValue))
    {
    }

    public ProjectionPosition Min { get; }
    public ProjectionPosition Max { get; }
    public int MinY => Min.Y;
    public int MaxY => Max.Y;

    public bool Contains(ProjectionPosition position) =>
        position.X >= Min.X && position.X <= Max.X &&
        position.Y >= Min.Y && position.Y <= Max.Y &&
        position.Z >= Min.Z && position.Z <= Max.Z;
}

/// <summary>A block sample. A default sample is unknown, and confirmed air can have no specific air state.</summary>
public readonly record struct ProjectionWorldBlock
{
    private ProjectionWorldBlock(bool isKnown, ProjectionState? state)
    {
        IsKnown = isKnown;
        State = state;
    }

    public bool IsKnown { get; }
    public bool IsAir => IsKnown && (State is null || State.IsAir);
    public ProjectionState? State { get; }

    public static ProjectionWorldBlock Unknown => default;
    public static ProjectionWorldBlock Air => new(true, null);

    public static ProjectionWorldBlock FromState(ProjectionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new(true, state);
    }
}

/// <summary>
/// Optional immutable world snapshot in projection-document coordinates. Queries can run on a background thread.
/// Hosts translate document coordinates to world coordinates and return unknown for unavailable blocks.
/// </summary>
public interface IProjectionWorldContext
{
    /// <summary>The dimension resource identifier, or null when unknown.</summary>
    string? DimensionId { get; }

    /// <summary>The world's inclusive bounds, or null when unknown. Snapshot coverage can be smaller.</summary>
    ProjectionWorldBounds? WorldBounds { get; }

    /// <summary>Returns the block sample at the specified document coordinate.</summary>
    ProjectionWorldBlock GetBlock(ProjectionPosition position);

    /// <summary>Returns an optional captured piston progress in [0, 1] at a moving block's document coordinate.</summary>
    float? GetMovingPistonProgress(ProjectionPosition position) => null;
}
