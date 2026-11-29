using System.Globalization;
using System.Runtime.InteropServices;

namespace RZeroF1.Minecraft.Projection;

internal readonly record struct LegacySprite(int Tile, string CurrentName, string? SplitName = null);

internal readonly record struct LegacyTextureKey(int Mode, int? Tile, string? ResourcePath)
{
    private const string Prefix = "rzero_projection_legacy:";

    internal static string Create(LegacyProfile profile, LegacySprite sprite, int mode)
    {
        var suffix = profile.Layout switch
        {
            LegacyResourceLayout.Terrain => "atlas/" + sprite.Tile.ToString(CultureInfo.InvariantCulture),
            LegacyResourceLayout.SplitTextures => "split/" + (sprite.SplitName ?? sprite.CurrentName).ToLowerInvariant(),
            _ => "namespaced/" + sprite.CurrentName
        };
        return Prefix + mode.ToString(CultureInfo.InvariantCulture) + "/" + suffix;
    }

    internal static bool TryParse(string id, out LegacyTextureKey key)
    {
        key = default;
        if (!id.StartsWith(Prefix, StringComparison.Ordinal))
            return false;
        var address = id.AsSpan(Prefix.Length);
        if (address.Length < 4 || address[0] is not ('0' or '1' or '2') || address[1] != '/')
            return false;
        var mode = address[0] - '0';
        address = address[2..];
        if (address.StartsWith("atlas/", StringComparison.Ordinal) &&
            int.TryParse(address[6..], NumberStyles.None, CultureInfo.InvariantCulture, out var tile) && tile < 256)
        {
            key = new(mode, tile, null);
            return true;
        }
        var separator = address.IndexOf('/');
        if (separator < 0 || separator == address.Length - 1)
            return false;
        var name = address[(separator + 1)..];
        foreach (var character in name)
            if (character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
                return false;
        if (address[..separator].SequenceEqual("split"))
        {
            var file = name.ToString() switch
            {
                "oregold" => "oreGold", "oreiron" => "oreIron", "orecoal" => "oreCoal",
                "orelapis" => "oreLapis", "orediamond" => "oreDiamond", "oreredstone" => "oreRedstone",
                "stonemoss" => "stoneMoss", "blockgold" => "blockGold", "blockiron" => "blockIron",
                "blockdiamond" => "blockDiamond", "blocklapis" => "blockLapis", "blockcoal" => "blockCoal",
                _ => name.ToString()
            };
            key = new(mode, null, $"textures/blocks/{file}.png");
            return true;
        }
        if (!address[..separator].SequenceEqual("namespaced"))
            return false;
        key = new(mode, null, $"assets/minecraft/textures/blocks/{name}.png");
        return true;
    }
}

internal sealed class LegacyTerrainAtlas
{
    private const int GridSize = 16;
    private const long MaxPixels = 16_777_216;
    private readonly byte[]? _pixels;
    private readonly int _edge;
    private readonly string? _failure;

    private LegacyTerrainAtlas(byte[]? pixels, int edge, string? failure)
    {
        _pixels = pixels;
        _edge = edge;
        _failure = failure;
    }

    internal long EstimatedCpuBytes => _pixels?.LongLength ?? 0;

    internal static LegacyTerrainAtlas Load(ProjectionResourceSet resources)
    {
        byte[]? png;
        try { png = resources.Read("terrain.png"); }
        catch (InvalidDataException) { return new(null, 0, "LegacyTerrainResourceInvalid"); }
        if (png is null)
            return new(null, 0, "MissingLegacyTerrainAtlas");
        var result = ProjectionTextureLoader.DecodePng(png, out var pixels, out var width, out var height);
        if (result < 0)
        {
            if (result == unchecked((int)0x8007000e))
                Marshal.ThrowExceptionForHR(result);
            return new(null, 0, "LegacyTerrainDecodeFailure");
        }
        try
        {
            if (width < GridSize || width != height || width % GridSize != 0 || (long)width * height > MaxPixels)
                return new(null, 0, "InvalidLegacyTerrainGrid");
            var bytes = new byte[checked((int)(width * height * 4))];
            Marshal.Copy(pixels, bytes, 0, bytes.Length);
            return new(bytes, (int)width, null);
        }
        finally { ProjectionTextureLoader.FreePng(pixels); }
    }

    internal ProjectionTextureImage ReadTile(int tile)
    {
        if (_pixels is null)
            return new(ProjectionTextureLoader.MissingPng, false, _failure);
        var size = _edge / GridSize;
        var left = tile % GridSize * size;
        var top = tile / GridSize * size;
        var tileBytes = new byte[checked(size * size * 4)];
        var stride = size * 4;
        for (var row = 0; row < size; row++)
            _pixels.AsSpan(((top + row) * _edge + left) * 4, stride).CopyTo(tileBytes.AsSpan(row * stride, stride));
        var transparent = false;
        for (var offset = 3; offset < tileBytes.Length; offset += 4)
            transparent |= tileBytes[offset] != 255;
        return new(ProjectionPng.EncodeBgra(tileBytes, size, size), transparent);
    }
}
