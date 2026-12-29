using System;
using System.Collections.Generic;

namespace LiveRecorder.NET.Models.OneTime
{
    public enum RecordingStopReason
    {
        CompletedNormally = 0,
        StreamEndedByApi = 1,
        NetworkInterrupted = 2,
        StalledNoNewSegment = 3,
        AuthOrTokenExpired = 4,
        DrmProtected = 5,
        NoDataReceived = 6,
        Cancelled = 7
    }

    public enum OneTimeProbeState
    {
        Waiting = 0,
        Live = 1,
        VodAvailable = 2,
        Ended = 3,
        Unauthorized = 4,
        NoTicket = 5,
        DrmProtected = 6,
        InvalidTarget = 7,
        TransientError = 8
    }

    public enum StreamProtocol
    {
        None = 0,
        WebSocketFmp4 = 1,
        Hls = 2
    }

    public sealed class OneTimeProbeResult
    {
        public OneTimeProbeState State { get; init; }
        public StreamProtocol Protocol { get; init; } = StreamProtocol.None;
        public string? StreamUrl { get; init; }
        /// <summary>
        /// 多段回放清单列表（例如 TwitCasting 超长 Premier 回放拆分的多段 master.m3u8）；为空时仅使用 StreamUrl。
        /// </summary>
        public List<string> VodPlaylistUrls { get; init; } = new();
        public string? AudioStreamUrl { get; init; }
        /// <summary>
        /// Zaiko 等平台专用的轻量化刷新 API（如 jwt_token_url），用于不重载整页直接刷新签名流。
        /// </summary>
        public string? RefreshApiUrl { get; init; }
        /// <summary>
        /// Zaiko 等路径内嵌 JWT 的根前缀（例如 https://cdn.example/prefix.jwt/），用于在 Token 刷新后原地替换所有分片根路径。
        /// </summary>
        public string? JwtPathRoot { get; init; }
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public string? CookieHeader { get; init; }
        public string? ResolvedMediaId { get; init; }
        public string? Title { get; init; }
        public string? Message { get; init; }
        public DateTimeOffset? TokenExpiresAt { get; init; }
        /// <summary>
        /// 从平台页面自动识别到的官方预计开演时间（例如 Zaiko stream.start.iso），用于未手动填写预约时间时也能自动休眠到开演前窗口。
        /// </summary>
        public DateTimeOffset? DetectedStartTime { get; init; }
    }

    public sealed class RecordingSegmentResult
    {
        public RecordingStopReason Reason { get; init; }
        public string OutputPath { get; init; } = string.Empty;
        public string? AudioOutputPath { get; init; }
        public long BytesWritten { get; init; }
        public TimeSpan Duration { get; init; }
        public int SegmentsDownloaded { get; init; }
        public int SegmentsMissed { get; init; }
        public string? DiagnosticMessage { get; init; }
    }

    public sealed class PostProcessResult
    {
        public bool Success { get; init; }
        public string FinalOutputPath { get; init; } = string.Empty;
        public long FileSizeBytes { get; init; }
        public int DurationSeconds { get; init; }
        public string? ErrorMessage { get; init; }
    }
}
