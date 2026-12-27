using System.Text;
using System.Text.Json;
using URHomeProxy.Models;

namespace URHomeProxy.Core;

public static class ProxyExporters
{
    public static string BuildNodeName(LockedResidentialResult r)
    {
        var ispClean = new string((r.Isp ?? "Home")
            .Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_')
            .Take(16)
            .ToArray());
        if (string.IsNullOrEmpty(ispClean)) ispClean = "Home";
        var native = r.IsNative == true ? "原生家宽" : "家宽";
        return $"UR-{r.CountryCode}-{native}-{ispClean}-{r.Ip}";
    }

    public static string BuildAsciiNodeName(LockedResidentialResult r)
    {
        var ispClean = new string((r.Isp ?? "Home")
            .Where(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-')
            .Take(12)
            .ToArray());
        if (string.IsNullOrEmpty(ispClean)) ispClean = "Home";
        return $"UR-{r.CountryCode}-{ispClean}-{r.Ip}";
    }

    public static string ToUrlSafeBase64NoPad(string text)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    public static string FormatPlain(LockedResidentialResult r) =>
        $"{r.Proxy.ProxyHost}:{r.Proxy.HttpProxyPort}:{r.Proxy.AuthToken}:x";

    public static string FormatHttpUrl(LockedResidentialResult r) =>
        $"http://{Uri.EscapeDataString(r.Proxy.AuthToken)}:x@{r.Proxy.ProxyHost}:{r.Proxy.HttpProxyPort}";

    public static string FormatHttpsUrl(LockedResidentialResult r) =>
        $"https://{Uri.EscapeDataString(r.Proxy.AuthToken)}:x@{r.Proxy.Address().Authority}";

    public static string FormatCurl(LockedResidentialResult r) =>
        $"curl -x {FormatHttpsUrl(r)} https://my.ippure.com/v1/info";

    /// <summary>
    /// Clean Shadowrocket node URI for QR scan and clipboard import.
    /// Uses URL-safe Base64 without padding so '/', '+', and '=' never truncate URL parsing.
    /// </summary>
    public static string FormatShadowrocketNodeUri(LockedResidentialResult r)
    {
        var raw = $"{r.Proxy.AuthToken}:x@{r.Proxy.Address().Host}:{r.Proxy.Address().Port}";
        var b64 = ToUrlSafeBase64NoPad(raw);
        var remark = Uri.EscapeDataString(BuildAsciiNodeName(r));
        return $"https://{b64}?remarks={remark}";
    }

    /// <summary>
    /// One-tap Shadowrocket (iOS 小火箭) deep link for Safari/app launch.
    /// </summary>
    public static string FormatShadowrocketDeepLink(LockedResidentialResult r) =>
        $"shadowrocket://add/{FormatShadowrocketNodeUri(r)}";

    /// <summary>
    /// Shadowrocket subscription QR/import URI.
    /// </summary>
    public static string FormatShadowrocketSubQr(string subUrl) =>
        $"sub://{ToUrlSafeBase64NoPad(subUrl)}?remarks=URHomeProxy";

    /// <summary>
    /// Standard HTTPS URI line (Shadowrocket / v2rayN / Nekobox subscription line)
    /// </summary>
    public static string FormatUriLine(LockedResidentialResult r)
    {
        var remark = Uri.EscapeDataString(BuildNodeName(r));
        return $"{FormatHttpsUrl(r)}#{remark}";
    }

    public static string BuildBase64Subscription(LockedResidentialResult r) =>
        BuildBase64Subscription([r]);

    public static string BuildBase64Subscription(IReadOnlyList<LockedResidentialResult> nodes)
    {
        var lines = nodes.Select(FormatShadowrocketNodeUri);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
    }

    /// <summary>
    /// Clash / Mihomo / FlClash / Stash YAML config (HTTPS proxy).
    /// </summary>
    public static string BuildClashYaml(LockedResidentialResult r) =>
        BuildClashYaml([r]);

    public static string BuildClashYaml(IReadOnlyList<LockedResidentialResult> nodes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# URHomeProxy v1.2.0 家宽锁定导出（内含代理鉴权 Token，请勿外传）");
        sb.AppendLine("mixed-port: 7890");
        sb.AppendLine("allow-lan: false");
        sb.AppendLine("mode: rule");
        sb.AppendLine("log-level: info");
        sb.AppendLine("proxies:");

        var names = new List<string>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < nodes.Count; i++)
        {
            var r = nodes[i];
            var baseName = BuildNodeName(r);
            var name = usedNames.Add(baseName) ? baseName : $"{baseName}-{i + 1}";
            names.Add(name);
            sb.AppendLine($"  - name: \"{name}\"");
            sb.AppendLine("    type: http");
            sb.AppendLine($"    server: {r.Proxy.Address().Host}");
            sb.AppendLine($"    port: {r.Proxy.Address().Port}");
            sb.AppendLine($"    username: \"{r.Proxy.AuthToken}\"");
            sb.AppendLine("    password: \"x\"");
            sb.AppendLine("    tls: true");
        }

        sb.AppendLine("proxy-groups:");
        sb.AppendLine("  - name: \"UR-家宽手动选择\"");
        sb.AppendLine("    type: select");
        sb.AppendLine("    proxies:");
        if (names.Count > 1)
            sb.AppendLine("      - \"UR-家宽自动优选\"");
        foreach (var n in names)
            sb.AppendLine($"      - \"{n}\"");
        sb.AppendLine("      - DIRECT");

        if (names.Count > 1)
        {
            sb.AppendLine("  - name: \"UR-家宽自动优选\"");
            sb.AppendLine("    type: url-test");
            sb.AppendLine("    url: https://www.gstatic.com/generate_204");
            sb.AppendLine("    interval: 300");
            sb.AppendLine("    proxies:");
            foreach (var n in names)
                sb.AppendLine($"      - \"{n}\"");
        }

        sb.AppendLine("rules:");
        sb.AppendLine("  - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve");
        sb.AppendLine("  - IP-CIDR,10.0.0.0/8,DIRECT,no-resolve");
        sb.AppendLine("  - IP-CIDR,172.16.0.0/12,DIRECT,no-resolve");
        sb.AppendLine("  - IP-CIDR,192.168.0.0/16,DIRECT,no-resolve");
        sb.AppendLine("  - DOMAIN-SUFFIX,local,DIRECT");
        sb.AppendLine("  - MATCH,UR-家宽手动选择");
        return sb.ToString();
    }

    public static string FormatSurgeLine(LockedResidentialResult r) =>
        $"{BuildNodeName(r)} = https, {r.Proxy.Address().Host}, {r.Proxy.Address().Port}, username={r.Proxy.AuthToken}, password=x";

    public static string BuildSurgeConf(LockedResidentialResult r) =>
        BuildSurgeConf([r]);

    public static string BuildSurgeConf(IReadOnlyList<LockedResidentialResult> nodes)
    {
        var proxyLines = nodes.Select(FormatSurgeLine);
        var names = nodes.Select(BuildNodeName).ToList();
        return $"""
            [General]
            loglevel = notify
            skip-proxy = 127.0.0.1, 192.168.0.0/16, 10.0.0.0/8, 172.16.0.0/12, localhost, *.local

            [Proxy]
            {string.Join("\n", proxyLines)}

            [Proxy Group]
            UR-家宽锁定 = select, {string.Join(", ", names)}, DIRECT

            [Rule]
            FINAL,UR-家宽锁定
            """;
    }

    public static string FormatLoonLine(LockedResidentialResult r) =>
        $"{BuildNodeName(r)} = https, {r.Proxy.Address().Host}, {r.Proxy.Address().Port}, {r.Proxy.AuthToken}, \"x\"";

    public static string FormatQuantumultXLine(LockedResidentialResult r) =>
        $"http={r.Proxy.Address().Host}:{r.Proxy.Address().Port}, username={r.Proxy.AuthToken}, password=x, over-tls=true, tls-verification=true, tag={BuildNodeName(r)}";

    public static string BuildSingBoxJson(LockedResidentialResult r) =>
        BuildSingBoxJson([r]);

    public static string BuildSingBoxJson(IReadOnlyList<LockedResidentialResult> nodes)
    {
        var outbounds = new List<object>();
        foreach (var r in nodes)
        {
            outbounds.Add(new
            {
                type = "http",
                tag = BuildNodeName(r),
                server = r.Proxy.Address().Host,
                server_port = r.Proxy.Address().Port,
                username = r.Proxy.AuthToken,
                password = "x",
                tls = new { enabled = true, server_name = r.Proxy.Address().IdnHost }
            });
        }
        outbounds.Add(new { type = "direct", tag = "direct" });
        return JsonSerializer.Serialize(new { outbounds }, new JsonSerializerOptions { WriteIndented = true });
    }

    public static string BuildPacScript(string lanHost, int proxyPort, bool smartBypass)
    {
        if (!smartBypass)
        {
            return $$"""
                function FindProxyForURL(url, host) {
                  if (isPlainHostName(host) || shExpMatch(host, "*.local") ||
                      isInNet(host, "127.0.0.0", "255.0.0.0") ||
                      isInNet(host, "10.0.0.0", "255.0.0.0") ||
                      isInNet(host, "172.16.0.0", "255.240.0.0") ||
                      isInNet(host, "192.168.0.0", "255.255.0.0")) {
                    return "DIRECT";
                  }
                  return "PROXY {{lanHost}}:{{proxyPort}}; DIRECT";
                }
                """;
        }

        return $$"""
            function FindProxyForURL(url, host) {
              if (isPlainHostName(host) || shExpMatch(host, "*.local") || shExpMatch(host, "*.cn") ||
                  dnsDomainIs(host, "baidu.com") || dnsDomainIs(host, "qq.com") ||
                  dnsDomainIs(host, "weixin.qq.com") || dnsDomainIs(host, "alipay.com") ||
                  dnsDomainIs(host, "taobao.com") || dnsDomainIs(host, "jd.com") ||
                  dnsDomainIs(host, "bilibili.com") || dnsDomainIs(host, "zhihu.com") ||
                  dnsDomainIs(host, "douyin.com") || dnsDomainIs(host, "163.com") ||
                  isInNet(host, "127.0.0.0", "255.0.0.0") ||
                  isInNet(host, "10.0.0.0", "255.0.0.0") ||
                  isInNet(host, "172.16.0.0", "255.240.0.0") ||
                  isInNet(host, "192.168.0.0", "255.255.0.0")) {
                return "DIRECT";
              }
              return "PROXY {{lanHost}}:{{proxyPort}}; DIRECT";
            }
            """;
    }

    /// <summary>
    /// Apple iOS .mobileconfig profile that configures Global/Wi-Fi PAC proxy (no Mac required).
    /// Note: Global HTTP Proxy payload applies to supervised devices; for standard iPhones, Shadowrocket/Surge/Loon
    /// one-tap import or Wi-Fi Manual/Auto PAC URL works natively on iOS without supervision.
    /// </summary>
    public static string BuildAppleMobileConfig(string pacUrl, LockedResidentialResult r)
    {
        var profileUuid = Guid.NewGuid().ToString().ToUpperInvariant();
        var payloadUuid = Guid.NewGuid().ToString().ToUpperInvariant();
        var safePac = System.Security.SecurityElement.Escape(pacUrl) ?? pacUrl;
        var title = System.Security.SecurityElement.Escape($"URHomeProxy {r.CountryName}家宽 ({r.Ip})") ?? "URHomeProxy";

        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>PayloadContent</key>
                <array>
                    <dict>
                        <key>PayloadDescription</key>
                        <string>URHomeProxy 自动家宽代理配置（{title}）</string>
                        <key>PayloadDisplayName</key>
                        <string>{title}</string>
                        <key>PayloadIdentifier</key>
                        <string>com.urhomeproxy.proxy.{payloadUuid}</string>
                        <key>PayloadType</key>
                        <string>com.apple.proxy.http.global</string>
                        <key>PayloadUUID</key>
                        <string>{payloadUuid}</string>
                        <key>PayloadVersion</key>
                        <integer>1</integer>
                        <key>ProxyCaptiveLoginAllowed</key>
                        <true/>
                        <key>ProxyPACFallbackAllowed</key>
                        <true/>
                        <key>ProxyPACURL</key>
                        <string>{safePac}</string>
                        <key>ProxyType</key>
                        <string>Auto</string>
                    </dict>
                </array>
                <key>PayloadDescription</key>
                <string>URHomeProxy 锁定家宽代理描述文件（仅受监管设备支持全局描述文件；普通 iPhone 推荐使用小火箭/Surge/Loon 一键导入或在 Wi-Fi 设置中填入 PAC 地址）</string>
                <key>PayloadDisplayName</key>
                <string>{title}</string>
                <key>PayloadIdentifier</key>
                <string>com.urhomeproxy.profile.{profileUuid}</string>
                <key>PayloadOrganization</key>
                <string>URHomeProxy</string>
                <key>PayloadRemovalDisallowed</key>
                <false/>
                <key>PayloadType</key>
                <string>Configuration</string>
                <key>PayloadUUID</key>
                <string>{profileUuid}</string>
                <key>PayloadVersion</key>
                <integer>1</integer>
            </dict>
            </plist>
            """;
    }

    public static Dictionary<string, string> BuildAllExports(
        LockedResidentialResult r,
        string? lanHost = null,
        int proxyPort = 18790,
        string? subBase = null)
    {
        var srUri = FormatShadowrocketNodeUri(r);
        var srLink = FormatShadowrocketDeepLink(r);
        var clashSubUrl = string.IsNullOrWhiteSpace(subBase) ? "" : $"{subBase}/clash.yaml";
        var srSubUrl = string.IsNullOrWhiteSpace(subBase) ? "" : $"{subBase}/shadowrocket.txt";
        var surgeSubUrl = string.IsNullOrWhiteSpace(subBase) ? "" : $"{subBase}/surge.conf";
        var loonSubUrl = string.IsNullOrWhiteSpace(subBase) ? "" : $"{subBase}/loon.conf";
        var qxSubUrl = string.IsNullOrWhiteSpace(subBase) ? "" : $"{subBase}/qx.conf";
        var pacUrl = string.IsNullOrWhiteSpace(subBase) ? "" : $"{subBase}/proxy.pac";

        var dict = new Dictionary<string, string>
        {
            ["node_name"] = BuildNodeName(r),
            ["ascii_node_name"] = BuildAsciiNodeName(r),
            ["https_url"] = FormatHttpsUrl(r),
            ["http_url"] = r.Proxy.HttpProxyPort > 0 ? FormatHttpUrl(r) : "",
            ["plain"] = r.Proxy.HttpProxyPort > 0 ? FormatPlain(r) : "",
            ["uri"] = FormatUriLine(r),
            ["shadowrocket_uri"] = srUri,
            ["shadowrocket_deeplink"] = srLink,
            ["clash_yaml"] = BuildClashYaml(r),
            ["surge_line"] = FormatSurgeLine(r),
            ["loon_line"] = FormatLoonLine(r),
            ["qx_line"] = FormatQuantumultXLine(r),
            ["singbox_json"] = BuildSingBoxJson(r),
            ["curl"] = FormatCurl(r),
            ["lan_http_proxy"] = string.IsNullOrEmpty(lanHost) ? $"127.0.0.1:{proxyPort}" : $"{lanHost}:{proxyPort}",
            ["pac_url"] = pacUrl,
        };

        if (!string.IsNullOrEmpty(srSubUrl))
        {
            dict["shadowrocket_sub_url"] = srSubUrl;
            dict["shadowrocket_sub_qr"] = FormatShadowrocketSubQr(srSubUrl);
            dict["shadowrocket_sub_deeplink"] = $"shadowrocket://add/{FormatShadowrocketSubQr(srSubUrl)}";
        }
        if (!string.IsNullOrEmpty(clashSubUrl))
        {
            dict["clash_sub_url"] = clashSubUrl;
            dict["stash_deeplink"] = $"stash://install-config?url={Uri.EscapeDataString(clashSubUrl)}";
            dict["clash_deeplink"] = $"clash://install-config?url={Uri.EscapeDataString(clashSubUrl)}";
        }
        if (!string.IsNullOrEmpty(surgeSubUrl))
            dict["surge_deeplink"] = $"surge:///install-config?url={Uri.EscapeDataString(surgeSubUrl)}";
        if (!string.IsNullOrEmpty(loonSubUrl))
            dict["loon_deeplink"] = $"loon://import?nodelist={Uri.EscapeDataString(loonSubUrl)}";
        if (!string.IsNullOrEmpty(qxSubUrl))
        {
            var qxPayload = JsonSerializer.Serialize(new
            {
                server_remote = new[] { $"{qxSubUrl}, tag=URHomeProxy, enabled=true" }
            });
            dict["qx_deeplink"] = $"quantumult-x:///add-resource?remote-resource={Uri.EscapeDataString(qxPayload)}";
        }

        return dict;
    }
}
