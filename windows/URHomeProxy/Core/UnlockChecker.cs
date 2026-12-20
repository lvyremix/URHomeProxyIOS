using System.Text.RegularExpressions;
using URHomeProxy.Models;

namespace URHomeProxy.Core;

public sealed partial class UnlockChecker(IProxyProbe? probe = null)
{
    private const string BrowserUa =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly HashSet<string> AiBlockedRegions = new(StringComparer.OrdinalIgnoreCase)
    {
        "CN", "HK", "MO", "RU", "BY", "KP", "IR", "SY", "CU"
    };

    private static readonly Dictionary<string, string> BrowserHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["User-Agent"] = BrowserUa,
        ["Accept"] = "text/html,application/xhtml+xml,application/json;q=0.9,*/*;q=0.8",
        ["Accept-Language"] = "en-US,en;q=0.9"
    };

    private readonly IProxyProbe _probe = probe ?? new ProxyTunnelProbe();

    public async Task<List<UnlockCheckItem>> CheckAllAsync(ProxyEndpoint proxy, CancellationToken ct = default)
    {
        var tasks = new[]
        {
            CheckChatGptAsync(proxy, ct),
            CheckClaudeAsync(proxy, ct),
            CheckNetflixAsync(proxy, ct),
            CheckTikTokAsync(proxy, ct),
            CheckYouTubeAsync(proxy, ct),
            CheckCloudflareAsync(proxy, ct),
        };
        var results = await Task.WhenAll(tasks);
        return results.ToList();
    }

    private async Task<UnlockCheckItem> CheckChatGptAsync(ProxyEndpoint proxy, CancellationToken ct)
    {
        try
        {
            var timeout = TimeSpan.FromSeconds(10);
            var traceTask = SafeGetAsync(proxy, "chatgpt.com", "/cdn-cgi/trace", timeout, null, ct);
            var apiTask = SafeGetAsync(proxy, "ios.chat.openai.com", "/public-api/mobile/server_status/v1", timeout, BrowserHeaders, ct);
            await Task.WhenAll(traceTask, apiTask);

            var trace = traceTask.Result;
            var api = apiTask.Result;
            var loc = trace is not null ? ParseTraceField(trace.Body, "loc") : null;
            var ms = Math.Round((api ?? trace)?.ElapsedMs ?? 0, 0);

            if (loc is not null && AiBlockedRegions.Contains(loc))
                return new UnlockCheckItem("ChatGPT", "blocked", loc, $"不支持地区 ({loc})", ms);

            if (api is null && trace is null)
                return new UnlockCheckItem("ChatGPT", "unknown", null, "超时或连接失败", ms);

            if (api is not null)
            {
                if (api.StatusCode is 403 or 451)
                    return new UnlockCheckItem("ChatGPT", "blocked", loc, $"访问被拦截 (HTTP {api.StatusCode})", ms);
                if (api.StatusCode == 200)
                {
                    if (api.Body.Contains("unsupported_country", StringComparison.OrdinalIgnoreCase))
                        return new UnlockCheckItem("ChatGPT", "blocked", loc, $"不支持地区 ({loc ?? "?"})", ms);
                    return new UnlockCheckItem("ChatGPT", "unlocked", loc, loc is not null ? $"完整解锁 ({loc})" : "完整解锁", ms);
                }
            }

            if (trace is not null && trace.StatusCode == 200 && loc is not null)
                return new UnlockCheckItem("ChatGPT", "unlocked", loc, $"可用 ({loc})", ms);

            return new UnlockCheckItem("ChatGPT", "unknown", loc, $"状态未知 (HTTP {api?.StatusCode ?? trace?.StatusCode ?? 0})", ms);
        }
        catch (Exception ex)
        {
            return new UnlockCheckItem("ChatGPT", "unknown", null, $"检测异常：{ex.Message}", 0);
        }
    }

    private async Task<UnlockCheckItem> CheckClaudeAsync(ProxyEndpoint proxy, CancellationToken ct)
    {
        try
        {
            var timeout = TimeSpan.FromSeconds(10);
            var traceTask = SafeGetAsync(proxy, "claude.ai", "/cdn-cgi/trace", timeout, null, ct);
            var loginTask = SafeGetAsync(proxy, "claude.ai", "/login", timeout, BrowserHeaders, ct);
            await Task.WhenAll(traceTask, loginTask);

            var trace = traceTask.Result;
            var login = loginTask.Result;
            var loc = trace is not null ? ParseTraceField(trace.Body, "loc") : null;
            var ms = Math.Round((login ?? trace)?.ElapsedMs ?? 0, 0);

            if (loc is not null && AiBlockedRegions.Contains(loc))
                return new UnlockCheckItem("Claude", "blocked", loc, $"不支持地区 ({loc})", ms);

            if (login is null && trace is null)
                return new UnlockCheckItem("Claude", "unknown", null, "超时或连接失败", ms);

            if (login is not null)
            {
                if (login.StatusCode is 403 or 451)
                    return new UnlockCheckItem("Claude", "blocked", loc, $"访问受限 (HTTP {login.StatusCode})", ms);
                if (login.Body.Contains("app-unavailable-in-region", StringComparison.OrdinalIgnoreCase) ||
                    login.Body.Contains("unavailable in your region", StringComparison.OrdinalIgnoreCase))
                    return new UnlockCheckItem("Claude", "blocked", loc, $"不支持地区 ({loc ?? "?"})", ms);
                if (login.StatusCode is >= 200 and < 400)
                    return new UnlockCheckItem("Claude", "unlocked", loc, loc is not null ? $"完整解锁 ({loc})" : "完整解锁", ms);
            }

            if (trace is not null && trace.StatusCode == 200 && loc is not null)
                return new UnlockCheckItem("Claude", "unlocked", loc, $"可用 ({loc})", ms);

            return new UnlockCheckItem("Claude", "unknown", loc, $"状态未知 (HTTP {login?.StatusCode ?? trace?.StatusCode ?? 0})", ms);
        }
        catch (Exception ex)
        {
            return new UnlockCheckItem("Claude", "unknown", null, $"检测异常：{ex.Message}", 0);
        }
    }

    private async Task<UnlockCheckItem> CheckNetflixAsync(ProxyEndpoint proxy, CancellationToken ct)
    {
        try
        {
            var timeout = TimeSpan.FromSeconds(10);
            var nonOrig = await SafeGetAsync(proxy, "www.netflix.com", "/title/81280792", timeout, BrowserHeaders, ct);
            if (nonOrig is null)
                return new UnlockCheckItem("Netflix", "unknown", null, "超时或连接失败", 0);

            var region = ParseNetflixRegion(nonOrig.Body);
            var ms = Math.Round(nonOrig.ElapsedMs, 0);

            if (nonOrig.StatusCode == 200)
                return new UnlockCheckItem("Netflix", "unlocked", region, region is not null ? $"完整解锁 ({region})" : "完整解锁", ms);

            if (nonOrig.StatusCode is 404 or 403)
            {
                var orig = await SafeGetAsync(proxy, "www.netflix.com", "/title/80018499", timeout, BrowserHeaders, ct);
                if (orig is not null)
                {
                    region ??= ParseNetflixRegion(orig.Body);
                    ms = Math.Round(orig.ElapsedMs, 0);
                    if (orig.StatusCode == 200)
                        return new UnlockCheckItem("Netflix", "originals_only", region, region is not null ? $"仅自制剧 ({region})" : "仅自制剧", ms);
                    if (orig.StatusCode == 403)
                        return new UnlockCheckItem("Netflix", "blocked", region, "访问被拦截 (403)", ms);
                }
                return new UnlockCheckItem("Netflix", "blocked", region, $"未解锁 (HTTP {nonOrig.StatusCode})", ms);
            }

            if (nonOrig.StatusCode is >= 300 and < 400)
                return new UnlockCheckItem("Netflix", "originals_only", region, region is not null ? $"可能仅自制剧 ({region})" : "重定向（可能仅自制剧）", ms);

            return new UnlockCheckItem("Netflix", "unknown", region, $"状态未知 (HTTP {nonOrig.StatusCode})", ms);
        }
        catch (Exception ex)
        {
            return new UnlockCheckItem("Netflix", "unknown", null, $"检测异常：{ex.Message}", 0);
        }
    }

    private async Task<UnlockCheckItem> CheckTikTokAsync(ProxyEndpoint proxy, CancellationToken ct)
    {
        try
        {
            var resp = await SafeGetAsync(proxy, "www.tiktok.com", "/", TimeSpan.FromSeconds(10), BrowserHeaders, ct);
            if (resp is null)
                return new UnlockCheckItem("TikTok", "unknown", null, "超时或连接失败", 0);

            var ms = Math.Round(resp.ElapsedMs, 0);
            var regionMatch = TikTokRegionRegex().Match(resp.Body);
            var region = regionMatch.Success ? regionMatch.Groups[1].Value.ToUpperInvariant() : null;

            if (resp.StatusCode == 403 || (region is "CN" or "HK"))
                return new UnlockCheckItem("TikTok", "blocked", region, region is not null ? $"地区受限 ({region})" : "访问被拦截 (403)", ms);

            if (region is not null)
                return new UnlockCheckItem("TikTok", "unlocked", region, $"解锁 ({region})", ms);

            if (resp.StatusCode == 200)
                return new UnlockCheckItem("TikTok", "unlocked", null, "可访问（未返回地区码）", ms);

            return new UnlockCheckItem("TikTok", "unknown", null, $"状态未知 (HTTP {resp.StatusCode})", ms);
        }
        catch (Exception ex)
        {
            return new UnlockCheckItem("TikTok", "unknown", null, $"检测异常：{ex.Message}", 0);
        }
    }

    private async Task<UnlockCheckItem> CheckYouTubeAsync(ProxyEndpoint proxy, CancellationToken ct)
    {
        try
        {
            var resp = await SafeGetAsync(proxy, "www.youtube.com", "/premium", TimeSpan.FromSeconds(10), BrowserHeaders, ct);
            if (resp is null)
                return new UnlockCheckItem("YouTube", "unknown", null, "超时或连接失败", 0);

            var ms = Math.Round(resp.ElapsedMs, 0);
            var regionMatch = YouTubeCountryRegex().Match(resp.Body);
            var region = regionMatch.Success ? regionMatch.Groups[1].Value.ToUpperInvariant() : null;

            if (resp.Body.Contains("YouTube Premium is not available", StringComparison.OrdinalIgnoreCase))
                return new UnlockCheckItem("YouTube", "blocked", region, region is not null ? $"Premium 不可用 ({region})" : "Premium 不可用", ms);

            if (resp.StatusCode == 200)
                return new UnlockCheckItem("YouTube", "unlocked", region, region is not null ? $"Premium 可用 ({region})" : "Premium 可用", ms);

            return new UnlockCheckItem("YouTube", "unknown", region, $"状态未知 (HTTP {resp.StatusCode})", ms);
        }
        catch (Exception ex)
        {
            return new UnlockCheckItem("YouTube", "unknown", null, $"检测异常：{ex.Message}", 0);
        }
    }

    private async Task<UnlockCheckItem> CheckCloudflareAsync(ProxyEndpoint proxy, CancellationToken ct)
    {
        try
        {
            var resp = await SafeGetAsync(proxy, "www.cloudflare.com", "/cdn-cgi/trace", TimeSpan.FromSeconds(10), null, ct);
            if (resp is null || resp.StatusCode != 200)
                return new UnlockCheckItem("Cloudflare", "unknown", null, "超时或连接失败", 0);

            var loc = ParseTraceField(resp.Body, "loc");
            var colo = ParseTraceField(resp.Body, "colo");
            var ip = ParseTraceField(resp.Body, "ip");
            var ms = Math.Round(resp.ElapsedMs, 0);

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(loc)) parts.Add(loc);
            if (!string.IsNullOrEmpty(colo)) parts.Add(colo);
            if (parts.Count == 0 && !string.IsNullOrEmpty(ip)) parts.Add(ip);

            return new UnlockCheckItem("Cloudflare", "unlocked", loc, parts.Count > 0 ? string.Join(" · ", parts) : "可达", ms);
        }
        catch (Exception ex)
        {
            return new UnlockCheckItem("Cloudflare", "unknown", null, $"检测异常：{ex.Message}", 0);
        }
    }

    private async Task<ProxyProbeResponse?> SafeGetAsync(
        ProxyEndpoint proxy,
        string host,
        string path,
        TimeSpan timeout,
        Dictionary<string, string>? headers,
        CancellationToken ct)
    {
        try
        {
            return await _probe.HttpsGetViaProxyAsync(proxy, host, path, timeout, headers, ct);
        }
        catch
        {
            return null;
        }
    }

    internal static string? ParseTraceField(string body, string key)
    {
        if (string.IsNullOrEmpty(body)) return null;
        var prefix = key + "=";
        foreach (var rawLine in body.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var val = line[prefix.Length..].Trim();
                return string.IsNullOrEmpty(val) ? null : val;
            }
        }
        return null;
    }

    private static string? ParseNetflixRegion(string body)
    {
        if (string.IsNullOrEmpty(body)) return null;
        var m = NetflixCountryRegex().Match(body);
        if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
        var m2 = NetflixLocaleRegex().Match(body);
        if (m2.Success) return m2.Groups[1].Value.ToUpperInvariant();
        return null;
    }

    [GeneratedRegex(@"""country""\s*:\s*""([A-Za-z]{2})""", RegexOptions.IgnoreCase)]
    private static partial Regex NetflixCountryRegex();

    [GeneratedRegex(@"x-originating-url.*?/([a-z]{2})(?:-[a-z]{2})?/", RegexOptions.IgnoreCase)]
    private static partial Regex NetflixLocaleRegex();

    [GeneratedRegex(@"""region""\s*:\s*""([A-Za-z]{2})""", RegexOptions.IgnoreCase)]
    private static partial Regex TikTokRegionRegex();

    [GeneratedRegex(@"""(?:countryCode|GL)""\s*:\s*""([A-Za-z]{2})""", RegexOptions.IgnoreCase)]
    private static partial Regex YouTubeCountryRegex();
}
