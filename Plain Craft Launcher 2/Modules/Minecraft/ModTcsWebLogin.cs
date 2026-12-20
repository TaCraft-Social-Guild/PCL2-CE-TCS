using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using PCL.Core.App.Localization;
using PCL.Core.IO.Net;
using PCL.Core.IO.Net.Http;
using PCL.Core.Minecraft.Profile;
using PCL.Core.Minecraft.Profile.Authentication;
using PCL.Core.Minecraft.Profile.Models;

namespace PCL;

/// <summary>
///     TCS 定制：网页快捷登录。
///     与皮肤站插件 bs-web-login 配合：启动器在本机监听一个回调端口，把用户送到皮肤站的
///     <c>/tcs-launcher/login</c> 页面完成登录（含角色选择），站点再把 Yggdrasil 凭据用表单
///     POST 回本机端口，启动器据此直接建好档案，全程不需要在启动器里输入密码。
/// </summary>
public static class ModTcsWebLogin
{
    private const string LoginRoute = "/tcs-launcher/login";
    private const string CallbackPath = "/callback";
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(3);
    private static volatile bool _isRunning;

    /// <summary>
    ///     使用网页快捷登录添加一个第三方验证档案。整个过程在后台线程进行，不会阻塞界面。
    /// </summary>
    /// <param name="authServer">验证服务器（Authlib-Injector API 根地址，例如 https://tcsskins.tcscraft.com/api/yggdrasil）</param>
    public static void Start(string authServer)
    {
        if (_isRunning)
        {
            HintService.Hint(Lang.Text("Launch.Account.Auth.WebQuickLogin.Running"), HintType.Info);
            return;
        }

        var origin = _GetOrigin(authServer);
        if (origin is null)
        {
            HintService.Hint(Lang.Text("Launch.Account.Auth.InvalidServer"), HintType.Error);
            ProfileService.IsCreatingProfile = false;
            return;
        }

        _isRunning = true;
        ModBase.RunInNewThread(() => _Run(origin, authServer), "TCS Web Quick Login");
    }

    /// <summary>
    ///     这个档案能不能走网页快捷登录来续期。
    ///     只有没有本地密码的第三方验证档案才需要（网页登录拿到的凭据本来就没有密码）。
    /// </summary>
    public static bool CanRelogin(McProfile? profile) =>
        profile is { ProfileType: ProfileType.Authlib } &&
        string.IsNullOrWhiteSpace(profile.Password) &&
        !string.IsNullOrWhiteSpace(profile.Server) &&
        _GetOrigin(profile.Server) is not null;

    /// <summary>
    ///     TCS 定制：为已有档案走一遍网页重新登录。凭据过期时由启动流程调用，
    ///     成功后更新这个档案并返回它；取消或失败返回 null，调用方继续抛原来的错误。
    /// </summary>
    public static McProfile? Relogin(McProfile profile, CancellationToken token = default)
    {
        var origin = _GetOrigin(profile.Server ?? "");
        if (origin is null || _isRunning) return null;

        _isRunning = true;
        try
        {
            return _ExecuteLogin(origin, profile.Server!, profile, true, token);
        }
        finally
        {
            ProfileService.IsCreatingProfile = false;
            _isRunning = false;
        }
    }

    private static void _Run(string origin, string authServer)
    {
        try
        {
            _ExecuteLogin(origin, authServer, null, false, CancellationToken.None);
        }
        finally
        {
            ProfileService.IsCreatingProfile = false;
            _isRunning = false;
        }
    }

    /// <summary>
    ///     网页快捷登录的完整流程：开本机回调端口 → 打开皮肤站登录页 → 等回调 → 写入档案。
    /// </summary>
    /// <param name="existing">为已有档案续期时传入；新建档案传 null。</param>
    /// <param name="isRelogin">是否属于登录过期后的自动重新登录（影响提示文案与失败时的处理）。</param>
    private static McProfile? _ExecuteLogin(string origin, string authServer, McProfile? existing, bool isRelogin,
        CancellationToken token)
    {
        CallbackServer? server = null;
        try
        {
            if (!_IsRouteAvailable(origin))
            {
                if (!isRelogin)
                    HintService.Hint(Lang.Text("Launch.Account.Auth.WebQuickLogin.Unsupported"), HintType.Warning);
                return null;
            }

            server = CallbackServer.TryCreate();
            if (server is null) throw new InvalidOperationException("无法在本机开启登录回调端口");

            var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            var url = $"{origin}{LoginRoute}?callback={Uri.EscapeDataString(server.CallbackUrl)}&state={state}";
            ModBase.Log($"[TCS WebLogin] 网页快捷登录：{url}");

            HintService.Hint(
                Lang.Text(isRelogin
                    ? "Launch.Account.Auth.WebQuickLogin.Relogin"
                    : "Launch.Account.Auth.WebQuickLogin.Waiting"), HintType.Info);
            ModBase.OpenWebsite(url);

            var fields = server.Wait(state, LoginTimeout, token);
            if (fields is null)
            {
                if (!token.IsCancellationRequested)
                    HintService.Hint(Lang.Text("Launch.Account.Auth.WebQuickLogin.Timeout"), HintType.Warning);
                return null;
            }

            if (fields.TryGetValue("error", out var error))
            {
                var detail = fields.GetValueOrDefault("error_description") ?? error;
                HintService.Hint(Lang.Text("Launch.Account.Auth.WebQuickLogin.Failed", detail), HintType.Error);
                return null;
            }

            var accessToken = _Field(fields, "accessToken");
            var name = _Field(fields, "name");
            var uuid = _Field(fields, "uuid");
            if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(name) ||
                string.IsNullOrWhiteSpace(uuid))
            {
                HintService.Hint(Lang.Text("Launch.Account.Auth.WebQuickLogin.Failed",
                    Lang.Text("Launch.Account.Auth.WebQuickLogin.BadPayload")), HintType.Error);
                return null;
            }

            var profile = _CreateProfile(authServer, fields, existing);
            ModBase.Log($"[TCS WebLogin] 网页快捷登录成功：{profile.UserName} @ {profile.Server}");
            HintService.Hint(Lang.Text("Launch.Account.Auth.WebQuickLogin.Success", profile.UserName),
                HintType.Success);
            if (!isRelogin)
                ModBase.RunInUi(() =>
                {
                    ModMain.frmLoginProfileSkin?.Reload();
                    ModMain.frmLaunchLeft.RefreshPage(true);
                });
            return profile;
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return null;
            if (isRelogin)
                ModBase.Log(ex, "[TCS WebLogin] 网页重新登录失败", ModBase.LogLevel.Debug);
            else
                ModBase.Log(ex, "[TCS WebLogin] 网页快捷登录失败", ModBase.LogLevel.Msgbox,
                    userSummary: Lang.Text("Launch.Account.Auth.LoginFailed"));
            return null;
        }
        finally
        {
            server?.Dispose();
        }
    }

    /// <summary>
    ///     检查皮肤站是否装好了网页登录插件。没装时路由会返回 404，提前给出提示，
    ///     省得用户一直在浏览器和启动器之间干等。
    /// </summary>
    private static bool _IsRouteAvailable(string origin)
    {
        try
        {
            using var response = HttpRequest.Create(origin + LoginRoute).SendAsync(retryTimes: 0)
                .GetAwaiter().GetResult();
            return response.StatusCode != HttpStatusCode.NotFound;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[TCS WebLogin] 检测网页登录路由失败", ModBase.LogLevel.Debug);
            return false;
        }
    }

    private static McProfile _CreateProfile(string authServer, Dictionary<string, string> fields,
        McProfile? existing = null)
    {
        var serverField = _Field(fields, "server");
        var apiRoot = _NormalizeApiRoot(string.IsNullOrWhiteSpace(serverField) ? authServer : serverField);
        var result = new AuthenticationResult
        {
            ProfileType = ProfileType.Authlib,
            UserName = _Field(fields, "name"),
            Uuid = _Field(fields, "uuid"),
            AccessToken = _Field(fields, "accessToken"),
            ClientToken = _Field(fields, "clientToken") ?? string.Empty,
            Server = apiRoot + "/authserver",
            ServerName = _GetServerName(apiRoot),
            LoginName = _Field(fields, "username"),
            Provider = "authlib"
        };
        return ProfileService.ApplyAuthenticationResult(result, existing, select: true);
    }

    private static string? _GetServerName(string apiRoot)
    {
        try
        {
            var metadata = (JsonObject)ModBase.GetJson(HttpRequest.GetStringAsync(apiRoot).GetAwaiter().GetResult());
            return metadata["meta"]?["serverName"]?.ToString();
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[TCS WebLogin] 读取验证服务器名称失败", ModBase.LogLevel.Debug);
            return null;
        }
    }

    /// <summary>只保留 scheme://host[:port]，得到皮肤站站点的根地址。</summary>
    private static string? _GetOrigin(string authServer)
    {
        if (!Uri.TryCreate(authServer, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        return uri.IsDefaultPort ? $"{uri.Scheme}://{uri.Host}" : $"{uri.Scheme}://{uri.Host}:{uri.Port}";
    }

    private static string _NormalizeApiRoot(string server)
    {
        var value = server.Trim().TrimEnd('/');
        return value.EndsWith("/authserver", StringComparison.OrdinalIgnoreCase)
            ? value[..^"/authserver".Length]
            : value;
    }

    private static string? _Field(Dictionary<string, string> fields, string key) =>
        fields.TryGetValue(key, out var value) ? value : null;

    #region 本机回调服务

    /// <summary>
    ///     接收皮肤站回调的本机 HTTP 服务端。只监听回环地址，且只接受 POST 到
    ///     <c>/callback</c> 的表单，state 必须与本次登录一致。
    /// </summary>
    private sealed class CallbackServer : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly string _host;

        private CallbackServer(HttpListener listener, string host, int port)
        {
            _listener = listener;
            _host = host;
            Port = port;
        }

        public int Port { get; }

        public string CallbackUrl => $"http://{_host}:{Port}{CallbackPath}";

        /// <summary>
        ///     尝试在回环地址上开一个端口。优先用 127.0.0.1（皮肤站只放行本机回调），
        ///     个别机器没有 127.0.0.1 的 HTTP 保留地址时退回 localhost。
        /// </summary>
        public static CallbackServer? TryCreate()
        {
            foreach (var host in (string[])["127.0.0.1", "localhost"])
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var port = NetworkHelper.NewTcpPort();
                if (port <= 0) continue;
                var listener = new HttpListener();
                listener.Prefixes.Add($"http://{host}:{port}/");
                try
                {
                    listener.Start();
                    return new CallbackServer(listener, host, port);
                }
                catch (HttpListenerException ex)
                {
                    ModBase.Log(ex, $"[TCS WebLogin] 无法监听 {host}:{port}", ModBase.LogLevel.Debug);
                    try
                    {
                        listener.Close();
                    }
                    catch
                    {
                        // 忽略关闭失败
                    }
                }
            }

            return null;
        }

        /// <summary>
        ///     等待皮肤站把凭据送回来。state 不符或超时都会返回 <c>null</c>。
        /// </summary>
        public Dictionary<string, string>? Wait(string expectedState, TimeSpan timeout, CancellationToken token = default)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (_listener.IsListening && DateTime.UtcNow < deadline && !token.IsCancellationRequested)
            {
                var context = _Accept(deadline, token);
                if (context is null) return null;
                var fields = _Handle(context, expectedState);
                if (fields is not null) return fields;
            }

            return null;
        }

        private HttpListenerContext? _Accept(DateTime deadline, CancellationToken token)
        {
            var task = _listener.GetContextAsync();
            while (true)
            {
                if (token.IsCancellationRequested) return null;
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) return null;
                var slice = remaining < TimeSpan.FromMilliseconds(200) ? remaining : TimeSpan.FromMilliseconds(200);
                if (task.Wait(slice)) break;
            }

            try
            {
                return task.Result;
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "[TCS WebLogin] 接收回调失败", ModBase.LogLevel.Debug);
                return null;
            }
        }

        /// <summary>处理一次回调请求；只有拿到合法凭据时才返回字段，否则返回 <c>null</c> 继续等。</summary>
        private Dictionary<string, string>? _Handle(HttpListenerContext context, string expectedState)
        {
            var request = context.Request;
            var response = context.Response;
            try
            {
                if (!request.IsLocal)
                {
                    _WritePage(response, HttpStatusCode.Forbidden, "拒绝访问", "只允许来自本机的登录回调。", false);
                    return null;
                }

                if (!string.Equals(request.Url?.AbsolutePath, CallbackPath, StringComparison.OrdinalIgnoreCase))
                {
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                    return null;
                }

                var fields = _ReadFields(request);
                if (!fields.TryGetValue("state", out var state) ||
                    !string.Equals(state, expectedState, StringComparison.Ordinal))
                {
                    ModBase.Log("[TCS WebLogin] 回调 state 校验失败，已忽略", ModBase.LogLevel.Debug);
                    _WritePage(response, HttpStatusCode.BadRequest, "校验失败",
                        "state 参数不匹配，请回到启动器重新发起网页快捷登录。", false);
                    return null;
                }

                if (fields.TryGetValue("error", out var error))
                {
                    var detail = fields.GetValueOrDefault("error_description") ?? error;
                    _WritePage(response, HttpStatusCode.OK, "登录失败", detail, false);
                    return fields;
                }

                _WritePage(response, HttpStatusCode.OK, "登录成功",
                    "已经拿到登录凭据，可以关闭此页面回到启动器了。", true);
                return fields;
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "[TCS WebLogin] 处理回调出错", ModBase.LogLevel.Debug);
                try
                {
                    response.StatusCode = (int)HttpStatusCode.InternalServerError;
                }
                catch
                {
                    // 响应可能已经结束
                }

                return null;
            }
            finally
            {
                try
                {
                    response.Close();
                }
                catch
                {
                    // 忽略关闭失败
                }
            }
        }

        private static Dictionary<string, string> _ReadFields(HttpListenerRequest request)
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!request.HasEntityBody) return fields;
            string body;
            using (var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8))
                body = reader.ReadToEnd();
            foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var index = pair.IndexOf('=');
                var key = index < 0 ? pair : pair[..index];
                var value = index < 0 ? string.Empty : pair[(index + 1)..];
                fields[WebUtility.UrlDecode(key)] = WebUtility.UrlDecode(value);
            }

            return fields;
        }

        private static void _WritePage(HttpListenerResponse response, HttpStatusCode status, string title,
            string message, bool success)
        {
            response.StatusCode = (int)status;
            response.ContentType = "text/html; charset=utf-8";
            var html = _BuildPage(title, message, success);
            var bytes = Encoding.UTF8.GetBytes(html);
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
            response.OutputStream.Flush();
        }

        private static string _BuildPage(string title, string message, bool success)
        {
            var accent = success ? "#2fa84f" : "#d9534f";
            var safeTitle = WebUtility.HtmlEncode(title);
            var safeMessage = WebUtility.HtmlEncode(message);
            return $$"""
                     <!DOCTYPE html>
                     <html lang="zh-CN">
                     <head>
                     <meta charset="utf-8">
                     <meta name="referrer" content="no-referrer">
                     <meta name="viewport" content="width=device-width, initial-scale=1">
                     <title>PCL TCS - {{safeTitle}}</title>
                     <style>
                     :root { color-scheme: light dark; }
                     body { margin: 0; height: 100vh; display: flex; align-items: center; justify-content: center;
                            font-family: "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif; background: #f2f4f7; color: #1b1f24; }
                     .card { background: #fff; border-radius: 14px; padding: 38px 46px; max-width: 460px;
                             box-shadow: 0 12px 40px rgba(15, 40, 80, .12); text-align: center; }
                     .dot { width: 46px; height: 46px; border-radius: 50%; margin: 0 auto 18px; background: {{accent}}; }
                     h1 { font-size: 21px; margin: 0 0 10px; }
                     p { font-size: 14px; line-height: 1.7; color: #5a6472; margin: 0 0 6px; }
                     .hint { margin-top: 16px; font-size: 12px; color: #93a0b0; }
                     @media (prefers-color-scheme: dark) {
                         body { background: #14171c; color: #e8ecf2; }
                         .card { background: #1e232b; box-shadow: 0 12px 40px rgba(0, 0, 0, .5); }
                         p { color: #a8b3c2; }
                     }
                     </style>
                     </head>
                     <body>
                     <div class="card">
                     <div class="dot"></div>
                     <h1>{{safeTitle}}</h1>
                     <p>{{safeMessage}}</p>
                     <p class="hint">PCL TCS · 网页快捷登录</p>
                     </div>
                     </body>
                     </html>
                     """;
        }

        public void Dispose()
        {
            try
            {
                _listener.Stop();
            }
            catch
            {
                // 忽略
            }

            try
            {
                _listener.Close();
            }
            catch
            {
                // 忽略
            }
        }
    }

    #endregion
}
