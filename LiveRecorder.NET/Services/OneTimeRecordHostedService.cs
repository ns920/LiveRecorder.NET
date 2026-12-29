using LiveRecorder.NET.IServices;
using LiveRecorder.NET.Models.OneTime;
using LiveRecorder.NET.Services.Recording;
using LiveRecorder.NET.Services.Singleton;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace LiveRecorder.NET.Services
{
    /// <summary>
    /// 一次性录制任务独立调度服务（与长期监视 LiveService 完全解耦）。
    /// 负责热加载 oneTimeTasks、执行鉴权预检、预约窗口唤醒、Live/VOD 原生录制、断流宽限重连与唯一成品合并锁定。
    /// </summary>
    public class OneTimeRecordHostedService : BackgroundService
    {
        private readonly ILogger<OneTimeRecordHostedService> _logger;
        private readonly IConfiguration _configuration;
        private readonly IReadOnlyDictionary<string, IOneTimePlatformProvider> _providers;
        private readonly OneTimeTaskStore _taskStore;
        private readonly NativeHlsRecorderService _hlsRecorder;
        private readonly NativeWsRecorder _wsRecorder;
        private readonly PostProcessService _postProcessService;
        private readonly DiscordService _discordService;
        private readonly Plugins.OneTime.ZaikoSessionManager _zaikoSessionManager;
        private readonly ConcurrentDictionary<string, ActiveTaskWorker> _workers = new(StringComparer.OrdinalIgnoreCase);

        public OneTimeRecordHostedService(
            ILogger<OneTimeRecordHostedService> logger,
            IConfiguration configuration,
            IEnumerable<IOneTimePlatformProvider> providers,
            OneTimeTaskStore taskStore,
            NativeHlsRecorderService hlsRecorder,
            NativeWsRecorder wsRecorder,
            PostProcessService postProcessService,
            DiscordService discordService,
            Plugins.OneTime.ZaikoSessionManager zaikoSessionManager)
        {
            _logger = logger;
            _configuration = configuration;
            _providers = providers.ToDictionary(p => p.PlatformType.ToLowerInvariant(), p => p, StringComparer.OrdinalIgnoreCase);
            _taskStore = taskStore;
            _hlsRecorder = hlsRecorder;
            _wsRecorder = wsRecorder;
            _postProcessService = postProcessService;
            _discordService = discordService;
            _zaikoSessionManager = zaikoSessionManager;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            _logger.LogInformation("OneTimeRecordHostedService 启动，已注册一次性平台: {Platforms}", string.Join(", ", _providers.Keys));

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    SyncTasksFromConfig(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "同步一次性录制任务配置时发生异常");
                }

                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }

            // 停机时优雅取消并等待所有运行中的任务收尾
            var runningTasks = new List<Task>();
            foreach (var worker in _workers.Values)
            {
                try
                {
                    worker.Cts.Cancel();
                    runningTasks.Add(worker.LoopTask);
                }
                catch
                {
                    // 忽略取消异常
                }
            }

            if (runningTasks.Count > 0)
            {
                await Task.WhenAny(Task.WhenAll(runningTasks), Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None));
            }

            _logger.LogInformation("OneTimeRecordHostedService 已停止");
        }

        private void SyncTasksFromConfig(CancellationToken stoppingToken)
        {
            var configured = _configuration.GetSection("oneTimeTasks").Get<List<OneTimeTaskOptions>>() ?? new List<OneTimeTaskOptions>();
            var activeMap = new Dictionary<string, OneTimeTaskOptions>(StringComparer.OrdinalIgnoreCase);

            foreach (var task in configured)
            {
                if (task == null)
                {
                    continue;
                }

                task.Normalize();
                if (string.IsNullOrWhiteSpace(task.Id) || string.IsNullOrWhiteSpace(task.Url) || string.IsNullOrWhiteSpace(task.Type))
                {
                    continue;
                }

                if (!task.Enabled)
                {
                    continue;
                }

                activeMap[task.Id] = task;
            }

            // 1. 移除配置中已删除或禁用的任务
            foreach (var existingId in _workers.Keys.ToList())
            {
                if (!activeMap.ContainsKey(existingId) && _workers.TryRemove(existingId, out var removed))
                {
                    _logger.LogInformation("一次性任务已从配置移除或禁用，停止跟踪: {Name} ({Id})", removed.Options.Name, existingId);
                    removed.Cts.Cancel();
                }
            }

            // 2. 新增或更新活跃任务
            foreach (var (taskId, options) in activeMap)
            {
                if (!_providers.ContainsKey(options.Type))
                {
                    _logger.LogWarning("一次性任务 {Name} 配置了未知平台类型: {Type}", options.Name, options.Type);
                    continue;
                }

                if (_workers.TryGetValue(taskId, out var existing))
                {
                    var oldFp = existing.LastAuthFingerprint;
                    var newFp = ComputeEffectiveAuthFingerprint(options);
                    existing.Options = options;
                    if (!string.Equals(oldFp, newFp, StringComparison.Ordinal))
                    {
                        existing.LastAuthFingerprint = newFp;
                        existing.SignalAuthChanged();
                        _logger.LogInformation("检测到一次性任务 {Name} 的链接或全局/单次鉴权凭据已更新，将自动触发重新预检", options.Name);
                    }
                    continue;
                }

                var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var worker = new ActiveTaskWorker(options, linkedCts, ComputeEffectiveAuthFingerprint(options));
                if (_workers.TryAdd(taskId, worker))
                {
                    worker.LoopTask = Task.Run(() => RunTaskLifecycleAsync(worker), linkedCts.Token);
                }
                else
                {
                    linkedCts.Dispose();
                }
            }
        }

        private async Task RunTaskLifecycleAsync(ActiveTaskWorker worker)
        {
            var ct = worker.Cts.Token;
            var task = worker.Options;
            var provider = _providers[task.Type];
            var preStartSecondCheckDone = false;
            DateTimeOffset? detectedStartTime = null;
            var sleepNoticeLogged = false;

            try
            {
                var record = await _taskStore.GetOrCreateAsync(task, ct);

                // 如果此前程序异常退出停留在运行态，自动恢复到可继续状态
                if (record.Status is OneTimeTaskStatus.PreChecking or OneTimeTaskStatus.RecordingLive or OneTimeTaskStatus.GracePeriod or OneTimeTaskStatus.RecordingVod or OneTimeTaskStatus.PostProcessing)
                {
                    var existingParts = record.GetParts();
                    if (record.Status == OneTimeTaskStatus.PostProcessing && existingParts.Count > 0)
                    {
                        _logger.LogInformation("[{Name}] 检测到上次停留在后处理阶段，尝试恢复封装", task.Name);
                    }
                    else
                    {
                        record.Status = OneTimeTaskStatus.Pending;
                        record.DiagnosticMessage = "程序重启后自动恢复检测";
                        await _taskStore.SaveAsync(record, ct);
                    }
                }

                while (!ct.IsCancellationRequested)
                {
                    task = worker.Options;
                    // 重新读取外部（如配置程序重置状态）对数据库可能做的变更
                    var latest = await _taskStore.GetAsync(task.Id, ct);
                    if (latest != null && latest.Status != record.Status)
                    {
                        record = latest;
                        _logger.LogInformation("[{Name}] 检测到外部状态更新 -> {Status}", task.Name, record.Status);
                    }

                    // 终态锁定：已完成绝不再触发任何网络请求或录制
                    if (record.Status == OneTimeTaskStatus.Completed)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(15), ct);
                        continue;
                    }

                    // 若处于鉴权失败/失败/过期态，静默等待用户更新凭证或重置状态
                    if (record.Status is OneTimeTaskStatus.AuthFailed or OneTimeTaskStatus.Failed or OneTimeTaskStatus.Expired)
                    {
                        if (worker.ConsumeAuthChanged())
                        {
                            record.Status = OneTimeTaskStatus.Pending;
                            record.DiagnosticMessage = "检测到鉴权配置更新，重新进行预检";
                            await _taskStore.SaveAsync(record, ct);
                            continue;
                        }

                        await Task.Delay(TimeSpan.FromSeconds(10), ct);
                        continue;
                    }

                    // 若停留在后处理阶段（重启恢复），直接走最终封装
                    if (record.Status == OneTimeTaskStatus.PostProcessing)
                    {
                        await FinalizeTaskAsync(task, record, ct);
                        continue;
                    }

                    // 首次加载（Pending）必定先做一次鉴权与状态预检
                    if (record.Status == OneTimeTaskStatus.Pending)
                    {
                        record.Status = OneTimeTaskStatus.PreChecking;
                        await _taskStore.SaveAsync(record, ct);

                        var probe = await provider.ProbeAsync(task, record, ct);
                        record.LastAuthCheckAt = DateTime.UtcNow;
                        if (probe.DetectedStartTime.HasValue)
                        {
                            detectedStartTime = probe.DetectedStartTime;
                        }
                        if (!string.IsNullOrWhiteSpace(probe.ResolvedMediaId))
                        {
                            record.ResolvedMediaId = probe.ResolvedMediaId;
                        }

                        await HandleProbeTransitionAsync(task, record, provider, probe, isInitialPrecheck: true, ct);
                        continue;
                    }

                    // Waiting 状态：优先使用手动预约时间，否则使用平台页面自动识别到的官方开演时间，开演前静默休眠不反复请求！
                    if (record.Status == OneTimeTaskStatus.Waiting)
                    {
                        var effectiveStart = task.ScheduledStartTime ?? detectedStartTime;
                        if (effectiveStart.HasValue)
                        {
                            var windowOpenUtc = effectiveStart.Value.UtcDateTime.AddMinutes(-task.EarlyCheckMinutes);
                            var nowUtc = DateTime.UtcNow;
                            if (nowUtc < windowOpenUtc)
                            {
                                if (!sleepNoticeLogged)
                                {
                                    sleepNoticeLogged = true;
                                    _logger.LogInformation(
                                        "[{Name}] 距离开演时间 {Start} 尚早，已进入静默休眠，将于本机 {Wake:yyyy-MM-dd HH:mm}（开演前 {Min} 分钟）自动唤醒检测",
                                        task.Name,
                                        Plugins.OneTime.PlatformTimeParser.FormatJstAndLocal(effectiveStart.Value),
                                        windowOpenUtc.ToLocalTime(),
                                        task.EarlyCheckMinutes);
                                }

                                var remaining = windowOpenUtc - nowUtc;
                                var sleep = remaining > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : remaining;
                                await Task.Delay(sleep, ct);
                                continue;
                            }

                            // 刚进入开演前预约窗口时，执行二次鉴权预检确认
                            if (!preStartSecondCheckDone)
                            {
                                preStartSecondCheckDone = true;
                                _logger.LogInformation("[{Name}] 已进入开演前 {Minutes} 分钟监测窗口，执行二次鉴权预检", task.Name, task.EarlyCheckMinutes);
                            }
                        }

                        var probe = await provider.ProbeAsync(task, record, ct);
                        record.LastAuthCheckAt = DateTime.UtcNow;
                        if (probe.DetectedStartTime.HasValue)
                        {
                            detectedStartTime = probe.DetectedStartTime;
                        }
                        if (!string.IsNullOrWhiteSpace(probe.ResolvedMediaId) && string.IsNullOrWhiteSpace(record.ResolvedMediaId))
                        {
                            record.ResolvedMediaId = probe.ResolvedMediaId;
                        }

                        await HandleProbeTransitionAsync(task, record, provider, probe, isInitialPrecheck: false, ct);

                        if (record.Status == OneTimeTaskStatus.Waiting)
                        {
                            // 若在预约窗口内按配置间隔高频检测；若完全未知开演时间则至少 30 秒间隔避免触发风控
                            var configuredMs = _configuration.GetValue<int>("interval", 10000);
                            var intervalMs = effectiveStart.HasValue
                                ? Math.Clamp(configuredMs, 5000, 60000)
                                : Math.Clamp(Math.Max(configuredMs, 30000), 30000, 120000);
                            await Task.Delay(intervalMs, ct);
                        }
                        continue;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("[{Name}] 一次性任务调度循环已退出", task.Name);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[{Name}] 一次性任务运行期间发生未预期异常", task.Name);
            }
        }

        private async Task HandleProbeTransitionAsync(
            OneTimeTaskOptions task,
            OneTimeTaskRecord record,
            IOneTimePlatformProvider provider,
            OneTimeProbeResult probe,
            bool isInitialPrecheck,
            CancellationToken ct)
        {
            switch (probe.State)
            {
                case OneTimeProbeState.Unauthorized:
                case OneTimeProbeState.NoTicket:
                    var newDiag = probe.Message ?? (probe.State == OneTimeProbeState.Unauthorized ? "账号未登录或 Cookie 已过期" : "当前账号无本场次票务权限");
                    var shouldNotify = record.Status != OneTimeTaskStatus.AuthFailed || !string.Equals(record.DiagnosticMessage, newDiag, StringComparison.Ordinal);
                    record.Status = OneTimeTaskStatus.AuthFailed;
                    record.DiagnosticMessage = newDiag;
                    await _taskStore.SaveAsync(record, ct);
                    _logger.LogError("[{Name}] 鉴权预检失败: {Msg}", task.Name, record.DiagnosticMessage);
                    if (shouldNotify)
                    {
                        await TryNotifyAsync(task, $"⚠️ [{task.Name}] 鉴权失败：{record.DiagnosticMessage}，请尽快检查或重新登录！", ct);
                    }
                    break;

                case OneTimeProbeState.DrmProtected:
                    record.Status = OneTimeTaskStatus.Failed;
                    record.DiagnosticMessage = probe.Message ?? "检测到 DRM 保护，无法录制";
                    await _taskStore.SaveAsync(record, ct);
                    _logger.LogError("[{Name}] {Msg}", task.Name, record.DiagnosticMessage);
                    await TryNotifyAsync(task, $"❌ [{task.Name}] 无法录制：{record.DiagnosticMessage}", ct);
                    break;

                case OneTimeProbeState.InvalidTarget:
                    record.Status = OneTimeTaskStatus.Failed;
                    record.DiagnosticMessage = probe.Message ?? "目标 URL 无效";
                    await _taskStore.SaveAsync(record, ct);
                    _logger.LogError("[{Name}] {Msg}", task.Name, record.DiagnosticMessage);
                    break;

                case OneTimeProbeState.Ended:
                    if (record.GetParts().Count > 0)
                    {
                        record.Status = OneTimeTaskStatus.PostProcessing;
                        await _taskStore.SaveAsync(record, ct);
                        await FinalizeTaskAsync(task, record, ct);
                    }
                    else
                    {
                        record.Status = OneTimeTaskStatus.Expired;
                        record.DiagnosticMessage = probe.Message ?? "活动已结束且无可用回放";
                        await _taskStore.SaveAsync(record, ct);
                        _logger.LogWarning("[{Name}] {Msg}", task.Name, record.DiagnosticMessage);
                    }
                    break;

                case OneTimeProbeState.Waiting:
                    record.Status = OneTimeTaskStatus.Waiting;
                    record.DiagnosticMessage = probe.Message ?? "鉴权通过，等待开播";
                    await _taskStore.SaveAsync(record, ct);
                    if (isInitialPrecheck)
                    {
                        _logger.LogInformation("[{Name}] 鉴权预检通过，进入候场等待状态 ({Msg})", task.Name, record.DiagnosticMessage);
                    }
                    break;

                case OneTimeProbeState.TransientError:
                    record.Status = OneTimeTaskStatus.Waiting;
                    record.DiagnosticMessage = $"探测临时失败，稍后重试: {probe.Message}";
                    await _taskStore.SaveAsync(record, ct);
                    _logger.LogWarning("[{Name}] {Msg}", task.Name, record.DiagnosticMessage);
                    break;

                case OneTimeProbeState.Live:
                    await RunLiveRecordingWithGracePeriodAsync(task, record, provider, probe, ct);
                    break;

                case OneTimeProbeState.VodAvailable:
                    if (!task.AllowVod)
                    {
                        record.Status = OneTimeTaskStatus.Expired;
                        record.DiagnosticMessage = "活动已进入回放期，但当前任务已关闭回放补录";
                        await _taskStore.SaveAsync(record, ct);
                        break;
                    }

                    await RunVodRecordingAsync(task, record, provider, probe, ct);
                    break;
            }
        }

        private async Task RunLiveRecordingWithGracePeriodAsync(
            OneTimeTaskOptions task,
            OneTimeTaskRecord record,
            IOneTimePlatformProvider provider,
            OneTimeProbeResult initialProbe,
            CancellationToken ct)
        {
            var currentProbe = initialProbe;
            var parts = record.GetParts();
            record.StartedAt ??= DateTime.UtcNow;
            record.RecordedMode = "Live";

            await TryNotifyAsync(task, $"🎬 [{task.Name}] 检测到开播，开始实时录制！", ct);

            while (!ct.IsCancellationRequested)
            {
                record.Status = OneTimeTaskStatus.RecordingLive;
                record.DiagnosticMessage = $"实时录制中（第 {parts.Count + 1} 段）";
                if (!string.IsNullOrWhiteSpace(currentProbe.ResolvedMediaId))
                {
                    record.ResolvedMediaId = currentProbe.ResolvedMediaId;
                }
                await _taskStore.SaveAsync(record, ct);

                var taskDir = GetTaskOutputDirectory(task, record);
                var workDir = Path.Combine(taskDir, "_work");
                Directory.CreateDirectory(workDir);

                var partIndex = parts.Count + 1;
                RecordingSegmentResult segResult;

                if (currentProbe.Protocol == StreamProtocol.WebSocketFmp4)
                {
                    var partPath = Path.Combine(workDir, $"part{partIndex:D2}.fmp4");
                    segResult = await _wsRecorder.RecordAsync(new WsRecordingRequest
                    {
                        TaskName = task.Name,
                        WebSocketUrl = currentProbe.StreamUrl ?? string.Empty,
                        Headers = currentProbe.Headers,
                        CookieHeader = currentProbe.CookieHeader,
                        OutputFilePath = partPath
                    }, ct);
                }
                else
                {
                    var cookieContainer = (provider as IHasCookieContainer)?.GetCookieContainer(task);
                    segResult = await _hlsRecorder.RecordAsync(new HlsRecordingRequest
                    {
                        TaskId = task.Id,
                        TaskName = task.Name,
                        Quality = task.Quality,
                        PlaylistUrl = currentProbe.StreamUrl ?? string.Empty,
                        AudioPlaylistUrl = currentProbe.AudioStreamUrl,
                        Headers = currentProbe.Headers,
                        CookieHeader = currentProbe.CookieHeader,
                        CookieContainer = cookieContainer,
                        WorkDirectory = workDir,
                        PartIndex = partIndex,
                        TokenRefreshSeconds = task.TokenRefreshSeconds,
                        InitialTokenExpiresAt = currentProbe.TokenExpiresAt,
                        InitialJwtPathRoot = currentProbe.JwtPathRoot,
                        ShouldSkipSegment = BuildSegmentFilter(task.Type),
                        RefreshStreamAsync = (force, token) => provider.RefreshStreamAsync(task, record, force, token)
                    }, ct);
                }

                // 保存有效分段记录
                if (segResult.BytesWritten > 0 && !string.IsNullOrWhiteSpace(segResult.OutputPath) && File.Exists(segResult.OutputPath))
                {
                    parts.Add(new RecordedPartInfo
                    {
                        VideoPath = segResult.OutputPath,
                        AudioPath = segResult.AudioOutputPath,
                        BytesWritten = segResult.BytesWritten,
                        DurationSeconds = segResult.Duration.TotalSeconds,
                        RecordedAtUtc = DateTime.UtcNow
                    });
                    record.SetParts(parts);
                    await _taskStore.SaveAsync(record, ct);
                }

                if (segResult.Reason == RecordingStopReason.Cancelled)
                {
                    return;
                }

                if (segResult.Reason == RecordingStopReason.DrmProtected)
                {
                    record.Status = OneTimeTaskStatus.Failed;
                    record.DiagnosticMessage = segResult.DiagnosticMessage ?? "检测到 DRM 保护";
                    await _taskStore.SaveAsync(record, ct);
                    await TryNotifyAsync(task, $"❌ [{task.Name}] 录制中止：{record.DiagnosticMessage}", ct);
                    return;
                }

                if (segResult.Reason == RecordingStopReason.AuthOrTokenExpired)
                {
                    _logger.LogWarning("[{Name}] 录制因鉴权/Token 失效中断: {Msg}", task.Name, segResult.DiagnosticMessage);
                    // 若未录到有效内容，记为鉴权失败并告警；若已录到一部分，仍走一次宽限复检看看是否只是活动刚结束导致 Token 回收
                    if (parts.Count == 0)
                    {
                        record.Status = OneTimeTaskStatus.AuthFailed;
                        record.DiagnosticMessage = segResult.DiagnosticMessage ?? "录制期间鉴权失效";
                        await _taskStore.SaveAsync(record, ct);
                        await TryNotifyAsync(task, $"⚠️ [{task.Name}] 录制鉴权失效：{record.DiagnosticMessage}", ct);
                        return;
                    }
                }

                // 进入断流观察宽限期（GracePeriod）：区分“中场休息/网络抖动/返场”与“演出彻底结束”
                record.Status = OneTimeTaskStatus.GracePeriod;
                record.DiagnosticMessage = $"流已断开（{segResult.DiagnosticMessage ?? segResult.Reason.ToString()}），进入 {task.GracePeriodSeconds} 秒观察期确认是否续播";
                await _taskStore.SaveAsync(record, ct);
                _logger.LogInformation("[{Name}] {Msg}", task.Name, record.DiagnosticMessage);

                var graceDeadline = DateTime.UtcNow.AddSeconds(Math.Max(15, task.GracePeriodSeconds));
                var consecutiveEndedChecks = 0;
                OneTimeProbeResult? resumedProbe = null;
                OneTimeProbeResult? vodFallbackProbe = null;

                while (DateTime.UtcNow < graceDeadline && !ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), ct);
                    var check = await provider.ProbeAsync(task, record, ct);

                    if (check.State == OneTimeProbeState.Live && !string.IsNullOrWhiteSpace(check.StreamUrl))
                    {
                        _logger.LogInformation("[{Name}] 观察期内检测到直播仍在继续，准备续录第 {Part} 段", task.Name, parts.Count + 1);
                        await TryNotifyAsync(task, $"🔄 [{task.Name}] 检测到直播恢复，自动续录第 {parts.Count + 1} 段", ct);
                        resumedProbe = check;
                        break;
                    }

                    if (check.State == OneTimeProbeState.VodAvailable)
                    {
                        vodFallbackProbe = check;
                        consecutiveEndedChecks++;
                    }
                    else if (check.State == OneTimeProbeState.Ended)
                    {
                        consecutiveEndedChecks++;
                    }
                    else if (check.State == OneTimeProbeState.Waiting && segResult.Reason == RecordingStopReason.CompletedNormally)
                    {
                        // 明确收到 ENDLIST / WS 正常关闭且平台不再处于 Live，视作已下播
                        consecutiveEndedChecks++;
                    }

                    // 连续两次明确确认下播或已转 VOD，即可提前结束观察期收尾
                    if (consecutiveEndedChecks >= 2 && parts.Count > 0)
                    {
                        break;
                    }
                }

                if (resumedProbe != null)
                {
                    currentProbe = resumedProbe;
                    continue;
                }

                // 若直播完全没录到有效数据，但回放已上线且允许录回放，自动转回放补救，依然产出唯一成品
                if (parts.Count == 0 && vodFallbackProbe != null && task.AllowVod)
                {
                    _logger.LogWarning("[{Name}] 实时录制未录得有效分段，自动切换为回放补录", task.Name);
                    await RunVodRecordingAsync(task, record, provider, vodFallbackProbe, ct);
                    return;
                }

                if (parts.Count == 0)
                {
                    record.Status = OneTimeTaskStatus.Waiting;
                    record.DiagnosticMessage = "实时录制未获得有效数据，继续等待重开或回放";
                    await _taskStore.SaveAsync(record, ct);
                    return;
                }

                // 确认结束，进入最终无损封装合并
                record.Status = OneTimeTaskStatus.PostProcessing;
                record.DiagnosticMessage = $"直播已结束，正在无损封装/合并 {parts.Count} 个分段";
                await _taskStore.SaveAsync(record, ct);
                await FinalizeTaskAsync(task, record, ct);
                return;
            }
        }

        private async Task RunVodRecordingAsync(
            OneTimeTaskOptions task,
            OneTimeTaskRecord record,
            IOneTimePlatformProvider provider,
            OneTimeProbeResult probe,
            CancellationToken ct)
        {
            var vodUrls = probe.VodPlaylistUrls.Count > 0
                ? probe.VodPlaylistUrls
                : (!string.IsNullOrWhiteSpace(probe.StreamUrl) ? new List<string> { probe.StreamUrl } : new List<string>());

            if (vodUrls.Count == 0)
            {
                record.Status = OneTimeTaskStatus.Failed;
                record.DiagnosticMessage = "未找到可用的回放播放清单";
                await _taskStore.SaveAsync(record, ct);
                return;
            }

            record.Status = OneTimeTaskStatus.RecordingVod;
            record.StartedAt ??= DateTime.UtcNow;
            record.RecordedMode = "Vod";
            record.DiagnosticMessage = vodUrls.Count > 1
                ? $"正在原生并发下载多段回放（共 {vodUrls.Count} 段，完成后合并为唯一 MP4）"
                : "正在原生并发下载回放分片";
            if (!string.IsNullOrWhiteSpace(probe.ResolvedMediaId))
            {
                record.ResolvedMediaId = probe.ResolvedMediaId;
            }
            await _taskStore.SaveAsync(record, ct);

            await TryNotifyAsync(
                task,
                vodUrls.Count > 1
                    ? $"📼 [{task.Name}] 检测到回放可用（共 {vodUrls.Count} 段），开始一次性下载并合并！"
                    : $"📼 [{task.Name}] 检测到回放可用，开始一次性下载回放！",
                ct);

            var taskDir = GetTaskOutputDirectory(task, record);
            var workDir = Path.Combine(taskDir, "_work");
            Directory.CreateDirectory(workDir);

            var cookieContainer = (provider as IHasCookieContainer)?.GetCookieContainer(task);
            var parts = new List<RecordedPartInfo>();

            for (var i = 0; i < vodUrls.Count; i++)
            {
                var partIndex = i + 1;
                if (vodUrls.Count > 1)
                {
                    record.DiagnosticMessage = $"正在下载回放第 {partIndex}/{vodUrls.Count} 段";
                    await _taskStore.SaveAsync(record, ct);
                }

                var result = await _hlsRecorder.RecordAsync(new HlsRecordingRequest
                {
                    TaskId = task.Id,
                    TaskName = vodUrls.Count > 1 ? $"{task.Name} [Part {partIndex}/{vodUrls.Count}]" : task.Name,
                    Quality = task.Quality,
                    PlaylistUrl = vodUrls[i],
                    AudioPlaylistUrl = i == 0 ? probe.AudioStreamUrl : null,
                    Headers = probe.Headers,
                    CookieHeader = probe.CookieHeader,
                    CookieContainer = cookieContainer,
                    WorkDirectory = workDir,
                    PartIndex = partIndex,
                    TokenRefreshSeconds = task.TokenRefreshSeconds,
                    InitialTokenExpiresAt = probe.TokenExpiresAt,
                    InitialJwtPathRoot = probe.JwtPathRoot,
                    ShouldSkipSegment = BuildSegmentFilter(task.Type),
                    RefreshStreamAsync = (force, token) => provider.RefreshStreamAsync(task, record, force, token)
                }, ct);

                if (result.Reason == RecordingStopReason.Cancelled)
                {
                    return;
                }

                if (result.Reason == RecordingStopReason.AuthOrTokenExpired)
                {
                    record.Status = OneTimeTaskStatus.AuthFailed;
                    record.DiagnosticMessage = result.DiagnosticMessage ?? "回放下载鉴权失败";
                    await _taskStore.SaveAsync(record, ct);
                    await TryNotifyAsync(task, $"⚠️ [{task.Name}] 回放下载鉴权失败：{record.DiagnosticMessage}", ct);
                    return;
                }

                if (result.Reason == RecordingStopReason.DrmProtected)
                {
                    record.Status = OneTimeTaskStatus.Failed;
                    record.DiagnosticMessage = result.DiagnosticMessage ?? "回放受 DRM 保护";
                    await _taskStore.SaveAsync(record, ct);
                    await TryNotifyAsync(task, $"❌ [{task.Name}] 无法下载回放：{record.DiagnosticMessage}", ct);
                    return;
                }

                if (result.Reason != RecordingStopReason.CompletedNormally || result.BytesWritten <= 0)
                {
                    // 网络中断留在 Waiting 态等待下一轮自动断点续传（vod_chunks 已保留已完成分片）
                    record.Status = OneTimeTaskStatus.Waiting;
                    record.DiagnosticMessage = $"回放第 {partIndex}/{vodUrls.Count} 段中途中断，将自动断点续传: {result.DiagnosticMessage}";
                    await _taskStore.SaveAsync(record, ct);
                    _logger.LogWarning("[{Name}] {Msg}", task.Name, record.DiagnosticMessage);
                    return;
                }

                parts.Add(new RecordedPartInfo
                {
                    VideoPath = result.OutputPath,
                    AudioPath = result.AudioOutputPath,
                    BytesWritten = result.BytesWritten,
                    DurationSeconds = result.Duration.TotalSeconds,
                    RecordedAtUtc = DateTime.UtcNow
                });
            }

            record.SetParts(parts);
            record.Status = OneTimeTaskStatus.PostProcessing;
            record.DiagnosticMessage = parts.Count > 1
                ? $"全部 {parts.Count} 段回放下载完成，正在无损合并为唯一 MP4"
                : "回放下载完成，正在封装为 MP4";
            await _taskStore.SaveAsync(record, ct);
            await FinalizeTaskAsync(task, record, ct);
        }

        private async Task FinalizeTaskAsync(OneTimeTaskOptions task, OneTimeTaskRecord record, CancellationToken ct)
        {
            var parts = record.GetParts();
            var taskDir = GetTaskOutputDirectory(task, record);
            var safeName = SanitizeFileName(task.Name);
            var stamp = (record.StartedAt?.ToLocalTime() ?? DateTime.Now).ToString("yyyyMMdd_HHmmss");
            var finalPath = Path.Combine(taskDir, $"{safeName}_{stamp}.mp4");

            var postResult = await _postProcessService.FinalizeAsync(parts, finalPath, task.KeepRawSegments, ct);
            if (postResult.Success)
            {
                record.Status = OneTimeTaskStatus.Completed;
                record.FinalOutputPath = postResult.FinalOutputPath;
                record.FinalFileSizeBytes = postResult.FileSizeBytes;
                record.TotalDurationSeconds = postResult.DurationSeconds;
                record.CompletedAt = DateTime.UtcNow;
                record.DiagnosticMessage = $"录制完成（{record.RecordedMode}），大小 {postResult.FileSizeBytes / (1024.0 * 1024.0):F2} MB，时长 {TimeSpan.FromSeconds(postResult.DurationSeconds):hh\\:mm\\:ss}";
                await _taskStore.SaveAsync(record, ct);

                _logger.LogInformation("[{Name}] 一次性录制全部完成: {Msg} -> {Path}", task.Name, record.DiagnosticMessage, postResult.FinalOutputPath);
                await TryNotifyAsync(
                    task,
                    $"✅ [{task.Name}] 一次性录制已完成！\n模式：{record.RecordedMode}\n大小：{postResult.FileSizeBytes / (1024.0 * 1024.0):F2} MB\n时长：{TimeSpan.FromSeconds(postResult.DurationSeconds):hh\\:mm\\:ss}\n文件：{postResult.FinalOutputPath}",
                    ct);
            }
            else
            {
                record.Status = OneTimeTaskStatus.Failed;
                record.DiagnosticMessage = postResult.ErrorMessage ?? "后处理封装失败";
                await _taskStore.SaveAsync(record, ct);
                _logger.LogError("[{Name}] 后处理失败: {Err}", task.Name, record.DiagnosticMessage);
                await TryNotifyAsync(task, $"❌ [{task.Name}] 录制后处理封装失败：{record.DiagnosticMessage}（原始分段已保留在 _work 目录）", ct);
            }
        }

        private async Task TryNotifyAsync(OneTimeTaskOptions task, string message, CancellationToken ct)
        {
            if (!task.IsNotify || !_discordService.IsAvailable)
            {
                return;
            }

            var discordUserId = _configuration["accounts:discord_userid"];
            if (!ulong.TryParse(discordUserId, out var userId) || userId == 0)
            {
                return;
            }

            try
            {
                await _discordService.SendDirectMessageAsync(userId, message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[{Name}] 发送 Discord 通知失败", task.Name);
            }
        }

        private static Func<M3u8Segment, bool>? BuildSegmentFilter(string platformType)
        {
            if (string.Equals(platformType, "twitcasting_premier", StringComparison.OrdinalIgnoreCase))
            {
                // 过滤 TwitCasting HLS 中偶尔插入的 preroll 前贴片广告分片（对齐 streamlink 逻辑）
                return seg => seg.Uri.AbsoluteUri.Contains("preroll-", StringComparison.OrdinalIgnoreCase);
            }
            return null;
        }

        private static string GetTaskOutputDirectory(OneTimeTaskOptions task, OneTimeTaskRecord record)
        {
            var platformFolder = task.Type switch
            {
                "zaiko" => "Zaiko",
                "twitcasting_premier" => "TwitcastingPremier",
                _ => SanitizeFileName(task.Type)
            };

            var datePrefix = (record.StartedAt?.ToLocalTime() ?? DateTime.Now).ToString("yyyyMMdd");
            var folderName = $"{datePrefix}_{SanitizeFileName(task.Name)}";
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "OneTimeRecordings", platformFolder, folderName);
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "OneTimeTask";
            }

            var invalid = Path.GetInvalidFileNameChars();
            var chars = name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            var cleaned = new string(chars).Trim('.', ' ');
            return string.IsNullOrWhiteSpace(cleaned) ? "OneTimeTask" : cleaned;
        }

        private string ComputeEffectiveAuthFingerprint(OneTimeTaskOptions task)
        {
            var baseFp = task.ComputeAuthFingerprint();
            if (string.Equals(task.Type, "zaiko", StringComparison.OrdinalIgnoreCase))
            {
                return $"{baseFp}|{_zaikoSessionManager.GetCurrentCredentialStamp(task)}";
            }

            if (string.Equals(task.Type, "twitcasting_premier", StringComparison.OrdinalIgnoreCase))
            {
                var (tcId, tcSs) = Plugins.OneTime.TwitcastingAuthHelper.ResolveCredentials(_configuration, task.TcId, task.TcSs);
                return $"{baseFp}|{tcId}|{tcSs}";
            }

            return baseFp;
        }

        private sealed class ActiveTaskWorker
        {
            private int _authChanged;

            public ActiveTaskWorker(OneTimeTaskOptions options, CancellationTokenSource cts, string initialAuthFingerprint)
            {
                Options = options;
                Cts = cts;
                LastAuthFingerprint = initialAuthFingerprint;
            }

            public OneTimeTaskOptions Options { get; set; }
            public string LastAuthFingerprint { get; set; }
            public CancellationTokenSource Cts { get; }
            public Task LoopTask { get; set; } = Task.CompletedTask;

            public void SignalAuthChanged() => Interlocked.Exchange(ref _authChanged, 1);
            public bool ConsumeAuthChanged() => Interlocked.Exchange(ref _authChanged, 0) == 1;
        }
    }

    public interface IHasCookieContainer
    {
        CookieContainer? GetCookieContainer(OneTimeTaskOptions task);
    }
}
