using LiveRecorder.NET.Models.OneTime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace LiveRecorder.NET.Services.Recording
{
    public sealed class WsRecordingRequest
    {
        public string TaskName { get; init; } = string.Empty;
        public string WebSocketUrl { get; init; } = string.Empty;
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public string? CookieHeader { get; init; }
        public string OutputFilePath { get; init; } = string.Empty;
        public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);
        public TimeSpan ReceiveTimeout { get; init; } = TimeSpan.FromSeconds(30);
    }

    /// <summary>
    /// 面向一次性任务的增强版原生 WebSocket（llfmp4）录制器。
    /// 具备读超时心跳检测与精确停止原因回报，不耦合后处理逻辑。
    /// </summary>
    public class NativeWsRecorder
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<NativeWsRecorder> _logger;

        public NativeWsRecorder(IConfiguration configuration, ILogger<NativeWsRecorder> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public async Task<RecordingSegmentResult> RecordAsync(WsRecordingRequest request, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(request.WebSocketUrl))
            {
                return new RecordingSegmentResult
                {
                    Reason = RecordingStopReason.NoDataReceived,
                    DiagnosticMessage = "WebSocket 流地址为空"
                };
            }

            var outputDir = Path.GetDirectoryName(request.OutputFilePath);
            if (!string.IsNullOrWhiteSpace(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            var startedAt = DateTime.UtcNow;
            long totalBytes = 0;
            int messagesCount = 0;
            var stopReason = RecordingStopReason.CompletedNormally;
            string? diagnostic = null;

            using var client = new ClientWebSocket();
            var proxyUrl = _configuration["proxy"];
            if (!string.IsNullOrWhiteSpace(proxyUrl))
            {
                client.Options.Proxy = new WebProxy(proxyUrl);
            }

            if (!request.Headers.ContainsKey("User-Agent"))
            {
                client.Options.SetRequestHeader(
                    "User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            }

            foreach (var kv in request.Headers)
            {
                if (string.Equals(kv.Key, "Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                client.Options.SetRequestHeader(kv.Key, kv.Value);
            }

            if (!string.IsNullOrWhiteSpace(request.CookieHeader))
            {
                client.Options.SetRequestHeader("Cookie", request.CookieHeader);
            }

            // 1. 建立连接
            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectCts.CancelAfter(request.ConnectTimeout);
                _logger.LogInformation("[{Name}] 正在连接 WebSocket 流...", request.TaskName);
                await client.ConnectAsync(new Uri(request.WebSocketUrl), connectCts.Token);
                _logger.LogInformation("[{Name}] WebSocket 连接已建立，开始写入分段: {File}", request.TaskName, Path.GetFileName(request.OutputFilePath));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new RecordingSegmentResult
                {
                    Reason = RecordingStopReason.Cancelled,
                    DiagnosticMessage = "任务已取消"
                };
            }
            catch (WebSocketException wsEx)
            {
                var isAuth = wsEx.Message.Contains("401", StringComparison.OrdinalIgnoreCase) ||
                             wsEx.Message.Contains("403", StringComparison.OrdinalIgnoreCase);
                return new RecordingSegmentResult
                {
                    Reason = isAuth ? RecordingStopReason.AuthOrTokenExpired : RecordingStopReason.NetworkInterrupted,
                    DiagnosticMessage = $"WebSocket 握手失败: {wsEx.Message}"
                };
            }
            catch (Exception ex)
            {
                return new RecordingSegmentResult
                {
                    Reason = RecordingStopReason.NetworkInterrupted,
                    DiagnosticMessage = $"WebSocket 连接异常: {ex.Message}"
                };
            }

            // 2. 持续接收并落盘（带单次读超时心跳）
            var buffer = new byte[32 * 1024];
            var lastLogUtc = DateTime.UtcNow;

            await using var fileStream = new FileStream(request.OutputFilePath, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024, useAsync: true);
            using var msgBuffer = new MemoryStream();

            try
            {
                while (client.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    readCts.CancelAfter(request.ReceiveTimeout);

                    WebSocketReceiveResult result;
                    try
                    {
                        result = await client.ReceiveAsync(new ArraySegment<byte>(buffer), readCts.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        stopReason = RecordingStopReason.NetworkInterrupted;
                        diagnostic = $"WebSocket 超过 {request.ReceiveTimeout.TotalSeconds:F0} 秒无数据到达（心跳超时）";
                        _logger.LogWarning("[{Name}] {Msg}", request.TaskName, diagnostic);
                        break;
                    }

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        stopReason = RecordingStopReason.CompletedNormally;
                        diagnostic = $"服务端主动关闭 WebSocket ({result.CloseStatus}: {result.CloseStatusDescription})";
                        try
                        {
                            await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
                        }
                        catch
                        {
                            // 忽略关闭回包异常
                        }
                        break;
                    }

                    if (result.Count > 0)
                    {
                        await msgBuffer.WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken);
                    }

                    if (result.EndOfMessage)
                    {
                        if (msgBuffer.Length > 0)
                        {
                            msgBuffer.Position = 0;
                            await msgBuffer.CopyToAsync(fileStream, cancellationToken);
                            totalBytes += msgBuffer.Length;
                            messagesCount++;
                            msgBuffer.SetLength(0);
                        }

                        if ((DateTime.UtcNow - lastLogUtc).TotalSeconds >= 60)
                        {
                            lastLogUtc = DateTime.UtcNow;
                            await fileStream.FlushAsync(cancellationToken);
                            _logger.LogInformation(
                                "[{Name}] WS 直播录制中: 已写入 {MB:F2} MB (时长 {Elapsed:hh\\:mm\\:ss})",
                                request.TaskName,
                                totalBytes / (1024.0 * 1024.0),
                                DateTime.UtcNow - startedAt);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                stopReason = RecordingStopReason.Cancelled;
                diagnostic = "录制任务已取消";
            }
            catch (WebSocketException wsEx)
            {
                stopReason = RecordingStopReason.NetworkInterrupted;
                diagnostic = $"WebSocket 传输中断: {wsEx.Message}";
                _logger.LogWarning(wsEx, "[{Name}] WebSocket 传输中断", request.TaskName);
            }
            catch (Exception ex)
            {
                stopReason = RecordingStopReason.NetworkInterrupted;
                diagnostic = $"WebSocket 录制异常: {ex.Message}";
                _logger.LogWarning(ex, "[{Name}] WebSocket 录制异常", request.TaskName);
            }
            finally
            {
                await fileStream.FlushAsync(CancellationToken.None);
            }

            if (totalBytes == 0 && stopReason == RecordingStopReason.CompletedNormally)
            {
                stopReason = RecordingStopReason.NoDataReceived;
                diagnostic = "WebSocket 关闭但未写入任何数据";
            }

            return new RecordingSegmentResult
            {
                Reason = stopReason,
                OutputPath = request.OutputFilePath,
                BytesWritten = totalBytes,
                Duration = DateTime.UtcNow - startedAt,
                SegmentsDownloaded = messagesCount,
                DiagnosticMessage = diagnostic
            };
        }
    }
}
