using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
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
                // 头部（含帽子层）
                _DrawRegion(g, source, scale, 40, 8, 8, 8, 4, 0);
                _DrawRegion(g, source, scale, 8, 8, 8, 8, 4, 0);
                // 手臂（老版皮肤没有独立左臂，用右臂镜像）
                var legacy = source.Height < 64 * scale;
                _DrawRegion(g, source, scale, 44, 20, 4, 12, 0, 8);
                _DrawRegion(g, source, scale, legacy ? 44 : 36, legacy ? 20 : 52, 4, 12, 12, 8);
                // 身体
                _DrawRegion(g, source, scale, 20, 20, 8, 12, 4, 8);
                // 腿
                _DrawRegion(g, source, scale, 4, 20, 4, 12, 4, 20);
                _DrawRegion(g, source, scale, 20, 52, 4, 12, 8, 20);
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

    /// <summary>把皮肤库里的皮肤应用到当前账号（目前只支持正版账号）。</summary>
    public static void ApplyToProfile(McProfile profile, SkinItem item)
    {
        if (profile.ProfileType != ProfileType.Microsoft)
        {
            HintService.Hint(Lang.Text("Tools.Skin.Unsupported"), HintType.Warning);
            return;
        }

        ProfileUi.ApplySkinMs(item.FilePath, item.IsSlim);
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
