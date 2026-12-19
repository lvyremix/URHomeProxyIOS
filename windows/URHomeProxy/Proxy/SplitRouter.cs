using System.Net;

namespace URHomeProxy.Proxy;

public enum RouteAction
{
    Proxy,
    Direct
}

public sealed class SplitRouter
{
    private static readonly string[] BuiltinDirectSuffixes =
    [
        "local", "localhost", "lan", "home.arpa", "internal", "cn",
        "baidu.com", "qq.com", "weixin.qq.com", "wechat.com",
        "taobao.com", "tmall.com", "alipay.com", "alicdn.com", "aliyun.com",
        "jd.com", "360buyimg.com", "pinduoduo.com",
        "bilibili.com", "bilivideo.com", "hdslb.com",
        "douyin.com", "toutiao.com", "bytedance.com",
        "163.com", "126.com", "netease.com", "sina.com.cn", "weibo.com",
        "zhihu.com", "xiaohongshu.com", "meituan.com", "dianping.com",
        "mi.com", "xiaomi.com", "huawei.com", "dingtalk.com", "feishu.cn",
        "wps.cn", "ctrip.com", "12306.cn",
        // Always keep URnetwork control plane direct so we don't loop!
        "bringyour.com", "ur.io"
    ];

    private volatile string _mode = "smart"; // "smart" | "global"
    private volatile string[] _customBypass = [];

    public string Mode => _mode;

    public void Configure(string mode, IEnumerable<string>? customBypassDomains = null)
    {
        _mode = string.Equals(mode, "global", StringComparison.OrdinalIgnoreCase) ? "global" : "smart";
        if (customBypassDomains is not null)
        {
            _customBypass = customBypassDomains
                .Select(d => d.Trim().TrimStart('.').ToLowerInvariant())
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct()
                .ToArray();
        }
    }

    public RouteAction Decide(string host)
    {
        var normalized = NormalizeHost(host);
        if (string.IsNullOrEmpty(normalized)) return RouteAction.Direct;

        // Always keep loopback, private LAN IPs, and URnetwork API direct
        if (normalized is "localhost" || normalized.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return RouteAction.Direct;

        if (MatchesSuffix(normalized, "bringyour.com") || MatchesSuffix(normalized, "ur.io"))
            return RouteAction.Direct;

        if (IPAddress.TryParse(normalized, out var ip))
        {
            if (IsPrivateOrLoopback(ip)) return RouteAction.Direct;
            return RouteAction.Proxy;
        }

        // Custom bypass rules apply in both modes
        foreach (var domain in _customBypass)
        {
            if (MatchesSuffix(normalized, domain))
                return RouteAction.Direct;
        }

        if (_mode == "global")
            return RouteAction.Proxy;

        // Smart bypass mode: China domains & LAN suffixes direct, everything else via locked residential IP
        foreach (var suffix in BuiltinDirectSuffixes)
        {
            if (MatchesSuffix(normalized, suffix))
                return RouteAction.Direct;
        }

        return RouteAction.Proxy;
    }

    public static bool IsPrivateOrLoopback(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;

        var bytes = ip.GetAddressBytes();
        if (bytes.Length == 4)
        {
            return bytes[0] == 10 ||
                   bytes[0] == 127 ||
                   bytes[0] == 0 ||
                   (bytes[0] == 169 && bytes[1] == 254) ||
                   (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127); // CGNAT / Tailscale
        }
        if (bytes.Length == 16)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
            if ((bytes[0] & 0xFE) == 0xFC) return true; // fc00::/7 ULA
        }
        return false;
    }

    private static bool MatchesSuffix(string host, string suffix) =>
        host.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeHost(string host) =>
        (host ?? "").Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
}
