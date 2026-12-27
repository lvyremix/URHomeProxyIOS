using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using URHomeProxy.Data;
using URHomeProxy.Models;

namespace URHomeProxy.Core;

public sealed class URNetworkApiException : Exception
{
    public string Kind { get; } // auth | slot_full | rate_limit | session_limit | api | network
    public int? StatusCode { get; }

    public URNetworkApiException(string message, string kind = "api", int? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
        StatusCode = statusCode;
    }
}

public interface IURNetworkClient
{
    void ConfigureBootstrapProxy(string? bootstrapProxyUrl) { }
    Task<List<CountryOption>> GetLocationsAsync(CancellationToken ct = default);
    Task<List<CountryOption>> SearchLocationsAsync(string query, string rankMode = "speed", CancellationToken ct = default);
    Task<(string ByJwt, string? SessionId)> RedeemAuthCodeAsync(string authCode, CancellationToken ct = default);
    Task<(string ByJwt, string? SessionId)> LoginWithPasswordAsync(string userAuth, string password, CancellationToken ct = default);
    Task<string> CreateApiKeyAsync(string byJwt, string name = "URHomeProxy", CancellationToken ct = default);
    Task<string> CreateGuestJwtAsync(CancellationToken ct = default);
    Task<(string Token, string AuthMode, string NetworkName, string? SeedPhrase)> CreateAutoAccountAsync(CancellationToken ct = default);
    Task<AccountBalance?> GetBalanceAsync(string token, CancellationToken ct = default);
    Task<bool> RevokeSessionAsync(string token, string? sessionId = null, CancellationToken ct = default);
    Task<(string? Email, string? NetworkName)> GetUserAsync(string token, CancellationToken ct = default);
    Task<(List<ProxyEndpoint> Proxies, bool PlanPro)> ListProxiesAsync(string token, CancellationToken ct = default);
    Task<List<ProviderCandidate>> FindProvidersAsync(string token, string locationId, IReadOnlyCollection<string>? excludeClientIds = null, int count = 200, CancellationToken ct = default);
    Task<ProxyEndpoint> CreateProxyAsync(string token, string? locationId, string? providerClientId, string description, bool proNativeResidentialLock = false, CancellationToken ct = default);
    Task RemoveClientAsync(string token, string clientId, CancellationToken ct = default);
}

public sealed class URNetworkClient : IURNetworkClient
{
    public const string DefaultBaseUrl = "https://api.bringyour.com";

    private readonly bool _ownsHttp;
    private volatile HttpClient _http;
    private readonly string _baseUrl;

    public URNetworkClient(HttpClient? httpClient = null, string baseUrl = DefaultBaseUrl)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _ownsHttp = httpClient is null;
        _http = httpClient ?? BuildHttpClient(null);
    }

    public void ConfigureBootstrapProxy(string? bootstrapProxyUrl)
    {
        if (!_ownsHttp) return;
        var next = BuildHttpClient(bootstrapProxyUrl);
        var prev = Interlocked.Exchange(ref _http, next);
        try { prev.Dispose(); } catch { }
    }

    private static HttpClient BuildHttpClient(string? bootstrapProxyUrl)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        if (!string.IsNullOrWhiteSpace(bootstrapProxyUrl) && Uri.TryCreate(bootstrapProxyUrl.Trim(), UriKind.Absolute, out var proxyUri))
        {
            handler.Proxy = new WebProxy(proxyUri);
            handler.UseProxy = true;
        }
        else
        {
            handler.UseProxy = false;
        }
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    public async Task<List<CountryOption>> GetLocationsAsync(CancellationToken ct = default)
    {
        using var doc = await SendJsonAsync(HttpMethod.Get, "/network/provider-locations", null, null, ct);
        if (!doc.RootElement.TryGetProperty("locations", out var locs) || locs.ValueKind != JsonValueKind.Array)
            return [];

        var byCode = new Dictionary<string, CountryOption>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in locs.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var locType = GetString(item, "location_type");
            if (!string.Equals(locType, "country", StringComparison.OrdinalIgnoreCase)) continue;

            var locId = GetString(item, "location_id");
            var code = GetString(item, "country_code").ToUpperInvariant();
            var name = GetString(item, "name");
            if (string.IsNullOrEmpty(name)) name = GetString(item, "country");
            var count = GetInt(item, "provider_count");
            if (string.IsNullOrEmpty(locId) || code.Length != 2) continue;

            var option = new CountryOption(
                locId,
                code,
                string.IsNullOrEmpty(name) ? code : name,
                CountryCatalog.GetChineseName(code, name),
                count,
                CountryCatalog.PinnedCodes.Contains(code));

            if (!byCode.TryGetValue(code, out var existing) || option.ProviderCount > existing.ProviderCount)
                byCode[code] = option;
        }

        return CountryCatalog.SortCountries(byCode.Values);
    }

    public async Task<List<CountryOption>> SearchLocationsAsync(string query, string rankMode = "speed", CancellationToken ct = default)
    {
        var q = (query ?? "").Trim();
        using var doc = await SendJsonAsync(
            HttpMethod.Post,
            "/network/find-provider-locations",
            null,
            new { query = q, rank_mode = string.IsNullOrWhiteSpace(rankMode) ? "speed" : rankMode },
            ct);

        if (!doc.RootElement.TryGetProperty("locations", out var locs) || locs.ValueKind != JsonValueKind.Array)
            return [];

        var results = new List<CountryOption>();
        foreach (var item in locs.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var locType = GetString(item, "location_type").ToLowerInvariant();
            if (locType is not ("country" or "region" or "city")) continue;

            var locId = GetString(item, "location_id");
            var cc = GetString(item, "country_code").ToUpperInvariant();
            var name = GetString(item, "name");
            var region = NullIfEmpty(GetString(item, "region"));
            var city = NullIfEmpty(GetString(item, "city"));
            var count = GetInt(item, "provider_count");
            if (string.IsNullOrEmpty(locId) || cc.Length != 2) continue;

            var cnBase = CountryCatalog.GetChineseName(cc, GetString(item, "country"));
            var displayLabel = locType switch
            {
                "country" => cnBase,
                "region" => $"{cnBase} · {name} (州/省)",
                "city" => string.IsNullOrEmpty(region) ? $"{cnBase} · {name} (城市)" : $"{cnBase} · {name}, {region}",
                _ => cnBase
            };

            results.Add(new CountryOption(
                locId,
                cc,
                string.IsNullOrEmpty(name) ? cc : name,
                displayLabel,
                count,
                locType == "country" && CountryCatalog.PinnedCodes.Contains(cc),
                locType,
                region,
                city));
        }

        return results
            .OrderByDescending(x => x.LocationType == "country")
            .ThenByDescending(x => x.ProviderCount)
            .ToList();
    }

    public async Task<(string ByJwt, string? SessionId)> RedeemAuthCodeAsync(string authCode, CancellationToken ct = default)
    {
        var cleaned = authCode.Trim();
        if (string.IsNullOrEmpty(cleaned))
            throw new URNetworkApiException("授权码不能为空", "auth");

        using var doc = await SendJsonAsync(
            HttpMethod.Post,
            "/auth/code-login",
            null,
            new { auth_code = cleaned },
            ct);

        var jwt = ExtractByJwt(doc.RootElement);
        if (string.IsNullOrEmpty(jwt))
        {
            var keys = GetTopLevelKeys(doc.RootElement);
            throw new URNetworkApiException($"授权码兑换失败：返回中缺少 by_jwt（字段：{keys}）", "auth");
        }

        var sessionId = await TryGetCurrentSessionIdAsync(jwt, ct);
        return (jwt, sessionId);
    }

    public async Task<(string ByJwt, string? SessionId)> LoginWithPasswordAsync(string userAuth, string password, CancellationToken ct = default)
    {
        var ua = (userAuth ?? "").Trim();
        if (string.IsNullOrEmpty(ua) || string.IsNullOrEmpty(password))
            throw new URNetworkApiException("请输入账号（邮箱/用户名）和密码", "auth");

        using var doc = await SendJsonAsync(
            HttpMethod.Post,
            "/auth/login-with-password",
            null,
            new { user_auth = ua, password },
            ct);

        if (doc.RootElement.TryGetProperty("verification_required", out var vr) && vr.ValueKind != JsonValueKind.Null)
            throw new URNetworkApiException("该账号需要额外验证（2FA/邮箱验证），请前往 ur.io 网页登录后使用授权码或 API Key", "auth");

        var jwt = ExtractByJwt(doc.RootElement);
        if (string.IsNullOrEmpty(jwt))
        {
            var keys = GetTopLevelKeys(doc.RootElement);
            throw new URNetworkApiException($"账号密码登录失败：返回中缺少 by_jwt（字段：{keys}）", "auth");
        }

        var sessionId = await TryGetCurrentSessionIdAsync(jwt, ct);
        return (jwt, sessionId);
    }

    public async Task<string> CreateApiKeyAsync(string byJwt, string name = "URHomeProxy", CancellationToken ct = default)
    {
        using var doc = await SendJsonAsync(
            HttpMethod.Post,
            "/account/api-key",
            byJwt,
            new { name },
            ct);

        var apiKey = ExtractApiKey(doc.RootElement);
        if (string.IsNullOrEmpty(apiKey))
        {
            var keys = GetTopLevelKeys(doc.RootElement);
            throw new URNetworkApiException($"创建长期 API Key 失败：返回中缺少 api_key（字段：{keys}）", "api");
        }
        return apiKey;
    }

    private static string ExtractByJwt(JsonElement root)
    {
        var jwt = GetString(root, "by_jwt");
        if (!string.IsNullOrEmpty(jwt)) return jwt;
        if (root.TryGetProperty("network", out var net) && net.ValueKind == JsonValueKind.Object)
        {
            jwt = GetString(net, "by_jwt");
            if (!string.IsNullOrEmpty(jwt)) return jwt;
        }
        return "";
    }

    private static string ExtractApiKey(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return "";
        if (root.TryGetProperty("api_key", out var ak))
        {
            if (ak.ValueKind == JsonValueKind.String)
            {
                var s = (ak.GetString() ?? "").Trim();
                if (!string.IsNullOrEmpty(s)) return s;
            }
            else if (ak.ValueKind == JsonValueKind.Object)
            {
                foreach (var k in new[] { "api_key", "key", "secret" })
                {
                    var s = GetString(ak, k);
                    if (!string.IsNullOrEmpty(s)) return s;
                }
            }
        }
        foreach (var k in new[] { "key", "secret" })
        {
            var s = GetString(root, k);
            if (!string.IsNullOrEmpty(s)) return s;
        }
        return "";
    }

    private static string GetTopLevelKeys(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return "non-object";
        var names = root.EnumerateObject().Select(p => p.Name).ToList();
        return names.Count == 0 ? "empty" : string.Join(",", names);
    }

    public async Task<string> CreateGuestJwtAsync(CancellationToken ct = default)
    {
        using var doc = await SendJsonAsync(
            HttpMethod.Post,
            "/auth/network-create",
            null,
            new { terms = true },
            ct);

        if (doc.RootElement.TryGetProperty("verification_required", out var vr) && vr.ValueKind != JsonValueKind.Null)
            throw new URNetworkApiException("访客注册需要验证，请前往 https://ur.io 注册免费账号并使用授权码登录", "auth");

        if (doc.RootElement.TryGetProperty("network", out var net) && net.ValueKind == JsonValueKind.Object)
        {
            var jwt = GetString(net, "by_jwt");
            if (!string.IsNullOrEmpty(jwt)) return jwt;
        }
        throw new URNetworkApiException("未能获取访客凭证，请使用 ur.io 账号授权码登录", "auth");
    }

    public async Task<(string Token, string AuthMode, string NetworkName, string? SeedPhrase)> CreateAutoAccountAsync(CancellationToken ct = default)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        var suffix = new char[8];
        for (var i = 0; i < suffix.Length; i++)
            suffix[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        var name = "urhp" + new string(suffix);

        using var doc = await SendJsonAsync(
            HttpMethod.Post,
            "/auth/network-create",
            null,
            new
            {
                terms = true,
                network_name = name,
                user_name = name,
                product_updates = false
            },
            ct);

        if (doc.RootElement.TryGetProperty("verification_required", out var vr) && vr.ValueKind != JsonValueKind.Null)
            throw new URNetworkApiException("自动建号触发验证限制，请稍后重试或手动使用授权码登录", "auth");

        var seed = NullIfEmpty(GetString(doc.RootElement, "seedphrase"));
        string jwt = "";
        string netName = name;
        if (doc.RootElement.TryGetProperty("network", out var net) && net.ValueKind == JsonValueKind.Object)
        {
            jwt = GetString(net, "by_jwt");
            var returnedName = GetString(net, "network_name");
            if (!string.IsNullOrEmpty(returnedName)) netName = returnedName;
        }

        if (string.IsNullOrEmpty(jwt))
            throw new URNetworkApiException("自动建号返回缺少 JWT，可能触发频率限制", "api");

        try
        {
            var apiKey = await CreateApiKeyAsync(jwt, "URHomeProxy-Pool", ct);
            return (apiKey, "auto", netName, seed);
        }
        catch
        {
            return (jwt, "auto", netName, seed);
        }
    }

    public async Task<AccountBalance?> GetBalanceAsync(string token, CancellationToken ct = default)
    {
        try
        {
            using var doc = await SendJsonAsync(HttpMethod.Get, "/subscription/balance", token, null, ct);
            var root = doc.RootElement;
            var total = GetLong(root, "start_balance_byte_count");
            var left = GetLong(root, "balance_byte_count");
            var open = GetLong(root, "open_transfer_byte_count");
            var available = Math.Max(0L, left - open);
            var planLabel = NullIfEmpty(GetString(root, "plan_label"));
            if (string.IsNullOrEmpty(planLabel) && root.TryGetProperty("price_tier", out var pt) && pt.ValueKind == JsonValueKind.Object)
                planLabel = NullIfEmpty(GetString(pt, "name"));
            return new AccountBalance(available, total, open, planLabel);
        }
        catch
        {
            return null;
        }
    }

    public async Task<string?> TryGetCurrentSessionIdAsync(string token, CancellationToken ct = default)
    {
        try
        {
            using var doc = await SendJsonAsync(HttpMethod.Get, "/network/sessions", token, null, ct);
            var current = GetString(doc.RootElement, "current_session_id");
            if (!string.IsNullOrEmpty(current)) return current;
            if (doc.RootElement.TryGetProperty("sessions", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in arr.EnumerateArray())
                {
                    if (entry.TryGetProperty("current", out var cur) && cur.ValueKind == JsonValueKind.True)
                    {
                        var sid = GetString(entry, "session_id");
                        if (!string.IsNullOrEmpty(sid)) return sid;
                    }
                }
            }
        }
        catch
        {
            // Non-fatal
        }
        return null;
    }

    public async Task<bool> RevokeSessionAsync(string token, string? sessionId = null, CancellationToken ct = default)
    {
        var sid = sessionId ?? await TryGetCurrentSessionIdAsync(token, ct);
        if (string.IsNullOrEmpty(sid)) return false;
        try
        {
            using var _ = await SendJsonAsync(
                HttpMethod.Post,
                "/network/revoke-session",
                token,
                new { session_id = sid, operation_id = Guid.NewGuid().ToString() },
                ct);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<(string? Email, string? NetworkName)> GetUserAsync(string token, CancellationToken ct = default)
    {
        using var doc = await SendJsonAsync(HttpMethod.Get, "/network/user", token, null, ct);
        string? email = null;
        string? networkName = GetString(doc.RootElement, "network_name");
        if (doc.RootElement.TryGetProperty("network_user", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            email = GetString(u, "user_auth");
            if (string.IsNullOrEmpty(networkName))
                networkName = GetString(u, "network_name");
        }
        return (string.IsNullOrEmpty(email) ? null : email, string.IsNullOrEmpty(networkName) ? null : networkName);
    }

    public async Task<(List<ProxyEndpoint> Proxies, bool PlanPro)> ListProxiesAsync(string token, CancellationToken ct = default)
    {
        using var doc = await SendJsonAsync(HttpMethod.Get, "/network/proxies", token, null, ct);
        var planPro = false;
        if (doc.RootElement.TryGetProperty("plan", out var plan) && plan.ValueKind == JsonValueKind.Object)
            planPro = plan.TryGetProperty("pro", out var proProp) && proProp.ValueKind == JsonValueKind.True;

        var list = new List<ProxyEndpoint>();
        if (doc.RootElement.TryGetProperty("clients", out var clients) && clients.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in clients.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (!entry.TryGetProperty("proxy_client", out var pc) || pc.ValueKind != JsonValueKind.Object) continue;

                var clientId = GetString(entry, "client_id");
                if (string.IsNullOrEmpty(clientId)) clientId = GetString(pc, "client_id");
                var host = GetString(pc, "proxy_host");
                var httpPort = GetInt(pc, "http_proxy_port");
                var httpsPort = GetNullableInt(pc, "https_proxy_port");
                var authToken = GetString(pc, "auth_token");
                var httpsUrl = GetString(pc, "https_proxy_url");
                var httpUrl = GetString(pc, "http_proxy_url");
                var desc = GetString(entry, "description");

                if (!string.IsNullOrEmpty(clientId))
                {
                    list.Add(new ProxyEndpoint(
                        clientId,
                        host,
                        httpPort,
                        httpsPort,
                        authToken,
                        string.IsNullOrEmpty(httpsUrl) ? null : httpsUrl,
                        string.IsNullOrEmpty(httpUrl) ? null : httpUrl,
                        string.IsNullOrEmpty(desc) ? null : desc));
                }
            }
        }
        return (list, planPro);
    }

    public async Task<List<ProviderCandidate>> FindProvidersAsync(
        string token,
        string locationId,
        IReadOnlyCollection<string>? excludeClientIds = null,
        int count = 200,
        CancellationToken ct = default)
    {
        var body = new
        {
            specs = new[] { new { location_id = locationId } },
            count,
            exclude_client_ids = excludeClientIds?.ToArray() ?? Array.Empty<string>()
        };

        using var doc = await SendJsonAsync(HttpMethod.Post, "/network/find-providers2", token, body, ct);
        var results = new List<ProviderCandidate>();
        if (!doc.RootElement.TryGetProperty("providers", out var providers) || providers.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var p in providers.EnumerateArray())
        {
            if (p.ValueKind != JsonValueKind.Object) continue;
            var cid = GetString(p, "client_id");
            if (string.IsNullOrEmpty(cid)) continue;

            var tier = p.TryGetProperty("tier", out var tProp) && tProp.TryGetInt32(out var tv) ? tv : 999;
            var bw = p.TryGetProperty("estimated_bytes_per_second", out var bProp) && bProp.TryGetInt64(out var bv) ? bv : 0L;

            var repFailed = new List<string>();
            if (p.TryGetProperty("reputation_failed_names", out var rep) && rep.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in rep.EnumerateArray())
                {
                    if (r.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(r.GetString()))
                        repFailed.Add(r.GetString()!);
                }
            }

            string? region = null, city = null, cc = null;
            if (p.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Object)
            {
                region = NullIfEmpty(GetString(loc, "region"));
                city = NullIfEmpty(GetString(loc, "city"));
                cc = NullIfEmpty(GetString(loc, "country_code"))?.ToUpperInvariant();
            }

            results.Add(new ProviderCandidate(cid, tier, bw, repFailed.ToArray(), region, city, cc));
        }

        return results;
    }

    public async Task<ProxyEndpoint> CreateProxyAsync(
        string token,
        string? locationId,
        string? providerClientId,
        string description,
        bool proNativeResidentialLock = false,
        CancellationToken ct = default)
    {
        object connectTarget;
        if (!string.IsNullOrWhiteSpace(providerClientId))
            connectTarget = new { client_id = providerClientId };
        else if (!string.IsNullOrWhiteSpace(locationId))
            connectTarget = new { location_id = locationId };
        else
            throw new ArgumentException("Either locationId or providerClientId must be provided.");

        // Combine Muse-UR provider locking with urnetwork-reroll SINGLE_EXIT_PROFILE (window_size 1/1/1).
        // Upstream strictly forbids combining unique_exit=true with a single provider client_id!
        object proxyConfig;
        if (proNativeResidentialLock && string.IsNullOrWhiteSpace(providerClientId))
        {
            proxyConfig = new
            {
                enable_wg = false,
                unique_exit = true,
                unique_exit_replace = "strict",
                exit_class = "residential",
                initial_device_state = new
                {
                    location = new { connect_location_id = connectTarget },
                    performance_profile = new
                    {
                        window_type = "quality",
                        window_size = new
                        {
                            window_size_min = 1,
                            window_size_max = 1,
                            window_size_hard_max = 1
                        }
                    }
                }
            };
        }
        else
        {
            proxyConfig = new
            {
                enable_wg = false,
                initial_device_state = new
                {
                    location = new { connect_location_id = connectTarget },
                    performance_profile = new
                    {
                        window_type = "quality",
                        window_size = new
                        {
                            window_size_min = 1,
                            window_size_max = 1,
                            window_size_hard_max = 1
                        }
                    }
                }
            };
        }

        var body = new
        {
            description = string.IsNullOrWhiteSpace(description) ? "URHomeProxy Residential" : description,
            device_spec = "resident proxy",
            proxy_config = proxyConfig
        };

        using var doc = await SendJsonAsync(HttpMethod.Post, "/network/auth-client", token, body, ct);
        var root = doc.RootElement;
        var clientId = GetString(root, "client_id");
        JsonElement result = default;
        var hasResult = root.TryGetProperty("proxy_config_result", out result) && result.ValueKind == JsonValueKind.Object;
        if (string.IsNullOrEmpty(clientId) && hasResult)
            clientId = GetString(result, "client_id");

        var host = hasResult ? GetString(result, "proxy_host") : "";
        var httpPort = hasResult ? GetInt(result, "http_proxy_port") : 0;
        var httpsPort = hasResult ? GetNullableInt(result, "https_proxy_port") : null;
        var authToken = hasResult ? GetString(result, "auth_token") : "";
        var httpsUrl = hasResult ? NullIfEmpty(GetString(result, "https_proxy_url")) : null;
        var httpUrl = hasResult ? NullIfEmpty(GetString(result, "http_proxy_url")) : null;

        // If auth-client only returned client_id (as sometimes happens), hydrate from /network/proxies
        if (!string.IsNullOrEmpty(clientId) && (string.IsNullOrEmpty(host) || (httpsUrl is null && httpsPort is not > 0) || string.IsNullOrEmpty(authToken)))
        {
            var (proxies, _) = await ListProxiesAsync(token, ct);
            var matched = proxies.FirstOrDefault(p => p.ClientId == clientId);
            if (matched is not null && !string.IsNullOrWhiteSpace(matched.ProxyHost)
                && !string.IsNullOrWhiteSpace(matched.AuthToken)
                && (matched.HttpsProxyPort is > 0 || !string.IsNullOrWhiteSpace(matched.HttpsProxyUrl)))
            {
                return matched with { ProviderClientId = providerClientId };
            }
        }

        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(host) || (httpsUrl is null && httpsPort is not > 0) || string.IsNullOrEmpty(authToken))
        {
            if (!string.IsNullOrEmpty(clientId))
            {
                try { await RemoveClientAsync(token, clientId, ct); } catch { }
            }
            throw new URNetworkApiException("创建代理成功但返回缺少 HTTPS 连接字段，已阻止降级", "api");
        }

        return new ProxyEndpoint(
            clientId,
            host,
            httpPort,
            httpsPort,
            authToken,
            httpsUrl,
            httpUrl,
            description,
            providerClientId);
    }

    public async Task RemoveClientAsync(string token, string clientId, CancellationToken ct = default)
    {
        using var _ = await SendJsonAsync(
            HttpMethod.Post,
            "/network/remove-client",
            token,
            new { client_id = clientId },
            ct);
    }

    private async Task<JsonDocument> SendJsonAsync(
        HttpMethod method,
        string path,
        string? bearerToken,
        object? payload,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, _baseUrl + path);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(bearerToken))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken.Trim());

        if (payload is not null)
        {
            var json = JsonSerializer.Serialize(payload);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new URNetworkApiException($"无法连接 URnetwork 接口：{ex.Message}", "network", null, ex);
        }

        using (resp)
        {
            var raw = await resp.Content.ReadAsStringAsync(ct);
            JsonDocument doc;
            try
            {
                doc = string.IsNullOrWhiteSpace(raw) ? JsonDocument.Parse("{}") : JsonDocument.Parse(raw);
            }
            catch (JsonException)
            {
                doc = JsonDocument.Parse("{}");
            }

            var errMsg = ExtractErrorMessage(doc.RootElement);
            var status = (int)resp.StatusCode;

            if (!string.IsNullOrEmpty(errMsg))
            {
                var kind = ClassifyError(errMsg, status);
                doc.Dispose();
                throw new URNetworkApiException(errMsg, kind, status);
            }

            if (status >= 400)
            {
                var msg = GetString(doc.RootElement, "message");
                if (string.IsNullOrEmpty(msg)) msg = $"URnetwork 返回 HTTP {status}";
                var kind = ClassifyError(msg, status);
                doc.Dispose();
                throw new URNetworkApiException(msg, kind, status);
            }

            return doc;
        }
    }

    public static string ClassifyError(string message, int statusCode)
    {
        var lower = (message ?? "").ToLowerInvariant();
        if (lower.Contains("upgrade_required") || lower.Contains("ur pro feature") || lower.Contains("residential-only exits are a ur pro"))
            return "upgrade_required";
        if (lower.Contains("no_unique_supply") || lower.Contains("no_residential_supply") || lower.Contains("no residential exit") || lower.Contains("no unique exit"))
            return "no_pro_supply";
        if (lower.Contains("limit of 1 active proxy") || lower.Contains("active proxy is reached") || lower.Contains("client_limit"))
            return "slot_full";
        if (statusCode == 429 || lower.Contains("new proxies a minute") || lower.Contains("proxies a minute") ||
            lower.Contains("per minute") || lower.Contains("rate limit") || lower.Contains("too many"))
            return "rate_limit";
        if (lower.Contains("session_limit") || lower.Contains("session limit") || lower.Contains("too many sessions"))
            return "session_limit";
        if (statusCode is 401 or 403 || lower.Contains("unauthorized") || lower.Contains("expired") ||
            (lower.Contains("invalid") && (lower.Contains("api key") || lower.Contains("auth"))))
            return "auth";
        return "api";
    }

    private static string ExtractErrorMessage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return "";
        if (!root.TryGetProperty("error", out var err)) return "";
        if (err.ValueKind == JsonValueKind.String) return err.GetString() ?? "";
        if (err.ValueKind == JsonValueKind.Object)
        {
            if (err.TryGetProperty("upgrade_required", out var ur) && ur.ValueKind == JsonValueKind.True)
            {
                var uMsg = GetString(err, "message");
                return string.IsNullOrEmpty(uMsg) ? "upgrade_required" : $"upgrade_required: {uMsg}";
            }
            if (err.TryGetProperty("no_unique_supply", out var nus) && nus.ValueKind == JsonValueKind.True)
                return "no_unique_supply";
            if (err.TryGetProperty("no_residential_supply", out var nrs) && nrs.ValueKind == JsonValueKind.True)
                return "no_residential_supply";
            var msg = GetString(err, "message");
            if (!string.IsNullOrEmpty(msg)) return msg;
            var code = GetString(err, "code");
            if (!string.IsNullOrEmpty(code)) return code;
            if (err.TryGetProperty("client_limit_exceeded", out var cl) && cl.ValueKind == JsonValueKind.True)
                return "active proxy is reached (client_limit_exceeded)";
        }
        return "";
    }

    private static string GetString(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? (v.GetString() ?? "").Trim()
            : "";

    private static int GetInt(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.TryGetInt32(out var n) ? n : 0;

    private static long GetLong(JsonElement el, string prop)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var v)) return 0L;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return (long)d;
        return 0L;
    }

    private static int? GetNullableInt(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.TryGetInt32(out var n) ? n : null;

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
