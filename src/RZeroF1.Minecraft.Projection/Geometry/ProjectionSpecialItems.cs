using System.Numerics;
using System.Text.Json;
using static RZeroF1.Minecraft.Projection.ProjectionPartRecipes;
using static RZeroF1.Minecraft.Projection.ProjectionItemTransforms;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal sealed partial class ProjectionItemStackView
{
    private static readonly ProjectionPartGraph Shield = ProjectionGeometryBuilder.Graph("Shield",
        P("plate", default, default, [C(new(-6, -11, -2), new(12, 22, 1), default, "base", 64, 64)], []),
        P("handle", default, default, [C(new(-1, -3, -1), new(2, 6, 6), new(26, 0), "base", 64, 64)], []));
    private static readonly ProjectionPartGraph Trident = ProjectionGeometryBuilder.Graph("Trident",
        P("pole", default, default, [C(new(-.5f, 2, -.5f), new(1, 25, 1), new(0, 6), "base", 32, 32),
            C(new(-1.5f, 0, -.5f), new(3, 2, 1), new(4, 0), "base", 32, 32),
            C(new(-2.5f, -3, -.5f), new(1, 4, 1), new(4, 3), "base", 32, 32),
            C(new(-.5f, -4, -.5f), new(1, 4, 1), default, "base", 32, 32),
            C(new(1.5f, -3, -.5f), new(1, 4, 1), new(4, 3), "base", 32, 32, mirror: true)], []));
    private static string LegacySpecial(string id) => id switch
    {
        "minecraft:shield" => "shield", "minecraft:trident" => "trident",
        "minecraft:chest" or "minecraft:ender_chest" or "minecraft:trapped_chest" => "chest",
        "minecraft:decorated_pot" => "decorated_pot",
        "minecraft:conduit" => "conduit",
        _ when id.StartsWith("minecraft:", StringComparison.Ordinal) && id.EndsWith("_bed", StringComparison.Ordinal) => "bed",
        _ when id.StartsWith("minecraft:", StringComparison.Ordinal) && id.EndsWith("_banner", StringComparison.Ordinal) => "banner",
        _ when id.StartsWith("minecraft:", StringComparison.Ordinal) && id.EndsWith("shulker_box", StringComparison.Ordinal) => "shulker_box",
        _ => throw ProjectionViewException.Unsupported("LegacySpecialItem(" + id + ")")
    };

    private static string? VanillaPrefix(string id, string suffix) =>
        id.StartsWith("minecraft:", StringComparison.Ordinal) && id.EndsWith(suffix, StringComparison.Ordinal) &&
        id.Length > 10 + suffix.Length ? id[10..^suffix.Length] : null;

    private void Special(string kind, JsonElement parameters, ProjectionItemVisual item, Matrix4x4 matrix)
    {
        void Bake(ProjectionPartGraph graph, string texture, int width, int height, Matrix4x4 local,
            IReadOnlyDictionary<string, ProjectionPose>? poses = null)
        {
            var material = view.Texture(texture, width, height, ProjectionMaterialRole.Cutout);
            view.Add("special/" + kind, ProjectionSpecialMeshBuilder.Bake(graph, ProjectionPose.Identity, view.Token,
                new Dictionary<string, ProjectionMaterialRequest> { ["base"] = material }, poses, local * matrix));
        }
        string Asset(string folder, string? defaultId = null)
        {
            var split = Id(parameters.Field("texture").Text() ?? defaultId).Split(':');
            return $"{split[0]}:entity/{folder}/{split[1]}";
        }
        var flip = Matrix4x4.CreateScale(1, -1, -1);
        var orientation = profile.SpecialTransformsInJson ? Matrix4x4.Identity : flip;
        var openness = parameters.Field("openness").ValueKind == JsonValueKind.Undefined ? 0 : Number(parameters.Field("openness"));
        switch (kind)
        {
            case "shield":
                var decorated = item.Component("base_color") is not null || item.Component("banner_patterns")?.Elements is { Count: > 0 } ||
                    item.Components?.Fields?.ContainsKey("BlockEntityTag") == true;
                Bake(Shield, "minecraft:entity/" + (profile.ShieldFolder ? "shield/" : "") +
                    (decorated ? "shield_base" : "shield_base_nopattern"), 64, 64, orientation);
                if (decorated) ShieldPatterns(item, orientation * matrix);
                return;
            case "trident":
                Bake(Trident, profile.ShieldFolder ? "minecraft:entity/trident/trident" : "minecraft:entity/trident", 32, 32, orientation);
                return;
            case "chest":
                var texture = Asset("chest", item.Id switch { "minecraft:trapped_chest" => "trapped", "minecraft:ender_chest" => "ender", _ => "normal" });
                if (profile.LegacyChest)
                {
                    Bake(ProjectionSpecialModelProducer.LegacyChest(false), texture, 64, 64, flip * Matrix4x4.CreateTranslation(0, 1, 1));
                    return;
                }
                var pose = new Dictionary<string, ProjectionPose>
                {
                    ["lid"] = ProjectionSpecialModelProducer.Pose(new(0, 9, 1), new(-openness * MathF.PI / 2, 0, 0)),
                    ["lock"] = ProjectionSpecialModelProducer.Pose(new(0, 8, 0), new(-openness * MathF.PI / 2, 0, 0))
                };
                var chestType = parameters.Field("chest_type").Text() ?? "single";
                var modernChest = profile.Specials.Contains("copper_golem_statue");
                var chest = (chestType, modernChest) switch
                {
                    ("single", true) => ChestSingleModern, ("single", false) => ChestSingle,
                    ("left", true) => ChestLeftModern, ("right", true) => ChestRightModern,
                    _ => throw ProjectionViewException.Unsupported("ChestItemType(" + chestType + ")")
                };
                if (modernChest) pose["lock"] = pose["lid"];
                Bake(chest, chestType == "single" ? texture : texture + "_" + chestType, 64, 64, Matrix4x4.Identity, pose);
                return;
            case "shulker_box":
                var facing = parameters.Field("orientation").Text() ?? "up";
                if (facing is not ("up" or "down" or "east" or "west" or "north" or "south")) throw ProjectionViewException.Resource("InvalidShulkerOrientation");
                var shulkerRoot = profile.SpecialTransformsInJson ? Matrix4x4.Identity :
                    Matrix4x4.CreateTranslation(0, -1, 0) * flip * ProjectionSpecialModelProducer.SurfaceFacing(facing) *
                    Matrix4x4.CreateScale(.9995f) * Matrix4x4.CreateTranslation(.5f, .5f, .5f);
                var color = VanillaPrefix(item.Id, "_shulker_box");
                Bake(Shulker, Asset("shulker", color is null ? "shulker" : "shulker_" + color),
                    64, 64, shulkerRoot, new Dictionary<string, ProjectionPose>
                    { ["lid"] = ProjectionSpecialModelProducer.Pose(new(0, 24 - 8 * openness, 0), new(0, openness * 1.5f * MathF.PI, 0)) });
                return;
            case "bell":
                Bake(Bell, "minecraft:entity/bell/bell_body", 32, 32, Matrix4x4.Identity);
                return;
            case "head":
            case "player_head":
                var head = kind == "player_head" ? "player" : parameters.Field("kind").Text();
                var (graph, skin, width, height) = head switch
                {
                    "skeleton" or "wither_skeleton" => (MobSkull, "entity/skeleton/" + head, 64, 32),
                    "creeper" => (MobSkull, "entity/creeper/creeper", 64, 32),
                    "zombie" => (HumanoidSkull, "entity/zombie/zombie", 64, 64),
                    "piglin" => (PiglinSkull, "entity/piglin/piglin", 64, 64),
                    "dragon" => (DragonSkull, "entity/enderdragon/dragon", 256, 256),
                    "player" when item.Component("profile")?.Fields?.GetValueOrDefault("texture")?.Scalar is { } local => (HumanoidSkull, Id(local), 64, 64),
                    _ => throw ProjectionViewException.Unsupported("HeadAppearance(" + head + ")")
                };
                var overrideTexture = parameters.Field("texture").Text();
                if (overrideTexture is not null)
                {
                    var split = Id(overrideTexture).Split(':');
                    skin = split[0] + ":entity/" + split[1];
                }
                if (parameters.Field("animation").ValueKind != JsonValueKind.Undefined && Number(parameters.Field("animation")) != 0)
                    view.Issue(S.Unsupported, "HeadAnimation");
                Bake(graph, Id(skin), width, height, profile.SpecialTransformsInJson ? Matrix4x4.Identity :
                    Matrix4x4.CreateScale(-1, -1, 1) * Matrix4x4.CreateRotationY(MathF.PI) * Matrix4x4.CreateTranslation(.5f, 0, .5f));
                return;
            case "decorated_pot":
                Bake(PotBase, "minecraft:entity/decorated_pot/decorated_pot_base", 32, 32, Matrix4x4.Identity);
                var potSides = new Dictionary<string, ProjectionMaterialRequest>();
                var decorations = item.Component("pot_decorations");
                var sideIndex = 0;
                foreach (var side in new[] { "back", "left", "right", "front" })
                {
                    var decoration = decorations?.Fields?.GetValueOrDefault(side) ?? decorations?.Elements?.ElementAtOrDefault(sideIndex++);
                    var pottery = decoration?.Scalar ?? decoration?.Fields?.GetValueOrDefault("id")?.Scalar;
                    var sideTexture = "minecraft:entity/decorated_pot/decorated_pot_side";
                    if (pottery is not null && pottery != "minecraft:brick")
                    {
                        const string suffix = "_pottery_sherd";
                        var pattern = pottery.EndsWith(suffix, StringComparison.Ordinal) ? pottery[..^suffix.Length] : null;
                        if (pattern is not null && view.Resources.ResolvePotPatternTexture(pattern) is { } resolved) sideTexture = resolved;
                        else view.Issue(S.Unsupported, "PotItemDecoration(" + pottery + ")");
                    }
                    potSides[side] = view.Texture(sideTexture, 16, 16, ProjectionMaterialRole.Cutout);
                }
                view.Add("special/pot_sides", ProjectionSpecialMeshBuilder.Bake(PotSides, ProjectionPose.Identity, view.Token, potSides, instanceMatrix: matrix));
                return;
            default: AdditionalSpecial(kind, parameters, item, matrix);
                return;
        }
    }

    private void ShieldPatterns(ProjectionItemVisual item, Matrix4x4 matrix)
    {
        if (item.Components?.Fields?.ContainsKey("BlockEntityTag") == true)
        { view.Issue(S.Unsupported, "LegacyShieldDecoration"); return; }
        var patterns = item.Component("banner_patterns")?.Elements ?? [];
        if (patterns.Count > 16) throw ProjectionViewException.Resource("ShieldPatternBudget");
        var layers = new List<(string Asset, string Color)> { ("minecraft:base", item.Component("base_color")?.Scalar ?? "white") };
        foreach (var pattern in patterns)
        {
            var field = pattern.Fields?.GetValueOrDefault("pattern");
            var id = field?.Fields?.GetValueOrDefault("asset_id")?.Scalar ?? field?.Scalar;
            var color = pattern.Fields?.GetValueOrDefault("color")?.Scalar;
            if (id is null || color is null) throw ProjectionViewException.Resource("InvalidShieldPattern");
            layers.Add((Id(id), color));
        }
        foreach (var (asset, color) in layers)
        {
            var split = asset.Split(':');
            if (!ProjectionSurfaceComposer.TryDye(color, out var rgb)) throw ProjectionViewException.Unsupported("ShieldDye(" + color + ")");
            var material = view.Texture($"{split[0]}:entity/shield/{split[1]}", 64, 64, ProjectionMaterialRole.Cutout);
            var parts = ProjectionSpecialMeshBuilder.Bake(Shield, ProjectionPose.Identity, view.Token,
                new Dictionary<string, ProjectionMaterialRequest> { ["base"] = material }, instanceMatrix: matrix, visibleParts: new HashSet<string> { "plate" });
            foreach (var part in parts)
                for (var index = 0; index < part.Vertices.Length; index++)
                    part.Vertices[index].Color = 0xff000000 | (rgb & 255) << 16 | rgb & 0xff00 | rgb >> 16;
            view.Add("shield/" + asset, parts);
        }
    }
}
