using System.Numerics;
using K = RZeroF1.Minecraft.Projection.ProjectionContributionKind;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal static class ProjectionEmbeddedProducer
{
    internal static ProjectionSpecialModelResult Build(ProjectionRenderPlanInput input, ProjectionResourceSet resources,
        ProjectionItemResourceLibrary library, CancellationToken token, bool animate = false)
    {
        var view = new ProjectionEmbeddedView(resources, token);
        var recipe = input.Declaration.Recipe!;
        var entity = input.Declaration.Family == ProjectionMechanismFamily.EmbeddedEntity;
        var kind = entity ? K.EntityContent : K.ItemContent;
        var policy = recipe + "/CanonicalStatic";
        if (input.DataIssue is { } issue) view.Issue(S.UnknownData, issue);
        else if (input.Profile.Client.Embedded is not { } profile || !profile.Carriers.Contains(recipe))
            view.Issue(S.Unsupported, "UnauditedEmbeddedProfile");
        else view.Attempt(recipe, () =>
        {
            if (entity)
            {
                if (recipe == "TrialSpawnerRenderer")
                {
                    var state = input.State.Properties.GetValueOrDefault("trial_spawner_state");
                    if (state is "inactive" or "cooldown" or "waiting_for_reward_ejection" or "ejecting_reward")
                    { policy += "/HiddenTrialState=" + state; return; }
                    if (state is not ("waiting_for_players" or "active")) throw new ProjectionViewException(S.UnknownData, "MissingTrialState");
                }
                ProjectionEntityDisplay.Render(view, Required(input.Visual.DisplayEntity), profile, animate,
                    ProjectionAnimationCompatibility.UsesClassicSpawnerTransform(input.Profile.Client));
                return;
            }
            var brush = recipe is "SuspiciousSandRenderer" or "BrushableBlockRenderer";
            var dust = 0;
            if (brush)
            {
                if (!int.TryParse(input.State.Properties.GetValueOrDefault("dusted"), out dust) || dust is < 0 or > 3)
                    throw new ProjectionViewException(S.UnknownData, "MissingOrInvalidDusted");
                if (dust == 0) { policy += "/Dusted=0"; return; }
            }
            var itemField = input.Visual.Items;
            if (itemField.Status == ProjectionVisualDataStatus.Invalid) view.Issue(S.InvalidData, itemField.Evidence);
            var items = itemField.Status == ProjectionVisualDataStatus.Invalid ? itemField.Value ?? [] : Required(itemField);
            if (items.Count == 0) { policy += "/EmptyStacks"; return; }
            var facing = input.State.Properties.GetValueOrDefault("facing");
            if (recipe is "CampfireRenderer" or "ShelfRenderer" && facing is not ("north" or "south" or "east" or "west"))
                throw new ProjectionViewException(S.UnknownData, "MissingOrInvalidFacing");
            var context = recipe switch { "ShelfRenderer" => "on_shelf", "VaultRenderer" => "ground", _ => "fixed" };
            var direction = brush ? Required(input.Visual.HitDirection) : 0;
            var align = recipe == "ShelfRenderer" && Required(input.Visual.AlignToBottom);
            foreach (var item in items)
            {
                var name = $"slot{item.Slot}/{item.Id}/{context}";
                view.Attempt(name, () =>
                {
                    var local = new ProjectionEmbeddedView(resources, token);
                    local.Attempt(item.Id, () => new ProjectionItemStackView(profile, library, local, context).Render(item));
                    view.AppendIssues(name, local);
                    if (local.Count == 0) return;
                    foreach (var layout in Layouts(recipe, item, facing, dust, direction, align, local.LocalBounds))
                        view.AppendInstance(name, local, layout);
                });
            }
        });
        return view.Finish(kind, policy);
    }

    private static T Required<T>(ProjectionVisualField<T>? field) => field?.Status switch
    {
        ProjectionVisualDataStatus.Known => field.Value!,
        ProjectionVisualDataStatus.Invalid => throw new ProjectionViewException(S.InvalidData, field.Evidence),
        _ => throw new ProjectionViewException(S.UnknownData, field?.Evidence ?? "MissingBlockEntityData")
    };

    internal static IEnumerable<Matrix4x4> Layouts(string recipe, ProjectionItemVisual item, string? facing, int dust,
        int direction, bool align, ProjectionContributionBounds bounds)
    {
        var yaw = -ProjectionSpecialModelProducer.YRotation(facing ?? "south");
        switch (recipe)
        {
            case "CampfireRenderer":
                yield return Matrix4x4.CreateScale(.375f) * Matrix4x4.CreateTranslation(-.3125f, -.3125f, 0) *
                    Matrix4x4.CreateRotationX(MathF.PI / 2) * Matrix4x4.CreateRotationY(yaw - item.Slot * MathF.PI / 2) *
                    Matrix4x4.CreateTranslation(.5f, .44921875f, .5f);
                break;
            case "ShelfRenderer":
                var y = align ? -bounds.Minimum.Y : -(bounds.Minimum.Y + bounds.Maximum.Y) / 2;
                yield return Matrix4x4.CreateTranslation(0, y, 0) * Matrix4x4.CreateScale(.25f) *
                    Matrix4x4.CreateTranslation((item.Slot - 1) * .3125f, align ? -.25f : 0, -.25f) *
                    Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(.5f, .5f, .5f);
                break;
            case "VaultRenderer":
                var count = item.Count switch { <= 1 => 1, <= 16 => 2, <= 32 => 3, <= 48 => 4, _ => 5 };
                var depth = bounds.Maximum.Z - bounds.Minimum.Z;
                var flat = depth <= .0625f;
                uint seed = 2166136261;
                foreach (var character in item.Id) seed = unchecked((seed ^ character) * 16777619);
                seed += (uint)ProjectionItemStackView.Damage(item);
                var random = ((long)seed ^ 0x5deece66dL) & 0xffffffffffffL;
                float Offset()
                {
                    random = unchecked(random * 0x5deece66dL + 11) & 0xffffffffffffL;
                    return ((random >> 24) / 16777216f * 2 - 1) * .15f;
                }
                for (var index = 0; index < count; index++)
                {
                    var jitter = index == 0 ? Vector3.Zero : flat ? new Vector3(Offset() / 2, Offset() / 2, 0) : new(Offset(), Offset(), Offset());
                    var z = flat ? (index - (count - 1) / 2f) * depth * 1.5f : 0;
                    yield return Matrix4x4.CreateTranslation(jitter + new Vector3(.5f, .4f, .5f + z));
                }
                break;
            default:
                var progress = dust * .075f;
                var offset = direction switch
                {
                    0 => new Vector3(.5f, .27f - progress, .5f), 1 => new(.5f, .75f + progress, .5f),
                    2 => new(.5f, .5f, .25f - progress), 3 => new(.5f, .5f, .73f + progress),
                    4 => new(.25f - progress, .5f, .5f), _ => new(.73f + progress, .5f, .5f)
                };
                yield return Matrix4x4.CreateScale(.5f) * Matrix4x4.CreateRotationY((direction >= 4 ? 176 : 86) * MathF.PI / 180) *
                    Matrix4x4.CreateTranslation(offset);
                break;
        }
    }
}
