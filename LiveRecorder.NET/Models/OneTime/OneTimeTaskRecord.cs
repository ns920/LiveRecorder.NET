using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace LiveRecorder.NET.Models.OneTime
{
    public class OneTimeTaskRecord
    {
        [Key]
        public string TaskId { get; set; } = string.Empty;

        public string Platform { get; set; } = string.Empty;
        public string TaskName { get; set; } = string.Empty;
        public string TargetUrl { get; set; } = string.Empty;
        public OneTimeTaskStatus Status { get; set; } = OneTimeTaskStatus.Pending;

        /// <summary>
        /// 锁定的场次标识（如 TwitCasting movieId 或 Zaiko streamId）
        /// </summary>
        public string? ResolvedMediaId { get; set; }

        /// <summary>
        /// 最终录制模式：Live 或 Vod
        /// </summary>
        public string? RecordedMode { get; set; }

        /// <summary>
        /// 已录制分段记录列表（JSON 序列化的 RecordedPartInfo 数组）
        /// </summary>
        public string PartFilesJson { get; set; } = "[]";

        public string? FinalOutputPath { get; set; }
        public long FinalFileSizeBytes { get; set; }
        public int TotalDurationSeconds { get; set; }

        public DateTime? LastAuthCheckAt { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public string? DiagnosticMessage { get; set; }

        public List<RecordedPartInfo> GetParts()
        {
            if (string.IsNullOrWhiteSpace(PartFilesJson))
            {
                return new List<RecordedPartInfo>();
            }

            try
            {
                return JsonSerializer.Deserialize<List<RecordedPartInfo>>(PartFilesJson) ?? new List<RecordedPartInfo>();
            }
            catch
            {
                return new List<RecordedPartInfo>();
            }
        }

        public void SetParts(List<RecordedPartInfo> parts)
        {
            PartFilesJson = JsonSerializer.Serialize(parts ?? new List<RecordedPartInfo>());
        }
    }

    public sealed class RecordedPartInfo
    {
        public string VideoPath { get; set; } = string.Empty;
        public string? AudioPath { get; set; }
        public long BytesWritten { get; set; }
        public double DurationSeconds { get; set; }
        public DateTime RecordedAtUtc { get; set; } = DateTime.UtcNow;
    }
}
