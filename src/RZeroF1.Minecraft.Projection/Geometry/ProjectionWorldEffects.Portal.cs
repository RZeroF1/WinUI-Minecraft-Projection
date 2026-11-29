using System.Numerics;
using D = RZeroF1.Minecraft.Projection.ProjectionFaceDirection;
using K = RZeroF1.Minecraft.Projection.ProjectionContributionKind;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal static partial class ProjectionWorldEffects
{
    private static readonly IReadOnlySet<D> EndPortalFaces = new HashSet<D> { D.Down, D.Up };

    private static void BuildPortal(EffectResult result, ProjectionVisualField<ProjectionGatewayFaceSample>? field,
        bool gateway, EffectProfile profile)
    {
        if (!profile.PortalShader)
        {
            result.Record(K.PortalSurface, S.Unsupported, "LegacyEndPortalMultitexturePasses");
            result.Record(K.Animation, S.Unsupported, "LegacyEndPortalMultitexturePasses");
            return;
        }
        var faces = new ProjectionGatewayFaceSample(EndPortalFaces, true);
        if (gateway && !result.TrySample(K.PortalSurface, field, "GatewayFaceVisibilityUnavailable", out faces))
        {
            result.Record(K.Animation, S.UnknownData, "GatewayFaceVisibilityUnavailable");
            return;
        }
        if (faces.Visible is null || faces.Visible.Any(face => !Enum.IsDefined(face)))
        {
            result.Record(K.PortalSurface, S.InvalidData, "InvalidGatewayFaces");
            result.Record(K.Animation, S.InvalidData, "InvalidGatewayFaces");
            return;
        }
        if (faces.Visible.Count == 0)
        {
            result.Record(K.PortalSurface, faces.Complete ? S.KnownEmpty : S.UnknownData,
                faces.Complete ? "GatewayAllFacesOccluded" : "GatewayNoConfirmedVisibleFace");
            result.Record(K.Animation, faces.Complete ? S.StaticLimited : S.UnknownData, "NoVisiblePortalSurfaceAtSample");
            return;
        }
        if ((result.TextureFailure(PortalSkyTexture) ?? result.TextureFailure(profile.PortalTexture)) is { } failure)
        {
            result.Record(K.PortalSurface, S.ResourceFailure, failure);
            result.Record(K.Animation, S.ResourceFailure, failure);
            return;
        }

        var material = EffectMaterial(profile.PortalTexture, gateway ? ProjectionWorldEffectMaterial.EndGateway : ProjectionWorldEffectMaterial.EndPortal);
        var builder = new ProjectionSpecialMeshBuilder(Matrix4x4.Identity);
        var bottom = gateway ? 0 : .375f;
        var top = gateway ? 1 : .75f;
        builder.AddCuboid(new(0, bottom, 0), new(1, top, 1), material, Vector2.Zero, Vector3.Zero, faces: faces.Visible);
        result.Add(builder.Build());
        result.Record(K.PortalSurface, faces.Complete ? S.StaticLimited : S.Partial,
            faces.Complete ? "ProjectiveTwoTexturePortal; CapturedVisibleFaces" : "ProjectiveTwoTexturePortal; UnavailableNeighborFacesOmitted");
        result.Record(K.Animation, S.StaticLimited, "ProjectiveLayerTimeFromRenderer");
    }
}
