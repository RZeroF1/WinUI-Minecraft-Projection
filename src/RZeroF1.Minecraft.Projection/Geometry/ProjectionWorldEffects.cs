using System.Numerics;
using K = RZeroF1.Minecraft.Projection.ProjectionContributionKind;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal readonly record struct ProjectionBeaconSection(int Height, uint Rgb);

internal readonly record struct ProjectionGatewayBeamSample(
    long? AgeTicks, int? CooldownRemainingTicks, int? SpawnHeight, double ReferenceTicks = 0);

internal readonly record struct ProjectionGatewayFaceSample(
    IReadOnlySet<ProjectionFaceDirection> Visible, bool Complete);

internal readonly record struct ProjectionConduitSample(
    bool Active, bool? Hunting, int? TickCount = null, float? ActiveRotationTicks = null, double ReferenceTicks = 0);

internal sealed record ProjectionWorldEffectContext(
    ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>>? Beacon = null,
    ProjectionVisualField<ProjectionGatewayBeamSample>? GatewayBeam = null,
    ProjectionVisualField<ProjectionGatewayFaceSample>? GatewayFaces = null,
    ProjectionVisualField<ProjectionConduitSample>? Conduit = null);

internal enum ProjectionWorldEffectMaterial
{
    BeamCore, BeamGlow, EndPortal, EndGateway
}

internal static partial class ProjectionWorldEffects
{
    internal const string PortalLayersTexture = "minecraft:entity/end_portal";
    internal const string PortalSkyTexture = "minecraft:environment/end_sky";
    private const string BeamTexture = "minecraft:entity/beacon_beam";
    private const string GatewayBeamTexture = "minecraft:entity/end_gateway_beam";
    private static readonly Vector3 Center = new(.5f);

    internal static bool Handles(string? recipe) =>
        recipe is "BeaconRenderer" or "TheEndGatewayRenderer" or "TheEndPortalRenderer" or "ConduitRenderer";

    internal static bool Supports(ProjectionVersionSelection client) => TryProfile(client, out _);

    internal static ProjectionSpecialModelResult Build(ProjectionRenderPlanInput input, ProjectionResourceSet resources,
        ProjectionWorldEffectContext world, double ticks, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Handles(input.Declaration.Recipe)) return new(false, [], new Dictionary<K, ProjectionSpecialExecution>(), new(Vector3.Zero, Vector3.One));
        var result = new EffectResult(resources, token);
        if (!TryProfile(input.Profile.Client, out var profile))
        {
            foreach (var requirement in input.Declaration.Requirements.Where(requirement => requirement.Kind != K.BlockModel))
                result.Record(requirement.Kind, S.Unsupported, "UnauditedWorldEffectClient");
            return result.Finish();
        }

        switch (input.Declaration.Recipe)
        {
            case "BeaconRenderer":
                BuildBeacon(result, world.Beacon, profile);
                break;
            case "TheEndPortalRenderer":
                BuildPortal(result, null, gateway: false, profile);
                break;
            case "TheEndGatewayRenderer":
                BuildPortal(result, world.GatewayFaces, gateway: true, profile);
                BuildGatewayBeam(result, world.GatewayBeam, profile, ticks);
                break;
            case "ConduitRenderer":
                BuildConduit(result, world.Conduit, ticks);
                break;
        }
        return result.Finish();
    }

    private static bool TryProfile(ProjectionVersionSelection client, out EffectProfile profile)
    {
        var version = client.Status switch
        {
            ProjectionVersionStatus.Verified => client.Version?.Id,
            ProjectionVersionStatus.UnknownVersion when client.Embedded is not null => client.RequestedVersion,
            _ => null
        };
        profile = version switch
        {
            "1.16.5" => new(1024, false, false, false, 31),
            "1.17.1" or "1.19.2" or "1.20.6" => new(1024, true, false, false, 31),
            "1.21.4" => new(1024, true, false, false, 32),
            "1.21.5" or "1.21.8" or "1.21.9" or "1.21.11" => new(2048, true, true, false, 32),
            "26.1" or "26.1.2" or "26.2" or "26.3" or
                "26.4-snapshot-6" or "26.4-snapshot-7" => new(2048, true, true, true, 32),
            _ => default
        };
        return profile.BeaconTerminalHeight != 0;
    }

    private readonly record struct EffectProfile(int BeaconTerminalHeight, bool PortalShader, bool DistanceScaledBeacon,
        bool MovedTextures, uint BeamGlowAlpha)
    {
        internal string BeaconBeamTexture => MovedTextures ? "minecraft:entity/beacon/beacon_beam" : BeamTexture;
        internal string GatewayBeamTexture => MovedTextures ? "minecraft:entity/end_portal/end_gateway_beam" : ProjectionWorldEffects.GatewayBeamTexture;
        internal string PortalTexture => MovedTextures ? "minecraft:entity/end_portal/end_portal" : PortalLayersTexture;
    }

    private sealed class EffectResult(ProjectionResourceSet resources, CancellationToken token)
    {
        private readonly List<ProjectionSpecialPrimitive> _primitives = [];
        private readonly Dictionary<K, ProjectionSpecialExecution> _observations = [];

        internal ProjectionResourceSet Resources => resources;
        internal CancellationToken Token => token;
        internal int Count => _primitives.Count;

        internal void Add(IEnumerable<ProjectionSpecialPrimitive> primitives) => _primitives.AddRange(primitives);

        internal void Record(K kind, S state, string reason) => _observations[kind] = new(state, reason);

        internal bool TrySample<T>(K kind, ProjectionVisualField<T>? field, string unknown, out T value)
        {
            value = default!;
            if (field is { Status: ProjectionVisualDataStatus.Known, Value: { } known })
            {
                value = known;
                return true;
            }
            Record(kind, field?.Status == ProjectionVisualDataStatus.Invalid ? S.InvalidData : S.UnknownData, field?.Evidence ?? unknown);
            return false;
        }

        internal string? TextureFailure(string id)
        {
            token.ThrowIfCancellationRequested();
            try { return resources.LoadTexture(id).Failure is { } failure ? $"{failure}: {id}" : null; }
            catch (InvalidDataException exception) { return $"{exception.Message}: {id}"; }
        }

        internal ProjectionSpecialModelResult Finish()
        {
            if (_primitives.Count == 0) return new(false, [], _observations, new(Vector3.Zero, Vector3.One));
            var minimum = _primitives[0].Bounds.Minimum;
            var maximum = _primitives[0].Bounds.Maximum;
            foreach (var primitive in _primitives)
            {
                minimum = Vector3.Min(minimum, primitive.Bounds.Minimum);
                maximum = Vector3.Max(maximum, primitive.Bounds.Maximum);
            }
            return new(true, _primitives, _observations, new(minimum, maximum));
        }
    }

    private static ProjectionMaterialRequest EffectMaterial(string texture, ProjectionWorldEffectMaterial material)
    {
        var role = material == ProjectionWorldEffectMaterial.BeamGlow ? ProjectionMaterialRole.Blend : ProjectionMaterialRole.Opaque;
        return ProjectionGeometryBuilder.Material(texture, role, 1, 1, material.ToString()) with { WorldEffect = material };
    }

    private static Matrix4x4 AroundCenter(Matrix4x4 transform) =>
        Matrix4x4.CreateTranslation(-Center) * transform * Matrix4x4.CreateTranslation(Center);

    private static double Period(double ticks, double period)
    {
        var remainder = ticks % period;
        return remainder < 0 ? remainder + period : remainder;
    }
}
