using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using PCL.Core.App;
using PCL.Core.App.Localization;
using PCL.Core.Minecraft.Profile;
using PCL.Core.Minecraft.Profile.Models;
using PCL.Network;

namespace PCL;

/// <summary>
///     TCS 定制：皮肤库。
///     本地收藏的皮肤放在 PCLCE\Skins 下，可以导入、预览、应用到正版账号；
///     正版账号的披风通过 Mojang 接口读取与切换。
/// </summary>
public static class ModSkinLibrary
{
    private const string IndexFileName = "library.json";

    public sealed class SkinItem
    {
        public required string FilePath { get; init; }
        public required string Name { get; init; }
        public required bool IsSlim { get; init; }
    }

    public sealed class CapeItem
    {
        public required string Id { get; init; }
        public required string Alias { get; init; }
        public required string Name { get; init; }
        public string? ThumbPath { get; init; }
        public bool IsActive { get; init; }
    }

    /// <summary>皮肤库目录，位于 PCLCE 的共享数据目录下。</summary>
    public static string DirectoryPath => Path.Combine(Paths.SharedData, "Skins");

    private static string IndexPath => Path.Combine(DirectoryPath, IndexFileName);

    // ===== 皮肤库 =====

    /// <summary>读取皮肤库里的全部皮肤。</summary>
    public static List<SkinItem> List()
    {
        var result = new List<SkinItem>();
        try
        {
            if (!Directory.Exists(DirectoryPath)) return result;
            var index = ReadIndex();
            foreach (var file in Directory.EnumerateFiles(DirectoryPath, "*.png"))
            {
                var fileName = Path.GetFileName(file);
                var meta = index[fileName];
                result.Add(new SkinItem
                {
                    FilePath = file,
                    Name = meta?["name"]?.ToString() is { Length: > 0 } name
                        ? name
                        : Path.GetFileNameWithoutExtension(file),
                    IsSlim = meta?["slim"]?.GetValue<bool>() ?? false
                });
            }

            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 读取皮肤库失败", ModBase.LogLevel.Debug);
        }

        return result;
    }

    /// <summary>把一个皮肤文件导入皮肤库，返回导入后的条目。</summary>
    public static SkinItem Import(string sourceFile, bool isSlim, string? displayName = null)
    {
        Directory.CreateDirectory(DirectoryPath);
        var name = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileNameWithoutExtension(sourceFile)
            : displayName.Trim();
        var fileName = _MakeUniqueFileName(Path.GetFileName(sourceFile), name);
        var target = Path.Combine(DirectoryPath, fileName);
        ModBase.CopyFile(sourceFile, target);

        var index = ReadIndex();
        index[fileName] = new JsonObject { ["name"] = name, ["slim"] = isSlim, ["added"] = DateTime.Now.ToString("s") };
        WriteIndex(index);
        ModBase.Log($"[SkinLibrary] 已导入皮肤：{target}");
        return new SkinItem { FilePath = target, Name = name, IsSlim = isSlim };
    }

    /// <summary>从皮肤库删除一个皮肤。</summary>
    public static void Delete(SkinItem item)
    {
        try
        {
            if (File.Exists(item.FilePath)) File.Delete(item.FilePath);
            var index = ReadIndex();
            index.Remove(Path.GetFileName(item.FilePath));
            WriteIndex(index);
            ModBase.Log($"[SkinLibrary] 已删除皮肤：{item.FilePath}");
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 删除皮肤失败", ModBase.LogLevel.Hint,
                userSummary: Lang.Text("Tools.Skin.Error.OperationFailed"));
        }
    }

    private static string _MakeUniqueFileName(string original, string displayName)
    {
        var baseName = _SanitizeFileName(displayName);
        if (baseName.Length == 0) baseName = "skin";
        var candidate = baseName + ".png";
        var counter = 1;
        while (File.Exists(Path.Combine(DirectoryPath, candidate)))
            candidate = $"{baseName} ({++counter}).png";
        _ = original;
        return candidate;
    }

    private static string _SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var ch in name)
            builder.Append(invalid.Contains(ch) ? '_' : ch);
        return builder.ToString().Trim();
    }

    private static JsonObject ReadIndex()
    {
        try
        {
            if (!File.Exists(IndexPath)) return new JsonObject();
            return (JsonObject)ModBase.GetJson(ModBase.ReadFile(IndexPath)) ?? new JsonObject();
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 读取索引失败，将重建", ModBase.LogLevel.Debug);
            return new JsonObject();
        }
    }

    private static void WriteIndex(JsonObject index)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            ModBase.WriteFile(IndexPath, index.ToJsonString(), false);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 写入索引失败", ModBase.LogLevel.Debug);
        }
    }

    // ===== 预览渲染 =====

    /// <summary>
    ///     把皮肤渲染成正面全身图并返回缓存文件路径（16 x 32 的整数倍）。
    /// </summary>
    public static string? RenderFrontView(string skinFile, string cacheKey)
    {
        try
        {
            var outFile = Path.Combine(ModBase.pathTemp, "Cache", "SkinView", cacheKey + ".png");
            if (File.Exists(outFile)) return outFile;
            using var source = new Bitmap(skinFile);
            return RenderFrontView(source, cacheKey);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 渲染皮肤失败：" + skinFile, ModBase.LogLevel.Debug);
            return null;
        }
    }

    /// <summary>把一张皮肤位图渲染成正面全身图，返回缓存文件路径。</summary>
    public static string? RenderFrontView(Bitmap source, string cacheKey)
    {
        try
        {
            var scale = Math.Max(1, source.Width / 64);
            var view = new Bitmap(16 * scale, 32 * scale);
            using (var g = Graphics.FromImage(view))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.Clear(Color.Transparent);
                var legacy = source.Height < 64 * scale;
                // 底层：头、身体、手臂、腿
                _DrawRegion(g, source, scale, 8, 8, 8, 8, 4, 0);
                _DrawRegion(g, source, scale, 20, 20, 8, 12, 4, 8);
                _DrawRegion(g, source, scale, 44, 20, 4, 12, 0, 8);
                _DrawRegion(g, source, scale, legacy ? 44 : 36, legacy ? 20 : 52, 4, 12, 12, 8);
                _DrawRegion(g, source, scale, 4, 20, 4, 12, 4, 20);
                _DrawRegion(g, source, scale, 20, 52, 4, 12, 8, 20);
                // 第二层：帽子、外套、袖子、裤子（老版皮肤没有这一层）
                if (!legacy)
                {
                    _DrawRegion(g, source, scale, 40, 8, 8, 8, 4, 0);
                    _DrawRegion(g, source, scale, 20, 36, 8, 12, 4, 8);
                    _DrawRegion(g, source, scale, 44, 36, 4, 12, 0, 8);
                    _DrawRegion(g, source, scale, 52, 52, 4, 12, 12, 8);
                    _DrawRegion(g, source, scale, 4, 36, 4, 12, 4, 20);
                    _DrawRegion(g, source, scale, 4, 52, 4, 12, 8, 20);
                }
            }

            var outDir = Path.Combine(ModBase.pathTemp, "Cache", "SkinView");
            Directory.CreateDirectory(outDir);
            var outFile = Path.Combine(outDir, cacheKey + ".png");
            view.Save(outFile, ImageFormat.Png);
            view.Dispose();
            return outFile;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 渲染皮肤失败", ModBase.LogLevel.Debug);
            return null;
        }
    }

    private static void _DrawRegion(Graphics g, Bitmap source, int scale, int sx, int sy, int sw, int sh, int dx,
        int dy)
    {
        var srcRect = new Rectangle(sx * scale, sy * scale, sw * scale, sh * scale);
        if (srcRect.Right > source.Width || srcRect.Bottom > source.Height) return;
        g.DrawImage(source, new Rectangle(dx * scale, dy * scale, sw * scale, sh * scale), srcRect,
            GraphicsUnit.Pixel);
    }

    // ===== 应用到账号 =====

    // ===== 皮肤贴图信息 =====

    /// <summary>从会话服务器拿到的皮肤信息。</summary>
    public sealed class SkinTextureInfo
    {
        public string Url { get; init; } = string.Empty;

        /// <summary>皮肤模型：<c>true</c> 为 Alex（细手臂），<c>false</c> 为 Steve，<c>null</c> 表示服务器没给。</summary>
        public bool? IsSlim { get; init; }
    }

    /// <summary>
    ///     向会话服务器查询账号当前的皮肤地址与模型。
    ///     正版账号用的是 Mojang，第三方账号用皮肤站的 sessionserver；查不到时返回 <c>null</c>。
    /// </summary>
    public static SkinTextureInfo? LoadSessionSkin(McProfile profile)
    {
        try
        {
            var endpoint = profile.ProfileType switch
            {
                ProfileType.Microsoft =>
                    $"https://sessionserver.mojang.com/session/minecraft/profile/{profile.Uuid}",
                ProfileType.Authlib or ProfileType.YggdrasilConnect when !string.IsNullOrWhiteSpace(profile.Server) =>
                    profile.Server.Replace("/authserver", "").TrimEnd('/') +
                    $"/sessionserver/session/minecraft/profile/{profile.Uuid}",
                _ => null
            };
            if (endpoint is null) return null;

            var json = (JsonObject)ModBase.GetJson(Requester.Fetch(endpoint));
            if (json["properties"] is not JsonArray properties) return null;

            string? encoded = null;
            foreach (var property in properties)
            {
                if (!string.Equals(property?["name"]?.ToString(), "textures", StringComparison.OrdinalIgnoreCase))
                    continue;
                encoded = property?["value"]?.ToString();
                break;
            }

            if (string.IsNullOrWhiteSpace(encoded)) return null;
            var decoded = (JsonObject)ModBase.GetJson(
                Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
            var textures = decoded["textures"] as JsonObject;
            if (textures is null) return null;

            var skin = textures["SKIN"] ?? textures["skin"];
            if (skin is null) return null;
            var url = skin["url"]?.ToString();
            if (string.IsNullOrWhiteSpace(url)) return null;

            bool? slim = null;
            var model = skin["metadata"]?["model"]?.ToString();
            if (!string.IsNullOrWhiteSpace(model))
                slim = string.Equals(model, "slim", StringComparison.OrdinalIgnoreCase);

            return new SkinTextureInfo { Url = url!, IsSlim = slim };
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 读取皮肤信息失败", ModBase.LogLevel.Debug);
            return null;
        }
    }

    /// <summary>把皮肤库里的皮肤应用到当前账号（目前只支持正版账号）。</summary>
    public static void ApplyToProfile(McProfile profile, SkinItem item)
    {
        switch (profile.ProfileType)
        {
            case ProfileType.Microsoft:
                ProfileUi.ApplySkinMs(item.FilePath, item.IsSlim);
                return;
            case ProfileType.Offline:
                ApplyOfflineSkin(profile, item);
                return;
            default:
                HintService.Hint(Lang.Text("Tools.Skin.Unsupported"), HintType.Warning);
                return;
        }
    }

    // ===== 离线账号的本地皮肤 =====

    /// <summary>离线账号的自定义皮肤记录：档案 ID → 皮肤文件。</summary>
    private static string OfflineSkinMapPath => Path.Combine(Paths.SharedData, "offline-skins.json");

    /// <summary>
    ///     取离线账号当前使用的本地皮肤文件，没设置过返回 <c>null</c>。
    /// </summary>
    public static string? GetOfflineSkin(McProfile profile)
    {
        try
        {
            var node = _ReadOfflineSkinMap()[profile.ProfileId];
            // 新格式存成对象，旧格式直接是字符串
            var file = node is JsonObject obj ? obj["file"]?.ToString() : node?.ToString();
            return !string.IsNullOrWhiteSpace(file) && File.Exists(file) ? file : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     取离线账号皮肤使用的模型（<c>true</c> 细胳膊 / <c>false</c> 粗胳膊），没记录时返回 <c>null</c>。
    /// </summary>
    public static bool? GetOfflineSlim(McProfile profile)
    {
        try
        {
            if (_ReadOfflineSkinMap()[profile.ProfileId] is not JsonObject obj) return null;
            return obj["slim"] is null ? null : obj["slim"]!.GetValue<bool>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     给离线账号换皮肤：先记下来（启动器里立刻生效），再写进当前实例的
    ///     CustomSkinLoader 本地皮肤目录，游戏内由该 Mod 读取。
    /// </summary>
    public static void ApplyOfflineSkin(McProfile profile, SkinItem item)
    {
        try
        {
            var map = _ReadOfflineSkinMap();
            map[profile.ProfileId] = new JsonObject
            {
                ["file"] = item.FilePath,
                ["slim"] = item.IsSlim
            };
            Directory.CreateDirectory(Paths.SharedData);
            File.WriteAllText(OfflineSkinMapPath,
                map.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 保存离线皮肤记录失败", ModBase.LogLevel.Hint,
                userSummary: Lang.Text("Tools.Skin.Error.OperationFailed"));
            return;
        }

        // 头像按新皮肤重新生成
        try
        {
            var head = Path.Combine(Paths.Temp, "Cache", "Skin", "Head", profile.SkinHeadId + ".png");
            if (File.Exists(head)) File.Delete(head);
        }
        catch
        {
            // 删不掉就算了
        }

        var (currentWritten, total) = _WriteCustomSkinLoader(profile, item.FilePath, item.IsSlim);
        if (currentWritten)
            HintService.Hint(Lang.Text("Tools.Skin.Apply.Offline", profile.UserName), HintType.Success);
        else if (total > 0)
            HintService.Hint(Lang.Text("Tools.Skin.Apply.Offline.OtherInstances", profile.UserName, total),
                HintType.Info);
        else
            HintService.Hint(Lang.Text("Tools.Skin.Apply.Offline.NoCsl", profile.UserName), HintType.Warning);
    }

    /// <summary>
    ///     把皮肤写进所有已经装了 CustomSkinLoader 的实例。
    ///     返回「当前实例是否写成功」以及「一共写了几个实例」。
    /// </summary>
    private static (bool Current, int Total) _WriteCustomSkinLoader(McProfile profile, string skinFile, bool? slim)
    {
        if (string.IsNullOrWhiteSpace(profile.UserName)) return (false, 0);

        var currentInstance = ModInstanceList.McMcInstanceSelected;
        var currentRoot = currentInstance is null ? null : Path.Combine(currentInstance.PathIndie, "CustomSkinLoader");
        var currentWritten = false;
        var total = 0;
        foreach (var root in _FindCustomSkinLoaderRoots())
        {
            if (!_WriteSkinToCslRoot(root, profile, skinFile, slim)) continue;
            total++;
            if (currentRoot is not null &&
                string.Equals(root.TrimEnd('\\'), currentRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                currentWritten = true;
        }

        return (currentWritten, total);
    }

    /// <summary>
    ///     找出所有已经存在 CustomSkinLoader 文件夹的游戏目录（说明那个实例装了皮肤 Mod）。
    /// </summary>
    private static List<string> _FindCustomSkinLoaderRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string path)
        {
            try
            {
                if (Directory.Exists(path)) roots.Add(path.TrimEnd('\\'));
            }
            catch
            {
                // 忽略没权限的目录
            }
        }

        var instance = ModInstanceList.McMcInstanceSelected;
        if (instance is not null) Add(Path.Combine(instance.PathIndie, "CustomSkinLoader"));

        foreach (var folder in _GetKnownMcFolders())
        {
            Add(Path.Combine(folder, "CustomSkinLoader"));
            var versions = Path.Combine(folder, "versions");
            try
            {
                if (!Directory.Exists(versions)) continue;
                foreach (var versionDir in Directory.EnumerateDirectories(versions))
                    Add(Path.Combine(versionDir, "CustomSkinLoader"));
            }
            catch
            {
                // 忽略
            }
        }

        return roots.ToList();
    }

    private static IEnumerable<string> _GetKnownMcFolders()
    {
        var folders = new List<string>();
        try
        {
            foreach (var entry in States.Game.Folders.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = entry.Split('>');
                if (parts.Length >= 2 && Directory.Exists(parts[1])) folders.Add(parts[1].TrimEnd('\\'));
            }
        }
        catch
        {
            // 忽略
        }

        var selected = ModFolder.mcFolderSelected;
        if (!string.IsNullOrWhiteSpace(selected) && Directory.Exists(selected)) folders.Add(selected.TrimEnd('\\'));
        return folders.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static bool _WriteSkinToCslRoot(string root, McProfile profile, string skinFile, bool? slim)
    {
        try
        {
            var skins = Path.Combine(root, "LocalSkin", "skins");
            Directory.CreateDirectory(skins);
            Directory.CreateDirectory(Path.Combine(root, "LocalSkin", "capes"));
            Directory.CreateDirectory(Path.Combine(root, "LocalSkin", "elytras"));
            File.Copy(skinFile, Path.Combine(skins, profile.UserName + ".png"), true);

            var config = Path.Combine(root, "CustomSkinLoader.json");
            if (!File.Exists(config)) File.WriteAllText(config, DefaultCslConfig, new UTF8Encoding(false));
            // 无论新建还是已有配置，都按当前皮肤写死模型，避免细胳膊被判成粗胳膊
            _EnsureLocalSkinFirst(config, slim);
            return true;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, $"[SkinLibrary] 写入 CustomSkinLoader 本地皮肤失败：{root}", ModBase.LogLevel.Debug);
            return false;
        }
    }

    private const string DefaultCslConfig = """
                                          {
                                            "version": "15.0.0",
                                            "enable": true,
                                            "enableCape": true,
                                            "enableElytra": true,
                                            "loadlist": [
                                              { "name": "LocalSkin", "type": "Legacy", "checkPNG": false, "skin": "LocalSkin/skins/{USERNAME}.png", "model": "auto", "cape": "LocalSkin/capes/{USERNAME}.png", "elytra": "LocalSkin/elytras/{USERNAME}.png" },
                                              { "name": "MojangAPI", "type": "MojangAPI", "root": "", "apiRoot": "https://api.mojang.com/", "sessionRoot": "https://sessionserver.mojang.com/" }
                                            ]
                                          }
                                          """;

    /// <summary>
    ///     确保 CustomSkinLoader 配置里本地皮肤排在最前面，并按皮肤记录写死模型
    ///     （CustomSkinLoader 的 auto 判断对细胳膊皮肤不一定准）。
    /// </summary>
    private static void _EnsureLocalSkinFirst(string configPath, bool? slim)
    {
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(configPath)) as JsonObject;
            if (json?["loadlist"] is not JsonArray list) return;

            JsonNode? local = null;
            foreach (var node in list.ToList())
            {
                if (!string.Equals(node?["name"]?.ToString(), "LocalSkin", StringComparison.OrdinalIgnoreCase)) continue;
                local = node;
                list.Remove(node);
                break;
            }

            if (local is not JsonObject localObject)
                localObject = new JsonObject
                {
                    ["name"] = "LocalSkin",
                    ["type"] = "Legacy",
                    ["checkPNG"] = false,
                    ["skin"] = "LocalSkin/skins/{USERNAME}.png",
                    ["model"] = "auto",
                    ["cape"] = "LocalSkin/capes/{USERNAME}.png",
                    ["elytra"] = "LocalSkin/elytras/{USERNAME}.png"
                };

            if (slim is not null)
            {
                localObject["checkPNG"] = false;
                localObject["model"] = slim.Value ? "slim" : "default";
            }

            list.Insert(0, localObject);
            File.WriteAllText(configPath,
                json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 调整 CustomSkinLoader 配置失败", ModBase.LogLevel.Debug);
        }
    }

    /// <summary>
    ///     启动游戏前把离线账号的皮肤同步到本次启动的实例（要求该实例装了 CustomSkinLoader）。
    ///     这样即使用户是先装 Mod 后换皮肤，也不会漏写。
    /// </summary>
    public static void SyncOfflineSkinForLaunch()
    {
        try
        {
            var profile = ProfileService.Current;
            if (profile is null || profile.ProfileType != ProfileType.Offline) return;
            var skinFile = GetOfflineSkin(profile);
            if (skinFile is null) return;
            var instance = ModInstanceList.McMcInstanceSelected;
            if (instance is null) return;
            var gameDir = instance.PathIndie;
            if (!_HasCustomSkinLoaderMod(gameDir)) return;
            _WriteSkinToCslRoot(Path.Combine(gameDir, "CustomSkinLoader"), profile, skinFile,
                GetOfflineSlim(profile));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 启动前同步离线皮肤失败", ModBase.LogLevel.Debug);
        }
    }

    /// <summary>实例的 mods 里有没有 CustomSkinLoader。</summary>
    private static bool _HasCustomSkinLoaderMod(string gameDir)
    {
        foreach (var folder in new[] { "mods", ".mods" })
        {
            try
            {
                var path = Path.Combine(gameDir, folder);
                if (!Directory.Exists(path)) continue;
                if (Directory.EnumerateFiles(path, "*.jar")
                    .Any(f => Path.GetFileName(f).Contains("CustomSkinLoader", StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            catch
            {
                // 忽略
            }
        }

        return false;
    }

    private static JsonObject _ReadOfflineSkinMap()
    {
        try
        {
            if (!File.Exists(OfflineSkinMapPath)) return new JsonObject();
            return JsonNode.Parse(File.ReadAllText(OfflineSkinMapPath)) as JsonObject ?? new JsonObject();
        }
        catch
        {
            return new JsonObject();
        }
    }


    // ===== 正版披风 =====

    /// <summary>
    ///     拉取正版账号的披风列表（含缩略图），失败会抛出异常。
    /// </summary>
    public static List<CapeItem> LoadMsCapes(McProfile profile)
    {
        var token = _EnsureMsToken(profile.ProfileId);
        var json = (JsonObject)ModBase.GetJson(Requester.Fetch(
            "https://api.minecraftservices.com/minecraft/profile",
            new FetchParam { Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token } }));

        var result = new List<CapeItem>();
        if (json["capes"] is not JsonArray capes) return result;
        foreach (var node in capes)
        {
            var id = node?["id"]?.ToString();
            var alias = node?["alias"]?.ToString();
            var url = node?["url"]?.ToString();
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(alias)) continue;
            result.Add(new CapeItem
            {
                Id = id,
                Alias = alias,
                Name = GetCapeDisplayName(alias),
                ThumbPath = _GetCapeThumb(alias, url),
                IsActive = string.Equals(node?["state"]?.ToString(), "ACTIVE", StringComparison.OrdinalIgnoreCase)
            });
        }

        return result;
    }

    /// <summary>切换正版账号的披风；<paramref name="capeId" /> 为 <c>null</c> 时隐藏披风。</summary>
    public static void ApplyMsCape(McProfile profile, string? capeId)
    {
        var token = _EnsureMsToken(profile.ProfileId);
        var result = Requester.Fetch("https://api.minecraftservices.com/minecraft/profile/capes/active",
            new FetchParam
            {
                Method = capeId is null ? "DELETE" : "PUT",
                Content = capeId is null ? "" : new JsonObject { ["capeId"] = capeId }.ToJsonString(),
                ContentType = "application/json",
                Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }
            });

        if (result.Contains("\"errorMessage\""))
        {
            var message = ((JsonObject)ModBase.GetJson(result))["errorMessage"]?.ToString() ?? result;
            HintService.Hint(Lang.Text("Launch.Skin.Cape.ChangeFailedWithReason", message), HintType.Error);
            return;
        }

        HintService.Hint(Lang.Text("Launch.Skin.Cape.ChangeSuccess"), HintType.Success);
    }

    private static string _EnsureMsToken(string profileId)
    {
        if (ModLaunch.mcLoginMsLoader.State == ModBase.LoadState.Loading) ModLaunch.mcLoginMsLoader.WaitForExit();
        if (ModLaunch.mcLoginMsLoader.State != ModBase.LoadState.Finished)
            ModLaunch.mcLoginMsLoader.WaitForExit(ProfileUi.GetLoginData());
        if (ModLaunch.mcLoginMsLoader.State != ModBase.LoadState.Finished)
            throw new InvalidOperationException(Lang.Text("Launch.Skin.Cape.LoginFailed"));

        var profile = ProfileService.Profiles.FirstOrDefault(item => item.ProfileId == profileId)
                      ?? throw new InvalidOperationException("Profile no longer exists.");
        return profile.AccessToken;
    }

    private static string? _GetCapeThumb(string alias, string? url)
    {
        try
        {
            var capeFile = Path.Combine(ModBase.pathTemp, "Cache", "Capes", alias + ".png");
            var frontFile = Path.Combine(ModBase.pathTemp, "Cache", "Capes", alias + "-front.png");
            Directory.CreateDirectory(Path.Combine(ModBase.pathTemp, "Cache", "Capes"));
            if (!File.Exists(capeFile) && !string.IsNullOrWhiteSpace(url))
                FileDownloader.DownloadAsync(url, capeFile).GetAwaiter().GetResult();
            if (!File.Exists(capeFile)) return null;
            if (!File.Exists(frontFile))
            {
                using var image = new Bitmap(capeFile);
                var region = new Rectangle(1, 0, 11, 17);
                if (region.Right > image.Width || region.Bottom > image.Height) return capeFile;
                using var front = new Bitmap(region.Width, region.Height);
                using (var g = Graphics.FromImage(front))
                {
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(image, new Rectangle(0, 0, region.Width, region.Height), region, GraphicsUnit.Pixel);
                }

                front.Save(frontFile, ImageFormat.Png);
            }

            return frontFile;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[SkinLibrary] 获取披风预览失败：" + alias, ModBase.LogLevel.Debug);
            return null;
        }
    }

    private static string GetCapeDisplayName(string capeAlias)
    {
        var safeName = capeAlias.Replace("-", "").Replace(" ", "").Replace("'", "");
        var key = $"Launch.Skin.Cape.Name.{safeName}";
        var name = Lang.Text(key);
        return name == $"!{key}!" || name == key ? capeAlias : name;
    }
}
