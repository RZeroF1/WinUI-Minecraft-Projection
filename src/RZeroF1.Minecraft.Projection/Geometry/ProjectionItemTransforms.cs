using System.Numerics;
using System.Text.Json;

namespace RZeroF1.Minecraft.Projection;

internal static class ProjectionItemTransforms
{
    internal static JsonElement Field(this JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;
    internal static string? Text(this JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    internal static string Id(string? value) =>
        value is not null && ProjectionVisualStateAdapter.TryResourceId(value, out var id) ? id : throw ProjectionViewException.Resource("InvalidResourceLocation");
    internal static string VanillaName(JsonElement field)
    {
        var id = Id(field.Text());
        return id.StartsWith("minecraft:", StringComparison.Ordinal) ? id[10..] : id;
    }
    internal static float Number(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out var number) && float.IsFinite(number))
            return number;
        throw ProjectionViewException.Resource("InvalidModelNumber");
    }
    private static float[] Values(JsonElement value, int count)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != count) throw ProjectionViewException.Resource("InvalidTransformVector");
        return value.EnumerateArray().Select(Number).ToArray();
    }
    private static Vector3 Vector(JsonElement element, Vector3 fallback)
    {
        if (element.ValueKind == JsonValueKind.Undefined) return fallback;
        var values = Values(element, 3);
        return new(values[0], values[1], values[2]);
    }
    internal static Matrix4x4 Display(JsonElement value, string context)
    {
        if (value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined)) throw ProjectionViewException.Resource("InvalidDisplayTransform");
        var translation = Vector3.Clamp(Vector(value.Field("translation"), Vector3.Zero) / 16, new(-5), new(5));
        var scale = Vector3.Clamp(Vector(value.Field("scale"), Vector3.One), new(-4), new(4));
        var rotation = Vector(value.Field("rotation"), Vector3.Zero) * (MathF.PI / 180);
        if (context.EndsWith("_lefthand", StringComparison.Ordinal))
        {
            translation.X *= -1;
            rotation.Y *= -1;
            rotation.Z *= -1;
        }
        return Matrix4x4.CreateTranslation(-.5f, -.5f, -.5f) * Matrix4x4.CreateScale(scale) *
            Matrix4x4.CreateRotationZ(rotation.Z) * Matrix4x4.CreateRotationY(rotation.Y) *
            Matrix4x4.CreateRotationX(rotation.X) * Matrix4x4.CreateTranslation(translation);
    }

    internal static Matrix4x4 Node(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined) return Matrix4x4.Identity;
        if (value.ValueKind == JsonValueKind.Array)
        {
            var rows = value.GetArrayLength() == 4 ? value.EnumerateArray().SelectMany(row => Values(row, 4)).ToArray() : Values(value, 16);
            if (rows[12] != 0 || rows[13] != 0 || rows[14] != 0 || rows[15] != 1) throw ProjectionViewException.Resource("NonAffineItemTransform");
            return new(rows[0], rows[4], rows[8], 0, rows[1], rows[5], rows[9], 0, rows[2], rows[6], rows[10], 0,
                rows[3], rows[7], rows[11], 1);
        }
        if (value.ValueKind != JsonValueKind.Object) throw ProjectionViewException.Resource("InvalidNodeTransform");
        static Matrix4x4 Rotate(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Undefined) return Matrix4x4.Identity;
            if (element.ValueKind == JsonValueKind.Object)
            {
                var axis = Vector(element.Field("axis"), Vector3.Zero);
                if (axis.LengthSquared() < 1e-8f) throw ProjectionViewException.Resource("InvalidRotationAxis");
                return Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), Number(element.Field("angle")));
            }
            var data = Values(element, 4);
            var quaternion = new Quaternion(data[0], data[1], data[2], data[3]);
            if (quaternion.LengthSquared() < 1e-8f) throw ProjectionViewException.Resource("InvalidRotationQuaternion");
            return Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(quaternion));
        }
        return Rotate(value.Field("right_rotation")) * Matrix4x4.CreateScale(Vector(value.Field("scale"), Vector3.One)) *
            Rotate(value.Field("left_rotation")) * Matrix4x4.CreateTranslation(Vector(value.Field("translation"), Vector3.Zero));
    }
}
