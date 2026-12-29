using LiveRecorder.NET.IServices;
using LiveRecorder.NET.Models.OneTime;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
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
    /// 支持复用全局 tc_id/tc_ss 或单次覆盖，兼容实时直播（优先 llfmp4 WS，回退 HLS）与限时回放（Archive/VOD HLS）。
    /// </summary>
    public class TwitcastingPremierProvider : IOneTimePlatformProvider
    {
        public string PlatformType => "twitcasting_premier";

        private static readonly Regex MovieUrlRegex = new(
            @"^https?://(?:[^/]+\.)?twitcasting\.tv/(?<channel>[^/?#]+)/movie/(?<movieId>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ShopcartUrlRegex = new(
            @"^https?://(?:[^/]+\.)?twitcasting\.tv/(?<channel>[^/?#]+)/shopcart/(?<ticketId>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ChannelUrlRegex = new(
            @"^https?://(?:[^/]+\.)?twitcasting\.tv/(?<channel>[^/?#]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DataMoviePlaylistRegex = new(
            @"data-movie-playlist\s*=\s*(?:""(?<val>[^""]+)""|'(?<val>[^']+)')",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DataMovieIdRegex = new(
            @"data-movie-id\s*=\s*[""'](?<id>\d+)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex M3u8UrlRegex = new(
            @"https?:\\?/\\?/[^""'\s<>]+\.m3u8(?:[^""'\s<>]*)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IConfiguration _configuration;
        private readonly ILogger<TwitcastingPremierProvider> _logger;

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

            var referer = !string.IsNullOrWhiteSpace(targetMovieId)
                ? $"https://twitcasting.tv/{parsed.Channel}/movie/{targetMovieId}"
                : $"https://twitcasting.tv/{parsed.Channel}";

            var baseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Origin"] = "https://twitcasting.tv",
                ["Referer"] = referer,
                ["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"
            };

            try
            {
                // 1. 先检查频道当前实时状态
                var liveCheck = await CheckLiveWatchApiAsync(parsed.Channel, baseHeaders, cookieHeader, cancellationToken);

                if (liveCheck.IsLive)
                {
                    var liveStream = await FetchStreamServerAsync(parsed.Channel, task, baseHeaders, cookieHeader, cancellationToken);
                    if (liveStream.Success)
                    {
                        // 如果用户锁定了精确 movieId，必须核对当前正在播的是同一场次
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

                // 2. 若目标指定了 /movie/{movieId}（或此前已锁定 movieId），探测该场次页面（支持识别回放 VOD / 候场 / 权限错误）
                if (!string.IsNullOrWhiteSpace(targetMovieId))
                {
                    return await ProbeMoviePageAsync(parsed.Channel, targetMovieId, task, baseHeaders, cookieHeader, cancellationToken);
                }

                // 3. 尚未开播且为频道/购票页 URL，返回候场等待
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.Waiting,
                    Message = $"TwitCasting 频道 {parsed.Channel} 当前未开播，等待开演"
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

        public Task<OneTimeProbeResult?> RefreshStreamAsync(
            OneTimeTaskOptions task,
            OneTimeTaskRecord record,
            bool force,
            CancellationToken cancellationToken)
        {
            return ProbeAsync(task, record, cancellationToken).ContinueWith<OneTimeProbeResult?>(t =>
            {
                if (t.IsCompletedSuccessfully && !string.IsNullOrWhiteSpace(t.Result.StreamUrl))
                {
                    return t.Result;
                }
                return null;
            }, cancellationToken);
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
                return new LiveWatchResult { IsLive = false };
            }

            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            var json = JsonNode.Parse(body);
            var isLive = json?["is_live"]?.GetValue<bool>() ?? false;
            return new LiveWatchResult { IsLive = isLive };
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

            // 1. 优先取 llfmp4 WebSocket 流（复用低延迟成熟链路）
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
                // 某些返回直接在 tc-hls.host + path 或 hls.host 中构造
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

            // 若接口显示 live=true 但未下发任何流地址，通常是未购票或登录态失效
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
            using var req = CreateRequest(HttpMethod.Get, pageUrl, headers, cookieHeader);

            var client = _httpClientFactory.CreateClient();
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

            // 1. 尝试提取回放播放清单（data-movie-playlist）
            var vodM3u8 = ExtractVodPlaylistUrl(html, task.Quality);
            if (!string.IsNullOrWhiteSpace(vodM3u8))
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.VodAvailable,
                    Protocol = StreamProtocol.Hls,
                    StreamUrl = vodM3u8,
                    Headers = headers,
                    CookieHeader = cookieHeader,
                    ResolvedMediaId = movieId,
                    Message = $"检测到 TwitCasting Premier 回放清单 (MovieId: {movieId})"
                };
            }

            // 2. 判断是否属于未登录或未购票拦截页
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

            // 3. 若页面仍显示等待开演/处理中，保持 Waiting
            if (html.Contains("配信予定", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("処理中", StringComparison.OrdinalIgnoreCase) ||
                html.Contains("converting", StringComparison.OrdinalIgnoreCase) ||
                DataMovieIdRegex.IsMatch(html))
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.Waiting,
                    ResolvedMediaId = movieId,
                    Message = $"场次 {movieId} 尚未开播或回放尚未就绪，继续等待"
                };
            }

            return new OneTimeProbeResult
            {
                State = OneTimeProbeState.Ended,
                ResolvedMediaId = movieId,
                Message = $"场次 {movieId} 未检测到可播放的直播流或回放清单"
            };
        }

        private static string? ExtractVodPlaylistUrl(string html, string quality)
        {
            var match = DataMoviePlaylistRegex.Match(html);
            if (match.Success)
            {
                var decoded = WebUtility.HtmlDecode(match.Groups["val"].Value);
                try
                {
                    var node = JsonNode.Parse(decoded);
                    if (node is JsonObject obj)
                    {
                        // TwitCasting data-movie-playlist 通常按质量分组键（如 "2", "1", "0" 或 "high", "base"）存放数组，每项含 source.url
                        var candidates = new List<(int Priority, string Url)>();
                        foreach (var kv in obj)
                        {
                            var priority = int.TryParse(kv.Key, out var n) ? n : kv.Key.ToLowerInvariant() switch
                            {
                                "main" or "high" or "source" => 10,
                                "medium" => 5,
                                _ => 1
                            };

                            if (kv.Value is JsonArray arr)
                            {
                                foreach (var item in arr)
                                {
                                    var url = item?["source"]?["url"]?.GetValue<string>()
                                              ?? item?["url"]?.GetValue<string>();
                                    if (!string.IsNullOrWhiteSpace(url))
                                    {
                                        candidates.Add((priority, url));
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
                                    candidates.Add((priority, url));
                                }
                            }
                        }

                        if (candidates.Count > 0)
                        {
                            candidates.Sort((a, b) => b.Priority.CompareTo(a.Priority));
                            var q = quality?.Trim().ToLowerInvariant() ?? "high";
                            return q switch
                            {
                                "low" => candidates[^1].Url,
                                "medium" => candidates[candidates.Count / 2].Url,
                                _ => candidates[0].Url
                            };
                        }
                    }
                }
                catch
                {
                    // 交由下方正则兜底提取
                }
            }

            // 兜底：直接从页面脚本/属性中匹配 m3u8 地址
            foreach (Match m in M3u8UrlRegex.Matches(html))
            {
                var candidate = m.Value.Replace("\\/", "/");
                if (candidate.Contains("twitcasting.tv", StringComparison.OrdinalIgnoreCase) ||
                    candidate.Contains("moi.st", StringComparison.OrdinalIgnoreCase) ||
                    candidate.Contains("master.m3u8", StringComparison.OrdinalIgnoreCase))
                {
                    return WebUtility.HtmlDecode(candidate);
                }
            }

            return null;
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
                    // 允许直接填频道 ID（如 c:example）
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
