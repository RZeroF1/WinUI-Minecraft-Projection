namespace RZeroF1.Minecraft.Projection;

internal static class ProjectionAnimationCompatibility
{
    internal const string Client1219Sha256 = "40c0a32c46601f71f6a61dae9f126202ded5cc453cfb8da6e42ae73f2a3f5c1b";
    private const string Evidence1219Sha256 = "e4a5c341e3c0cf4ca256ec418283e1bf03c3293c174a0d1030b1ad31bac05eb4";
    private static readonly ProjectionEmbeddedProfile? Client1219Embedded = ProjectionEmbeddedProfile.Find(Client1219Sha256)?.Profile;

    internal static readonly ProjectionSpecialModelProfile SharedHingeChest = new("1.21.9/ChestModel/SharedHinge",
        ProjectionSpecialGeometry.ChestSplit, ProjectionSpecialResources.ChestSplit64, ProjectionMaterialRole.Cutout, Evidence1219Sha256);
    internal static readonly ProjectionSpecialModelProfile SplitBanner = new("1.21.9/BannerModel+BannerFlagModel",
        ProjectionSpecialGeometry.BannerSurface, ProjectionSpecialResources.Banner64, ProjectionMaterialRole.Opaque, Evidence1219Sha256);
    internal static readonly ProjectionSpecialModelProfile FixedLecternBook = new("1.21.9/BookModel/FixedLectern",
        ProjectionSpecialGeometry.BookThin, ProjectionSpecialResources.BookLegacy, ProjectionMaterialRole.Opaque, Evidence1219Sha256);
    private static readonly ProjectionSpecialModelProfile Bell = new("1.21.9/BellModel",
        ProjectionSpecialGeometry.BellBody, ProjectionSpecialResources.Bell32, ProjectionMaterialRole.Opaque, Evidence1219Sha256);
    private static readonly ProjectionSpecialModelProfile Book = new("1.21.9/BookModel",
        ProjectionSpecialGeometry.BookThin, ProjectionSpecialResources.BookLegacy, ProjectionMaterialRole.Opaque, Evidence1219Sha256);

    internal static ProjectionCapabilityDeclaration? Declare(ProjectionVersionSelection client, string? typeId, ProjectionRenderPath path)
    {
        if (path != ProjectionRenderPath.Model || !IsClient1219(client)) return null;
        var recipe = typeId switch
        {
            "minecraft:chest" or "minecraft:trapped_chest" or "minecraft:ender_chest" => "ChestRenderer",
            "minecraft:bell" => "BellRenderer",
            "minecraft:banner" => "BannerRenderer",
            "minecraft:enchanting_table" => "EnchantTableRenderer",
            "minecraft:lectern" => "LecternRenderer",
            _ => null
        };
        return recipe is null ? null : new(ProjectionDeclarationStatus.Known, client.RequestedVersion, typeId, recipe,
            ProjectionRenderCapabilityRegistry.Vanilla.Providers[recipe], ProjectionCapabilityRecipes.Requirements(recipe, false));
    }

    internal static ProjectionSpecialModelProfile? Select(ProjectionVersionSelection client, string? recipe) =>
        IsClient1219(client) ? recipe switch
        {
            "ChestRenderer" => SharedHingeChest,
            "BellRenderer" => Bell,
            "BannerRenderer" => SplitBanner,
            "EnchantTableRenderer" => Book,
            "LecternRenderer" => FixedLecternBook,
            _ => null
        } : null;

    internal static bool UsesClassicSpawnerTransform(ProjectionVersionSelection client) =>
        client.Status == ProjectionVersionStatus.Verified && client.Version?.Id == "1.8.9";

    internal static bool UsesSharedChestHinge(ProjectionVersionSelection client) =>
        client.Status == ProjectionVersionStatus.Verified && client.Version?.Id == "1.21.4";

    private static bool IsClient1219(ProjectionVersionSelection client) =>
        client.RequestedVersion == "1.21.9" && (client.Status == ProjectionVersionStatus.Verified
            ? string.Equals(client.Version?.ClientSha256, Client1219Sha256, StringComparison.OrdinalIgnoreCase)
            : client.Status == ProjectionVersionStatus.UnknownVersion && Client1219Embedded is not null &&
                ReferenceEquals(client.Embedded, Client1219Embedded));
}
