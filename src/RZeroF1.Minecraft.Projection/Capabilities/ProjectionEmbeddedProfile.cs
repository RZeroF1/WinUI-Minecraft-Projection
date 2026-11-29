using System.Collections.Frozen;
using System.Text.Json;

namespace RZeroF1.Minecraft.Projection;

internal sealed record ProjectionEntityTextures(string Pig, string Saddle, string Wool, string? Undercoat, string SpiderEyes);

internal sealed record ProjectionEmbeddedProfile(FrozenSet<string> Carriers, FrozenSet<string> Nodes,
    FrozenSet<string> Specials, ProjectionEntityTextures Entities, bool LegacyVariants, bool LegacyChest, bool SplitItemAtlas,
    bool ShieldFolder, bool NodeTransform, bool SpecialTransformsInJson)
{
    private sealed record Client(string Id, int? DataVersion, ProjectionEmbeddedProfile Profile);
    private static readonly FrozenDictionary<string, Client> Clients = Load();
    private static readonly FrozenSet<int> SourceVersions = Clients.Values.Select(client => client.DataVersion).OfType<int>().ToFrozenSet();

    internal static (string Id, ProjectionEmbeddedProfile Profile)? Find(string digest) =>
        Clients.TryGetValue(digest, out var client) ? (client.Id, client.Profile) : null;

    internal static ProjectionItemDataSchema StackSchema(int? version) => version is int value && SourceVersions.Contains(value)
        ? value >= 3837 ? ProjectionItemDataSchema.Components : ProjectionItemDataSchema.Tag : ProjectionItemDataSchema.Unknown;

    internal string? Recipe(string? type) => (type switch
    {
        "minecraft:mob_spawner" => "SpawnerRenderer",
        "minecraft:trial_spawner" => "TrialSpawnerRenderer",
        "minecraft:campfire" => "CampfireRenderer",
        "minecraft:brushable_block" => "BrushableBlockRenderer",
        "minecraft:suspicious_sand" => "SuspiciousSandRenderer",
        "minecraft:vault" => "VaultRenderer",
        "minecraft:shelf" => "ShelfRenderer",
        _ => null
    }) is { } recipe && Carriers.Contains(recipe) ? recipe : null;

    private static FrozenDictionary<string, Client> Load()
    {
        using var stream = typeof(ProjectionEmbeddedProfile).Assembly.GetManifestResourceStream(
            "RZeroF1.Minecraft.Projection.p4-compatibility.json") ?? throw new InvalidDataException("Missing P4 specification.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("Unknown P4 schema.");
        static FrozenSet<string> Set(JsonElement profile, string key) => profile.GetProperty(key).EnumerateArray()
            .Select(entry => entry.GetString()!).ToFrozenSet(StringComparer.Ordinal);
        static ProjectionEntityTextures Textures(JsonElement value) => new(value.GetProperty("pig").GetString()!,
            value.GetProperty("saddle").GetString()!, value.GetProperty("wool").GetString()!,
            value.GetProperty("undercoat").GetString(), value.GetProperty("spiderEyes").GetString()!);
        var profiles = root.GetProperty("profiles").EnumerateArray().Select(profile => new ProjectionEmbeddedProfile(
            Set(profile, "carriers"), Set(profile, "nodes"), Set(profile, "specials"), Textures(profile.GetProperty("entities")),
            profile.GetProperty("legacyVariants").GetBoolean(), profile.GetProperty("legacyChest").GetBoolean(),
            profile.GetProperty("splitItemAtlas").GetBoolean(), profile.GetProperty("shieldFolder").GetBoolean(),
            profile.GetProperty("nodeTransform").GetBoolean(), profile.GetProperty("specialTransformsInJson").GetBoolean())).ToArray();
        return root.GetProperty("clients").EnumerateArray().ToFrozenDictionary(row => row[1].GetString()!,
            row => new Client(row[0].GetString()!, row[2].ValueKind == JsonValueKind.Null ? null : row[2].GetInt32(),
                profiles[row[3].GetInt32()]), StringComparer.OrdinalIgnoreCase);
    }
}
