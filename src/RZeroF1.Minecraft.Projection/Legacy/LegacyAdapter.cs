using System.Globalization;
using System.Numerics;
using D = RZeroF1.Minecraft.Projection.ProjectionFaceDirection;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal readonly record struct LegacyBlockValue(int Id, int Metadata)
{
    private const string Prefix = "rzero_projection_legacy:block_";

    internal ProjectionState CreateState() => new(Prefix + Id.ToString(CultureInfo.InvariantCulture),
        new Dictionary<string, string> { ["metadata"] = Metadata.ToString(CultureInfo.InvariantCulture) });

    internal static bool TryRead(ProjectionState state, out LegacyBlockValue value)
    {
        value = default;
        if (!state.Name.StartsWith(Prefix, StringComparison.Ordinal) ||
            !int.TryParse(state.Name.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            id is < 1 or > 4095 || state.Properties.Count != 1 ||
            !int.TryParse(state.Properties.GetValueOrDefault("metadata"), NumberStyles.None, CultureInfo.InvariantCulture, out var metadata) ||
            metadata is < 0 or > 15)
            return false;
        value = new(id, metadata);
        return true;
    }
}

internal sealed record LegacyRecipe(int? RenderType, S Status, string Detail, bool Opaque,
    IReadOnlyList<ProjectionModelElement> Elements, IReadOnlyList<ProjectionSpecialPrimitive> Primitives,
    ProjectionContributionBounds LocalBounds)
{
    internal static LegacyRecipe Missing(S status, string detail, int? renderType = null) =>
        new(renderType, status, detail, false, [], [], new(Vector3.Zero, Vector3.Zero));
}

internal sealed class LegacyAdapter(ProjectionDocument document, LegacyProfile? profile, CancellationToken cancellationToken)
{
    private static readonly D[] Directions = Enum.GetValues<D>();
    private static readonly D[][] ShadeAxes = [[D.Up, D.Down], [D.North, D.South], [D.West, D.East]];
    private static readonly string[] Woods = ["oak", "spruce", "birch", "jungle", "acacia", "big_oak"];
    private static readonly string[] Colors =
    [
        "white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray",
        "silver", "cyan", "purple", "blue", "brown", "green", "red", "black"
    ];

    private readonly ProjectionRegionInfo? _region = document.Regions.Count == 1 ? document.Regions[0] : null;
    private readonly Dictionary<ProjectionPosition, ProjectionBlock> _blocks =
        profile?.Era is LegacyEra.AlphaInitial or LegacyEra.Jungle ? IndexSource(document, cancellationToken) : [];
    private readonly Dictionary<LegacyBlockValue, LegacyRecipe> _templates = [];

    internal LegacyProfile? Profile { get; } = profile;

    internal static bool IsLegacy(ProjectionDocument document) =>
        document.Format is ProjectionFormat.LegacySchematic or ProjectionFormat.LegacyAlphaChunk;

    internal static bool TryMaterialMode(string textureId, out int mode)
    {
        var known = LegacyTextureKey.TryParse(textureId, out var texture);
        mode = texture.Mode;
        return known;
    }

    internal LegacyRecipe Describe(ProjectionState state, ProjectionPosition position, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Profile is null)
            return LegacyRecipe.Missing(S.Unsupported, "LegacyClientIdentityNotAudited");
        if (!LegacyBlockValue.TryRead(state, out var value))
            return LegacyRecipe.Missing(S.InvalidData, "InvalidLegacyBlockValue");
        if (value.Id == 2 && Profile.Era == LegacyEra.AlphaInitial)
            return AlphaGrass(value, position);
        if (value.Id == 85 && Profile.Era is LegacyEra.AlphaInitial or LegacyEra.Jungle)
            return Fence(value, position);
        if (_templates.TryGetValue(value, out var recipe))
            return recipe;
        recipe = Describe(value);
        if (_templates.Count < 2048)
            _templates.Add(value, recipe);
        return recipe;
    }

    private static Dictionary<ProjectionPosition, ProjectionBlock> IndexSource(ProjectionDocument document, CancellationToken token)
    {
        var blocks = new Dictionary<ProjectionPosition, ProjectionBlock>(document.Blocks.Count);
        foreach (var block in document.Blocks)
        {
            token.ThrowIfCancellationRequested();
            blocks.Add(block.Position, block);
        }
        return blocks;
    }

    private int? NeighborId(ProjectionPosition position)
    {
        if (_blocks.TryGetValue(position, out var block))
            return LegacyBlockValue.TryRead(document.Palette[block.StateIndex], out var value) ? value.Id : null;
        if (_region is not { } region || position.X < region.Position.X || position.Y < region.Position.Y ||
            position.Z < region.Position.Z || (long)position.X >= (long)region.Position.X + region.Size.X ||
            (long)position.Y >= (long)region.Position.Y + region.Size.Y ||
            (long)position.Z >= (long)region.Position.Z + region.Size.Z)
            return null;
        return 0;
    }

    private LegacyRecipe Describe(LegacyBlockValue value)
    {
        var meta = value.Metadata;
        var era = Profile!.Era;
        if (value.Id == 5)
            return meta < WoodCount(era) ? Cube(Planks(meta)) : UnmappedMetadata(0);
        if (value.Id is 17 or 162)
            return Log(value, era);
        if (value.Id == 35)
        {
            if (era <= LegacyEra.AlphaBiomes)
                return meta == 0 ? Cube(new(64, "wool_colored_white", "cloth_0")) : UnmappedMetadata(0);
            var inverse = 15 - meta;
            var tile = meta == 0 ? 64 : 113 + (inverse >> 3) + (inverse & 7) * 16;
            return Cube(new(tile, "wool_colored_" + Colors[meta], "cloth_" + meta.ToString(CultureInfo.InvariantCulture)));
        }
        if (value.Id == 95 && era == LegacyEra.SecondLog)
            return Cube(new(-1, "glass_" + Colors[meta]), mode: 2);
        if (value.Id is 43 or 44)
            return Slab(value, era);
        if (value.Id == 6)
        {
            var species = meta & 7;
            var maximum = era switch { <= LegacyEra.AlphaBiomes => 1, <= LegacyEra.Release => 3, < LegacyEra.SecondLog => 4, _ => 6 };
            if (species >= maximum)
                return UnmappedMetadata(1);
            var tile = species switch { 0 => 15, 1 => 63, 2 => 79, 3 => 30, _ => -1 };
            var name = species == 5 ? "roofed_oak" : Woods[species];
            return Crossed(1, new(tile, "sapling_" + name, species == 0 ? "sapling" : "sapling_" + name));
        }
        if (value.Id == 50)
            return meta is >= 1 and <= 5 ? Torch(meta, new(80, "torch_on", "torch")) : InvalidMetadata(2);
        if (value.Id is 53 or 67 && era == LegacyEra.AlphaInitial)
            return meta <= 3 ? AlphaStair(value) : InvalidMetadata(10);
        if (value.Id is 53 or 67 && era == LegacyEra.Jungle)
            return meta <= 7 ? ReleaseStair(value) : UnmappedMetadata(10);
        if (value.Id == 59)
            return meta <= 7 ? Crossed(6, new(88 + meta, $"wheat_stage_{meta}", $"crops_{meta}")) : InvalidMetadata(6);
        if (value.Id == 60)
        {
            if (meta > 7) return InvalidMetadata(0);
            var top = meta == 0 ? new LegacySprite(87, "farmland_dry", "farmland_dry") : new(86, "farmland_wet", "farmland_wet");
            return Body(0, Box(Vector3.Zero, new(16, 15, 16), direction => direction == D.Up ? top : new(2, "dirt")));
        }
        if (value.Id is 61 or 62)
            return meta is >= 2 and <= 5 ? Furnace(meta, value.Id == 62, era) : InvalidMetadata(0);
        if (value.Id == 65)
            return meta is >= 2 and <= 5 ? Ladder(meta) : InvalidMetadata(8);
        if (value.Id == 78 && era == LegacyEra.AlphaInitial)
            return meta == 0 ? Body(0, Box(Vector3.Zero, new(16, 2, 16), _ => new(66, "snow"))) : UnmappedMetadata(0);
        if (value.Id == 81)
            return Cactus();
        if (value.Id == 2 || value.Id == 18)
            return LegacyRecipe.Missing(S.UnknownData, "LegacyBiomeOrRenderOptionsUnavailable", 0);
        if (value.Id == 85)
            return LegacyRecipe.Missing(S.Unsupported, "LegacyFenceConnectionRuleNotAudited", 11);
        if (era == LegacyEra.AlphaInitial && UnsupportedAlphaRenderType(value.Id) is int unsupported)
            return LegacyRecipe.Missing(S.Unsupported, "LegacyRenderTypeNotImplemented", unsupported);
        if (meta != 0)
            return UnmappedMetadata(null);

        return value.Id switch
        {
            1 => Cube(new(1, "stone")),
            3 => Cube(new(2, "dirt")),
            4 => Cube(new(16, "cobblestone", "stonebrick")),
            7 => Cube(new(17, "bedrock")),
            12 => Cube(new(18, "sand")),
            13 => Cube(new(19, "gravel")),
            14 => Cube(new(32, "gold_ore", "oreGold")),
            15 => Cube(new(33, "iron_ore", "oreIron")),
            16 => Cube(new(34, "coal_ore", "oreCoal")),
            19 => Cube(new(48, "sponge")),
            20 => Cube(new(49, "glass"), mode: 1),
            21 when era >= LegacyEra.Beta => Cube(new(160, "lapis_ore", "oreLapis")),
            22 when era >= LegacyEra.Beta => Cube(new(144, "lapis_block", "blockLapis")),
            37 => Crossed(1, new(13, "flower_dandelion", "flower")),
            38 => Crossed(1, new(12, "flower_rose", "rose")),
            39 => Crossed(1, new(29, "mushroom_brown")),
            40 => Crossed(1, new(28, "mushroom_red")),
            41 => Mineral(39, "gold", era),
            42 => Mineral(38, "iron", era),
            45 => Cube(new(7, "brick")),
            47 => CubeFaces(direction => direction is D.Up or D.Down ? Planks(0) : new(35, "bookshelf")),
            48 => Cube(new(36, "cobblestone_mossy", "stoneMoss")),
            49 => Cube(new(37, "obsidian")),
            56 => Cube(new(50, "diamond_ore", "oreDiamond")),
            57 => Mineral(40, "diamond", era),
            58 => Workbench(),
            73 or 74 => Cube(new(51, "redstone_ore", "oreRedstone")),
            80 => Cube(new(66, "snow")),
            82 => Cube(new(72, "clay")),
            87 when era >= LegacyEra.AlphaBiomes => Cube(new(103, "netherrack", "hellrock")),
            89 when era >= LegacyEra.AlphaBiomes => Cube(new(105, "glowstone", "lightgem")),
            _ => LegacyRecipe.Missing(S.Unsupported, "UnmappedLegacyBlockIdOrRenderType")
        };
    }

    private static int? UnsupportedAlphaRenderType(int id) => id switch
    {
        8 or 9 or 10 or 11 => 4,
        51 => 3,
        55 => 5,
        64 or 71 => 7,
        66 => 9,
        69 => 12,
        _ => null
    };

    private LegacyRecipe AlphaGrass(LegacyBlockValue value, ProjectionPosition position)
    {
        if (value.Metadata != 0) return UnmappedMetadata(0);
        if (position.Y == int.MaxValue || NeighborId(position with { Y = position.Y + 1 }) is not int above)
            return LegacyRecipe.Missing(S.UnknownData, "LegacyGrassCoverOutsideSource", 0);
        return CubeFaces(direction => direction switch
        {
            D.Up => new(0, "grass_top"),
            D.Down => new(2, "dirt"),
            _ => above is 78 or 80 ? new(68, "grass_side_snowed") : new(3, "grass_side")
        });
    }

    private LegacyRecipe Fence(LegacyBlockValue value, ProjectionPosition position)
    {
        if (value.Metadata != 0) return UnmappedMetadata(11);
        bool? west = position.X == int.MinValue ? null : FenceConnects(NeighborId(position with { X = position.X - 1 }));
        bool? east = position.X == int.MaxValue ? null : FenceConnects(NeighborId(position with { X = position.X + 1 }));
        bool? north = position.Z == int.MinValue ? null : FenceConnects(NeighborId(position with { Z = position.Z - 1 }));
        bool? south = position.Z == int.MaxValue ? null : FenceConnects(NeighborId(position with { Z = position.Z + 1 }));
        if (west is not bool hasWest || east is not bool hasEast || north is not bool hasNorth || south is not bool hasSouth)
            return LegacyRecipe.Missing(S.UnknownData, "LegacyFenceNeighborOutsideSource", 11);
        var acrossZ = hasNorth || hasSouth;
        var acrossX = hasWest || hasEast || !acrossZ;
        var elements = new List<ProjectionModelElement>(Box(new(6, 0, 6), new(10, 16, 10), _ => Planks(0)));
        foreach (var lower in new[] { 6, 12 })
        {
            if (acrossX)
                elements.AddRange(Box(new(hasWest ? 0 : 7, lower, 7), new(hasEast ? 16 : 9, lower + 3, 9), _ => Planks(0)));
            if (acrossZ)
                elements.AddRange(Box(new(7, lower, hasNorth ? 0 : 7), new(9, lower + 3, hasSouth ? 16 : 9), _ => Planks(0)));
        }
        return Body(11, elements);
    }

    private bool? FenceConnects(int? id)
    {
        if (id is null || Profile!.Era == LegacyEra.AlphaInitial)
            return id is null ? null : id == 85;
        return id switch
        {
            1 or 2 or 3 or 4 or 5 or 7 or 12 or 13 or 14 or 15 or 16 or 17 or 19 or 21 or 22 or 23 or 24 or 25 or
                35 or 41 or 42 or 43 or 45 or 47 or 48 or 49 or 52 or 56 or 57 or 58 or 61 or 62 or 73 or 74 or 80 or
                82 or 84 or 85 or 87 or 88 or 95 or 97 or 98 or 99 or 100 or 107 or 110 or 112 or 121 or 123 or 124 => true,
            >= 0 and <= 124 => false,
            _ => null
        };
    }

    private LegacyRecipe Log(LegacyBlockValue value, LegacyEra era)
    {
        var axis = value.Metadata & 12;
        var species = value.Metadata & 3;
        var maximum = era switch { <= LegacyEra.AlphaBiomes => 1, <= LegacyEra.Release => 3, _ => 4 };
        if (value.Id == 162)
        {
            if (era != LegacyEra.SecondLog || species > 1) return UnmappedMetadata(0);
            species += 4;
        }
        else if (species >= maximum)
            return UnmappedMetadata(0);
        if (axis is 4 or 8 || axis != 0 && era < LegacyEra.SlabTop)
            return LegacyRecipe.Missing(S.Unsupported, "LegacyLogAxisUvNotAudited", 0);
        var barkTile = species switch { 0 => 20, 1 => 116, 2 => 117, 3 => 153, _ => -1 };
        var bark = new LegacySprite(barkTile, "log_" + Woods[species], species == 0 ? "tree_side" : "tree_" + Woods[species]);
        var end = new LegacySprite(21, "log_" + Woods[species] + "_top", "tree_top");
        return CubeFaces(direction => axis != 12 && direction is D.Up or D.Down ? end : bark);
    }

    private LegacyRecipe Slab(LegacyBlockValue value, LegacyEra era)
    {
        var variant = value.Metadata & 7;
        var upperFlag = (value.Metadata & 8) != 0;
        if (upperFlag && (era < LegacyEra.SlabTop || value.Id == 43) ||
            variant >= (era <= LegacyEra.AlphaBiomes ? 1 : 4))
            return UnmappedMetadata(0);
        LegacySprite Surface(D direction) => variant switch
        {
            0 => direction is D.Up or D.Down ? new(6, "stone_slab_top", "stoneslab_top") : new(5, "stone_slab_side", "stoneslab_side"),
            1 => direction == D.Up ? new(176, "sandstone_top") : direction == D.Down ? new(208, "sandstone_bottom") : new(192, "sandstone_normal", "sandstone_side"),
            2 => Planks(0),
            _ => new(16, "cobblestone", "stonebrick")
        };
        return value.Id == 43 ? CubeFaces(Surface) : Body(0, Box(new(0, upperFlag ? 8 : 0, 0), new(16, upperFlag ? 16 : 8, 16),
            Surface, keepBottom: era == LegacyEra.Jungle));
    }

    private LegacyRecipe ReleaseStair(LegacyBlockValue value)
    {
        var sprite = value.Id == 53 ? Planks(0) : new LegacySprite(16, "cobblestone", "stonebrick");
        var upsideDown = (value.Metadata & 4) != 0;
        var stepFromY = upsideDown ? 0 : 8;
        var stepToY = stepFromY + 8;
        var (from, to) = (value.Metadata & 3) switch
        {
            0 => (new Vector3(8, stepFromY, 0), new Vector3(16, stepToY, 16)),
            1 => (new Vector3(0, stepFromY, 0), new Vector3(8, stepToY, 16)),
            2 => (new Vector3(0, stepFromY, 8), new Vector3(16, stepToY, 16)),
            _ => (new Vector3(0, stepFromY, 0), new Vector3(16, stepToY, 8))
        };
        var baseFromY = upsideDown ? 8 : 0;
        return Body(10, [.. Box(new(0, baseFromY, 0), new(16, baseFromY + 8, 16), _ => sprite),
            .. Box(from, to, _ => sprite)]);
    }

    private LegacyRecipe AlphaStair(LegacyBlockValue value)
    {
        var sprite = value.Id == 53 ? Planks(0) : new LegacySprite(16, "cobblestone", "stonebrick");
        var rising = value.Metadata switch
        {
            0 => (new Vector3(8, 0, 0), new Vector3(16, 16, 16)),
            1 => (new Vector3(0, 0, 0), new Vector3(8, 16, 16)),
            2 => (new Vector3(0, 0, 8), new Vector3(16, 16, 16)),
            _ => (new Vector3(0, 0, 0), new Vector3(16, 16, 8))
        };
        var (from, to) = rising;
        var lowerFrom = new Vector3(to.X == 8 ? 8 : 0, 0, to.Z == 8 ? 8 : 0);
        var lowerTo = new Vector3(from.X == 8 ? 8 : 16, 8, from.Z == 8 ? 8 : 16);
        return Body(10, [.. Box(lowerFrom, lowerTo, _ => sprite), .. Box(from, to, _ => sprite)]);
    }

    private LegacyRecipe Cactus()
    {
        var elements = new List<ProjectionModelElement>(6);
        foreach (var direction in Directions)
        {
            var (from, to, sprite) = direction switch
            {
                D.Up => (new Vector3(0, 16, 0), new Vector3(16), new LegacySprite(69, "cactus_top")),
                D.Down => (Vector3.Zero, new Vector3(16, 0, 16), new LegacySprite(71, "cactus_bottom")),
                D.North => (new Vector3(0, 0, 1), new Vector3(16, 16, 1), new LegacySprite(70, "cactus_side")),
                D.South => (new Vector3(0, 0, 15), new Vector3(16, 16, 15), new LegacySprite(70, "cactus_side")),
                D.West => (new Vector3(1, 0, 0), new Vector3(1, 16, 16), new LegacySprite(70, "cactus_side")),
                _ => (new Vector3(15, 0, 0), new Vector3(15, 16, 16), new LegacySprite(70, "cactus_side"))
            };
            var face = new ProjectionModelFace(LegacyTextureKey.Create(Profile!, sprite, 0),
                FaceUv(Vector3.Zero, new(16), direction), 0, null, direction.ToString());
            elements.Add(new() { From = from, To = to, ShadeDirectionOverride = ShadeAxis(direction),
                Faces = new Dictionary<D, ProjectionModelFace> { [direction] = face } });
        }
        return Body(13, elements);
    }

    private LegacyRecipe Mineral(int tile, string name, LegacyEra era) => CubeFaces(direction =>
        new(era <= LegacyEra.AlphaBiomes ? direction == D.Up ? tile - 16 : direction == D.Down ? tile + 16 : tile : tile - 16,
            name + "_block", "block" + name));

    private LegacyRecipe Workbench() => CubeFaces(direction => direction switch
    {
        D.Up => new(43, "crafting_table_top", "workbench_top"),
        D.Down => Planks(0),
        D.North or D.West => new(60, "crafting_table_front", "workbench_front"),
        _ => new(59, "crafting_table_side", "workbench_side")
    });

    private LegacyRecipe Furnace(int facing, bool lit, LegacyEra era) => CubeFaces(direction =>
    {
        if (direction is D.Up or D.Down)
            return era <= LegacyEra.AlphaBiomes ? new(1, "stone") : new(62, "furnace_top");
        if (direction != Side(facing))
            return new(45, "furnace_side");
        return lit ? new(61, "furnace_front_on", "furnace_front_lit") : new(44, "furnace_front_off", "furnace_front");
    });

    private static D Side(int facing) => facing switch { 2 => D.North, 3 => D.South, 4 => D.West, _ => D.East };

    private static int WoodCount(LegacyEra era) => era switch { <= LegacyEra.Release => 1, LegacyEra.SecondLog => 6, _ => 4 };

    private static LegacySprite Planks(int species) => new(species switch { 0 => 4, 1 => 198, 2 => 214, 3 => 199, _ => -1 },
        "planks_" + Woods[species], species == 0 ? "wood" : "wood_" + Woods[species]);

    private LegacyRecipe Cube(LegacySprite sprite, int mode = 0) => CubeFaces(_ => sprite, mode);

    private LegacyRecipe CubeFaces(Func<D, LegacySprite> sprite, int mode = 0) =>
        Body(0, Box(Vector3.Zero, new(16), sprite, mode), mode == 0);

    private ProjectionModelElement[] Box(Vector3 from, Vector3 to, Func<D, LegacySprite> sprite, int mode = 0, bool keepBottom = false) =>
        ShadeAxes.Select(axis => new ProjectionModelElement
        {
            From = from, To = to, ShadeDirectionOverride = ShadeAxis(axis[0]),
            Faces = axis.ToDictionary(direction => direction, direction =>
                new ProjectionModelFace(LegacyTextureKey.Create(Profile!, sprite(direction), mode),
                    FaceUv(from, to, direction), 0, null,
                    AtBoundary(from, to, direction) && (!keepBottom || direction != D.Down) ? direction.ToString() : null))
        }).ToArray();

    private static string? ShadeAxis(D direction) => direction switch
    {
        D.North or D.South => "east",
        D.West or D.East => "north",
        _ => null
    };

    private Vector4 FaceUv(Vector3 from, Vector3 to, D direction)
    {
        var sideFrom = Profile!.Era == LegacyEra.Jungle ? 16 - to.Y : from.Y;
        var sideTo = Profile.Era == LegacyEra.Jungle ? 16 - from.Y : to.Y;
        return direction switch
        {
            D.Down => new(from.X, to.Z - .01f, to.X - .01f, from.Z),
            D.Up => new(from.X, from.Z, to.X - .01f, to.Z - .01f),
            D.North or D.South => new(from.X, sideFrom, to.X - .01f, sideTo - .01f),
            _ => new(from.Z, sideFrom, to.Z - .01f, sideTo - .01f)
        };
    }

    private static bool AtBoundary(Vector3 from, Vector3 to, D direction) => direction switch
    {
        D.Down => from.Y == 0, D.Up => to.Y == 16, D.North => from.Z == 0, D.South => to.Z == 16,
        D.West => from.X == 0, _ => to.X == 16
    };

    private static LegacyRecipe Body(int renderType, IReadOnlyList<ProjectionModelElement> elements, bool opaque = false) =>
        new(renderType, S.StaticLimited, "HistoricalGeometryAndTextures", opaque, elements, [], new(
            elements.Select(element => element.From).Aggregate(Vector3.Min) / 16,
            elements.Select(element => element.To).Aggregate(Vector3.Max) / 16));

    private static LegacyRecipe UnmappedMetadata(int? renderType) =>
        LegacyRecipe.Missing(S.Unsupported, "UnmappedLegacyMetadata", renderType);

    private static LegacyRecipe InvalidMetadata(int renderType) =>
        LegacyRecipe.Missing(S.InvalidData, "InvalidLegacyMetadata", renderType);

    private ProjectionMaterialRequest Cutout(LegacySprite sprite) =>
        new(LegacyTextureKey.Create(Profile!, sprite, 1), ProjectionMaterialRole.Cutout, 16, 16, "LegacyNumeric");

    private static LegacyRecipe Mesh(int renderType, ProjectionSpecialMeshBuilder builder)
    {
        var primitives = builder.Build();
        return new(renderType, S.StaticLimited, "HistoricalGeometryAndTextures", false, [], primitives,
            new(primitives.Select(part => part.Bounds.Minimum).Aggregate(Vector3.Min),
                primitives.Select(part => part.Bounds.Maximum).Aggregate(Vector3.Max)));
    }

    private static readonly Vector2[] TileUv = [new(0, 0), new(0, 15.99f), new(15.99f, 15.99f), new(15.99f, 0)];

    private LegacyRecipe Crossed(int renderType, LegacySprite sprite)
    {
        var builder = new ProjectionSpecialMeshBuilder(Matrix4x4.Identity);
        var material = Cutout(sprite);
        void Plane(float xFrom, float zFrom, float xTo, float zTo, float y)
        {
            builder.AddQuadLogical([new(xFrom, y + 1, zFrom), new(xFrom, y, zFrom), new(xTo, y, zTo), new(xTo, y + 1, zTo)], material, TileUv);
            builder.AddQuadLogical([new(xTo, y + 1, zTo), new(xTo, y, zTo), new(xFrom, y, zFrom), new(xFrom, y + 1, zFrom)], material, TileUv);
        }
        if (renderType == 1)
        {
            Plane(.05f, .05f, .95f, .95f, 0);
            Plane(.05f, .95f, .95f, .05f, 0);
        }
        else
        {
            Plane(.25f, 0, .25f, 1, -.0625f);
            Plane(.75f, 1, .75f, 0, -.0625f);
            Plane(1, .25f, 0, .25f, -.0625f);
            Plane(0, .75f, 1, .75f, -.0625f);
        }
        return Mesh(renderType, builder);
    }

    private LegacyRecipe Ladder(int facing)
    {
        var builder = new ProjectionSpecialMeshBuilder(Matrix4x4.Identity);
        Vector3[] points = facing switch
        {
            2 => [new(1, 1, .95f), new(1, 0, .95f), new(0, 0, .95f), new(0, 1, .95f)],
            3 => [new(0, 1, .05f), new(0, 0, .05f), new(1, 0, .05f), new(1, 1, .05f)],
            4 => [new(.95f, 1, 0), new(.95f, 0, 0), new(.95f, 0, 1), new(.95f, 1, 1)],
            _ => [new(.05f, 1, 1), new(.05f, 0, 1), new(.05f, 0, 0), new(.05f, 1, 0)]
        };
        builder.AddQuadLogical(points, Cutout(new(83, "ladder")), TileUv);
        return Mesh(8, builder);
    }

    private LegacyRecipe Torch(int facing, LegacySprite sprite)
    {
        var builder = new ProjectionSpecialMeshBuilder(Matrix4x4.Identity);
        var material = Cutout(sprite);
        var direction = facing switch
        {
            1 => -Vector3.UnitX, 2 => Vector3.UnitX, 3 => -Vector3.UnitZ, 4 => Vector3.UnitZ, _ => Vector3.Zero
        };
        var center = new Vector3(.5f, 0, .5f) + direction * .1f;
        if (facing != 5) center.Y = .2f;
        var shear = direction * .4f;
        const float radius = .0625f;
        const float topHeight = .625f;
        Vector3 Top(float x, float z) => center + new Vector3(x, topHeight, z) + shear * (1f - topHeight);
        Vector3 Upper(float x, float z) => center + new Vector3(x, 1, z);
        Vector3 Lower(float x, float z) => center + new Vector3(x, 0, z) + shear;
        builder.AddQuadLogical([Top(-radius, -radius), Top(-radius, radius), Top(radius, radius), Top(radius, -radius)], material,
            [new(7, 6), new(7, 8), new(9, 8), new(9, 6)]);
        builder.AddQuadLogical([Upper(-radius, -.5f), Lower(-radius, -.5f), Lower(-radius, .5f), Upper(-radius, .5f)], material, TileUv);
        builder.AddQuadLogical([Upper(radius, .5f), Lower(radius, .5f), Lower(radius, -.5f), Upper(radius, -.5f)], material, TileUv);
        builder.AddQuadLogical([Upper(-.5f, radius), Lower(-.5f, radius), Lower(.5f, radius), Upper(.5f, radius)], material, TileUv);
        builder.AddQuadLogical([Upper(.5f, -radius), Lower(.5f, -radius), Lower(-.5f, -radius), Upper(-.5f, -radius)], material, TileUv);
        return Mesh(2, builder);
    }
}
