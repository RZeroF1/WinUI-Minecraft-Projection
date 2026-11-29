using System.Text.Json;

namespace RZeroF1.Minecraft.Projection;

internal readonly record struct ProjectionTextureFrame(int Index, int DurationTicks);

internal enum ProjectionTextureInterpolation { Discrete = 0, Rgba = 1, PreserveAlpha = 2, Unknown }

internal sealed record ProjectionTextureAnimation
{
    private const int MaxTextureLayers = 2048;
    private const int MaxSequenceFrames = 65536;
    private readonly long[] _endTicks;

    private ProjectionTextureAnimation(byte[] atlasPng, int width, int height, ProjectionTextureFrame[] frames, bool interpolate)
    {
        AtlasPng = atlasPng;
        FrameWidth = width;
        FrameHeight = height;
        Interpolate = interpolate;
        Interpolation = interpolate ? ProjectionTextureInterpolation.Unknown : ProjectionTextureInterpolation.Discrete;
        Frames = frames;
        _endTicks = new long[frames.Length];
        long end = 0;
        for (var index = 0; index < frames.Length; index++)
            _endTicks[index] = end += frames[index].DurationTicks;
    }

    internal byte[] AtlasPng { get; }
    internal int FrameWidth { get; }
    internal int FrameHeight { get; }
    internal bool Interpolate { get; }
    internal ProjectionTextureInterpolation Interpolation { get; private init; }
    internal IReadOnlyList<ProjectionTextureFrame> Frames { get; }
    internal long EstimatedCpuBytes => AtlasPng.LongLength + Frames.Count * 16L;

    internal ProjectionTextureAnimation ForClient(ProjectionVersionSelection client)
    {
        if (!Interpolate || client.Status == ProjectionVersionStatus.IdentityMismatch ||
            (client.Status != ProjectionVersionStatus.Verified && client.Embedded is null))
            return this;
        var mode = (client.Version?.Id ?? client.RequestedVersion) switch
        {
            "1.17.1" or "1.19.2" or "1.20.6" or "1.21" or "1.21.1" => ProjectionTextureInterpolation.PreserveAlpha,
            "1.21.2" or "1.21.3" or "1.21.4" or "1.21.5" or "1.21.6" or "1.21.7" or "1.21.8" or "1.21.9" or
                "26.1.2" or "26.2" or "26.3" or "26.4-snapshot-6" or "26.4-snapshot-7" => ProjectionTextureInterpolation.Rgba,
            _ => ProjectionTextureInterpolation.Unknown
        };
        return this with { Interpolation = mode };
    }

    internal (int Current, int Next, float Fraction) At(double ticks)
    {
        var tick = (long)(Math.Floor(ticks) % _endTicks[^1]);
        if (tick < 0) tick += _endTicks[^1];
        var index = Array.BinarySearch(_endTicks, tick + 1);
        if (index < 0) index = ~index;
        var frame = Frames[index];
        var elapsed = tick - (_endTicks[index] - frame.DurationTicks);
        return (frame.Index, Frames[(index + 1) % Frames.Count].Index,
            Interpolation is ProjectionTextureInterpolation.Rgba or ProjectionTextureInterpolation.PreserveAlpha
                ? (float)elapsed / frame.DurationTicks : 0);
    }

    internal static (ProjectionTextureAnimation? Timeline, int FirstFrameIndex, string? Limit) Parse(
        JsonElement animation, byte[] png, int frameWidth, int frameHeight, int tileCount)
    {
        var duration = animation.TryGetProperty("frametime", out var time) ? time.GetInt32() : 1;
        if (duration <= 0) throw new FormatException("Frame time must be positive.");
        var interpolate = animation.TryGetProperty("interpolate", out var interpolation) && interpolation.GetBoolean();
        var explicitFrames = animation.TryGetProperty("frames", out var sequence) && sequence.GetArrayLength() > 0;
        var count = explicitFrames ? sequence.GetArrayLength() : tileCount;
        var limit = count > 1 && tileCount > MaxTextureLayers ? "AnimationTextureArrayLayerLimit" :
            count > MaxSequenceFrames ? "TextureAnimationSequenceBudgetExceeded" : null;
        var frames = count > 1 && limit is null ? new ProjectionTextureFrame[count] : null;
        var entriesToRead = count > MaxSequenceFrames || (frames is null && !explicitFrames) ? 1 : count;
        var firstFrameIndex = 0;
        var entries = explicitFrames ? sequence.EnumerateArray() : default;
        for (var index = 0; index < entriesToRead; index++)
        {
            var tile = index;
            var length = duration;
            if (explicitFrames)
            {
                entries.MoveNext();
                var entry = entries.Current;
                if (entry.ValueKind == JsonValueKind.Object)
                {
                    tile = entry.GetProperty("index").GetInt32();
                    if (entry.TryGetProperty("time", out var custom)) length = custom.GetInt32();
                }
                else
                    tile = entry.GetInt32();
            }
            if ((uint)tile >= tileCount || length <= 0)
                throw new FormatException("Frame index or duration out of range.");
            if (index == 0) firstFrameIndex = tile;
            if (frames is not null) frames[index] = new(tile, length);
        }
        return (frames is null ? null : new(png, frameWidth, frameHeight, frames, interpolate), firstFrameIndex, limit);
    }
}
