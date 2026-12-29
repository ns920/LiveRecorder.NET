using System;

namespace LiveRecorder.NET.Models.OneTime
{
    /// <summary>
    /// 对应 appsettings.json 中 oneTimeTasks[] 的配置项。
    /// </summary>
    public class OneTimeTaskOptions
    {
        public string Id { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string Quality { get; set; } = "high";
        public DateTimeOffset? ScheduledStartTime { get; set; }
        public int EarlyCheckMinutes { get; set; } = 30;
        public int GracePeriodSeconds { get; set; } = 180;
        public int TokenRefreshSeconds { get; set; } = 240;
        public bool AllowVod { get; set; } = true;
        public bool KeepRawSegments { get; set; } = false;

        // TwitCasting Premier 单次覆盖项（留空继承全局 accounts）
        public string TcId { get; set; } = string.Empty;
        public string TcSs { get; set; } = string.Empty;
        public string LivePassword { get; set; } = string.Empty;
        public string ExtraCookie { get; set; } = string.Empty;

        // Zaiko 单次覆盖项（留空继承全局 accounts）
        public string ZaikoSessionFile { get; set; } = string.Empty;
        public string Cookie { get; set; } = string.Empty;
        public string CookieFile { get; set; } = string.Empty;

        public bool IsNotify { get; set; } = true;
        public bool Enabled { get; set; } = true;

        public void Normalize()
        {
            Id = Id?.Trim() ?? string.Empty;
            Type = Type?.Trim().ToLowerInvariant() ?? string.Empty;
            Name = Name?.Trim() ?? string.Empty;
            Url = Url?.Trim() ?? string.Empty;

            var q = Quality?.Trim().ToLowerInvariant();
            Quality = q is "high" or "medium" or "low" ? q : "high";

            if (EarlyCheckMinutes < 0)
            {
                EarlyCheckMinutes = 30;
            }

            if (GracePeriodSeconds < 0)
            {
                GracePeriodSeconds = 180;
            }

            if (TokenRefreshSeconds < 30)
            {
                TokenRefreshSeconds = 240;
            }

            TcId = TcId?.Trim() ?? string.Empty;
            TcSs = TcSs ?? string.Empty;
            LivePassword = LivePassword ?? string.Empty;
            ExtraCookie = ExtraCookie?.Trim() ?? string.Empty;
            ZaikoSessionFile = ZaikoSessionFile?.Trim() ?? string.Empty;
            Cookie = Cookie?.Trim() ?? string.Empty;
            CookieFile = CookieFile?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(Url))
            {
                // 兼容手写配置未填 Id 的情况，基于 Type+Url 生成稳定短 ID
                Id = ComputeStableId(Type, Url);
            }

            if (string.IsNullOrWhiteSpace(Name))
            {
                Name = Id;
            }
        }

        public string ComputeAuthFingerprint()
        {
            return $"{TcId}|{TcSs}|{LivePassword}|{ExtraCookie}|{ZaikoSessionFile}|{Cookie}|{CookieFile}|{Url}";
        }

        private static string ComputeStableId(string type, string url)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes($"{type}|{url}"));
            return $"{type}-{Convert.ToHexString(bytes)[..12].ToLowerInvariant()}";
        }
    }
}
