using System.Numerics;
using System.Text.Json;
using static RZeroF1.Minecraft.Projection.ProjectionPartRecipes;
using static RZeroF1.Minecraft.Projection.ProjectionItemTransforms;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal sealed partial class ProjectionItemStackView
{
    private void AdditionalSpecial(string codec, JsonElement data, ProjectionItemVisual item, Matrix4x4 transform)
    {
        void Part(ProjectionPartGraph graph, string texture, int width, int height, Matrix4x4 local,
            string slot = "base", IReadOnlyDictionary<string, ProjectionPose>? poses = null, IReadOnlySet<string>? visible = null)
        {
            var material = view.Texture(texture, width, height, ProjectionMaterialRole.Cutout);
            view.Add("special/" + codec + "/" + graph.Name, ProjectionSpecialMeshBuilder.Bake(graph, ProjectionPose.Identity, view.Token,
                new Dictionary<string, ProjectionMaterialRequest> { [slot] = material }, poses, local * transform, visible));
        }
        string Texture(string folder, string fallback)
        {
            var id = Id(data.Field("texture").Text() ?? fallback).Split(':');
            return $"{id[0]}:entity/{folder}/{id[1]}";
        }
        switch (codec)
        {
            case "bed":
                var bed = Texture("bed", VanillaPrefix(item.Id, "_bed") ?? "red");
                if (profile.SpecialTransformsInJson)
                {
                    var half = data.Field("part").Text();
                    Part(half switch { "head" => BedHeadVisibleFaces, "foot" => BedFootVisibleFaces,
                        _ => throw ProjectionViewException.Resource("InvalidBedPart") }, bed, 64, 64, Matrix4x4.Identity);
                }
                else
                {
                    var root = Matrix4x4.CreateTranslation(-.5f, -.5f, -.5f) * Matrix4x4.CreateRotationZ(MathF.PI) *
                        Matrix4x4.CreateTranslation(.5f, .5f, .5f) * Matrix4x4.CreateRotationX(MathF.PI / 2) *
                        Matrix4x4.CreateTranslation(0, .5625f, 0);
                    Part(BedHead, bed, 64, 64, root);
                    Part(BedFoot, bed, 64, 64, root * Matrix4x4.CreateTranslation(0, 0, -1));
                }
                break;
            case "banner":
                var wall = data.Field("attachment").Text() switch { null or "standing" or "ground" => false, "wall" => true,
                    _ => throw ProjectionViewException.Unsupported("BannerAttachment") };
                var color = data.Field("color").Text() ?? VanillaPrefix(item.Id, "_banner");
                var patterns = new List<ProjectionPatternVisual>();
                foreach (var entry in item.Component("banner_patterns")?.Elements ?? [])
                {
                    var field = entry.Fields?.GetValueOrDefault("pattern");
                    var pattern = field?.Scalar ?? field?.Fields?.GetValueOrDefault("asset_id")?.Scalar;
                    if (pattern is null || entry.Fields?.GetValueOrDefault("color")?.Scalar is not { } dye)
                        throw new ProjectionViewException(S.InvalidData, "InvalidItemBannerPattern");
                    patterns.Add(new(Id(pattern), dye));
                }
                var surface = ProjectionSurfaceComposer.ComposeBanner(view.Resources, new(color ?? "white", patterns), view.Token);
                var rootOffset = wall ? new Vector3(0, 11.5f, 10.5f) / 16 : new Vector3(0, -.75f, 0);
                var bannerPose = Matrix4x4.CreateTranslation(rootOffset);
                if (!profile.SpecialTransformsInJson) bannerPose *= Matrix4x4.CreateScale(2f / 3, -2f / 3, -2f / 3) * Matrix4x4.CreateTranslation(.5f, 0, .5f);
                var poleTexture = view.Resources.ReadTexture("minecraft:entity/banner_base") is null ? "minecraft:entity/banner/banner_base" : "minecraft:entity/banner_base";
                Part(wall ? BannerWall : BannerStanding, poleTexture, 64, 64, bannerPose);
                if (surface.Failure is not null) throw ProjectionViewException.Resource(surface.Failure);
                Part(wall ? BannerWallSurface : BannerStandingSurface, surface.TextureId, 64, 64, bannerPose, "surface");
                if (item.Components?.Fields?.GetValueOrDefault("BlockEntityTag")?.Fields?.GetValueOrDefault("Patterns")?.Elements is { Count: > 0 })
                    view.Issue(S.Unsupported, "LegacyItemBannerPatterns");
                break;
            case "conduit":
                var shell = ProjectionGeometryBuilder.Graph("ConduitShell", P("shell", default, default,
                    [C(new(-3), new(6), default, "base", 32, 16)], []));
                Part(shell, "minecraft:entity/conduit/base", 32, 16, profile.SpecialTransformsInJson ? Matrix4x4.Identity : Matrix4x4.CreateTranslation(.5f, .5f, .5f));
                break;
            case "book":
                var open = Number(data.Field("open_angle")) * MathF.PI / 180;
                var page1 = Number(data.Field("page1"));
                var page2 = Number(data.Field("page2"));
                var offset = new Vector3(MathF.Sin(open), 0, 0);
                var poses = new Dictionary<string, ProjectionPose>();
                void Page(string name, Vector3 origin, float angle) => poses[name] = ProjectionSpecialModelProducer.Pose(origin, new(0, angle, 0));
                Page("left_lid", new(0, 0, -1), MathF.PI + open);
                Page("right_lid", new(0, 0, 1), -open);
                Page("left_pages", offset, open);
                Page("right_pages", offset, -open);
                Page("flip_page1", offset, open * (1 - 2 * page1));
                Page("flip_page2", offset, open * (1 - 2 * page2));
                Part(BookPlanar, "minecraft:entity/enchantment/enchanting_table_book", 64, 32, Matrix4x4.Identity, poses: poses);
                break;
            case "copper_golem_statue":
                var statue = data.Field("pose").Text() switch
                {
                    "standing" => StatueStanding, "sitting" => StatueSitting, "running" => StatueRunning, "star" => StatueStar,
                    _ => throw ProjectionViewException.Unsupported("CopperStatuePose")
                };
                var path = Id(data.Field("texture").Text()).Split(':');
                if (!path[1].StartsWith("textures/", StringComparison.Ordinal) || !path[1].EndsWith(".png", StringComparison.Ordinal))
                    throw ProjectionViewException.Resource("StatueTexturePath");
                Part(statue, path[0] + ":" + path[1][9..^4], 64, 64, Matrix4x4.Identity);
                break;
            case "standing_sign":
            case "hanging_sign":
                var hanging = codec == "hanging_sign";
                var wood = data.Field("wood_type").Text() ?? throw ProjectionViewException.Resource("MissingSignWood");
                var signTexture = Texture(hanging ? "signs/hanging" : "signs", wood);
                var attachment = data.Field(hanging ? "attachment" : "attachement").Text();
                var sign = hanging ? HangingItemSign(attachment ?? "ceiling_middle") : StandingSignBoard;
                var signPose = profile.SpecialTransformsInJson ? Matrix4x4.Identity : hanging ?
                    Matrix4x4.CreateScale(1, -1, -1) * Matrix4x4.CreateTranslation(.5f, .625f, .5f) :
                    Matrix4x4.CreateScale(2f / 3, -2f / 3, -2f / 3) * Matrix4x4.CreateTranslation(.5f, .5f, .5f);
                Part(sign, signTexture, 64, 32, signPose, visible: !hanging && attachment == "wall" ? new HashSet<string> { "board" } : null);
                break;
            default: throw ProjectionViewException.Unsupported("SpecialItem(" + codec + ")");
        }
    }

    private static ProjectionPartGraph HangingItemSign(string attachment)
    {
        var pieces = new List<ProjectionPartNode> { P("board", default, default, [C(new(-7, 0, -1), new(14, 10, 2), new(0, 12), "base", 64, 32)], []) };
        if (attachment == "ceiling_middle")
            pieces.Add(P("vChains", default, default, [C(new(-6, -6, 0), new(12, 6, 0), new(14, 6), "base", 64, 32)], []));
        else if (attachment is "ceiling" or "wall")
        {
            if (attachment == "wall")
                pieces.Add(P("plank", default, default, [C(new(-8, -6, -2), new(16, 2, 4), default, "base", 64, 32)], []));
            foreach (var side in new[] { -5, 5 })
            foreach (var angle in new[] { -1, 1 })
                pieces.Add(P($"chain/{side}/{angle}", new(side, -6, 0), new(0, angle * MathF.PI / 4, 0),
                    [C(new(-1.5f, 0, 0), new(3, 6, 0), new(angle < 0 ? 0 : 6, 6), "base", 64, 32)], []));
        }
        else throw ProjectionViewException.Unsupported("HangingSignAttachment(" + attachment + ")");
        return ProjectionGeometryBuilder.Graph("HangingItemSign", pieces.ToArray());
    }
}
