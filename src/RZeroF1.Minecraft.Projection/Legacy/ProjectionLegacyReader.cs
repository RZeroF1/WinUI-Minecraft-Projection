using MinecraftRenderer.Nbt;

namespace RZeroF1.Minecraft.Projection;

internal static partial class ProjectionReader
{
    private static async Task<ProjectionDocument> ReadLegacyAsync(string path, string extension, ProjectionLoadOptions options,
        IProgress<ProjectionLoadProgress>? progress, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(path);
        await using var compressed = await CopyWithLimitAsync(file, options.MaxCompressedBytes, cancellationToken);
        await using var decompressed = await DecompressAsync(compressed, options.MaxDecompressedBytes, cancellationToken);
        NbtDocument document;
        try
        {
            document = NbtParser.ParseUncompressed(decompressed.GetBuffer().AsMemory(0, checked((int)decompressed.Length)),
                NbtLimits(options), cancellationToken);
        }
        catch (FormatException exception)
        {
            throw new ProjectionFormatException($"旧版投影 NBT 无法解析：{exception.Message}");
        }

        var root = document.RootCompound ?? throw new ProjectionFormatException("旧版投影根标签必须是复合标签。");
        var isChunk = extension == ".dat";
        var format = isChunk ? ProjectionFormat.LegacyAlphaChunk : ProjectionFormat.LegacySchematic;
        var owner = isChunk ? root.GetCompound("Level") ??
            throw new ProjectionFormatException("Alpha .dat 需要单个区块的 Level 标签。") : root;
        var origin = new ProjectionPosition(0, 0, 0);
        ProjectionPosition size;
        if (isChunk)
        {
            if (owner.GetInt("xPos") is not int chunkX || owner.GetInt("zPos") is not int chunkZ ||
                owner.ContainsKey("Sections") || owner.ContainsKey("AddBlocks"))
                throw new ProjectionFormatException("Alpha .dat 仅支持带坐标的 16×128×16 平面数组区块。");
            const int chunkWorldLimit = 2_000_000;
            if (chunkX is < -chunkWorldLimit or >= chunkWorldLimit || chunkZ is < -chunkWorldLimit or >= chunkWorldLimit)
                throw new ProjectionFormatException("Alpha .dat 的区块坐标超出旧版世界范围。");
            origin = new(checked(chunkX * 16), 0, checked(chunkZ * 16));
            size = new(16, 128, 16);
        }
        else
        {
            if (owner.GetString("Materials") != "Alpha")
                throw new ProjectionFormatException("MCEdit .schematic 需要 Materials=Alpha。");
            if (owner.ContainsKey("SchematicaMapping") || owner.ContainsKey("BlockIDs"))
                throw new ProjectionFormatException("MCEdit .schematic 的自定义数字注册表尚未支持。");
            size = new(owner.GetShort("Width") ?? 0, owner.GetShort("Height") ?? 0, owner.GetShort("Length") ?? 0);
            if (size.X <= 0 || size.Y <= 0 || size.Z <= 0)
                throw new ProjectionFormatException("MCEdit .schematic 的尺寸无效。");
        }

        var volume = (long)size.X * size.Y * size.Z;
        if (volume > options.MaxVolume || volume > int.MaxValue)
            throw new ProjectionFormatException($"旧版投影体积 {volume:N0} 超过当前上限 {Math.Min(options.MaxVolume, int.MaxValue):N0}。");
        if (options.MaxRegions < 1)
            throw new ProjectionFormatException("旧版投影需要一个区域，超过当前区域上限。");
        var count = (int)volume;
        var nibbleCount = count / 2 + count % 2;
        var ids = owner.GetByteArray("Blocks");
        var metadata = owner.GetByteArray("Data");
        var high = owner.GetByteArray("AddBlocks");
        if (ids is null || ids.Length != count || metadata is null || metadata.Length != (isChunk ? nibbleCount : count) ||
            owner.ContainsKey("AddBlocks") && high?.Length != nibbleCount)
            throw new ProjectionFormatException("旧版投影的 Blocks、Data 或 AddBlocks 长度与声明尺寸不符。");

        var blocks = new List<ProjectionBlock>(Math.Min(count, 1_000_000));
        var palette = new List<ProjectionState>();
        var indices = new Dictionary<LegacyBlockValue, int>();
        var min = new ProjectionPosition(int.MaxValue, int.MaxValue, int.MaxValue);
        var max = new ProjectionPosition(int.MinValue, int.MinValue, int.MinValue);
        var region = isChunk ? "AlphaChunk" : "Schematic";
        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((index & 0x3fff) == 0)
                progress?.Report(new ProjectionLoadProgress("blocks", index, count, "解码数字 ID 与 Metadata"));
            var id = ids[index] | (high is null ? 0 : Nibble(high, index) << 8);
            if (id == 0)
                continue;
            var meta = isChunk ? Nibble(metadata, index) : metadata[index];
            if (meta > 15)
                throw new ProjectionFormatException($"旧版投影在数组索引 {index} 的 Metadata 超出四位范围。");
            var value = new LegacyBlockValue(id, meta);
            if (!indices.TryGetValue(value, out var stateIndex))
            {
                stateIndex = palette.Count;
                indices.Add(value, stateIndex);
                palette.Add(value.CreateState());
            }

            var position = isChunk
                ? new ProjectionPosition(origin.X + index / (size.Y * size.Z), index % size.Y, origin.Z + index / size.Y % size.Z)
                : new ProjectionPosition(index % size.X, index / (size.X * size.Z), index / size.X % size.Z);
            min = new(Math.Min(min.X, position.X), Math.Min(min.Y, position.Y), Math.Min(min.Z, position.Z));
            max = new(Math.Max(max.X, position.X), Math.Max(max.Y, position.Y), Math.Max(max.Z, position.Z));
            blocks.Add(new(position, stateIndex, region));
        }

        var warnings = new List<string> { "LegacySourceVersionUnknown: 数字 ID 使用所选精确客户端的已核验定义解释。" };
        if (owner.ContainsKey("Entities"))
            warnings.Add("LegacyEntitiesNotRendered");
        var blockEntities = ReadLegacyBlockEntities(owner, blocks, format, options, warnings, cancellationToken);
        return new ProjectionDocument
        {
            Name = Path.GetFileNameWithoutExtension(path),
            SourcePath = path,
            Format = format,
            Min = min,
            Max = max,
            Blocks = blocks,
            Palette = palette,
            Regions = [new(region, origin, size, volume, palette.Count)],
            Warnings = warnings.AsReadOnly(),
            BlockEntities = blockEntities
        };
    }

    private static ProjectionBlockEntityStore ReadLegacyBlockEntities(NbtCompound owner, List<ProjectionBlock> blocks,
        ProjectionFormat format, ProjectionLoadOptions options, List<string> warnings, CancellationToken cancellationToken)
    {
        if (!owner.TryGetValue("TileEntities", out var tag))
            return ProjectionBlockEntityStore.Empty;
        if (tag is not NbtList list)
        {
            warnings.Add("InvalidLegacyTileEntities");
            return ProjectionBlockEntityStore.Empty;
        }
        if (list.Count == 0)
            return ProjectionBlockEntityStore.Empty;

        var budget = new NbtPayloadBudget(options.MaxBlockEntities, options.MaxBlockEntityBytes, options.MaxBlockEntityRecordBytes);
        var sources = new Dictionary<ProjectionPosition, ProjectionBlock>(blocks.Count);
        foreach (var block in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sources.Add(block.Position, block);
        }
        var entities = new Dictionary<ProjectionPosition, ProjectionBlockEntityData>();
        for (var index = 0; index < list.Count; index++)
        {
            var entry = list[index];
            budget.Include(entry, cancellationToken);
            if (entry is not NbtCompound payload || payload.GetInt("x") is not int x || payload.GetInt("y") is not int y ||
                payload.GetInt("z") is not int z || !sources.TryGetValue(new(x, y, z), out var source))
            {
                if (warnings.Count < 500) warnings.Add("InvalidOrOrphanLegacyTileEntity");
                continue;
            }
            if (entities.Remove(source.Position) && warnings.Count < 500)
                warnings.Add($"DuplicateLegacyTileEntityLastWins: {source.Position}");
            if (string.IsNullOrWhiteSpace(payload.GetString("id")))
            {
                if (warnings.Count < 500) warnings.Add($"MissingLegacyTileEntityId: {source.Position}");
                continue;
            }
            entities[source.Position] = ProjectionBlockEntityStore.Create(source, payload, source.Position, format, null, null,
                index, cancellationToken);
        }
        if (entities.Count > 0)
            warnings.Add("LegacyTileEntitiesPreservedWithoutRenderer");
        return new ProjectionBlockEntityStore(entities.Values);
    }

    private static int Nibble(byte[] values, int index) => values[index >> 1] >> ((index & 1) * 4) & 15;
}
