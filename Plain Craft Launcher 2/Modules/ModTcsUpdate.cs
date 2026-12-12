using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PCL.Core.App;
using PCL.Core.App.Localization;

namespace PCL;

/// <summary>
///     TCS 定制：启动器自身的版本号与在线更新检查。
///     版本号内置在 metadata.json 的 version.tcs 里，更新信息由仓库根目录的 version.json 提供。
/// </summary>
public static class ModTcsUpdate
{
    /// <summary>
    ///     默认的更新信息地址（仓库根目录的 version.json）。
    ///     国内直连 raw.githubusercontent 经常被断，所以按顺序尝试多个源。
    /// </summary>
    private static readonly string[] DefaultUpdateUrls =
    [
        // GitHub API：内容最新、无 CDN 缓存
        "https://api.github.com/repos/TaCraft-Social-Guild/PCL2-CE-TCS/contents/version.json",
        // gh-proxy 类镜像：国内可直连，且不缓存 raw 内容
        "https://gh-proxy.org/https://raw.githubusercontent.com/TaCraft-Social-Guild/PCL2-CE-TCS/main/version.json",
        "https://gh-proxy.com/https://raw.githubusercontent.com/TaCraft-Social-Guild/PCL2-CE-TCS/main/version.json",
        "https://ghproxy.net/https://raw.githubusercontent.com/TaCraft-Social-Guild/PCL2-CE-TCS/main/version.json",
        // 原始地址（国内经常连不上，最后兜底）
        "https://raw.githubusercontent.com/TaCraft-Social-Guild/PCL2-CE-TCS/main/version.json"
    ];

    /// <summary>自动检查的最小间隔。</summary>
    private static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(6);

    private static string[] UpdateUrls =>
        Environment.GetEnvironmentVariable("PCL_TCS_UPDATE_URL") is { Length: > 0 } custom
            ? [custom]
            : DefaultUpdateUrls;

    private static string StatePath => Path.Combine(Paths.SharedData, "tcs-update.json");

    /// <summary>当前内置的 TCS 版本号，如 1.1.6。</summary>
    public static string CurrentVersion => ModBase.tcsVersion;

    /// <summary>当前版本在界面上的展示文本。</summary>
    public static string CurrentDisplay => "PCL TCS " + CurrentVersion;

    public sealed class UpdateInfo
    {
        public required string Version { get; init; }
        public string? DownloadUrl { get; init; }
        public string? Changelog { get; init; }
        public bool Force { get; init; }
        public string? Sha256 { get; init; }

        /// <summary>下载加速镜像（国内优先使用）。</summary>
        public string[]? Mirrors { get; init; }

        /// <summary>下载地址是否直接指向可执行文件（否则当作下载页面打开）。</summary>
        public bool IsDirectFile => _IsDirectFile(DownloadUrl) || (Mirrors?.Any(_IsDirectFile) ?? false);

        private static bool _IsDirectFile(string? url) =>
            !string.IsNullOrWhiteSpace(url) &&
            (url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
             url.Contains("/releases/download/", StringComparison.OrdinalIgnoreCase));

        /// <summary>实际下载时依次尝试的地址：镜像在前，GitHub 原始地址兜底。</summary>
        public IEnumerable<string> DownloadCandidates()
        {
            if (Mirrors is { Length: > 0 })
                foreach (var mirror in Mirrors)
                    if (!string.IsNullOrWhiteSpace(mirror) && _IsDirectFile(mirror))
                        yield return mirror;
            if (!string.IsNullOrWhiteSpace(DownloadUrl))
                yield return DownloadUrl;
        }
    }

    /// <summary>最近一次检查到的版本信息（界面上的「前往下载」用）。</summary>
    public static UpdateInfo? LastChecked { get; private set; }

    /// <summary>打开最近一次检查到的版本的下载地址。</summary>
    public static void OpenLatestDownload()
    {
        if (LastChecked is not null)
        {
            _OpenDownload(LastChecked);
            return;
        }

        try
        {
            ModBase.OpenWebsite("https://github.com/TaCraft-Social-Guild/PCL2-CE-TCS/releases/latest");
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Update] 打开下载页失败", ModBase.LogLevel.Hint);
        }
    }

    // ===== 拉取与比较 =====

    /// <summary>拉取 version.json，失败时通过 <paramref name="error" /> 返回原因。</summary>
    public static UpdateInfo? Fetch(out string? error)
    {
        var errors = new List<string>();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.Add("User-Agent", "PCL-TCS/" + CurrentVersion);
        foreach (var url in UpdateUrls)
        {
            try
            {
                var text = http.GetStringAsync(url).GetAwaiter().GetResult();
                var info = _ParseUpdateInfo(text, out var reason);
                if (info is not null)
                {
                    error = null;
                    return info;
                }

                errors.Add($"{url} -> {reason}");
                ModBase.Log($"[Update] 更新源解析失败：{url}（{reason}）");
            }
            catch (Exception ex)
            {
                errors.Add($"{url} -> {ex.Message}");
                ModBase.Log($"[Update] 更新源连接失败：{url}（{ex.Message}）");
            }
        }

        error = errors.Count > 0 ? string.Join("；", errors) : "没有可用的更新源";
        return null;
    }

    /// <summary>解析 version.json 文本；兼容 GitHub API 的 base64 包装。</summary>
    private static UpdateInfo? _ParseUpdateInfo(string text, out string? error)
    {
        error = null;
        if (JsonNode.Parse(text) is not JsonObject root)
        {
            error = "不是 JSON 对象";
            return null;
        }

        // api.github.com/contents 返回的是带 base64 的包装
        if (root["content"] is not null &&
            string.Equals(root["encoding"]?.ToString(), "base64", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var decoded = Convert.FromBase64String(root["content"]!.ToString().Replace("\n", ""));
                root = JsonNode.Parse(System.Text.Encoding.UTF8.GetString(decoded)) as JsonObject;
            }
            catch
            {
                // 解不出来就按原内容解析
            }

            if (root is null)
            {
                error = "内容解码失败";
                return null;
            }
        }

        var version = root["version"]?.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(version))
        {
            error = "缺少 version 字段";
            return null;
        }

        return new UpdateInfo
        {
            Version = version,
            DownloadUrl = (root["download"] ?? root["jar"] ?? root["url"])?.ToString(),
            Changelog = (root["changelog"] ?? root["note"])?.ToString(),
            Force = root["force"]?.GetValue<bool>() ?? false,
            Sha256 = (root["sha256"] ?? root["hash"])?.ToString(),
            Mirrors = root["mirrors"] is JsonArray mirrors
                ? mirrors.Select(node => node?.ToString() ?? string.Empty)
                    .Where(item => !string.IsNullOrWhiteSpace(item))
                    .ToArray()
                : null
        };
    }

    /// <summary>比较两个版本号：返回正数表示 <paramref name="left" /> 更新。</summary>
    public static int CompareVersion(string left, string right)
    {
        var (leftNumbers, leftPre) = ParseVersion(left);
        var (rightNumbers, rightPre) = ParseVersion(right);
        var length = Math.Max(leftNumbers.Count, rightNumbers.Count);
        for (var i = 0; i < length; i++)
        {
            var a = i < leftNumbers.Count ? leftNumbers[i] : 0;
            var b = i < rightNumbers.Count ? rightNumbers[i] : 0;
            if (a != b) return a > b ? 1 : -1;
        }

        // 正式版比同号的预发布版新
        if (leftPre is null && rightPre is not null) return 1;
        if (leftPre is not null && rightPre is null) return -1;
        return string.Compare(leftPre, rightPre, StringComparison.OrdinalIgnoreCase);
    }

    private static (List<int> Numbers, string? PreRelease) ParseVersion(string version)
    {
        var cleaned = version.Trim().TrimStart('v', 'V');
        var preIndex = cleaned.IndexOfAny(['-', '+']);
        var numbersPart = preIndex >= 0 ? cleaned[..preIndex] : cleaned;
        var pre = preIndex >= 0 ? cleaned[(preIndex + 1)..] : null;
        var numbers = new List<int>();
        foreach (var piece in numbersPart.Split('.'))
        {
            if (int.TryParse(piece, out var value)) numbers.Add(value);
            else numbers.Add(0);
        }

        return (numbers, pre);
    }

    // ===== 自动检查 =====

    /// <summary>启动后调用：后台检查一次，有更新就提示（同一版本提示过一次后不再烦人）。</summary>
    public static void CheckOnStartup()
    {
        if (string.IsNullOrWhiteSpace(CurrentVersion)) return;
        ModBase.RunInNewThread(() =>
        {
            try
            {
                var state = _ReadState();
                if (state.LastCheck is { } lastCheck && DateTimeOffset.UtcNow - lastCheck < AutoCheckInterval) return;
                // 启动检查稍等一会儿，别和启动动画抢
                Task.Delay(TimeSpan.FromSeconds(6)).Wait();

                var info = Fetch(out var error);
                _WriteState(info?.Version, null);
                if (info is null)
                {
                    ModBase.Log("[Update] 检查 TCS 版本失败：" + error);
                    return;
                }

                if (CompareVersion(info.Version, CurrentVersion) <= 0) return;
                LastChecked = info;
                if (string.Equals(_ReadState().SkippedVersion, info.Version, StringComparison.OrdinalIgnoreCase)) return;

                ModBase.RunInUi(() => _ShowUpdateDialog(info, true));
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "[Update] 启动时检查更新失败", ModBase.LogLevel.Debug);
            }
        }, "TCS Update Check");
    }

    // ===== 手动检查 =====

    /// <summary>手动检查更新，返回面向用户的提示文本。</summary>
    public static async Task<string> CheckManualAsync()
    {
        var info = await Task.Run(() => Fetch(out var error));
        if (info is null)
        {
            _WriteState(null, null);
            return Lang.Text("Update.Tcs.Check.Failed");
        }

        _WriteState(info.Version, null);
        LastChecked = info;
        var compare = CompareVersion(info.Version, CurrentVersion);
        if (compare <= 0) return Lang.Text("Update.Tcs.Latest", CurrentVersion);

        var latest = info.Version;
        ModBase.RunInUi(() => _ShowUpdateDialog(info, false));
        return Lang.Text("Update.Tcs.Available", latest, CurrentVersion);
    }

    // ===== 提示对话框 =====

    private static void _ShowUpdateDialog(UpdateInfo info, bool startup)
    {
        try
        {
            var changelog = _FormatChangelog(info.Changelog);
            var message = string.IsNullOrWhiteSpace(changelog)
                ? Lang.Text("Update.Tcs.Dialog.Message.NoChangelog", info.Version, CurrentVersion)
                : Lang.Text("Update.Tcs.Dialog.Message", info.Version, CurrentVersion, changelog);
            // 下载地址是 exe 直链时直接自动更新，否则只能打开下载页
            var canAutoUpdate = info.IsDirectFile;
            var result = ModMain.MyMsgBox(message, Lang.Text("Update.Tcs.Dialog.Title", info.Version),
                Lang.Text(canAutoUpdate ? "Update.Tcs.Dialog.AutoUpdate" : "Update.Tcs.Dialog.Download"),
                Lang.Text("Update.Tcs.Dialog.Later"));
            if (result != 1)
            {
                _WriteState(info.Version, info.Version);
                return;
            }

            if (!canAutoUpdate)
            {
                _OpenDownload(info);
                return;
            }

            StartAutoUpdate(info);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Update] 显示更新提示失败", ModBase.LogLevel.Debug);
        }
    }

    /// <summary>
    ///     下载新版本并交给内置更新器替换文件、重启启动器。
    ///     下载在后台线程进行，完成后询问是否立即重启。
    /// </summary>
    public static void StartAutoUpdate(UpdateInfo info)
    {
        HintService.Hint(Lang.Text("Update.Tcs.Downloading", info.Version), HintType.Info);
        ModBase.RunInNewThread(() =>
        {
            var ok = _DownloadInstaller(info, out var error);
            if (!ok)
            {
                ModBase.Log("[Update] 自动更新下载失败：" + error);
                ModBase.RunInUi(() =>
                {
                    HintService.Hint(Lang.Text("Update.Tcs.Download.Failed"), HintType.Error);
                    // 下载失败就退回打开下载页，别让用户卡住
                    _OpenDownload(info);
                });
                return;
            }

            ModBase.RunInUi(() =>
            {
                var ask = ModMain.MyMsgBox(Lang.Text("Update.Tcs.Download.Ready", info.Version),
                    Lang.Text("Update.Tcs.Download.Ready.Title"),
                    Lang.Text("Update.Tcs.Download.Restart"), Lang.Text("Update.Tcs.Dialog.Later"));
                if (ask != 1) return;
                ModBase.Log("[Update] 开始替换启动器文件并重启");
                UpdateManager.UpdateRestart(true);
            });
        }, "TCS Update Download");
    }

    /// <summary>把新版本下载到更新器约定的位置，返回是否成功。会依次尝试镜像与原始地址。</summary>
    private static bool _DownloadInstaller(UpdateInfo info, out string? error)
    {
        var errors = new List<string>();
        var folder = Path.Combine(ModBase.exePath, "PCL");
        Directory.CreateDirectory(folder);
        // 与 UpdateManager.UpdateRestart 约定的一致
        var target = Path.Combine(folder, "Plain Craft Launcher Community Edition.exe");
        var candidates = info.DownloadCandidates().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (candidates.Count == 0)
        {
            error = "缺少下载地址";
            return false;
        }

        foreach (var url in candidates)
        {
            var temp = target + ".download";
            try
            {
                ModBase.Log("[Update] 尝试从 " + url + " 下载新版本");
                if (!_TryDownload(url, temp, out var reason))
                {
                    errors.Add($"{url} -> {reason}");
                    ModBase.Log($"[Update] 下载源失败：{url}（{reason}）");
                    continue;
                }

                // 校验一下确实是可执行文件，避免把网页当 exe
                var magic = new byte[2];
                using (var stream = File.OpenRead(temp)) stream.ReadExactly(magic);
                if (magic[0] != 'M' || magic[1] != 'Z')
                {
                    File.Delete(temp);
                    errors.Add($"{url} -> 不是 exe 文件");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(info.Sha256))
                {
                    var actual = _FileSha256(temp);
                    if (!string.Equals(actual, info.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(temp);
                        errors.Add($"{url} -> SHA256 不匹配");
                        continue;
                    }
                }

                File.Move(temp, target, true);
                error = null;
                ModBase.Log("[Update] 新版本下载完成：" + url);
                return true;
            }
            catch (Exception ex)
            {
                errors.Add($"{url} -> {ex.Message}");
                try
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                catch
                {
                    // 忽略
                }
            }
        }

        error = errors.Count > 0 ? string.Join("；", errors) : "所有下载源都失败了";
        return false;
    }

    private static bool _TryDownload(string url, string temp, out string? error)
    {
        error = null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.Add("User-Agent", "PCL-TCS/" + CurrentVersion);
            using var response = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                error = "HTTP " + (int)response.StatusCode;
                return false;
            }

            using var source = response.Content.ReadAsStream();
            using var dest = File.Create(temp);
            source.CopyTo(dest);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string _FileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    private static void _OpenDownload(UpdateInfo info)
    {
        var url = string.IsNullOrWhiteSpace(info.DownloadUrl)
            ? "https://github.com/TaCraft-Social-Guild/PCL2-CE-TCS/releases/latest"
            : info.DownloadUrl;
        try
        {
            ModBase.OpenWebsite(url);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Update] 打开下载页失败", ModBase.LogLevel.Hint,
                userSummary: Lang.Text("Update.Tcs.OpenDownload.Failed", url));
        }
    }

    private static string _FormatChangelog(string? changelog)
    {
        if (string.IsNullOrWhiteSpace(changelog)) return string.Empty;
        var text = Regex.Replace(changelog, "<br\\s*/?>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "</(li|p|h[1-6]|tr)>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<li>|<p>", "· ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", string.Empty);
        text = text.Replace("&#xA;", "\n").Replace("&nbsp;", " ").Replace("&amp;", "&");
        return text.Trim();
    }

    // ===== 本地状态（上次检查时间 / 忽略的版本） =====

    private sealed class UpdateState
    {
        public DateTimeOffset? LastCheck { get; init; }
        public string? SkippedVersion { get; init; }
    }

    private static UpdateState _ReadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return new UpdateState();
            if (JsonNode.Parse(File.ReadAllText(StatePath)) is not JsonObject root) return new UpdateState();
            var lastCheck = root["lastCheck"]?.GetValue<long?>();
            return new UpdateState
            {
                LastCheck = lastCheck is > 0 ? DateTimeOffset.FromUnixTimeSeconds(lastCheck.Value) : null,
                SkippedVersion = root["skipped"]?.ToString()
            };
        }
        catch
        {
            return new UpdateState();
        }
    }

    private static void _WriteState(string? latestVersion, string? skippedVersion)
    {
        try
        {
            var state = _ReadState();
            var json = new JsonObject
            {
                ["lastCheck"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ["latest"] = latestVersion,
                ["skipped"] = skippedVersion ?? state.SkippedVersion
            };
            Directory.CreateDirectory(Paths.SharedData);
            File.WriteAllText(StatePath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Update] 保存更新状态失败", ModBase.LogLevel.Debug);
        }
    }
}
