using LiveRecorder.NET.Models.OneTime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace LiveRecorder.NET.Services.Recording
{
    public sealed class HlsRecordingRequest
    {
        public string TaskId { get; init; } = string.Empty;
        public string TaskName { get; init; } = string.Empty;
        public string Quality { get; init; } = "high";
        public string PlaylistUrl { get; init; } = string.Empty;
        public string? AudioPlaylistUrl { get; init; }
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public string? CookieHeader { get; init; }
        public CookieContainer? CookieContainer { get; init; }
        public string WorkDirectory { get; init; } = string.Empty;
        public int PartIndex { get; init; } = 1;
        public int TokenRefreshSeconds { get; init; } = 240;
        public DateTimeOffset? InitialTokenExpiresAt { get; init; }
        public string? InitialJwtPathRoot { get; init; }
        public Func<M3u8Segment, bool>? ShouldSkipSegment { get; init; }
        public Func<bool, CancellationToken, Task<OneTimeProbeResult?>>? RefreshStreamAsync { get; init; }
    }

    /// <summary>
    /// 纯 C# 原生 HLS（Live 滑窗 + VOD 并发断点续传）录制引擎，支持 AES-128 解密、音视频分离轨、DRM 检测与 Token 热刷新。
    /// </summary>
    public class NativeHlsRecorderService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<NativeHlsRecorderService> _logger;

        public NativeHlsRecorderService(IConfiguration configuration, ILogger<NativeHlsRecorderService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public async Task<RecordingSegmentResult> RecordAsync(HlsRecordingRequest request, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.PlaylistUrl))
            {
                return new RecordingSegmentResult
                {
                    Reason = RecordingStopReason.NoDataReceived,
                    DiagnosticMessage = "HLS 清单地址为空"
                };
            }

            Directory.CreateDirectory(request.WorkDirectory);

            using var handler = CreateHttpHandler(request.CookieContainer);
            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };

            var state = new MutableStreamState
            {
                Headers = new Dictionary<string, string>(request.Headers, StringComparer.OrdinalIgnoreCase),
                CookieHeader = request.CookieHeader,
                CurrentJwtPathRoot = request.InitialJwtPathRoot,
                NextRefreshAtUtc = ComputeNextRefreshUtc(request.InitialTokenExpiresAt, request.TokenRefreshSeconds)
            };

            // 1. 解析入口清单（Master 或 Media）
            var initialFetch = await FetchPlaylistWithRefreshAsync(
                client,
                new Uri(request.PlaylistUrl),
                state,
                request,
                isAudioTrack: false,
                cancellationToken);

            if (initialFetch.StopReason.HasValue)
            {
                return new RecordingSegmentResult
                {
                    Reason = initialFetch.StopReason.Value,
                    DiagnosticMessage = initialFetch.ErrorMessage
                };
            }

            var initialPlaylist = initialFetch.Playlist!;
            Uri mediaUri;
            Uri? audioUri = string.IsNullOrWhiteSpace(request.AudioPlaylistUrl) ? null : new Uri(request.AudioPlaylistUrl);

            if (initialPlaylist.IsMaster)
            {
                var variant = initialPlaylist.SelectVariant(request.Quality);
                if (variant == null)
                {
                    return new RecordingSegmentResult
                    {
                        Reason = RecordingStopReason.NoDataReceived,
                        DiagnosticMessage = "Master M3U8 中未找到可用视频流"
                    };
                }

                mediaUri = variant.Uri;
                var audioRendition = initialPlaylist.SelectAudioRendition(variant);
                if (audioUri == null && audioRendition?.Uri != null)
                {
                    audioUri = audioRendition.Uri;
                    _logger.LogInformation("[{Name}] 检测到独立音轨 ({AudioName})，将同步录制并在结束后无损合流", request.TaskName, audioRendition.Name);
                }

                _logger.LogInformation(
                    "[{Name}] 已选择画质流: {Width}x{Height} ({Bandwidth} bps)",
                    request.TaskName,
                    variant.Width,
                    variant.Height,
                    variant.Bandwidth);

                var mediaFetch = await FetchPlaylistWithRefreshAsync(
                    client,
                    mediaUri,
                    state,
                    request,
                    isAudioTrack: false,
                    cancellationToken);

                if (mediaFetch.StopReason.HasValue)
                {
                    return new RecordingSegmentResult
                    {
                        Reason = mediaFetch.StopReason.Value,
                        DiagnosticMessage = mediaFetch.ErrorMessage
                    };
                }

                initialPlaylist = mediaFetch.Playlist!;
                mediaUri = mediaFetch.ResolvedUri!;
            }
            else
            {
                mediaUri = initialFetch.ResolvedUri!;
            }

            if (initialPlaylist.IsDrmProtected)
            {
                return new RecordingSegmentResult
                {
                    Reason = RecordingStopReason.DrmProtected,
                    DiagnosticMessage = initialPlaylist.DrmReason ?? "流受 DRM 保护"
                };
            }

            state.VideoMediaUri = mediaUri;
            state.AudioMediaUri = audioUri;

            var isVod = initialPlaylist.IsVod;
            var extension = DetectSegmentExtension(initialPlaylist);
            var videoOutputPath = Path.Combine(request.WorkDirectory, $"part{request.PartIndex:D2}{extension}");
            string? audioOutputPath = audioUri != null
                ? Path.Combine(request.WorkDirectory, $"part{request.PartIndex:D2}_audio.m4a")
                : null;

            _logger.LogInformation(
                "[{Name}] 启动原生 HLS {Mode} 录制 (分段 #{Part}, 扩展名 {Ext})",
                request.TaskName,
                isVod ? "VOD 回放" : "Live 实时",
                request.PartIndex,
                extension);

            if (audioUri != null && audioOutputPath != null)
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var videoTask = isVod
                    ? RecordVodTrackAsync(client, request, state, initialPlaylist, videoOutputPath, isAudioTrack: false, linkedCts.Token)
                    : RecordLiveTrackAsync(client, request, state, initialPlaylist, videoOutputPath, isAudioTrack: false, linkedCts.Token);

                var audioTask = RecordSecondaryAudioTrackAsync(client, request, state, audioUri, audioOutputPath, isVod, linkedCts.Token);

                var videoResult = await videoTask;
                // 视频结束后给音轨短暂收尾机会再取消
                if (!audioTask.IsCompleted)
                {
                    var finished = await Task.WhenAny(audioTask, Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None));
                    if (finished != audioTask)
                    {
                        linkedCts.Cancel();
                    }
                }

                RecordingSegmentResult audioResult;
                try
                {
                    audioResult = await audioTask;
                }
                catch (OperationCanceledException)
                {
                    audioResult = new RecordingSegmentResult
                    {
                        Reason = RecordingStopReason.CompletedNormally,
                        OutputPath = audioOutputPath,
                        BytesWritten = File.Exists(audioOutputPath) ? new FileInfo(audioOutputPath).Length : 0
                    };
                }

                return new RecordingSegmentResult
                {
                    Reason = videoResult.Reason,
                    OutputPath = videoResult.OutputPath,
                    AudioOutputPath = audioResult.BytesWritten > 0 ? audioOutputPath : null,
                    BytesWritten = videoResult.BytesWritten + audioResult.BytesWritten,
                    Duration = videoResult.Duration,
                    SegmentsDownloaded = videoResult.SegmentsDownloaded,
                    SegmentsMissed = videoResult.SegmentsMissed,
                    DiagnosticMessage = videoResult.DiagnosticMessage
                };
            }

            return isVod
                ? await RecordVodTrackAsync(client, request, state, initialPlaylist, videoOutputPath, isAudioTrack: false, cancellationToken)
                : await RecordLiveTrackAsync(client, request, state, initialPlaylist, videoOutputPath, isAudioTrack: false, cancellationToken);
        }

        private async Task<RecordingSegmentResult> RecordSecondaryAudioTrackAsync(
            HttpClient client,
            HlsRecordingRequest request,
            MutableStreamState state,
            Uri audioUri,
            string audioOutputPath,
            bool isVod,
            CancellationToken cancellationToken)
        {
            var audioFetch = await FetchPlaylistWithRefreshAsync(client, audioUri, state, request, isAudioTrack: true, cancellationToken);
            if (audioFetch.StopReason.HasValue || audioFetch.Playlist == null)
            {
                return new RecordingSegmentResult
                {
                    Reason = audioFetch.StopReason ?? RecordingStopReason.NetworkInterrupted,
                    DiagnosticMessage = audioFetch.ErrorMessage
                };
            }

            state.AudioMediaUri = audioFetch.ResolvedUri!;
            return isVod
                ? await RecordVodTrackAsync(client, request, state, audioFetch.Playlist, audioOutputPath, isAudioTrack: true, cancellationToken)
                : await RecordLiveTrackAsync(client, request, state, audioFetch.Playlist, audioOutputPath, isAudioTrack: true, cancellationToken);
        }

        private async Task<RecordingSegmentResult> RecordLiveTrackAsync(
            HttpClient client,
            HlsRecordingRequest request,
            MutableStreamState state,
            M3u8Playlist initialPlaylist,
            string outputPath,
            bool isAudioTrack,
            CancellationToken cancellationToken)
        {
            var startedAt = DateTime.UtcNow;
            var keyCache = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
            var seenSequences = new HashSet<long>();
            var recentUris = new Queue<string>();
            var recentUriSet = new HashSet<string>(StringComparer.Ordinal);

            long totalBytes = 0;
            double totalDuration = 0;
            int downloadedCount = 0;
            int missedCount = 0;
            int consecutiveEmptyPolls = 0;
            int consecutiveErrors = 0;
            var lastProgressLogUtc = DateTime.UtcNow;
            var lastSegmentWrittenUtc = DateTime.UtcNow;
            Uri? writtenInitMapUri = null;
            var currentPlaylist = initialPlaylist;
            var stopReason = RecordingStopReason.CompletedNormally;
            string? diagnostic = null;

            await using var fileStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024, useAsync: true);

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    // 1. 主动预刷新短时效 Token（如 Zaiko）
                    if (request.RefreshStreamAsync != null && DateTime.UtcNow >= state.NextRefreshAtUtc)
                    {
                        await TryRefreshStreamStateAsync(client, request, state, force: false, cancellationToken);
                    }

                    // 2. 处理当前清单中的新分片
                    var newSegments = new List<M3u8Segment>();
                    foreach (var seg in currentPlaylist.Segments)
                    {
                        if (request.ShouldSkipSegment?.Invoke(seg) == true)
                        {
                            seenSequences.Add(seg.Sequence);
                            continue;
                        }

                        var segKey = seg.Uri.AbsoluteUri;
                        if (seenSequences.Contains(seg.Sequence) || recentUriSet.Contains(segKey))
                        {
                            continue;
                        }
                        newSegments.Add(seg);
                    }

                    if (newSegments.Count > 0)
                    {
                        consecutiveEmptyPolls = 0;
                        consecutiveErrors = 0;

                        foreach (var seg in newSegments)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            // 若为 fMP4 且需要写入/更新初始化段（#EXT-X-MAP）
                            if (seg.InitMapUri != null && !UriEqualsIgnoreQuery(seg.InitMapUri, writtenInitMapUri))
                            {
                                var mapBytes = await DownloadBytesWithRetryAsync(
                                    client,
                                    seg.InitMapUri,
                                    seg.InitMapByteRange,
                                    state,
                                    request,
                                    isAudioTrack,
                                    cancellationToken);

                                if (mapBytes.Data != null)
                                {
                                    await fileStream.WriteAsync(mapBytes.Data, cancellationToken);
                                    totalBytes += mapBytes.Data.Length;
                                    writtenInitMapUri = seg.InitMapUri;
                                }
                            }

                            var segData = await DownloadSegmentDataAsync(
                                client,
                                seg,
                                keyCache,
                                state,
                                request,
                                isAudioTrack,
                                cancellationToken);

                            if (segData.AuthFailed && request.RefreshStreamAsync != null)
                            {
                                var refreshedOk = await TryRefreshStreamStateAsync(client, request, state, force: true, cancellationToken);
                                if (refreshedOk)
                                {
                                    var rewrittenSeg = RewriteSegmentIfRootChanged(seg, state);
                                    segData = await DownloadSegmentDataAsync(
                                        client,
                                        rewrittenSeg,
                                        keyCache,
                                        state,
                                        request,
                                        isAudioTrack,
                                        cancellationToken);
                                }
                            }

                            if (segData.AuthFailed)
                            {
                                stopReason = RecordingStopReason.AuthOrTokenExpired;
                                diagnostic = segData.ErrorMessage ?? "分片下载鉴权失败（401/403）";
                                goto Finish;
                            }

                            if (segData.Data != null && segData.Data.Length > 0)
                            {
                                await fileStream.WriteAsync(segData.Data, cancellationToken);
                                totalBytes += segData.Data.Length;
                                totalDuration += seg.Duration;
                                downloadedCount++;
                                lastSegmentWrittenUtc = DateTime.UtcNow;
                            }
                            else
                            {
                                missedCount++;
                                _logger.LogWarning(
                                    "[{Name}] 跳过下载失败的直播分片 #{Seq}: {Err}",
                                    request.TaskName,
                                    seg.Sequence,
                                    segData.ErrorMessage ?? "unknown");
                            }

                            seenSequences.Add(seg.Sequence);
                            TrackRecentUri(recentUris, recentUriSet, seg.Uri.AbsoluteUri, maxItems: 300);
                        }

                        await fileStream.FlushAsync(cancellationToken);
                    }
                    else
                    {
                        consecutiveEmptyPolls++;
                    }

                    // 3. 明确收到 #EXT-X-ENDLIST，下载完尾部后正常结束
                    if (currentPlaylist.IsEndList)
                    {
                        stopReason = RecordingStopReason.CompletedNormally;
                        diagnostic = "收到 HLS #EXT-X-ENDLIST 结束标志";
                        break;
                    }

                    // 4. 检测长时间无新分片（卡死/直播已停但未下发 ENDLIST）
                    var stallThresholdSeconds = Math.Max(35.0, currentPlaylist.TargetDuration * 7.0);
                    if ((DateTime.UtcNow - lastSegmentWrittenUtc).TotalSeconds >= stallThresholdSeconds && consecutiveEmptyPolls >= 5)
                    {
                        stopReason = RecordingStopReason.StalledNoNewSegment;
                        diagnostic = $"连续 {(DateTime.UtcNow - lastSegmentWrittenUtc).TotalSeconds:F0} 秒未出现新分片";
                        break;
                    }

                    // 5. 定期输出清晰进度日志
                    if (!isAudioTrack && (DateTime.UtcNow - lastProgressLogUtc).TotalSeconds >= 60)
                    {
                        lastProgressLogUtc = DateTime.UtcNow;
                        _logger.LogInformation(
                            "[{Name}] HLS 直播录制中: 已录 {Count} 片 ({MB:F2} MB, 约 {Dur:F0}s), 跳过 {Missed} 片",
                            request.TaskName,
                            downloadedCount,
                            totalBytes / (1024.0 * 1024.0),
                            totalDuration,
                            missedCount);
                    }

                    // 6. 动态等待后拉取下一轮清单
                    var pollDelaySeconds = Math.Clamp(currentPlaylist.TargetDuration / 2.0, 1.0, 4.0);
                    await Task.Delay(TimeSpan.FromSeconds(pollDelaySeconds), cancellationToken);

                    var activeUri = isAudioTrack ? state.AudioMediaUri! : state.VideoMediaUri!;
                    var nextFetch = await FetchPlaylistWithRefreshAsync(
                        client,
                        activeUri,
                        state,
                        request,
                        isAudioTrack,
                        cancellationToken);

                    if (nextFetch.StopReason.HasValue)
                    {
                        if (nextFetch.StopReason == RecordingStopReason.AuthOrTokenExpired ||
                            nextFetch.StopReason == RecordingStopReason.DrmProtected)
                        {
                            stopReason = nextFetch.StopReason.Value;
                            diagnostic = nextFetch.ErrorMessage;
                            break;
                        }

                        consecutiveErrors++;
                        _logger.LogWarning(
                            "[{Name}] 拉取 HLS 清单失败 ({Attempt}/5): {Err}",
                            request.TaskName,
                            consecutiveErrors,
                            nextFetch.ErrorMessage);

                        if (consecutiveErrors >= 5)
                        {
                            stopReason = RecordingStopReason.NetworkInterrupted;
                            diagnostic = nextFetch.ErrorMessage ?? "连续 5 次拉取 HLS 清单失败";
                            break;
                        }

                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(consecutiveErrors * 2, 8)), cancellationToken);
                        continue;
                    }

                    consecutiveErrors = 0;
                    currentPlaylist = nextFetch.Playlist!;
                    if (currentPlaylist.IsDrmProtected)
                    {
                        stopReason = RecordingStopReason.DrmProtected;
                        diagnostic = currentPlaylist.DrmReason;
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                stopReason = RecordingStopReason.Cancelled;
                diagnostic = "录制任务已取消";
            }

        Finish:
            await fileStream.FlushAsync(CancellationToken.None);

            if (totalBytes == 0 && stopReason == RecordingStopReason.CompletedNormally)
            {
                stopReason = RecordingStopReason.NoDataReceived;
                diagnostic = "未接收到任何有效媒体数据";
            }

            return new RecordingSegmentResult
            {
                Reason = stopReason,
                OutputPath = outputPath,
                BytesWritten = totalBytes,
                Duration = TimeSpan.FromSeconds(totalDuration > 0 ? totalDuration : (DateTime.UtcNow - startedAt).TotalSeconds),
                SegmentsDownloaded = downloadedCount,
                SegmentsMissed = missedCount,
                DiagnosticMessage = diagnostic
            };
        }

        private async Task<RecordingSegmentResult> RecordVodTrackAsync(
            HttpClient client,
            HlsRecordingRequest request,
            MutableStreamState state,
            M3u8Playlist initialPlaylist,
            string outputPath,
            bool isAudioTrack,
            CancellationToken cancellationToken)
        {
            var startedAt = DateTime.UtcNow;
            var filteredSegments = request.ShouldSkipSegment != null
                ? initialPlaylist.Segments.Where(s => !request.ShouldSkipSegment(s)).ToArray()
                : initialPlaylist.Segments.ToArray();
            var totalSegments = filteredSegments.Length;
            if (totalSegments == 0)
            {
                return new RecordingSegmentResult
                {
                    Reason = RecordingStopReason.NoDataReceived,
                    DiagnosticMessage = "VOD 清单中不包含任何分片"
                };
            }

            var trackTag = isAudioTrack ? $"part{request.PartIndex:D2}_audio" : $"part{request.PartIndex:D2}_video";
            var chunkDir = Path.Combine(request.WorkDirectory, $"vod_chunks_{trackTag}");
            Directory.CreateDirectory(chunkDir);

            var currentSegments = filteredSegments;
            var keyCache = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
            var segmentsLock = new object();
            var concurrency = new SemaphoreSlim(4, 4);
            int completedCount = 0;
            int failedCount = 0;
            int authFailureFlag = 0;
            string? firstError = null;
            var lastProgressLogTicks = DateTime.UtcNow.Ticks;

            _logger.LogInformation("[{Name}] 开始下载 VOD ({Track})，共 {Total} 个分片（支持断点续传）", request.TaskName, trackTag, totalSegments);

            // 若有初始化段 (#EXT-X-MAP)，先单独下载保存
            string? initMapPath = null;
            var firstMapSeg = currentSegments.FirstOrDefault(s => s.InitMapUri != null);
            if (firstMapSeg?.InitMapUri != null)
            {
                initMapPath = Path.Combine(chunkDir, "init.map");
                if (!File.Exists(initMapPath) || new FileInfo(initMapPath).Length == 0)
                {
                    var mapResult = await DownloadBytesWithRetryAsync(
                        client,
                        firstMapSeg.InitMapUri,
                        firstMapSeg.InitMapByteRange,
                        state,
                        request,
                        isAudioTrack,
                        cancellationToken);

                    if (mapResult.AuthFailed)
                    {
                        return new RecordingSegmentResult
                        {
                            Reason = RecordingStopReason.AuthOrTokenExpired,
                            DiagnosticMessage = mapResult.ErrorMessage ?? "下载初始化段鉴权失败"
                        };
                    }

                    if (mapResult.Data != null && mapResult.Data.Length > 0)
                    {
                        await File.WriteAllBytesAsync(initMapPath, mapResult.Data, cancellationToken);
                    }
                }
            }

            var tasks = new List<Task>(totalSegments);
            for (var index = 0; index < totalSegments; index++)
            {
                var idx = index;
                tasks.Add(Task.Run(async () =>
                {
                    await concurrency.WaitAsync(cancellationToken);
                    try
                    {
                        if (Volatile.Read(ref authFailureFlag) != 0)
                        {
                            return;
                        }

                        var chunkPath = Path.Combine(chunkDir, $"{idx:D6}.seg");
                        if (File.Exists(chunkPath) && new FileInfo(chunkPath).Length > 0)
                        {
                            Interlocked.Increment(ref completedCount);
                            return;
                        }

                        // 长 VOD 期间同样执行主动预刷新
                        if (request.RefreshStreamAsync != null && DateTime.UtcNow >= state.NextRefreshAtUtc)
                        {
                            var refreshed = await TryRefreshVodSegmentsAsync(client, request, state, isAudioTrack, force: false, cancellationToken);
                            if (refreshed != null && refreshed.Length == totalSegments)
                            {
                                lock (segmentsLock)
                                {
                                    currentSegments = refreshed;
                                }
                            }
                        }

                        M3u8Segment seg;
                        lock (segmentsLock)
                        {
                            seg = RewriteSegmentIfRootChanged(currentSegments[idx], state);
                        }

                        var result = await DownloadSegmentDataAsync(
                            client,
                            seg,
                            keyCache,
                            state,
                            request,
                            isAudioTrack,
                            cancellationToken);

                        // 若遇到 401/403，刷新一次 Token/VOD 列表（支持 Zaiko JWT 路径根热替换）并重试该分片
                        if (result.AuthFailed && request.RefreshStreamAsync != null)
                        {
                            var refreshed = await TryRefreshVodSegmentsAsync(client, request, state, isAudioTrack, force: true, cancellationToken);
                            lock (segmentsLock)
                            {
                                if (refreshed != null && refreshed.Length == totalSegments)
                                {
                                    currentSegments = refreshed;
                                }
                                seg = RewriteSegmentIfRootChanged(currentSegments[idx], state);
                            }

                            result = await DownloadSegmentDataAsync(
                                client,
                                seg,
                                keyCache,
                                state,
                                request,
                                isAudioTrack,
                                cancellationToken);
                        }

                        if (result.AuthFailed)
                        {
                            Interlocked.Exchange(ref authFailureFlag, 1);
                            firstError ??= result.ErrorMessage ?? "VOD 分片下载鉴权失败（401/403）";
                            return;
                        }

                        if (result.Data == null || result.Data.Length == 0)
                        {
                            Interlocked.Increment(ref failedCount);
                            firstError ??= result.ErrorMessage ?? $"分片 #{idx} 下载为空";
                            return;
                        }

                        var tmpPath = chunkPath + ".tmp";
                        await File.WriteAllBytesAsync(tmpPath, result.Data, cancellationToken);
                        File.Move(tmpPath, chunkPath, overwrite: true);

                        var done = Interlocked.Increment(ref completedCount);
                        var nowTicks = DateTime.UtcNow.Ticks;
                        var prevTicks = Interlocked.Read(ref lastProgressLogTicks);
                        if (!isAudioTrack &&
                            TimeSpan.FromTicks(nowTicks - prevTicks).TotalSeconds >= 30 &&
                            Interlocked.CompareExchange(ref lastProgressLogTicks, nowTicks, prevTicks) == prevTicks)
                        {
                            _logger.LogInformation(
                                "[{Name}] VOD 下载进度: {Done}/{Total} ({Pct:F1}%)",
                                request.TaskName,
                                done,
                                totalSegments,
                                done * 100.0 / totalSegments);
                        }
                    }
                    finally
                    {
                        concurrency.Release();
                    }
                }, cancellationToken));
            }

            try
            {
                await Task.WhenAll(tasks);
            }
            catch (OperationCanceledException)
            {
                return new RecordingSegmentResult
                {
                    Reason = RecordingStopReason.Cancelled,
                    DiagnosticMessage = "VOD 下载已取消"
                };
            }

            if (authFailureFlag != 0)
            {
                return new RecordingSegmentResult
                {
                    Reason = RecordingStopReason.AuthOrTokenExpired,
                    SegmentsDownloaded = completedCount,
                    SegmentsMissed = failedCount,
                    DiagnosticMessage = firstError
                };
            }

            if (failedCount > 0 || completedCount < totalSegments)
            {
                return new RecordingSegmentResult
                {
                    Reason = RecordingStopReason.NetworkInterrupted,
                    SegmentsDownloaded = completedCount,
                    SegmentsMissed = totalSegments - completedCount,
                    DiagnosticMessage = firstError ?? $"VOD 分片未全部下载完成 ({completedCount}/{totalSegments})"
                };
            }

            // 按严格序号合并全部 chunk 写入单段输出文件
            long totalBytes = 0;
            await using (var outStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true))
            {
                if (!string.IsNullOrWhiteSpace(initMapPath) && File.Exists(initMapPath))
                {
                    var mapData = await File.ReadAllBytesAsync(initMapPath, cancellationToken);
                    await outStream.WriteAsync(mapData, cancellationToken);
                    totalBytes += mapData.Length;
                }

                for (var i = 0; i < totalSegments; i++)
                {
                    var chunkPath = Path.Combine(chunkDir, $"{i:D6}.seg");
                    var data = await File.ReadAllBytesAsync(chunkPath, cancellationToken);
                    await outStream.WriteAsync(data, cancellationToken);
                    totalBytes += data.Length;
                }

                await outStream.FlushAsync(cancellationToken);
            }

            var totalDuration = initialPlaylist.Segments.Sum(s => s.Duration);
            _logger.LogInformation(
                "[{Name}] VOD ({Track}) 全部 {Total} 分片合并完成 ({MB:F2} MB)",
                request.TaskName,
                trackTag,
                totalSegments,
                totalBytes / (1024.0 * 1024.0));

            return new RecordingSegmentResult
            {
                Reason = RecordingStopReason.CompletedNormally,
                OutputPath = outputPath,
                BytesWritten = totalBytes,
                Duration = TimeSpan.FromSeconds(totalDuration > 0 ? totalDuration : (DateTime.UtcNow - startedAt).TotalSeconds),
                SegmentsDownloaded = totalSegments,
                SegmentsMissed = 0,
                DiagnosticMessage = "VOD 全部分片下载完成"
            };
        }

        private async Task<M3u8Segment[]?> TryRefreshVodSegmentsAsync(
            HttpClient client,
            HlsRecordingRequest request,
            MutableStreamState state,
            bool isAudioTrack,
            bool force,
            CancellationToken cancellationToken)
        {
            var refreshed = await TryRefreshStreamStateAsync(client, request, state, force, cancellationToken);
            if (!refreshed)
            {
                return null;
            }

            var mediaUri = isAudioTrack ? state.AudioMediaUri : state.VideoMediaUri;
            if (mediaUri == null)
            {
                return null;
            }

            var fetch = await FetchPlaylistOnceAsync(client, mediaUri, state, cancellationToken);
            return fetch.Playlist?.Segments.ToArray();
        }

        private async Task<PlaylistFetchResult> FetchPlaylistWithRefreshAsync(
            HttpClient client,
            Uri uri,
            MutableStreamState state,
            HlsRecordingRequest request,
            bool isAudioTrack,
            CancellationToken cancellationToken)
        {
            var result = await FetchPlaylistOnceAsync(client, uri, state, cancellationToken);
            if (!result.IsAuthError || request.RefreshStreamAsync == null)
            {
                return result;
            }

            _logger.LogWarning("[{Name}] 拉取 HLS 清单收到鉴权错误 ({Err})，尝试热刷新 Token", request.TaskName, result.ErrorMessage);
            var refreshed = await TryRefreshStreamStateAsync(client, request, state, force: true, cancellationToken);
            if (!refreshed)
            {
                return new PlaylistFetchResult
                {
                    StopReason = RecordingStopReason.AuthOrTokenExpired,
                    ErrorMessage = result.ErrorMessage ?? "Token 刷新失败"
                };
            }

            var nextUri = isAudioTrack ? (state.AudioMediaUri ?? uri) : (state.VideoMediaUri ?? uri);
            var retry = await FetchPlaylistOnceAsync(client, nextUri, state, cancellationToken);
            if (retry.IsAuthError)
            {
                return new PlaylistFetchResult
                {
                    StopReason = RecordingStopReason.AuthOrTokenExpired,
                    ErrorMessage = retry.ErrorMessage ?? "刷新后清单仍返回 401/403"
                };
            }

            return retry;
        }

        private async Task<bool> TryRefreshStreamStateAsync(
            HttpClient client,
            HlsRecordingRequest request,
            MutableStreamState state,
            bool force,
            CancellationToken cancellationToken)
        {
            if (request.RefreshStreamAsync == null)
            {
                return false;
            }

            await state.RefreshGate.WaitAsync(cancellationToken);
            try
            {
                if (!force && DateTime.UtcNow < state.NextRefreshAtUtc)
                {
                    return true;
                }

                // 防抖：10 秒内避免重复强制刷新
                if (force && (DateTime.UtcNow - state.LastRefreshAtUtc).TotalSeconds < 10)
                {
                    return true;
                }

                var refreshed = await request.RefreshStreamAsync(force, cancellationToken);
                state.LastRefreshAtUtc = DateTime.UtcNow;

                if (refreshed == null || string.IsNullOrWhiteSpace(refreshed.StreamUrl))
                {
                    state.NextRefreshAtUtc = DateTime.UtcNow.AddSeconds(Math.Min(request.TokenRefreshSeconds, 60));
                    return false;
                }

                if (refreshed.Headers.Count > 0)
                {
                    foreach (var kv in refreshed.Headers)
                    {
                        state.Headers[kv.Key] = kv.Value;
                    }
                }

                if (!string.IsNullOrWhiteSpace(refreshed.CookieHeader))
                {
                    state.CookieHeader = refreshed.CookieHeader;
                }

                var oldJwtRoot = state.CurrentJwtPathRoot;
                var newJwtRoot = refreshed.JwtPathRoot;
                if (!string.IsNullOrWhiteSpace(oldJwtRoot) &&
                    !string.IsNullOrWhiteSpace(newJwtRoot) &&
                    !string.Equals(oldJwtRoot, newJwtRoot, StringComparison.Ordinal))
                {
                    state.PreviousJwtPathRoots.Add(oldJwtRoot);
                    state.CurrentJwtPathRoot = newJwtRoot;

                    if (state.VideoMediaUri != null)
                    {
                        state.VideoMediaUri = RewriteUriRoot(state.VideoMediaUri, oldJwtRoot, newJwtRoot);
                    }
                    if (state.AudioMediaUri != null)
                    {
                        state.AudioMediaUri = RewriteUriRoot(state.AudioMediaUri, oldJwtRoot, newJwtRoot);
                    }
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(newJwtRoot))
                    {
                        state.CurrentJwtPathRoot = newJwtRoot;
                    }

                    var newRootUri = new Uri(refreshed.StreamUrl);
                    var rootFetch = await FetchPlaylistOnceAsync(client, newRootUri, state, cancellationToken);
                    if (rootFetch.Playlist != null)
                    {
                        if (rootFetch.Playlist.IsMaster)
                        {
                            var variant = rootFetch.Playlist.SelectVariant(request.Quality);
                            if (variant != null)
                            {
                                state.VideoMediaUri = variant.Uri;
                                var audio = rootFetch.Playlist.SelectAudioRendition(variant);
                                if (audio?.Uri != null)
                                {
                                    state.AudioMediaUri = audio.Uri;
                                }
                            }
                        }
                        else
                        {
                            state.VideoMediaUri = rootFetch.ResolvedUri ?? newRootUri;
                        }
                    }
                    else
                    {
                        state.VideoMediaUri = newRootUri;
                    }
                }

                if (!string.IsNullOrWhiteSpace(refreshed.AudioStreamUrl))
                {
                    state.AudioMediaUri = new Uri(refreshed.AudioStreamUrl);
                }

                state.NextRefreshAtUtc = ComputeNextRefreshUtc(refreshed.TokenExpiresAt, request.TokenRefreshSeconds);
                _logger.LogInformation("[{Name}] 已热刷新 HLS 流地址与签名，下次预刷新时间: {Next:HH:mm:ss}", request.TaskName, state.NextRefreshAtUtc.ToLocalTime());
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[{Name}] 刷新 HLS 流签名时出现异常", request.TaskName);
                state.NextRefreshAtUtc = DateTime.UtcNow.AddSeconds(60);
                return false;
            }
            finally
            {
                state.RefreshGate.Release();
            }
        }

        private async Task<PlaylistFetchResult> FetchPlaylistOnceAsync(
            HttpClient client,
            Uri uri,
            MutableStreamState state,
            CancellationToken cancellationToken)
        {
            try
            {
                using var req = CreateRequest(HttpMethod.Get, uri, state, byteRange: null);
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    return new PlaylistFetchResult
                    {
                        IsAuthError = true,
                        StopReason = RecordingStopReason.AuthOrTokenExpired,
                        ErrorMessage = $"HTTP {(int)resp.StatusCode} {resp.StatusCode}"
                    };
                }

                if (!resp.IsSuccessStatusCode)
                {
                    return new PlaylistFetchResult
                    {
                        StopReason = RecordingStopReason.NetworkInterrupted,
                        ErrorMessage = $"HTTP {(int)resp.StatusCode} {resp.StatusCode}"
                    };
                }

                var content = await resp.Content.ReadAsStringAsync(cancellationToken);
                var effectiveUri = resp.RequestMessage?.RequestUri ?? uri;
                var parsed = M3u8Parser.Parse(content, effectiveUri);

                return new PlaylistFetchResult
                {
                    Playlist = parsed,
                    ResolvedUri = effectiveUri
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new PlaylistFetchResult
                {
                    StopReason = RecordingStopReason.Cancelled,
                    ErrorMessage = "已取消"
                };
            }
            catch (Exception ex)
            {
                return new PlaylistFetchResult
                {
                    StopReason = RecordingStopReason.NetworkInterrupted,
                    ErrorMessage = ex.Message
                };
            }
        }

        private async Task<SegmentDownloadResult> DownloadSegmentDataAsync(
            HttpClient client,
            M3u8Segment segment,
            ConcurrentDictionary<string, byte[]> keyCache,
            MutableStreamState state,
            HlsRecordingRequest request,
            bool isAudioTrack,
            CancellationToken cancellationToken)
        {
            var raw = await DownloadBytesWithRetryAsync(
                client,
                segment.Uri,
                segment.ByteRange,
                state,
                request,
                isAudioTrack,
                cancellationToken);

            if (raw.AuthFailed || raw.Data == null)
            {
                return raw;
            }

            if (segment.Key != null &&
                string.Equals(segment.Key.Method, "AES-128", StringComparison.OrdinalIgnoreCase) &&
                segment.Key.Uri != null)
            {
                var keyUrl = segment.Key.Uri.AbsoluteUri;
                if (!keyCache.TryGetValue(keyUrl, out var aesKey))
                {
                    var keyDownload = await DownloadBytesWithRetryAsync(
                        client,
                        segment.Key.Uri,
                        byteRange: null,
                        state,
                        request,
                        isAudioTrack,
                        cancellationToken);

                    if (keyDownload.AuthFailed)
                    {
                        return new SegmentDownloadResult
                        {
                            AuthFailed = true,
                            ErrorMessage = "获取 AES-128 解密密钥鉴权失败"
                        };
                    }

                    if (keyDownload.Data == null || keyDownload.Data.Length != 16)
                    {
                        return new SegmentDownloadResult
                        {
                            ErrorMessage = $"AES-128 密钥长度无效 ({keyDownload.Data?.Length ?? 0} 字节)"
                        };
                    }

                    aesKey = keyDownload.Data;
                    keyCache[keyUrl] = aesKey;
                }

                var iv = segment.Key.Iv ?? BuildSequenceIv(segment.Sequence);
                try
                {
                    var decrypted = DecryptAes128Cbc(raw.Data, aesKey, iv);
                    return new SegmentDownloadResult { Data = decrypted };
                }
                catch (Exception ex)
                {
                    return new SegmentDownloadResult { ErrorMessage = $"AES-128 解密失败: {ex.Message}" };
                }
            }

            return raw;
        }

        private async Task<SegmentDownloadResult> DownloadBytesWithRetryAsync(
            HttpClient client,
            Uri uri,
            M3u8ByteRange? byteRange,
            MutableStreamState state,
            HlsRecordingRequest request,
            bool isAudioTrack,
            CancellationToken cancellationToken)
        {
            const int maxAttempts = 4;
            string? lastError = null;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    using var req = CreateRequest(HttpMethod.Get, uri, state, byteRange);
                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                    if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        return new SegmentDownloadResult
                        {
                            AuthFailed = true,
                            ErrorMessage = $"HTTP {(int)resp.StatusCode} {resp.StatusCode}"
                        };
                    }

                    if (resp.StatusCode == HttpStatusCode.NotFound)
                    {
                        return new SegmentDownloadResult
                        {
                            ErrorMessage = "HTTP 404 NotFound"
                        };
                    }

                    if (!resp.IsSuccessStatusCode)
                    {
                        lastError = $"HTTP {(int)resp.StatusCode} {resp.StatusCode}";
                    }
                    else
                    {
                        var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
                        return new SegmentDownloadResult { Data = bytes };
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }

                if (attempt < maxAttempts)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(350 * attempt * attempt), cancellationToken);
                }
            }

            return new SegmentDownloadResult { ErrorMessage = lastError };
        }

        private HttpClientHandler CreateHttpHandler(CookieContainer? cookieContainer)
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                AllowAutoRedirect = true
            };

            if (cookieContainer != null)
            {
                handler.UseCookies = true;
                handler.CookieContainer = cookieContainer;
            }
            else
            {
                handler.UseCookies = false;
            }

            var proxyUrl = _configuration["proxy"];
            if (!string.IsNullOrWhiteSpace(proxyUrl))
            {
                handler.Proxy = new WebProxy(proxyUrl);
                handler.UseProxy = true;
            }

            return handler;
        }

        private static HttpRequestMessage CreateRequest(
            HttpMethod method,
            Uri uri,
            MutableStreamState state,
            M3u8ByteRange? byteRange)
        {
            var req = new HttpRequestMessage(method, uri);
            if (!state.Headers.ContainsKey("User-Agent"))
            {
                req.Headers.TryAddWithoutValidation(
                    "User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            }

            foreach (var kv in state.Headers)
            {
                if (string.Equals(kv.Key, "Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            }

            if (!string.IsNullOrWhiteSpace(state.CookieHeader))
            {
                req.Headers.TryAddWithoutValidation("Cookie", state.CookieHeader);
            }

            if (byteRange != null && byteRange.Offset.HasValue)
            {
                req.Headers.Range = new RangeHeaderValue(
                    byteRange.Offset.Value,
                    byteRange.Offset.Value + byteRange.Length - 1);
            }

            return req;
        }

        private static byte[] BuildSequenceIv(long sequence)
        {
            var iv = new byte[16];
            var seqBytes = BitConverter.GetBytes((ulong)sequence);
            if (BitConverter.IsLittleEndian)
            {
                Array.Reverse(seqBytes);
            }
            Buffer.BlockCopy(seqBytes, 0, iv, 8, 8);
            return iv;
        }

        private static byte[] DecryptAes128Cbc(byte[] cipherBytes, byte[] key, byte[] iv)
        {
            using var aes = Aes.Create();
            aes.KeySize = 128;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = key;
            aes.IV = iv;

            using var decryptor = aes.CreateDecryptor();
            return decryptor.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);
        }

        private static DateTime ComputeNextRefreshUtc(DateTimeOffset? expiresAt, int defaultRefreshSeconds)
        {
            var fallback = DateTime.UtcNow.AddSeconds(Math.Max(30, defaultRefreshSeconds));
            if (!expiresAt.HasValue)
            {
                return fallback;
            }

            var remainingSec = (expiresAt.Value.UtcDateTime - DateTime.UtcNow).TotalSeconds;
            if (remainingSec <= 30)
            {
                return DateTime.UtcNow.AddSeconds(15);
            }

            // 对齐 Zaiko 刷新策略：剩余时间的一半与「到期前 120 秒」取更早者，同时不短于 30 秒且不超过默认刷新上限
            var targetDelay = Math.Min(remainingSec / 2.0, Math.Max(30.0, remainingSec - 120.0));
            targetDelay = Math.Clamp(targetDelay, 30.0, Math.Max(60.0, defaultRefreshSeconds));
            return DateTime.UtcNow.AddSeconds(targetDelay);
        }

        private static M3u8Segment RewriteSegmentIfRootChanged(M3u8Segment segment, MutableStreamState state)
        {
            var currentRoot = state.CurrentJwtPathRoot;
            if (string.IsNullOrWhiteSpace(currentRoot) || state.PreviousJwtPathRoots.Count == 0)
            {
                return segment;
            }

            var newUri = segment.Uri;
            var newMapUri = segment.InitMapUri;
            var changed = false;

            foreach (var oldRoot in state.PreviousJwtPathRoots)
            {
                if (newUri.AbsoluteUri.StartsWith(oldRoot, StringComparison.Ordinal))
                {
                    newUri = RewriteUriRoot(newUri, oldRoot, currentRoot);
                    changed = true;
                }
                if (newMapUri != null && newMapUri.AbsoluteUri.StartsWith(oldRoot, StringComparison.Ordinal))
                {
                    newMapUri = RewriteUriRoot(newMapUri, oldRoot, currentRoot);
                    changed = true;
                }
            }

            if (!changed)
            {
                return segment;
            }

            return new M3u8Segment
            {
                Sequence = segment.Sequence,
                Uri = newUri,
                Duration = segment.Duration,
                Discontinuity = segment.Discontinuity,
                InitMapUri = newMapUri,
                InitMapByteRange = segment.InitMapByteRange,
                Key = segment.Key,
                ByteRange = segment.ByteRange
            };
        }

        private static Uri RewriteUriRoot(Uri uri, string oldRoot, string newRoot)
        {
            var raw = uri.AbsoluteUri;
            if (raw.StartsWith(oldRoot, StringComparison.Ordinal))
            {
                return new Uri(newRoot + raw[oldRoot.Length..]);
            }
            return uri;
        }

        private static string DetectSegmentExtension(M3u8Playlist playlist)
        {
            if (playlist.Segments.Any(s => s.InitMapUri != null))
            {
                return ".mp4";
            }

            var firstPath = playlist.Segments.FirstOrDefault()?.Uri.AbsolutePath ?? string.Empty;
            if (firstPath.EndsWith(".m4s", StringComparison.OrdinalIgnoreCase) ||
                firstPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            {
                return ".mp4";
            }

            return ".ts";
        }

        private static bool UriEqualsIgnoreQuery(Uri a, Uri? b)
        {
            if (b == null)
            {
                return false;
            }
            return string.Equals(a.GetLeftPart(UriPartial.Path), b.GetLeftPart(UriPartial.Path), StringComparison.Ordinal);
        }

        private static void TrackRecentUri(Queue<string> queue, HashSet<string> set, string uri, int maxItems)
        {
            if (set.Add(uri))
            {
                queue.Enqueue(uri);
                while (queue.Count > maxItems)
                {
                    var oldest = queue.Dequeue();
                    set.Remove(oldest);
                }
            }
        }

        private sealed class MutableStreamState
        {
            public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public string? CookieHeader { get; set; }
            public Uri? VideoMediaUri { get; set; }
            public Uri? AudioMediaUri { get; set; }
            public string? CurrentJwtPathRoot { get; set; }
            public HashSet<string> PreviousJwtPathRoots { get; } = new(StringComparer.Ordinal);
            public DateTime NextRefreshAtUtc { get; set; }
            public DateTime LastRefreshAtUtc { get; set; } = DateTime.MinValue;
            public SemaphoreSlim RefreshGate { get; } = new(1, 1);
        }

        private sealed class PlaylistFetchResult
        {
            public M3u8Playlist? Playlist { get; init; }
            public Uri? ResolvedUri { get; init; }
            public bool IsAuthError { get; init; }
            public RecordingStopReason? StopReason { get; init; }
            public string? ErrorMessage { get; init; }
        }

        private sealed class SegmentDownloadResult
        {
            public byte[]? Data { get; init; }
            public bool AuthFailed { get; init; }
            public string? ErrorMessage { get; init; }
        }
    }
}
