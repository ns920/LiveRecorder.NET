using LiveRecorder.NET.IServices;
using LiveRecorder.NET.Models.OneTime;
using LiveRecorder.NET.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LiveRecorder.NET.Plugins.OneTime
{
    /// <summary>
    /// Zaiko 一次性录制提供者（完整对齐 2026 生产三步链路：e-ticket/观看页 -> videoSource 播放器子页 -> jwt_token_url 签名流与热刷新）。
    /// </summary>
    public class ZaikoProvider : IOneTimePlatformProvider, IHasCookieContainer
    {
        public string PlatformType => "zaiko";

        private const string BrowserUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        private readonly ZaikoSessionManager _sessionManager;
        private readonly IConfiguration _configuration;
        private readonly ILogger<ZaikoProvider> _logger;
        private readonly ConcurrentDictionary<string, CachedRefreshContext> _refreshContexts = new(StringComparer.OrdinalIgnoreCase);

        public ZaikoProvider(
            ZaikoSessionManager sessionManager,
            IConfiguration configuration,
            ILogger<ZaikoProvider> logger)
        {
            _sessionManager = sessionManager;
            _configuration = configuration;
            _logger = logger;
        }

        public CookieContainer? GetCookieContainer(OneTimeTaskOptions task)
        {
            return _sessionManager.GetSession(task).Container;
        }

        public async Task<OneTimeProbeResult> ProbeAsync(
            OneTimeTaskOptions task,
            OneTimeTaskRecord record,
            CancellationToken cancellationToken)
        {
            if (!Uri.TryCreate(task.Url, UriKind.Absolute, out var targetUri) ||
                !targetUri.Host.Contains("zaiko.io", StringComparison.OrdinalIgnoreCase))
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.InvalidTarget,
                    Message = $"无效的 Zaiko 链接: {task.Url}"
                };
            }

            var (cookieContainer, jsonBackingPath, hasCookie, sessionUserAgent) = _sessionManager.GetSession(task);
            if (!hasCookie)
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.Unauthorized,
                    Message = "未检测到 Zaiko 登录 Cookie，请在配置程序中点击「登录 Zaiko」或配置 Cookie"
                };
            }

            var effectiveUserAgent = string.IsNullOrWhiteSpace(sessionUserAgent) ? BrowserUserAgent : sessionUserAgent;

            var cookiesForTarget = cookieContainer.GetCookies(targetUri).Count;
            _logger.LogDebug(
                "[{Name}] 探测 Zaiko 页面: Url={Url}, 匹配 Cookie 数={Count}",
                task.Name,
                targetUri.AbsoluteUri,
                cookiesForTarget);

            using var handler = CreateHttpHandler(cookieContainer);
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };

            try
            {
                var effectiveStreamUri = targetUri;

                // 若用户填的是活动售票页（如 https://xxx.zaiko.io/e/slug），该页面即便已购票也会跳转至 /_buy/...；
                // 先尝试从页面里提取观看/电子票链接，提取不到则明确提示用户改填「我的门票」里的 /event/.../stream/... 或 /account/eticket/...
                if (ZaikoMetadataExtractor.IsStorefrontUrl(targetUri))
                {
                    var storePage = await DownloadPageAsync(client, targetUri, referer: "https://zaiko.io/", effectiveUserAgent, treatBuyRedirectAsNoTicket: false, cancellationToken);
                    _sessionManager.PersistUpdatedCookies(cookieContainer, jsonBackingPath);

                    if (storePage.FailureResult != null)
                    {
                        return storePage.FailureResult;
                    }

                    var discoveredLink = ZaikoMetadataExtractor.TryExtractWatchLinkFromStorefrontHtml(storePage.Html!);
                    if (!string.IsNullOrWhiteSpace(discoveredLink))
                    {
                        effectiveStreamUri = new Uri(discoveredLink);
                        _logger.LogInformation("[{Name}] 已从活动页自动解析出观看链接: {Url}", task.Name, effectiveStreamUri.AbsoluteUri);
                    }
                    else
                    {
                        return new OneTimeProbeResult
                        {
                            State = OneTimeProbeState.InvalidTarget,
                            Message = "当前填写的是 Zaiko 活动售票页链接（/e/...），该页面即便已购票也会跳转到 /_buy/。请前往 Zaiko「我的门票（アカウント → チケット）」进入该演出，复制观看页链接（https://zaiko.io/event/.../stream/...）或电子票链接（https://zaiko.io/account/eticket/...）填入。"
                        };
                    }
                }

                // Step 0：如用户粘贴的是电子票链接（/account/eticket/...），先解析出实际的 /event/.../stream/... 观看页 URL
                if (ZaikoMetadataExtractor.IsETicketUrl(effectiveStreamUri))
                {
                    var ticketPage = await DownloadPageAsync(client, effectiveStreamUri, referer: "https://zaiko.io/", effectiveUserAgent, treatBuyRedirectAsNoTicket: true, cancellationToken);
                    _sessionManager.PersistUpdatedCookies(cookieContainer, jsonBackingPath);

                    if (ticketPage.FailureResult != null)
                    {
                        return ticketPage.FailureResult;
                    }

                    var resolvedStreamUrl = ZaikoMetadataExtractor.ExtractStreamUrlFromETicketHtml(ticketPage.Html!, ticketPage.FinalUri!);
                    if (string.IsNullOrWhiteSpace(resolvedStreamUrl))
                    {
                        return new OneTimeProbeResult
                        {
                            State = OneTimeProbeState.InvalidTarget,
                            Message = "未能从 Zaiko 电子票页面提取到观看流链接，请改填 /event/.../stream/... 链接"
                        };
                    }

                    effectiveStreamUri = new Uri(resolvedStreamUrl);
                    _logger.LogInformation("[{Name}] 已从 Zaiko 电子票页解析出观看页: {Url}", task.Name, effectiveStreamUri.AbsoluteUri);
                }

                // Step 1：请求活动观看页，解析 Inertia props.streamAccess.videoSource（或旧版 <stream-page :stream-access>）
                var streamPage = await DownloadPageAsync(client, effectiveStreamUri, referer: "https://zaiko.io/", effectiveUserAgent, treatBuyRedirectAsNoTicket: true, cancellationToken);
                _sessionManager.PersistUpdatedCookies(cookieContainer, jsonBackingPath);

                if (streamPage.FailureResult != null)
                {
                    return streamPage.FailureResult;
                }

                var streamPageInfo = ZaikoMetadataExtractor.ExtractStreamPageInfo(streamPage.Html!, streamPage.FinalUri!);
                if (streamPageInfo.LooksUnauthorized)
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.Unauthorized,
                        Message = "Zaiko 登录态已失效（页面跳转至登录页），请在配置程序中重新登录 Zaiko"
                    };
                }

                if (streamPageInfo.LooksNoTicket)
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.NoTicket,
                        Message = "当前 Zaiko 账号未持有本场次门票（页面跳转至购票页 /_buy/）"
                    };
                }

                if (string.IsNullOrWhiteSpace(streamPageInfo.PlayerUrl))
                {
                    _logger.LogDebug(
                        "[{Name}] Zaiko 观看页返回 200 (FinalUri={Uri}, HtmlLen={Len}, {Summary})，尚未释放播放器 videoSource",
                        task.Name,
                        streamPage.FinalUri!.AbsoluteUri,
                        streamPage.Html!.Length,
                        streamPageInfo.DiagnosticPropsSummary ?? "no-props");
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.Waiting,
                        ResolvedMediaId = streamPageInfo.StreamId ?? record.ResolvedMediaId,
                        Title = streamPageInfo.Title,
                        DetectedStartTime = streamPageInfo.ScheduledStart,
                        Message = streamPageInfo.ScheduledStart.HasValue
                            ? $"鉴权已通过，活动尚未开放播放器（官方开演时间 {PlatformTimeParser.FormatJstAndLocal(streamPageInfo.ScheduledStart.Value)}），静默等待至开演前窗口"
                            : "鉴权已通过，但页面尚未释放播放器入口，继续候场等待"
                    };
                }

                // Step 2：携带 Referer: https://zaiko.io/ 请求播放器子页（如 https://live.zaiko.services/...），解析 player-data / event_info
                var playerUri = new Uri(streamPageInfo.PlayerUrl);
                var playerPage = await DownloadPageAsync(client, playerUri, referer: "https://zaiko.io/", effectiveUserAgent, treatBuyRedirectAsNoTicket: true, cancellationToken);
                _sessionManager.PersistUpdatedCookies(cookieContainer, jsonBackingPath);

                if (playerPage.FailureResult != null)
                {
                    return playerPage.FailureResult;
                }

                var playerInfo = ZaikoMetadataExtractor.ExtractPlayerInfo(playerPage.Html!, playerPage.FinalUri!);
                if (playerInfo.IsDrm)
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.DrmProtected,
                        ResolvedMediaId = streamPageInfo.StreamId ?? record.ResolvedMediaId,
                        Title = playerInfo.Title ?? streamPageInfo.Title,
                        Message = "该 Zaiko 场次受 DRM 保护，无法录制"
                    };
                }

                var mappedState = MapPlayerStatus(playerInfo.Status);
                var title = playerInfo.Title ?? streamPageInfo.Title;
                var mediaId = streamPageInfo.StreamId ?? record.ResolvedMediaId;

                if (mappedState != OneTimeProbeState.Live && mappedState != OneTimeProbeState.VodAvailable)
                {
                    return new OneTimeProbeResult
                    {
                        State = mappedState,
                        ResolvedMediaId = mediaId,
                        Title = title,
                        DetectedStartTime = streamPageInfo.ScheduledStart,
                        Message = BuildStatusMessage(mappedState, playerInfo.Status, title, streamPageInfo.ScheduledStart)
                    };
                }

                // Step 3：构造播放器域 Origin/Referer（默认 https://live.zaiko.services），获取带签名的 .m3u8 播放地址
                var playerHeaders = BuildPlayerHeaders(playerPage.FinalUri!, effectiveUserAgent);
                string? m3u8Url = null;
                string? jwtPathRoot = null;
                DateTimeOffset? tokenExpiresAt = null;
                string? refreshApiUrl = null;

                if (playerInfo.IsJwtProtected && !string.IsNullOrWhiteSpace(playerInfo.JwtTokenUrl))
                {
                    refreshApiUrl = playerInfo.JwtTokenUrl;
                    var jwtPlayback = await FetchJwtPlaybackAsync(client, new Uri(refreshApiUrl), playerHeaders, cancellationToken);
                    _sessionManager.PersistUpdatedCookies(cookieContainer, jsonBackingPath);

                    if (jwtPlayback.IsUnauthorized)
                    {
                        return new OneTimeProbeResult
                        {
                            State = OneTimeProbeState.Unauthorized,
                            ResolvedMediaId = mediaId,
                            Title = title,
                            Message = jwtPlayback.ErrorMessage ?? "请求 Zaiko jwt_token_url 返回 401/403，请重新登录或核对票权"
                        };
                    }

                    if (jwtPlayback.Info == null)
                    {
                        return new OneTimeProbeResult
                        {
                            State = OneTimeProbeState.TransientError,
                            ResolvedMediaId = mediaId,
                            Title = title,
                            Message = jwtPlayback.ErrorMessage ?? "未能从 jwt_token_url 解析出 playback_url"
                        };
                    }

                    m3u8Url = jwtPlayback.Info.PlaybackUrl;
                    jwtPathRoot = jwtPlayback.Info.JwtPathRoot;
                    tokenExpiresAt = jwtPlayback.Info.ExpiresAt;

                    // 缓存轻量刷新上下文，录制中可直接请求 jwt_token_url 热刷新，无需重载三层 HTML
                    _refreshContexts[task.Id] = new CachedRefreshContext
                    {
                        JwtTokenUrl = refreshApiUrl,
                        PlayerHeaders = playerHeaders
                    };
                }
                else if (!string.IsNullOrWhiteSpace(playerInfo.EndpointUrl))
                {
                    var analyzed = ZaikoMetadataExtractor.AnalyzePlaybackUrl(playerInfo.EndpointUrl);
                    m3u8Url = analyzed.PlaybackUrl;
                    jwtPathRoot = analyzed.JwtPathRoot;
                    tokenExpiresAt = analyzed.ExpiresAt;
                }

                if (string.IsNullOrWhiteSpace(m3u8Url))
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.Waiting,
                        ResolvedMediaId = mediaId,
                        Title = title,
                        Message = $"Zaiko 状态为 {playerInfo.Status}，但尚未下发 m3u8 播放地址，继续等待"
                    };
                }

                return new OneTimeProbeResult
                {
                    State = mappedState,
                    Protocol = StreamProtocol.Hls,
                    StreamUrl = m3u8Url,
                    RefreshApiUrl = refreshApiUrl,
                    JwtPathRoot = jwtPathRoot,
                    Headers = playerHeaders,
                    ResolvedMediaId = mediaId,
                    Title = title,
                    TokenExpiresAt = tokenExpiresAt,
                    Message = BuildStatusMessage(mappedState, playerInfo.Status, title, streamPageInfo.ScheduledStart)
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[{Name}] 探测 Zaiko 页面状态失败", task.Name);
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
            // 优先使用缓存的 jwt_token_url 轻量化直接刷新（与浏览器/ZaikoFD 一致）
            if (_refreshContexts.TryGetValue(task.Id, out var ctx) && !string.IsNullOrWhiteSpace(ctx.JwtTokenUrl))
            {
                try
                {
                    var (cookieContainer, jsonBackingPath, hasCookie, _) = _sessionManager.GetSession(task);
                    if (hasCookie)
                    {
                        using var handler = CreateHttpHandler(cookieContainer);
                        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };

                        var jwtResult = await FetchJwtPlaybackAsync(client, new Uri(ctx.JwtTokenUrl), ctx.PlayerHeaders, cancellationToken);
                        _sessionManager.PersistUpdatedCookies(cookieContainer, jsonBackingPath);

                        if (jwtResult.Info != null && !string.IsNullOrWhiteSpace(jwtResult.Info.PlaybackUrl))
                        {
                            return new OneTimeProbeResult
                            {
                                State = OneTimeProbeState.Live,
                                Protocol = StreamProtocol.Hls,
                                StreamUrl = jwtResult.Info.PlaybackUrl,
                                RefreshApiUrl = ctx.JwtTokenUrl,
                                JwtPathRoot = jwtResult.Info.JwtPathRoot,
                                TokenExpiresAt = jwtResult.Info.ExpiresAt,
                                Headers = ctx.PlayerHeaders,
                                ResolvedMediaId = record.ResolvedMediaId
                            };
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "[{Name}] 直接调用 jwt_token_url 刷新失败，回退至完整页面重载刷新", task.Name);
                }
            }

            // 回退：重新走完整三步链路获取新的 jwt_token_url 与 playback_url
            var fullProbe = await ProbeAsync(task, record, cancellationToken);
            return !string.IsNullOrWhiteSpace(fullProbe.StreamUrl) ? fullProbe : null;
        }

        private async Task<PageDownloadResult> DownloadPageAsync(
            HttpClient client,
            Uri uri,
            string referer,
            string userAgent,
            bool treatBuyRedirectAsNoTicket,
            CancellationToken cancellationToken)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            req.Headers.TryAddWithoutValidation("Accept-Language", "ja,zh-CN;q=0.9,en;q=0.8");
            req.Headers.TryAddWithoutValidation("Referer", referer);

            using var resp = await client.SendAsync(req, cancellationToken);
            var finalUri = resp.RequestMessage?.RequestUri ?? uri;

            if (ZaikoMetadataExtractor.IsLoginRedirect(finalUri))
            {
                return new PageDownloadResult
                {
                    FailureResult = new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.Unauthorized,
                        Message = "Zaiko 登录态已失效（已跳转至登录页），请在配置程序中重新登录 Zaiko"
                    }
                };
            }

            if (treatBuyRedirectAsNoTicket && ZaikoMetadataExtractor.IsNoTicketRedirect(finalUri))
            {
                return new PageDownloadResult
                {
                    FailureResult = new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.NoTicket,
                        Message = $"当前 Zaiko 账号未持有该演出门票（{uri.AbsoluteUri} -> {finalUri.AbsoluteUri}）"
                    }
                };
            }

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new PageDownloadResult
                {
                    FailureResult = new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.Unauthorized,
                        Message = $"访问 {uri.Host} 返回 HTTP {(int)resp.StatusCode}，请检查登录态或票权"
                    }
                };
            }

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new PageDownloadResult
                {
                    FailureResult = new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.InvalidTarget,
                        Message = $"Zaiko 页面不存在（HTTP 404）: {uri.AbsoluteUri}"
                    }
                };
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new PageDownloadResult
                {
                    FailureResult = new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.TransientError,
                        Message = $"访问 {uri.Host} 返回 HTTP {(int)resp.StatusCode}"
                    }
                };
            }

            var html = await resp.Content.ReadAsStringAsync(cancellationToken);
            return new PageDownloadResult { Html = html, FinalUri = finalUri };
        }

        private async Task<JwtApiResult> FetchJwtPlaybackAsync(
            HttpClient client,
            Uri jwtTokenUri,
            Dictionary<string, string> playerHeaders,
            CancellationToken cancellationToken)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, jwtTokenUri);
            foreach (var kv in playerHeaders)
            {
                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            }
            req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");

            using var resp = await client.SendAsync(req, cancellationToken);
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new JwtApiResult
                {
                    IsUnauthorized = true,
                    ErrorMessage = $"jwt_token_url 返回 HTTP {(int)resp.StatusCode}"
                };
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new JwtApiResult
                {
                    ErrorMessage = $"jwt_token_url 返回 HTTP {(int)resp.StatusCode}"
                };
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken);
            var parsed = ZaikoMetadataExtractor.ExtractPlaybackFromJwtApiJson(json);
            return new JwtApiResult
            {
                Info = parsed,
                ErrorMessage = parsed == null ? "jwt_token_url 响应中缺少 playback_url" : null
            };
        }

        private static Dictionary<string, string> BuildPlayerHeaders(Uri playerUri, string userAgent)
        {
            var origin = playerUri.Host.Contains("zaiko", StringComparison.OrdinalIgnoreCase)
                ? $"{playerUri.Scheme}://{playerUri.Host}"
                : "https://live.zaiko.services";

            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["User-Agent"] = userAgent,
                ["Origin"] = origin,
                ["Referer"] = origin + "/",
                ["Accept-Language"] = "ja,zh-CN;q=0.9,en;q=0.8"
            };
        }

        private HttpClientHandler CreateHttpHandler(CookieContainer cookieContainer)
        {
            var handler = new HttpClientHandler
            {
                UseCookies = true,
                CookieContainer = cookieContainer,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                AllowAutoRedirect = true
            };

            var proxyUrl = _configuration["proxy"];
            if (!string.IsNullOrWhiteSpace(proxyUrl))
            {
                handler.Proxy = new WebProxy(proxyUrl);
                handler.UseProxy = true;
            }

            return handler;
        }

        private static OneTimeProbeState MapPlayerStatus(string? rawStatus)
        {
            return rawStatus?.Trim().ToLowerInvariant() switch
            {
                "live" => OneTimeProbeState.Live,
                "vod" => OneTimeProbeState.VodAvailable,
                "waiting" or "archiving" or "disconnected" or "live_to_disconnected" => OneTimeProbeState.Waiting,
                "cancelled" or "deleted" or "deleting" or "error" => OneTimeProbeState.Ended,
                _ => OneTimeProbeState.Waiting
            };
        }

        private static string BuildStatusMessage(OneTimeProbeState state, string? rawStatus, string? title, DateTimeOffset? scheduledStart)
        {
            var prefix = string.IsNullOrWhiteSpace(title) ? "Zaiko" : $"Zaiko ({title})";
            return state switch
            {
                OneTimeProbeState.Live => $"{prefix} 直播流已就绪 (status={rawStatus})",
                OneTimeProbeState.VodAvailable => $"{prefix} 回放流已就绪 (status={rawStatus})",
                OneTimeProbeState.Ended => $"{prefix} 活动已结束或取消 (status={rawStatus})",
                _ when string.Equals(rawStatus, "archiving", StringComparison.OrdinalIgnoreCase) =>
                    $"{prefix} 回放正在服务端转码中 (status=archiving)，继续等待",
                _ when scheduledStart.HasValue =>
                    $"{prefix} 鉴权通过，候场等待开演（官方开演 {PlatformTimeParser.FormatJstAndLocal(scheduledStart.Value)}）",
                _ => $"{prefix} 鉴权通过，候场等待中 (status={rawStatus ?? "waiting"})"
            };
        }

        private sealed class CachedRefreshContext
        {
            public string JwtTokenUrl { get; init; } = string.Empty;
            public Dictionary<string, string> PlayerHeaders { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class PageDownloadResult
        {
            public string? Html { get; init; }
            public Uri? FinalUri { get; init; }
            public OneTimeProbeResult? FailureResult { get; init; }
        }

        private sealed class JwtApiResult
        {
            public ZaikoJwtPlaybackInfo? Info { get; init; }
            public bool IsUnauthorized { get; init; }
            public string? ErrorMessage { get; init; }
        }
    }
}
