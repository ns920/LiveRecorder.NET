using LiveRecorder.NET.IServices;
using LiveRecorder.NET.Models.OneTime;
using LiveRecorder.NET.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LiveRecorder.NET.Plugins.OneTime
{
    /// <summary>
    /// Zaiko 一次性录制提供者（纯 C# 会话保活 + 开播前鉴权预检 + 候场/Live/VOD 解析 + 短时效 Token 热刷新）。
    /// </summary>
    public class ZaikoProvider : IOneTimePlatformProvider, IHasCookieContainer
    {
        public string PlatformType => "zaiko";

        private readonly ZaikoSessionManager _sessionManager;
        private readonly IConfiguration _configuration;
        private readonly ILogger<ZaikoProvider> _logger;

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

            var (cookieContainer, jsonBackingPath, hasCookie) = _sessionManager.GetSession(task);
            if (!hasCookie)
            {
                return new OneTimeProbeResult
                {
                    State = OneTimeProbeState.Unauthorized,
                    Message = "未检测到 Zaiko 登录 Cookie，请在配置程序中点击「登录 Zaiko」或配置 Cookie"
                };
            }

            using var handler = CreateHttpHandler(cookieContainer);
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };

            var baseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
                ["Accept-Language"] = "ja,zh-CN;q=0.9,en;q=0.8",
                ["Referer"] = targetUri.AbsoluteUri,
                ["Origin"] = $"{targetUri.Scheme}://{targetUri.Host}"
            };

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, targetUri);
                req.Headers.TryAddWithoutValidation("User-Agent", baseHeaders["User-Agent"]);
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
                req.Headers.TryAddWithoutValidation("Accept-Language", baseHeaders["Accept-Language"]);

                using var resp = await client.SendAsync(req, cancellationToken);
                _sessionManager.PersistUpdatedCookies(cookieContainer, jsonBackingPath);

                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.Unauthorized,
                        Message = $"访问 Zaiko 页面返回 HTTP {(int)resp.StatusCode}，请重新登录 Zaiko 或检查票权"
                    };
                }

                if (resp.StatusCode == HttpStatusCode.NotFound)
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.InvalidTarget,
                        Message = "Zaiko 演出页面不存在（HTTP 404）"
                    };
                }

                var finalUri = resp.RequestMessage?.RequestUri ?? targetUri;
                var html = await resp.Content.ReadAsStringAsync(cancellationToken);

                var pageInfo = ZaikoMetadataExtractor.ExtractFromHtml(html, finalUri);
                if (pageInfo.LooksUnauthorized)
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.Unauthorized,
                        Message = "Zaiko 登录态已失效（已跳转至登录页），请在配置程序中重新登录 Zaiko"
                    };
                }

                if (pageInfo.LooksNoTicket)
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.NoTicket,
                        Message = "当前 Zaiko 账号未持有该场次门票，请核对登录账号或链接"
                    };
                }

                if (pageInfo.IsDrm)
                {
                    return new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.DrmProtected,
                        Message = "该 Zaiko 场次受 DRM 保护，无法通过原生流录制"
                    };
                }

                string? playlistUrl = pageInfo.DirectM3u8Url;
                string? rawStatus = pageInfo.RawStatus;
                DateTimeOffset? tokenExpiresAt = ZaikoMetadataExtractor.TryExtractExpiration(playlistUrl);

                // 如果页面提供了独立的 stream-meta / playback 元数据端点，继续请求获取最新状态与带签名 HLS 地址
                if (!string.IsNullOrWhiteSpace(pageInfo.StreamMetaEndpoint))
                {
                    var metaFetch = await FetchMetaEndpointAsync(
                        client,
                        new Uri(pageInfo.StreamMetaEndpoint),
                        finalUri,
                        cookieContainer,
                        pageInfo.AccessToken,
                        baseHeaders["User-Agent"],
                        cancellationToken);

                    _sessionManager.PersistUpdatedCookies(cookieContainer, jsonBackingPath);

                    if (metaFetch.IsUnauthorized)
                    {
                        return new OneTimeProbeResult
                        {
                            State = OneTimeProbeState.Unauthorized,
                            Message = metaFetch.ErrorMessage ?? "Zaiko 流元数据接口鉴权失败（401/403）"
                        };
                    }

                    if (metaFetch.Extraction != null)
                    {
                        if (metaFetch.Extraction.IsDrm)
                        {
                            return new OneTimeProbeResult
                            {
                                State = OneTimeProbeState.DrmProtected,
                                Message = "Zaiko 流元数据声明启用了 DRM 保护，无法录制"
                            };
                        }

                        if (!string.IsNullOrWhiteSpace(metaFetch.Extraction.RawStatus))
                        {
                            rawStatus = metaFetch.Extraction.RawStatus;
                        }
                        if (!string.IsNullOrWhiteSpace(metaFetch.Extraction.PlaylistUrl))
                        {
                            playlistUrl = metaFetch.Extraction.PlaylistUrl;
                            tokenExpiresAt = metaFetch.Extraction.TokenExpiresAt ?? ZaikoMetadataExtractor.TryExtractExpiration(playlistUrl);
                        }
                    }
                }

                var state = MapZaikoStatus(rawStatus, !string.IsNullOrWhiteSpace(playlistUrl));
                if (state == OneTimeProbeState.Waiting && string.IsNullOrWhiteSpace(rawStatus) && string.IsNullOrWhiteSpace(playlistUrl))
                {
                    _logger.LogDebug(
                        "[{Name}] Zaiko 页面未直接匹配到 m3u8 或 stream-meta（FinalUri={Uri}, HtmlLength={Len}），按候场等待处理",
                        task.Name,
                        finalUri.AbsoluteUri,
                        html.Length);
                }

                return new OneTimeProbeResult
                {
                    State = state,
                    Protocol = !string.IsNullOrWhiteSpace(playlistUrl) ? StreamProtocol.Hls : StreamProtocol.None,
                    StreamUrl = playlistUrl,
                    Headers = baseHeaders,
                    ResolvedMediaId = pageInfo.StreamId ?? record.ResolvedMediaId,
                    Title = pageInfo.Title,
                    TokenExpiresAt = tokenExpiresAt,
                    Message = BuildStatusMessage(state, rawStatus, pageInfo.Title)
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
            var probe = await ProbeAsync(task, record, cancellationToken);
            if (!string.IsNullOrWhiteSpace(probe.StreamUrl))
            {
                return probe;
            }
            return null;
        }

        private async Task<MetaEndpointFetchResult> FetchMetaEndpointAsync(
            HttpClient client,
            Uri metaUri,
            Uri pageUri,
            CookieContainer cookieContainer,
            string? accessToken,
            string userAgent,
            CancellationToken cancellationToken)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, metaUri);
            req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
            req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
            req.Headers.TryAddWithoutValidation("Referer", pageUri.AbsoluteUri);
            req.Headers.TryAddWithoutValidation("Origin", $"{pageUri.Scheme}://{pageUri.Host}");

            var xsrf = ZaikoSessionManager.TryGetXsrfToken(cookieContainer, pageUri);
            if (!string.IsNullOrWhiteSpace(xsrf))
            {
                req.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", xsrf);
            }

            if (!string.IsNullOrWhiteSpace(accessToken))
            {
                req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {accessToken}");
            }

            using var resp = await client.SendAsync(req, cancellationToken);
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new MetaEndpointFetchResult
                {
                    IsUnauthorized = true,
                    ErrorMessage = $"Zaiko 元数据接口返回 HTTP {(int)resp.StatusCode}"
                };
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new MetaEndpointFetchResult
                {
                    ErrorMessage = $"Zaiko 元数据接口返回 HTTP {(int)resp.StatusCode}"
                };
            }

            var json = await resp.Content.ReadAsStringAsync(cancellationToken);
            return new MetaEndpointFetchResult
            {
                Extraction = ZaikoMetadataExtractor.ExtractFromMetaJson(json, metaUri)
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

        private static OneTimeProbeState MapZaikoStatus(string? rawStatus, bool hasPlaylist)
        {
            var s = rawStatus?.Trim().ToLowerInvariant() ?? string.Empty;

            if (s is "vod" or "archive" or "archived" or "on_demand" or "ondemand" or "replay")
            {
                return hasPlaylist ? OneTimeProbeState.VodAvailable : OneTimeProbeState.Waiting;
            }

            if (s is "live" or "streaming" or "broadcasting" or "active" or "playing")
            {
                return hasPlaylist ? OneTimeProbeState.Live : OneTimeProbeState.Waiting;
            }

            if (s is "ended" or "finished" or "closed" or "expired" or "deleted" or "after_archive")
            {
                return OneTimeProbeState.Ended;
            }

            if (s is "waiting" or "before_stream" or "upcoming" or "scheduled" or "standby" or "preparing" or "processing" or "converting")
            {
                return OneTimeProbeState.Waiting;
            }

            // 未显式返回状态字段但直接提取到可用 m3u8 时，交由 NativeHlsRecorderService 根据清单是否含 #EXT-X-ENDLIST 自动走 Live 或 VOD
            if (hasPlaylist)
            {
                return OneTimeProbeState.Live;
            }

            return OneTimeProbeState.Waiting;
        }

        private static string BuildStatusMessage(OneTimeProbeState state, string? rawStatus, string? title)
        {
            var prefix = string.IsNullOrWhiteSpace(title) ? "Zaiko" : $"Zaiko ({title})";
            return state switch
            {
                OneTimeProbeState.Live => $"{prefix} 直播流已就绪 (status={rawStatus ?? "live"})",
                OneTimeProbeState.VodAvailable => $"{prefix} 回放流已就绪 (status={rawStatus ?? "vod"})",
                OneTimeProbeState.Ended => $"{prefix} 活动已结束 (status={rawStatus ?? "ended"})",
                _ => $"{prefix} 鉴权通过，候场等待中 (status={rawStatus ?? "waiting"})"
            };
        }

        private sealed class MetaEndpointFetchResult
        {
            public bool IsUnauthorized { get; init; }
            public string? ErrorMessage { get; init; }
            public ZaikoMetaApiExtraction? Extraction { get; init; }
        }
    }
}
