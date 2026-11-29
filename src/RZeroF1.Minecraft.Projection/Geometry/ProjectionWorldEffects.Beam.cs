using System.Numerics;
using K = RZeroF1.Minecraft.Projection.ProjectionContributionKind;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal static partial class ProjectionWorldEffects
{
    private const int BeamSectionBudget = 2048;
    private const int BeamHeightBudget = 16384;

    private static void BuildBeacon(EffectResult result, ProjectionVisualField<IReadOnlyList<ProjectionBeaconSection>>? field,
        EffectProfile profile)
    {
        if (!result.TrySample(K.Beam, field, "BeaconSectionsUnavailable", out var sections)) return;
        if (sections.Count == 0)
        {
            result.Record(K.Beam, S.KnownEmpty, "BeaconBeamAbsent");
            return;
        }
        var scannedHeight = 0L;
        if (sections.Count > BeamSectionBudget ||
            sections.Any(section => section.Height <= 0 || section.Rgb > 0xffffff ||
                (scannedHeight += section.Height) > BeamHeightBudget - profile.BeaconTerminalHeight))
        {
            result.Record(K.Beam, S.InvalidData, "InvalidOrOversizeBeaconSections");
            return;
        }
        var texture = profile.BeaconBeamTexture;
        if (result.TextureFailure(texture) is { } failure)
        {
            result.Record(K.Beam, S.ResourceFailure, failure);
            return;
        }
        var offset = 0;
        for (var index = 0; index < sections.Count; index++)
        {
            result.Token.ThrowIfCancellationRequested();
            var section = sections[index];
            var height = index == sections.Count - 1 ? profile.BeaconTerminalHeight : section.Height;
            AddBeam(result, texture, section.Rgb, offset, height, .2f, .25f, profile.BeamGlowAlpha,
                distanceScaled: profile.DistanceScaledBeacon);
            offset += section.Height;
        }
        result.Record(K.Beam, S.StaticLimited, profile.DistanceScaledBeacon
            ? "CapturedBeaconSections; HorizontalCameraScalingWithReferenceRadiusFallback; VanillaBeamUvAndRotation"
            : "CapturedBeaconSections; VanillaBeamUvAndRotation");
    }

    private static void BuildGatewayBeam(EffectResult result, ProjectionVisualField<ProjectionGatewayBeamSample>? field,
        EffectProfile profile, double ticks)
    {
        if (!result.TrySample(K.Beam, field, "GatewayAgeAndCooldownUnavailable", out var sample)) return;
        if (sample.AgeTicks is < 0 || sample.CooldownRemainingTicks is < 0 or > 40 ||
            sample.SpawnHeight is < -BeamHeightBudget or > BeamHeightBudget ||
            !double.IsFinite(sample.ReferenceTicks) || !double.IsFinite(ticks))
        {
            result.Record(K.Beam, S.InvalidData, "InvalidGatewayClockOrDimension");
            return;
        }
        if (sample.AgeTicks is not { } age)
        {
            result.Record(K.Beam, S.UnknownData, "GatewaySpawnAgeUnavailable");
            return;
        }
        var spawn = age < 200;
        var spawnHeight = profile.PortalShader ? sample.SpawnHeight : 256;
        if (spawn ? spawnHeight is not > 0 : sample.CooldownRemainingTicks is null)
        {
            result.Record(K.Beam, S.UnknownData, spawn ? "GatewaySpawnDimensionHeightUnavailable" : "GatewayCooldownUnavailable");
            return;
        }
        var remaining = spawn ? 200 - (int)age : sample.CooldownRemainingTicks!.Value;
        if (remaining == 0)
        {
            result.Record(K.Beam, ticks == sample.ReferenceTicks ? S.KnownEmpty : S.UnknownData,
                "NoGatewayBeamAtCapturedTick");
            return;
        }
        var texture = profile.GatewayBeamTexture;
        if (result.TextureFailure(texture) is { } failure)
        {
            result.Record(K.Beam, S.ResourceFailure, failure);
            return;
        }
        var rgb = spawn ? 0xc74ebdu : 0x8932b8u;
        var maximumHalfHeight = spawn ? spawnHeight!.Value : 50;
        var duration = spawn ? 200 : 40;
        if (profile.PortalShader)
            AddBeam(result, texture, rgb, -maximumHalfHeight, 2 * maximumHalfHeight, .15f, .175f, profile.BeamGlowAlpha, Pulse);
        else
        {
            AddBeam(result, texture, rgb, 0, maximumHalfHeight, .15f, .175f, profile.BeamGlowAlpha, Pulse);
            AddBeam(result, texture, rgb, 0, -maximumHalfHeight, .15f, .175f, profile.BeamGlowAlpha, Pulse);
        }
        var elapsed = ticks - sample.ReferenceTicks;
        result.Record(K.Beam, elapsed < 0 || elapsed > remaining ? S.UnknownData :
            Pulse(ticks).HeightScale == 0 ? S.KnownEmpty : S.StaticLimited,
            spawn ? "CapturedGatewaySpawnPhase; NoLaterEventInferred" : "CapturedGatewayCooldownPhase; NoLaterEventInferred");

        BeamPulse Pulse(double time)
        {
            var elapsedTicks = time - sample.ReferenceTicks;
            if (!(elapsedTicks >= 0 && elapsedTicks < remaining)) return default;
            var tickDelta = (float)elapsedTicks;
            var progress = spawn ? ((float)age + tickDelta) / duration : 1 - (remaining - tickDelta) / duration;
            var intensity = VanillaSine(progress * MathF.PI);
            var height = (float)Math.Floor((double)intensity * maximumHalfHeight) / maximumHalfHeight;
            return new(height, height * intensity);
        }
    }

    private static float VanillaSine(float radians)
    {
        const int size = 65_536;
        var index = (int)Math.Clamp((double)(radians * 10_430.378f), int.MinValue, int.MaxValue) & (size - 1);
        return (float)Math.Sin(index * Math.PI * 2 / size);
    }

    private readonly record struct BeamPulse(float HeightScale, float TextureScale);

    private static void AddBeam(EffectResult result, string texture, uint rgb, int offset, int height,
        float coreRadius, float glowRadius, uint glowAlpha, Func<double, BeamPulse>? pulse = null, bool distanceScaled = false)
    {
        Vector2[] core = [new(0, coreRadius), new(coreRadius, 0), new(0, -coreRadius), new(-coreRadius, 0)];
        Vector2[] glow = [new(-glowRadius, -glowRadius), new(glowRadius, -glowRadius),
            new(glowRadius, glowRadius), new(-glowRadius, glowRadius)];
        AddShell(core, coreRadius, true, 0xff);
        AddShell(glow, glowRadius, false, glowAlpha);

        void AddShell(Vector2[] ring, float radius, bool rotating, uint alpha)
        {
            var material = EffectMaterial(texture, rotating ? ProjectionWorldEffectMaterial.BeamCore : ProjectionWorldEffectMaterial.BeamGlow);
            var builder = new ProjectionSpecialMeshBuilder(Matrix4x4.Identity);
            var vertical = height * (rotating ? .5f / radius : 1);
            var color = alpha << 24 | (rgb & 0xff) << 16 | (rgb & 0xff00) | (rgb >> 16);
            var far = offset + height;
            for (var side = 0; side < ring.Length; side++)
            {
                var start = ring[side];
                var end = ring[(side + 1) % ring.Length];
                builder.AddQuadLogical([Point(end, far), Point(start, far), Point(start, offset), Point(end, offset)],
                    material, [new(0, vertical - 1), new(1, vertical - 1), new(1, -1), new(0, -1)], color: color);
            }
            var bounds = new ProjectionContributionBounds(new(.5f - radius, Math.Min(offset, far), .5f - radius),
                new(.5f + radius, Math.Max(offset, far), .5f + radius));
            result.Add(builder.Build().Select(primitive => primitive with { Motion = Motion, Bounds = bounds }));

            ProjectionPartFrame Motion(in ProjectionAnimationSample sample)
            {
                var state = pulse?.Invoke(sample.Ticks) ?? new BeamPulse(1, 1);
                if (state.HeightScale <= 0)
                    return new(Matrix4x4.CreateScale(1, 0, 1), Vector2.Zero) { UvScale = new(1, 0) };
                var time = (float)Period(sample.Ticks, 40);
                var angle = (time * 2.25f - 45) * (MathF.PI / 180);
                var direction = height > 0 ? -time : time;
                var scroll = direction * .2f - MathF.Floor(direction * .1f);
                scroll -= MathF.Floor(scroll);
                var radiusScale = distanceScaled ? BeaconRadiusScale(sample.CameraLocalPosition) : 1;
                var scale = Matrix4x4.CreateScale(radiusScale, 1, radiusScale);
                var rotation = rotating ? Matrix4x4.CreateRotationY(angle) : Matrix4x4.Identity;
                var transform = Matrix4x4.CreateScale(1, state.HeightScale, 1) * AroundCenter(scale * rotation);
                var vScale = state.TextureScale / (rotating ? radiusScale : 1);
                return new(transform, new(0, scroll + (vScale - 1)))
                {
                    UvScale = new(1, vScale)
                };
            }
        }

        static Vector3 Point(Vector2 point, float y) => new(point.X + .5f, y, point.Y + .5f);
    }

    private static float BeaconRadiusScale(Vector3? localCamera)
    {
        if (localCamera is not { } camera || !float.IsFinite(camera.X) || !float.IsFinite(camera.Z)) return 1;
        var dx = (double)camera.X - .5;
        var dz = (double)camera.Z - .5;
        var distance = (float)Math.Sqrt(dx * dx + dz * dz);
        return float.IsFinite(distance) ? MathF.Max(1, distance / 96) : 1;
    }
}
