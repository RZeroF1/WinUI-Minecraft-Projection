using System.Numerics;
using static RZeroF1.Minecraft.Projection.ProjectionSpecialModelProducer;

namespace RZeroF1.Minecraft.Projection;

internal static class ProjectionAnimationPoses
{
    private static readonly float[] Sine = Enumerable.Range(0, 65536)
        .Select(index => (float)Math.Sin(index * Math.Tau / 65536)).ToArray();

    internal static float Sin(float radians) => Sine[(int)(radians * 10430.378f) & 65535];

    internal static float Cos(float radians) => Sine[(int)(radians * 10430.378f + 16384f) & 65535];

    internal static float Fraction(double ticks)
    {
        if (!double.IsFinite(ticks)) throw new ArgumentOutOfRangeException(nameof(ticks));
        return (float)(ticks - Math.Floor(ticks));
    }

    internal static ProjectionPrimitiveMotion Chest(ProjectionPose part, Matrix4x4 root)
    {
        var inverse = Inverse(part.Matrix * root);
        return (in ProjectionAnimationSample sample) =>
        {
            if (sample.Inputs?.At(sample.Position).Chest is not { } input)
                return ProjectionPartFrame.Identity;
            var openness = Lerp(input.PreviousOpenness, input.Openness, Fraction(sample.Ticks));
            if (openness == 0) return ProjectionPartFrame.Identity;
            var remaining = 1 - openness;
            var angle = -(1 - remaining * remaining * remaining) * MathF.PI / 2;
            return Frame(inverse * (part with { RotationRadians = new(angle, 0, 0) }).Matrix * root);
        };
    }

    internal static ProjectionPrimitiveMotion Bell(ProjectionPose part)
    {
        var inverse = Inverse(part.Matrix);
        return (in ProjectionAnimationSample sample) =>
        {
            if (!double.IsFinite(sample.Ticks)) throw new ArgumentOutOfRangeException(nameof(sample));
            if (sample.Inputs?.At(sample.Position).Bell is not { } input ||
                input.Direction == ProjectionBellStrikeDirection.Unknown)
                return ProjectionPartFrame.Identity;
            var elapsed = sample.Ticks - input.RingTick;
            if (elapsed is < 0 or >= 50) return ProjectionPartFrame.Identity;
            var time = (float)elapsed;
            var swing = Sin(time / MathF.PI) / (4 + time / 3);
            var rotation = input.Direction switch
            {
                ProjectionBellStrikeDirection.North => new Vector3(-swing, 0, 0),
                ProjectionBellStrikeDirection.South => new Vector3(swing, 0, 0),
                ProjectionBellStrikeDirection.East => new Vector3(0, 0, -swing),
                ProjectionBellStrikeDirection.West => new Vector3(0, 0, swing),
                _ => throw new ArgumentOutOfRangeException(nameof(sample))
            };
            return rotation == Vector3.Zero ? ProjectionPartFrame.Identity :
                Frame(inverse * (part with { RotationRadians = rotation }).Matrix);
        };
    }

    internal static ProjectionPose BookPart(string name, float spread, float shift, float leftPage, float rightPage,
        ProjectionPose fallback) => name switch
    {
        "left_lid" => Pose(new(0, 0, -1), new(0, MathF.PI + spread, 0)),
        "right_lid" => Pose(new(0, 0, 1), new(0, -spread, 0)),
        "left_pages" => Pose(new(shift, 0, 0), new(0, spread, 0)),
        "right_pages" => Pose(new(shift, 0, 0), new(0, -spread, 0)),
        "flip_page1" => Pose(new(shift, 0, 0), new(0, spread - spread * 2 * leftPage, 0)),
        "flip_page2" => Pose(new(shift, 0, 0), new(0, spread - spread * 2 * rightPage, 0)),
        _ => fallback
    };

    internal static ProjectionPrimitiveMotion Book(ProjectionPartNode node, ProjectionPose canonical, Matrix4x4 root)
    {
        var inverse = Inverse(canonical.Matrix * root);
        return (in ProjectionAnimationSample sample) =>
        {
            if (sample.Inputs?.At(sample.Position).Book is not { } input)
                return ProjectionPartFrame.Identity;
            var partial = Fraction(sample.Ticks);
            var age = input.AgeTicks + partial;
            var flip = (float)(input.PreviousFlip + ((double)input.Flip - input.PreviousFlip) * partial);
            var openness = Lerp(input.PreviousOpenness, input.Openness, partial);
            var yawDifference = WrapRadians((double)input.YawRadians - input.PreviousYawRadians);
            var yaw = (float)WrapRadians(input.PreviousYawRadians + yawDifference * partial);
            var spread = (Sin(age * .02f) * .1f + 1.25f) * openness;
            var live = BookPart(node.Name, spread, Sin(spread), Page(flip + .25f), Page(flip + .75f), node.Pose);
            var liveRoot = Matrix4x4.CreateRotationZ(80 * MathF.PI / 180) * Matrix4x4.CreateRotationY(-yaw) *
                Matrix4x4.CreateTranslation(.5f, .75f + (.1f + Sin(age * .1f) * .01f), .5f);
            return Frame(inverse * live.Matrix * liveRoot);
        };
    }

    internal static ProjectionPrimitiveMotion Banner(Matrix4x4 root, Vector3 pivot)
    {
        var intoModel = Inverse(root) * Matrix4x4.CreateTranslation(-pivot);
        var fromModel = Matrix4x4.CreateTranslation(pivot) * root;
        return (in ProjectionAnimationSample sample) =>
        {
            if (sample.Inputs?.At(sample.Position).Banner is not { } input)
                return ProjectionPartFrame.Identity;
            var partial = Fraction(sample.Ticks);
            var position = input.WorldPosition;
            var positionPhase = unchecked(position.X * 7 + position.Y * 9 + position.Z * 13);
            var worldTick = unchecked(input.WorldTickAtZero + (long)Math.Floor(sample.Ticks));
            var phase = unchecked(worldTick + positionPhase) % 100;
            if (phase < 0) phase += 100;
            var fraction = ((float)phase + partial) / 100;
            var radians = (-.0125f + .01f * Cos(MathF.Tau * fraction)) * MathF.PI;
            return Frame(intoModel * Matrix4x4.CreateRotationX(radians) * fromModel);
        };
    }

    internal static ProjectionPrimitiveMotion Spawner(Vector3 origin)
    {
        var toPivot = Matrix4x4.CreateTranslation(-origin);
        var fromPivot = Matrix4x4.CreateTranslation(origin);
        return (in ProjectionAnimationSample sample) =>
        {
            if (!SpawnerYaw(sample, out var yaw))
                return ProjectionPartFrame.Identity;
            return yaw == 0 ? ProjectionPartFrame.Identity : Frame(toPivot * Matrix4x4.CreateRotationY(yaw) * fromPivot);
        };
    }

    internal static ProjectionPrimitiveMotion ClassicSpawner(Matrix4x4 canonical, Matrix4x4 model)
    {
        var intoDisplay = Inverse(canonical) * model * Matrix4x4.CreateScale(.4375f) *
            Matrix4x4.CreateTranslation(0, -.4f, 0) * Matrix4x4.CreateRotationX(-MathF.PI / 6);
        var fromDisplay = Matrix4x4.CreateTranslation(.5f, .4f, .5f);
        return (in ProjectionAnimationSample sample) => SpawnerYaw(sample, out var yaw)
            ? Frame(intoDisplay * Matrix4x4.CreateRotationY(yaw) * fromDisplay) : ProjectionPartFrame.Identity;
    }

    private static bool SpawnerYaw(in ProjectionAnimationSample sample, out float yaw)
    {
        yaw = 0;
        if (sample.Inputs?.At(sample.Position).Spawner is not { } input) return false;
        var partial = Fraction(sample.Ticks);
        var difference = input.SpinDegrees - input.PreviousSpinDegrees;
        var spin = double.IsFinite(difference) ? input.PreviousSpinDegrees + difference * partial :
            input.PreviousSpinDegrees * (1d - partial) + input.SpinDegrees * partial;
        yaw = (float)(spin % 360) * 10f * (MathF.PI / 180);
        return true;
    }

    internal static IReadOnlyList<ProjectionSpecialPrimitive> WithMotion(
        IReadOnlyList<ProjectionSpecialPrimitive> parts, ProjectionPrimitiveMotion motion) =>
        parts.Select(part => part with { Motion = motion }).ToArray();

    private static ProjectionPartFrame Frame(Matrix4x4 transform)
    {
        transform.M14 = 0;
        transform.M24 = 0;
        transform.M34 = 0;
        transform.M44 = 1;
        return new(transform, Vector2.Zero);
    }

    private static Matrix4x4 Inverse(Matrix4x4 matrix) => Matrix4x4.Invert(matrix, out var inverse)
        ? inverse : throw new ArgumentException("The canonical pose must be invertible.", nameof(matrix));

    private static float Lerp(float previous, float current, float partial) => previous + (current - previous) * partial;

    private static float Page(float flip) => Math.Clamp((flip - MathF.Floor(flip)) * 1.6f - .3f, 0, 1);

    private static double WrapRadians(double radians)
    {
        var wrapped = radians % Math.Tau;
        return wrapped >= Math.PI ? wrapped - Math.Tau : wrapped < -Math.PI ? wrapped + Math.Tau : wrapped;
    }
}
