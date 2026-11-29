using MinecraftRenderer.Nbt;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal sealed record ProjectionPistonSnapshot(
    ProjectionState MovedState, ProjectionFaceDirection Direction, float Progress, bool Extending, bool Source)
{
    private static readonly string[] Directions = ["down", "up", "north", "south", "west", "east"];

    internal static ProjectionPistonSnapshot Read(ProjectionBlockEntityData? data, int? dataVersion, float? sampledProgress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (data is null)
            throw new ProjectionViewException(S.UnknownData, "MissingMovingPistonBlockEntity");
        var payload = data.Payload;
        if (payload.ContainsKey("blockId") || payload.ContainsKey("blockData"))
            throw ProjectionViewException.Unsupported("NumericMovedBlockState");
        var byteFacing = dataVersion is 4325 or 4435 or 4438 or 4440 or 4554 or 4556 or 4671 or 4786 or 4790 or 4903 or 5023 or 5126;
        if (!byteFacing && dataVersion is not (1519 or 1631 or 1976 or 2230 or 2586 or 2730 or 2975 or 3120 or
            3337 or 3465 or 3839 or 3955 or 4082 or 4189))
            throw new ProjectionViewException(S.UnknownData, "UnverifiedMovingPistonSourceDataVersion");

        var stateTag = Required<NbtCompound>(payload, "blockState");
        var name = Required<NbtString>(stateTag, "Name").Value;
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0 ? !IsResourcePart(name, allowSlash: true) :
            !IsResourcePart(name.AsSpan(0, colon), allowSlash: false) || !IsResourcePart(name.AsSpan(colon + 1), allowSlash: true))
            throw Invalid("blockState.Name");
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        if (stateTag.ContainsKey("Properties"))
            foreach (var (key, value) in Required<NbtCompound>(stateTag, "Properties"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (value is not NbtString { Value.Length: > 0 } text || !IsResourcePart(key, allowSlash: false))
                    throw Invalid("blockState.Properties");
                properties.Add(key, text.Value);
            }

        var facingId = Required<NbtTag>(payload, "facing") switch
        {
            NbtInt facing => facing.Value,
            NbtByte facing when byteFacing => facing.Value,
            _ => throw Invalid("facing")
        };
        if ((uint)facingId >= Directions.Length ||
            !ProjectionModelGeometry.TryParseFaceDirection(Directions[facingId], out var direction))
            throw Invalid("facing");
        var progress = sampledProgress ?? Required<NbtFloat>(payload, "progress").Value;
        if (!float.IsFinite(progress) || progress is < 0 or > 1)
            throw Invalid(sampledProgress.HasValue ? "worldProgress" : "progress");
        return new(new ProjectionState(name, properties), direction, progress, ReadBool(payload, "extending"), ReadBool(payload, "source"));
    }

    internal static ProjectionViewException Invalid(string field) =>
        new(S.InvalidData, $"InvalidMovingPistonField({field})");

    private static bool ReadBool(NbtCompound owner, string field) => Required<NbtByte>(owner, field).Value switch
    {
        0 => false,
        1 => true,
        _ => throw Invalid(field)
    };

    private static T Required<T>(NbtCompound owner, string field) where T : NbtTag
    {
        if (!owner.TryGetValue(field, out var value))
            throw new ProjectionViewException(S.UnknownData, $"MissingMovingPistonField({field})");
        return value as T ?? throw Invalid(field);
    }

    private static bool IsResourcePart(ReadOnlySpan<char> value, bool allowSlash)
    {
        if (value.IsEmpty)
            return false;
        foreach (var character in value)
            if (character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '.') &&
                !(allowSlash && character == '/'))
                return false;
        return true;
    }
}
