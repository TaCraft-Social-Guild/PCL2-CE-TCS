using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL.Core.App.Localization;

namespace PCL;

/// <summary>TCS 定制：投影预览里的一小块面（来自方块模型 elements）。坐标是方块内 0..1 的局部坐标。</summary>
public sealed class SchematicQuad
{
    public double[] P { get; } = new double[12];
    public double[] Uv { get; } = new double[8];
    public string Texture { get; set; } = "";
    public bool Tint { get; set; }
    public double Nx { get; set; }
    public double Ny { get; set; }
    public double Nz { get; set; }
}

/// <summary>
///     TCS 定制：投影预览的方块贴图。
///     从 Minecraft 客户端 jar 里读取 blockstates / models 找到方块对应的贴图，
///     读不到就返回 null，由 3D 预览退回纯色。
/// </summary>
public static class ModSchematicTextures
{
    private const int TileSize = 16;

    private static ZipArchive? _zip;
    private static bool _searched;
    private static readonly Dictionary<string, (string? Top, string? Side, string? Bottom)> FaceCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, byte[]?> TileCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Lock = new();

    public static bool Available => _zip is not null;

    #region 定位客户端 jar

    private static void _EnsureZip()
    {
        if (_searched) return;
        _searched = true;
        try
        {
            var candidates = new List<string>();
            var selected = ModInstanceList.McMcInstanceSelected;
            if (selected is not null && !string.IsNullOrWhiteSpace(selected.PathInstance))
                candidates.Add(Path.Combine(selected.PathInstance, selected.Name + ".jar"));

            // 收集所有可能装着客户端 jar 的 Minecraft 文件夹（当前选中 + 文件夹列表 + 默认目录）
            foreach (var folder in _GetMcFolders())
            {
                var versions = Path.Combine(folder, "versions");
                if (!Directory.Exists(versions)) continue;
                foreach (var dir in Directory.EnumerateDirectories(versions))
                {
                    try
                    {
                        candidates.AddRange(Directory.EnumerateFiles(dir, "*.jar", SearchOption.TopDirectoryOnly));
                    }
                    catch
                    {
                        // 忽略
                    }
                }
            }

            foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    if (new FileInfo(path).Length < 4 * 1024 * 1024) continue;
                    var zip = ZipFile.OpenRead(path);
                    if (zip.GetEntry("assets/minecraft/textures/block/stone.png") is null ||
                        zip.GetEntry("assets/minecraft/blockstates/stone.json") is null)
                    {
                        zip.Dispose();
                        continue;
                    }
                    _zip = zip;
                    ModBase.Log("[Schematic] 3D 预览贴图来源：" + path, ModBase.LogLevel.Debug);
                    break;
                }
                catch
                {
                    // 不是有效的 jar，继续找
                }
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 查找客户端贴图失败", ModBase.LogLevel.Debug);
        }
    }

    private static List<string> _GetMcFolders()
    {
        var folders = new List<string>();
        try
        {
            if (!string.IsNullOrWhiteSpace(ModFolder.mcFolderSelected)) folders.Add(ModFolder.mcFolderSelected);
            foreach (var f in ModFolder.mcFolderList)
                if (!string.IsNullOrWhiteSpace(f?.Location)) folders.Add(f.Location);
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft"));
        }
        catch
        {
            // 忽略
        }
        return folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? _ReadText(string entryPath)
    {
        try
        {
            var entry = _zip?.GetEntry(entryPath);
            if (entry is null) return null;
            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    private static JsonNode? _ReadJson(string entryPath)
    {
        var text = _ReadText(entryPath);
        if (text is null) return null;
        try
        {
            return JsonNode.Parse(text);
        }
        catch
        {
            return null;
        }
    }

    private static bool _HasTexture(string name) =>
        _zip?.GetEntry("assets/minecraft/textures/block/" + name + ".png") is not null;

    #endregion

    #region 方块 → 贴图名

    /// <summary>返回某个方块状态在顶面 / 侧面 / 底面上应使用的贴图名（不带路径）。</summary>
    public static (string? Top, string? Side, string? Bottom) GetFaceTextures(string state)
    {
        lock (Lock)
        {
            if (FaceCache.TryGetValue(state, out var cached)) return cached;
        }

        (string? Top, string? Side, string? Bottom) result = (null, null, null);
        try
        {
            _EnsureZip();
            if (_zip is not null) result = _ResolveFromModels(state);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 解析方块贴图失败：" + state, ModBase.LogLevel.Debug);
        }

        lock (Lock) FaceCache[state] = result;
        return result;
    }

    private static (string? Top, string? Side, string? Bottom) _ResolveFromModels(string state)
    {
        var idx = state.IndexOf('[');
        var id = (idx < 0 ? state : state[..idx]).Trim();
        if (id.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase)) id = id["minecraft:".Length..];
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var inner = state[(idx + 1)..].TrimEnd(']');
            foreach (var pair in inner.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0) props[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
            }
        }

        var model = _FindModel(id, props);
        if (model is null) return (null, null, null);
        var textures = _CollectModelTextures(model);
        if (textures.Count == 0) return (null, null, null);

        string? Pick(string[] order)
        {
            foreach (var key in order)
            {
                if (!textures.TryGetValue(key, out var raw)) continue;
                var name = _ResolveTexture(raw, textures, 0);
                if (name is not null && _HasTexture(name)) return name;
            }
            // 兜底：任意一个能用的贴图（跳过 particle）
            foreach (var kv in textures)
            {
                if (kv.Key.Equals("particle", StringComparison.OrdinalIgnoreCase)) continue;
                var name = _ResolveTexture(kv.Value, textures, 0);
                if (name is not null && _HasTexture(name)) return name;
            }
            return null;
        }

        var side = Pick(new[] { "side", "front", "north", "texture", "all", "wall", "pane", "crop", "plant", "lantern", "hook", "log", "wool", "base", "lever", "top", "end", "up" });
        var top = Pick(new[] { "top", "end", "up", "side", "front", "texture", "all" });
        var bottom = Pick(new[] { "bottom", "down", "end", "top", "side", "texture", "all" });
        if (top is null && side is null && bottom is null) return (null, null, null);
        return (top ?? side, side ?? top, bottom ?? side);
    }

    private static string? _FindModel(string id, Dictionary<string, string> props)
    {
        var bs = _ReadJson("assets/minecraft/blockstates/" + id + ".json");
        if (bs is not JsonObject obj) return null;

        JsonNode? variant = null;
        if (obj["variants"] is JsonObject variants)
        {
            JsonNode? first = null;
            foreach (var kv in variants)
            {
                first ??= kv.Value;
                var conds = kv.Key.Split(',', StringSplitOptions.RemoveEmptyEntries);
                var match = true;
                foreach (var cond in conds)
                {
                    var eq = cond.IndexOf('=');
                    if (eq <= 0) continue;
                    var key = cond[..eq].Trim();
                    var value = cond[(eq + 1)..].Trim();
                    if (!props.TryGetValue(key, out var actual) ||
                        !string.Equals(actual, value, StringComparison.OrdinalIgnoreCase))
                    {
                        match = false;
                        break;
                    }
                }
                if (!match) continue;
                variant = kv.Value;
                break;
            }
            variant ??= first;
        }
        else if (obj["multipart"] is JsonArray multipart && multipart.Count > 0)
        {
            variant = multipart[0]?["apply"];
        }

        if (variant is JsonArray array)
            variant = array.Count > 0 ? array[0] : null;
        var model = variant?["model"]?.GetValue<string>();
        return model is null ? null : _NormalizeModelPath(model);
    }

    private static string _NormalizeModelPath(string model)
    {
        model = model.Replace("minecraft:", "");
        if (model.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) return model["models/".Length..];
        return model;
    }

    private static Dictionary<string, string> _CollectModelTextures(string model)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _CollectModelTextures(model, result, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
        return result;
    }

    private static void _CollectModelTextures(string model, Dictionary<string, string> into, HashSet<string> seen, int depth)
    {
        if (depth > 10 || !seen.Add(model)) return;
        var node = _ReadJson("assets/minecraft/models/" + model + ".json");
        if (node is not JsonObject obj) return;

        if (obj["parent"] is JsonValue pv && pv.TryGetValue<string>(out var parent) && !string.IsNullOrWhiteSpace(parent))
            _CollectModelTextures(_NormalizeModelPath(parent), into, seen, depth + 1);

        if (obj["textures"] is JsonObject textures)
        {
            foreach (var kv in textures)
            {
                var sprite = _ExtractSprite(kv.Value);
                if (sprite is not null) into[kv.Key] = sprite;
            }
        }
    }

    private static string? _ExtractSprite(JsonNode? node)
    {
        if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        if (node is JsonObject o && o["sprite"] is JsonValue sv && sv.TryGetValue<string>(out var ss)) return ss;
        return null;
    }

    private static string? _ResolveTexture(string raw, Dictionary<string, string> textures, int depth)
    {
        if (depth > 8 || string.IsNullOrEmpty(raw)) return null;
        if (raw.StartsWith('#'))
        {
            var key = raw[1..];
            return textures.TryGetValue(key, out var next) ? _ResolveTexture(next, textures, depth + 1) : null;
        }

        var value = raw.Replace("minecraft:", "");
        if (value.StartsWith("block/", StringComparison.OrdinalIgnoreCase)) value = value["block/".Length..];
        else if (value.Contains('/')) value = value[(value.LastIndexOf('/') + 1)..];
        return value;
    }

    #endregion

    #region 方块模型几何

    private static readonly Dictionary<string, List<SchematicQuad>?> GeometryCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>取得某个方块状态对应的模型几何（方块内 0..1 坐标）；找不到模型返回 null，由预览退回方块。</summary>
    public static List<SchematicQuad>? GetGeometry(string state)
    {
        lock (Lock)
        {
            if (GeometryCache.TryGetValue(state, out var cached)) return cached;
        }

        List<SchematicQuad>? result = null;
        try
        {
            _EnsureZip();
            if (_zip is not null) result = _BuildGeometry(state);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 解析方块模型失败：" + state, ModBase.LogLevel.Debug);
        }

        lock (Lock) GeometryCache[state] = result;
        return result;
    }

    private static (string Id, Dictionary<string, string> Props) _SplitState(string state)
    {
        var idx = state.IndexOf('[');
        var id = (idx < 0 ? state : state[..idx]).Trim();
        if (id.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase)) id = id["minecraft:".Length..];
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var inner = state[(idx + 1)..].TrimEnd(']');
            foreach (var pair in inner.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0) props[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
            }
        }
        return (id, props);
    }

    private static List<SchematicQuad>? _BuildGeometry(string state)
    {
        var (id, props) = _SplitState(state);
        var bs = _ReadJson("assets/minecraft/blockstates/" + id + ".json");
        if (bs is not JsonObject obj) return null;

        var entries = new List<(string Model, double Rx, double Ry)>();
        if (obj["variants"] is JsonObject variants)
        {
            JsonNode? first = null;
            JsonNode? matched = null;
            foreach (var kv in variants)
            {
                first ??= kv.Value;
                if (_MatchConditions(kv.Key, props))
                {
                    matched = kv.Value;
                    break;
                }
            }
            _AddVariantEntry(matched ?? first, entries);
        }
        else if (obj["multipart"] is JsonArray multipart)
        {
            foreach (var part in multipart)
            {
                if (part is not JsonObject po) continue;
                if (!_MatchWhen(po["when"], props)) continue;
                var apply = po["apply"];
                if (apply is JsonArray arr)
                    foreach (var a in arr) _AddVariantEntry(a, entries);
                else
                    _AddVariantEntry(apply, entries);
            }
        }

        if (entries.Count == 0) return null;

        var quads = new List<SchematicQuad>();
        foreach (var entry in entries)
        {
            var ctx = _LoadModelContext(entry.Model);
            if (ctx is null) continue;
            _AddElementQuads(ctx.Value.Elements, ctx.Value.Textures, quads, entry.Rx, entry.Ry);
        }

        return quads.Count > 0 ? quads : null;
    }

    private static void _AddVariantEntry(JsonNode? variant, List<(string Model, double Rx, double Ry)> entries)
    {
        if (variant is JsonArray arr) variant = arr.Count > 0 ? arr[0] : null;
        if (variant is not JsonObject vo) return;
        string? model;
        try
        {
            model = vo["model"]?.GetValue<string>();
        }
        catch
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(model)) return;
        double rx = 0, ry = 0;
        try
        {
            if (vo["x"] is JsonValue xv && xv.TryGetValue<double>(out var xd)) rx = xd;
            if (vo["y"] is JsonValue yv && yv.TryGetValue<double>(out var yd)) ry = yd;
        }
        catch
        {
            // 忽略
        }
        entries.Add((_NormalizeModelPath(model), rx, ry));
    }

    private static bool _MatchConditions(string when, Dictionary<string, string> props)
    {
        foreach (var cond in when.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = cond.IndexOf('=');
            if (eq <= 0) continue;
            var key = cond[..eq].Trim();
            var value = cond[(eq + 1)..].Trim();
            if (!props.TryGetValue(key, out var actual)) return false;
            var ok = false;
            foreach (var opt in value.Split('|', StringSplitOptions.RemoveEmptyEntries))
                if (string.Equals(opt.Trim(), actual, StringComparison.OrdinalIgnoreCase)) ok = true;
            if (!ok) return false;
        }
        return true;
    }

    private static bool _MatchWhen(JsonNode? when, Dictionary<string, string> props)
    {
        if (when is null) return true;
        if (when is JsonValue wv && wv.TryGetValue<string>(out var s)) return _MatchConditions(s, props);
        if (when is not JsonObject obj) return true;

        if (obj["OR"] is JsonArray orArray)
        {
            foreach (var item in orArray)
                if (_MatchWhen(item, props)) return true;
            return false;
        }

        if (obj["AND"] is JsonArray andArray)
        {
            foreach (var item in andArray)
                if (!_MatchWhen(item, props)) return false;
            return true;
        }

        foreach (var kv in obj)
        {
            if (kv.Value is JsonValue v && v.TryGetValue<string>(out var expected))
            {
                if (!props.TryGetValue(kv.Key, out var actual)) return false;
                var ok = false;
                foreach (var opt in expected.Split('|', StringSplitOptions.RemoveEmptyEntries))
                    if (string.Equals(opt.Trim(), actual, StringComparison.OrdinalIgnoreCase)) ok = true;
                if (!ok) return false;
            }
            else if (kv.Value is JsonValue bv && bv.TryGetValue<bool>(out var b))
            {
                var actual = props.GetValueOrDefault(kv.Key) ?? "";
                if (!string.Equals(actual, b.ToString().ToLowerInvariant(), StringComparison.OrdinalIgnoreCase)) return false;
            }
            else if (kv.Value is JsonNode nested)
            {
                if (!_MatchWhen(nested, props)) return false;
            }
        }
        return true;
    }

    private static (Dictionary<string, string> Textures, JsonArray? Elements)? _LoadModelContext(string model)
    {
        var chain = new List<JsonObject>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = model;
        for (var depth = 0; depth < 12; depth++)
        {
            if (!seen.Add(current)) break;
            var node = _ReadJson("assets/minecraft/models/" + current + ".json");
            if (node is not JsonObject obj) break;
            chain.Add(obj);
            string? parent = null;
            try
            {
                if (obj["parent"] is JsonValue pv && pv.TryGetValue<string>(out var ps)) parent = ps;
            }
            catch
            {
                // 忽略
            }
            if (string.IsNullOrWhiteSpace(parent)) break;
            current = _NormalizeModelPath(parent);
        }

        if (chain.Count == 0) return null;

        var textures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            if (chain[i]["textures"] is not JsonObject tx) continue;
            foreach (var kv in tx)
            {
                var sprite = _ExtractSprite(kv.Value);
                if (sprite is not null) textures[kv.Key] = sprite;
            }
        }

        JsonArray? elements = null;
        foreach (var o in chain)
        {
            if (o["elements"] is JsonArray arr)
            {
                elements = arr;
                break;
            }
        }
        return (textures, elements);
    }

    private static void _AddElementQuads(JsonArray? elements, Dictionary<string, string> textures,
        List<SchematicQuad> quads, double rx, double ry)
    {
        if (elements is null) return;

        foreach (var node in elements)
        {
            if (node is not JsonObject e) continue;
            if (e["from"] is not JsonArray fromArr || e["to"] is not JsonArray toArr) continue;
            if (fromArr.Count < 3 || toArr.Count < 3) continue;
            double[] from, to;
            try
            {
                from = fromArr.Take(3).Select(v => v!.GetValue<double>() / 16.0).ToArray();
                to = toArr.Take(3).Select(v => v!.GetValue<double>() / 16.0).ToArray();
            }
            catch
            {
                continue;
            }

            if (e["faces"] is not JsonObject faces) continue;
            foreach (var kv in faces)
            {
                if (kv.Value is not JsonObject face) continue;
                var dir = kv.Key.ToLowerInvariant();
                string? texRef = null;
                try
                {
                    texRef = face["texture"]?.GetValue<string>();
                }
                catch
                {
                    // 忽略
                }
                if (string.IsNullOrWhiteSpace(texRef)) continue;
                var tex = _ResolveTexture(texRef, textures, 0);
                if (tex is null || !_HasTexture(tex)) continue;

                var tint = false;
                try
                {
                    if (face["tintindex"] is JsonValue tv && tv.TryGetValue<int>(out var ti) && ti >= 0) tint = true;
                }
                catch
                {
                    // 忽略
                }

                var quad = _BuildFaceQuad(dir, from, to, tex, tint);
                if (quad is null) continue;
                _RotateQuad(quad, rx, ry);
                quads.Add(quad);
            }
        }
    }

    private static SchematicQuad? _BuildFaceQuad(string dir, double[] from, double[] to, string tex, bool tint)
    {
        double x1 = from[0], y1 = from[1], z1 = from[2];
        double x2 = to[0], y2 = to[1], z2 = to[2];
        double ox, oy, oz, ux, uy, uz, vx, vy, vz, nx, ny, nz;
        double[] uv;
        switch (dir)
        {
            case "up":
                ox = x1; oy = y2; oz = z1; ux = 0; uy = 0; uz = z2 - z1; vx = x2 - x1; vy = 0; vz = 0;
                nx = 0; ny = 1; nz = 0; uv = new[] { 0d, 0, 0, 1, 1, 1, 1, 0 };
                break;
            case "down":
                ox = x1; oy = y1; oz = z1; ux = x2 - x1; uy = 0; uz = 0; vx = 0; vy = 0; vz = z2 - z1;
                nx = 0; ny = -1; nz = 0; uv = new[] { 0d, 0, 1, 0, 1, 1, 0, 1 };
                break;
            case "east":
                ox = x2; oy = y1; oz = z1; ux = 0; uy = y2 - y1; uz = 0; vx = 0; vy = 0; vz = z2 - z1;
                nx = 1; ny = 0; nz = 0; uv = new[] { 0d, 1, 0, 0, 1, 0, 1, 1 };
                break;
            case "west":
                ox = x1; oy = y1; oz = z1; ux = 0; uy = 0; uz = z2 - z1; vx = 0; vy = y2 - y1; vz = 0;
                nx = -1; ny = 0; nz = 0; uv = new[] { 0d, 1, 1, 1, 1, 0, 0, 0 };
                break;
            case "south":
                ox = x1; oy = y1; oz = z2; ux = x2 - x1; uy = 0; uz = 0; vx = 0; vy = y2 - y1; vz = 0;
                nx = 0; ny = 0; nz = 1; uv = new[] { 0d, 1, 0, 0, 1, 0, 1, 1 };
                break;
            case "north":
                ox = x1; oy = y1; oz = z1; ux = 0; uy = y2 - y1; uz = 0; vx = x2 - x1; vy = 0; vz = 0;
                nx = 0; ny = 0; nz = -1; uv = new[] { 0d, 1, 0, 0, 1, 0, 1, 1 };
                break;
            default:
                return null;
        }

        var q = new SchematicQuad { Texture = tex, Tint = tint, Nx = nx, Ny = ny, Nz = nz };
        q.P[0] = ox; q.P[1] = oy; q.P[2] = oz;
        q.P[3] = ox + ux; q.P[4] = oy + uy; q.P[5] = oz + uz;
        q.P[6] = ox + ux + vx; q.P[7] = oy + uy + vy; q.P[8] = oz + uz + vz;
        q.P[9] = ox + vx; q.P[10] = oy + vy; q.P[11] = oz + vz;
        Array.Copy(uv, q.Uv, 8);
        return q;
    }

    private static void _RotateQuad(SchematicQuad q, double rx, double ry)
    {
        if (rx == 0 && ry == 0) return;
        const double cx = 0.5, cy = 0.5, cz = 0.5;
        for (var i = 0; i < 4; i++)
        {
            var x = q.P[i * 3] - cx;
            var y = q.P[i * 3 + 1] - cy;
            var z = q.P[i * 3 + 2] - cz;
            if (rx != 0)
            {
                var a = rx * Math.PI / 180;
                var c = Math.Cos(a);
                var s = Math.Sin(a);
                var ny = y * c - z * s;
                var nz = y * s + z * c;
                y = ny;
                z = nz;
            }
            if (ry != 0)
            {
                var a = ry * Math.PI / 180;
                var c = Math.Cos(a);
                var s = Math.Sin(a);
                var nx2 = x * c - z * s;
                var nz2 = x * s + z * c;
                x = nx2;
                z = nz2;
            }
            q.P[i * 3] = x + cx;
            q.P[i * 3 + 1] = y + cy;
            q.P[i * 3 + 2] = z + cz;
        }

        var nxx = q.Nx;
        var nyy = q.Ny;
        var nzz = q.Nz;
        if (rx != 0)
        {
            var a = rx * Math.PI / 180;
            var c = Math.Cos(a);
            var s = Math.Sin(a);
            var t = nyy * c - nzz * s;
            nzz = nyy * s + nzz * c;
            nyy = t;
        }
        if (ry != 0)
        {
            var a = ry * Math.PI / 180;
            var c = Math.Cos(a);
            var s = Math.Sin(a);
            var t = nxx * c - nzz * s;
            nzz = nxx * s + nzz * c;
            nxx = t;
        }
        q.Nx = nxx;
        q.Ny = nyy;
        q.Nz = nzz;
    }

    #endregion

    #region 方块名称与列表

    private static readonly Dictionary<string, Dictionary<string, string>?> LangCache = new();
    private static readonly Dictionary<string, string> DisplayNameCache = new(StringComparer.OrdinalIgnoreCase);

    private static string _McLangFile()
    {
        var code = LocalizationService.DefaultLanguageCode;
        try
        {
            code = LocalizationService.CurrentLanguage.Code;
        }
        catch
        {
            // 忽略
        }
        return code switch
        {
            "zh-TW" => "zh_tw",
            "en-US" => "en_us",
            "en-GB" => "en_gb",
            _ => "zh_cn"
        };
    }

    private static Dictionary<string, string>? _GetLang()
    {
        _EnsureZip();
        if (_zip is null) return null;
        var file = _McLangFile();
        lock (Lock)
        {
            if (LangCache.TryGetValue(file, out var cached)) return cached;
        }

        Dictionary<string, string>? dict = null;
        try
        {
            var text = _ReadText("assets/minecraft/lang/" + file + ".json");
            if (text is null) text = _ReadLangFromAssets(file);
            if (text is null && file != "en_us") text = _ReadText("assets/minecraft/lang/en_us.json");
            if (text is not null && JsonNode.Parse(text) is JsonObject node)
            {
                dict = new Dictionary<string, string>(node.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var kv in node)
                    if (kv.Value is JsonValue v && v.TryGetValue<string>(out var s)) dict[kv.Key] = s;
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 读取方块名称失败", ModBase.LogLevel.Debug);
        }

        lock (Lock) LangCache[file] = dict;
        return dict;
    }

    /// <summary>语言文件（zh_cn 等）在客户端 jar 里没有，要按 assets 索引到 objects 里找。</summary>
    private static string? _ReadLangFromAssets(string mcLangFile)
    {
        try
        {
            foreach (var folder in _GetMcFolders())
            {
                var assets = Path.Combine(folder, "assets");
                var indexes = Path.Combine(assets, "indexes");
                if (!Directory.Exists(indexes)) continue;
                foreach (var idxFile in Directory.EnumerateFiles(indexes, "*.json")
                             .OrderByDescending(f => File.GetLastWriteTimeUtc(f)))
                {
                    try
                    {
                        if (JsonNode.Parse(File.ReadAllText(idxFile)) is not JsonObject node) continue;
                        var hash = node["objects"]?["minecraft/lang/" + mcLangFile + ".json"]?["hash"]?.GetValue<string>();
                        if (string.IsNullOrWhiteSpace(hash) || hash.Length < 2) continue;
                        var objectPath = Path.Combine(assets, "objects", hash[..2], hash);
                        if (!File.Exists(objectPath)) continue;
                        return File.ReadAllText(objectPath);
                    }
                    catch
                    {
                        // 换下一个索引
                    }
                }
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 从 assets 读取语言文件失败", ModBase.LogLevel.Debug);
        }
        return null;
    }

    private static string _PrettifyId(string id)
    {
        var text = id.Replace('_', ' ').Trim();
        return text.Length == 0 ? id : char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>方块 ID（可带 minecraft: 前缀或 [状态]）→ 当前语言的显示名，取不到就美化 ID。</summary>
    public static string GetBlockDisplayName(string stateOrId)
    {
        var id = stateOrId;
        var bracket = id.IndexOf('[');
        if (bracket >= 0) id = id[..bracket];
        if (id.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase)) id = id["minecraft:".Length..];
        lock (Lock)
        {
            if (DisplayNameCache.TryGetValue(id, out var cached)) return cached;
        }

        var name = _PrettifyId(id);
        try
        {
            var lang = _GetLang();
            if (lang is not null)
            {
                if (lang.TryGetValue("block.minecraft." + id, out var n)) name = n;
                else if (lang.TryGetValue("item.minecraft." + id, out var n2)) name = n2;
            }
        }
        catch
        {
            // 忽略
        }
        lock (Lock) DisplayNameCache[id] = name;
        return name;
    }

    /// <summary>客户端 jar 里登记的全部方块 ID（用于「选择物品」列表）。</summary>
    public static List<string> GetAllBlockIds()
    {
        _EnsureZip();
        var list = new List<string>();
        if (_zip is null) return list;
        const string prefix = "assets/minecraft/blockstates/";
        foreach (var entry in _zip.Entries)
        {
            if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!entry.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            var id = entry.FullName[prefix.Length..^5];
            if (id.Contains('/')) continue;
            if (id is "air" or "cave_air" or "void_air") continue;
            list.Add(id);
        }
        list.Sort((a, b) => string.Compare(GetBlockDisplayName(a), GetBlockDisplayName(b), StringComparison.CurrentCulture));
        return list.Select(id => "minecraft:" + id).ToList();
    }

    public static bool HasTextureAsset(string name) => _HasTexture(name);

    #endregion

    #region 方块图标

    private static readonly Dictionary<string, byte[]?> IconTileCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, ImageSource?> IconSourceCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string?> IconFileCache = new(StringComparer.OrdinalIgnoreCase);

    private static string _ShortId(string stateOrId)
    {
        var id = stateOrId;
        var bracket = id.IndexOf('[');
        if (bracket >= 0) id = id[..bracket];
        if (id.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase)) id = id["minecraft:".Length..];
        return id;
    }

    /// <summary>方块图标：取它模型/贴图里的一张 16×16 缩略图，取不到就用纯色。</summary>
    public static byte[] GetBlockIconTile(string stateOrId)
    {
        var id = _ShortId(stateOrId);
        lock (Lock)
        {
            if (IconTileCache.TryGetValue(id, out var cached) && cached is not null) return cached;
        }

        byte[]? tile = null;
        try
        {
            _EnsureZip();
            if (_zip is not null)
            {
                var ft = GetFaceTextures("minecraft:" + id);
                tile = GetTilePixels(ft.Side ?? ft.Top ?? ft.Bottom);
                if (tile is null && _HasTexture(id)) tile = GetTilePixels(id);
            }
        }
        catch
        {
            // 用纯色兜底
        }

        if (tile is null)
        {
            tile = new byte[16 * 16 * 4];
            var c = ModSchematic.GetColor("minecraft:" + id);
            for (var i = 0; i < 256; i++)
            {
                tile[i * 4] = c.B;
                tile[i * 4 + 1] = c.G;
                tile[i * 4 + 2] = c.R;
                tile[i * 4 + 3] = 255;
            }
        }

        lock (Lock) IconTileCache[id] = tile;
        return tile;
    }

    public static ImageSource? GetBlockIconSource(string stateOrId)
    {
        var id = _ShortId(stateOrId);
        lock (Lock)
        {
            if (IconSourceCache.TryGetValue(id, out var cached)) return cached;
        }

        ImageSource? src = null;
        try
        {
            var tile = GetBlockIconTile(id);
            var bmp = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, tile, 16 * 4);
            bmp.Freeze();
            src = bmp;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 生成方块图标失败：" + id, ModBase.LogLevel.Debug);
        }

        lock (Lock) IconSourceCache[id] = src;
        return src;
    }

    /// <summary>把方块图标写成 64×64 的 PNG（Material 列表的 Logo 需要文件路径），返回路径。</summary>
    public static string? GetBlockIconFile(string stateOrId)
    {
        var id = _ShortId(stateOrId);
        lock (Lock)
        {
            if (IconFileCache.TryGetValue(id, out var cached)) return cached;
        }

        string? path = null;
        try
        {
            var tile = GetBlockIconTile(id);
            var big = new byte[64 * 64 * 4];
            for (var y = 0; y < 64; y++)
            for (var x = 0; x < 64; x++)
            {
                var src = (y * 16 / 64 * 16 + x * 16 / 64) * 4;
                var dst = (y * 64 + x) * 4;
                big[dst] = tile[src];
                big[dst + 1] = tile[src + 1];
                big[dst + 2] = tile[src + 2];
                big[dst + 3] = 255;
            }
            var bmp = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, big, 64 * 4);
            bmp.Freeze();

            var dir = Path.Combine(ModBase.pathTemp, "Cache", "SchematicIcons");
            Directory.CreateDirectory(dir);
            path = Path.Combine(dir, id.Replace(':', '_') + ".png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(path);
            encoder.Save(fs);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 生成方块图标失败：" + id, ModBase.LogLevel.Debug);
            path = null;
        }

        lock (Lock) IconFileCache[id] = path;
        return path;
    }

    #endregion

    #region 贴图像素

    /// <summary>取一张 16×16 的 BGRA 贴图（动画贴图只取第一帧），读不到返回 null。</summary>
    public static byte[]? GetTilePixels(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        lock (Lock)
        {
            if (TileCache.TryGetValue(name, out var cached)) return cached;
        }

        byte[]? result = null;
        try
        {
            _EnsureZip();
            var entry = _zip?.GetEntry("assets/minecraft/textures/block/" + name + ".png");
            if (entry is not null)
            {
                using var stream = entry.Open();
                var ms = new MemoryStream();
                stream.CopyTo(ms);
                ms.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                var sw = conv.PixelWidth;
                var sh = conv.PixelHeight;
                var src = new byte[sw * sh * 4];
                conv.CopyPixels(src, sw * 4, 0);

                var tile = new byte[TileSize * TileSize * 4];
                var useH = sh > TileSize ? TileSize : sh; // 动画贴图取最上面一帧
                for (var y = 0; y < TileSize; y++)
                {
                    var sy = Math.Min(sh - 1, y * useH / TileSize);
                    for (var x = 0; x < TileSize; x++)
                    {
                        var sx = Math.Min(sw - 1, x * sw / TileSize);
                        var so = (sy * sw + sx) * 4;
                        var to = (y * TileSize + x) * 4;
                        tile[to] = src[so];
                        tile[to + 1] = src[so + 1];
                        tile[to + 2] = src[so + 2];
                        tile[to + 3] = src[so + 3];
                    }
                }
                result = tile;
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Schematic] 读取贴图失败：" + name, ModBase.LogLevel.Debug);
        }

        lock (Lock) TileCache[name] = result;
        return result;
    }

    #endregion
}
