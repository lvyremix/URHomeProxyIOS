using System.Text;
using System.Text.Json;

namespace URHomeProxy.Core;

public sealed class WebhookNotifier(HttpClient? http = null)
{
    private readonly HttpClient _http = http ?? new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    public async Task<(bool Ok, string Detail)> SendAsync(
        string? webhookUrl,
        string title,
        string body,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl))
            return (false, "未配置 Webhook 地址");

        var trimmed = webhookUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return (false, "Webhook 地址必须是有效的 http(s):// URL");
        }

        try
        {
            var (targetUrl, jsonBody) = BuildPayload(trimmed, title, body);
            using var req = new HttpRequestMessage(HttpMethod.Post, targetUrl)
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            };
            using var resp = await _http.SendAsync(req, ct);
            var code = (int)resp.StatusCode;
            if (resp.IsSuccessStatusCode)
                return (true, $"推送成功 (HTTP {code})");

            var respText = await resp.Content.ReadAsStringAsync(ct);
            var snippet = respText.Length > 120 ? respText[..120] : respText;
            return (false, $"推送失败 (HTTP {code}){(string.IsNullOrWhiteSpace(snippet) ? "" : $": {snippet}")}");
        }
        catch (Exception ex)
        {
            return (false, $"推送异常：{ex.Message}");
        }
    }

    public static (string Url, string JsonBody) BuildPayload(string webhookUrl, string title, string body)
    {
        var lower = webhookUrl.ToLowerInvariant();

        // Discord
        if (lower.Contains("discord.com/api/webhooks/", StringComparison.Ordinal) ||
            lower.Contains("discordapp.com/api/webhooks/", StringComparison.Ordinal))
        {
            return (webhookUrl, JsonSerializer.Serialize(new
            {
                content = $"**{title}**\n{body}"
            }));
        }

        // Telegram Bot API (e.g. https://api.telegram.org/bot<token>/sendMessage?chat_id=<id>)
        if (lower.Contains("api.telegram.org/bot", StringComparison.Ordinal))
        {
            var uri = new Uri(webhookUrl);
            var chatId = ExtractQueryParam(uri.Query, "chat_id");
            var cleanUrl = uri.GetLeftPart(UriPartial.Path);
            if (!string.IsNullOrEmpty(chatId))
            {
                return (cleanUrl, JsonSerializer.Serialize(new
                {
                    chat_id = chatId,
                    text = $"{title}\n{body}"
                }));
            }
            return (webhookUrl, JsonSerializer.Serialize(new
            {
                text = $"{title}\n{body}"
            }));
        }

        // DingTalk
        if (lower.Contains("oapi.dingtalk.com/robot/send", StringComparison.Ordinal))
        {
            return (webhookUrl, JsonSerializer.Serialize(new
            {
                msgtype = "text",
                text = new { content = $"[URHomeProxy] {title}\n{body}" }
            }));
        }

        // Feishu / Lark
        if (lower.Contains("open.feishu.cn/open-apis/bot/", StringComparison.Ordinal) ||
            lower.Contains("open.larksuite.com/open-apis/bot/", StringComparison.Ordinal))
        {
            return (webhookUrl, JsonSerializer.Serialize(new
            {
                msgtype = "text",
                content = new { text = $"[URHomeProxy] {title}\n{body}" }
            }));
        }

        // WeCom (企业微信)
        if (lower.Contains("qyapi.weixin.qq.com/cgi-bin/webhook/send", StringComparison.Ordinal))
        {
            return (webhookUrl, JsonSerializer.Serialize(new
            {
                msgtype = "text",
                text = new { content = $"[URHomeProxy] {title}\n{body}" }
            }));
        }

        // Bark (iOS)
        if (lower.Contains("api.day.app", StringComparison.Ordinal))
        {
            return (webhookUrl, JsonSerializer.Serialize(new
            {
                title,
                body,
                group = "URHomeProxy"
            }));
        }

        // Generic JSON Webhook
        return (webhookUrl, JsonSerializer.Serialize(new
        {
            app = "URHomeProxy",
            title,
            message = body,
            timestamp = DateTimeOffset.UtcNow.ToString("O")
        }));
    }

    private static string? ExtractQueryParam(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return null;
        var q = query.TrimStart('?');
        foreach (var pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0) continue;
            var k = Uri.UnescapeDataString(pair[..idx]);
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(pair[(idx + 1)..]);
        }
        return null;
    }
}
