using System.Numerics;
using K = RZeroF1.Minecraft.Projection.ProjectionContributionKind;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal static partial class ProjectionWorldEffects
{
    private const string ConduitTexturePrefix = "minecraft:entity/conduit/";
    private static readonly Vector3 CageAxis = Vector3.Normalize(new(.5f, 1, .5f));

    private static void BuildConduit(EffectResult result, ProjectionVisualField<ProjectionConduitSample>? field, double ticks)
    {
        if (!result.TrySample(K.SpecialModel, field, "ConduitActivationUnavailable", out var conduit))
        {
            result.Record(K.WorldEffect, field?.Status == ProjectionVisualDataStatus.Invalid ? S.InvalidData : S.UnknownData,
                field?.Evidence ?? "ConduitActivationUnavailable");
            result.Record(K.Animation, S.UnknownData, "ConduitActivationUnavailable");
            return;
        }
        if (conduit.TickCount is < 0 || !double.IsFinite(conduit.ReferenceTicks) || !double.IsFinite(ticks) ||
            conduit.ActiveRotationTicks is { } rotation && (!float.IsFinite(rotation) || rotation < 0))
        {
            result.Record(K.SpecialModel, S.InvalidData, "InvalidConduitTimeSample");
            result.Record(K.WorldEffect, S.InvalidData, "InvalidConduitTimeSample");
            result.Record(K.Animation, S.InvalidData, "InvalidConduitTimeSample");
            return;
        }

        if (!conduit.Active)
        {
            var failure = AddCuboid("base", new(.1875f), 32, 16, Shell, new(.27f), new(.73f));
            result.Record(K.SpecialModel, failure is null ? S.StaticLimited : S.ResourceFailure, failure ?? "InactiveConduitShell");
            result.Record(K.WorldEffect, S.KnownEmpty, "ConduitConfirmedInactive");
            result.Record(K.Animation, S.StaticLimited, conduit.ActiveRotationTicks is null
                ? "InactiveConduitCanonicalRotation" : "InactiveConduitCapturedRotation");
            return;
        }

        var first = result.Count;
        var cageFailure = AddCuboid("cage", new(.25f), 32, 16, Cage, new(.06f, -.14f, .06f), new(.94f, 1.14f, .94f));
        result.Record(K.SpecialModel, cageFailure is null ? S.StaticLimited : S.ResourceFailure, cageFailure ?? "ActiveConduitCage");
        var afterCage = result.Count;
        var failures = new List<string>();
        AddWind("wind", vertical: false);
        AddWind("wind_vertical", vertical: true);
        if (conduit.Hunting is { } hunting)
        {
            var eye = AddCuboid(hunting ? "open_eye" : "closed_eye", new(4.01f / 16, 4.01f / 16, .01f / 16),
                16, 16, Eye, new(.26f, .06f, .26f), new(.74f, .94f, .74f), new(8, 8, 0));
            if (eye is not null) failures.Add(eye);
        }
        else failures.Add("ConduitHuntingStateUnavailable");
        var visibleEffects = result.Count > afterCage;
        var worldState = failures.Count == 0 ? S.StaticLimited : visibleEffects ? S.Partial :
            conduit.Hunting is null && failures.Count == 1 ? S.UnknownData : S.ResourceFailure;
        result.Record(K.WorldEffect, worldState, failures.Count == 0 ? "ConduitWindAndBillboardEye" : string.Join(", ", failures));
        var localClock = conduit.TickCount is null || conduit.ActiveRotationTicks is null ? "PreviewClock" : "CapturedClock";
        result.Record(K.Animation, result.Count > first ? S.StaticLimited : S.ResourceFailure,
            result.Count > first ? localClock + "; ConduitLocalPoseAndWindFrames" : "NoConduitGeometry");

        double LocalTicks(double time) => Math.Max(0, (conduit.TickCount ?? 0) + time - conduit.ReferenceTicks);
        double RotationTicks(double time) => Math.Max(0, (conduit.ActiveRotationTicks ?? 0) + time - conduit.ReferenceTicks);

        ProjectionPartFrame Shell(in ProjectionAnimationSample _) =>
            new(AroundCenter(Matrix4x4.CreateRotationY(-(conduit.ActiveRotationTicks ?? 0) * .0375f * (MathF.PI / 180))), Vector2.Zero);

        ProjectionPartFrame Cage(in ProjectionAnimationSample sample) =>
            new(AroundCenter(Matrix4x4.CreateFromAxisAngle(CageAxis, (float)Period(-RotationTicks(sample.Ticks) * .0375, Math.Tau))) *
                Matrix4x4.CreateTranslation(0, Bob(sample.Ticks), 0), Vector2.Zero);

        ProjectionPartFrame Eye(in ProjectionAnimationSample sample) =>
            new(AroundCenter(Matrix4x4.CreateScale(2f / 3) * Billboard(sample.CameraDirection)) *
                Matrix4x4.CreateTranslation(0, Bob(sample.Ticks), 0), Vector2.Zero);

        float Bob(double time)
        {
            var bob = VanillaSine((float)LocalTicks(time) * .1f) * .5f + .5f;
            return -.2f + (bob * bob + bob) * .2f;
        }

        string? AddCuboid(string name, Vector3 halfSize, int width, int height, ProjectionPrimitiveMotion motion,
            Vector3 min, Vector3 max, Vector3? uvSize = null)
        {
            var resolved = ConduitSprite(result, name, width, height);
            if (resolved.Image.Failure is { } failure) return $"{name}: {failure}";
            var builder = new ProjectionSpecialMeshBuilder(Matrix4x4.Identity);
            builder.AddCuboid(Center - halfSize, Center + halfSize, ConduitMaterial(resolved), Vector2.Zero, uvSize);
            result.Add(builder.Build().Select(primitive => primitive with { Bounds = new(min, max), Motion = motion }));
            return null;
        }

        void AddWind(string name, bool vertical)
        {
            var sprite = ConduitSprite(result, name, 64, 32);
            if (sprite.Image.Failure is { } failure)
            {
                failures.Add($"{name}: {failure}");
                return;
            }
            var builder = new ProjectionSpecialMeshBuilder(Matrix4x4.Identity);
            builder.AddCuboid(Vector3.Zero, Vector3.One, ConduitMaterial(sprite), Vector2.Zero);
            var wind = builder.Build();
            result.Add(wind.Select(primitive => primitive with { Bounds = new(Vector3.Zero, Vector3.One), Motion = OuterWind }));
            result.Add(wind.Select(primitive => primitive with { Bounds = new(Vector3.Zero, Vector3.One), Motion = InnerWind }));

            ProjectionPartFrame OuterWind(in ProjectionAnimationSample sample)
            {
                var phase = (int)(Period(LocalTicks(sample.Ticks), 198) / 66);
                var transform = (phase == 1) != vertical ? Matrix4x4.CreateScale(0) : phase switch
                {
                    1 => Matrix4x4.CreateRotationX(MathF.PI / 2),
                    2 => Matrix4x4.CreateRotationZ(MathF.PI / 2),
                    _ => Matrix4x4.Identity
                };
                return new(AroundCenter(transform), Vector2.Zero);
            }

            ProjectionPartFrame InnerWind(in ProjectionAnimationSample sample)
            {
                var phase = (int)(Period(LocalTicks(sample.Ticks), 198) / 66);
                var transform = ((phase == 1) != vertical ? Matrix4x4.CreateScale(0) : Matrix4x4.CreateScale(.875f)) *
                    Matrix4x4.CreateRotationX(MathF.PI) * Matrix4x4.CreateRotationZ(MathF.PI);
                return new(AroundCenter(transform), Vector2.Zero);
            }
        }
    }

    private static ProjectionSprite ConduitSprite(EffectResult result, string name, int width, int height)
    {
        var id = ConduitTexturePrefix + name;
        try { return result.Resources.Sprites.Resolve("minecraft:blocks", id, width, height, ProjectionMaterialRole.Cutout, result.Token); }
        catch (InvalidDataException exception)
        {
            return new(id, id, width, height, 0, 0, 1, 1,
                new(ProjectionTextureLoader.MissingPng, false, exception.Message), exception.Message);
        }
    }

    private static ProjectionMaterialRequest ConduitMaterial(ProjectionSprite sprite) =>
        ProjectionGeometryBuilder.Material(sprite.TextureId, ProjectionMaterialRole.Cutout,
            sprite.LogicalWidth, sprite.LogicalHeight, sprite.Evidence, sprite.U0, sprite.V0, sprite.U1, sprite.V1);

    private static Matrix4x4 Billboard(Vector3 forward)
    {
        if (!float.IsFinite(forward.LengthSquared()) || forward.LengthSquared() < 1e-8f) return Matrix4x4.Identity;
        forward = Vector3.Normalize(forward);
        var right = Vector3.Cross(Vector3.UnitY, forward);
        right = right.LengthSquared() < 1e-8f ? Vector3.UnitX : Vector3.Normalize(right);
        var up = Vector3.Cross(forward, right);
        return new(-right.X, -right.Y, -right.Z, 0, -up.X, -up.Y, -up.Z, 0,
            forward.X, forward.Y, forward.Z, 0, 0, 0, 0, 1);
    }
}
