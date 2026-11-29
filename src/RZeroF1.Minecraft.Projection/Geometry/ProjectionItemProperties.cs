using System.Globalization;
using System.Text.Json;
using static RZeroF1.Minecraft.Projection.ProjectionItemTransforms;

namespace RZeroF1.Minecraft.Projection;

internal sealed partial class ProjectionItemStackView
{
    private static string VanillaNameFromKey(string key) => key.StartsWith("minecraft:", StringComparison.Ordinal) ? key[10..] : key;
    private static float? Scalar(ProjectionVisualValue? value) =>
        float.TryParse(value?.Scalar, CultureInfo.InvariantCulture, out var result) && float.IsFinite(result) ? result : null;
    private static ProjectionVisualValue? Custom(JsonElement node, ProjectionItemVisual item, string list)
    {
        var index = node.Field("index");
        var offset = index.ValueKind == JsonValueKind.Undefined ? 0 :
            index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var number) && number >= 0
                ? number : throw ProjectionViewException.Resource("InvalidCustomModelDataIndex");
        var component = item.Component("custom_model_data");
        if (list == "floats" && offset == 0 && component?.Fields is null)
            return component ?? item.Components?.Fields?.GetValueOrDefault("CustomModelData");
        return component?.Fields?.GetValueOrDefault(list)?.Elements?.ElementAtOrDefault(offset);
    }
    internal static float Damage(ProjectionItemVisual item) => Scalar(item.Component("damage")) ??
        Scalar(item.Components?.Fields?.GetValueOrDefault("Damage")) ?? item.LegacyDamage;
    private static float MaxDamage(ProjectionItemVisual item) => Scalar(item.Component("max_damage")) ??
        (item.Id switch { "minecraft:shield" => 336, "minecraft:trident" => 250, "minecraft:bow" => 384,
            "minecraft:crossbow" => 465, "minecraft:elytra" => 432, "minecraft:fishing_rod" => 64,
            _ => throw ProjectionViewException.Unsupported("MissingItemDefault(max_damage)") });

    private static bool Condition(JsonElement node, ProjectionItemVisual item)
    {
        var property = VanillaName(node.Field("property"));
        return property switch
        {
            "using_item" or "selected" or "carried" or "extended_view" or "fishing_rod/cast" or "keybind_down" or "view_entity" => false,
            "bundle/has_selected_item" => item.SelectedBundleItem is not null,
            "custom_model_data" => Scalar(Custom(node, item, "flags")) == 1,
            "broken" => Damage(item) > 0 && Damage(item) + 1 >= MaxDamage(item),
            "damaged" => Damage(item) > 0,
            "has_component" => HasComponent(node, item),
            _ => throw ProjectionViewException.Unsupported("ItemCondition(" + property + ")")
        };
    }

    private static bool HasComponent(JsonElement node, ProjectionItemVisual item)
    {
        var id = Id(node.Field("component").Text());
        var key = VanillaNameFromKey(id);
        if (item.Components?.Fields?.ContainsKey("!" + id) == true || item.Components?.Fields?.ContainsKey("!" + key) == true) return false;
        if (item.Component(key) is not null)
        {
            if (node.Field("ignore_default").ValueKind != JsonValueKind.True || key is "custom_model_data" or "custom_name" or "custom_data") return true;
            throw ProjectionViewException.Unsupported("MissingItemDefault(" + id + ")");
        }
        if (node.Field("ignore_default").ValueKind == JsonValueKind.True || key is "custom_model_data" or "custom_name" or "custom_data") return false;
        return key is "item_model" or "max_stack_size" ? true : throw ProjectionViewException.Unsupported("MissingItemDefault(" + id + ")");
    }

    private string? SelectValue(JsonElement node, ProjectionItemVisual item)
    {
        var key = VanillaName(node.Field("property"));
        return key switch
        {
            "display_context" => context,
            "custom_model_data" => Custom(node, item, "strings")?.Scalar,
            "block_state" => item.Component("block_state")?.Fields?.GetValueOrDefault(node.Field("block_state_property").Text() ?? "")?.Scalar,
            "trim_material" => item.Component("trim")?.Fields?.GetValueOrDefault("material")?.Scalar,
            "charge_type" => item.Component("charged_projectiles")?.Elements is { Count: > 0 } shots ?
                shots.Any(shot => shot.Fields?.GetValueOrDefault("id")?.Scalar == "minecraft:firework_rocket") ? "rocket" : "arrow" : "none",
            "local_time" when node.Field("pattern").Text() == "MM-dd" && node.Field("locale").ValueKind == JsonValueKind.Undefined => "01-01",
            "context_entity_type" or "main_hand" => null,
            _ => throw ProjectionViewException.Unsupported("ItemSelect(" + key + ")")
        };
    }

    private static float Property(JsonElement node, ProjectionItemVisual item)
    {
        var key = VanillaName(node.Field("property"));
        var normalize = node.Field("normalize").ValueKind != JsonValueKind.False;
        return key switch
        {
            "count" => !normalize ? item.Count : Math.Clamp(item.Count / (Scalar(item.Component("max_stack_size")) ??
                throw ProjectionViewException.Unsupported("MissingItemDefault(max_stack_size)")), 0, 1),
            "damage" => !normalize || Damage(item) == 0 ? Damage(item) : Math.Clamp(Damage(item) / MaxDamage(item), 0, 1),
            "custom_model_data" => Scalar(Custom(node, item, "floats")) ?? 0,
            "cooldown" or "crossbow/pull" or "use_duration" or "use_cycle" => 0,
            _ => throw ProjectionViewException.Unsupported("ItemRange(" + key + ")")
        };
    }

    private static float LegacyValue(string key, ProjectionItemVisual item) => key switch
    {
        "custom_model_data" => Scalar(item.Component("custom_model_data")) ?? Scalar(item.Components?.Fields?.GetValueOrDefault("CustomModelData")) ?? 0,
        "blocking" or "pulling" or "pull" or "throwing" or "cast" or "cooldown" or "lefthanded" => 0,
        "damaged" => Damage(item) > 0 ? 1 : 0,
        "damage" => Damage(item) == 0 ? 0 : Math.Clamp(Damage(item) / MaxDamage(item), 0, 1),
        "charged" => Scalar(item.Components?.Fields?.GetValueOrDefault("Charged")) ?? (item.Component("charged_projectiles")?.Elements is { Count: > 0 } ? 1 : 0),
        "filled" when item.Components?.Fields?.GetValueOrDefault("Items")?.Elements is null or { Count: 0 } => 0,
        _ => throw ProjectionViewException.Unsupported("LegacyItemPredicate(" + key + ")")
    };

    private uint Tint(JsonElement tints, ProjectionItemVisual item, int layer)
    {
        if (tints.ValueKind == JsonValueKind.Undefined || layer < 0) return 0xffffffff;
        if (tints.ValueKind != JsonValueKind.Array || tints.GetArrayLength() > 32) throw ProjectionViewException.Resource("InvalidItemTints");
        if (layer >= tints.GetArrayLength()) return 0xffffffff;
        var tint = tints[layer];
        var kind = VanillaName(tint.Field("type"));
        var value = tint.Field(kind == "constant" ? "value" : "default");
        static int? Color(ProjectionVisualValue? field) => int.TryParse(field?.Scalar, CultureInfo.InvariantCulture, out var color) ? color : null;
        int? packed = kind switch
        {
            "constant" => null,
            "dye" => Color(item.Component("dyed_color")) ?? Color(item.Component("dyed_color")?.Fields?.GetValueOrDefault("rgb")),
            "custom_model_data" => Color(Custom(tint, item, "colors")),
            "map_color" => Color(item.Component("map_color")),
            "potion" when item.Component("potion_contents")?.Fields is { } fields => Color(fields.GetValueOrDefault("custom_color")) ??
                throw ProjectionViewException.Unsupported("PotionRegistryColor"),
            "potion" or "firework" when item.Component("firework_explosion") is null => null,
            _ => throw ProjectionViewException.Unsupported("ItemTint(" + kind + ")")
        };
        if (packed is null && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) packed = number;
        if (packed is null && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 3)
            packed = value.EnumerateArray().Aggregate(0, (rgb, component) => rgb << 8 | (int)(Math.Clamp(Number(component), 0, 1) * 255));
        var rgb = unchecked((uint)(packed ?? throw ProjectionViewException.Resource("MissingTintColor")));
        return 0xff000000 | (rgb & 255) << 16 | rgb & 0xff00 | (rgb >> 16) & 255;
    }
}
