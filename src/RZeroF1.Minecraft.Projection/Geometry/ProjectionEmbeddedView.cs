using System.Numerics;
using System.Text.Json;
using S = RZeroF1.Minecraft.Projection.ProjectionContributionState;

namespace RZeroF1.Minecraft.Projection;

internal sealed class ProjectionViewException(S state, string message) : Exception(message)
{
    internal S State => state;
    internal static ProjectionViewException Unsupported(string detail) => new(S.Unsupported, detail);
    internal static ProjectionViewException Resource(string detail) => new(S.ResourceFailure, detail);
}

internal sealed class ProjectionEmbeddedView(ProjectionResourceSet resources, CancellationToken token)
{
    private readonly List<ProjectionSpecialPrimitive> _primitives = [];
    private readonly List<(S State, string Detail)> _issues = [];
    private readonly List<string> _layers = [];
    private readonly List<ProjectionSubviewLayer> _details = [];
    private readonly List<(string Name, int Start, int Count)> _groups = [];
    private int _vertices;
    internal CancellationToken Token => token;
    internal ProjectionResourceSet Resources => resources;
    internal int Count => _primitives.Count;

    internal void Issue(S state, string detail)
    {
        if (_issues.Count < 16 && !_issues.Contains((state, detail)))
        {
            _issues.Add((state, detail));
            _details.Add(new(detail, state, 0, null));
        }
    }

    internal void Attempt(string name, Action action)
    {
        token.ThrowIfCancellationRequested();
        try { action(); }
        catch (ProjectionViewException error) { Issue(error.State, $"{name}/{error.Message}"); }
        catch (Exception error) when (error is JsonException or InvalidDataException or FormatException or OverflowException)
        { Issue(S.ResourceFailure, $"{name}/{error.Message[..Math.Min(180, error.Message.Length)]}"); }
    }

    internal void Add(string name, IReadOnlyList<ProjectionSpecialPrimitive> primitives)
    {
        token.ThrowIfCancellationRequested();
        var vertices = primitives.Sum(part => part.Vertices.Length);
        if (vertices > 131072 - _vertices) throw ProjectionViewException.Resource("EmbeddedVertexBudget");
        if (vertices == 0) return;
        _vertices += vertices;
        _groups.Add((name, _primitives.Count, primitives.Count));
        _primitives.AddRange(primitives);
        if (_layers.Count < 32 && !_layers.Contains(name)) _layers.Add(name);
        _details.Add(new(name, S.StaticLimited, primitives.Sum(part => part.Indices.Length / 3), Bounds(primitives)));
    }

    internal ProjectionContributionBounds LocalBounds => Bounds(_primitives);

    internal void AppendIssues(string prefix, ProjectionEmbeddedView child)
    {
        foreach (var issue in child._issues) Issue(issue.State, prefix + "/" + issue.Detail);
    }

    internal void AppendInstance(string prefix, ProjectionEmbeddedView child, Matrix4x4 layout)
    {
        foreach (var (name, start, count) in child._groups)
            Add(prefix + "/" + name, ProjectionGeometryClip.Transform(child._primitives.GetRange(start, count), layout, token));
    }

    internal ProjectionMaterialRequest Texture(string id, int width, int height, ProjectionMaterialRole role, string? atlas = null)
    {
        var sprite = atlas is null ? resources.Sprites.Resolve(id, width, height, role, token) : resources.Sprites.Resolve(atlas, id, width, height, role, token);
        if (sprite.Image.Failure is { } failure) throw ProjectionViewException.Resource($"{failure}({id})");
        return new(sprite.TextureId, role, width, height, "Embedded", sprite.U0, sprite.V0, sprite.U1, sprite.V1);
    }

    internal static ProjectionContributionBounds Bounds(IEnumerable<ProjectionSpecialPrimitive> parts)
    {
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (var part in parts)
        {
            minimum = Vector3.Min(minimum, part.Bounds.Minimum);
            maximum = Vector3.Max(maximum, part.Bounds.Maximum);
        }
        return float.IsFinite(minimum.X) ? new(minimum, maximum) : new(Vector3.Zero, Vector3.Zero);
    }

    internal ProjectionSpecialModelResult Finish(ProjectionContributionKind kind, string recipe)
    {
        var visible = Count != 0;
        var status = _issues.Count == 0 ? visible ? S.StaticLimited : S.KnownEmpty : visible ? S.Partial : _issues[0].State;
        var evidence = string.Join("; ", new[] { recipe }.Concat(_layers).Concat(_issues.Select(issue => $"{issue.State}={issue.Detail}")));
        var ordered = _primitives.Count > 1 ? _primitives.Select(part => part with
            { Material = part.Material with { PreserveOrder = true } }).ToArray() : (IReadOnlyList<ProjectionSpecialPrimitive>)_primitives;
        var contributions = new Dictionary<ProjectionContributionKind, ProjectionSpecialExecution>
        { [kind] = new(status, evidence, _details.AsReadOnly()) };
        if (kind == ProjectionContributionKind.EntityContent && ordered.Any(part => part.Motion is not null))
            contributions[ProjectionContributionKind.Animation] = new(S.StaticLimited,
                "Shared display layers use supplied previous/current spawner spin");
        return new(visible, ordered, contributions, Bounds(_primitives));
    }
}
