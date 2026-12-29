using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LiveRecorder.NET.Plugins.OneTime
{
    public sealed class ZaikoStreamPageInfo
    {
        public bool LooksUnauthorized { get; set; }
        public bool LooksNoTicket { get; set; }
        public bool HasPageProps { get; set; }
        public string? EventId { get; set; }
        public string? StreamId { get; set; }
        public string? PlayerUrl { get; set; }
        public string? Title { get; set; }
        public string? DiagnosticPropsSummary { get; set; }
        public DateTimeOffset? ScheduledStart { get; set; }
    }

    public sealed class ZaikoPlayerInfo
    {
        public string? Status { get; set; }
        public bool IsJwtProtected { get; set; }
        public string? JwtTokenUrl { get; set; }
        public string? EndpointUrl { get; set; }
        public string? Title { get; set; }
        public bool IsDrm { get; set; }
    }

    public sealed class ZaikoJwtPlaybackInfo
    {
        public string PlaybackUrl { get; init; } = string.Empty;
        public string? JwtPathRoot { get; init; }
        public DateTimeOffset? ExpiresAt { get; init; }
    }

    /// <summary>
    /// Zaiko 生产级三步链路解析器：
    /// 0) e-ticket 页 (&lt;eticket :streams&gt;) -> 演出观看页 URL
    /// 1) 演出观看页 (&lt;script data-page="app"&gt; Inertia props.streamAccess.videoSource，兼容旧版 &lt;stream-page :stream-access&gt;) -> 播放器子页 URL
    /// 2) 播放器子页 (&lt;script id="player-data"&gt; event_info，兼容旧版 &lt;player :initial_event_info&gt;) -> status / is_jwt_protected / jwt_token_url / endpoint
    /// 3) JWT 签名接口 (jwt_token_url -> playback_url) -> 提取路径内嵌 JWT 根前缀与 exp 过期时间
    /// </summary>
    public static class ZaikoMetadataExtractor
    {
        private static readonly Regex EventStreamUrlRegex = new(
            @"/event/(?<eventId>\d+)/stream/(?:\d+/)?(?<streamId>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ScriptDataPageAppRegex = new(
            @"<script\b[^>]*\bdata-page\s*=\s*[""']app[""'][^>]*>(?<json>[\s\S]*?)</script>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DivDataPageRegex = new(
            @"<div\b[^>]*\bid\s*=\s*[""']app[""'][^>]*\bdata-page\s*=\s*(?:""(?<json>[^""]+)""|'(?<json>[^']+)')",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex StreamPageTagRegex = new(
            @"<stream-page\b[^>]+>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ScriptPlayerDataRegex = new(
            @"<script\b[^>]*\bid\s*=\s*[""']player-data[""'][^>]*>(?<json>[\s\S]*?)</script>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PlayerTagRegex = new(
            @"<player\b[^>]+>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ETicketTagRegex = new(
            @"<eticket\b[^>]+>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HtmlAttrRegex = new(
            @"(?<key>[:\w\-]+)\s*=\s*(?:""(?<val>[^""]*)""|'(?<val>[^']*)')",
            RegexOptions.Compiled);

        private static readonly Regex PathJwtRegex = new(
            @"/(?:[^/.]+\.)?(?<jwt>[^/.]+\.[^/.]+\.[^/.]+)(?=/)",
            RegexOptions.Compiled);

        private static readonly Regex AnyJwtRegex = new(
            @"(?<jwt>eyJ[A-Za-z0-9_\-]+\.eyJ[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+)",
            RegexOptions.Compiled);

        private static readonly Regex ExpParamRegex = new(
            @"(?:[?&~]|%7E)(?:exp|Expires|expires)=(?<ts>\d{10})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DirectStreamLinkInHtmlRegex = new(
            @"https?:\\?/\\?/(?:[\w-]+\.)?zaiko\.io/event/\d+/stream/\d+(?:/\d+)?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DirectETicketLinkInHtmlRegex = new(
            @"https?:\\?/\\?/(?:www\.)?zaiko\.io/account/eticket/[\w=\-%]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsStorefrontUrl(Uri uri)
        {
            var path = uri.AbsolutePath;
            return path.StartsWith("/e/", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("/item/", StringComparison.OrdinalIgnoreCase) ||
                   path.Contains("/_buy/", StringComparison.OrdinalIgnoreCase);
        }

        public static string? TryExtractWatchLinkFromStorefrontHtml(string html)
        {
            var streamMatch = DirectStreamLinkInHtmlRegex.Match(html);
            if (streamMatch.Success)
            {
                return WebUtility.HtmlDecode(streamMatch.Value.Replace("\\/", "/"));
            }

            var ticketMatch = DirectETicketLinkInHtmlRegex.Match(html);
            if (ticketMatch.Success)
            {
                return WebUtility.HtmlDecode(ticketMatch.Value.Replace("\\/", "/"));
            }

            return null;
        }

        public static bool IsETicketUrl(Uri uri)
        {
            return uri.AbsolutePath.Contains("/account/eticket/", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsLoginRedirect(Uri finalUri)
        {
            return finalUri.AbsoluteUri.Contains("zaiko.io/login", StringComparison.OrdinalIgnoreCase) ||
                   finalUri.Host.Contains("accounts.zaiko", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsNoTicketRedirect(Uri finalUri)
        {
            return finalUri.AbsolutePath.Contains("/_buy/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Step 0：从电子票页面（/account/eticket/...）提取实际的 /event/.../stream/... 观看页 URL。
        /// </summary>
        public static string? ExtractStreamUrlFromETicketHtml(string html, Uri baseUri)
        {
            // 1. 解析 <eticket :streams="...">
            var tagMatch = ETicketTagRegex.Match(html);
            if (tagMatch.Success)
            {
                var attrs = ParseHtmlAttributes(tagMatch.Value);
                if (attrs.TryGetValue(":streams", out var rawStreams))
                {
                    var decoded = WebUtility.HtmlDecode(rawStreams);
                    try
                    {
                        var arr = JsonNode.Parse(decoded) as JsonArray;
                        if (arr != null)
                        {
                            foreach (var item in arr)
                            {
                                var u = item?["url"]?.GetValue<string>();
                                if (!string.IsNullOrWhiteSpace(u))
                                {
                                    return ResolveUri(baseUri, u);
                                }
                            }
                        }
                    }
                    catch
                    {
                        // 忽略解析异常，尝试下方兜底
                    }
                }
            }

            // 2. 兼容 Inertia <script data-page="app">
            var props = ExtractInertiaProps(html);
            if (props?["streams"] is JsonArray inertiaStreams)
            {
                foreach (var item in inertiaStreams)
                {
                    var u = item?["url"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(u))
                    {
                        return ResolveUri(baseUri, u);
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Step 1：从活动观看页提取播放器子页 URL（videoSource / video_source）与元数据。
        /// </summary>
        public static ZaikoStreamPageInfo ExtractStreamPageInfo(string html, Uri finalUri)
        {
            var info = new ZaikoStreamPageInfo();

            var idMatch = EventStreamUrlRegex.Match(finalUri.AbsolutePath);
            if (idMatch.Success)
            {
                info.EventId = idMatch.Groups["eventId"].Value;
                info.StreamId = idMatch.Groups["streamId"].Value;
            }

            if (IsLoginRedirect(finalUri))
            {
                info.LooksUnauthorized = true;
                return info;
            }

            if (IsNoTicketRedirect(finalUri))
            {
                info.LooksNoTicket = true;
                return info;
            }

            // 策略 1（2026 现行）：Inertia.js <script data-page="app"> -> props.streamAccess.videoSource
            var props = ExtractInertiaProps(html);
            if (props != null)
            {
                info.HasPageProps = true;
                var propKeys = new List<string>();
                foreach (var kv in props)
                {
                    propKeys.Add(kv.Key);
                }
                info.DiagnosticPropsSummary = $"Inertia props keys=[{string.Join(",", propKeys)}]";

                var videoSource = props["streamAccess"]?["videoSource"]?.GetValue<string>()
                                  ?? props["stream_access"]?["video_source"]?.GetValue<string>()
                                  ?? props["streamAccess"]?["video_source"]?.GetValue<string>()
                                  ?? props["stream"]?["videoSource"]?.GetValue<string>()
                                  ?? props["stream"]?["video_source"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(videoSource))
                {
                    info.PlayerUrl = ResolveUri(finalUri, videoSource);
                }

                info.Title = props["event"]?["name"]?.GetValue<string>()
                             ?? props["stream"]?["name"]?.GetValue<string>();

                // 优先读取纯 UTC 的 Unix timestamp，次选带时区的 iso，兜底裸时间按 JST(+09:00) 解析
                long? startTs = null;
                if (props["stream"]?["start"]?["timestamp"] is JsonValue tsVal)
                {
                    if (tsVal.TryGetValue<long>(out var tsNum))
                    {
                        startTs = tsNum;
                    }
                    else if (tsVal.TryGetValue<string>(out var tsStr) && long.TryParse(tsStr, out var parsedTs))
                    {
                        startTs = parsedTs;
                    }
                }

                info.ScheduledStart = PlatformTimeParser.FromUnixSeconds(startTs)
                                      ?? PlatformTimeParser.ParseWithDefaultJst(props["stream"]?["start"]?["iso"]?.GetValue<string>())
                                      ?? PlatformTimeParser.ParseWithDefaultJst(props["stream"]?["start_at"]?.GetValue<string>());
            }

            // 策略 2（旧版兼容）：<stream-page :stream-access="..."> -> video_source
            if (string.IsNullOrWhiteSpace(info.PlayerUrl))
            {
                var spMatch = StreamPageTagRegex.Match(html);
                if (spMatch.Success)
                {
                    info.HasPageProps = true;
                    var attrs = ParseHtmlAttributes(spMatch.Value);
                    info.DiagnosticPropsSummary ??= $"<stream-page> attrs=[{string.Join(",", attrs.Keys)}]";
                    if (attrs.TryGetValue(":stream-access", out var rawAccess))
                    {
                        try
                        {
                            var accessObj = JsonNode.Parse(WebUtility.HtmlDecode(rawAccess));
                            var videoSource = accessObj?["video_source"]?.GetValue<string>()
                                              ?? accessObj?["videoSource"]?.GetValue<string>();
                            if (!string.IsNullOrWhiteSpace(videoSource))
                            {
                                info.PlayerUrl = ResolveUri(finalUri, videoSource);
                            }
                        }
                        catch
                        {
                            // 忽略旧属性 JSON 解析异常
                        }
                    }

                    if (string.IsNullOrWhiteSpace(info.Title) && attrs.TryGetValue(":event", out var rawEvent))
                    {
                        try
                        {
                            var eventObj = JsonNode.Parse(WebUtility.HtmlDecode(rawEvent));
                            info.Title = eventObj?["name"]?.GetValue<string>();
                        }
                        catch
                        {
                            // 忽略
                        }
                    }

                    if (!info.ScheduledStart.HasValue && attrs.TryGetValue(":stream", out var rawStream))
                    {
                        try
                        {
                            var streamObj = JsonNode.Parse(WebUtility.HtmlDecode(rawStream));
                            var ts = streamObj?["start"]?["timestamp"]?.GetValue<long>();
                            info.ScheduledStart = PlatformTimeParser.FromUnixSeconds(ts)
                                                  ?? PlatformTimeParser.ParseWithDefaultJst(streamObj?["start"]?["iso"]?.GetValue<string>());
                        }
                        catch
                        {
                            // 忽略
                        }
                    }
                }
            }

            // 仅当页面明确是登录页表单时才判定未登录；绝不再用页面正文是否含“チケットを購入”误判无票（导航栏/升级按钮常含该文案！）
            if (string.IsNullOrWhiteSpace(info.PlayerUrl) && !info.HasPageProps)
            {
                if (html.Contains("action=\"https://zaiko.io/login\"", StringComparison.OrdinalIgnoreCase))
                {
                    info.LooksUnauthorized = true;
                }
            }

            return info;
        }

        /// <summary>
        /// Step 2：从播放器子页（live.zaiko.services）提取 event_info（status、is_jwt_protected、jwt_token_url、endpoint）。
        /// </summary>
        public static ZaikoPlayerInfo ExtractPlayerInfo(string playerHtml, Uri playerUri)
        {
            var info = new ZaikoPlayerInfo();
            JsonNode? eventInfoNode = null;

            // 策略 1（2026 现行）：<script id="player-data">{"event_info": {...}}</script>
            var scriptMatch = ScriptPlayerDataRegex.Match(playerHtml);
            if (scriptMatch.Success)
            {
                try
                {
                    var playerData = JsonNode.Parse(scriptMatch.Groups["json"].Value.Trim());
                    eventInfoNode = playerData?["event_info"] ?? playerData?["initial_event_info"] ?? playerData;
                }
                catch
                {
                    // 继续尝试旧策略
                }
            }

            // 策略 2（旧版兼容）：<player :initial_event_info="...">
            if (eventInfoNode == null)
            {
                var tagMatch = PlayerTagRegex.Match(playerHtml);
                if (tagMatch.Success)
                {
                    var attrs = ParseHtmlAttributes(tagMatch.Value);
                    if (attrs.TryGetValue(":initial_event_info", out var rawInfo) ||
                        attrs.TryGetValue(":event_info", out rawInfo) ||
                        attrs.TryGetValue(":event-info", out rawInfo))
                    {
                        try
                        {
                            eventInfoNode = JsonNode.Parse(WebUtility.HtmlDecode(rawInfo));
                        }
                        catch
                        {
                            // 忽略
                        }
                    }
                }
            }

            if (eventInfoNode is JsonObject obj)
            {
                info.Status = obj["status"]?.GetValue<string>()?.Trim();
                info.Title = obj["title"]?.GetValue<string>()?.Trim();

                if (obj["is_jwt_protected"] is JsonValue jwtVal && jwtVal.TryGetValue<bool>(out var isJwt))
                {
                    info.IsJwtProtected = isJwt;
                }

                var jwtUrl = obj["jwt_token_url"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(jwtUrl))
                {
                    info.JwtTokenUrl = ResolveUri(playerUri, jwtUrl);
                }

                var endpoint = obj["endpoint"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(endpoint))
                {
                    info.EndpointUrl = ResolveUri(playerUri, endpoint);
                }

                if (obj["is_drm"] is JsonValue drmVal && drmVal.TryGetValue<bool>(out var isDrm) && isDrm)
                {
                    info.IsDrm = true;
                }
                else if (obj["drm"] is JsonValue drmVal2 && drmVal2.TryGetValue<bool>(out var isDrm2) && isDrm2)
                {
                    info.IsDrm = true;
                }
            }

            return info;
        }

        /// <summary>
        /// Step 3：从 jwt_token_url 的 JSON 响应解析 playback_url，并拆解出路径内嵌 JWT 的根前缀与过期时间。
        /// </summary>
        public static ZaikoJwtPlaybackInfo? ExtractPlaybackFromJwtApiJson(string jsonText)
        {
            try
            {
                var node = JsonNode.Parse(jsonText);
                var playbackUrl = node?["playback_url"]?.GetValue<string>()
                                  ?? node?["url"]?.GetValue<string>()
                                  ?? node?["endpoint"]?.GetValue<string>();

                if (string.IsNullOrWhiteSpace(playbackUrl))
                {
                    return null;
                }

                return AnalyzePlaybackUrl(playbackUrl);
            }
            catch
            {
                return null;
            }
        }

        public static ZaikoJwtPlaybackInfo AnalyzePlaybackUrl(string playbackUrl)
        {
            string? jwtRoot = null;
            DateTimeOffset? expiresAt = null;

            if (Uri.TryCreate(playbackUrl, UriKind.Absolute, out var uri))
            {
                // 对齐 Zaiko CloudFront 路径 JWT 格式：https://cdn/{prefix}.{header}.{payload}.{sig}/event_xxx/master.m3u8
                foreach (Match match in PathJwtRegex.Matches(uri.AbsolutePath))
                {
                    var jwtCandidate = match.Groups["jwt"].Value;
                    var exp = TryDecodeJwtExp(jwtCandidate);
                    if (exp.HasValue)
                    {
                        var endPos = match.Index + match.Length + 1; // 包含尾部 '/'
                        jwtRoot = $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath[..endPos]}";
                        expiresAt = exp;
                        break;
                    }
                }
            }

            expiresAt ??= TryExtractExpiration(playbackUrl);

            return new ZaikoJwtPlaybackInfo
            {
                PlaybackUrl = playbackUrl,
                JwtPathRoot = jwtRoot,
                ExpiresAt = expiresAt
            };
        }

        public static DateTimeOffset? TryExtractExpiration(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }

            var expMatch = ExpParamRegex.Match(url);
            if (expMatch.Success && long.TryParse(expMatch.Groups["ts"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixTs))
            {
                return DateTimeOffset.FromUnixTimeSeconds(unixTs);
            }

            var jwtMatch = AnyJwtRegex.Match(url);
            if (jwtMatch.Success)
            {
                return TryDecodeJwtExp(jwtMatch.Groups["jwt"].Value);
            }

            return null;
        }

        private static DateTimeOffset? TryDecodeJwtExp(string jwt)
        {
            var parts = jwt.Split('.');
            if (parts.Length != 3)
            {
                return null;
            }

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
                // 忽略非 JWT 段
            }

            return null;
        }

        private static JsonObject? ExtractInertiaProps(string html)
        {
            var scriptMatch = ScriptDataPageAppRegex.Match(html);
            if (scriptMatch.Success)
            {
                try
                {
                    var root = JsonNode.Parse(scriptMatch.Groups["json"].Value.Trim());
                    if (root?["props"] is JsonObject props)
                    {
                        return props;
                    }
                }
                catch
                {
                    // 继续尝试 div data-page
                }
            }

            var divMatch = DivDataPageRegex.Match(html);
            if (divMatch.Success)
            {
                try
                {
                    var decoded = WebUtility.HtmlDecode(divMatch.Groups["json"].Value);
                    var root = JsonNode.Parse(decoded);
                    if (root?["props"] is JsonObject props)
                    {
                        return props;
                    }
                }
                catch
                {
                    // 忽略
                }
            }

            return null;
        }

        private static Dictionary<string, string> ParseHtmlAttributes(string openingTag)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in HtmlAttrRegex.Matches(openingTag))
            {
                dict[m.Groups["key"].Value] = m.Groups["val"].Value;
            }
            return dict;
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
