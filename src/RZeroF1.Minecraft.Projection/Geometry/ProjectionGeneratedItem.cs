using System.Buffers.Binary;
using System.Numerics;

namespace RZeroF1.Minecraft.Projection;

internal sealed partial class ProjectionItemStackView
{
    private void Generated(ProjectionMaterialRequest material, Matrix4x4 transform, uint tint, string model)
    {
        var png = view.Resources.LoadTexture(material.TextureId).Png;
        var width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        var height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        if ((long)width * height > 1048576 - _pixels) throw ProjectionViewException.Resource("GeneratedItemPixelBudget");
        _pixels += width * height;
        var image = ProjectionPng.DecodeCanonicalPng(png);
        var left = (int)MathF.Round(material.SpriteU0 * width);
        var top = (int)MathF.Round(material.SpriteV0 * height);
        var columns = (int)MathF.Round(material.SpriteU1 * width) - left;
        var rows = (int)MathF.Round(material.SpriteV1 * height) - top;
        if (columns < 1 || rows < 1) throw ProjectionViewException.Resource("InvalidGeneratedSpriteRegion");
        bool Solid(int column, int row) => column >= 0 && column < columns && row >= 0 && row < rows &&
            image.Rgba[((row + top) * width + left + column) * 4 + 3] != 0;
        const float front = 8.5f / 16, back = 7.5f / 16;
        var builder = new ProjectionSpecialMeshBuilder(transform);
        void Face(Vector3[] points, Vector2[] uv)
        {
            CountQuad();
            builder.AddQuadLogical(points, material, uv, color: tint);
        }
        Face([new(0, 1, front), new(0, 0, front), new(1, 0, front), new(1, 1, front)],
            [new(0, 0), new(0, 16), new(16, 16), new(16, 0)]);
        Face([new(1, 1, back), new(1, 0, back), new(0, 0, back), new(0, 1, back)],
            [new(16, 0), new(16, 16), new(0, 16), new(0, 0)]);
        for (var side = 0; side < 4; side++)
        {
            var horizontal = side < 2;
            var lines = horizontal ? rows : columns;
            var length = horizontal ? columns : rows;
            for (var line = 0; line < lines; line++)
            {
                view.Token.ThrowIfCancellationRequested();
                var start = -1;
                for (var offset = 0; offset <= length; offset++)
                {
                    var column = horizontal ? offset : line;
                    var row = horizontal ? line : offset;
                    var boundary = offset < length && Solid(column, row) && !Solid(column + (side == 2 ? -1 : side == 3 ? 1 : 0),
                        row + (side == 0 ? -1 : side == 1 ? 1 : 0));
                    if (boundary && start < 0) start = offset;
                    if (boundary || start < 0) continue;
                    var from = (float)start / length;
                    var to = (float)offset / length;
                    var edge = (float)(line + (side % 2)) / lines;
                    var sample = (line + .5f) / lines;
                    var pointA = horizontal ? new Vector2(from, edge) : new Vector2(edge, from);
                    var pointB = horizontal ? new Vector2(to, edge) : new Vector2(edge, to);
                    var uvA = 16 * (horizontal ? new Vector2(from, sample) : new Vector2(sample, from));
                    var uvB = 16 * (horizontal ? new Vector2(to, sample) : new Vector2(sample, to));
                    if (side is 1 or 2) { (pointA, pointB) = (pointB, pointA); (uvA, uvB) = (uvB, uvA); }
                    Face([new(pointA.X, 1 - pointA.Y, front), new(pointB.X, 1 - pointB.Y, front),
                        new(pointB.X, 1 - pointB.Y, back), new(pointA.X, 1 - pointA.Y, back)], [uvA, uvB, uvB, uvA]);
                    start = -1;
                }
            }
        }
        view.Add(model, builder.Build());
    }
}
