using System;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LiveRecorder.NET.Plugins.OneTime
{
    public sealed class ZaikoPageExtraction
    {
        public bool LooksUnauthorized { get; set; }
        public bool LooksNoTicket { get; set; }
        public string? StreamId { get; set; }
        public string? Title { get; set; }
        public string? RawStatus { get; set; }
        public string? StreamMetaEndpoint { get; set; }
        public string? DirectM3u8Url { get; set; }
        public string? AccessToken { get; set; }
        public bool IsDrm { get; set; }
    }

    public sealed class ZaikoMetaApiExtraction
    {
        public string? RawStatus { get; set; }
        public string? PlaylistUrl { get; set; }
        public bool IsDrm { get; set; }
        public DateTimeOffset? TokenExpiresAt { get; set; }
    }

    /// <summary>
    /// Zaiko 观看页 HTML 与流元数据 JSON 策略链解析器。
    /// 支持解析 Vue 组件属性（stream-page / stream-player / stream-meta / initial_event_info）、内嵌 JSON 及 JWT exp 过期时间。
    /// </summary>
    public static class ZaikoMetadataExtractor
    {
        private static readonly Regex StreamIdFromUrlRegex = new(
            @"/event/\d+/stream/(?<streamId>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex VueAttrRegex = new(
            @":?(?:stream-meta|initial_event_info|initial-event-info|stream-data|stream_access|stream-access|event-info)\s*=\s*(?:""(?<val>[^""]+)""|'(?<val>[^']+)')",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex EndpointAttrRegex = new(
            @"(?:data-endpoint|stream-meta-url|stream_meta_url|stream-access-url|stream_access_url|endpoint)\s*[:=]\s*[""'](?<url>https?:\\?/\\?/[^""'\s<>]+|\/[^""'\s<>]+)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex M3u8Regex = new(
            @"https?:\\?/\\?/[^""'\s<>]+\.m3u8(?:[^""'\s<>]*)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex TitleRegex = new(
            @"<title>(?<t>[^<]+)</title>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ExpParamRegex = new(
            @"(?:[?&~]|%7E)(?:exp|Expires|expires)=(?<ts>\d{10})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex JwtRegex = new(
            @"(?<jwt>eyJ[A-Za-z0-9_\-]+\.eyJ[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+)",
            RegexOptions.Compiled);

        public static ZaikoPageExtraction ExtractFromHtml(string html, Uri finalUri)
        {
            var result = new ZaikoPageExtraction();

            var streamIdMatch = StreamIdFromUrlRegex.Match(finalUri.AbsolutePath);
            if (streamIdMatch.Success)
            {
                result.StreamId = streamIdMatch.Groups["streamId"].Value;
            }

            var titleMatch = TitleRegex.Match(html);
            if (titleMatch.Success)
            {
                result.Title = WebUtility.HtmlDecode(titleMatch.Groups["t"].Value).Trim();
            }

            // 1. 检测是否重定向至登录页或要求登录
            if (finalUri.AbsolutePath.Contains("/login", StringComparison.OrdinalIgnoreCase) ||
                finalUri.Host.Contains("accounts.zaiko", StringComparison.OrdinalIgnoreCase) ||
                (html.Contains("action=\"https://zaiko.io/login\"", StringComparison.OrdinalIgnoreCase) &&
                 !html.Contains("stream-player", StringComparison.OrdinalIgnoreCase)))
            {
                result.LooksUnauthorized = true;
                return result;
            }

            // 2. 策略 A：解析 Vue 组件属性中的 JSON 载荷
            foreach (Match match in VueAttrRegex.Matches(html))
            {
                var decoded = WebUtility.HtmlDecode(match.Groups["val"].Value).Trim();
                if (string.IsNullOrWhiteSpace(decoded))
                {
                    continue;
                }

                // 属性值本身可能直接是 URL（例如 stream-meta="https://..."）
                if (decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    decoded.StartsWith('/'))
                {
                    var resolved = ResolveUri(finalUri, decoded);
                    if (resolved.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
                    {
                        result.DirectM3u8Url ??= resolved;
                    }
                    else
                    {
                        result.StreamMetaEndpoint ??= resolved;
                    }
                    continue;
                }

                // 尝试按 JSON 解析
                TryInspectJsonString(decoded, finalUri, result);
            }

            // 3. 策略 B：在页面脚本/属性中查找 endpoint 或 stream-meta 地址
            if (string.IsNullOrWhiteSpace(result.StreamMetaEndpoint))
            {
                foreach (Match match in EndpointAttrRegex.Matches(html))
                {
                    var candidate = WebUtility.HtmlDecode(match.Groups["url"].Value.Replace("\\/", "/"));
                    if (candidate.Contains("stream", StringComparison.OrdinalIgnoreCase) ||
                        candidate.Contains("meta", StringComparison.OrdinalIgnoreCase) ||
                        candidate.Contains("access", StringComparison.OrdinalIgnoreCase) ||
                        candidate.Contains("playback", StringComparison.OrdinalIgnoreCase))
                    {
                        var resolved = ResolveUri(finalUri, candidate);
                        if (resolved.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
                        {
                            result.DirectM3u8Url ??= resolved;
                        }
                        else
                        {
                            result.StreamMetaEndpoint = resolved;
                            break;
                        }
                    }
                }
            }

            // 4. 策略 C：直接匹配页面中内嵌的 .m3u8 地址
            if (string.IsNullOrWhiteSpace(result.DirectM3u8Url))
            {
                foreach (Match match in M3u8Regex.Matches(html))
                {
                    var candidate = WebUtility.HtmlDecode(match.Value.Replace("\\/", "/"));
                    if (!candidate.Contains("example.com", StringComparison.OrdinalIgnoreCase))
                    {
                        result.DirectM3u8Url = candidate;
                        break;
                    }
                }
            }

            // 5. 若未提取到任何流节点或端点，判断是否属于无票权/售票页
            if (string.IsNullOrWhiteSpace(result.DirectM3u8Url) &&
                string.IsNullOrWhiteSpace(result.StreamMetaEndpoint) &&
                string.IsNullOrWhiteSpace(result.RawStatus))
            {
                if (html.Contains("purchase a ticket", StringComparison.OrdinalIgnoreCase) ||
                    html.Contains("チケットを購入", StringComparison.OrdinalIgnoreCase) ||
                    html.Contains("no-ticket", StringComparison.OrdinalIgnoreCase) ||
                    html.Contains("You do not have a ticket", StringComparison.OrdinalIgnoreCase))
                {
                    result.LooksNoTicket = true;
                }
            }

            return result;
        }

        public static ZaikoMetaApiExtraction ExtractFromMetaJson(string jsonText, Uri baseUri)
        {
            var result = new ZaikoMetaApiExtraction();
            try
            {
                var root = JsonNode.Parse(jsonText);
                if (root == null)
                {
                    return result;
                }

                WalkJsonForMeta(root, baseUri, result);
                if (!string.IsNullOrWhiteSpace(result.PlaylistUrl))
                {
                    result.TokenExpiresAt = TryExtractExpiration(result.PlaylistUrl);
                }
            }
            catch
            {
                // 忽略非法 JSON
            }

            return result;
        }

        public static DateTimeOffset? TryExtractExpiration(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }

            // 1. 先检查 URL 查询参数或 Akamai/CloudFront hdnts/Expires 时间戳
            var expMatch = ExpParamRegex.Match(url);
            if (expMatch.Success && long.TryParse(expMatch.Groups["ts"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixTs))
            {
                return DateTimeOffset.FromUnixTimeSeconds(unixTs);
            }

            // 2. 再尝试解析 URL 内嵌 JWT 的 exp 字段
            var jwtMatch = JwtRegex.Match(url);
            if (jwtMatch.Success)
            {
                var parts = jwtMatch.Groups["jwt"].Value.Split('.');
                if (parts.Length >= 2)
                {
                    try
                    {
                        var payload = parts[1].Replace('-', '+').Replace('_', '/');
                        switch (payload.Length % 4)
                        {
                            case 2: payload += "=="; break;
                            case 3: payload += "="; break;
                        }
                        var json = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
                        var node = JsonNode.Parse(json);
                        var exp = node?["exp"]?.GetValue<long>();
                        if (exp.HasValue && exp.Value > 1_600_000_000)
                        {
                            return DateTimeOffset.FromUnixTimeSeconds(exp.Value);
                        }
                    }
                    catch
                    {
                        // 忽略 JWT 解析失败
                    }
                }
            }

            return null;
        }

        private static void TryInspectJsonString(string jsonText, Uri baseUri, ZaikoPageExtraction target)
        {
            try
            {
                var node = JsonNode.Parse(jsonText);
                if (node == null)
                {
                    return;
                }

                WalkJsonForPage(node, baseUri, target);
            }
            catch
            {
                // 忽略非 JSON 属性
            }
        }

        private static void WalkJsonForPage(JsonNode node, Uri baseUri, ZaikoPageExtraction target)
        {
            if (node is JsonObject obj)
            {
                foreach (var kv in obj)
                {
                    if (kv.Value == null)
                    {
                        continue;
                    }

                    var key = kv.Key.ToLowerInvariant();
                    if (kv.Value is JsonValue val)
                    {
                        if (val.TryGetValue<string>(out var str) && !string.IsNullOrWhiteSpace(str))
                        {
                            if ((key is "status" or "stream_status" or "event_status" or "state") && string.IsNullOrWhiteSpace(target.RawStatus))
                            {
                                target.RawStatus = str.Trim();
                            }
                            else if (key is "endpoint" or "stream_meta" or "stream_meta_url" or "meta_url" or "stream_access_url")
                            {
                                var resolved = ResolveUri(baseUri, str);
                                if (resolved.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
                                {
                                    target.DirectM3u8Url ??= resolved;
                                }
                                else
                                {
                                    target.StreamMetaEndpoint ??= resolved;
                                }
                            }
                            else if ((key is "stream_url" or "hls_url" or "playback_url" or "url" or "src") &&
                                     str.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
                            {
                                target.DirectM3u8Url ??= ResolveUri(baseUri, str);
                            }
                            else if (key is "access_token" or "token" && string.IsNullOrWhiteSpace(target.AccessToken))
                            {
                                target.AccessToken = str;
                            }
                            else if (key is "title" or "event_name" or "name" && string.IsNullOrWhiteSpace(target.Title))
                            {
                                target.Title = str;
                            }
                        }
                        else if (val.TryGetValue<bool>(out var boolVal))
                        {
                            if ((key.Contains("drm") || key == "is_drm") && boolVal)
                            {
                                target.IsDrm = true;
                            }
                        }
                    }
                    else
                    {
                        WalkJsonForPage(kv.Value, baseUri, target);
                    }
                }
            }
            else if (node is JsonArray arr)
            {
                foreach (var item in arr)
                {
                    if (item != null)
                    {
                        WalkJsonForPage(item, baseUri, target);
                    }
                }
            }
        }

        private static void WalkJsonForMeta(JsonNode node, Uri baseUri, ZaikoMetaApiExtraction target)
        {
            if (node is JsonObject obj)
            {
                foreach (var kv in obj)
                {
                    if (kv.Value == null)
                    {
                        continue;
                    }

                    var key = kv.Key.ToLowerInvariant();
                    if (kv.Value is JsonValue val)
                    {
                        if (val.TryGetValue<string>(out var str) && !string.IsNullOrWhiteSpace(str))
                        {
                            if ((key is "status" or "stream_status" or "state") && string.IsNullOrWhiteSpace(target.RawStatus))
                            {
                                target.RawStatus = str.Trim();
                            }
                            else if (str.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) &&
                                     string.IsNullOrWhiteSpace(target.PlaylistUrl))
                            {
                                target.PlaylistUrl = ResolveUri(baseUri, str);
                            }
                            else if (key is "endpoint" or "url" or "stream_url" or "hls" or "video_url" &&
                                     string.IsNullOrWhiteSpace(target.PlaylistUrl) &&
                                     str.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                            {
                                target.PlaylistUrl = str;
                            }
                        }
                        else if (val.TryGetValue<bool>(out var boolVal))
                        {
                            if ((key.Contains("drm") || key == "is_drm") && boolVal)
                            {
                                target.IsDrm = true;
                            }
                        }
                    }
                    else
                    {
                        WalkJsonForMeta(kv.Value, baseUri, target);
                    }
                }
            }
            else if (node is JsonArray arr)
            {
                foreach (var item in arr)
                {
                    if (item != null)
                    {
                        WalkJsonForMeta(item, baseUri, target);
                    }
                }
            }
        }

        private static string ResolveUri(Uri baseUri, string relativeOrAbsolute)
        {
            var cleaned = relativeOrAbsolute.Replace("\\/", "/").Trim();
            if (Uri.TryCreate(cleaned, UriKind.Absolute, out var abs))
            {
                return abs.AbsoluteUri;
            }
            return new Uri(baseUri, cleaned).AbsoluteUri;
        }
    }
}
