using System.Globalization;
using K = RZeroF1.Minecraft.Projection.ProjectionContributionKind;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal sealed partial class ProjectionModelBaker
{
    private static readonly ProjectionContributionRequirement LegacyBlockRequirement =
        new(K.BlockModel, ProjectionContributionRole.OrdinaryModel, ProjectionCapabilityDependency.BlockState);
    private static readonly ProjectionVisualState LegacyVisual = ProjectionVisualStateAdapter.Adapt(
        new ProjectionState("air"), null, null, default);

    private ProjectionDocument? _legacyDocument;
    private LegacyAdapter? _legacyAdapter;

    private bool TryPrepareLegacy(ProjectionDocument document, ProjectionBlock block, ProjectionState state,
        CancellationToken token)
    {
        if (!LegacyAdapter.IsLegacy(document))
        {
            _legacyAdapter = null;
            _legacyDocument = null;
            return false;
        }
        if (_legacyAdapter is null || !ReferenceEquals(_legacyDocument, document))
        {
            _legacyAdapter = new(document, _resources.LegacyProfileForSelectedClient, token);
            _legacyDocument = document;
        }

        var recipe = _legacyAdapter.Describe(state, block.Position, token);
        var status = recipe.Status;
        var detail = recipe.Detail;
        var opaque = recipe.Opaque;
        var renderType = recipe.RenderType?.ToString(CultureInfo.InvariantCulture);
        var recipeName = renderType is null ? "LegacyNumeric" : "LegacyRenderType" + renderType;
        string? failedTexture = null;
        foreach (var texture in recipe.Elements.SelectMany(element => element.Faces.Values.Select(face => face.Texture))
            .Concat(recipe.Primitives.Select(part => part.Material.TextureId)).Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var image = _resources.LoadTexture(texture);
            opaque &= !(image.HasTransparency || _renderOptions.EnableAnimation && image.AnimationHasTransparency);
            if (image.Failure is null)
                continue;
            status = S.ResourceFailure;
            detail = image.Failure;
            failedTexture = texture;
            break;
        }

        _resolved[block.Position] = [];
        if (status == S.StaticLimited)
        {
            if (recipe.Elements.Count > 0)
                _resolved[block.Position] = [(new(recipeName, 0, 0, false), new()
                {
                    Name = recipeName, Elements = recipe.Elements, Textures = new Dictionary<string, string>()
                })];
            if (opaque)
                _opaqueFullCubes.Add(block.Position);
            if (recipe.Primitives.Count > 0)
            {
                _specialOutputBytes = checked(_specialOutputBytes +
                    recipe.Primitives.Sum(part => part.Vertices.LongLength * 36 + part.Indices.LongLength * 4));
                if (_specialOutputBytes > MaxSpecialGeometryBytes)
                    throw new InvalidDataException("SpecialGeometryBudgetExceeded");
                _specialModels[block.Position] = new(true, recipe.Primitives,
                    new Dictionary<K, ProjectionSpecialExecution>(), recipe.LocalBounds);
            }
        }
        else
            Diagnose(block, state, detail, recipeName, failedTexture);

        var declaration = new ProjectionCapabilityDeclaration(
            _legacyAdapter.Profile is null ? ProjectionDeclarationStatus.UnknownVersion :
                renderType is null ? ProjectionDeclarationStatus.UnknownRenderPath : ProjectionDeclarationStatus.Known,
            _legacyAdapter.Profile?.Version ?? _profile.Client.RequestedVersion, null, recipeName, null, [LegacyBlockRequirement]);
        var input = new ProjectionRenderPlanInput(block, state, document.Identity, _profile, declaration, LegacyVisual, null, false);
        CompletePlan(input, new(status == S.StaticLimited, null,
            Bounds: WorldBounds(status == S.StaticLimited ? recipe.LocalBounds : default, block.Position),
            SpecialContributions: new Dictionary<K, ProjectionSpecialExecution> { [K.BlockModel] = new(status, detail) },
            UsesPlaceholder: false));
        return true;
    }

    private bool IsLegacySharedTransparentFace(ProjectionDocument document, ProjectionState state,
        ProjectionPosition neighbor, ProjectionBlock next) =>
        _legacyAdapter?.Profile is not null && LegacyAdapter.IsLegacy(document) &&
        LegacyBlockValue.TryRead(state, out var value) && value is { Id: 20, Metadata: 0 } or { Id: 95 } &&
        _resolved.GetValueOrDefault(neighbor) is { Length: > 0 } &&
        LegacyBlockValue.TryRead(document.Palette[next.StateIndex], out var adjacent) && adjacent == value;
}
