using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
        var accountsPath = Path.Combine(dataDir, "accounts.dpapi");
        var urClient = new URNetworkClient();
        urClient.ConfigureBootstrapProxy(prefs.BootstrapProxyUrl);

        var analyzer = new ResidentialAnalyzer();
        var unlockChecker = new UnlockChecker();
        var notifier = new WebhookNotifier();
        var cache = new ProviderCache(Path.Combine(dataDir, "provider-cache.json"));
        var favorites = new FavoriteStore(Path.Combine(dataDir, "favorites.json"));
        var router = new SplitRouter();
        router.Configure(prefs.RoutingMode, prefs.CustomBypassDomains, prefs.CustomProxyDomains);
        var localProxy = new LocalProxyServer(router);
        localProxy.SetKillSwitchEnabled(prefs.KillSwitchEnabled);
        var sysProxy = new WindowsSystemProxy();
        var engine = new HuntEngine(urClient, analyzer, cache);

        var runtime = new AppRuntimeState(
            dataDir, prefsPath, prefs, apiToken,
            credStore, accountsPath, urClient, analyzer, unlockChecker, notifier, cache, favorites,
            localProxy, sysProxy, engine);

        engine.OnLockedAsync = async (locked, req) =>
        {
            runtime.RecordLockedResult(locked, req.CountryLocationId);
            if (req.AutoConnectProxy)
                await runtime.ActivateLockedProxyAsync(locked, req.AutoEnableSystemProxy, forceTakeover: false);
            if (req.AutoUnlockCheck)
                _ = Task.Run(() => runtime.RunUnlockCheckAsync(locked, CancellationToken.None));
        };

        engine.OnNotifyAsync = async (eventKind, title, body) =>
        {
            if (string.IsNullOrWhiteSpace(runtime.Prefs.WebhookUrl)) return;
            var shouldSend = eventKind switch
            {
                "lock" => runtime.Prefs.NotifyOnLock,
                "checkpoint" => runtime.Prefs.NotifyOnCheckpoint,
                _ => runtime.Prefs.NotifyOnAlert
            };
            if (!shouldSend) return;
            var (ok, detail) = await runtime.Notifier.SendAsync(runtime.Prefs.WebhookUrl, title, body);
            if (!ok)
                runtime.Engine.Emit("warn", "warn", $"Webhook 推送失败：{detail}");
        };

        // Start background Exit IP Drift Watchdog (with Fail-Closed Kill Switch & Auto-Heal)
        using var appCts = new CancellationTokenSource();
        var watchdogTask = Task.Run(() => runtime.DriftWatchdogLoopAsync(appCts.Token));

        // Bind WebHost to 0.0.0.0 by default so iPhone mobile console & subscription URLs work immediately on LAN.
        // LocalProxyServer (port 18790) still strictly obeys rt.Prefs.LanShare.
        var webHost = BuildWebApplication(runtime, $"http://0.0.0.0:{prefs.WebPort}");
        Task hostTask;
        try
        {
            webHost.StartAsync(appCts.Token).GetAwaiter().GetResult();
            hostTask = webHost.WaitForShutdownAsync(appCts.Token);
        }
        catch
        {
            try { webHost.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
            webHost = BuildWebApplication(runtime, $"http://127.0.0.1:{prefs.WebPort}");
            hostTask = webHost.RunAsync(appCts.Token);
        }

        var dashboardUrl = $"http://127.0.0.1:{prefs.WebPort}/?token={apiToken}";

        if (headless)
        {
            Console.WriteLine($"URHomeProxy v1.2.0 headless mode listening on {dashboardUrl}");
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
                if (localProxy.IsKillSwitchTripped)
                    return ("idle", "⚠ 防泄漏熔断中 · 等待自愈");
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

    private static WebApplication BuildWebApplication(AppRuntimeState rt, string listenUrl)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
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

        app.MapGet("/", () => Results.Content(IndexHtml.Render(rt.ApiToken, rt.Prefs.WebPort, rt.Prefs.ProxyPort), "text/html; charset=utf-8"));
        app.MapGet("/mobile", () => Results.Content(IndexHtml.Render(rt.ApiToken, rt.Prefs.WebPort, rt.Prefs.ProxyPort), "text/html; charset=utf-8"));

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
            var maskedPool = rt.GetPoolSnapshot().Select(MaskLocked).ToList();

            return Results.Json(new
            {
                version = "1.2.0",
                account,
                accounts = rt.GetAccountSummaries(),
                pool = maskedPool,
                favorites_count = rt.Favorites.List().Count,
                hunting = rt.Engine.IsRunning,
                awaiting_continue = rt.Engine.AwaitingContinue,
                checkpoint = rt.Engine.PendingCheckpoint,
                stats = rt.Engine.Stats,
                locked = locked is null ? null : MaskLocked(locked),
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

        app.MapGet("/api/locations/search", async (string? q, CancellationToken ct) =>
        {
            try
            {
                var items = await rt.UrClient.SearchLocationsAsync(q ?? "", "speed", ct);
                return Results.Json(new { locations = items }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 502);
            }
        });

        // ---- Auth & Multi-Account Pool ----
        app.MapPost("/api/auth/code-login", async (HttpRequest req, CancellationToken ct) =>
        {
            try
            {
                var body = await req.ReadFromJsonAsync<CodeLoginDto>(JsonOpts, ct);
                if (body is null || string.IsNullOrWhiteSpace(body.AuthCode))
                    return Results.BadRequest(new { error = "请粘贴 URnetwork 授权码" });

                var info = await rt.LoginWithAuthCodeAsync(body.AuthCode.Trim(), body.PersistAsApiKey, ct);
                return Results.Json(new { ok = true, account = info, accounts = rt.GetAccountSummaries() }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/api/auth/password-login", async (HttpRequest req, CancellationToken ct) =>
        {
            try
            {
                var body = await req.ReadFromJsonAsync<PasswordLoginDto>(JsonOpts, ct);
                if (body is null || string.IsNullOrWhiteSpace(body.UserAuth) || string.IsNullOrEmpty(body.Password))
                    return Results.BadRequest(new { error = "请输入 URnetwork 账号（邮箱/用户名）和密码" });

                var info = await rt.LoginWithPasswordAsync(body.UserAuth.Trim(), body.Password, body.PersistAsApiKey, ct);
                return Results.Json(new { ok = true, account = info, accounts = rt.GetAccountSummaries() }, JsonOpts);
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
                var body = await req.ReadFromJsonAsync<ApiKeyLoginDto>(JsonOpts, ct);
                if (body is null || string.IsNullOrWhiteSpace(body.ApiKey))
                    return Results.BadRequest(new { error = "请输入 URnetwork API Key" });

                var info = await rt.LoginWithApiKeyAsync(body.ApiKey, body.Persist, ct);
                return Results.Json(new { ok = true, account = info, accounts = rt.GetAccountSummaries() }, JsonOpts);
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
                return Results.Json(new { ok = true, account = info, accounts = rt.GetAccountSummaries() }, JsonOpts);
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

        app.MapGet("/api/accounts", () => Results.Json(new { accounts = rt.GetAccountSummaries() }, JsonOpts));

        app.MapPost("/api/accounts/auto-create", async (CancellationToken ct) =>
        {
            try
            {
                var created = await rt.AutoCreateAndAddAccountAsync(ct);
                return Results.Json(new { ok = true, created, accounts = rt.GetAccountSummaries() }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/api/accounts/select", async (HttpRequest req, CancellationToken ct) =>
        {
            var body = await req.ReadFromJsonAsync<SelectAccountDto>(JsonOpts, ct);
            if (body is null || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "缺少账号 ID" });

            var ok = await rt.SelectAccountAsync(body.Id, ct);
            if (!ok) return Results.NotFound(new { error = "未找到指定账号" });
            return Results.Json(new { ok = true, accounts = rt.GetAccountSummaries() }, JsonOpts);
        });

        app.MapDelete("/api/accounts/{id}", (string id) =>
        {
            var ok = rt.RemoveAccount(id);
            return ok
                ? Results.Json(new { ok = true, accounts = rt.GetAccountSummaries() }, JsonOpts)
                : Results.NotFound(new { error = "未找到指定账号" });
        });

        app.MapPost("/api/accounts/balance", async (CancellationToken ct) =>
        {
            await rt.RefreshAllBalancesAsync(ct);
            return Results.Json(new { ok = true, accounts = rt.GetAccountSummaries() }, JsonOpts);
        });

        // ---- Favorites (One-Click Reconnect) ----
        app.MapGet("/api/favorites", () => Results.Json(new { favorites = rt.Favorites.List() }, JsonOpts));

        app.MapPost("/api/favorites/reconnect", async (HttpRequest req, CancellationToken ct) =>
        {
            var body = await req.ReadFromJsonAsync<FavoriteReconnectDto>(JsonOpts, ct);
            if (body is null || string.IsNullOrWhiteSpace(body.ProviderClientId))
                return Results.BadRequest(new { error = "缺少 provider_client_id" });

            var acc = rt.GetCurrentAccount();
            if (acc is null)
                return Results.Json(new { error = "请先连接 URnetwork 账号" }, statusCode: 400);

            var fav = rt.Favorites.Get(body.ProviderClientId);
            if (fav is null)
                return Results.NotFound(new { error = "收藏夹中未找到该节点" });

            try
            {
                var locked = await rt.Engine.ReconnectFavoriteAsync(acc, fav, null, ct);
                if (locked is null)
                    return Results.Json(new { ok = false, error = "该收藏节点当前不可用或已变动，请尝试重新优选" }, statusCode: 409);

                return Results.Json(new { ok = true, locked = MaskLocked(locked) }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 500);
            }
        });

        app.MapDelete("/api/favorites/{providerClientId}", (string providerClientId) =>
        {
            rt.Favorites.Remove(providerClientId);
            return Results.Json(new { ok = true, favorites = rt.Favorites.List() }, JsonOpts);
        });

        // ---- Active Locked Pool ----
        app.MapGet("/api/pool", () => Results.Json(new { pool = rt.GetPoolSnapshot().Select(MaskLocked).ToList() }, JsonOpts));

        app.MapPost("/api/pool/activate/{id}", async (string id) =>
        {
            var node = rt.GetPoolNode(id);
            if (node is null) return Results.NotFound(new { error = "节点池中未找到该节点" });
            rt.Engine.SetLockedResult(node);
            await rt.ActivateLockedProxyAsync(node, enableSystemProxy: rt.SysProxy.IsEnabled, forceTakeover: true);
            return Results.Json(new { ok = true, locked = MaskLocked(node) }, JsonOpts);
        });

        app.MapDelete("/api/pool/{id}", (string id) =>
        {
            rt.RemovePoolNode(id);
            return Results.Json(new { ok = true, pool = rt.GetPoolSnapshot().Select(MaskLocked).ToList() }, JsonOpts);
        });

        // ---- Hunt & Inspect ----
        app.MapPost("/api/inspect", async (CancellationToken ct) =>
        {
            var acc = rt.GetCurrentAccount();
            if (acc is null)
                return Results.Json(new { error = "请先连接 URnetwork 账号" }, statusCode: 400);

            try
            {
                var result = await rt.Engine.InspectActiveProxyAsync(acc.Token, new HuntRequest
                {
                    CountryCode = "",
                    RequireResidential = true,
                    ProxyCheckApiKey = rt.Prefs.ProxyCheckApiKey
                }, acc.Id, acc.Name, ct);
                if (result is null)
                    return Results.Json(new { found = false, message = "当前账号没有活跃代理，请直接选择国家开始优选" }, JsonOpts);

                if (result.Value.Eval.Passed && rt.Engine.LockedResult is not null)
                {
                    rt.RecordLockedResult(rt.Engine.LockedResult, "");
                    await rt.ActivateLockedProxyAsync(rt.Engine.LockedResult, enableSystemProxy: false, forceTakeover: false);
                }

                return Results.Json(new { found = true, passed = result.Value.Eval.Passed, eval = result.Value.Eval }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 500);
            }
        });

        app.MapPost("/api/hunt/start", async (HttpRequest req, CancellationToken ct) =>
        {
            var accounts = rt.GetAccountsSnapshot();
            if (accounts.Count == 0)
                return Results.Json(new { error = "请先连接 URnetwork 账号（授权码、API Key 或一键生成免费小号）" }, statusCode: 400);

            try
            {
                var huntReq = await req.ReadFromJsonAsync<HuntRequest>(ct) ?? new HuntRequest();
                if (string.IsNullOrWhiteSpace(huntReq.ProxyCheckApiKey))
                    huntReq.ProxyCheckApiKey = rt.Prefs.ProxyCheckApiKey;

                // Put currently selected account first
                var currentId = rt.GetCurrentAccount()?.Id;
                var ordered = accounts.OrderByDescending(a => a.Id == currentId).ToList();
                await rt.Engine.StartHuntWithAccountsAsync(ordered, huntReq);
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

        app.MapPost("/api/hunt/continue", async (HttpRequest req, CancellationToken ct) =>
        {
            var body = await req.ReadFromJsonAsync<ContinueHuntDto>(JsonOpts, ct) ?? new ContinueHuntDto(true);
            var accepted = rt.Engine.SubmitContinueDecision(new ContinueDecision(
                body.Continue,
                body.ExtraRounds > 0 ? body.ExtraRounds : 25,
                body.Unlimited,
                body.Relax));
            if (!accepted)
                return Results.Json(new { ok = false, error = "当前没有等待确认的优选任务" }, statusCode: 409);
            return Results.Json(new { ok = true }, JsonOpts);
        });

        app.MapPost("/api/proxy/unlock-check", async (CancellationToken ct) =>
        {
            var locked = rt.Engine.LockedResult;
            if (locked is null)
                return Results.Json(new { error = "尚未锁定家宽节点" }, statusCode: 400);

            var unlocks = await rt.RunUnlockCheckAsync(locked, ct);
            return Results.Json(new { ok = true, unlocks }, JsonOpts);
        });

        app.MapPost("/api/pool/health", async (CancellationToken ct) =>
        {
            var nodes = rt.GetPoolSnapshot();
            var tasks = nodes.Select(async n =>
            {
                try
                {
                    var (obsIp, ms) = await rt.Analyzer.QuickExitProbeAsync(n.Proxy, ct);
                    if (string.IsNullOrEmpty(obsIp))
                        return new PoolHealthItem(n.Id, n.Ip, "offline", Math.Round(ms, 1), null);
                    var ok = string.Equals(obsIp, n.Ip, StringComparison.OrdinalIgnoreCase);
                    return new PoolHealthItem(n.Id, n.Ip, ok ? "ok" : "drifted", Math.Round(ms, 1), obsIp);
                }
                catch
                {
                    return new PoolHealthItem(n.Id, n.Ip, "offline", 0, null);
                }
            });
            var items = await Task.WhenAll(tasks);
            return Results.Json(new { ok = true, items }, JsonOpts);
        });

        app.MapPost("/api/notify/test", async (HttpRequest req, CancellationToken ct) =>
        {
            var body = await req.ReadFromJsonAsync<NotifyTestDto>(JsonOpts, ct);
            var url = string.IsNullOrWhiteSpace(body?.WebhookUrl) ? rt.Prefs.WebhookUrl : body.WebhookUrl.Trim();
            var (ok, detail) = await rt.Notifier.SendAsync(
                url,
                "🔔 URHomeProxy 通知测试",
                "Webhook 推送已连通！后续将在锁定家宽、满轮暂停询问、防泄漏熔断时通知你。",
                ct);
            return Results.Json(new { ok, detail }, JsonOpts, statusCode: ok ? 200 : 400);
        });

        app.MapPost("/api/cache/clear", () =>
        {
            rt.Cache.Clear();
            rt.Engine.Emit("info", "info", "已清空节点历史缓存（收藏夹不受影响）");
            return Results.Json(new { ok = true }, JsonOpts);
        });

        // ---- Local Proxy, Kill Switch, Speedtest & System Proxy ----
        app.MapPost("/api/proxy/speedtest", async (CancellationToken ct) =>
        {
            var locked = rt.Engine.LockedResult;
            if (locked is null)
                return Results.Json(new { error = "尚未锁定家宽节点" }, statusCode: 400);

            rt.Engine.Emit("info", "info", $"正在对锁定家宽 {locked.Ip} 进行真实下载吞吐测速…");
            var kbps = await rt.Analyzer.MeasureDownloadSpeedAsync(locked.Proxy, ct);
            if (!kbps.HasValue)
            {
                rt.Engine.Emit("warn", "warn", "测速节点暂时无响应或超时");
                return Results.Json(new { ok = false, error = "测速失败或超时" }, statusCode: 502);
            }

            var updated = locked with { SpeedKbps = kbps.Value };
            rt.Engine.SetLockedResult(updated);
            rt.UpdatePoolNode(updated);
            var mbps = Math.Round(kbps.Value * 8.0 / 1000.0, 2);
            rt.Engine.Emit("proxy", "ok", $"⚡ 测速完成：{locked.Ip} 下载速率 {kbps.Value:F0} KB/s ({mbps:F2} Mbps)");
            return Results.Json(new { ok = true, speed_kbps = kbps.Value, speed_mbps = mbps }, JsonOpts);
        });

        app.MapPost("/api/proxy/killswitch/reset", () =>
        {
            rt.LocalProxy.ResetKillSwitch();
            rt.LocalProxy.SetDriftStatus("locked");
            rt.Engine.Emit("proxy", "ok", "已手动解除防泄漏熔断，恢复本地代理转发");
            return Results.Json(new { ok = true, status = rt.LocalProxy.GetStatus(rt.SysProxy.IsEnabled) }, JsonOpts);
        });

        app.MapPost("/api/proxy/connect", async (HttpRequest req) =>
        {
            var locked = rt.Engine.LockedResult;
            if (locked is null)
                return Results.Json(new { error = "尚未锁定家宽节点，请先点击优选家宽" }, statusCode: 400);

            var body = await req.ReadFromJsonAsync<ProxyToggleDto>(JsonOpts);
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
            var body = await req.ReadFromJsonAsync<SystemProxyDto>(JsonOpts);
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
            var mode = updated.RoutingMode?.Trim().ToLowerInvariant() switch
            {
                "global" => "global",
                "focused" => "focused",
                _ => "smart"
            };
            rt.Prefs.ProxyPort = Math.Clamp(updated.ProxyPort, 1024, 65535);
            rt.Prefs.RoutingMode = mode;
            rt.Prefs.LanShare = updated.LanShare;
            rt.Prefs.CustomBypassDomains = updated.CustomBypassDomains ?? [];
            rt.Prefs.CustomProxyDomains = updated.CustomProxyDomains ?? [];
            rt.Prefs.DriftWatchdogEnabled = updated.DriftWatchdogEnabled;
            rt.Prefs.DriftCheckIntervalSec = Math.Clamp(updated.DriftCheckIntervalSec, 30, 3600);
            rt.Prefs.ProxyCheckApiKey = string.IsNullOrWhiteSpace(updated.ProxyCheckApiKey) ? null : updated.ProxyCheckApiKey.Trim();
            rt.Prefs.KillSwitchEnabled = updated.KillSwitchEnabled;
            rt.Prefs.AutoHealEnabled = updated.AutoHealEnabled;
            rt.Prefs.BootstrapProxyUrl = string.IsNullOrWhiteSpace(updated.BootstrapProxyUrl) ? null : updated.BootstrapProxyUrl.Trim();
            rt.Prefs.WebhookUrl = string.IsNullOrWhiteSpace(updated.WebhookUrl) ? null : updated.WebhookUrl.Trim();
            rt.Prefs.NotifyOnLock = updated.NotifyOnLock;
            rt.Prefs.NotifyOnCheckpoint = updated.NotifyOnCheckpoint;
            rt.Prefs.NotifyOnAlert = updated.NotifyOnAlert;

            rt.LocalProxy.Router.Configure(rt.Prefs.RoutingMode, rt.Prefs.CustomBypassDomains, rt.Prefs.CustomProxyDomains);
            rt.LocalProxy.SetKillSwitchEnabled(rt.Prefs.KillSwitchEnabled);
            rt.UrClient.ConfigureBootstrapProxy(rt.Prefs.BootstrapProxyUrl);
            SavePreferences(rt.PrefsPath, rt.Prefs);

            if (needRestartProxy)
            {
                var wasSys = rt.SysProxy.IsEnabled;
                if (wasSys) rt.SysProxy.Disable();
                await rt.LocalProxy.RestartAsync(rt.Prefs.ProxyPort, rt.Prefs.LanShare);
                if (wasSys) rt.SysProxy.Enable($"127.0.0.1:{rt.LocalProxy.Port}", forceTakeover: true);
            }

            var modeLabel = rt.Prefs.RoutingMode switch
            {
                "global" => "全局家宽",
                "focused" => "关键业务分流",
                _ => "智能分流"
            };
            rt.Engine.Emit("info", "info",
                $"代理设置已保存（端口 {rt.Prefs.ProxyPort}，模式 {modeLabel}，防泄漏 {(rt.Prefs.KillSwitchEnabled ? "开" : "关")}，自动自愈 {(rt.Prefs.AutoHealEnabled ? "开" : "关")}）");
            return Results.Json(new { ok = true, preferences = rt.Prefs, status = rt.LocalProxy.GetStatus(rt.SysProxy.IsEnabled) }, JsonOpts);
        });

        // ---- Exports & Multi-Node Aggregate Subscriptions ----
        app.MapGet("/api/export", () =>
        {
            var pool = rt.GetPoolSnapshot();
            var locked = rt.Engine.LockedResult ?? pool.FirstOrDefault();
            if (locked is null) return Results.Json(new { error = "当前没有已锁定的家宽节点" }, statusCode: 404);
            var lanIp = GetPrimaryLanIp();
            var subBase = string.IsNullOrEmpty(lanIp)
                ? $"http://127.0.0.1:{rt.Prefs.WebPort}/sub/{rt.ApiToken}"
                : $"http://{lanIp}:{rt.Prefs.WebPort}/sub/{rt.ApiToken}";
            var exports = ProxyExporters.BuildAllExports(locked, lanIp, rt.Prefs.ProxyPort, subBase);
            if (pool.Count > 1)
            {
                exports["clash_yaml"] = ProxyExporters.BuildClashYaml(pool);
                exports["surge_conf"] = ProxyExporters.BuildSurgeConf(pool);
                exports["singbox_json"] = ProxyExporters.BuildSingBoxJson(pool);
            }
            return Results.Json(exports, JsonOpts);
        });

        app.MapGet("/sub/{subToken}/{fileName}", (string subToken, string fileName, HttpContext ctx) =>
        {
            if (!string.Equals(subToken, rt.ApiToken, StringComparison.Ordinal))
                return Results.NotFound("Invalid subscription token");

            var isDownload = string.Equals(ctx.Request.Query["download"].FirstOrDefault(), "1", StringComparison.Ordinal);
            var lanIp = GetPrimaryLanIp() ?? "127.0.0.1";
            if (fileName.Equals("proxy.pac", StringComparison.OrdinalIgnoreCase))
            {
                var pac = ProxyExporters.BuildPacScript(lanIp, rt.Prefs.ProxyPort, rt.Prefs.RoutingMode == "smart");
                if (isDownload)
                    return Results.File(Encoding.UTF8.GetBytes(pac), "application/x-ns-proxy-autoconfig; charset=utf-8", "proxy.pac");
                return Results.Content(pac, "application/x-ns-proxy-autoconfig; charset=utf-8");
            }

            var pool = rt.GetPoolSnapshot();
            var locked = rt.Engine.LockedResult ?? pool.FirstOrDefault();
            if (locked is null)
                return Results.NotFound("No residential IP locked yet");
            var nodes = pool.Count > 0 ? pool : [locked];

            var (content, contentType, dlName) = fileName.ToLowerInvariant() switch
            {
                "clash.yaml" => (ProxyExporters.BuildClashYaml(nodes), "text/yaml; charset=utf-8", "URHomeProxy-clash.yaml"),
                "shadowrocket.txt" => (ProxyExporters.BuildBase64Subscription(nodes), "text/plain; charset=utf-8", "URHomeProxy-shadowrocket.txt"),
                "surge.conf" => (ProxyExporters.BuildSurgeConf(nodes), "text/plain; charset=utf-8", "URHomeProxy-surge.conf"),
                "loon.conf" => (string.Join("\n", nodes.Select(ProxyExporters.FormatLoonLine)), "text/plain; charset=utf-8", "URHomeProxy-loon.conf"),
                "qx.conf" => (string.Join("\n", nodes.Select(ProxyExporters.FormatQuantumultXLine)), "text/plain; charset=utf-8", "URHomeProxy-qx.conf"),
                "singbox.json" => (ProxyExporters.BuildSingBoxJson(nodes), "application/json; charset=utf-8", "URHomeProxy-singbox.json"),
                _ => ("", "", "")
            };
            if (string.IsNullOrEmpty(contentType))
                return Results.NotFound("Unsupported format");
            if (isDownload)
                return Results.File(Encoding.UTF8.GetBytes(content), contentType, dlName);
            return Results.Content(content, contentType);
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

    private static object MaskLocked(LockedResidentialResult locked) => new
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
        locked.PurityTier,
        locked.SpeedKbps,
        locked.IsResidential,
        locked.IsNative,
        locked.SingleExitProbes,
        locked.Diagnostics,
        locked.Stages,
        locked.AccountId,
        locked.AccountName,
        unlocks = locked.Unlocks,
        proxy = new
        {
            locked.Proxy.ClientId,
            locked.Proxy.ProxyHost,
            locked.Proxy.HttpProxyPort,
            locked.Proxy.HttpsProxyPort,
            token_masked = locked.Proxy.MaskedToken
        }
    };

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
            string[] badTokens =
            [
                "virtual", "vmware", "vbox", "virtualbox", "vethernet", "hyper-v", "wsl",
                "docker", "tailscale", "zerotier", "tap", "tun", "wireguard", "radmin",
                "bluetooth", "hamachi", "npcap", "loopback", "teredo", "isatap"
            ];
            var candidates = new List<(string Ip, int Score)>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var desc = (ni.Description + " " + ni.Name).ToLowerInvariant();
                if (badTokens.Any(t => desc.Contains(t, StringComparison.Ordinal)))
                    continue;

                var props = ni.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g.Address));

                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(ua.Address)) continue;
                    var ipStr = ua.Address.ToString();
                    if (ipStr.StartsWith("169.254.", StringComparison.Ordinal)) continue;

                    var bytes = ua.Address.GetAddressBytes();
                    var isRfc1918 = bytes[0] == 10
                        || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                        || (bytes[0] == 192 && bytes[1] == 168);

                    var score = (hasGateway ? 100 : 0) + (isRfc1918 ? 10 : 0)
                        + (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 3 : 0)
                        + (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 2 : 0);
                    candidates.Add((ipStr, score));
                }
            }
            return candidates.OrderByDescending(c => c.Score).FirstOrDefault().Ip;
        }
        catch { }
        return null;
    }

    public sealed record CodeLoginDto(
        [property: JsonPropertyName("auth_code")] string AuthCode,
        [property: JsonPropertyName("persist_as_api_key")] bool PersistAsApiKey = true);

    public sealed record PasswordLoginDto(
        [property: JsonPropertyName("user_auth")] string UserAuth,
        [property: JsonPropertyName("password")] string Password,
        [property: JsonPropertyName("persist_as_api_key")] bool PersistAsApiKey = true);

    public sealed record ApiKeyLoginDto(
        [property: JsonPropertyName("api_key")] string ApiKey,
        [property: JsonPropertyName("persist")] bool Persist = true);

    public sealed record SelectAccountDto(
        [property: JsonPropertyName("id")] string Id);

    public sealed record FavoriteReconnectDto(
        [property: JsonPropertyName("provider_client_id")] string ProviderClientId);

    public sealed record ProxyToggleDto(
        [property: JsonPropertyName("enable_system_proxy")] bool EnableSystemProxy = false,
        [property: JsonPropertyName("force_takeover")] bool ForceTakeover = false);

    public sealed record SystemProxyDto(
        [property: JsonPropertyName("enabled")] bool Enabled,
        [property: JsonPropertyName("force_takeover")] bool ForceTakeover = false);

    public sealed record ContinueHuntDto(
        [property: JsonPropertyName("continue")] bool Continue = true,
        [property: JsonPropertyName("extra_rounds")] int ExtraRounds = 25,
        [property: JsonPropertyName("unlimited")] bool Unlimited = false,
        [property: JsonPropertyName("relax")] bool Relax = false);

    public sealed record NotifyTestDto(
        [property: JsonPropertyName("webhook_url")] string? WebhookUrl = null);
}

internal sealed class AppRuntimeState
{
    public string DataDir { get; }
    public string PrefsPath { get; }
    public AppPreferences Prefs { get; }
    public string ApiToken { get; }
    public DpapiSecretStore CredStore { get; }
    public string AccountsPath { get; }
    public bool PersistCredentials { get; private set; } = true;
    public IURNetworkClient UrClient { get; }
    public IResidentialAnalyzer Analyzer { get; }
    public UnlockChecker UnlockChecker { get; }
    public WebhookNotifier Notifier { get; }
    public ProviderCache Cache { get; }
    public FavoriteStore Favorites { get; }
    public LocalProxyServer LocalProxy { get; }
    public WindowsSystemProxy SysProxy { get; }
    public HuntEngine Engine { get; }

    private readonly object _lock = new();
    private readonly List<AccountPoolItem> _accounts = [];
    private string? _currentAccountId;
    private readonly ConcurrentDictionary<string, LockedResidentialResult> _lockedPool = new(StringComparer.OrdinalIgnoreCase);

    private List<CountryOption>? _locationsCache;
    private DateTimeOffset _locationsFetchedAt;
    private int _consecutiveDriftFailures;
    private bool _healingInProgress;

    public AppRuntimeState(
        string dataDir, string prefsPath, AppPreferences prefs, string apiToken,
        DpapiSecretStore credStore, string accountsPath,
        IURNetworkClient urClient, IResidentialAnalyzer analyzer, UnlockChecker unlockChecker, WebhookNotifier notifier,
        ProviderCache cache, FavoriteStore favorites,
        LocalProxyServer localProxy, WindowsSystemProxy sysProxy, HuntEngine engine)
    {
        DataDir = dataDir;
        PrefsPath = prefsPath;
        Prefs = prefs;
        ApiToken = apiToken;
        CredStore = credStore;
        AccountsPath = accountsPath;
        UrClient = urClient;
        Analyzer = analyzer;
        UnlockChecker = unlockChecker;
        Notifier = notifier;
        Cache = cache;
        Favorites = favorites;
        LocalProxy = localProxy;
        SysProxy = sysProxy;
        Engine = engine;

        LoadAccountsOrMigrate();
    }

    public async Task<List<UnlockCheckItem>> RunUnlockCheckAsync(LockedResidentialResult locked, CancellationToken ct)
    {
        Engine.Emit("info", "info", $"🎬 正在对 {locked.Ip} 进行 AI 与流媒体解锁检测…");
        var items = await UnlockChecker.CheckAllAsync(locked.Proxy, ct);
        var updated = locked with { Unlocks = items };
        if (Engine.LockedResult?.Id == locked.Id)
            Engine.SetLockedResult(updated);
        UpdatePoolNode(updated);
        var summary = string.Join(" · ", items.Select(i =>
        {
            var icon = i.Status switch { "unlocked" => "✓", "originals_only" => "◐", "blocked" => "✕", _ => "?" };
            return $"{i.Service}:{icon}";
        }));
        Engine.Emit("unlock", "ok", $"🎬 解锁检测完成：{summary}", items);
        return items;
    }

    private void LoadAccountsOrMigrate()
    {
        var loaded = DpapiSecretStore.LoadObject<List<AccountPoolItem>>(AccountsPath);
        if (loaded is { Count: > 0 })
        {
            _accounts.AddRange(loaded.Where(a => !string.IsNullOrWhiteSpace(a.Token)));
            _currentAccountId = _accounts.FirstOrDefault()?.Id;
            return;
        }

        // Smooth migration from v1.0.0 credentials.dpapi
        var legacy = CredStore.Load();
        if (legacy is not null && !string.IsNullOrWhiteSpace(legacy.Token))
        {
            var migrated = new AccountPoolItem
            {
                Name = legacy.NetworkName ?? legacy.EmailMasked ?? "主账号",
                AuthMode = legacy.AuthMode,
                Token = legacy.Token,
                UpstreamSessionId = legacy.UpstreamSessionId,
                EmailMasked = legacy.EmailMasked,
                NetworkName = legacy.NetworkName,
                PlanPro = legacy.PlanPro
            };
            _accounts.Add(migrated);
            _currentAccountId = migrated.Id;
            SaveAccounts();
        }
    }

    private void SaveAccounts()
    {
        if (!PersistCredentials) return;
        List<AccountPoolItem> snapshot;
        lock (_lock) snapshot = _accounts.ToList();
        DpapiSecretStore.SaveObject(AccountsPath, snapshot);
    }

    public AccountPoolItem? GetCurrentAccount()
    {
        lock (_lock)
        {
            if (_accounts.Count == 0) return null;
            return _accounts.FirstOrDefault(a => a.Id == _currentAccountId) ?? _accounts[0];
        }
    }

    public List<AccountPoolItem> GetAccountsSnapshot()
    {
        lock (_lock) return _accounts.ToList();
    }

    public List<AccountSummaryDto> GetAccountSummaries()
    {
        var currentId = GetCurrentAccount()?.Id;
        var pool = _lockedPool.Values.ToList();
        lock (_lock)
        {
            return _accounts.Select(a =>
            {
                var node = pool.FirstOrDefault(p => p.AccountId == a.Id);
                return new AccountSummaryDto(
                    a.Id, a.Name, a.AuthMode, a.EmailMasked, a.NetworkName,
                    a.PlanPro, a.Id == currentId,
                    a.BalanceAvailableBytes, a.BalanceTotalBytes,
                    node?.Ip, node?.CountryName);
            }).ToList();
        }
    }

    public string? GetActiveToken() => GetCurrentAccount()?.Token;

    public void RecordLockedResult(LockedResidentialResult locked, string locationId)
    {
        var key = !string.IsNullOrEmpty(locked.AccountId) ? locked.AccountId : locked.Id;
        _lockedPool[key] = locked;

        if (!string.IsNullOrWhiteSpace(locked.Proxy.ProviderClientId))
        {
            Favorites.Upsert(new FavoriteNode(
                locked.Proxy.ProviderClientId,
                string.IsNullOrWhiteSpace(locationId) ? (_locationsCache?.FirstOrDefault(c => c.CountryCode == locked.CountryCode)?.LocationId ?? "") : locationId,
                locked.CountryCode,
                locked.CountryName,
                locked.Region,
                locked.City,
                locked.Isp,
                locked.Asn,
                locked.Ip,
                locked.PurityScore,
                locked.PurityTier,
                locked.IsNative,
                locked.LatencyMs,
                locked.SpeedKbps,
                DateTimeOffset.UtcNow));
        }
    }

    public void UpdatePoolNode(LockedResidentialResult updated)
    {
        var key = !string.IsNullOrEmpty(updated.AccountId) ? updated.AccountId : updated.Id;
        _lockedPool[key] = updated;
    }

    public List<LockedResidentialResult> GetPoolSnapshot() =>
        _lockedPool.Values.OrderByDescending(x => x.LockedAt).ToList();

    public LockedResidentialResult? GetPoolNode(string id) =>
        _lockedPool.Values.FirstOrDefault(x => x.Id == id || x.AccountId == id);

    public void RemovePoolNode(string id)
    {
        foreach (var kv in _lockedPool.ToList())
        {
            if (kv.Value.Id == id || kv.Key == id)
                _lockedPool.TryRemove(kv.Key, out _);
        }
    }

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
        var cur = GetCurrentAccount();
        if (cur is null || string.IsNullOrEmpty(cur.Token))
            return new AccountInfo(false, "none", null, null, false, 1, 0, false, null, null, 0);

        var activeCount = 0;
        var pro = cur.PlanPro;
        try
        {
            var (proxies, planPro) = await UrClient.ListProxiesAsync(cur.Token, ct);
            activeCount = proxies.Count;
            pro = planPro;
            cur.PlanPro = pro;
        }
        catch { }

        if (!cur.BalanceAvailableBytes.HasValue)
        {
            var bal = await UrClient.GetBalanceAsync(cur.Token, ct);
            if (bal is not null)
            {
                cur.BalanceAvailableBytes = bal.AvailableBytes;
                cur.BalanceTotalBytes = bal.TotalBytes;
            }
        }

        return new AccountInfo(
            true, cur.AuthMode, cur.EmailMasked, cur.NetworkName,
            pro, pro ? 20 : 1, activeCount, PersistCredentials,
            cur.BalanceAvailableBytes, cur.BalanceTotalBytes, GetAccountsSnapshot().Count);
    }

    public async Task RefreshAllBalancesAsync(CancellationToken ct)
    {
        var snap = GetAccountsSnapshot();
        foreach (var acc in snap)
        {
            var bal = await UrClient.GetBalanceAsync(acc.Token, ct);
            if (bal is not null)
            {
                acc.BalanceAvailableBytes = bal.AvailableBytes;
                acc.BalanceTotalBytes = bal.TotalBytes;
            }
        }
        SaveAccounts();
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
                _ = UrClient.RevokeSessionAsync(jwt, sessionId, CancellationToken.None);
                sessionId = null;
            }
            catch (Exception ex)
            {
                Engine.Emit("auth", "warn", $"换取长期 API Key 失败，已回退使用当前会话 JWT：{ex.Message}");
            }
        }

        return await FinalizeLoginAsync(finalToken, authMode, sessionId, null, persistAsApiKey, ct);
    }

    public async Task<AccountInfo> LoginWithPasswordAsync(string userAuth, string password, bool persistAsApiKey, CancellationToken ct)
    {
        var (jwt, sessionId) = await UrClient.LoginWithPasswordAsync(userAuth, password, ct);
        var finalToken = jwt;
        var authMode = "jwt";

        if (persistAsApiKey)
        {
            try
            {
                finalToken = await UrClient.CreateApiKeyAsync(jwt, "URHomeProxy-Win", ct);
                authMode = "api_key";
                _ = UrClient.RevokeSessionAsync(jwt, sessionId, CancellationToken.None);
                sessionId = null;
            }
            catch (Exception ex)
            {
                Engine.Emit("auth", "warn", $"换取长期 API Key 失败，已回退使用当前会话 JWT：{ex.Message}");
            }
        }

        return await FinalizeLoginAsync(finalToken, authMode, sessionId, null, persistAsApiKey, ct);
    }

    public Task<AccountInfo> LoginWithApiKeyAsync(string apiKey, bool persist, CancellationToken ct)
    {
        var cleaned = CleanTokenInput(apiKey);
        return FinalizeLoginAsync(cleaned, "api_key", null, null, persist, ct);
    }

    private static string CleanTokenInput(string raw)
    {
        var s = (raw ?? "").Trim().Trim('"', '\'');
        if (s.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            s = s["Bearer ".Length..].Trim();
        return s;
    }

    public async Task<AccountInfo> LoginAsGuestAsync(CancellationToken ct)
    {
        var jwt = await UrClient.CreateGuestJwtAsync(ct);
        return await FinalizeLoginAsync(jwt, "guest", null, null, persist: true, ct);
    }

    public async Task<AccountSummaryDto> AutoCreateAndAddAccountAsync(CancellationToken ct)
    {
        var (tok, mode, netName, seed) = await UrClient.CreateAutoAccountAsync(ct);
        var bal = await UrClient.GetBalanceAsync(tok, ct);
        var item = new AccountPoolItem
        {
            Name = netName,
            AuthMode = mode,
            Token = tok,
            SeedPhrase = seed,
            NetworkName = netName,
            PlanPro = false,
            BalanceAvailableBytes = bal?.AvailableBytes,
            BalanceTotalBytes = bal?.TotalBytes
        };

        lock (_lock)
        {
            _accounts.Insert(0, item);
            _currentAccountId = item.Id;
        }
        SaveAccounts();
        Engine.Emit("auth", "ok", $"✨ 已自动生成免费账号：{netName}（已入池，可多号并发加速抽卡或同时锁多国）");
        return GetAccountSummaries().First(a => a.Id == item.Id);
    }

    public async Task<bool> SelectAccountAsync(string id, CancellationToken ct)
    {
        AccountPoolItem? found;
        lock (_lock)
        {
            found = _accounts.FirstOrDefault(a => a.Id == id);
            if (found is null) return false;
            _currentAccountId = found.Id;
        }
        var bal = await UrClient.GetBalanceAsync(found.Token, ct);
        if (bal is not null)
        {
            found.BalanceAvailableBytes = bal.AvailableBytes;
            found.BalanceTotalBytes = bal.TotalBytes;
            SaveAccounts();
        }
        Engine.Emit("auth", "info", $"已切换当前主账号为：{found.Name}");
        return true;
    }

    public bool RemoveAccount(string id)
    {
        bool removed;
        lock (_lock)
        {
            removed = _accounts.RemoveAll(a => a.Id == id) > 0;
            if (_currentAccountId == id)
                _currentAccountId = _accounts.FirstOrDefault()?.Id;
        }
        _lockedPool.TryRemove(id, out _);
        if (removed)
        {
            SaveAccounts();
            Engine.Emit("auth", "info", "已从账号池移除指定账号");
        }
        return removed;
    }

    private async Task<AccountInfo> FinalizeLoginAsync(string token, string mode, string? sessionId, string? seed, bool persist, CancellationToken ct)
    {
        string? email = null, netName = null;
        try { (email, netName) = await UrClient.GetUserAsync(token, ct); } catch { }
        var (proxies, planPro) = await UrClient.ListProxiesAsync(token, ct);
        var bal = await UrClient.GetBalanceAsync(token, ct);

        var item = new AccountPoolItem
        {
            Name = netName ?? MaskEmail(email) ?? $"账号-{_accounts.Count + 1}",
            AuthMode = mode,
            Token = token,
            UpstreamSessionId = sessionId,
            SeedPhrase = seed,
            EmailMasked = MaskEmail(email),
            NetworkName = netName,
            PlanPro = planPro,
            BalanceAvailableBytes = bal?.AvailableBytes,
            BalanceTotalBytes = bal?.TotalBytes
        };

        PersistCredentials = persist;
        lock (_lock)
        {
            _accounts.RemoveAll(a => string.Equals(a.Token, token, StringComparison.Ordinal));
            _accounts.Insert(0, item);
            _currentAccountId = item.Id;
        }

        if (persist) SaveAccounts();
        else
        {
            CredStore.Clear();
            try { if (File.Exists(AccountsPath)) File.Delete(AccountsPath); } catch { }
        }

        Engine.Emit("auth", "ok", $"已连接 URnetwork 账号（{item.Name}，{(planPro ? "Pro 20 槽位" : "免费版 1 槽位")}，当前账号池 {_accounts.Count} 个）");
        return new AccountInfo(true, mode, item.EmailMasked, item.NetworkName, planPro, planPro ? 20 : 1, proxies.Count, persist,
            item.BalanceAvailableBytes, item.BalanceTotalBytes, _accounts.Count);
    }

    public async Task LogoutAsync(CancellationToken ct)
    {
        await Engine.StopHuntAsync(GetActiveToken());
        SysProxy.Disable();
        await LocalProxy.StopAsync();

        var cur = GetCurrentAccount();
        if (cur is { AuthMode: "jwt", Token: not "" })
            await UrClient.RevokeSessionAsync(cur.Token, cur.UpstreamSessionId, ct);

        lock (_lock)
        {
            _accounts.Clear();
            _currentAccountId = null;
        }
        _lockedPool.Clear();
        CredStore.Clear();
        try { if (File.Exists(AccountsPath)) File.Delete(AccountsPath); } catch { }
        Engine.SetLockedResult(null);
        Engine.Emit("auth", "info", "已安全退出全部账号并清除本地加密凭据");
    }

    public async Task ActivateLockedProxyAsync(LockedResidentialResult locked, bool enableSystemProxy, bool forceTakeover)
    {
        _consecutiveDriftFailures = 0;
        LocalProxy.SetUpstream(locked.Proxy, locked.Ip, locked.CountryName);
        await LocalProxy.StartAsync(Prefs.ProxyPort, Prefs.LanShare);
        Engine.Emit("proxy", "ok",
            $"本地家宽代理已启动：{LocalProxy.BindAddress}:{LocalProxy.Port}（HTTP + SOCKS5）-> 锁定出口 {locked.Ip} ({locked.CountryName} · {locked.PurityTier})");

        if (enableSystemProxy)
        {
            try
            {
                SysProxy.Enable($"127.0.0.1:{LocalProxy.Port}", forceTakeover);
                Engine.Emit("proxy", "ok", $"Windows 系统代理已自动接管 -> 127.0.0.1:{LocalProxy.Port}，浏览器流量已直通家宽！");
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

            if (!Prefs.DriftWatchdogEnabled || _healingInProgress) continue;
            var locked = Engine.LockedResult;
            if (locked is null || !LocalProxy.IsRunning || Engine.IsRunning) continue;

            try
            {
                var (curIp, _) = await Analyzer.QuickExitProbeAsync(locked.Proxy, ct);
                if (!string.IsNullOrEmpty(curIp) && string.Equals(curIp, locked.Ip, StringComparison.OrdinalIgnoreCase))
                {
                    _consecutiveDriftFailures = 0;
                    LocalProxy.SetDriftStatus("locked");
                    if (LocalProxy.IsKillSwitchTripped)
                    {
                        LocalProxy.ResetKillSwitch();
                        Engine.Emit("drift", "ok", $"家宽出口 {locked.Ip} 已恢复，自动解除防泄漏熔断");
                    }
                    continue;
                }

                // Double-confirm 5s later before tripping Kill Switch
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                var (curIp2, _) = await Analyzer.QuickExitProbeAsync(locked.Proxy, ct);
                if (!string.IsNullOrEmpty(curIp2) && string.Equals(curIp2, locked.Ip, StringComparison.OrdinalIgnoreCase))
                {
                    _consecutiveDriftFailures = 0;
                    continue;
                }

                _consecutiveDriftFailures++;
                var issue = string.IsNullOrEmpty(curIp2) ? $"节点 {locked.Ip} 离线无响应" : $"出口漂移 {locked.Ip} -> {curIp2}";
                LocalProxy.SetDriftStatus(string.IsNullOrEmpty(curIp2) ? "offline" : $"drifted:{curIp2}");

                if (Prefs.KillSwitchEnabled)
                {
                    LocalProxy.TripKillSwitch(issue);
                    Engine.Emit("drift", "error", $"🛡 防泄漏熔断已触发（{issue}）：已立即阻断本地代理，防止真实/机房 IP 泄漏！");
                }
                else
                {
                    Engine.Emit("drift", "warn", $"出口巡检告警：{issue}");
                }

                if (Prefs.NotifyOnAlert && !string.IsNullOrWhiteSpace(Prefs.WebhookUrl))
                {
                    var alertTitle = Prefs.KillSwitchEnabled ? "🛡 URHomeProxy 防泄漏熔断" : "⚠ URHomeProxy 出口巡检告警";
                    _ = Task.Run(async () =>
                    {
                        try { await Notifier.SendAsync(Prefs.WebhookUrl, alertTitle, $"{issue}\n已{(Prefs.KillSwitchEnabled ? "阻断代理防泄漏" : "记录告警")}。"); } catch { }
                    });
                }

                if (Prefs.AutoHealEnabled && !Engine.IsRunning)
                {
                    _ = Task.Run(() => TryAutoHealAsync(locked, ct), ct);
                }
            }
            catch { }
        }
    }

    private async Task TryAutoHealAsync(LockedResidentialResult deadNode, CancellationToken ct)
    {
        if (_healingInProgress || Engine.IsRunning) return;
        _healingInProgress = true;
        try
        {
            var acc = GetAccountsSnapshot().FirstOrDefault(a => a.Id == deadNode.AccountId) ?? GetCurrentAccount();
            if (acc is null) return;

            var locId = _locationsCache?.FirstOrDefault(c => c.CountryCode == deadNode.CountryCode)?.LocationId ?? "";
            if (!string.IsNullOrEmpty(deadNode.Proxy.ProviderClientId))
            {
                Engine.Emit("drift", "info", $"🔧 自动自愈：尝试重绑原家宽节点 {deadNode.Ip}…");
                var fav = Favorites.Get(deadNode.Proxy.ProviderClientId) ?? new FavoriteNode(
                    deadNode.Proxy.ProviderClientId, locId, deadNode.CountryCode, deadNode.CountryName,
                    deadNode.Region, deadNode.City, deadNode.Isp, deadNode.Asn, deadNode.Ip,
                    deadNode.PurityScore, deadNode.PurityTier, deadNode.IsNative, deadNode.LatencyMs, deadNode.SpeedKbps, DateTimeOffset.UtcNow);
                var reconnected = await Engine.ReconnectFavoriteAsync(acc, fav, null, ct);
                if (reconnected is not null) return;
            }

            if (string.IsNullOrEmpty(locId))
            {
                var locs = await GetLocationsCachedAsync(ct);
                locId = locs.FirstOrDefault(c => c.CountryCode == deadNode.CountryCode)?.LocationId ?? "";
            }
            if (string.IsNullOrEmpty(locId)) return;

            // Anti-downgrade purity cap based on previous locked node
            var fraudCap = deadNode.PurityScore >= 90 ? 15 : deadNode.PurityScore >= 80 ? 22 : 35;
            Engine.Emit("drift", "info", $"🔧 原节点离线，正在按 {deadNode.CountryName} 同档位 (风险 ≤{fraudCap}) 自动重筛新家宽…");
            await Engine.StartHuntWithAccountsAsync([acc], new HuntRequest
            {
                CountryLocationId = locId,
                CountryCode = deadNode.CountryCode,
                CountryName = deadNode.CountryName,
                Mode = "fixed",
                RequireResidential = true,
                RequireCleanBlacklist = true,
                RequireNotProxy = true,
                FraudMax = fraudCap,
                MaxAttempts = 15,
                WarmupSeconds = 4,
                ConfirmWaitSec = 8,
                AutoConnectProxy = true,
                AutoEnableSystemProxy = SysProxy.IsEnabled,
                ProxyCheckApiKey = Prefs.ProxyCheckApiKey,
                OnBatchExhausted = "stop"
            });
        }
        catch (Exception ex)
        {
            Engine.Emit("drift", "warn", $"自动自愈失败：{ex.Message}");
        }
        finally
        {
            _healingInProgress = false;
        }
    }

    public async Task ShutdownAsync()
    {
        await Engine.StopHuntAsync(GetActiveToken());
        SysProxy.Disable();
        await LocalProxy.StopAsync();
        if (!PersistCredentials)
        {
            var cur = GetCurrentAccount();
            if (cur is { AuthMode: "jwt" })
            {
                try { await UrClient.RevokeSessionAsync(cur.Token, cur.UpstreamSessionId); } catch { }
            }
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
