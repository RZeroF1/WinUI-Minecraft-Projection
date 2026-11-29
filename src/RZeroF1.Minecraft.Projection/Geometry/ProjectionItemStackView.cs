using System.Numerics;
using System.Text.Json;
using static RZeroF1.Minecraft.Projection.ProjectionItemTransforms;

namespace RZeroF1.Minecraft.Projection;

internal sealed class ProjectionItemResourceLibrary(ProjectionResourceSet resources)
{
    private readonly Dictionary<string, (JsonElement Model, int Bytes)> _models = new(StringComparer.Ordinal);
    private int _cachedBytes;
    internal JsonElement Read(string id, string directory, ref int remaining, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = ProjectionResourceSet.ResourcePath(Id(id), directory, ".json");
        if (_models.TryGetValue(path, out var cached))
        {
            if ((remaining -= cached.Bytes) < 0) throw ProjectionViewException.Resource("ItemJsonBudget");
            return cached.Model;
        }
        var data = resources.Read(path, remaining) ?? throw ProjectionViewException.Resource("MissingItemResource(" + id + ")");
        if ((remaining -= data.Length) < 0) throw ProjectionViewException.Resource("ItemJsonBudget");
        using var doc = JsonDocument.Parse(data, new() { MaxDepth = 64 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw ProjectionViewException.Resource("InvalidItemResource(" + id + ")");
        var root = doc.RootElement.Clone();
        if (_models.Count < 1024 && _cachedBytes + data.Length <= 2 * 1024 * 1024)
        {
            _models.Add(path, (root, data.Length));
            _cachedBytes += data.Length;
        }
        return root;
    }
}

internal sealed partial class ProjectionItemStackView(ProjectionEmbeddedProfile profile, ProjectionItemResourceLibrary library,
    ProjectionEmbeddedView view, string context)
{
    private int _remainingBytes = 2 * 1024 * 1024;
    private int _nodes;
    private int _quads;
    private int _pixels;
    private const int MaxQuads = 16384;
    private readonly HashSet<ProjectionItemVisual> _stacks = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _overrides = new(StringComparer.Ordinal);

    internal void Render(ProjectionItemVisual item) => Stack(item, Matrix4x4.Identity, 0);

    private void Visit(int depth)
    {
        view.Token.ThrowIfCancellationRequested();
        if (depth > 32 || ++_nodes > 512) throw ProjectionViewException.Resource("ItemGraphBudget");
    }

    private void Stack(ProjectionItemVisual item, Matrix4x4 transform, int depth)
    {
        Visit(depth);
        if (!_stacks.Add(item)) throw ProjectionViewException.Resource("RecursiveItemStack");
        try
        {
            if (profile.Nodes.Count == 0)
            {
                var split = Id(item.Id).Split(':');
                Model($"{split[0]}:item/{split[1]}", item, default, transform, depth + 1, legacy: true);
                return;
            }
            if (item.Components?.Fields?.Keys.Any(key => key is "!item_model" or "!minecraft:item_model") == true) return;
            var model = item.Component("item_model") is { } component ? Id(component.Scalar) : Id(item.Id);
            var definition = library.Read(model, "items", ref _remainingBytes, view.Token);
            Node(definition.Field("model"), item, transform, depth + 1);
        }
        finally { _stacks.Remove(item); }
    }

    private void Node(JsonElement node, ProjectionItemVisual item, Matrix4x4 parent, int depth)
    {
        Visit(depth);
        var kind = VanillaName(node.Field("type"));
        if (!profile.Nodes.Contains(kind)) throw ProjectionViewException.Unsupported("ItemNode(" + kind + ")");
        var transform = profile.NodeTransform ? ProjectionItemTransforms.Node(node.Field("transformation")) * parent : parent;
        void Child(JsonElement child) => Node(child, item, transform, depth + 1);
        switch (kind)
        {
            case "empty": return;
            case "model":
                Model(Id(node.Field("model").Text()), item, node.Field("tints"), transform, depth + 1);
                return;
            case "special":
                var definition = node.Field("model");
                var codec = VanillaName(definition.Field("type"));
                if (!profile.Specials.Contains(codec)) throw ProjectionViewException.Unsupported("SpecialCodec(" + codec + ")");
                Model(Id(node.Field("base").Text()), item, default, transform, depth + 1, special: codec, parameters: definition);
                return;
            case "composite":
                foreach (var child in Array(node.Field("models"), 64))
                    view.Attempt("composite", () => Child(child));
                return;
            case "condition":
                Child(node.Field(Condition(node, item) ? "on_true" : "on_false"));
                return;
            case "select":
                var value = SelectValue(node, item);
                foreach (var entry in Array(node.Field("cases"), 256))
                {
                    var when = entry.Field("when");
                    if (value is not null && (when.ValueKind == JsonValueKind.Array ? Array(when, 256).Any(test => test.Text() == value) : when.Text() == value))
                    { Child(entry.Field("model")); return; }
                }
                Child(node.Field("fallback"));
                return;
            case "range_dispatch":
                var number = Property(node, item) * (node.Field("scale").ValueKind == JsonValueKind.Undefined ? 1 : Number(node.Field("scale")));
                var best = float.NegativeInfinity;
                var selected = node.Field("fallback");
                foreach (var entry in Array(node.Field("entries"), 512))
                {
                    var threshold = Number(entry.Field("threshold"));
                    if (number >= threshold && threshold >= best) { best = threshold; selected = entry.Field("model"); }
                }
                Child(selected);
                return;
            case "bundle/selected_item":
                if (item.SelectedBundleItem is { } nested) Stack(nested, transform, depth + 1);
                return;
            default: throw ProjectionViewException.Unsupported("ItemNode(" + kind + ")");
        }
    }

    private static JsonElement.ArrayEnumerator Array(JsonElement element, int maximum)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > maximum)
            throw ProjectionViewException.Resource("InvalidOrOversizedItemArray");
        return element.EnumerateArray();
    }

    private void Model(string model, ProjectionItemVisual item, JsonElement tints, Matrix4x4 transform, int depth,
        bool legacy = false, string? special = null, JsonElement parameters = default)
    {
        var textures = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        JsonElement display = default, elements = default, overrides = default;
        var current = model;
        while (true)
        {
            Visit(depth + seen.Count);
            if (!seen.Add(current)) throw ProjectionViewException.Resource("ItemParentCycle(" + current + ")");
            if (current is "minecraft:builtin/generated" or "minecraft:builtin/entity") break;
            var root = library.Read(current, "models", ref _remainingBytes, view.Token);
            if (elements.ValueKind == JsonValueKind.Undefined) elements = root.Field("elements");
            if (display.ValueKind == JsonValueKind.Undefined)
            {
                var contexts = root.Field("display");
                display = contexts.Field(context);
                if (display.ValueKind == JsonValueKind.Undefined && context.EndsWith("_lefthand", StringComparison.Ordinal))
                    display = contexts.Field(context.Replace("_lefthand", "_righthand", StringComparison.Ordinal));
            }
            if (current == model) overrides = root.Field("overrides");
            if (root.Field("textures") is { ValueKind: JsonValueKind.Object } bindings)
                foreach (var pair in bindings.EnumerateObject()) textures.TryAdd(pair.Name, pair.Value);
            if (root.Field("parent").ValueKind == JsonValueKind.Undefined) break;
            current = Id(root.Field("parent").Text());
        }
        if (legacy && overrides.ValueKind != JsonValueKind.Undefined)
        {
            foreach (var candidate in Array(overrides, 256).Reverse())
            {
                var predicate = candidate.Field("predicate");
                if (predicate.ValueKind != JsonValueKind.Object) throw ProjectionViewException.Resource("InvalidItemOverride");
                if (predicate.EnumerateObject().Any(pair => LegacyValue(VanillaNameFromKey(pair.Name), item) < Number(pair.Value))) continue;
                var next = Id(candidate.Field("model").Text());
                if (next == model) break;
                if (!_overrides.Add(model) || _overrides.Contains(next)) throw ProjectionViewException.Resource("ItemOverrideCycle");
                try { Model(next, item, tints, transform, depth + 1); }
                finally { _overrides.Remove(model); }
                return;
            }
        }
        var matrix = transform * Display(display, context);
        if (special is not null || current == "minecraft:builtin/entity")
        {
            Special(special ?? LegacySpecial(item.Id), parameters, item, matrix);
            return;
        }
        if (current == "minecraft:builtin/generated")
        {
            if (!textures.ContainsKey("layer0")) throw ProjectionViewException.Resource("MissingGeneratedLayer0");
            for (var layer = 0; layer < 5 && textures.ContainsKey("layer" + layer); layer++)
            {
                var index = layer;
                view.Attempt($"layer{index}", () =>
                {
                    var sprite = ResolveSprite("#layer" + index, textures);
                    Generated(sprite, matrix, Tint(tints, item, index), model);
                });
            }
            return;
        }
        if (elements.ValueKind == JsonValueKind.Undefined) throw ProjectionViewException.Resource("EmptyItemModel(" + model + ")");
        var builder = new ProjectionSpecialMeshBuilder(matrix);
        foreach (var raw in Array(elements, 1024))
        {
            view.Token.ThrowIfCancellationRequested();
            var definition = raw.Deserialize(ProjectionModelJsonContext.Default.ProjectionElementDefinition);
            if (definition?.Faces is null || definition.Faces.Count == 0 ||
                definition.Faces.Values.Any(face => face is null || string.IsNullOrEmpty(face.Texture) || face.Uv is { Length: not 4 }) ||
                definition.Rotation is { Axis: null } || ProjectionModelResolver.ConvertElement(definition) is not { } element)
                throw ProjectionViewException.Resource("InvalidItemElement");
            var corners = ProjectionModelBaker.CreateCorners(element.From / 16, element.To / 16);
            if (raw.Field("rotation").ValueKind != JsonValueKind.Undefined && (element.Rotation is null || element.Rotation.Axis is not ("x" or "y" or "z")))
                throw ProjectionViewException.Unsupported("ItemElementRotation");
            ProjectionModelBaker.TransformCorners(corners, element.Rotation, Matrix4x4.Identity);
            foreach (var (direction, face) in element.Faces)
            {
                CountQuad();
                var sprite = ResolveSprite(face.Texture, textures);
                var uv = ProjectionModelGeometry.CreateUvMap(face.Uv ?? ProjectionModelGeometry.DefaultFaceUv(element.From, element.To, direction), face.Rotation);
                builder.AddQuadLogical(ProjectionModelGeometry.FaceVertexIndices[direction].Select(index => corners[index]).ToArray(),
                    sprite, uv.Select(point => point * 16).ToArray(), shade: element.Shade,
                    color: face.TintIndex is int tint ? Tint(tints, item, tint) : null);
            }
        }
        view.Add(model, builder.Build());
    }

    private ProjectionMaterialRequest ResolveSprite(string reference, Dictionary<string, JsonElement> textures)
    {
        var blend = false;
        string? atlas = null;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (reference.StartsWith('#'))
        {
            if (!visited.Add(reference) || visited.Count > 32 || !textures.TryGetValue(reference[1..], out var texture))
                throw ProjectionViewException.Resource("ItemTextureReference(" + reference + ")");
            blend |= texture.Field("force_translucent").ValueKind == JsonValueKind.True;
            if (texture.Field("atlas").Text() is { } selectedAtlas) atlas ??= Id(selectedAtlas);
            reference = texture.Text() ?? texture.Field("sprite").Text() ?? throw ProjectionViewException.Resource("InvalidItemSprite");
        }
        var id = Id(reference);
        blend |= view.Resources.ForceTranslucent.Contains(id);
        atlas ??= profile.SplitItemAtlas && id.Split(':')[1].StartsWith("item/", StringComparison.Ordinal) ? "minecraft:items" : "minecraft:blocks";
        return view.Texture(id, 16, 16, blend ? ProjectionMaterialRole.Blend : ProjectionMaterialRole.Cutout, atlas);
    }

    private void CountQuad()
    {
        if (++_quads > MaxQuads) throw ProjectionViewException.Resource("ItemQuadBudget");
    }
}
