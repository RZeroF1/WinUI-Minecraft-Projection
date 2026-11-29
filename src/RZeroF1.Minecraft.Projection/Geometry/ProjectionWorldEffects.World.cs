using System.Collections.Frozen;
using MinecraftRenderer.Nbt;
using D = RZeroF1.Minecraft.Projection.ProjectionFaceDirection;

namespace RZeroF1.Minecraft.Projection;

/// <summary>Optional runtime observations supplementing a projection world snapshot.</summary>
public interface IProjectionWorldEffectsContext : IProjectionWorldContext
{
    /// <summary>Returns the observed gateway timers and vanilla dimension height parameter, when available.</summary>
    ProjectionGatewayRuntimeState? GetGatewayRuntimeState(ProjectionPosition position) => null;

    /// <summary>Returns the observed conduit activation, hunting flag and clocks, when available.</summary>
    ProjectionConduitRuntimeState? GetConduitRuntimeState(ProjectionPosition position) => null;

    /// <summary>Returns the target client's light dampening for the effective state at the given coordinate, from 0 through 15.</summary>
    int? GetBeaconLightDampening(ProjectionPosition position, ProjectionState state) => null;

    /// <summary>Returns the target client's gateway face visibility with respect to the supplied effective neighboring state.</summary>
    bool? GetGatewayFaceVisibility(ProjectionPosition position, ProjectionPosition neighbor, ProjectionState state) => null;
}

/// <summary>Gateway clock values at a reference point in the session timeline.</summary>
/// <param name="AgeTicks">Gateway age in ticks, if known.</param>
/// <param name="CooldownRemainingTicks">Remaining ticks in the current teleport cooldown, if known.</param>
/// <param name="SpawnHeight">Vanilla renderer's dimension height argument in its original coordinates, if known.</param>
/// <param name="ReferenceTicks">Corresponding Projection animation time in ticks.</param>
public readonly record struct ProjectionGatewayRuntimeState(
    long? AgeTicks, int? CooldownRemainingTicks, int? SpawnHeight, double ReferenceTicks = 0);

/// <summary>Conduit render state and client-side local clocks at the corresponding Projection animation time.</summary>
public readonly record struct ProjectionConduitRuntimeState(
    bool Active, bool? Hunting, int? TickCount = null, float? ActiveRotationTicks = null, double ReferenceTicks = 0);

internal static partial class ProjectionWorldEffects
{
    private static readonly FrozenSet<string> BeaconBaseBlocks = new[]
    {
        "minecraft:netherite_block", "minecraft:emerald_block", "minecraft:diamond_block",
        "minecraft:gold_block", "minecraft:iron_block"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> ConduitFrameBlocks = new[]
    {
        "minecraft:prismarine", "minecraft:prismarine_bricks", "minecraft:dark_prismarine", "minecraft:sea_lantern"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, uint> BeaconDyes = new Dictionary<string, uint>(StringComparer.Ordinal)
    {
        ["white"] = 0xf9fffe, ["orange"] = 0xf9801d, ["magenta"] = 0xc74ebd, ["light_blue"] = 0x3ab3da,
        ["yellow"] = 0xfed83d, ["lime"] = 0x80c71f, ["pink"] = 0xf38baa, ["gray"] = 0x474f52,
        ["light_gray"] = 0x9d9d97, ["cyan"] = 0x169c9c, ["purple"] = 0x8932b8, ["blue"] = 0x3c44aa,
        ["brown"] = 0x835432, ["green"] = 0x5e7c16, ["red"] = 0xb02e26, ["black"] = 0x1d1d21
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly (D Face, int X, int Y, int Z)[] NeighborOffsets =
    [
        (D.Down, 0, -1, 0), (D.Up, 0, 1, 0), (D.North, 0, 0, -1),
        (D.South, 0, 0, 1), (D.West, -1, 0, 0), (D.East, 1, 0, 0)
    ];

    internal static ProjectionWorldEffectContext Inspect(ProjectionDocument document, ProjectionRenderPlanInput input,
        ProjectionWorldView world, CancellationToken token, IProjectionWorldContext? context = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Supports(input.Profile.Client)) return new();
        var position = input.Block.Position;
        var effects = context as IProjectionWorldEffectsContext;
        return input.Declaration.Recipe switch
        {
            "BeaconRenderer" => new(Beacon: InspectBeacon(world, effects, position, token)),
            "TheEndGatewayRenderer" => new(GatewayBeam: InspectGatewayBeam(document, input, effects, position),
                GatewayFaces: InspectGatewayFaces(world, effects, position)),
            "ConduitRenderer" => new(Conduit: InspectConduit(world, effects, position, token)),
            _ => new()
        };
    }

    private static ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>> InspectBeacon(
        ProjectionWorldView world, IProjectionWorldEffectsContext? context, ProjectionPosition position, CancellationToken token)
    {
        const string missing = "BeaconColumnOutsideKnownWorld";
        if (world.WorldBounds is { } limits && limits.Contains(position) && limits.MinY == position.Y)
            return ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>>.Known([]);
        var baseUnknown = false;
        for (var x = -1; x <= 1; x++)
        for (var z = -1; z <= 1; z++)
        {
            token.ThrowIfCancellationRequested();
            var block = Sample(world, position, x, -1, z);
            if (block.IsKnown && (block.State is null || !BeaconBaseBlocks.Contains(block.State.Name)))
                return ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>>.Known([]);
            baseUnknown |= !block.IsKnown;
        }
        if (world.WorldBounds is not { } bounds || !bounds.Contains(position))
            return ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>>.Unknown(missing);
        var height = (long)bounds.MaxY - position.Y;
        if (height >= BeamHeightBudget / 2)
            return ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>>.Invalid("BeaconColumnBudgetExceeded");

        var sections = new List<ProjectionBeaconSection> { new(1, BeaconDyes["white"]) };
        var columnUnknown = false;
        for (var offset = 1; offset <= height; offset++)
        {
            token.ThrowIfCancellationRequested();
            var blockPosition = new ProjectionPosition(position.X, position.Y + offset, position.Z);
            var block = world.GetBlock(blockPosition);
            uint? dye = null;
            if (!block.IsKnown) columnUnknown = true;
            else if (!block.IsAir && block.State is { } state)
            {
                dye = ColorFilter(state.Name);
                if (dye is null && state.Name != "minecraft:bedrock")
                {
                    var opacity = context?.GetBeaconLightDampening(blockPosition, state) ?? LightDampening(state.Name);
                    switch (opacity)
                    {
                        case null:
                            columnUnknown = true;
                            break;
                        case < 0 or > 15:
                            return ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>>.Invalid("InvalidBeaconLightDampening");
                        case 15:
                            return ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>>.Known([]);
                    }
                }
            }
            if (baseUnknown || columnUnknown) continue;
            var previous = sections[^1];
            if (dye is { } rgb && (sections.Count == 1 || previous.Rgb != rgb))
            {
                sections.Add(new(1, sections.Count == 1 ? rgb : AverageColor(previous.Rgb, rgb)));
                if (sections.Count > BeamSectionBudget)
                    return ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>>.Invalid("BeaconSectionBudgetExceeded");
            }
            else sections[^1] = previous with { Height = previous.Height + 1 };
        }
        return baseUnknown || columnUnknown
            ? ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>>.Unknown(baseUnknown ? "BeaconPyramidCellsUnknown" : "BeaconColumnOpacityOrCoverageUnknown")
            : new(ProjectionVisualDataStatus.Known, sections.AsReadOnly(), "BeaconSettledWorldColumn");
    }

    private static ProjectionVisualField<ProjectionGatewayBeamSample> InspectGatewayBeam(ProjectionDocument document,
        ProjectionRenderPlanInput input, IProjectionWorldEffectsContext? context, ProjectionPosition position)
    {
        var runtime = context?.GetGatewayRuntimeState(position);
        var age = runtime?.AgeTicks;
        if (age is null && input.DataIssue is null && document.BlockEntities.TryGet(input.Block, out var entity) &&
            entity.Payload.TryGetValue("Age", out var storedAge))
        {
            if (storedAge is not NbtLong value || value.Value < 0)
                return ProjectionVisualField<ProjectionGatewayBeamSample>.Invalid("InvalidGatewayNbtAge");
            age = value.Value;
        }
        if (age is null)
            return ProjectionVisualField<ProjectionGatewayBeamSample>.Unknown(input.DataIssue ?? "GatewayAgeUnavailable");
        return ProjectionVisualField<ProjectionGatewayBeamSample>.Known(new(age, runtime?.CooldownRemainingTicks,
            runtime?.SpawnHeight, runtime?.ReferenceTicks ?? 0));
    }

    private static ProjectionVisualField<ProjectionGatewayFaceSample> InspectGatewayFaces(ProjectionWorldView world,
        IProjectionWorldEffectsContext? context, ProjectionPosition position)
    {
        var faces = new HashSet<D>();
        var complete = true;
        foreach (var offset in NeighborOffsets)
        {
            if (TryOffset(position, offset.X, offset.Y, offset.Z, out var neighbor))
            {
                var block = world.GetBlock(neighbor);
                if (block.IsAir)
                {
                    faces.Add(offset.Face);
                    continue;
                }
                if (block is { IsKnown: true, State: { } state })
                {
                    var visible = context?.GetGatewayFaceVisibility(position, neighbor, state) ?? GatewayFaceVisible(state.Name);
                    if (visible is false) continue;
                    if (visible is true)
                    {
                        faces.Add(offset.Face);
                        continue;
                    }
                }
            }
            complete = false;
        }
        return ProjectionVisualField<ProjectionGatewayFaceSample>.Known(new(faces.ToFrozenSet(), complete));
    }

    private static ProjectionVisualField<ProjectionConduitSample> InspectConduit(ProjectionWorldView world,
        IProjectionWorldEffectsContext? context, ProjectionPosition position, CancellationToken token)
    {
        if (context?.GetConduitRuntimeState(position) is { } runtime)
            return ProjectionVisualField<ProjectionConduitSample>.Known(new(runtime.Active, runtime.Hunting,
                runtime.TickCount, runtime.ActiveRotationTicks, runtime.ReferenceTicks));

        var waterUnknown = false;
        for (var x = -1; x <= 1; x++)
        for (var y = -1; y <= 1; y++)
        for (var z = -1; z <= 1; z++)
        {
            token.ThrowIfCancellationRequested();
            var water = HasWater(Sample(world, position, x, y, z));
            if (water is false) return ProjectionVisualField<ProjectionConduitSample>.Known(new(false, false));
            waterUnknown |= water is null;
        }
        var frameCount = 0;
        var unknownFrames = 0;
        for (var x = -2; x <= 2; x++)
        for (var y = -2; y <= 2; y++)
        for (var z = -2; z <= 2; z++)
        {
            if (Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) != 2 || (x != 0 && y != 0 && z != 0)) continue;
            token.ThrowIfCancellationRequested();
            var block = Sample(world, position, x, y, z);
            if (!block.IsKnown) unknownFrames++;
            else if (block.State is { } state && ConduitFrameBlocks.Contains(state.Name)) frameCount++;
        }
        if (frameCount + unknownFrames < 16) return ProjectionVisualField<ProjectionConduitSample>.Known(new(false, false));
        if (waterUnknown || frameCount < 16)
            return ProjectionVisualField<ProjectionConduitSample>.Unknown(waterUnknown ? "ConduitWaterCellsUnknown" : "ConduitFrameActivationUnknown");
        bool? hunting = frameCount == 42 ? true : frameCount + unknownFrames < 42 ? false : null;
        return new(ProjectionVisualDataStatus.Known, new(true, hunting), "ConduitSettledWaterAndPrismarineFrame");
    }

    private static bool? HasWater(ProjectionWorldBlock block)
    {
        if (!block.IsKnown) return null;
        if (block.IsAir) return false;
        var state = block.State!;
        if (!state.Name.StartsWith("minecraft:", StringComparison.Ordinal)) return null;
        return state.Name switch
        {
            "minecraft:water" or "minecraft:seagrass" or "minecraft:tall_seagrass" or "minecraft:kelp" or
                "minecraft:kelp_plant" or "minecraft:bubble_column" => true,
            "minecraft:lava" => false,
            _ => state.Properties.GetValueOrDefault("waterlogged") switch
            {
                "true" => true,
                "false" => false,
                _ => LightDampening(state.Name) is not null ? false : null
            }
        };
    }

    private static int? LightDampening(string name) => name switch
    {
        "minecraft:glass" or "minecraft:glass_pane" => 0,
        "minecraft:stone" or "minecraft:cobblestone" or "minecraft:obsidian" or "minecraft:tinted_glass" => 15,
        _ => BeaconBaseBlocks.Contains(name) ? 15 : null
    };

    private static bool? GatewayFaceVisible(string name) => name switch
    {
        "minecraft:glass" or "minecraft:glass_pane" => true,
        "minecraft:stone" or "minecraft:cobblestone" or "minecraft:obsidian" or "minecraft:bedrock" => false,
        _ => BeaconBaseBlocks.Contains(name) ? false : null
    };

    private static uint? ColorFilter(string name)
    {
        if (!name.StartsWith("minecraft:", StringComparison.Ordinal)) return null;
        const string paneSuffix = "_stained_glass_pane";
        const string glassSuffix = "_stained_glass";
        var color = name.EndsWith(paneSuffix, StringComparison.Ordinal) ? name[10..^paneSuffix.Length] :
            name.EndsWith(glassSuffix, StringComparison.Ordinal) ? name[10..^glassSuffix.Length] : null;
        return color is not null && BeaconDyes.TryGetValue(color, out var rgb) ? rgb : null;
    }

    private static uint AverageColor(uint left, uint right) =>
        ((left & 0xfefefe) >> 1) + ((right & 0xfefefe) >> 1) + (left & right & 0x010101);

    private static ProjectionWorldBlock Sample(ProjectionWorldView world, ProjectionPosition origin, int x, int y, int z) =>
        TryOffset(origin, x, y, z, out var position) ? world.GetBlock(position) : ProjectionWorldBlock.Unknown;

    private static bool TryOffset(ProjectionPosition origin, int x, int y, int z, out ProjectionPosition position)
    {
        var absoluteX = (long)origin.X + x;
        var absoluteY = (long)origin.Y + y;
        var absoluteZ = (long)origin.Z + z;
        position = new((int)absoluteX, (int)absoluteY, (int)absoluteZ);
        return absoluteX == position.X && absoluteY == position.Y && absoluteZ == position.Z;
    }
}
