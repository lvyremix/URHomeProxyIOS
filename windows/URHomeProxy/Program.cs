using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using URHomeProxy.Core;
using URHomeProxy.Data;
using URHomeProxy.Models;
using URHomeProxy.Platform;
using URHomeProxy.Proxy;
using URHomeProxy.WebUI;

namespace URHomeProxy;

public static class Program
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--proxy-watch", StringComparer.OrdinalIgnoreCase))
            return WindowsSystemProxy.RunWatchdogMain();

        var headless = args.Contains("--headless", StringComparer.OrdinalIgnoreCase);
        var portOverride = ParseIntArg(args, "--port");
        var lanOverride = args.Contains("--lan", StringComparer.OrdinalIgnoreCase);

        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "URHomeProxy");
        Directory.CreateDirectory(dataDir);

        var prefsPath = Path.Combine(dataDir, "preferences.json");
        var prefs = LoadPreferences(prefsPath);
        if (portOverride is > 0) prefs.WebPort = portOverride.Value;
        if (lanOverride) prefs.LanShare = true;

        var apiToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

        var credStore = new DpapiSecretStore(Path.Combine(dataDir, "credentials.dpapi"));
        var savedCreds = credStore.Load();
        var urClient = new URNetworkClient();
        var analyzer = new ResidentialAnalyzer();
        var cache = new ProviderCache(Path.Combine(dataDir, "provider-cache.json"));
        var router = new SplitRouter();
        router.Configure(prefs.RoutingMode, prefs.CustomBypassDomains);
        var localProxy = new LocalProxyServer(router);
        var sysProxy = new WindowsSystemProxy();
        var engine = new HuntEngine(urClient, analyzer, cache);

        var runtime = new AppRuntimeState(
            dataDir, prefsPath, prefs, apiToken,
            credStore, savedCreds, urClient, analyzer, cache,
            localProxy, sysProxy, engine);

        engine.OnLockedAsync = async (locked, req) =>
        {
            if (req.AutoConnectProxy)
                await runtime.ActivateLockedProxyAsync(locked, req.AutoEnableSystemProxy, forceTakeover: false);
        };

        // Start background Exit IP Drift Watchdog
        using var appCts = new CancellationTokenSource();
        var watchdogTask = Task.Run(() => runtime.DriftWatchdogLoopAsync(appCts.Token));

        var webHost = BuildWebApplication(runtime);
        var hostTask = webHost.RunAsync(appCts.Token);

        var dashboardUrl = $"http://127.0.0.1:{prefs.WebPort}/?token={apiToken}";

        if (headless)
        {
            Console.WriteLine($"URHomeProxy headless mode listening on {dashboardUrl}");
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                appCts.Cancel();
            };
            try { hostTask.GetAwaiter().GetResult(); } catch { }
            runtime.ShutdownAsync().GetAwaiter().GetResult();
            return 0;
        }

        ApplicationConfiguration.Initialize();
        using var tray = new TrayApplication(
            dashboardUrl,
            stateProvider: () =>
            {
                if (engine.IsRunning)
                    return ("hunting", $"正在优选家宽 ({engine.Stats.Attempts})");
                if (engine.LockedResult is { } r && localProxy.IsRunning)
                    return ("locked", $"已锁定 {r.CountryName} 家宽 {r.Ip}");
                if (engine.LockedResult is { } r2)
                    return ("locked", $"已锁定 {r2.CountryName} {r2.Ip} (代理未启)");
                return ("idle", "待机 · 选择国家一键优选家宽");
            },
            isSystemProxyOn: () => sysProxy.IsEnabled,
            onToggleSystemProxy: () =>
            {
                try
                {
                    if (sysProxy.IsEnabled)
                    {
                        sysProxy.Disable();
                        engine.Emit("info", "info", "已关闭 Windows 系统代理");
                    }
                    else if (localProxy.IsRunning)
                    {
                        sysProxy.Enable($"127.0.0.1:{localProxy.Port}", forceTakeover: false);
                        engine.Emit("info", "ok", $"已开启 Windows 系统代理 -> 127.0.0.1:{localProxy.Port}");
                    }
                    else
                    {
                        MessageBox.Show("请先优选并锁定一个家宽节点启动本地代理。", "URHomeProxy", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "URHomeProxy 系统代理提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            },
            onExitRequested: () =>
            {
                appCts.Cancel();
                runtime.ShutdownAsync().GetAwaiter().GetResult();
            });

        Application.Run(tray);
        try { hostTask.Wait(TimeSpan.FromSeconds(3)); } catch { }
        return 0;
    }

    private static WebApplication BuildWebApplication(AppRuntimeState rt)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        var listenUrl = rt.Prefs.LanShare
            ? $"http://0.0.0.0:{rt.Prefs.WebPort}"
            : $"http://127.0.0.1:{rt.Prefs.WebPort}";
        builder.WebHost.UseUrls(listenUrl);

        var app = builder.Build();

        // Auth guard for /api/* (requires X-UR-Token header or ?token= query param)
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "";
            if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                var supplied = ctx.Request.Headers["X-UR-Token"].FirstOrDefault()
                               ?? ctx.Request.Query["token"].FirstOrDefault();
                if (!string.Equals(supplied, rt.ApiToken, StringComparison.Ordinal))
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsJsonAsync(new { error = "未授权请求：请通过本机控制台或扫描二维码打开" });
                    return;
                }
            }
            await next();
        });

        // Main unified Desktop + Mobile PWA page
        app.MapGet("/", (HttpContext ctx) =>
        {
            var html = IndexHtml.Render(rt.ApiToken, rt.Prefs.WebPort, rt.Prefs.ProxyPort);
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/mobile", (HttpContext ctx) =>
        {
            var html = IndexHtml.Render(rt.ApiToken, rt.Prefs.WebPort, rt.Prefs.ProxyPort);
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/manifest.webmanifest", () =>
        {
            var manifest = """
                {
                  "name": "URHomeProxy 家宽优选代理",
                  "short_name": "UR家宽",
                  "start_url": "/mobile",
                  "display": "standalone",
                  "background_color": "#0c0f15",
                  "theme_color": "#4f46e5"
                }
                """;
            return Results.Content(manifest, "application/manifest+json; charset=utf-8");
        });

        // ---- State & Catalog ----
        app.MapGet("/api/state", async (CancellationToken ct) =>
        {
            var lanIp = GetPrimaryLanIp();
            var account = await rt.GetAccountInfoAsync(ct);
            var locked = rt.Engine.LockedResult;
            var maskedLocked = locked is null
                ? null
                : new
                {
                    locked.Id,
                    locked.LockedAt,
                    locked.Ip,
                    locked.CountryCode,
                    locked.CountryName,
                    locked.Region,
                    locked.City,
                    locked.Isp,
                    locked.Org,
                    locked.Asn,
                    locked.LatencyMs,
                    locked.PurityScore,
                    locked.IsResidential,
                    locked.IsNative,
                    locked.SingleExitProbes,
                    locked.Diagnostics,
                    locked.Stages,
                    proxy = new
                    {
                        locked.Proxy.ClientId,
                        locked.Proxy.ProxyHost,
                        locked.Proxy.HttpProxyPort,
                        locked.Proxy.HttpsProxyPort,
                        token_masked = locked.Proxy.MaskedToken
                    }
                };

            return Results.Json(new
            {
                account,
                hunting = rt.Engine.IsRunning,
                stats = rt.Engine.Stats,
                locked = maskedLocked,
                proxy_status = rt.LocalProxy.GetStatus(rt.SysProxy.IsEnabled),
                preferences = rt.Prefs,
                cache_count = rt.Cache.Count,
                lan_ip = lanIp,
                mobile_url = string.IsNullOrEmpty(lanIp)
                    ? null
                    : $"http://{lanIp}:{rt.Prefs.WebPort}/mobile?token={rt.ApiToken}",
                pac_url = string.IsNullOrEmpty(lanIp)
                    ? $"http://127.0.0.1:{rt.Prefs.WebPort}/sub/{rt.ApiToken}/proxy.pac"
                    : $"http://{lanIp}:{rt.Prefs.WebPort}/sub/{rt.ApiToken}/proxy.pac",
                sub_base = string.IsNullOrEmpty(lanIp)
                    ? $"http://127.0.0.1:{rt.Prefs.WebPort}/sub/{rt.ApiToken}"
                    : $"http://{lanIp}:{rt.Prefs.WebPort}/sub/{rt.ApiToken}",
                recent_events = rt.Engine.GetRecentEvents().TakeLast(80)
            }, JsonOpts);
        });

        app.MapGet("/api/locations", async (CancellationToken ct) =>
        {
            try
            {
                var countries = await rt.GetLocationsCachedAsync(ct);
                return Results.Json(new
                {
                    countries,
                    isps = IspCatalog.ByCountry,
                    us_states = CountryCatalog.UsStateNames
                }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 502);
            }
        });

        // ---- Auth ----
        app.MapPost("/api/auth/code-login", async (HttpRequest req, CancellationToken ct) =>
        {
            try
            {
                var body = await req.ReadFromJsonAsync<CodeLoginDto>(ct);
                if (body is null || string.IsNullOrWhiteSpace(body.AuthCode))
                    return Results.BadRequest(new { error = "请粘贴 URnetwork 授权码" });

                var info = await rt.LoginWithAuthCodeAsync(body.AuthCode.Trim(), body.PersistAsApiKey, ct);
                return Results.Json(new { ok = true, account = info }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/api/auth/api-key", async (HttpRequest req, CancellationToken ct) =>
        {
            try
            {
                var body = await req.ReadFromJsonAsync<ApiKeyLoginDto>(ct);
                if (body is null || string.IsNullOrWhiteSpace(body.ApiKey))
                    return Results.BadRequest(new { error = "请输入 URnetwork API Key" });

                var info = await rt.LoginWithApiKeyAsync(body.ApiKey.Trim(), body.Persist, ct);
                return Results.Json(new { ok = true, account = info }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/api/auth/guest", async (CancellationToken ct) =>
        {
            try
            {
                var info = await rt.LoginAsGuestAsync(ct);
                return Results.Json(new { ok = true, account = info }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/api/auth/logout", async (CancellationToken ct) =>
        {
            await rt.LogoutAsync(ct);
            return Results.Json(new { ok = true }, JsonOpts);
        });

        // ---- Hunt & Inspect ----
        app.MapPost("/api/inspect", async (CancellationToken ct) =>
        {
            var token = rt.GetActiveToken();
            if (string.IsNullOrEmpty(token))
                return Results.Json(new { error = "请先连接 URnetwork 账号" }, statusCode: 400);

            try
            {
                var result = await rt.Engine.InspectActiveProxyAsync(token, new HuntRequest
                {
                    CountryCode = "",
                    RequireResidential = true,
                    ProxyCheckApiKey = rt.Prefs.ProxyCheckApiKey
                }, ct);
                if (result is null)
                    return Results.Json(new { found = false, message = "当前账号没有活跃代理，请直接选择国家开始优选" }, JsonOpts);

                if (result.Value.Eval.Passed && rt.Engine.LockedResult is not null)
                    await rt.ActivateLockedProxyAsync(rt.Engine.LockedResult, enableSystemProxy: false, forceTakeover: false);

                return Results.Json(new { found = true, passed = result.Value.Eval.Passed, eval = result.Value.Eval }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 500);
            }
        });

        app.MapPost("/api/hunt/start", async (HttpRequest req, CancellationToken ct) =>
        {
            var token = rt.GetActiveToken();
            if (string.IsNullOrEmpty(token))
                return Results.Json(new { error = "请先连接 URnetwork 账号（授权码或 API Key）" }, statusCode: 400);

            try
            {
                var huntReq = await req.ReadFromJsonAsync<HuntRequest>(ct) ?? new HuntRequest();
                if (string.IsNullOrWhiteSpace(huntReq.ProxyCheckApiKey))
                    huntReq.ProxyCheckApiKey = rt.Prefs.ProxyCheckApiKey;
                await rt.Engine.StartHuntAsync(token, rt.CurrentCreds?.PlanPro == true, huntReq);
                return Results.Json(new { ok = true }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/api/hunt/stop", async () =>
        {
            await rt.Engine.StopHuntAsync(rt.GetActiveToken());
            return Results.Json(new { ok = true }, JsonOpts);
        });

        app.MapPost("/api/cache/clear", () =>
        {
            rt.Cache.Clear();
            rt.Engine.Emit("info", "info", "已清空节点历史缓存");
            return Results.Json(new { ok = true }, JsonOpts);
        });

        // ---- Local Proxy & System Proxy ----
        app.MapPost("/api/proxy/connect", async (HttpRequest req) =>
        {
            var locked = rt.Engine.LockedResult;
            if (locked is null)
                return Results.Json(new { error = "尚未锁定家宽节点，请先点击优选家宽" }, statusCode: 400);

            var body = await req.ReadFromJsonAsync<ProxyToggleDto>();
            try
            {
                await rt.ActivateLockedProxyAsync(locked, body?.EnableSystemProxy == true, body?.ForceTakeover == true);
                return Results.Json(new { ok = true, status = rt.LocalProxy.GetStatus(rt.SysProxy.IsEnabled) }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message, status = rt.LocalProxy.GetStatus(rt.SysProxy.IsEnabled) }, statusCode: 400);
            }
        });

        app.MapPost("/api/proxy/disconnect", async () =>
        {
            rt.SysProxy.Disable();
            await rt.LocalProxy.StopAsync();
            rt.Engine.Emit("info", "info", "已断开本地代理并恢复 Windows 系统代理");
            return Results.Json(new { ok = true, status = rt.LocalProxy.GetStatus(rt.SysProxy.IsEnabled) }, JsonOpts);
        });

        app.MapPost("/api/proxy/system", async (HttpRequest req) =>
        {
            var body = await req.ReadFromJsonAsync<SystemProxyDto>();
            try
            {
                if (body?.Enabled == true)
                {
                    if (!rt.LocalProxy.IsRunning)
                    {
                        if (rt.Engine.LockedResult is null)
                            return Results.Json(new { error = "请先锁定一个家宽节点" }, statusCode: 400);
                        await rt.LocalProxy.StartAsync(rt.Prefs.ProxyPort, rt.Prefs.LanShare);
                    }
                    rt.SysProxy.Enable($"127.0.0.1:{rt.LocalProxy.Port}", body.ForceTakeover);
                    rt.Engine.Emit("info", "ok", $"已启用 Windows 系统代理 -> 127.0.0.1:{rt.LocalProxy.Port}");
                }
                else
                {
                    rt.SysProxy.Disable();
                    rt.Engine.Emit("info", "info", "已关闭 Windows 系统代理并恢复原设置");
                }
                return Results.Json(new { ok = true, status = rt.LocalProxy.GetStatus(rt.SysProxy.IsEnabled) }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/api/proxy/settings", async (HttpRequest req) =>
        {
            var updated = await req.ReadFromJsonAsync<AppPreferences>();
            if (updated is null) return Results.BadRequest(new { error = "配置无效" });

            var needRestartProxy = rt.LocalProxy.IsRunning &&
                                   (updated.ProxyPort != rt.Prefs.ProxyPort || updated.LanShare != rt.Prefs.LanShare);
            rt.Prefs.ProxyPort = Math.Clamp(updated.ProxyPort, 1024, 65535);
            rt.Prefs.RoutingMode = updated.RoutingMode == "global" ? "global" : "smart";
            rt.Prefs.LanShare = updated.LanShare;
            rt.Prefs.CustomBypassDomains = updated.CustomBypassDomains ?? [];
            rt.Prefs.DriftWatchdogEnabled = updated.DriftWatchdogEnabled;
            rt.Prefs.DriftCheckIntervalSec = Math.Clamp(updated.DriftCheckIntervalSec, 30, 3600);
            rt.Prefs.ProxyCheckApiKey = string.IsNullOrWhiteSpace(updated.ProxyCheckApiKey) ? null : updated.ProxyCheckApiKey.Trim();

            rt.LocalProxy.Router.Configure(rt.Prefs.RoutingMode, rt.Prefs.CustomBypassDomains);
            SavePreferences(rt.PrefsPath, rt.Prefs);

            if (needRestartProxy)
            {
                var wasSys = rt.SysProxy.IsEnabled;
                if (wasSys) rt.SysProxy.Disable();
                await rt.LocalProxy.RestartAsync(rt.Prefs.ProxyPort, rt.Prefs.LanShare);
                if (wasSys) rt.SysProxy.Enable($"127.0.0.1:{rt.LocalProxy.Port}", forceTakeover: true);
            }

            rt.Engine.Emit("info", "info",
                $"代理设置已保存（端口 {rt.Prefs.ProxyPort}，模式 {(rt.Prefs.RoutingMode == "global" ? "全局家宽" : "智能分流")}，局域网共享 {(rt.Prefs.LanShare ? "开" : "关")}）");
            return Results.Json(new { ok = true, preferences = rt.Prefs, status = rt.LocalProxy.GetStatus(rt.SysProxy.IsEnabled) }, JsonOpts);
        });

        // ---- Exports & iOS Subscription / Profile Endpoints ----
        app.MapGet("/api/export", () =>
        {
            var locked = rt.Engine.LockedResult;
            if (locked is null) return Results.Json(new { error = "当前没有已锁定的家宽节点" }, statusCode: 404);
            var lanIp = GetPrimaryLanIp();
            return Results.Json(ProxyExporters.BuildAllExports(locked, lanIp, rt.Prefs.ProxyPort), JsonOpts);
        });

        app.MapGet("/sub/{subToken}/{fileName}", (string subToken, string fileName) =>
        {
            if (!string.Equals(subToken, rt.ApiToken, StringComparison.Ordinal))
                return Results.NotFound("Invalid subscription token");

            var lanIp = GetPrimaryLanIp() ?? "127.0.0.1";
            if (fileName.Equals("proxy.pac", StringComparison.OrdinalIgnoreCase))
            {
                var pac = ProxyExporters.BuildPacScript(lanIp, rt.Prefs.ProxyPort, rt.Prefs.RoutingMode == "smart");
                return Results.Content(pac, "application/x-ns-proxy-autoconfig; charset=utf-8");
            }

            var locked = rt.Engine.LockedResult;
            if (locked is null)
                return Results.NotFound("No residential IP locked yet");

            return fileName.ToLowerInvariant() switch
            {
                "clash.yaml" => Results.Content(ProxyExporters.BuildClashYaml(locked), "text/yaml; charset=utf-8"),
                "shadowrocket.txt" => Results.Content(ProxyExporters.BuildBase64Subscription(locked), "text/plain; charset=utf-8"),
                "surge.conf" => Results.Content(ProxyExporters.BuildSurgeConf(locked), "text/plain; charset=utf-8"),
                "loon.conf" => Results.Content(ProxyExporters.FormatLoonLine(locked), "text/plain; charset=utf-8"),
                "qx.conf" => Results.Content(ProxyExporters.FormatQuantumultXLine(locked), "text/plain; charset=utf-8"),
                "singbox.json" => Results.Content(ProxyExporters.BuildSingBoxJson(locked), "application/json; charset=utf-8"),
                "profile.mobileconfig" => Results.File(
                    Encoding.UTF8.GetBytes(ProxyExporters.BuildAppleMobileConfig(
                        $"http://{lanIp}:{rt.Prefs.WebPort}/sub/{rt.ApiToken}/proxy.pac", locked)),
                    "application/x-apple-aspen-config",
                    $"URHomeProxy-{locked.CountryCode}-{locked.Ip}.mobileconfig"),
                _ => Results.NotFound("Unsupported format")
            };
        });

        // ---- Live SSE Event Stream ----
        app.MapGet("/api/events", async (HttpContext ctx, CancellationToken ct) =>
        {
            ctx.Response.Headers.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";

            var channel = System.Threading.Channels.Channel.CreateUnbounded<HuntEventMessage>();
            var subId = rt.Engine.Subscribe(ev => channel.Writer.TryWrite(ev));
            try
            {
                // Replay recent logs on initial connect
                foreach (var old in rt.Engine.GetRecentEvents().TakeLast(40))
                {
                    var line = $"data: {JsonSerializer.Serialize(old, JsonOpts)}\n\n";
                    await ctx.Response.WriteAsync(line, ct);
                }
                await ctx.Response.Body.FlushAsync(ct);

                while (!ct.IsCancellationRequested)
                {
                    var readTask = channel.Reader.WaitToReadAsync(ct).AsTask();
                    var delayTask = Task.Delay(TimeSpan.FromSeconds(15), ct);
                    var done = await Task.WhenAny(readTask, delayTask);
                    if (done == delayTask)
                    {
                        await ctx.Response.WriteAsync(": keepalive\n\n", ct);
                        await ctx.Response.Body.FlushAsync(ct);
                        continue;
                    }

                    while (channel.Reader.TryRead(out var ev))
                    {
                        var line = $"data: {JsonSerializer.Serialize(ev, JsonOpts)}\n\n";
                        await ctx.Response.WriteAsync(line, ct);
                    }
                    await ctx.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                rt.Engine.Unsubscribe(subId);
            }
        });

        return app;
    }

    private static int? ParseIntArg(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out var n))
                return n;
        }
        return null;
    }

    private static AppPreferences LoadPreferences(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(path)) ?? new AppPreferences();
        }
        catch { }
        return new AppPreferences();
    }

    private static void SavePreferences(string path, AppPreferences prefs)
    {
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(prefs, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private static string? GetPrimaryLanIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var desc = (ni.Description + " " + ni.Name).ToLowerInvariant();
                if (desc.Contains("virtual") || desc.Contains("vmware") || desc.Contains("vethernet") || desc.Contains("wsl"))
                    continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        return ua.Address.ToString();
                }
            }
        }
        catch { }
        return null;
    }

    private sealed record CodeLoginDto(string AuthCode, bool PersistAsApiKey = true);
    private sealed record ApiKeyLoginDto(string ApiKey, bool Persist = true);
    private sealed record ProxyToggleDto(bool EnableSystemProxy = false, bool ForceTakeover = false);
    private sealed record SystemProxyDto(bool Enabled, bool ForceTakeover = false);
}

internal sealed class AppRuntimeState
{
    public string DataDir { get; }
    public string PrefsPath { get; }
    public AppPreferences Prefs { get; }
    public string ApiToken { get; }
    public DpapiSecretStore CredStore { get; }
    public SavedCredentials? CurrentCreds { get; private set; }
    public bool PersistCredentials { get; private set; }
    public IURNetworkClient UrClient { get; }
    public IResidentialAnalyzer Analyzer { get; }
    public ProviderCache Cache { get; }
    public LocalProxyServer LocalProxy { get; }
    public WindowsSystemProxy SysProxy { get; }
    public HuntEngine Engine { get; }

    private List<CountryOption>? _locationsCache;
    private DateTimeOffset _locationsFetchedAt;

    public AppRuntimeState(
        string dataDir, string prefsPath, AppPreferences prefs, string apiToken,
        DpapiSecretStore credStore, SavedCredentials? initialCreds,
        IURNetworkClient urClient, IResidentialAnalyzer analyzer, ProviderCache cache,
        LocalProxyServer localProxy, WindowsSystemProxy sysProxy, HuntEngine engine)
    {
        DataDir = dataDir;
        PrefsPath = prefsPath;
        Prefs = prefs;
        ApiToken = apiToken;
        CredStore = credStore;
        CurrentCreds = initialCreds;
        PersistCredentials = initialCreds is not null;
        UrClient = urClient;
        Analyzer = analyzer;
        Cache = cache;
        LocalProxy = localProxy;
        SysProxy = sysProxy;
        Engine = engine;
    }

    public string? GetActiveToken() => string.IsNullOrWhiteSpace(CurrentCreds?.Token) ? null : CurrentCreds!.Token;

    public async Task<List<CountryOption>> GetLocationsCachedAsync(CancellationToken ct)
    {
        if (_locationsCache is not null && DateTimeOffset.UtcNow - _locationsFetchedAt < TimeSpan.FromMinutes(10))
            return _locationsCache;
        _locationsCache = await UrClient.GetLocationsAsync(ct);
        _locationsFetchedAt = DateTimeOffset.UtcNow;
        return _locationsCache;
    }

    public async Task<AccountInfo> GetAccountInfoAsync(CancellationToken ct)
    {
        if (CurrentCreds is null || string.IsNullOrEmpty(CurrentCreds.Token))
            return new AccountInfo(false, "none", null, null, false, 1, 0, false);

        var activeCount = 0;
        var pro = CurrentCreds.PlanPro;
        try
        {
            var (proxies, planPro) = await UrClient.ListProxiesAsync(CurrentCreds.Token, ct);
            activeCount = proxies.Count;
            pro = planPro;
            CurrentCreds.PlanPro = pro;
        }
        catch { }

        return new AccountInfo(true, CurrentCreds.AuthMode, CurrentCreds.EmailMasked,
            CurrentCreds.NetworkName, pro, pro ? 20 : 1, activeCount, PersistCredentials);
    }

    public async Task<AccountInfo> LoginWithAuthCodeAsync(string authCode, bool persistAsApiKey, CancellationToken ct)
    {
        var (jwt, sessionId) = await UrClient.RedeemAuthCodeAsync(authCode, ct);
        var finalToken = jwt;
        var authMode = "jwt";

        if (persistAsApiKey)
        {
            try
            {
                finalToken = await UrClient.CreateApiKeyAsync(jwt, "URHomeProxy-Win", ct);
                authMode = "api_key";
                // Revoke temporary JWT session since we have a dedicated API Key
                _ = UrClient.RevokeSessionAsync(jwt, sessionId, CancellationToken.None);
                sessionId = null;
            }
            catch
            {
                // Fall back to JWT if account reached API key limit
            }
        }

        return await FinalizeLoginAsync(finalToken, authMode, sessionId, persistAsApiKey, ct);
    }

    public Task<AccountInfo> LoginWithApiKeyAsync(string apiKey, bool persist, CancellationToken ct) =>
        FinalizeLoginAsync(apiKey, "api_key", null, persist, ct);

    public async Task<AccountInfo> LoginAsGuestAsync(CancellationToken ct)
    {
        var jwt = await UrClient.CreateGuestJwtAsync(ct);
        return await FinalizeLoginAsync(jwt, "guest", null, persist: true, ct);
    }

    private async Task<AccountInfo> FinalizeLoginAsync(string token, string mode, string? sessionId, bool persist, CancellationToken ct)
    {
        string? email = null, netName = null;
        try { (email, netName) = await UrClient.GetUserAsync(token, ct); } catch { }
        var (proxies, planPro) = await UrClient.ListProxiesAsync(token, ct);

        var creds = new SavedCredentials
        {
            AuthMode = mode,
            Token = token,
            UpstreamSessionId = sessionId,
            EmailMasked = MaskEmail(email),
            NetworkName = netName,
            PlanPro = planPro
        };

        CurrentCreds = creds;
        PersistCredentials = persist;
        if (persist) CredStore.Save(creds);
        else CredStore.Clear();

        Engine.Emit("auth", "ok", $"已连接 URnetwork 账号（{creds.EmailMasked ?? creds.NetworkName ?? mode}，{(planPro ? "Pro 20 槽位" : "免费版 1 槽位")}）");
        return new AccountInfo(true, mode, creds.EmailMasked, creds.NetworkName, planPro, planPro ? 20 : 1, proxies.Count, persist);
    }

    public async Task LogoutAsync(CancellationToken ct)
    {
        await Engine.StopHuntAsync(GetActiveToken());
        SysProxy.Disable();
        await LocalProxy.StopAsync();

        if (CurrentCreds is { AuthMode: "jwt", Token: not "" })
            await UrClient.RevokeSessionAsync(CurrentCreds.Token, CurrentCreds.UpstreamSessionId, ct);

        CurrentCreds = null;
        PersistCredentials = false;
        CredStore.Clear();
        Engine.SetLockedResult(null);
        Engine.Emit("auth", "info", "已安全退出账号并清除本地凭据");
    }

    public async Task ActivateLockedProxyAsync(LockedResidentialResult locked, bool enableSystemProxy, bool forceTakeover)
    {
        LocalProxy.SetUpstream(locked.Proxy, locked.Ip, locked.CountryName);
        await LocalProxy.StartAsync(Prefs.ProxyPort, Prefs.LanShare);
        Engine.Emit("proxy", "ok",
            $"本地家宽代理已启动：{LocalProxy.BindAddress}:{LocalProxy.Port}（HTTP + SOCKS5）-> 锁定出口 {locked.Ip} ({locked.CountryName})");

        if (enableSystemProxy)
        {
            try
            {
                SysProxy.Enable($"127.0.0.1:{LocalProxy.Port}", forceTakeover);
                Engine.Emit("proxy", "ok", $"Windows 系统代理已自动接管 -> 127.0.0.1:{LocalProxy.Port}，现在浏览器流量已直通家宽！");
            }
            catch (Exception ex)
            {
                Engine.Emit("proxy", "warn", ex.Message);
            }
        }
    }

    public async Task DriftWatchdogLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var interval = Math.Clamp(Prefs.DriftCheckIntervalSec, 30, 3600);
            try { await Task.Delay(TimeSpan.FromSeconds(interval), ct); }
            catch { break; }

            if (!Prefs.DriftWatchdogEnabled) continue;
            var locked = Engine.LockedResult;
            if (locked is null || !LocalProxy.IsRunning || Engine.IsRunning) continue;

            try
            {
                var (curIp, _) = await Analyzer.QuickExitProbeAsync(locked.Proxy, ct);
                if (string.IsNullOrEmpty(curIp))
                {
                    LocalProxy.SetDriftStatus("offline");
                    Engine.Emit("drift", "warn", $"出口巡检告警：家宽节点 {locked.Ip} 暂时无响应");
                }
                else if (!string.Equals(curIp, locked.Ip, StringComparison.OrdinalIgnoreCase))
                {
                    LocalProxy.SetDriftStatus($"drifted:{curIp}");
                    Engine.Emit("drift", "warn", $"出口漂移告警：原锁定 IP {locked.Ip} 已变为 {curIp}，建议重新优选！");
                }
                else
                {
                    LocalProxy.SetDriftStatus("locked");
                }
            }
            catch { }
        }
    }

    public async Task ShutdownAsync()
    {
        await Engine.StopHuntAsync(GetActiveToken());
        SysProxy.Disable();
        await LocalProxy.StopAsync();
        if (CurrentCreds is { AuthMode: "jwt" } && !PersistCredentials)
        {
            try { await UrClient.RevokeSessionAsync(CurrentCreds.Token, CurrentCreds.UpstreamSessionId); } catch { }
        }
    }

    private static string? MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var at = email.IndexOf('@');
        if (at <= 1) return "***";
        var prefix = email[..Math.Min(2, at)];
        return $"{prefix}***{email[at..]}";
    }
}
