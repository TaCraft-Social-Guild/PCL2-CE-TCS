using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using fNbt;

namespace PCL;

/// <summary>TCS 定制：投影预览里的投影数据（从文件读出、可编辑、可另存）。</summary>
public sealed class SchematicData
{
    public string FilePath { get; set; } = "";
    public string Format { get; set; } = ""; // litematic / schem / nbt
    public int SizeX { get; set; }
    public int SizeY { get; set; }
    public int SizeZ { get; set; }
    public List<string> Palette { get; set; } = new();
    public int[] Blocks { get; set; } = Array.Empty<int>();
    public string? Title { get; set; }
    public string? Author { get; set; }
    public string? Description { get; set; }
    public int DataVersion { get; set; }
    public int SchematicVersion { get; set; }
    public int SubVersion { get; set; }

    public int Volume => SizeX * SizeY * SizeZ;

    public int GetIndex(int x, int y, int z) => x + z * SizeX + y * SizeX * SizeZ;
}

/// <summary>
///     TCS 定制：投影预览 —— 读取、编辑并另存投影文件。
///     支持 Litematica（.litematic）、WorldEdit / Sponge（.schem，v2/v3）与原版结构（.nbt）。
/// </summary>
public static class ModSchematic
{
    public const string FormatLitematic = "litematic";
    public const string FormatSchem = "schem";
    public const string FormatStructure = "nbt";

    public const string FileFilter = "投影文件 (*.litematic;*.schem;*.nbt)|*.litematic;*.schem;*.nbt|Litematica 投影 (*.litematic)|*.litematic|Sponge 投影 (*.schem)|*.schem|原版结构 (*.nbt)|*.nbt|所有文件 (*.*)|*.*";

    #region 读取

    public static bool IsSupportedFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".litematic" or ".schem" or ".nbt";
    }

    public static SchematicData Load(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var data = ext switch
        {
            ".litematic" => LoadLitematic(path),
            ".schem" => LoadSchem(path),
            ".nbt" => LoadStructure(path),
            _ => throw new NotSupportedException("暂不支持这种投影格式：" + ext)
        };
        data.FilePath = path;
        data.Title = string.IsNullOrWhiteSpace(data.Title)
            ? Path.GetFileNameWithoutExtension(path)
            : data.Title!.Trim();
        return data;
    }

    private static NbtCompound ReadRoot(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var file = new NbtFile();
        file.LoadFromStream(fs, NbtCompression.AutoDetect);
        return file.RootTag;
    }

    private static SchematicData LoadLitematic(string path)
    {
        var root = ReadRoot(path);
        var data = new SchematicData
        {
            Format = FormatLitematic,
            SchematicVersion = GetInt(root, "Version") ?? 0,
            SubVersion = GetInt(root, "SubVersion") ?? 0,
            DataVersion = GetInt(root, "MinecraftDataVersion") ?? 0
        };

        var meta = root.Get<NbtCompound>("Metadata");
        if (meta is not null)
        {
            data.Title = Clean(meta.Get<NbtString>("Name")?.Value);
            data.Author = Clean(meta.Get<NbtString>("Author")?.Value);
            data.Description = Clean(meta.Get<NbtString>("Description")?.Value);
        }

        var regions = root.Get<NbtCompound>("Regions") ?? throw new InvalidDataException("litematic 文件里没有 Regions");
        var regionList = new List<(int minX, int minY, int minZ, int sx, int sy, int sz, List<string> palette, long[] states)>();
        var gMinX = int.MaxValue;
        var gMinY = int.MaxValue;
        var gMinZ = int.MaxValue;
        var gMaxX = int.MinValue;
        var gMaxY = int.MinValue;
        var gMaxZ = int.MinValue;

        foreach (var tag in regions)
        {
            if (tag is not NbtCompound region) continue;
            var posTag = region.Get<NbtCompound>("Position") ?? throw new InvalidDataException("litematic 区域缺少 Position");
            var sizeTag = region.Get<NbtCompound>("Size") ?? throw new InvalidDataException("litematic 区域缺少 Size");
            var px = GetInt(posTag, "x") ?? 0;
            var py = GetInt(posTag, "y") ?? 0;
            var pz = GetInt(posTag, "z") ?? 0;
            var rx = GetInt(sizeTag, "x") ?? 0;
            var ry = GetInt(sizeTag, "y") ?? 0;
            var rz = GetInt(sizeTag, "z") ?? 0;
            if (rx == 0 || ry == 0 || rz == 0) continue;

            // 负尺寸表示从 Position 往负方向延伸；换算成最小角 + 绝对尺寸
            var endX = rx >= 0 ? rx - 1 : rx + 1;
            var endY = ry >= 0 ? ry - 1 : ry + 1;
            var endZ = rz >= 0 ? rz - 1 : rz + 1;
            var minX = px + Math.Min(0, endX);
            var minY = py + Math.Min(0, endY);
            var minZ = pz + Math.Min(0, endZ);
            var ax = Math.Abs(rx);
            var ay = Math.Abs(ry);
            var az = Math.Abs(rz);

            var paletteTag = region.Get<NbtList>("BlockStatePalette") ?? throw new InvalidDataException("litematic 区域缺少 BlockStatePalette");
            var palette = new List<string>();
            foreach (var p in paletteTag)
            {
                if (p is not NbtCompound entry) continue;
                var rawName = entry.Get<NbtString>("Name")?.Value ?? "minecraft:air";
                palette.Add(CombineState(rawName, entry.Get<NbtCompound>("Properties")));
            }
            if (palette.Count == 0) palette.Add("minecraft:air");

            var states = region.Get<NbtLongArray>("BlockStates")?.Value ?? Array.Empty<long>();
            regionList.Add((minX, minY, minZ, ax, ay, az, palette, states));

            gMinX = Math.Min(gMinX, minX);
            gMinY = Math.Min(gMinY, minY);
            gMinZ = Math.Min(gMinZ, minZ);
            gMaxX = Math.Max(gMaxX, minX + ax - 1);
            gMaxY = Math.Max(gMaxY, minY + ay - 1);
            gMaxZ = Math.Max(gMaxZ, minZ + az - 1);
        }

        if (regionList.Count == 0) throw new InvalidDataException("litematic 文件里没有可用的区域");
        data.SizeX = gMaxX - gMinX + 1;
        data.SizeY = gMaxY - gMinY + 1;
        data.SizeZ = gMaxZ - gMinZ + 1;
        data.Blocks = new int[data.Volume];

        var globalPalette = new List<string>();
        var paletteIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var region in regionList)
        {
            var volume = region.sx * region.sy * region.sz;
            var bits = Math.Max(2, RequiredBits(region.palette.Count));
            int[] values;
            if (!TryDecodeTight(region.states, bits, volume, region.palette.Count, out values) &&
                !TryDecodeAligned(region.states, bits, volume, region.palette.Count, out values))
                throw new InvalidDataException("无法解析 litematic 的 BlockStates 数据（可能是未知的压缩方式）");

            for (var i = 0; i < volume; i++)
            {
                var lx = i % region.sx;
                var lz = i / region.sx % region.sz;
                var ly = i / (region.sx * region.sz);
                var wx = lx + region.minX - gMinX;
                var wy = ly + region.minY - gMinY;
                var wz = lz + region.minZ - gMinZ;
                var state = region.palette[values[i]];
                if (!paletteIndex.TryGetValue(state, out var pi))
                {
                    pi = globalPalette.Count;
                    globalPalette.Add(state);
                    paletteIndex[state] = pi;
                }
                data.Blocks[wx + wz * data.SizeX + wy * data.SizeX * data.SizeZ] = pi;
            }
        }

        data.Palette = globalPalette;
        return data;
    }

    private static SchematicData LoadSchem(string path)
    {
        var root = ReadRoot(path);
        var schem = root.Get<NbtCompound>("Schematic") ?? root;
        var version = GetInt(schem, "Version") ?? 0;
        var data = new SchematicData
        {
            Format = FormatSchem,
            SchematicVersion = version,
            DataVersion = GetInt(schem, "DataVersion") ?? 0
        };

        var meta = schem.Get<NbtCompound>("Metadata");
        if (meta is not null)
        {
            data.Title = Clean(meta.Get<NbtString>("Name")?.Value);
            data.Author = Clean(meta.Get<NbtString>("Author")?.Value);
            data.Description = Clean(meta.Get<NbtString>("Description")?.Value);
        }

        NbtCompound paletteTag;
        byte[] blockData;
        if (schem.Get<NbtCompound>("Blocks") is { } blocksTag)
        {
            // Sponge v3
            paletteTag = blocksTag.Get<NbtCompound>("Palette") ?? throw new InvalidDataException("schem 缺少 Blocks.Palette");
            blockData = blocksTag.Get<NbtByteArray>("Data")?.Value ?? Array.Empty<byte>();
        }
        else
        {
            // Sponge v2
            paletteTag = schem.Get<NbtCompound>("Palette") ?? throw new InvalidDataException("schem 缺少 Palette");
            blockData = schem.Get<NbtByteArray>("BlockData")?.Value ?? Array.Empty<byte>();
        }

        data.SizeX = GetInt(schem, "Width") ?? 0;
        data.SizeY = GetInt(schem, "Height") ?? 0;
        data.SizeZ = GetInt(schem, "Length") ?? 0;
        var volume = data.Volume;
        if (volume <= 0) throw new InvalidDataException("schem 尺寸无效");

        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var maxId = 0;
        foreach (var t in paletteTag)
        {
            if (t is not NbtInt ni) continue;
            ids[t.Name] = ni.Value;
            if (ni.Value > maxId) maxId = ni.Value;
        }
        data.Palette = Enumerable.Repeat("minecraft:air", maxId + 1).ToList();
        foreach (var kv in ids)
            if (kv.Value >= 0 && kv.Value < data.Palette.Count)
                data.Palette[kv.Value] = NormalizeStateName(kv.Key);

        data.Blocks = new int[volume];
        var cursor = 0;
        for (var i = 0; i < volume; i++)
        {
            var value = 0;
            var shift = 0;
            while (true)
            {
                if (cursor >= blockData.Length)
                    throw new InvalidDataException("schem 的 BlockData 不完整");
                var b = blockData[cursor++];
                value |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
                if (shift > 35) throw new InvalidDataException("schem 的 BlockData 数据损坏");
            }
            data.Blocks[i] = value >= 0 && value < data.Palette.Count ? value : 0;
        }

        return data;
    }

    private static SchematicData LoadStructure(string path)
    {
        var root = ReadRoot(path);
        var data = new SchematicData { Format = FormatStructure, DataVersion = GetInt(root, "DataVersion") ?? 0 };
        var sizeTag = root.Get<NbtList>("size") ?? throw new InvalidDataException("结构文件缺少 size");
        var size = sizeTag.ToArray().Select(t => t.IntValue).ToArray();
        if (size.Length < 3) throw new InvalidDataException("结构文件的 size 无效");
        data.SizeX = size[0];
        data.SizeY = size[1];
        data.SizeZ = size[2];
        if (data.Volume <= 0) throw new InvalidDataException("结构文件尺寸无效");

        var paletteTag = root.Get<NbtList>("palette") ?? throw new InvalidDataException("结构文件缺少 palette");
        foreach (var p in paletteTag)
        {
            if (p is not NbtCompound entry) continue;
            var rawName = entry.Get<NbtString>("Name")?.Value ?? "minecraft:air";
            data.Palette.Add(CombineState(rawName, entry.Get<NbtCompound>("Properties")));
        }
        if (data.Palette.Count == 0) data.Palette.Add("minecraft:air");

        data.Blocks = new int[data.Volume];
        var blocksTag = root.Get<NbtList>("blocks") ?? throw new InvalidDataException("结构文件缺少 blocks");
        foreach (var tag in blocksTag)
        {
            if (tag is not NbtCompound b) continue;
            var pos = b.Get<NbtList>("pos")?.ToArray().Select(t => t.IntValue).ToArray();
            if (pos is null || pos.Length < 3) continue;
            var state = GetInt(b, "state") ?? 0;
            if (state < 0 || state >= data.Palette.Count) state = 0;
            var x = pos[0];
            var y = pos[1];
            var z = pos[2];
            if (x < 0 || y < 0 || z < 0 || x >= data.SizeX || y >= data.SizeY || z >= data.SizeZ) continue;
            data.Blocks[x + z * data.SizeX + y * data.SizeX * data.SizeZ] = state;
        }

        foreach (var t in root)
        {
            if (t.Name == "author")
            {
                data.Author = Clean(t.StringValue);
                break;
            }
        }

        return data;
    }

    #endregion

    #region 保存

    public static void Save(SchematicData data, string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".schem")
            SaveSchem(data, path);
        else if (ext == ".litematic")
            SaveLitematic(data, path);
        else
            throw new NotSupportedException("只能另存为 .litematic 或 .schem");
    }

    private static void SaveLitematic(SchematicData data, string path)
    {
        var compact = Compact(data);
        var paletteCount = compact.Palette.Count;
        var bits = Math.Max(2, RequiredBits(paletteCount));

        // 按 TightLongBackedIntArray 的规则打包：连续 LSB-first 比特流，条目可跨 long
        var longs = new List<long>();
        UInt128 acc = 0;
        var have = 0;
        foreach (var id in compact.Blocks)
        {
            acc |= (UInt128)(uint)id << have;
            have += bits;
            while (have >= 64)
            {
                longs.Add((long)(ulong)acc);
                acc >>= 64;
                have -= 64;
            }
        }
        if (have > 0) longs.Add((long)(ulong)acc);

        var palette = new NbtList("BlockStatePalette", NbtTagType.Compound);
        foreach (var state in compact.Palette)
        {
            var (name, props) = SplitState(state);
            var entry = new NbtCompound();
            entry.Add(new NbtString("Name", name));
            if (props.Count > 0)
            {
                var propsTag = new NbtCompound("Properties");
                foreach (var (key, value) in props) propsTag.Add(new NbtString(key, value));
                entry.Add(propsTag);
            }
            palette.Add(entry);
        }

        var version = data.Format == FormatLitematic && data.SchematicVersion > 0
            ? data.SchematicVersion
            : (data.DataVersion >= 3837 ? 7 : 6);
        var subVersion = data.Format == FormatLitematic && data.SchematicVersion == version ? data.SubVersion : (version >= 6 ? 1 : 0);

        var pos = new NbtCompound("Position");
        pos.Add(new NbtInt("x", 0));
        pos.Add(new NbtInt("y", 0));
        pos.Add(new NbtInt("z", 0));
        var size = new NbtCompound("Size");
        size.Add(new NbtInt("x", compact.SizeX));
        size.Add(new NbtInt("y", compact.SizeY));
        size.Add(new NbtInt("z", compact.SizeZ));

        var region = new NbtCompound { Name = "Unnamed" };
        region.Add(new NbtInt("DataVersion", compact.DataVersion));
        region.Add(palette);
        region.Add(new NbtLongArray("BlockStates", longs.ToArray()));
        region.Add(pos);
        region.Add(size);
        region.Add(new NbtList("TileEntities", NbtTagType.Compound));
        region.Add(new NbtList("PendingBlockTicks", NbtTagType.Compound));
        region.Add(new NbtList("PendingFluidTicks", NbtTagType.Compound));
        region.Add(new NbtList("Entities", NbtTagType.Compound));

        var regions = new NbtCompound("Regions");
        regions.Add(region);

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var enclosing = new NbtCompound("EnclosingSize");
        enclosing.Add(new NbtInt("x", compact.SizeX));
        enclosing.Add(new NbtInt("y", compact.SizeY));
        enclosing.Add(new NbtInt("z", compact.SizeZ));
        var meta = new NbtCompound("Metadata");
        meta.Add(new NbtLong("TimeCreated", now));
        meta.Add(new NbtLong("TimeModified", now));
        meta.Add(enclosing);
        meta.Add(new NbtString("Description", compact.Description ?? ""));
        meta.Add(new NbtInt("RegionCount", 1));
        meta.Add(new NbtInt("TotalBlocks", compact.Blocks.Count(i => !IsAir(compact.Palette[i]))));
        meta.Add(new NbtString("Author", compact.Author ?? ""));
        meta.Add(new NbtInt("TotalVolume", compact.Volume));
        meta.Add(new NbtString("Name", compact.Title ?? Path.GetFileNameWithoutExtension(path)));

        var root = new NbtCompound("");
        root.Add(new NbtInt("MinecraftDataVersion", compact.DataVersion > 0 ? compact.DataVersion : 4438));
        root.Add(new NbtInt("Version", version));
        if (subVersion > 0) root.Add(new NbtInt("SubVersion", subVersion));
        root.Add(meta);
        root.Add(regions);

        var nbtFile = new NbtFile(root);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        nbtFile.SaveToStream(fs, NbtCompression.GZip);
    }

    private static void SaveSchem(SchematicData data, string path)
    {
        var compact = Compact(data);
        var bytes = new List<byte>();
        foreach (var id in compact.Blocks)
        {
            var v = (uint)id;
            while (v >= 0x80)
            {
                bytes.Add((byte)(v | 0x80));
                v >>= 7;
            }
            bytes.Add((byte)v);
        }

        var palette = new NbtCompound("Palette");
        for (var i = 0; i < compact.Palette.Count; i++)
            palette.Add(new NbtInt(compact.Palette[i], i));

        var offset = new NbtIntArray("Offset", new[] { 0, 0, 0 });
        var schem = new NbtCompound("Schematic");
        schem.Add(new NbtInt("Version", 2));
        schem.Add(new NbtInt("DataVersion", compact.DataVersion));
        schem.Add(new NbtShort("Width", (short)compact.SizeX));
        schem.Add(new NbtShort("Height", (short)compact.SizeY));
        schem.Add(new NbtShort("Length", (short)compact.SizeZ));
        schem.Add(offset);
        schem.Add(palette);
        schem.Add(new NbtByteArray("BlockData", bytes.ToArray()));
        schem.Add(new NbtList("BlockEntities", NbtTagType.Compound));

        var root = new NbtCompound("");
        root.Add(schem);

        var nbtFile = new NbtFile(root);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        nbtFile.SaveToStream(fs, NbtCompression.GZip);
    }

    /// <summary>把调色板里没用到的项去掉（替换方块后可能会有残留）。</summary>
    public static SchematicData Compact(SchematicData data)
    {
        var map = new int[data.Palette.Count];
        Array.Fill(map, -1);
        var newPalette = new List<string>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < data.Palette.Count; i++)
        {
            if (!index.TryGetValue(data.Palette[i], out var ni))
            {
                ni = newPalette.Count;
                newPalette.Add(data.Palette[i]);
                index[data.Palette[i]] = ni;
            }
            map[i] = ni;
        }

        var used = new bool[newPalette.Count];
        foreach (var b in data.Blocks) used[map[b]] = true;
        var remap = new int[newPalette.Count];
        var resultPalette = new List<string>();
        for (var i = 0; i < newPalette.Count; i++)
        {
            if (!used[i]) continue;
            remap[i] = resultPalette.Count;
            resultPalette.Add(newPalette[i]);
        }
        if (resultPalette.Count == 0)
        {
            resultPalette.Add("minecraft:air");
            remap[0] = 0;
        }

        var blocks = new int[data.Blocks.Length];
        for (var i = 0; i < blocks.Length; i++) blocks[i] = remap[map[data.Blocks[i]]];

        return new SchematicData
        {
            FilePath = data.FilePath,
            Format = data.Format,
            SizeX = data.SizeX,
            SizeY = data.SizeY,
            SizeZ = data.SizeZ,
            Palette = resultPalette,
            Blocks = blocks,
            Title = data.Title,
            Author = data.Author,
            Description = data.Description,
            DataVersion = data.DataVersion,
            SchematicVersion = data.SchematicVersion,
            SubVersion = data.SubVersion
        };
    }

    #endregion

    #region 编辑辅助

    public static int CountNonAir(SchematicData data) => data.Blocks.Count(i => !IsAir(data.Palette[i]));

    /// <summary>按方块 ID（忽略方块状态）汇总材料数量。</summary>
    public static List<(string Id, int Count)> GetMaterials(SchematicData data)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in data.Blocks)
        {
            var id = GetBaseId(data.Palette[b]);
            if (IsAir(id)) continue;
            counts[id] = counts.GetValueOrDefault(id) + 1;
        }
        return counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>
    ///     把全部 <paramref name="fromBaseId" /> 的方块替换成 <paramref name="toState" />。
    ///     返回被替换的数量。
    /// </summary>
    public static int ReplaceBaseId(SchematicData data, string fromBaseId, string toState)
    {
        var paletteIdx = data.Palette.FindIndex(s => string.Equals(s, toState, StringComparison.OrdinalIgnoreCase));
        if (paletteIdx < 0)
        {
            paletteIdx = data.Palette.Count;
            data.Palette.Add(toState);
        }

        var replaced = 0;
        for (var i = 0; i < data.Blocks.Length; i++)
        {
            if (string.Equals(GetBaseId(data.Palette[data.Blocks[i]]), fromBaseId, StringComparison.OrdinalIgnoreCase))
            {
                data.Blocks[i] = paletteIdx;
                replaced++;
            }
        }

        return replaced;
    }

    public static SchematicData Clone(SchematicData data) => new()
    {
        FilePath = data.FilePath,
        Format = data.Format,
        SizeX = data.SizeX,
        SizeY = data.SizeY,
        SizeZ = data.SizeZ,
        Palette = new List<string>(data.Palette),
        Blocks = (int[])data.Blocks.Clone(),
        Title = data.Title,
        Author = data.Author,
        Description = data.Description,
        DataVersion = data.DataVersion,
        SchematicVersion = data.SchematicVersion,
        SubVersion = data.SubVersion
    };

    #endregion

    #region 方块状态字符串

    public static string GetBaseId(string state)
    {
        var i = state.IndexOf('[');
        return i < 0 ? state : state[..i];
    }

    public static string GetShortId(string state)
    {
        var id = GetBaseId(state);
        return id.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase) ? id["minecraft:".Length..] : id;
    }

    public static bool IsAir(string state)
    {
        var id = GetBaseId(state);
        if (id.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase)) id = id["minecraft:".Length..];
        return id is "air" or "cave_air" or "void_air" or "structure_void";
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int RequiredBits(int paletteCount)
    {
        var bits = 2;
        while ((1 << bits) < paletteCount) bits++;
        return bits;
    }

    private static string CombineState(string name, NbtCompound? props)
    {
        if (props is null) return name;
        var parts = new List<string>();
        foreach (var tag in props)
        {
            var value = tag switch
            {
                NbtString s => s.Value,
                NbtByte b => b.Value != 0 ? "true" : "false",
                NbtInt i => i.Value.ToString(),
                _ => tag.StringValue
            };
            parts.Add(tag.Name + "=" + value);
        }
        return parts.Count == 0 ? name : name + "[" + string.Join(",", parts) + "]";
    }

    private static string NormalizeStateName(string state)
    {
        state = state.Trim();
        if (state.Length == 0) return "minecraft:air";
        return state.Contains(':') ? state : "minecraft:" + state;
    }

    private static (string Name, List<(string Key, string Value)> Props) SplitState(string state)
    {
        var props = new List<(string, string)>();
        var idx = state.IndexOf('[');
        if (idx < 0) return (state, props);
        var name = state[..idx].Trim();
        var rest = state[(idx + 1)..].Trim();
        if (rest.EndsWith(']')) rest = rest[..^1];
        foreach (var pair in rest.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            props.Add((pair[..eq].Trim(), pair[(eq + 1)..].Trim()));
        }
        return (name, props);
    }

    /// <summary>把用户输入的方块 ID 规整成 "minecraft:xxx[prop=value,...]"。输入不合法时返回 false。</summary>
    public static bool TryNormalizeState(string input, out string state)
    {
        state = "";
        var text = input.Trim();
        if (text.Length == 0) return false;
        var idx = text.IndexOf('[');
        var id = (idx < 0 ? text : text[..idx]).Trim().ToLowerInvariant();
        if (id.Length == 0) return false;
        if (!id.Contains(':')) id = "minecraft:" + id;
        foreach (var c in id)
            if (!(char.IsLetterOrDigit(c) || c is '_' or ':' or '.' or '-')) return false;

        if (idx < 0)
        {
            state = id;
            return true;
        }

        var rest = text[idx..].Trim();
        if (!rest.StartsWith('[') || !rest.EndsWith(']')) return false;
        var inner = rest[1..^1].Trim();
        if (inner.Length == 0) return false;
        var parts = new List<string>();
        foreach (var pair in inner.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0) return false;
            var key = pair[..eq].Trim().ToLowerInvariant();
            var value = pair[(eq + 1)..].Trim().ToLowerInvariant();
            if (key.Length == 0 || value.Length == 0) return false;
            foreach (var c in key + value)
                if (!(char.IsLetterOrDigit(c) || c is '_' or '-' or '.')) return false;
            parts.Add(key + "=" + value);
        }
        if (parts.Count == 0) return false;
        state = id + "[" + string.Join(",", parts) + "]";
        return true;
    }

    #endregion

    #region BlockStates 解码

    private static bool TryDecodeTight(long[] raw, int bits, int volume, int paletteCount, out int[] values)
    {
        values = new int[volume];
        var mask = (1 << bits) - 1;
        for (var i = 0; i < volume; i++)
        {
            var start = (long)i * bits;
            var li = (int)(start >> 6);
            var off = (int)(start & 63);
            if (li >= raw.Length) return false;
            var v = (int)((ulong)raw[li] >> off) & mask;
            if (off + bits > 64)
            {
                if (li + 1 >= raw.Length) return false;
                v |= (int)((ulong)raw[li + 1] << (64 - off)) & mask;
            }
            if (v >= paletteCount) return false;
            values[i] = v;
        }
        return true;
    }

    private static bool TryDecodeAligned(long[] raw, int bits, int volume, int paletteCount, out int[] values)
    {
        values = new int[volume];
        var mask = (1 << bits) - 1;
        var per = 64 / bits;
        if (per <= 0) return false;
        for (var i = 0; i < volume; i++)
        {
            var li = i / per;
            var off = i % per * bits;
            if (li >= raw.Length) return false;
            var v = (int)((ulong)raw[li] >> off) & mask;
            if (v >= paletteCount) return false;
            values[i] = v;
        }
        return true;
    }

    #endregion

    #region 配色

    private static readonly Dictionary<string, uint> KnownColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["grass_block"] = 0x8CBF52, ["dirt"] = 0x8A5A3B, ["dirt_path"] = 0xB8925B, ["coarse_dirt"] = 0x7B5237,
        ["stone"] = 0x8E8E8E, ["cobblestone"] = 0x7C7C7C, ["mossy_cobblestone"] = 0x6D7C55,
        ["stone_bricks"] = 0x7B7B7B, ["mossy_stone_bricks"] = 0x6C7A58, ["deepslate"] = 0x55555B,
        ["cobbled_deepslate"] = 0x4B4B50, ["granite"] = 0x9A6C5B, ["diorite"] = 0xC4C4C2, ["andesite"] = 0x848485,
        ["sand"] = 0xD9CD96, ["red_sand"] = 0xC06A3A, ["gravel"] = 0x8A8684, ["clay"] = 0xA0A6B0,
        ["oak_planks"] = 0xB48D58, ["spruce_planks"] = 0x6E5034, ["birch_planks"] = 0xC8B580,
        ["jungle_planks"] = 0xA57D57, ["acacia_planks"] = 0xBA5B32, ["dark_oak_planks"] = 0x4A331D,
        ["cherry_planks"] = 0xE0B7B2, ["mangrove_planks"] = 0x7A4A3C, ["bamboo_planks"] = 0xD4C36B,
        ["oak_log"] = 0x6B5233, ["spruce_log"] = 0x4B3A22, ["birch_log"] = 0xC5C1A6,
        ["jungle_log"] = 0x5A4A28, ["acacia_log"] = 0x69615A, ["dark_oak_log"] = 0x3E2E1B,
        ["cherry_log"] = 0x4F3336, ["stripped_oak_log"] = 0xB08E5C, ["stripped_spruce_log"] = 0x74582F,
        ["oak_leaves"] = 0x4E7D33, ["spruce_leaves"] = 0x3D5E2C, ["birch_leaves"] = 0x6C9354,
        ["jungle_leaves"] = 0x3F7C28, ["acacia_leaves"] = 0x62822F, ["dark_oak_leaves"] = 0x3B5D26,
        ["cherry_leaves"] = 0xE6A9C8, ["azalea_leaves"] = 0x5C8A3C, ["flowering_azalea_leaves"] = 0x6F9A4B,
        ["water"] = 0x3B72DB, ["lava"] = 0xE06B1A, ["ice"] = 0x9DC8EE, ["packed_ice"] = 0x8FB6E4,
        ["glass"] = 0xCBE8F3, ["glass_pane"] = 0xCBE8F3, ["snow"] = 0xF4F8FA, ["snow_block"] = 0xF0F4F7,
        ["white_wool"] = 0xE9EDEC, ["white_concrete"] = 0xCFD5D6, ["white_terracotta"] = 0xD1B2A1,
        ["red_wool"] = 0xA53A32, ["red_concrete"] = 0x8E2020, ["orange_wool"] = 0xD8762C,
        ["yellow_wool"] = 0xD8B52D, ["lime_wool"] = 0x6ABE2E, ["green_wool"] = 0x3E6B25,
        ["cyan_wool"] = 0x268A8B, ["light_blue_wool"] = 0x5DA8D4, ["blue_wool"] = 0x33429B,
        ["purple_wool"] = 0x6B2D9B, ["magenta_wool"] = 0xA93DA3, ["pink_wool"] = 0xD87996,
        ["brown_wool"] = 0x704528, ["gray_wool"] = 0x3A3D42, ["light_gray_wool"] = 0x8C8E8F,
        ["black_wool"] = 0x1A1A20,
        ["bricks"] = 0x975A47, ["mud_bricks"] = 0x8A6650, ["sandstone"] = 0xD8C88A,
        ["quartz_block"] = 0xE8E2D8, ["purpur_block"] = 0xA87BA8, ["netherrack"] = 0x6D2F30,
        ["nether_bricks"] = 0x2E1B1C, ["obsidian"] = 0x1B1626, ["crying_obsidian"] = 0x2B1A55,
        ["iron_block"] = 0xD8D8D8, ["gold_block"] = 0xF0C62F, ["diamond_block"] = 0x62DEDA,
        ["emerald_block"] = 0x37B45B, ["redstone_block"] = 0xA52113, ["lapis_block"] = 0x1F4A9E,
        ["coal_block"] = 0x151515, ["copper_block"] = 0xC16C4B, ["exposed_copper"] = 0xA27563,
        ["weathered_copper"] = 0x6F9C7F, ["oxidized_copper"] = 0x52A18A,
        ["terracotta"] = 0x9A5B42, ["bookshelf"] = 0x8B6B43, ["crafting_table"] = 0xA1784A,
        ["furnace"] = 0x7B7B7B, ["chest"] = 0xA97B3C, ["barrel"] = 0x8B6B45,
        ["torch"] = 0xEFC24A, ["lantern"] = 0xE6A63A, ["glowstone"] = 0xE7C572, ["sea_lantern"] = 0xBFDFDC,
        ["oak_fence"] = 0xA48350, ["oak_door"] = 0x9C7B4B, ["oak_trapdoor"] = 0x9C7B4B,
        ["ladder"] = 0xB28D5B, ["rail"] = 0x8C8E8F, ["oak_slab"] = 0xB48D58
    };

    private static readonly Dictionary<uint, Color> ColorCache = new();
    private static readonly object ColorLock = new();

    /// <summary>给方块状态取一个稳定、还算像样的预览色（找不到配色时按名字哈希）。</summary>
    public static Color GetColor(string state)
    {
        var id = GetShortId(state).ToLowerInvariant();
        if (id.Contains("stairs") || id.Contains("slab") || id.Contains("planks") || id.Contains("fence") ||
            id.Contains("door") || id.Contains("trapdoor") || id.Contains("sign") || id.Contains("button") ||
            id.Contains("pressure_plate") || id.Contains("wall") || id.Contains("boat"))
        {
            // 木制品 / 石制品：先看具体 ID，没有就退回材质名
            if (KnownColors.TryGetValue(id, out var directColor)) return FromArgb(directColor);
            foreach (var suffix in new[] { "_stairs", "_slab", "_fence", "_fence_gate", "_door", "_trapdoor", "_sign", "_button", "_pressure_plate", "_wall", "_boat", "_carpet" })
            {
                if (!id.EndsWith(suffix, StringComparison.Ordinal)) continue;
                var stem = id[..^suffix.Length];
                if (KnownColors.TryGetValue(stem + "_planks", out var pc)) return FromArgb(pc);
                if (KnownColors.TryGetValue(stem, out var c0)) return FromArgb(c0);
                if (KnownColors.TryGetValue(stem, out var c1)) return FromArgb(c1);
            }
        }
        if (KnownColors.TryGetValue(id, out var known)) return FromArgb(known);

        lock (ColorLock)
        {
            if (ColorCache.TryGetValue(HashId(id), out var color)) return color;
        }

        var hashed = HashColor(id);
        lock (ColorLock) ColorCache[HashId(id)] = hashed;
        return hashed;
    }

    private static uint HashId(string id)
    {
        var h = 2166136261u;
        foreach (var c in id)
        {
            h ^= c;
            h *= 16777619u;
        }
        return h;
    }

    private static Color FromArgb(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Color HashColor(string id)
    {
        var h = HashId(id);
        var hue = h % 360 / 360.0;
        var sat = 0.35 + ((h >> 8) & 0xFF) / 255.0 * 0.3;
        var light = 0.45 + ((h >> 16) & 0xFF) / 255.0 * 0.22;
        var c = (1 - Math.Abs(2 * light - 1)) * sat;
        var x = c * (1 - Math.Abs(hue * 6 % 2 - 1));
        var m = light - c / 2;
        double r, g, b;
        var sector = (int)(hue * 6) % 6;
        switch (sector)
        {
            case 0: r = c; g = x; b = 0; break;
            case 1: r = x; g = c; b = 0; break;
            case 2: r = 0; g = c; b = x; break;
            case 3: r = 0; g = x; b = c; break;
            case 4: r = x; g = 0; b = c; break;
            default: r = c; g = 0; b = x; break;
        }
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    #endregion

    #region NBT 取值辅助

    private static int? GetInt(NbtCompound compound, string key)
    {
        var tag = compound.Get(key);
        return tag switch
        {
            NbtInt i => i.Value,
            NbtShort s => s.Value,
            NbtByte b => b.Value,
            NbtLong l => (int)l.Value,
            _ => null
        };
    }

    #endregion
}
