using System.Numerics;

namespace RZeroF1.Minecraft.Projection;

internal readonly record struct ProjectionAnimationSample(
    double Ticks, ProjectionPosition Position, Vector3 CameraDirection, ProjectionAnimationInputs? Inputs)
{
    internal Vector3? CameraLocalPosition { get; init; }
}

internal readonly record struct ProjectionPartFrame(Matrix4x4 Transform, Vector2 UvOffset)
{
    internal Vector2 UvScale { get; init; } = Vector2.One;
    internal static ProjectionPartFrame Identity => new(Matrix4x4.Identity, Vector2.Zero);
}

internal delegate ProjectionPartFrame ProjectionPrimitiveMotion(in ProjectionAnimationSample sample);

internal sealed record ProjectionBatchMotion(
    ProjectionPosition Position, Vector3 Origin, ProjectionPrimitiveMotion Evaluate)
{
    internal ProjectionBatchFrame Sample(int batchIndex, double ticks, Vector3 direction, ProjectionAnimationInputs? inputs,
        Vector3? sceneEye = null)
    {
        var local = Evaluate(new(ticks, Position, direction, inputs) { CameraLocalPosition = sceneEye - Origin });
        var transform = local.Transform.IsIdentity ? Matrix4x4.Identity :
            Matrix4x4.CreateTranslation(-Origin) * local.Transform * Matrix4x4.CreateTranslation(Origin);
        return new(batchIndex, transform, local.UvOffset) { UvScale = local.UvScale };
    }
}

internal sealed class ProjectionScenePlayer
{
    private readonly (int Batch, ProjectionBatchMotion Motion)[] _tracks;
    private readonly ProjectionBatchFrame[] _current;
    private readonly ProjectionBatchFrame[] _changes;
    private readonly int[] _changedTracks;
    private bool _initialized;

    internal ProjectionScenePlayer(ProjectionBakedScene scene)
    {
        _tracks = scene.Batches.Select((batch, index) => (batch.Motion, index))
            .Where(entry => entry.Motion is not null)
            .Select(entry => (entry.index, entry.Motion!)).ToArray();
        _current = new ProjectionBatchFrame[_tracks.Length];
        _changes = new ProjectionBatchFrame[_tracks.Length];
        _changedTracks = new int[_tracks.Length];
    }

    internal long EstimatedCpuBytes => _tracks.LongLength * 192;

    internal void Apply(ProjectionNativeRenderer renderer, double ticks, Vector3 direction,
        ProjectionAnimationInputs? inputs, CancellationToken cancellationToken, bool force = false, Vector3? sceneEye = null)
    {
        var changed = 0;
        for (var index = 0; index < _tracks.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (batch, motion) = _tracks[index];
            var frame = motion.Sample(batch, ticks, direction, inputs, sceneEye);
            if (!force && _initialized && _current[index] == frame) continue;
            _changes[changed] = frame;
            _changedTracks[changed++] = index;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (renderer.IsCreated)
            renderer.ApplyFrame(_changes.AsSpan(0, changed), ticks, cancellationToken);
        for (var change = 0; change < changed; change++)
            _current[_changedTracks[change]] = _changes[change];
        _initialized = true;
    }
}
