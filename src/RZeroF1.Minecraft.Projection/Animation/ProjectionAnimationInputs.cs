using System.Collections.Frozen;

namespace RZeroF1.Minecraft.Projection;

/// <summary>Immutable runtime animation inputs keyed by projection source block position.</summary>
public sealed class ProjectionAnimationInputs
{
    private readonly FrozenDictionary<ProjectionPosition, ProjectionBlockAnimationInput> _blocks;

    /// <summary>Copies and validates the per-block samples. Omit a channel to leave its state unknown.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="blocks"/> is null.</exception>
    /// <exception cref="ArgumentException">Two entries have the same source position.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A supplied channel contains an invalid sample.</exception>
    public ProjectionAnimationInputs(IEnumerable<KeyValuePair<ProjectionPosition, ProjectionBlockAnimationInput>> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var snapshot = new Dictionary<ProjectionPosition, ProjectionBlockAnimationInput>();
        foreach (var (position, input) in blocks)
        {
            if (!snapshot.TryAdd(position, input))
                throw new ArgumentException($"Duplicate animation sample at {position}.", nameof(blocks));
            Validate(position, input);
        }
        _blocks = snapshot.ToFrozenDictionary();
    }

    /// <summary>The supplied samples. An absent entry leaves its block in the canonical pose.</summary>
    public IReadOnlyDictionary<ProjectionPosition, ProjectionBlockAnimationInput> Blocks => _blocks;

    internal ProjectionBlockAnimationInput At(ProjectionPosition position) => _blocks.GetValueOrDefault(position);

    private static void Validate(ProjectionPosition position, ProjectionBlockAnimationInput input)
    {
        if (input.Chest is { } chest && (!Unit(chest.PreviousOpenness) || !Unit(chest.Openness)))
            throw Invalid(position, "Chest openness must be between 0 and 1.");
        if (input.Bell is { } bell && (!double.IsFinite(bell.RingTick) || !Enum.IsDefined(bell.Direction)))
            throw Invalid(position, "Bell strike time must be finite and direction must be a defined value.");
        if (input.Book is { } book && (book.AgeTicks < 0 ||
            !Unit(book.PreviousOpenness) || !Unit(book.Openness) ||
            !float.IsFinite(book.PreviousFlip) || !float.IsFinite(book.Flip) ||
            !float.IsFinite(book.PreviousYawRadians) || !float.IsFinite(book.YawRadians)))
            throw Invalid(position, "Book age must be nonnegative, openness must be between 0 and 1, and flip and yaw must be finite.");
        if (input.Spawner is { } spawner &&
            (!double.IsFinite(spawner.PreviousSpinDegrees) || !double.IsFinite(spawner.SpinDegrees)))
            throw Invalid(position, "Spawner spin must be finite.");
    }

    private static bool Unit(float value) => value is >= 0 and <= 1;

    private static ArgumentOutOfRangeException Invalid(ProjectionPosition position, string message) =>
        new("blocks", $"Invalid animation sample at {position}. {message}");
}

/// <summary>Independent inputs for the effects that can occur at a source block.</summary>
public readonly record struct ProjectionBlockAnimationInput(
    ProjectionChestAnimationInput? Chest = null,
    ProjectionBellAnimationInput? Bell = null,
    ProjectionBookAnimationInput? Book = null,
    ProjectionBannerAnimationInput? Banner = null,
    ProjectionSpawnerAnimationInput? Spawner = null);

/// <summary>Raw lid progress at the two adjacent game ticks, from 0 (closed) to 1 (open).
/// For a double chest supply the effective maximum of both lids at both ticks to each source half.</summary>
public readonly record struct ProjectionChestAnimationInput(float PreviousOpenness, float Openness);

/// <summary>Horizontal direction of the recorded bell strike.</summary>
public enum ProjectionBellStrikeDirection
{
    /// <summary>Strike direction is unknown. The bell retains its canonical pose.</summary>
    Unknown,
    /// <summary>North, towards negative Z.</summary>
    North,
    /// <summary>South, towards positive Z.</summary>
    South,
    /// <summary>East, towards positive X.</summary>
    East,
    /// <summary>West, towards negative X.</summary>
    West
}

/// <summary>Bell strike origin expressed in session ticks and the source strike direction.</summary>
public readonly record struct ProjectionBellAnimationInput(double RingTick, ProjectionBellStrikeDirection Direction);

/// <summary>Recorded adjacent enchantment-table samples. Age is the current entity tick.
/// Flip is the unwrapped page counter, openness is 0 to 1 and yaw is in radians.</summary>
public readonly record struct ProjectionBookAnimationInput(
    int AgeTicks, float PreviousFlip, float Flip, float PreviousOpenness, float Openness,
    float PreviousYawRadians, float YawRadians);

/// <summary>The actual world block position and world game tick corresponding to session tick zero.</summary>
public readonly record struct ProjectionBannerAnimationInput(ProjectionPosition WorldPosition, long WorldTickAtZero);

/// <summary>Recorded previous and current raw spin from the spawner state.
/// The renderer scales the interpolated spin by ten to obtain display degrees.</summary>
public readonly record struct ProjectionSpawnerAnimationInput(double PreviousSpinDegrees, double SpinDegrees);
