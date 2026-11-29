using System.Globalization;
using System.Numerics;
using static RZeroF1.Minecraft.Projection.ProjectionPartRecipes;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal static class ProjectionEntityDisplay
{
    private static readonly ProjectionPartGraph Spider = SpiderParts();
    private static readonly ProjectionPartGraph SlimeCore = ProjectionGeometryBuilder.Graph("SlimeCore",
        Part("cube", default, new(-3, 17, -3), new(6), new(0, 16)),
        Part("right_eye", default, new(-3.25f, 18, -3.5f), new(2), new(32, 0)),
        Part("left_eye", default, new(1.25f, 18, -3.5f), new(2), new(32, 4)),
        Part("mouth", default, new(0, 21, -3.5f), new(1), new(32, 8)));
    private static readonly ProjectionPartGraph SlimeOuter = ProjectionGeometryBuilder.Graph("SlimeOuter",
        Part("cube", default, new(-4, 16, -4), new(8), default));
    private static readonly string[] Dyes = ["white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray",
        "light_gray", "cyan", "purple", "blue", "brown", "green", "red", "black"];

    internal static void Render(ProjectionEmbeddedView view, ProjectionEntityVisual entity, ProjectionEmbeddedProfile profile,
        bool animate = false, bool classicSpawner = false)
    {
        var fields = entity.Data.Fields!;
        ProjectionVisualValue? Field(string key) => fields.GetValueOrDefault(key);
        int Integer(string key, int fallback = 0) => Field(key) is not { } value ? fallback :
            int.TryParse(value.Scalar, CultureInfo.InvariantCulture, out var result) ? result : throw new ProjectionViewException(S.InvalidData, "InvalidEntityField(" + key + ")");
        var type = entity.Id;
        if (type is not ("minecraft:pig" or "minecraft:sheep" or "minecraft:slime" or "minecraft:spider" or "minecraft:cave_spider"))
            throw ProjectionViewException.Unsupported("EntityType(" + type + ")");
        if (Integer("Age") < 0 || Integer("IsBaby") != 0 || Integer("age") < 0)
            throw ProjectionViewException.Unsupported("BabyModel(" + type + ")");
        if (Integer("Invisible") != 0 || Integer("invisible") != 0)
            throw ProjectionViewException.Unsupported("InvisibleEntityAppearance");
        var size = type == "minecraft:slime" ? Math.Clamp(Integer(fields.ContainsKey("size") ? "size" : "Size"), 0, 126) + 1 : 1;
        var extent = type switch { "minecraft:spider" => 1.4f, "minecraft:sheep" => 1.3f,
            "minecraft:slime" => .52f * size, _ => 1 };
        var modelScale = type == "minecraft:cave_spider" ? .7f : type == "minecraft:slime" ? size * .999f : 1;
        var origin = new Vector3(.5f, .2f, .5f);
        var model = Matrix4x4.CreateTranslation(0, -1.501f, 0) * Matrix4x4.CreateScale(-1, -1, 1) *
            Matrix4x4.CreateRotationY(MathF.PI);
        var root = model * Matrix4x4.CreateScale(modelScale * .53125f / Math.Max(1, extent)) *
            Matrix4x4.CreateRotationX(-MathF.PI / 6) * Matrix4x4.CreateTranslation(origin);
        var motion = !animate ? null : classicSpawner
            ? ProjectionAnimationPoses.ClassicSpawner(root, model * Matrix4x4.CreateScale(modelScale))
            : ProjectionAnimationPoses.Spawner(origin);

        void Layer(string name, ProjectionPartGraph graph, string texture, int height, ProjectionMaterialRole role = ProjectionMaterialRole.Cutout, uint tint = 0xffffffff)
        {
            view.Attempt(name, () =>
            {
                var material = view.Texture("minecraft:entity/" + texture, 64, height, role);
                var parts = ProjectionSpecialMeshBuilder.Bake(graph, ProjectionPose.Identity, view.Token,
                    new Dictionary<string, ProjectionMaterialRequest> { ["base"] = material }, instanceMatrix: root);
                if (tint != 0xffffffff)
                    foreach (var part in parts)
                        for (var index = 0; index < part.Vertices.Length; index++) part.Vertices[index].Color = tint;
                view.Add(name + "(" + texture + ")", motion is null ? parts : ProjectionAnimationPoses.WithMotion(parts, motion));
            });
        }
        switch (type)
        {
            case "minecraft:slime":
                Layer("SlimeInner", SlimeCore, "slime/slime", 32);
                Layer("SlimeOuter", SlimeOuter, "slime/slime", 32, ProjectionMaterialRole.Blend);
                break;
            case "minecraft:spider":
            case "minecraft:cave_spider":
                Layer("SpiderBody", Spider, "spider/" + type[10..], 32);
                Layer("SpiderEyesStatic", Spider, profile.Entities.SpiderEyes, 32, ProjectionMaterialRole.Additive);
                break;
            case "minecraft:pig":
                var modern = profile.Entities.Pig != "pig/pig";
                var variant = Field("variant")?.Scalar ?? "minecraft:temperate";
                if (variant is not ("minecraft:temperate" or "minecraft:warm" or "minecraft:cold") || !modern && variant != "minecraft:temperate")
                    throw ProjectionViewException.Unsupported("PigVariant(" + variant + ")");
                var texture = profile.Entities.Pig.Replace("temperate", variant[10..], StringComparison.Ordinal);
                Layer("PigBody", Quadruped(true, modern, cold: variant == "minecraft:cold"), texture, modern ? 64 : 32);
                var saddle = Field("equipment")?.Fields?.GetValueOrDefault("saddle") ?? Field("saddle");
                if (saddle?.Fields?.GetValueOrDefault("id")?.Scalar is { } saddleId && saddleId != "minecraft:saddle")
                    view.Issue(S.Unsupported, "PigSaddleEquipment(" + saddleId + ")");
                else if (Integer("Saddle") == 1 || saddle?.Fields?.Count > 0)
                    Layer("PigSaddle", Quadruped(true, modern, saddle: true), profile.Entities.Saddle, modern ? 64 : 32);
                break;
            case "minecraft:sheep":
                var body = Quadruped(false, false);
                Layer("SheepBody", body, "sheep/sheep", 32);
                var color = Field("color")?.Scalar ?? Field("Color")?.Scalar ?? "white";
                if (int.TryParse(color, out var dyeIndex) && dyeIndex >= 0 && dyeIndex < Dyes.Length) color = Dyes[dyeIndex];
                if (!ProjectionSurfaceComposer.TryDye(color, out var rgb)) throw new ProjectionViewException(S.InvalidData, "InvalidWoolColor");
                uint Channel(int shift) => (uint)(((rgb >> shift) & 255) * .75f);
                var woolTint = color == "white" ? 0xffe6e6e6 : 0xff000000 | Channel(0) << 16 | Channel(8) << 8 | Channel(16);
                if (profile.Entities.Undercoat is { } undercoat && color != "white")
                    Layer("SheepUndercoat", body, undercoat, 32, tint: woolTint);
                if (Integer(fields.ContainsKey("sheared") ? "sheared" : "Sheared") == 0)
                    Layer("SheepWool", Quadruped(false, false, wool: true), profile.Entities.Wool, 32, tint: woolTint);
                break;
        }
        if (Field("Passengers")?.Elements is { Count: > 0 } || Field("ArmorItems")?.Elements?.Any(slot => slot.Fields?.Count > 0) == true ||
            Field("HandItems")?.Elements?.Any(slot => slot.Fields?.Count > 0) == true || Field("equipment")?.Fields?.Keys.Any(slot => slot != "saddle") == true)
            view.Issue(S.Unsupported, "AdditionalEntityEquipmentOrPassengers");
    }

    private static ProjectionPartNode Part(string name, Vector3 offset, Vector3 from, Vector3 size, Vector2 uv,
        Vector3 rotation = default, float inflation = 0, bool mirror = false) =>
        P(name, offset, rotation, [C(from, size, uv, "base", 64, 32, inflation, mirror)], []);

    private static ProjectionPartGraph Quadruped(bool pig, bool modern, bool cold = false, bool wool = false, bool saddle = false)
    {
        var parts = new List<ProjectionPartNode>();
        var inflation = saddle ? .5f : 0;
        if (pig)
        {
            parts.Add(P("head", new(0, 12, -6), default,
                [C(new(-4, -4, -8), new(8), default, "base", 64, modern ? 64 : 32, inflation),
                 C(new(-2, 0, -9), new(4, 3, 1), new(16, 16), "base", 64, modern ? 64 : 32, inflation)], []));
            var torso = Part("body", new(0, 11, 2), new(-5, -10, -7), new(10, 16, 8), new(28, 8), new(MathF.PI / 2, 0, 0), inflation);
            if (cold) torso = torso with { Cuboids = [.. torso.Cuboids, C(new(-5, -10, -7), new(10, 16, 8), new(28, 32), "base", 64, 64, .5f)] };
            parts.Add(torso);
        }
        else
        {
            parts.Add(Part("head", new(0, 6, -8), new(-3, -4, wool ? -4 : -6), new(6, 6, wool ? 6 : 8), default, inflation: wool ? .6f : 0));
            parts.Add(Part("body", new(0, 5, 2), new(-4, -10, -7), new(8, 16, 6), new(28, 8), new(MathF.PI / 2, 0, 0), wool ? 1.75f : 0));
        }
        foreach (var (name, side, depth) in new[] { ("right_hind", -3, 7), ("left_hind", 3, 7), ("right_front", -3, -5), ("left_front", 3, -5) })
            parts.Add(Part(name, new(side, pig ? 18 : 12, depth), new(-2, 0, -2), new(4, pig || wool ? 6 : 12, 4),
                new(0, 16), inflation: wool ? .5f : inflation, mirror: modern && side > 0));
        return ProjectionGeometryBuilder.Graph(pig ? "Pig" : wool ? "SheepWool" : "Sheep", parts.ToArray());
    }

    private static ProjectionPartGraph SpiderParts()
    {
        var parts = new List<ProjectionPartNode>
        {
            Part("head", new(0, 15, -3), new(-4, -4, -8), new(8), new(32, 4)),
            Part("body0", new(0, 15, 0), new(-3), new(6), default),
            Part("body1", new(0, 15, 9), new(-5, -4, -6), new(10, 8, 12), new(0, 12))
        };
        float[] yaw = [MathF.PI / 4, MathF.PI / 8, -MathF.PI / 8, -MathF.PI / 4];
        for (var pair = 0; pair < 4; pair++)
        foreach (var side in new[] { -1, 1 })
            parts.Add(Part($"leg{pair}/{side}", new(side * 4, 15, 2 - pair),
                new(side < 0 ? -15 : -1, -1, -1), new(16, 2, 2), new(18, 0),
                new(0, -side * yaw[pair], side * (pair is 0 or 3 ? MathF.PI / 4 : .58119464f)), mirror: side > 0));
        return ProjectionGeometryBuilder.Graph("Spider", parts.ToArray());
    }
}
