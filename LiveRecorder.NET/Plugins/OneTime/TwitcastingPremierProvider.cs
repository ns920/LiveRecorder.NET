using LiveRecorder.NET.IServices;
using LiveRecorder.NET.Models.OneTime;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LiveRecorder.NET.Plugins.OneTime
{
    /// <summary>
    /// TwitCasting Premier（プレミア配信）一次性录制提供者。
    /// 支持复用全局 tc_id/tc_ss 或单次覆盖，兼容实时直播（优先 llfmp4 WS，回退 tc-hls）与限时回放（支持反转 Base64 的 data-movie-playlist、data-movie-url、多段 VOD 合并与密码表单）。
    /// </summary>
    public class TwitcastingPremierProvider : IOneTimePlatformProvider
    {
        public string PlatformType => "twitcasting_premier";

        private static readonly Regex MovieUrlRegex = new(
            @"^https?://(?:[^/]+\.)?twitcasting\.tv/(?<channel>[^/?#]+)/(?:movie|twplayer)/(?<movieId>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ShopcartUrlRegex = new(
            @"^https?://(?:[^/]+\.)?twitcasting\.tv/(?<channel>[^/?#]+)/shopcart/(?<ticketId>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ChannelUrlRegex = new(
            @"^https?://(?:[^/]+\.)?twitcasting\.tv/(?<channel>[^/?#]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DataMovieUrlRegex = new(
            @"data-movie-url\s*=\s*(?:""(?<url>[^""]+)""|'(?<url>[^']+)')",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DataMoviePlaylistRegex = new(
            @"data-movie-playlist\s*=\s*(?:""(?<val>[^""]+)""|'(?<val>[^']+)')",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DataMovieIdRegex = new(
            @"data-movie-id\s*=\s*[""'](?<id>\d+)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PasswordFormRegex = new(
            @"<form\s+[^>]*method\s*=\s*[""']POST[""'][^>]*>[\s\S]*?<input\s+[^>]*name\s*=\s*[""']password[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HiddenInputRegex = new(
            @"<input\s+[^>]*type\s*=\s*[""']hidden[""'][^>]*>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex InputNameRegex = new(
            @"\bname\s*=\s*[""'](?<n>[^""']+)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex InputValueRegex = new(
            @"\bvalue\s*=\s*[""'](?<v>[^""']*)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ShowPageLiveBadgeRegex = new(
            @"<span\s+class\s*=\s*[""']tw-movie-thumbnail2-badge[""']\s+data-status\s*=\s*[""']live[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ShowPageFirstMovieRegex = new(
            @"<a\s+class\s*=\s*[""']tw-movie-thumbnail2[""']\s+href\s*=\s*[""']/[^/""]+/movie/(?<movieId>\d+)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex M3u8UrlRegex = new(
            @"https?:\\?/\\?/[^""'\s<>]+\.m3u8(?:[^""'\s<>]*)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex JsonLdScriptRegex = new(
            @"<script\b[^>]*type\s*=\s*[""']application/ld\+json[""'][^>]*>(?<json>[\s\S]*?)</script>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex StartDateJsonRegex = new(
            @"""startDate""\s*:\s*""(?<val>[^""]+)""",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex BroadcastLabelBlockRegex = new(
            @"(?:配信日時|開催日時|配信日程|配信開始|放送日時|Broadcast\s*Date|Start\s*Date)[\s\S]{0,240}",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HtmlTimeDatetimeRegex = new(
            @"<time\b[^>]*\bdatetime\s*=\s*[""'](?<dt>[^""']+)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HtmlTagStripRegex = new(
            @"<[^>]+>",
            RegexOptions.Compiled);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;
        private readonly ILogger<TwitcastingPremierProvider> _logger;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset?> _shopcartStartTimeCache = new(StringComparer.OrdinalIgnoreCase);

        public TwitcastingPremierProvider(
            IHttpClientFactory httpClientFactory,
            IConfiguration configuration,
            ILogger<TwitcastingPremierProvider> logger)
        {
            _httpClientFactory = httpClientFactory;
            _configuration = configuration;
            _logger = logger;
        }

        public async Task<OneTimeProbeResult> ProbeAsync(
            OneTimeTaskOptions task,
            OneTimeTaskRecord record,
            CancellationToken cancellationToken)
        {
            var parsed = ParseTargetUrl(task.Url);
            if (string.IsNullOrWhiteSpace(parsed.Channel))
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.InvalidTarget,
                    Message = $"无法解析 TwitCasting 频道或场次链接: {task.Url}"
                };
            }

            var (tcId, tcSs) = TwitcastingAuthHelper.ResolveCredentials(_configuration, task.TcId, task.TcSs);
            var cookieHeader = TwitcastingAuthHelper.BuildCookieHeader(tcId, tcSs, task.ExtraCookie);

            if (string.IsNullOrWhiteSpace(cookieHeader))
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.Unauthorized,
                    Message = "未配置 TwitCasting 鉴权 Cookie（tc_id / tc_ss），无法访问 Premier 付费场次"
                };
            }

            var targetMovieId = !string.IsNullOrWhiteSpace(parsed.MovieId)
                ? parsed.MovieId
                : record.ResolvedMediaId;

            // 注意：TwitCasting 要求 Origin: https://twitcasting.tv 与 Referer: https://twitcasting.tv/，否则部分 m3u8 会返回 502
            var baseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Origin"] = "https://twitcasting.tv",
                ["Referer"] = "https://twitcasting.tv/",
                ["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"
            };

            try
            {
                // 1. 先检查频道当前实时状态
                var liveCheck = await CheckLiveWatchApiAsync(parsed.Channel, baseHeaders, cookieHeader, cancellationToken);

                // 如果未指定 movieId 且前端 API 未返回明确离线，也尝试查 /show/ 页以兼容密码/限定/Premier 直播
                if (!liveCheck.IsLive && string.IsNullOrWhiteSpace(targetMovieId) && !liveCheck.ConfirmedOffline)
                {
                    var showLiveId = await TryFindLiveMovieIdFromShowPageAsync(parsed.Channel, baseHeaders, cookieHeader, cancellationToken);
                    if (!string.IsNullOrWhiteSpace(showLiveId))
                    {
                        liveCheck = new LiveWatchResult { IsLive = true };
                        targetMovieId = showLiveId;
                    }
                }

                if (liveCheck.IsLive)
                {
                    var liveStream = await FetchStreamServerAsync(parsed.Channel, task, baseHeaders, cookieHeader, cancellationToken);
                    if (liveStream.Success)
                    {
                        var matchesTarget = string.IsNullOrWhiteSpace(targetMovieId) ||
                                            string.IsNullOrWhiteSpace(liveStream.MovieId) ||
                                            string.Equals(targetMovieId, liveStream.MovieId, StringComparison.Ordinal);

                        if (matchesTarget)
                        {
                            return new OneTimeProbeResult
                            {
                                State = OneTimeProbeState.Live,
                                Protocol = liveStream.Protocol,
                                StreamUrl = liveStream.StreamUrl,
                                Headers = baseHeaders,
                                CookieHeader = cookieHeader,
                                ResolvedMediaId = liveStream.MovieId ?? targetMovieId,
                                Message = $"检测到 TwitCasting Premier 实时直播中 (MovieId: {liveStream.MovieId ?? "unknown"}, 协议: {liveStream.Protocol})"
                            };
                        }
                    }
                    else if (liveStream.IsAuthDenied)
                    {
                        return new OneTimeProbeResult
                        {
                            State = OneTimeProbeState.NoTicket,
                            ResolvedMediaId = liveStream.MovieId ?? targetMovieId,
                            Message = liveStream.ErrorMessage ?? "当前 tc_id/tc_ss 无权拉取该 Premier 直播流（请确认账号已购票且 Cookie 有效）"
                        };
                    }
                }

                // 2. 若目标指定了 /movie/{movieId}（或此前已锁定 movieId），探测该场次页面（支持识别实时直播、单/多段回放 VOD、密码表单、候场或无票）
                if (!string.IsNullOrWhiteSpace(targetMovieId))
                {
                    return await ProbeMoviePageAsync(parsed.Channel, targetMovieId, task, baseHeaders, cookieHeader, cancellationToken);
                }

                // 3. 尚未开播且为购票页 (/shopcart/{id}) 时，自动抓一次购票页提取官方开演时间（JST -> UTC）用于静默休眠
                DateTimeOffset? detectedStart = null;
                if (ShopcartUrlRegex.IsMatch(task.Url))
                {
                    detectedStart = await GetOrFetchShopcartStartTimeAsync(task.Url, baseHeaders, cookieHeader, cancellationToken);
                }

                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.Waiting,
                    DetectedStartTime = detectedStart,
                    Message = detectedStart.HasValue
                        ? $"TwitCasting 频道 {parsed.Channel} 尚未开播（官方开演时间 {PlatformTimeParser.FormatJstAndLocal(detectedStart.Value)}）"
                        : $"TwitCasting 频道 {parsed.Channel} 当前未开播，等待开演"
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[{Name}] 探测 TwitCasting Premier 状态失败", task.Name);
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.TransientError,
                    Message = ex.Message
                };
            }
        }

        public async Task<OneTimeProbeResult?> RefreshStreamAsync(
            OneTimeTaskOptions task,
            OneTimeTaskRecord record,
            bool force,
            CancellationToken cancellationToken)
        {
            var probe = await ProbeAsync(task, record, cancellationToken);
            return !string.IsNullOrWhiteSpace(probe.StreamUrl) ? probe : null;
        }

        private async Task<LiveWatchResult> CheckLiveWatchApiAsync(
            string channel,
            Dictionary<string, string> headers,
            string cookieHeader,
            CancellationToken cancellationToken)
        {
            var url = $"https://frontendapi.twitcasting.tv/watch/user/{Uri.EscapeDataString(channel)}";
            using var req = CreateRequest(HttpMethod.Post, url, headers, cookieHeader);
            req.Content = new StringContent(JsonSerializer.Serialize(new { userId = channel }), Encoding.UTF8, "application/json");

            var client = _httpClientFactory.CreateClient();
            using var resp = await client.SendAsync(req, cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                return new LiveWatchResult { IsLive = false, ConfirmedOffline = false };
            }

            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            var json = JsonNode.Parse(body);
            var isLiveNode = json?["is_live"];
            if (isLiveNode == null)
            {
                return new LiveWatchResult { IsLive = false, ConfirmedOffline = false };
            }

            var isLive = isLiveNode.GetValue<bool>();
            return new LiveWatchResult { IsLive = isLive, ConfirmedOffline = !isLive };
        }

        private async Task<string?> TryFindLiveMovieIdFromShowPageAsync(
            string channel,
            Dictionary<string, string> headers,
            string cookieHeader,
            CancellationToken cancellationToken)
        {
            try
            {
                var showUrl = $"https://twitcasting.tv/{Uri.EscapeDataString(channel)}/show/";
                using var req = CreateRequest(HttpMethod.Get, showUrl, headers, cookieHeader);
                var client = _httpClientFactory.CreateClient();
                using var resp = await client.SendAsync(req, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    return null;
                }

                var html = await resp.Content.ReadAsStringAsync(cancellationToken);
                if (!ShowPageLiveBadgeRegex.IsMatch(html))
                {
                    return null;
                }

                var movieMatch = ShowPageFirstMovieRegex.Match(html);
                return movieMatch.Success ? movieMatch.Groups["movieId"].Value : null;
            }
            catch
            {
                return null;
            }
        }

        private async Task<StreamServerResult> FetchStreamServerAsync(
            string channel,
            OneTimeTaskOptions task,
            Dictionary<string, string> headers,
            string cookieHeader,
            CancellationToken cancellationToken)
        {
            var url = $"https://twitcasting.tv/streamserver.php?target={Uri.EscapeDataString(channel)}&mode=client&player=pc_web";
            using var req = CreateRequest(HttpMethod.Get, url, headers, cookieHeader);

            var client = _httpClientFactory.CreateClient();
            using var resp = await client.SendAsync(req, cancellationToken);

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new StreamServerResult
                {
                    Success = false,
                    IsAuthDenied = true,
                    ErrorMessage = $"streamserver.php 返回 HTTP {(int)resp.StatusCode}"
                };
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new StreamServerResult { Success = false, ErrorMessage = $"HTTP {(int)resp.StatusCode}" };
            }

            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            var resObj = JsonNode.Parse(body);
            if (resObj == null)
            {
                return new StreamServerResult { Success = false, ErrorMessage = "streamserver.php 返回空 JSON" };
            }

            var movieId = resObj["movie"]?["id"]?.ToString();
            var isLive = resObj["movie"]?["live"]?.GetValue<bool>() ?? false;
            var qualityKeys = TwitcastingAuthHelper.GetQualityKeys(task.Quality);

            // 1. 优先取 llfmp4 WebSocket 流（低延迟成熟链路）
            var llfmp4Streams = resObj["llfmp4"]?["streams"];
            var wsUrl = PickFirstUrl(llfmp4Streams, qualityKeys);
            if (!string.IsNullOrWhiteSpace(wsUrl))
            {
                if (!string.IsNullOrWhiteSpace(task.LivePassword))
                {
                    wsUrl = QueryHelpers.AddQueryString(wsUrl, "word", TwitcastingAuthHelper.CalculatePasswordHash(task.LivePassword));
                }

                return new StreamServerResult
                {
                    Success = true,
                    MovieId = movieId,
                    Protocol = StreamProtocol.WebSocketFmp4,
                    StreamUrl = wsUrl
                };
            }

            // 2. 回退取 tc-hls / hls 流（走原生 HLS 引擎）
            var hlsStreams = resObj["tc-hls"]?["streams"] ?? resObj["hls"]?["streams"];
            var hlsUrl = PickFirstUrl(hlsStreams, qualityKeys);
            if (string.IsNullOrWhiteSpace(hlsUrl))
            {
                var hlsHost = resObj["hls"]?["host"]?.GetValue<string>();
                var hlsProto = resObj["hls"]?["proto"]?.GetValue<string>() ?? "https";
                var hlsSource = resObj["hls"]?["source"]?.GetValue<bool>() ?? false;
                if (!string.IsNullOrWhiteSpace(hlsHost) && !string.IsNullOrWhiteSpace(movieId))
                {
                    var suffix = hlsSource ? "source" : "base";
                    hlsUrl = $"{hlsProto}://{hlsHost}/tc.edge/v1/streams/{movieId}/hls/{suffix}/playlist.m3u8";
                }
            }

            if (!string.IsNullOrWhiteSpace(hlsUrl))
            {
                if (!string.IsNullOrWhiteSpace(task.LivePassword))
                {
                    hlsUrl = QueryHelpers.AddQueryString(hlsUrl, "word", TwitcastingAuthHelper.CalculatePasswordHash(task.LivePassword));
                }

                return new StreamServerResult
                {
                    Success = true,
                    MovieId = movieId,
                    Protocol = StreamProtocol.Hls,
                    StreamUrl = hlsUrl
                };
            }

            if (isLive)
            {
                return new StreamServerResult
                {
                    Success = false,
                    MovieId = movieId,
                    IsAuthDenied = true,
                    ErrorMessage = "检测到正在直播，但服务端未下发可用流地址（可能缺少 Premier 购票权限或 Cookie 已失效）"
                };
            }

            return new StreamServerResult { Success = false, MovieId = movieId };
        }

        private async Task<OneTimeProbeResult> ProbeMoviePageAsync(
            string channel,
            string movieId,
            OneTimeTaskOptions task,
            Dictionary<string, string> headers,
            string cookieHeader,
            CancellationToken cancellationToken)
        {
            var pageUrl = $"https://twitcasting.tv/{Uri.EscapeDataString(channel)}/movie/{movieId}";
            var client = _httpClientFactory.CreateClient();

            using var req = CreateRequest(HttpMethod.Get, pageUrl, headers, cookieHeader);
            using var resp = await client.SendAsync(req, cancellationToken);

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.Ended,
                    ResolvedMediaId = movieId,
                    Message = $"场次页面不存在（HTTP 404）: {pageUrl}"
                };
            }

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.Unauthorized,
                    ResolvedMediaId = movieId,
                    Message = $"访问场次页被拒绝（HTTP {(int)resp.StatusCode}），请检查 tc_id/tc_ss"
                };
            }

            var html = await resp.Content.ReadAsStringAsync(cancellationToken);
            var finalUrl = resp.RequestMessage?.RequestUri?.AbsoluteUri ?? pageUrl;

            // 密码保护表单提交（与 yt-dlp TwitCastingIE 一致）
            if (!string.IsNullOrWhiteSpace(task.LivePassword) && PasswordFormRegex.IsMatch(html))
            {
                var formFields = ExtractHiddenInputs(html);
                formFields["password"] = task.LivePassword;

                using var postReq = CreateRequest(HttpMethod.Post, finalUrl, headers, cookieHeader);
                postReq.Content = new FormUrlEncodedContent(formFields);
                using var postResp = await client.SendAsync(postReq, cancellationToken);
                if (postResp.IsSuccessStatusCode)
                {
                    html = await postResp.Content.ReadAsStringAsync(cancellationToken);
                    var redirectedUrl = postResp.RequestMessage?.RequestUri?.AbsoluteUri ?? finalUrl;
                    if (!string.Equals(redirectedUrl, finalUrl, StringComparison.OrdinalIgnoreCase) && PasswordFormRegex.IsMatch(html))
                    {
                        using var retryPost = CreateRequest(HttpMethod.Post, redirectedUrl, headers, cookieHeader);
                        retryPost.Content = new FormUrlEncodedContent(formFields);
                        using var retryResp = await client.SendAsync(retryPost, cancellationToken);
                        if (retryResp.IsSuccessStatusCode)
                        {
                            html = await retryResp.Content.ReadAsStringAsync(cancellationToken);
                        }
                    }
                }
            }

            if (PasswordFormRegex.IsMatch(html))
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.Unauthorized,
                    ResolvedMediaId = movieId,
                    Message = string.IsNullOrWhiteSpace(task.LivePassword)
                        ? "该场次受密码（合言葉）保护，请在任务配置中填写 livePassword"
                        : "提交的直播密码（合言葉）不正确"
                };
            }

            // 1. 页面标记正在直播时，直接走 streamserver.php 获取实时流
            var pageSaysLive =
                html.Contains("data-is-onlive=\"true\"", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("data-live-type=\"live\"", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("data-status=\"online\"", StringComparison.OrdinalIgnoreCase);

            if (pageSaysLive)
            {
                var liveStream = await FetchStreamServerAsync(channel, task, headers, cookieHeader, cancellationToken);
                if (liveStream.Success)
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.Live,
                        Protocol = liveStream.Protocol,
                        StreamUrl = liveStream.StreamUrl,
                        Headers = headers,
                        CookieHeader = cookieHeader,
                        ResolvedMediaId = liveStream.MovieId ?? movieId,
                        Message = $"场次 {movieId} 正在直播中（协议: {liveStream.Protocol}）"
                    };
                }

                if (liveStream.IsAuthDenied)
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.NoTicket,
                        ResolvedMediaId = movieId,
                        Message = liveStream.ErrorMessage ?? "场次正在直播但无权拉流，请检查 tc_id/tc_ss 与票权"
                    };
                }
            }

            // 2. 提取回放播放清单（支持 data-movie-url、明文 JSON 或反转 Base64 的 data-movie-playlist，以及多段 VOD 列表）
            var vodUrls = ExtractVodPlaylistUrls(html, task.Quality);
            if (vodUrls.Count > 0)
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.VodAvailable,
                    Protocol = StreamProtocol.Hls,
                    StreamUrl = vodUrls[0],
                    VodPlaylistUrls = vodUrls,
                    Headers = headers,
                    CookieHeader = cookieHeader,
                    ResolvedMediaId = movieId,
                    Message = vodUrls.Count > 1
                        ? $"检测到 TwitCasting Premier 多段回放（共 {vodUrls.Count} 段清单，MovieId: {movieId}）"
                        : $"检测到 TwitCasting Premier 回放清单 (MovieId: {movieId})"
                };
            }

            // 3. 判断未登录或未购票拦截
            var looksUnauthenticated =
                html.Contains("loginwindow", StringComparison.OrdinalIgnoreCase) &&
                !html.Contains("logout", StringComparison.OrdinalIgnoreCase) &&
                (html.Contains("プレミア配信", StringComparison.OrdinalIgnoreCase) || html.Contains("premier", StringComparison.OrdinalIgnoreCase));

            var looksNoTicket =
                html.Contains("チケットを購入", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("Buy Ticket", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("購入者限定", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("tw-premier-ticket-purchase", StringComparison.OrdinalIgnoreCase);

            if (looksNoTicket)
            {
                return new OneTimeProbeResult
                {
                    State = looksUnauthenticated ? OneTimeProbeState.Unauthorized : OneTimeProbeState.NoTicket,
                    ResolvedMediaId = movieId,
                    Message = looksUnauthenticated
                        ? "TwitCasting 登录态可能已过期（tc_id / tc_ss 失效），页面要求重新登录"
                        : "当前账号未持有该 Premier 场次门票，页面显示需购票"
                };
            }

            // 4. 候场或服务端转码中
            if (html.Contains("配信予定", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("処理中", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("converting", StringComparison.OrdinalIgnoreCase) ||
                DataMovieIdRegex.IsMatch(html))
            {
                var detectedStart = ExtractStartTimeFromHtml(html);
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.Waiting,
                    ResolvedMediaId = movieId,
                    DetectedStartTime = detectedStart,
                    Message = detectedStart.HasValue
                        ? $"场次 {movieId} 尚未开播（官方开演时间 {PlatformTimeParser.FormatJstAndLocal(detectedStart.Value)}）"
                        : $"场次 {movieId} 尚未开播或回放转码尚未就绪，继续等待"
                };
            }

            return new OneTimeProbeResult
            {
                State = OneTimeProbeState.Ended,
                ResolvedMediaId = movieId,
                Message = $"场次 {movieId} 未检测到可播放的直播流或回放清单"
            };
        }

        /// <summary>
        /// 按 yt-dlp 生产逻辑解析 TwitCasting 回放清单：
        /// 1) 优先匹配 data-movie-url="..."
        /// 2) 解析 data-movie-playlist='...'（先试明文 JSON，失败后执行反转字符串 + Base64 解码再 parse JSON），并完整提取该画质下的全部多段 URL 列表！
        /// </summary>
        public static List<string> ExtractVodPlaylistUrls(string html, string quality)
        {
            var results = new List<string>();

            // 1. data-movie-url
            var dmuMatch = DataMovieUrlRegex.Match(html);
            if (dmuMatch.Success)
            {
                var dmu = WebUtility.HtmlDecode(dmuMatch.Groups["url"].Value).Trim();
                if (!string.IsNullOrWhiteSpace(dmu) && dmu.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(dmu);
                    return results;
                }
            }

            // 2. data-movie-playlist（明文 JSON 或 反转 Base64）
            var dmpMatch = DataMoviePlaylistRegex.Match(html);
            if (dmpMatch.Success)
            {
                var rawAttr = WebUtility.HtmlDecode(dmpMatch.Groups["val"].Value).Trim();
                var parsedObj = TryParseDataMoviePlaylist(rawAttr);
                if (parsedObj != null)
                {
                    var groupLists = new List<(int Priority, List<string> Urls)>();
                    foreach (var kv in parsedObj)
                    {
                        var priority = int.TryParse(kv.Key, out var n) ? n : kv.Key.ToLowerInvariant() switch
                        {
                            "main" or "high" or "source" => 10,
                            "medium" => 5,
                            _ => 1
                        };

                        var urls = new List<string>();
                        if (kv.Value is JsonArray arr)
                        {
                            foreach (var item in arr)
                            {
                                var url = item?["source"]?["url"]?.GetValue<string>()
                                          ?? item?["url"]?.GetValue<string>();
                                if (!string.IsNullOrWhiteSpace(url))
                                {
                                    urls.Add(url.Trim());
                                }
                            }
                        }
                        else if (kv.Value is JsonObject single)
                        {
                            var url = single["source"]?["url"]?.GetValue<string>()
                                      ?? single["url"]?["url"]?.GetValue<string>()
                                      ?? single["url"]?.GetValue<string>();
                            if (!string.IsNullOrWhiteSpace(url))
                            {
                                urls.Add(url.Trim());
                            }
                        }

                        if (urls.Count > 0)
                        {
                            groupLists.Add((priority, urls));
                        }
                    }

                    if (groupLists.Count > 0)
                    {
                        groupLists.Sort((a, b) => b.Priority.CompareTo(a.Priority));
                        var q = quality?.Trim().ToLowerInvariant() ?? "high";
                        var chosen = q switch
                        {
                            "low" => groupLists[^1].Urls,
                            "medium" => groupLists[groupLists.Count / 2].Urls,
                            _ => groupLists[0].Urls
                        };
                        return chosen;
                    }
                }
            }

            // 3. 兜底匹配页面内嵌 m3u8 地址
            foreach (Match m in M3u8UrlRegex.Matches(html))
            {
                var candidate = WebUtility.HtmlDecode(m.Value.Replace("\\/", "/")).Trim();
                if ((candidate.Contains("twitcasting.tv", StringComparison.OrdinalIgnoreCase) ||
                     candidate.Contains("moi.st", StringComparison.OrdinalIgnoreCase) ||
                     candidate.Contains("master.m3u8", StringComparison.OrdinalIgnoreCase)) &&
                    !results.Contains(candidate, StringComparer.Ordinal))
                {
                    results.Add(candidate);
                }
            }

            return results;
        }

        public static JsonObject? TryParseDataMoviePlaylist(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            // Attempt 1: direct JSON
            try
            {
                if (JsonNode.Parse(raw) is JsonObject directObj)
                {
                    return directObj;
                }
            }
            catch
            {
                // fall through to reversed base64
            }

            // Attempt 2: reversed base64 (exact yt-dlp _parse_data_movie_playlist logic)
            try
            {
                var chars = raw.ToCharArray();
                Array.Reverse(chars);
                var reversed = new string(chars);
                var bytes = Convert.FromBase64String(reversed);
                var json = Encoding.UTF8.GetString(bytes);
                return JsonNode.Parse(json) as JsonObject;
            }
            catch
            {
                return null;
            }
        }

        private async Task<DateTimeOffset?> GetOrFetchShopcartStartTimeAsync(
            string shopcartUrl,
            Dictionary<string, string> headers,
            string cookieHeader,
            CancellationToken cancellationToken)
        {
            if (_shopcartStartTimeCache.TryGetValue(shopcartUrl, out var cached))
            {
                return cached;
            }

            try
            {
                using var req = CreateRequest(HttpMethod.Get, shopcartUrl, headers, cookieHeader);
                var client = _httpClientFactory.CreateClient();
                using var resp = await client.SendAsync(req, cancellationToken);
                if (!resp.IsSuccessStatusCode)
                {
                    return null;
                }

                var html = await resp.Content.ReadAsStringAsync(cancellationToken);
                var parsed = ExtractStartTimeFromHtml(html);
                _shopcartStartTimeCache[shopcartUrl] = parsed;
                return parsed;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "读取 TwitCasting shopcart 开演时间失败: {Url}", shopcartUrl);
                return null;
            }
        }

        /// <summary>
        /// 从 TwitCasting Premier 购票页 (/shopcart/...) 或预约场次页提取官方开演时间，
        /// 裸时间强制按日本标准时间 JST (UTC+09:00) 解析并归一化为 UTC。
        /// </summary>
        public static DateTimeOffset? ExtractStartTimeFromHtml(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }

            // 1. 优先从 JSON-LD (application/ld+json) 提取标准 startDate
            foreach (Match scriptMatch in JsonLdScriptRegex.Matches(html))
            {
                var startMatch = StartDateJsonRegex.Match(scriptMatch.Groups["json"].Value);
                if (startMatch.Success)
                {
                    var dt = PlatformTimeParser.ParseWithDefaultJst(startMatch.Groups["val"].Value);
                    if (dt.HasValue)
                    {
                        return dt;
                    }
                }
            }

            // 2. 在“配信日時 / 開催日時 / 配信開始”附近优先查找 <time datetime="..."> 或日语/斜杠时间文本（避免误抓回放截止时间）
            foreach (Match blockMatch in BroadcastLabelBlockRegex.Matches(html))
            {
                var block = blockMatch.Value;
                var timeTag = HtmlTimeDatetimeRegex.Match(block);
                if (timeTag.Success)
                {
                    var dt = PlatformTimeParser.ParseWithDefaultJst(timeTag.Groups["dt"].Value);
                    if (dt.HasValue)
                    {
                        return dt;
                    }
                }

                var plain = WebUtility.HtmlDecode(HtmlTagStripRegex.Replace(block, " "));
                var parsed = PlatformTimeParser.ParseWithDefaultJst(plain);
                if (parsed.HasValue)
                {
                    return parsed;
                }
            }

            return null;
        }

        private static Dictionary<string, string> ExtractHiddenInputs(string html)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in HiddenInputRegex.Matches(html))
            {
                var nameMatch = InputNameRegex.Match(m.Value);
                if (!nameMatch.Success)
                {
                    continue;
                }
                var valMatch = InputValueRegex.Match(m.Value);
                dict[nameMatch.Groups["n"].Value] = valMatch.Success ? WebUtility.HtmlDecode(valMatch.Groups["v"].Value) : string.Empty;
            }
            return dict;
        }

        private static string? PickFirstUrl(JsonNode? streamsNode, List<string> qualityKeys)
        {
            if (streamsNode == null)
            {
                return null;
            }

            foreach (var key in qualityKeys)
            {
                var val = streamsNode[key]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val;
                }
            }

            if (streamsNode is JsonObject obj)
            {
                foreach (var kv in obj)
                {
                    var val = kv.Value?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        return val;
                    }
                }
            }

            return null;
        }

        private static HttpRequestMessage CreateRequest(
            HttpMethod method,
            string url,
            Dictionary<string, string> headers,
            string cookieHeader)
        {
            var req = new HttpRequestMessage(method, url);
            foreach (var kv in headers)
            {
                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            }
            if (!string.IsNullOrWhiteSpace(cookieHeader))
            {
                req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            }
            return req;
        }

        public static (string? Channel, string? MovieId) ParseTargetUrl(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                return (null, null);
            }

            var url = rawUrl.Trim();
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (url.Contains("twitcasting.tv/", StringComparison.OrdinalIgnoreCase))
                {
                    url = "https://" + url;
                }
                else
                {
                    return (url, null);
                }
            }

            var movieMatch = MovieUrlRegex.Match(url);
            if (movieMatch.Success)
            {
                return (Uri.UnescapeDataString(movieMatch.Groups["channel"].Value), movieMatch.Groups["movieId"].Value);
            }

            var shopMatch = ShopcartUrlRegex.Match(url);
            if (shopMatch.Success)
            {
                return (Uri.UnescapeDataString(shopMatch.Groups["channel"].Value), null);
            }

            var channelMatch = ChannelUrlRegex.Match(url);
            if (channelMatch.Success)
            {
                var ch = Uri.UnescapeDataString(channelMatch.Groups["channel"].Value);
                if (!string.Equals(ch, "index.php", StringComparison.OrdinalIgnoreCase))
                {
                    return (ch, null);
                }
            }

            return (null, null);
        }

        private sealed class LiveWatchResult
        {
            public bool IsLive { get; init; }
            public bool ConfirmedOffline { get; init; }
        }

        private sealed class StreamServerResult
        {
            public bool Success { get; init; }
            public bool IsAuthDenied { get; init; }
            public string? MovieId { get; init; }
            public StreamProtocol Protocol { get; init; }
            public string? StreamUrl { get; init; }
            public string? ErrorMessage { get; init; }
        }
    }
}
