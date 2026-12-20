using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using URHomeProxy.Core;
using URHomeProxy.Data;
using URHomeProxy.Models;
using URHomeProxy.WebUI;

namespace URHomeProxy.Server;

public static class Program
{
    private const string SessionCookieName = "urhome_sid";
    private const string ServerVersion = "1.2.1-server";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    public static async Task<int> Main(string[] args)
    {
        var port = ParseIntEnv("URHOME_PORT") ?? ParseIntArg(args, "--port") ?? 18789;
        var bindHost = Environment.GetEnvironmentVariable("URHOME_BIND") ?? "0.0.0.0";
        var dataDir = Environment.GetEnvironmentVariable("URHOME_DATA_DIR")
                      ?? (Directory.Exists("/data") ? "/data" : Path.Combine(AppContext.BaseDirectory, "data"));
        var envPassword = Environment.GetEnvironmentVariable("URHOME_PASSWORD");
        var envMasterKey = Environment.GetEnvironmentVariable("URHOME_MASTER_KEY");
        var publicUrlOverride = Environment.GetEnvironmentVariable("URHOME_PUBLIC_URL")?.Trim().TrimEnd('/');
        var trustProxy = !string.Equals(Environment.GetEnvironmentVariable("URHOME_TRUST_PROXY"), "false", StringComparison.OrdinalIgnoreCase);

        Directory.CreateDirectory(dataDir);

        var authPath = Path.Combine(dataDir, "server-auth.json");
        var (authCfg, generatedPwd) = ServerAuthManager.LoadOrCreate(authPath, envPassword);

        var secretStore = new AesGcmSecretStore(dataDir, envMasterKey);
        var prefsPath = Path.Combine(dataDir, "preferences.json");
        var prefs = LoadPreferences(prefsPath);
        prefs.WebPort = port;

        var urClient = new URNetworkClient();
        urClient.ConfigureBootstrapProxy(prefs.BootstrapProxyUrl);

        var analyzer = new ResidentialAnalyzer();
        var unlockChecker = new UnlockChecker();
        var notifier = new WebhookNotifier();
        var cache = new ProviderCache(Path.Combine(dataDir, "provider-cache.json"));
        var favorites = new FavoriteStore(Path.Combine(dataDir, "favorites.json"));
        var engine = new HuntEngine(urClient, analyzer, cache);

        var runtime = new ServerRuntimeState(
            dataDir, prefsPath, prefs, authPath, authCfg,
            secretStore, urClient, analyzer, unlockChecker, notifier, cache, favorites, engine,
            publicUrlOverride, trustProxy);

        engine.OnLockedAsync = async (locked, req) =>
        {
            runtime.RecordLockedResult(locked, req.CountryLocationId);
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

        Console.WriteLine("============================================================");
        Console.WriteLine($"  URHomeProxy Server v{ServerVersion}");
        Console.WriteLine($"  监听地址: http://{bindHost}:{port}");
        Console.WriteLine($"  数据目录: {dataDir}");
        if (!string.IsNullOrEmpty(publicUrlOverride))
            Console.WriteLine($"  公网地址: {publicUrlOverride}");
        if (!string.IsNullOrEmpty(generatedPwd))
        {
            Console.WriteLine("  [首次启动] 未设置 URHOME_PASSWORD，已自动生成访问密码：");
            Console.WriteLine($"  >>> 登录密码: {generatedPwd} <<<");
            Console.WriteLine("  （请妥善保存，或通过环境变量 URHOME_PASSWORD 指定固定密码）");
        }
        else if (!string.IsNullOrWhiteSpace(envPassword))
        {
            Console.WriteLine("  访问密码: 已通过环境变量 URHOME_PASSWORD 加载");
        }
        else
        {
            Console.WriteLine("  访问密码: 已从 server-auth.json 加载（哈希存储）");
        }
        Console.WriteLine("============================================================");

        using var appCts = new CancellationTokenSource();
        var watchdogTask = Task.Run(() => runtime.DriftWatchdogLoopAsync(appCts.Token));

        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://{bindHost}:{port}");
        var app = builder.Build();

        // Security headers
        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.Headers["Referrer-Policy"] = "same-origin";
            await next();
        });

        // Auth guard for /api/* (except /api/server/login)
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "";
            if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) &&
                !path.Equals("/api/server/login", StringComparison.OrdinalIgnoreCase))
            {
                var sid = runtime.GetValidSessionToken(ctx);
                if (sid is null)
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsJsonAsync(new { error = "登录已过期，请重新登录" });
                    return;
                }
            }
            await next();
        });

        app.MapGet("/healthz", () => Results.Json(new { ok = true, version = ServerVersion, mode = "server" }));

        app.MapGet("/manifest.webmanifest", () =>
        {
            var manifest = """
                {
                  "name": "URHomeProxy Server 家宽优选",
                  "short_name": "UR家宽",
                  "start_url": "/mobile",
                  "display": "standalone",
                  "background_color": "#0c0f15",
                  "theme_color": "#4f46e5"
                }
                """;
            return Results.Content(manifest, "application/manifest+json; charset=utf-8");
        });

        app.MapGet("/login", (HttpContext ctx) =>
        {
            if (runtime.GetValidSessionToken(ctx) is not null)
                return Results.Redirect("/");
            return Results.Content(LoginHtml.Page, "text/html; charset=utf-8");
        });

        app.MapGet("/", (HttpContext ctx) => RenderDashboardOrLogin(runtime, ctx, "/"));
        app.MapGet("/mobile", (HttpContext ctx) => RenderDashboardOrLogin(runtime, ctx, "/mobile"));

        // ---- Server Auth ----
        app.MapPost("/api/server/login", async (HttpRequest req, HttpContext ctx) =>
        {
            var ip = GetClientIp(ctx, trustProxy);
            if (runtime.IsLoginRateLimited(ip, out var retrySec))
                return Results.Json(new { error = $"密码错误次数过多，请 {retrySec} 秒后再试" }, statusCode: 429);

            LoginDto? body;
            try { body = await req.ReadFromJsonAsync<LoginDto>(JsonOpts); }
            catch { return Results.BadRequest(new { error = "请求格式无效" }); }

            if (body is null || !ServerAuthManager.VerifyPassword(runtime.AuthConfig, body.Password ?? ""))
            {
                runtime.RecordLoginFailure(ip);
                return Results.Json(new { error = "访问密码错误" }, statusCode: 401);
            }

            runtime.ClearLoginFailures(ip);
            var sid = runtime.CreateSession();
            var isHttps = IsHttpsRequest(ctx, trustProxy);
            ctx.Response.Cookies.Append(SessionCookieName, sid, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = isHttps,
                Path = "/",
                MaxAge = TimeSpan.FromDays(14)
            });
            return Results.Json(new { ok = true, token = sid }, JsonOpts);
        });

        app.MapPost("/api/server/logout", (HttpContext ctx) =>
        {
            var sid = runtime.GetValidSessionToken(ctx);
            if (sid is not null) runtime.RevokeSession(sid);
            ctx.Response.Cookies.Delete(SessionCookieName, new CookieOptions { Path = "/" });
            return Results.Json(new { ok = true }, JsonOpts);
        });

        app.MapPost("/api/server/rotate-sub-token", (HttpContext ctx) =>
        {
            var newToken = runtime.RotateSubToken();
            var baseUrl = BuildPublicBaseUrl(ctx, publicUrlOverride, trustProxy);
            return Results.Json(new { ok = true, sub_base = $"{baseUrl}/sub/{newToken}" }, JsonOpts);
        });

        app.MapGet("/api/server/info", (HttpContext ctx) =>
        {
            var baseUrl = BuildPublicBaseUrl(ctx, publicUrlOverride, trustProxy);
            return Results.Json(new
            {
                server_mode = true,
                version = ServerVersion,
                public_url = baseUrl,
                sub_base = $"{baseUrl}/sub/{runtime.AuthConfig.SubToken}"
            }, JsonOpts);
        });

        // ---- State & Catalog ----
        app.MapGet("/api/state", async (HttpContext ctx, CancellationToken ct) =>
        {
            var baseUrl = BuildPublicBaseUrl(ctx, publicUrlOverride, trustProxy);
            var account = await runtime.GetAccountInfoAsync(ct);
            var locked = runtime.Engine.LockedResult;
            var maskedPool = runtime.GetPoolSnapshot().Select(MaskLocked).ToList();
            var subBase = $"{baseUrl}/sub/{runtime.AuthConfig.SubToken}";

            return Results.Json(new
            {
                version = ServerVersion,
                server_mode = true,
                account,
                accounts = runtime.GetAccountSummaries(),
                pool = maskedPool,
                favorites_count = runtime.Favorites.List().Count,
                hunting = runtime.Engine.IsRunning,
                awaiting_continue = runtime.Engine.AwaitingContinue,
                checkpoint = runtime.Engine.PendingCheckpoint,
                stats = runtime.Engine.Stats,
                locked = locked is null ? null : MaskLocked(locked),
                proxy_status = BuildServerProxyStatus(locked, runtime),
                preferences = runtime.Prefs,
                cache_count = runtime.Cache.Count,
                lan_ip = (string?)null,
                mobile_url = $"{baseUrl}/mobile",
                pac_url = $"{subBase}/proxy.pac",
                sub_base = subBase,
                recent_events = runtime.Engine.GetRecentEvents().TakeLast(80)
            }, JsonOpts);
        });

        app.MapGet("/api/locations", async (CancellationToken ct) =>
        {
            try
            {
                var countries = await runtime.GetLocationsCachedAsync(ct);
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
                var items = await runtime.UrClient.SearchLocationsAsync(q ?? "", "speed", ct);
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

                var info = await runtime.LoginWithAuthCodeAsync(body.AuthCode.Trim(), body.PersistAsApiKey, ct);
                return Results.Json(new { ok = true, account = info, accounts = runtime.GetAccountSummaries() }, JsonOpts);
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

                var info = await runtime.LoginWithPasswordAsync(body.UserAuth.Trim(), body.Password, body.PersistAsApiKey, ct);
                return Results.Json(new { ok = true, account = info, accounts = runtime.GetAccountSummaries() }, JsonOpts);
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

                var info = await runtime.LoginWithApiKeyAsync(body.ApiKey, body.Persist, ct);
                return Results.Json(new { ok = true, account = info, accounts = runtime.GetAccountSummaries() }, JsonOpts);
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
                var info = await runtime.LoginAsGuestAsync(ct);
                return Results.Json(new { ok = true, account = info, accounts = runtime.GetAccountSummaries() }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/api/auth/logout", async (CancellationToken ct) =>
        {
            await runtime.LogoutAllAccountsAsync(ct);
            return Results.Json(new { ok = true }, JsonOpts);
        });

        app.MapGet("/api/accounts", () => Results.Json(new { accounts = runtime.GetAccountSummaries() }, JsonOpts));

        app.MapPost("/api/accounts/auto-create", async (CancellationToken ct) =>
        {
            try
            {
                var created = await runtime.AutoCreateAndAddAccountAsync(ct);
                return Results.Json(new { ok = true, created, accounts = runtime.GetAccountSummaries() }, JsonOpts);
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

            var ok = await runtime.SelectAccountAsync(body.Id, ct);
            if (!ok) return Results.NotFound(new { error = "未找到指定账号" });
            return Results.Json(new { ok = true, accounts = runtime.GetAccountSummaries() }, JsonOpts);
        });

        app.MapDelete("/api/accounts/{id}", (string id) =>
        {
            var ok = runtime.RemoveAccount(id);
            return ok
                ? Results.Json(new { ok = true, accounts = runtime.GetAccountSummaries() }, JsonOpts)
                : Results.NotFound(new { error = "未找到指定账号" });
        });

        app.MapPost("/api/accounts/balance", async (CancellationToken ct) =>
        {
            await runtime.RefreshAllBalancesAsync(ct);
            return Results.Json(new { ok = true, accounts = runtime.GetAccountSummaries() }, JsonOpts);
        });

        // ---- Favorites ----
        app.MapGet("/api/favorites", () => Results.Json(new { favorites = runtime.Favorites.List() }, JsonOpts));

        app.MapPost("/api/favorites/reconnect", async (HttpRequest req, CancellationToken ct) =>
        {
            var body = await req.ReadFromJsonAsync<FavoriteReconnectDto>(JsonOpts, ct);
            if (body is null || string.IsNullOrWhiteSpace(body.ProviderClientId))
                return Results.BadRequest(new { error = "缺少 provider_client_id" });

            var acc = runtime.GetCurrentAccount();
            if (acc is null)
                return Results.Json(new { error = "请先连接 URnetwork 账号" }, statusCode: 400);

            var fav = runtime.Favorites.Get(body.ProviderClientId);
            if (fav is null)
                return Results.NotFound(new { error = "收藏夹中未找到该节点" });

            try
            {
                var locked = await runtime.Engine.ReconnectFavoriteAsync(acc, fav, null, ct);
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
            runtime.Favorites.Remove(providerClientId);
            return Results.Json(new { ok = true, favorites = runtime.Favorites.List() }, JsonOpts);
        });

        // ---- Pool ----
        app.MapGet("/api/pool", () => Results.Json(new { pool = runtime.GetPoolSnapshot().Select(MaskLocked).ToList() }, JsonOpts));

        app.MapPost("/api/pool/activate/{id}", (string id) =>
        {
            var node = runtime.GetPoolNode(id);
            if (node is null) return Results.NotFound(new { error = "节点池中未找到该节点" });
            runtime.Engine.SetLockedResult(node);
            runtime.DriftStatus = "locked";
            runtime.Engine.Emit("info", "ok", $"已切换当前主节点：{node.CountryName} {node.Ip}");
            return Results.Json(new { ok = true, locked = MaskLocked(node) }, JsonOpts);
        });

        app.MapDelete("/api/pool/{id}", (string id) =>
        {
            runtime.RemovePoolNode(id);
            return Results.Json(new { ok = true, pool = runtime.GetPoolSnapshot().Select(MaskLocked).ToList() }, JsonOpts);
        });

        // ---- Hunt & Inspect ----
        app.MapPost("/api/inspect", async (CancellationToken ct) =>
        {
            var acc = runtime.GetCurrentAccount();
            if (acc is null)
                return Results.Json(new { error = "请先连接 URnetwork 账号" }, statusCode: 400);

            try
            {
                var result = await runtime.Engine.InspectActiveProxyAsync(acc.Token, new HuntRequest
                {
                    CountryCode = "",
                    RequireResidential = true,
                    ProxyCheckApiKey = runtime.Prefs.ProxyCheckApiKey
                }, acc.Id, acc.Name, ct);
                if (result is null)
                    return Results.Json(new { found = false, message = "当前账号没有活跃代理，请直接选择国家开始优选" }, JsonOpts);

                if (result.Value.Eval.Passed && runtime.Engine.LockedResult is not null)
                    runtime.RecordLockedResult(runtime.Engine.LockedResult, "");

                return Results.Json(new { found = true, passed = result.Value.Eval.Passed, eval = result.Value.Eval }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 500);
            }
        });

        app.MapPost("/api/hunt/start", async (HttpRequest req, CancellationToken ct) =>
        {
            var accounts = runtime.GetAccountsSnapshot();
            if (accounts.Count == 0)
                return Results.Json(new { error = "请先连接 URnetwork 账号（授权码、API Key 或一键生成免费小号）" }, statusCode: 400);

            try
            {
                var huntReq = await req.ReadFromJsonAsync<HuntRequest>(ct) ?? new HuntRequest();
                if (string.IsNullOrWhiteSpace(huntReq.ProxyCheckApiKey))
                    huntReq.ProxyCheckApiKey = runtime.Prefs.ProxyCheckApiKey;

                var currentId = runtime.GetCurrentAccount()?.Id;
                var ordered = accounts.OrderByDescending(a => a.Id == currentId).ToList();
                await runtime.Engine.StartHuntWithAccountsAsync(ordered, huntReq);
                return Results.Json(new { ok = true }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/api/hunt/stop", async () =>
        {
            await runtime.Engine.StopHuntAsync(runtime.GetActiveToken());
            return Results.Json(new { ok = true }, JsonOpts);
        });

        app.MapPost("/api/hunt/continue", async (HttpRequest req, CancellationToken ct) =>
        {
            var body = await req.ReadFromJsonAsync<ContinueHuntDto>(JsonOpts, ct) ?? new ContinueHuntDto(true);
            var accepted = runtime.Engine.SubmitContinueDecision(new ContinueDecision(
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
            var locked = runtime.Engine.LockedResult;
            if (locked is null)
                return Results.Json(new { error = "尚未锁定家宽节点" }, statusCode: 400);

            var unlocks = await runtime.RunUnlockCheckAsync(locked, ct);
            return Results.Json(new { ok = true, unlocks }, JsonOpts);
        });

        app.MapPost("/api/pool/health", async (CancellationToken ct) =>
        {
            var nodes = runtime.GetPoolSnapshot();
            var tasks = nodes.Select(async n =>
            {
                try
                {
                    var (obsIp, ms) = await runtime.Analyzer.QuickExitProbeAsync(n.Proxy, ct);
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
            var url = string.IsNullOrWhiteSpace(body?.WebhookUrl) ? runtime.Prefs.WebhookUrl : body.WebhookUrl.Trim();
            var (ok, detail) = await runtime.Notifier.SendAsync(
                url,
                "🔔 URHomeProxy Server 通知测试",
                "Webhook 推送已连通！后续将在锁定家宽、满轮暂停询问、出口异常时通知你。",
                ct);
            return Results.Json(new { ok, detail }, JsonOpts, statusCode: ok ? 200 : 400);
        });

        app.MapPost("/api/cache/clear", () =>
        {
            runtime.Cache.Clear();
            runtime.Engine.Emit("info", "info", "已清空节点历史缓存（收藏夹不受影响）");
            return Results.Json(new { ok = true }, JsonOpts);
        });

        app.MapPost("/api/proxy/speedtest", async (CancellationToken ct) =>
        {
            var locked = runtime.Engine.LockedResult;
            if (locked is null)
                return Results.Json(new { error = "尚未锁定家宽节点" }, statusCode: 400);

            runtime.Engine.Emit("info", "info", $"正在对锁定家宽 {locked.Ip} 进行真实下载吞吐测速…");
            var kbps = await runtime.Analyzer.MeasureDownloadSpeedAsync(locked.Proxy, ct);
            if (!kbps.HasValue)
            {
                runtime.Engine.Emit("warn", "warn", "测速节点暂时无响应或超时");
                return Results.Json(new { ok = false, error = "测速失败或超时" }, statusCode: 502);
            }

            var updated = locked with { SpeedKbps = kbps.Value };
            runtime.Engine.SetLockedResult(updated);
            runtime.UpdatePoolNode(updated);
            var mbps = Math.Round(kbps.Value * 8.0 / 1000.0, 2);
            runtime.Engine.Emit("proxy", "ok", $"⚡ 测速完成：{locked.Ip} 下载速率 {kbps.Value:F0} KB/s ({mbps:F2} Mbps)");
            return Results.Json(new { ok = true, speed_kbps = kbps.Value, speed_mbps = mbps }, JsonOpts);
        });

        // Server mode stubs for desktop-only local proxy controls
        app.MapPost("/api/proxy/killswitch/reset", () =>
        {
            runtime.DriftStatus = "locked";
            return Results.Json(new { ok = true, status = BuildServerProxyStatus(runtime.Engine.LockedResult, runtime) }, JsonOpts);
        });

        app.MapPost("/api/proxy/connect", () =>
            Results.Json(new
            {
                ok = true,
                message = "服务器模式不开放本地未鉴权代理端口，请直接复制下方订阅链接或一键导入小火箭 / Clash / Surge。",
                status = BuildServerProxyStatus(runtime.Engine.LockedResult, runtime)
            }, JsonOpts));

        app.MapPost("/api/proxy/disconnect", () =>
            Results.Json(new { ok = true, status = BuildServerProxyStatus(runtime.Engine.LockedResult, runtime) }, JsonOpts));

        app.MapPost("/api/proxy/system", () =>
            Results.Json(new { error = "服务器模式不支持修改系统代理，请使用订阅链接或一键导入客户端。" }, statusCode: 400));

        app.MapPost("/api/proxy/settings", async (HttpRequest req) =>
        {
            var updated = await req.ReadFromJsonAsync<AppPreferences>();
            if (updated is null) return Results.BadRequest(new { error = "配置无效" });

            runtime.Prefs.RoutingMode = updated.RoutingMode?.Trim().ToLowerInvariant() switch
            {
                "global" => "global",
                "focused" => "focused",
                _ => "smart"
            };
            runtime.Prefs.CustomBypassDomains = updated.CustomBypassDomains ?? [];
            runtime.Prefs.CustomProxyDomains = updated.CustomProxyDomains ?? [];
            runtime.Prefs.DriftWatchdogEnabled = updated.DriftWatchdogEnabled;
            runtime.Prefs.DriftCheckIntervalSec = Math.Clamp(updated.DriftCheckIntervalSec, 30, 3600);
            runtime.Prefs.ProxyCheckApiKey = string.IsNullOrWhiteSpace(updated.ProxyCheckApiKey) ? null : updated.ProxyCheckApiKey.Trim();
            runtime.Prefs.KillSwitchEnabled = updated.KillSwitchEnabled;
            runtime.Prefs.AutoHealEnabled = updated.AutoHealEnabled;
            runtime.Prefs.BootstrapProxyUrl = string.IsNullOrWhiteSpace(updated.BootstrapProxyUrl) ? null : updated.BootstrapProxyUrl.Trim();
            runtime.Prefs.WebhookUrl = string.IsNullOrWhiteSpace(updated.WebhookUrl) ? null : updated.WebhookUrl.Trim();
            runtime.Prefs.NotifyOnLock = updated.NotifyOnLock;
            runtime.Prefs.NotifyOnCheckpoint = updated.NotifyOnCheckpoint;
            runtime.Prefs.NotifyOnAlert = updated.NotifyOnAlert;

            runtime.UrClient.ConfigureBootstrapProxy(runtime.Prefs.BootstrapProxyUrl);
            SavePreferences(runtime.PrefsPath, runtime.Prefs);
            runtime.Engine.Emit("info", "info", "服务器设置已保存");
            return Results.Json(new { ok = true, preferences = runtime.Prefs, status = BuildServerProxyStatus(runtime.Engine.LockedResult, runtime) }, JsonOpts);
        });

        // ---- Exports & Persistent Subscriptions ----
        app.MapGet("/api/export", (HttpContext ctx) =>
        {
            var pool = runtime.GetPoolSnapshot();
            var locked = runtime.Engine.LockedResult ?? pool.FirstOrDefault();
            if (locked is null) return Results.Json(new { error = "当前没有已锁定的家宽节点" }, statusCode: 404);
            var baseUrl = BuildPublicBaseUrl(ctx, publicUrlOverride, trustProxy);
            var subBase = $"{baseUrl}/sub/{runtime.AuthConfig.SubToken}";
            var uri = new Uri(baseUrl);
            var exports = ProxyExporters.BuildAllExports(locked, uri.Host, runtime.Prefs.ProxyPort, subBase);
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
            if (!ServerAuthManager.ConstantTimeEquals(subToken, runtime.AuthConfig.SubToken))
                return Results.NotFound("Invalid subscription token");

            var isDownload = string.Equals(ctx.Request.Query["download"].FirstOrDefault(), "1", StringComparison.Ordinal);
            var pool = runtime.GetPoolSnapshot();
            var locked = runtime.Engine.LockedResult ?? pool.FirstOrDefault();
            if (locked is null)
                return Results.NotFound("No residential IP locked yet");
            var nodes = pool.Count > 0 ? pool : [locked];

            if (fileName.Equals("proxy.pac", StringComparison.OrdinalIgnoreCase))
            {
                var pac = ProxyExporters.BuildPacScript(locked.Proxy.ProxyHost, locked.Proxy.HttpProxyPort, runtime.Prefs.RoutingMode == "smart");
                if (isDownload)
                    return Results.File(Encoding.UTF8.GetBytes(pac), "application/x-ns-proxy-autoconfig; charset=utf-8", "proxy.pac");
                return Results.Content(pac, "application/x-ns-proxy-autoconfig; charset=utf-8");
            }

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

        // ---- Live SSE Stream ----
        app.MapGet("/api/events", async (HttpContext ctx, CancellationToken ct) =>
        {
            ctx.Response.Headers.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";

            var channel = System.Threading.Channels.Channel.CreateUnbounded<HuntEventMessage>();
            var subId = runtime.Engine.Subscribe(ev => channel.Writer.TryWrite(ev));
            try
            {
                foreach (var old in runtime.Engine.GetRecentEvents().TakeLast(40))
                    await ctx.Response.WriteAsync($"data: {JsonSerializer.Serialize(old, JsonOpts)}\n\n", ct);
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
                        await ctx.Response.WriteAsync($"data: {JsonSerializer.Serialize(ev, JsonOpts)}\n\n", ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                runtime.Engine.Unsubscribe(subId);
            }
        });

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            appCts.Cancel();
        };

        try
        {
            await app.RunAsync(appCts.Token);
        }
        finally
        {
            await runtime.ShutdownAsync();
        }
        return 0;
    }

    private static IResult RenderDashboardOrLogin(ServerRuntimeState rt, HttpContext ctx, string nextPath)
    {
        var sid = rt.GetValidSessionToken(ctx);
        if (sid is null)
            return Results.Redirect($"/login?next={Uri.EscapeDataString(nextPath)}");

        var html = IndexHtml.Render(sid, rt.Prefs.WebPort, rt.Prefs.ProxyPort)
            .Replace("</body>", LoginHtml.ServerToolbarSnippet + "\n</body>", StringComparison.OrdinalIgnoreCase);
        return Results.Content(html, "text/html; charset=utf-8");
    }

    private static object BuildServerProxyStatus(LockedResidentialResult? locked, ServerRuntimeState rt) => new
    {
        running = false,
        server_mode = true,
        bind = "server-subscription-only",
        port = rt.Prefs.ProxyPort,
        system_proxy_enabled = false,
        routing_mode = rt.Prefs.RoutingMode,
        drift_status = rt.DriftStatus,
        kill_switch_enabled = false,
        kill_switch_tripped = false,
        kill_switch_reason = (string?)null,
        active_connections = 0,
        bytes_up = 0L,
        bytes_down = 0L,
        upstream_ip = locked?.Ip,
        upstream_country = locked?.CountryName
    };

    private static bool IsHttpsRequest(HttpContext ctx, bool trustProxy)
    {
        if (trustProxy)
        {
            var proto = ctx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault()?.Split(',')[0].Trim();
            if (string.Equals(proto, "https", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return ctx.Request.IsHttps;
    }

    private static string BuildPublicBaseUrl(HttpContext ctx, string? publicUrlOverride, bool trustProxy)
    {
        if (!string.IsNullOrEmpty(publicUrlOverride))
            return publicUrlOverride;

        var scheme = ctx.Request.Scheme;
        var host = ctx.Request.Host.Value;
        if (trustProxy)
        {
            var fwdProto = ctx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault()?.Split(',')[0].Trim();
            var fwdHost = ctx.Request.Headers["X-Forwarded-Host"].FirstOrDefault()?.Split(',')[0].Trim();
            if (!string.IsNullOrEmpty(fwdProto) && (fwdProto.Equals("http", StringComparison.OrdinalIgnoreCase) || fwdProto.Equals("https", StringComparison.OrdinalIgnoreCase)))
                scheme = fwdProto.ToLowerInvariant();
            if (!string.IsNullOrEmpty(fwdHost))
                host = fwdHost;
        }
        return $"{scheme}://{host}";
    }

    private static string GetClientIp(HttpContext ctx, bool trustProxy)
    {
        if (trustProxy)
        {
            var fwd = ctx.Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',')[0].Trim();
            if (!string.IsNullOrEmpty(fwd)) return fwd;
        }
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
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

    private static int? ParseIntEnv(string name) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var v) && v > 0 ? v : null;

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
            var json = JsonSerializer.Serialize(prefs, new JsonSerializerOptions { WriteIndented = true });
            AesGcmSecretStore.WriteFileAtomic(path, Encoding.UTF8.GetBytes(json));
        }
        catch { }
    }

    public sealed record LoginDto([property: JsonPropertyName("password")] string Password);
    public sealed record CodeLoginDto([property: JsonPropertyName("auth_code")] string AuthCode, [property: JsonPropertyName("persist_as_api_key")] bool PersistAsApiKey = true);
    public sealed record PasswordLoginDto([property: JsonPropertyName("user_auth")] string UserAuth, [property: JsonPropertyName("password")] string Password, [property: JsonPropertyName("persist_as_api_key")] bool PersistAsApiKey = true);
    public sealed record ApiKeyLoginDto([property: JsonPropertyName("api_key")] string ApiKey, [property: JsonPropertyName("persist")] bool Persist = true);
    public sealed record SelectAccountDto([property: JsonPropertyName("id")] string Id);
    public sealed record FavoriteReconnectDto([property: JsonPropertyName("provider_client_id")] string ProviderClientId);
    public sealed record ContinueHuntDto([property: JsonPropertyName("continue")] bool Continue = true, [property: JsonPropertyName("extra_rounds")] int ExtraRounds = 25, [property: JsonPropertyName("unlimited")] bool Unlimited = false, [property: JsonPropertyName("relax")] bool Relax = false);
    public sealed record NotifyTestDto([property: JsonPropertyName("webhook_url")] string? WebhookUrl = null);
}

internal sealed class ServerRuntimeState
{
    public string DataDir { get; }
    public string PrefsPath { get; }
    public AppPreferences Prefs { get; }
    public string AuthPath { get; }
    public ServerAuthConfig AuthConfig { get; }
    public AesGcmSecretStore SecretStore { get; }
    public string AccountsPath { get; }
    public string PoolPath { get; }
    public bool PersistCredentials { get; private set; } = true;
    public IURNetworkClient UrClient { get; }
    public IResidentialAnalyzer Analyzer { get; }
    public UnlockChecker UnlockChecker { get; }
    public WebhookNotifier Notifier { get; }
    public ProviderCache Cache { get; }
    public FavoriteStore Favorites { get; }
    public HuntEngine Engine { get; }
    public string DriftStatus { get; set; } = "idle";

    private readonly object _lock = new();
    private readonly List<AccountPoolItem> _accounts = [];
    private string? _currentAccountId;
    private readonly ConcurrentDictionary<string, LockedResidentialResult> _lockedPool = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset LockedUntil)> _loginFailures = new(StringComparer.Ordinal);

    private List<CountryOption>? _locationsCache;
    private DateTimeOffset _locationsFetchedAt;
    private bool _healingInProgress;

    public ServerRuntimeState(
        string dataDir, string prefsPath, AppPreferences prefs, string authPath, ServerAuthConfig authConfig,
        AesGcmSecretStore secretStore, IURNetworkClient urClient, IResidentialAnalyzer analyzer,
        UnlockChecker unlockChecker, WebhookNotifier notifier, ProviderCache cache, FavoriteStore favorites,
        HuntEngine engine, string? publicUrlOverride, bool trustProxy)
    {
        DataDir = dataDir;
        PrefsPath = prefsPath;
        Prefs = prefs;
        AuthPath = authPath;
        AuthConfig = authConfig;
        SecretStore = secretStore;
        AccountsPath = Path.Combine(dataDir, "accounts.enc");
        PoolPath = Path.Combine(dataDir, "locked-pool.enc");
        UrClient = urClient;
        Analyzer = analyzer;
        UnlockChecker = unlockChecker;
        Notifier = notifier;
        Cache = cache;
        Favorites = favorites;
        Engine = engine;
        _ = publicUrlOverride;
        _ = trustProxy;

        LoadAccounts();
        LoadLockedPool();
    }

    // ---- Session & Login Rate Limit ----
    public string CreateSession()
    {
        var sid = ServerAuthManager.GenerateToken(24);
        _sessions[sid] = DateTimeOffset.UtcNow.AddDays(14);
        return sid;
    }

    public string? GetValidSessionToken(HttpContext ctx)
    {
        var candidate = ctx.Request.Headers["X-UR-Token"].FirstOrDefault()
                        ?? ctx.Request.Cookies["urhome_sid"];
        if (string.IsNullOrEmpty(candidate)) return null;

        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _sessions)
        {
            if (kv.Value <= now)
            {
                _sessions.TryRemove(kv.Key, out _);
                continue;
            }
            if (ServerAuthManager.ConstantTimeEquals(kv.Key, candidate))
                return kv.Key;
        }
        return null;
    }

    public void RevokeSession(string sid) => _sessions.TryRemove(sid, out _);

    public string RotateSubToken()
    {
        lock (_lock)
        {
            AuthConfig.SubToken = ServerAuthManager.GenerateToken(24);
            AuthConfig.UpdatedAt = DateTimeOffset.UtcNow;
            ServerAuthManager.Save(AuthPath, AuthConfig);
            return AuthConfig.SubToken;
        }
    }

    public bool IsLoginRateLimited(string ip, out int retrySeconds)
    {
        retrySeconds = 0;
        if (!_loginFailures.TryGetValue(ip, out var rec)) return false;
        var remain = rec.LockedUntil - DateTimeOffset.UtcNow;
        if (remain > TimeSpan.Zero)
        {
            retrySeconds = Math.Max(1, (int)Math.Ceiling(remain.TotalSeconds));
            return true;
        }
        return false;
    }

    public void RecordLoginFailure(string ip)
    {
        var now = DateTimeOffset.UtcNow;
        _loginFailures.AddOrUpdate(ip,
            _ => (1, DateTimeOffset.MinValue),
            (_, old) =>
            {
                var next = old.Count + 1;
                var until = next >= 5 ? now.AddSeconds(60) : DateTimeOffset.MinValue;
                return (next >= 5 ? 0 : next, until);
            });
    }

    public void ClearLoginFailures(string ip) => _loginFailures.TryRemove(ip, out _);

    // ---- Encrypted Persistence ----
    private void LoadAccounts()
    {
        var loaded = SecretStore.LoadObject<List<AccountPoolItem>>(AccountsPath);
        if (loaded is { Count: > 0 })
        {
            _accounts.AddRange(loaded.Where(a => !string.IsNullOrWhiteSpace(a.Token)));
            _currentAccountId = _accounts.FirstOrDefault()?.Id;
        }
    }

    private void SaveAccounts()
    {
        if (!PersistCredentials) return;
        List<AccountPoolItem> snapshot;
        lock (_lock) snapshot = _accounts.ToList();
        SecretStore.SaveObject(AccountsPath, snapshot);
    }

    private void LoadLockedPool()
    {
        var loaded = SecretStore.LoadObject<List<LockedResidentialResult>>(PoolPath);
        if (loaded is { Count: > 0 })
        {
            foreach (var item in loaded)
            {
                var key = !string.IsNullOrEmpty(item.AccountId) ? item.AccountId : item.Id;
                _lockedPool[key] = item;
            }
            var latest = loaded.OrderByDescending(x => x.LockedAt).First();
            Engine.SetLockedResult(latest);
            DriftStatus = "locked";
        }
    }

    private void SaveLockedPool()
    {
        SecretStore.SaveObject(PoolPath, _lockedPool.Values.OrderByDescending(x => x.LockedAt).ToList());
    }

    // ---- Accounts & Pool ----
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
        DriftStatus = "locked";
        SaveLockedPool();

        if (!string.IsNullOrWhiteSpace(locked.Proxy.ProviderClientId))
        {
            Favorites.Upsert(new FavoriteNode(
                locked.Proxy.ProviderClientId,
                string.IsNullOrWhiteSpace(locationId) ? (_locationsCache?.FirstOrDefault(c => c.CountryCode == locked.CountryCode)?.LocationId ?? "") : locationId,
                locked.CountryCode, locked.CountryName, locked.Region, locked.City,
                locked.Isp, locked.Asn, locked.Ip, locked.PurityScore, locked.PurityTier,
                locked.IsNative, locked.LatencyMs, locked.SpeedKbps, DateTimeOffset.UtcNow));
        }
    }

    public void UpdatePoolNode(LockedResidentialResult updated)
    {
        var key = !string.IsNullOrEmpty(updated.AccountId) ? updated.AccountId : updated.Id;
        _lockedPool[key] = updated;
        SaveLockedPool();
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
        SaveLockedPool();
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
        foreach (var acc in GetAccountsSnapshot())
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
                finalToken = await UrClient.CreateApiKeyAsync(jwt, "URHomeProxy-Server", ct);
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
                finalToken = await UrClient.CreateApiKeyAsync(jwt, "URHomeProxy-Server", ct);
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
        var cleaned = (apiKey ?? "").Trim().Trim('"', '\'');
        if (cleaned.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned["Bearer ".Length..].Trim();
        return FinalizeLoginAsync(cleaned, "api_key", null, null, persist, ct);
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
        Engine.Emit("auth", "ok", $"✨ 已自动生成免费账号：{netName}（已加密入池）");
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
            SaveLockedPool();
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
        else { try { if (File.Exists(AccountsPath)) File.Delete(AccountsPath); } catch { } }

        Engine.Emit("auth", "ok", $"已连接 URnetwork 账号（{item.Name}，{(planPro ? "Pro 20 槽位" : "免费版 1 槽位")}，账号池 {_accounts.Count} 个）");
        return new AccountInfo(true, mode, item.EmailMasked, item.NetworkName, planPro, planPro ? 20 : 1, proxies.Count, persist,
            item.BalanceAvailableBytes, item.BalanceTotalBytes, _accounts.Count);
    }

    public async Task LogoutAllAccountsAsync(CancellationToken ct)
    {
        await Engine.StopHuntAsync(GetActiveToken());
        var cur = GetCurrentAccount();
        if (cur is { AuthMode: "jwt", Token: not "" })
            await UrClient.RevokeSessionAsync(cur.Token, cur.UpstreamSessionId, ct);

        lock (_lock)
        {
            _accounts.Clear();
            _currentAccountId = null;
        }
        _lockedPool.Clear();
        try { if (File.Exists(AccountsPath)) File.Delete(AccountsPath); } catch { }
        try { if (File.Exists(PoolPath)) File.Delete(PoolPath); } catch { }
        Engine.SetLockedResult(null);
        DriftStatus = "idle";
        Engine.Emit("auth", "info", "已安全退出全部 URnetwork 账号并清除加密凭据");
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
            if (locked is null || Engine.IsRunning) continue;

            try
            {
                var (curIp, _) = await Analyzer.QuickExitProbeAsync(locked.Proxy, ct);
                if (!string.IsNullOrEmpty(curIp) && string.Equals(curIp, locked.Ip, StringComparison.OrdinalIgnoreCase))
                {
                    DriftStatus = "locked";
                    continue;
                }

                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                var (curIp2, _) = await Analyzer.QuickExitProbeAsync(locked.Proxy, ct);
                if (!string.IsNullOrEmpty(curIp2) && string.Equals(curIp2, locked.Ip, StringComparison.OrdinalIgnoreCase))
                {
                    DriftStatus = "locked";
                    continue;
                }

                var issue = string.IsNullOrEmpty(curIp2) ? $"节点 {locked.Ip} 离线无响应" : $"出口漂移 {locked.Ip} -> {curIp2}";
                DriftStatus = string.IsNullOrEmpty(curIp2) ? "offline" : $"drifted:{curIp2}";
                Engine.Emit("drift", "warn", $"出口巡检告警：{issue}");

                if (Prefs.NotifyOnAlert && !string.IsNullOrWhiteSpace(Prefs.WebhookUrl))
                {
                    _ = Task.Run(async () =>
                    {
                        try { await Notifier.SendAsync(Prefs.WebhookUrl, "⚠ URHomeProxy Server 出口巡检告警", issue); } catch { }
                    });
                }

                if (Prefs.AutoHealEnabled && !Engine.IsRunning)
                    _ = Task.Run(() => TryAutoHealAsync(locked, ct), ct);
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
            if (string.IsNullOrEmpty(locId))
            {
                var locs = await GetLocationsCachedAsync(ct);
                locId = locs.FirstOrDefault(c => c.CountryCode == deadNode.CountryCode)?.LocationId ?? "";
            }
            if (string.IsNullOrEmpty(locId)) return;

            var fraudCap = deadNode.PurityScore >= 90 ? 15 : deadNode.PurityScore >= 80 ? 22 : 35;
            Engine.Emit("drift", "info", $"🔧 自动自愈：按 {deadNode.CountryName} 同档位 (风险 ≤{fraudCap}) 重筛新家宽…");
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
                AutoConnectProxy = false,
                AutoEnableSystemProxy = false,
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
    }

    private static string? MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var at = email.IndexOf('@');
        if (at <= 1) return "***";
        return $"{email[..Math.Min(2, at)]}***{email[at..]}";
    }
}
