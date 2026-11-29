using System.Numerics;
using System.Text.Json;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal sealed partial class ProjectionModelBaker
{
    private enum PistonPipeline { Unsupported, LegacyOpenGl, EarlyStationaryBase, StationaryBase, MovingSubmission }

    private ProjectionWorldView CreateWorldView(ProjectionDocument document,
        IReadOnlyDictionary<ProjectionPosition, ProjectionBlock> blockMap) =>
        new(document, blockMap, _renderOptions.WorldContext);

    internal static bool SupportsMovedBlock(ProjectionVersionSelection client) =>
        MovingBlockPipeline(client) != PistonPipeline.Unsupported;

    private static PistonPipeline MovingBlockPipeline(ProjectionVersionSelection client)
    {
        if (client.Status == ProjectionVersionStatus.Verified)
            return client.Version?.Id switch
            {
                "1.13" or "1.13.2" or "1.14.4" => PistonPipeline.LegacyOpenGl,
                "1.15.2" => PistonPipeline.EarlyStationaryBase,
                "1.16.5" or "1.17.1" or "1.18.2" or "1.19.2" or "1.19.4" or
                "1.20.6" or "1.21.1" or "1.21.3" or "1.21.4" or "1.21.5" => PistonPipeline.StationaryBase,
                "1.21.11" or "26.1" or "26.1.2" or "26.2" or "26.3" or "26.4-snapshot-6" => PistonPipeline.MovingSubmission,
                _ => PistonPipeline.Unsupported
            };
        if (client.Status == ProjectionVersionStatus.UnknownVersion && client.Embedded is not null)
            return client.RequestedVersion switch
            {
                "1.20.1" or "1.21.6" or "1.21.7" or "1.21.8" => PistonPipeline.StationaryBase,
                "1.21.9" or "1.21.10" => PistonPipeline.MovingSubmission,
                _ => PistonPipeline.Unsupported
            };
        return PistonPipeline.Unsupported;
    }

    private static bool IsMovingPiston(ProjectionState state) =>
        state.Name is "minecraft:moving_piston" or "minecraft:piston_extension";

    private void AddPistonSliceBoundary(ProjectionDocument document, ProjectionBlock block, ProjectionState state,
        ProjectionWorldView world, ProjectionFaceDirection direction, CancellationToken cancellationToken)
    {
        if (!IsMovingPiston(state) ||
            MovingBlockPipeline(_profile.Client) is PistonPipeline.Unsupported or PistonPipeline.MovingSubmission ||
            !HasFullPistonOccluder(world, block.Position, direction))
            return;

        var input = ProjectionRenderPlanResolver.Describe(document, block, state, _profile, cancellationToken);
        if (input.Declaration.Recipe == "PistonHeadRenderer" &&
            TryBuildMovedBlock(document, input, world, cancellationToken, direction) is { HasGeometry: true } face)
            AddSpecial(block, face, document.ScenePosition(block.Position), cancellationToken, state.Key);
    }

    private ProjectionSpecialModelResult? TryBuildMovedBlock(ProjectionDocument document, ProjectionRenderPlanInput input,
        ProjectionWorldView world, CancellationToken cancellationToken, ProjectionFaceDirection? boundaryDirection = null)
    {
        if (!IsMovingPiston(input.State))
            return null;

        var view = new ProjectionEmbeddedView(_resources, cancellationToken);
        view.Attempt("moved-block", () =>
        {
            if (input.DataIssue is { } issue)
                throw new ProjectionViewException(S.InvalidData, issue);
            var pipeline = MovingBlockPipeline(input.Profile.Client);
            if (pipeline == PistonPipeline.Unsupported)
                throw ProjectionViewException.Unsupported("UnverifiedMovingPistonClient");
            document.BlockEntities.TryGet(input.Block, out var payload);
            var snapshot = ProjectionPistonSnapshot.Read(payload, document.DataVersion,
                world.GetMovingPistonProgress(input.Block.Position), cancellationToken);
            var movedState = snapshot.MovedState;
            var early = pipeline is PistonPipeline.LegacyOpenGl or PistonPipeline.EarlyStationaryBase;
            if (movedState.IsAir || early && snapshot.Progress == 1f ||
                boundaryDirection.HasValue && (!snapshot.Source || snapshot.Extending || movedState.Name == "minecraft:piston_head"))
                return;
            if (movedState.Name is "minecraft:water" or "minecraft:lava" or "minecraft:moving_piston" or "minecraft:piston_extension" ||
                IsInvisible(movedState))
                throw ProjectionViewException.Unsupported($"MovedBlockHasNoOrdinaryModel({movedState.Name})");

            var facing = FaceStep(snapshot.Direction);
            var movement = snapshot.Extending ? facing : -facing;
            var seedPosition = OffsetPistonPosition(input.Block.Position, -movement);
            var offset = facing * (snapshot.Extending ? snapshot.Progress - 1f : 1f - snapshot.Progress);
            var doubleSided = pipeline == PistonPipeline.LegacyOpenGl;
            if (movedState.Name == "minecraft:piston_head")
            {
                _ = PistonModelFacing(movedState);
                if (movedState.Properties.GetValueOrDefault("type") is not ("normal" or "sticky"))
                    throw ProjectionPistonSnapshot.Invalid("blockState.Properties.type");
                AddPistonPart(view, "moving-head", WithPistonProperty(movedState, "short", early || snapshot.Progress <= .5f),
                    seedPosition, offset, doubleSided);
                return;
            }
            if (snapshot.Source && !snapshot.Extending)
            {
                if (movedState.Name is not ("minecraft:piston" or "minecraft:sticky_piston"))
                    throw ProjectionPistonSnapshot.Invalid("blockState.Name");
                var modelFacing = PistonModelFacing(movedState);
                if (!boundaryDirection.HasValue)
                {
                    var headState = new ProjectionState("minecraft:piston_head", new Dictionary<string, string>
                    {
                        ["facing"] = modelFacing,
                        ["type"] = movedState.Name == "minecraft:sticky_piston" ? "sticky" : "normal",
                        ["short"] = snapshot.Progress >= .5f ? "true" : "false"
                    });
                    AddPistonPart(view, "moving-head", headState, seedPosition, offset, doubleSided);
                }
                AddPistonPart(view, "stationary-base", WithPistonProperty(movedState, "extended", true),
                    input.Block.Position, Vector3.Zero, doubleSided,
                    pipeline == PistonPipeline.MovingSubmission ? null : world, boundaryDirection);
                return;
            }
            AddPistonPart(view, "moving-model", movedState, seedPosition, offset, doubleSided);
        });
        return view.Finish(ProjectionContributionKind.MovedBlock,
            "PistonHeadRenderer: captured or saved progress, ordinary-model lighting and weighted-selection approximation");
    }

    private void AddPistonPart(ProjectionEmbeddedView view, string part, ProjectionState state,
        ProjectionPosition seedPosition, Vector3 offset, bool doubleSided,
        ProjectionWorldView? cullingWorld = null, ProjectionFaceDirection? boundaryDirection = null)
    {
        view.Attempt(part, () =>
        {
            try
            {
                view.Add(part, BakePistonPart(state, seedPosition, offset, doubleSided, cullingWorld, boundaryDirection, view.Token));
            }
            catch (KeyNotFoundException)
            {
                throw ProjectionViewException.Resource($"MissingMovedBlockModelOrParent({state.Name})");
            }
            catch (InvalidOperationException)
            {
                throw ProjectionViewException.Resource($"InvalidMovedBlockModel({state.Name})");
            }
        });
    }

    private IReadOnlyList<ProjectionSpecialPrimitive> BakePistonPart(ProjectionState state,
        ProjectionPosition seedPosition, Vector3 offset, bool doubleSided, ProjectionWorldView? cullingWorld,
        ProjectionFaceDirection? boundaryDirection, CancellationToken cancellationToken)
    {
        var json = ReadBlockstate(state.Name);
        if (json is not { ValueKind: JsonValueKind.Object } root)
            throw ProjectionViewException.Resource(_blockstateFailures.GetValueOrDefault(state.Name, "InvalidMovedBlockstate"));
        var output = new ProjectionSpecialMeshBuilder(Matrix4x4.CreateTranslation(offset));
        var faceCount = 0;
        var emittedFaces = 0;
        foreach (var placement in ProjectionStateSelection.Select(root, state.Properties, StableSeed(seedPosition)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var model = _resolver.Resolve(placement.Model);
            if (model.Elements.Count == 0)
                throw ProjectionViewException.Unsupported($"MovedBlockHasNoOrdinaryModel({state.Name})");
            var stateRotation =
                Matrix4x4.CreateRotationX(-placement.RotationX * MathF.PI / 180f) *
                Matrix4x4.CreateRotationY(-placement.RotationY * MathF.PI / 180f);
            foreach (var element in model.Elements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var corners = CreateCorners(element.From / 16f, element.To / 16f);
                TransformCorners(corners, element.Rotation, stateRotation);
                foreach (var (direction, face) in element.Faces)
                {
                    if (++faceCount > (doubleSided ? 16_384 : 32_768))
                        throw ProjectionViewException.Resource("MovedBlockFaceBudgetExceeded");
                    if (cullingWorld is not null)
                    {
                        ProjectionFaceDirection? cullDirection = ProjectionModelGeometry.TryParseFaceDirection(face.CullFace ?? "", out var cull)
                            ? RotateDirection(cull, stateRotation) : null;
                        if (boundaryDirection is { } boundary
                            ? cullDirection != boundary
                            : cullDirection is { } rotated && HasFullPistonOccluder(cullingWorld, seedPosition, rotated))
                            continue;
                    }
                    var positions = ProjectionModelGeometry.FaceVertexIndices[direction].Select(index => corners[index]).ToArray();
                    var cross = Vector3.Cross(positions[1] - positions[0], positions[2] - positions[0]);
                    if (!float.IsFinite(cross.LengthSquared()) || cross.LengthSquared() < 1e-12f)
                        continue;
                    var texture = ResolveTexture(model, face.Texture);
                    if (texture == "__missing__")
                        throw ProjectionViewException.Resource("UnresolvedMovedBlockTextureReference");
                    if (_resources.LoadTexture(texture).Failure is { } failure)
                        throw ProjectionViewException.Resource($"{failure}({texture})");
                    var role = RenderMode(state.Name, texture) switch
                    {
                        1 => ProjectionMaterialRole.Cutout,
                        2 => ProjectionMaterialRole.Blend,
                        _ => ProjectionMaterialRole.Opaque
                    };
                    var uv = ProjectionModelGeometry.CreateUvMap(
                        face.Uv ?? ProjectionModelGeometry.DefaultFaceUv(element.From, element.To, direction), face.Rotation);
                    if (placement.UvLock)
                        uv = LockUvToWorld(uv, direction, stateRotation);
                    var tint = face.TintIndex is not null ? Tint(state.Name) : Vector3.One;
                    var shade = element.Shade ? ShadeFactor(element.ShadeDirectionOverride, Vector3.Normalize(cross)) : 1f;
                    output.AddQuadLogical(positions, new(texture, role, 1, 1, "MovedBlock"), uv,
                        doubleSided: doubleSided, color: PackColor(tint * shade));
                    emittedFaces++;
                }
            }
        }
        if (faceCount == 0)
            throw ProjectionViewException.Resource("MissingOrEmptyMovedBlockVariant");
        if (emittedFaces == 0 && cullingWorld is null)
            throw ProjectionViewException.Resource("InvalidMovedBlockGeometry");
        return output.Build();
    }

    private static bool HasFullPistonOccluder(ProjectionWorldView world, ProjectionPosition position, ProjectionFaceDirection direction) =>
        TryOffsetPistonPosition(position, FaceStep(direction), out var adjacent) &&
        world.GetBlock(adjacent).State?.Name is
            "minecraft:stone" or "minecraft:cobblestone" or "minecraft:stone_bricks" or "minecraft:bricks" or
            "minecraft:bedrock" or "minecraft:obsidian" or "minecraft:oak_planks";

    private static Vector3 FaceStep(ProjectionFaceDirection direction) => direction switch
    {
        ProjectionFaceDirection.Down => -Vector3.UnitY,
        ProjectionFaceDirection.Up => Vector3.UnitY,
        ProjectionFaceDirection.North => -Vector3.UnitZ,
        ProjectionFaceDirection.South => Vector3.UnitZ,
        ProjectionFaceDirection.West => -Vector3.UnitX,
        ProjectionFaceDirection.East => Vector3.UnitX,
        _ => throw new ArgumentOutOfRangeException(nameof(direction))
    };

    private static ProjectionPosition OffsetPistonPosition(ProjectionPosition position, Vector3 offset) =>
        TryOffsetPistonPosition(position, offset, out var moved) ? moved : throw ProjectionPistonSnapshot.Invalid("position");

    private static bool TryOffsetPistonPosition(ProjectionPosition position, Vector3 step, out ProjectionPosition moved)
    {
        var x = (long)position.X + (int)step.X;
        var y = (long)position.Y + (int)step.Y;
        var z = (long)position.Z + (int)step.Z;
        moved = new(unchecked((int)x), unchecked((int)y), unchecked((int)z));
        return x is >= int.MinValue and <= int.MaxValue && y is >= int.MinValue and <= int.MaxValue && z is >= int.MinValue and <= int.MaxValue;
    }

    private static string PistonModelFacing(ProjectionState state) =>
        state.Properties.GetValueOrDefault("facing") is "down" or "up" or "north" or "south" or "west" or "east"
            ? state.Properties["facing"]
            : throw ProjectionPistonSnapshot.Invalid("blockState.Properties.facing");

    private static ProjectionState WithPistonProperty(ProjectionState state, string property, bool value) =>
        new(state.Name, new Dictionary<string, string>(state.Properties, StringComparer.Ordinal)
        {
            [property] = value ? "true" : "false"
        });
}
